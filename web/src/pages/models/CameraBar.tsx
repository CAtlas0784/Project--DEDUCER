import { Crosshair, Home, Keyboard, Lock, LockOpen, Undo2 } from 'lucide-react'
import { useEffect, useState } from 'react'
import { useLang } from '@/lib/lang'
import { Button, Select } from '@/ui'
import { speeds, type Navigator, type View } from '@/viewer/navigator'
import type { Studio } from '@/viewer/studio'

export const spots: [string, string, string][] = [
  ['head', 'หัว', 'Head'], ['hand_l', 'มือซ้าย', 'Left hand'], ['hand_r', 'มือขวา', 'Right hand'], ['foot_l', 'เท้าซ้าย', 'Left foot'], ['foot_r', 'เท้าขวา', 'Right foot'],
]

export function StudioCamera({ studio }: { studio: Studio }) {
  const { t } = useLang()
  const character = studio.character!, { lock } = studio
  const options = spots.filter(([name]) => character.boneIndex(name) >= 0).map(([name, th, en]) => [`bone:${name}`, t(th, en)])
  const chosen = character.bones[studio.selected]?.name, locked = lock.startsWith('bone:') ? lock.slice(5) : ''
  for (const name of [chosen, locked]) if (name && !options.some(([id]) => id === `bone:${name}`)) options.push([`bone:${name}`, name])
  return <CameraBar nav={studio.viewport.nav} lock={lock} options={[['body', t('ตัว', 'body')], ...options]} onLock={(v) => studio.setLock(v as Studio['lock'])} onFocus={() => studio.focus()} />
}

export function CameraBar({ nav, lock, options, onLock, onFocus, first = options[0]?.[0] ?? 'none' }: {
  nav: Navigator; lock: string; options: string[][]; onLock: (value: string) => void; onFocus: () => void; first?: string
}) {
  const { t } = useLang()
  const [help, setHelp] = useState(false)
  const [, refresh] = useState(0)
  useEffect(() => {
    nav.onSpeed = () => refresh((n) => n + 1)
    return () => { nav.onSpeed = () => {} }
  }, [nav])
  const views: [View, string][] = [['front', t('หน้า', 'Front')], ['back', t('หลัง', 'Back')], ['left', t('ซ้าย', 'Left')], ['right', t('ขวา', 'Right')], ['top', t('บน', 'Top')], ['bottom', t('ล่าง', 'Bottom')]]
  const keys: [string, string][] = [
    [t('ลากซ้าย', 'Left drag'), t('หมุนรอบ', 'Orbit')], [t('ลากล้อเมาส์ หรือ Shift + ลากซ้าย', 'Middle drag or Shift + left drag'), t('เลื่อนกล้อง', 'Pan')],
    [t('หมุนล้อ', 'Wheel'), t('ซูม', 'Zoom')], [t('กดขวาค้าง + W A S D Q E', 'Hold right + W A S D Q E'), t('บินไปมา (Shift = เร็ว)', 'Fly (Shift = fast)')], [t('กดขวาค้าง + หมุนล้อ', 'Hold right + wheel'), t('ปรับความเร็วกล้อง', 'Camera speed')],
    [t('ลูกศร, PgUp, PgDn', 'Arrows, PgUp, PgDn'), t('ขยับกล้อง', 'Move')], ['F', t('ไปหากระดูกที่เลือก หรือทั้งตัว', 'Go to the selected bone or the body')],
    ['L', t('เปิด/ปิดกล้องตามตัว', 'Follow on / off')], ['Home', t('มุมเริ่มต้น', 'Starting view')], ['Alt + Z', t('ย้อนมุมกล้อง', 'Previous view')],
    ['Ctrl + Z / Ctrl + Y', t('ย้อน / ทำซ้ำสิ่งที่แก้', 'Undo / redo edits')],
  ]
  return (
    <div className="absolute top-2 left-2 z-10 flex max-w-[calc(100%-1rem)] flex-col items-start gap-1.5">
      <div className="flex flex-wrap items-center gap-1 rounded-lg bg-black/50 p-1">
        <Button title={lock === 'none' ? t('ให้กล้องตามตัว (L)', 'Follow the body (L)') : t('ปลดล็อกกล้อง (L)', 'Unlock the camera (L)')} active={lock !== 'none'} disabled={!options.length} icon={lock === 'none' ? <LockOpen /> : <Lock />} onClick={() => onLock(lock === 'none' ? first : 'none')} />
        <Select aria-label={t('ล็อกกล้องที่', 'Lock the camera to')} className="max-w-44 bg-neutral-800" value={lock} onChange={(e) => { onLock(e.target.value); e.target.blur() }}>
          <option value="none">{t('ไม่ล็อก', 'Not locked')}</option>
          {options.map(([id, label]) => <option key={id} value={id}>{t('ล็อกที่ ', 'Lock: ') + label}</option>)}
        </Select>
        <Button title={t('ไปหาตัวหรือกระดูกที่เลือก (F)', 'Go to the body or selected bone (F)')} icon={<Crosshair />} onClick={onFocus} />
        <Select aria-label={t('มุมมอง', 'View')} className="bg-neutral-800" value="" onChange={(e) => { nav.view(e.target.value as View); e.target.blur() }}>
          <option value="" disabled>{t('มุมมอง', 'View')}</option>
          {views.map(([id, label]) => <option key={id} value={id}>{label}</option>)}
        </Select>
        <Button title={t('มุมเริ่มต้น (Home)', 'Starting view (Home)')} icon={<Home />} onClick={() => nav.home()} />
        <Button title={t('ย้อนมุมกล้อง (Alt+Z)', 'Previous view (Alt+Z)')} icon={<Undo2 />} onClick={() => nav.back()} />
        <Select aria-label={t('ความเร็วกล้อง', 'Camera speed')} className="bg-neutral-800" value={nav.speed} onChange={(e) => { nav.speed = +e.target.value; refresh((n) => n + 1); e.target.blur() }}>
          {speeds.map((s) => <option key={s} value={s}>{t('เร็ว ', 'Speed ') + s}×</option>)}
        </Select>
        <Button title={t('ปุ่มลัด', 'Shortcuts')} active={help} icon={<Keyboard />} onClick={() => setHelp(!help)} />
      </div>
      {help && (
        <dl className="grid grid-cols-[auto_auto] gap-x-3 gap-y-1 rounded-lg bg-black/80 p-2.5">
          {keys.map(([key, what]) => [<dt key={key} className="text-white">{key}</dt>, <dd key={what} className="text-neutral-400">{what}</dd>])}
        </dl>
      )}
    </div>
  )
}

import { Trash2 } from 'lucide-react'
import type { PartRole } from '@/lib/api'
import { useLang } from '@/lib/lang'
import { baseName, num } from '@/lib/util'
import { Badge, Button, Check, Select } from '@/ui'
import type { Studio } from '@/viewer/studio'

export function PartsPanel({ studio }: { studio: Studio }) {
  const { t } = useLang()
  const roles: Record<PartRole, string> = { body: t('ตัว', 'Body'), face: t('หน้า', 'Face'), hair: t('ผม', 'Hair'), hat: t('หมวก', 'Hat'), other: t('อื่น ๆ', 'Other') }
  const { parts } = studio.character!
  return (
    <div className="flex min-h-0 flex-1 flex-col gap-2 overflow-y-auto">
      {parts.map((p) => (
        <div key={p.path} className="rounded-lg bg-well p-2" title={p.path}>
          <div className="flex items-center gap-2">
            <Check label={<span className="break-all">{p.name}</span>} checked={p.visible} onChange={(visible) => studio.setPart(p, { visible })} />
            <span className="ml-auto"><Badge>{roles[p.role] ?? p.role}</Badge></span>
            {parts.length > 1 && <Button variant="ghost" title={t('เอาชิ้นนี้ออก', 'Remove this part')} icon={<Trash2 />} onClick={() => void studio.removePart(p.path)} />}
          </div>
          <div className="mt-1 flex items-center gap-2 text-[11px] text-neutral-500">
            <Select aria-label="LOD" value={p.lod} onChange={(e) => studio.setPart(p, { lod: +e.target.value })}>
              {p.lods.map((_, i) => <option key={i} value={i}>LOD {i}</option>)}
            </Select>
            {num(p.lods[p.lod]?.triangles ?? 0)} {t('สามเหลี่ยม', 'triangles')}
          </div>
          {p.slots.length > 1 && (
            <details open className="mt-1">
              <summary className="cursor-pointer text-neutral-500">{t('ชิ้นย่อย (ชี้เมาส์เพื่อดูว่าอยู่ตรงไหน)', 'Pieces (hover to see where)')}</summary>
              {p.slots.map((s) => (
                <div key={s.index} className="py-0.5 hover:bg-white/[.06]" onPointerEnter={() => studio.character?.highlight(p, s.index)} onPointerLeave={() => studio.character?.highlight(null)}>
                  <Check label={<span className="break-all text-[11px]">{s.name}</span>} checked={s.visible} onChange={(v) => studio.setSlot(p, s.index, v)} />
                </div>
              ))}
            </details>
          )}
        </div>
      ))}
      {studio.props.length > 0 && <div className="mt-1 font-semibold text-neutral-300">{t('อาวุธและของถือ', 'Weapons and items')}</div>}
      {studio.props.map((p) => (
        <div key={p.path} className="rounded-lg bg-well p-2" title={p.path}>
          <Check label={<span className="break-all">{p.name}</span>} checked={p.visible} onChange={(visible) => studio.setProp(p, { visible })} />
          {p.error ? <div className="mt-1 text-[11px] text-rose-300">{p.error}</div> : (
            <div className="mt-1 flex items-center gap-2 text-[11px] text-neutral-500">
              {t('ติดที่', 'On')}
              <Select aria-label={t('ติดที่กระดูก', 'Socket bone')} value={p.socket} onChange={(e) => studio.setProp(p, { socket: e.target.value })}>
                {[...new Set([p.socket, ...studio.socketNames()])].filter(Boolean).map((s) => <option key={s} value={s}>{s}</option>)}
                <option value="">{t('ที่ตัว (ไม่มีกระดูกติด)', 'Body origin')}</option>
              </Select>
              {p.clip ? <Badge tone="green" title={p.clip.name}>{t('เล่นท่าของมัน (วางตามตัว)', 'Own clip (placed by the body)')}</Badge> : p.clips.length > 0 && <Badge title={p.clips.map((c) => c.name).join('\n')}>{p.clips.length} {t('ท่า', 'clips')}</Badge>}
            </div>
          )}
        </div>
      ))}
      <p className="text-neutral-500">{t('กด + ในรายการโมเดลเพื่อเพิ่มชิ้น', 'Press + in the model list to add a part')}</p>
      {studio.problems.length > 0 && (
        <div className="rounded-lg bg-amber-500/10 p-2 text-amber-200">
          <div className="font-semibold">{t('โหลดไม่ได้', 'Could not load')} ({studio.problems.length})</div>
          {studio.problems.map((p) => <div key={p.path} title={p.path} className="mt-1 break-words text-[11px]">{baseName(p.path)}: {p.error}</div>)}
        </div>
      )}
    </div>
  )
}

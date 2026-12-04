import { useMemo, useState } from 'react'
import { useLang } from '@/lib/lang'
import { Button, Count, Note, SearchBox } from '@/ui'
import type { MorphGroup } from '@/viewer/binary'
import type { Studio } from '@/viewer/studio'

const groups: [MorphGroup, string, string][] = [['eye', 'ตา', 'Eyes'], ['brow', 'คิ้ว', 'Brows'], ['mouth', 'ปาก', 'Mouth'], ['other', 'อื่น ๆ', 'Other']]

export function FacePanel({ studio }: { studio: Studio }) {
  const { t, language } = useLang()
  const [text, setText] = useState('')
  const character = studio.character!, { morphs } = character.edits
  const list = useMemo(() => {
    const unique = new Map(character.parts.flatMap((p) => p.morphs).map((m) => [m.name.toLowerCase(), m]))
    return [...unique.values()].sort((a, b) => a.name.localeCompare(b.name))
  }, [character])
  const set = (name: string, value: number, done = false) => studio.edit((c) => {
    if (value) c.edits.morphs.set(name, value)
    else c.edits.morphs.delete(name)
    if (done) c.edits.commit()
  })
  const commit = () => studio.edit((c) => c.edits.commit())
  if (!list.length) return <Note>{t('โมเดลนี้ไม่มีรูปหน้าสำเร็จรูป', 'This model has no face shapes')}</Note>
  return (
    <>
      <div className="flex items-center gap-2"><SearchBox value={text} onChange={setText} placeholder={t('ค้นหารูปหน้า', 'Search shapes')} /><Count value={list.length} /></div>
      <div className="min-h-0 flex-1 overflow-y-auto pr-1">
        {groups.map(([group, th, en]) => {
          const items = list.filter((m) => m.group === group && m.name.toLowerCase().includes(text.toLowerCase()))
          return items.length > 0 && (
            <details key={group} open className="mb-2">
              <summary className="cursor-pointer py-1 font-semibold text-neutral-300">{language === 'en' ? en : th} <Count value={items.length} /></summary>
              {items.map((m) => {
                const value = morphs.get(m.name) ?? 0
                return (
                  <label key={m.name} className="flex h-6 items-center gap-2" onDoubleClick={() => set(m.name, 0, true)} title={t('ดับเบิลคลิกเพื่อคืนค่า', 'Double-click to reset')}>
                    <span className={`min-w-0 flex-1 truncate ${value ? 'text-emerald-300' : 'text-neutral-400'}`}>{m.name}</span>
                    <input type="range" className="w-28 shrink-0" aria-label={m.name} min={0} max={1} step={0.01} value={value}
                      onChange={(e) => set(m.name, +e.target.value)} onPointerUp={commit} onKeyUp={commit} onBlur={commit} />
                    <span className="w-7 text-right font-mono text-[10px] text-neutral-500">{value.toFixed(2)}</span>
                  </label>
                )
              })}
            </details>
          )
        })}
      </div>
      <Button onClick={() => studio.edit((c) => { c.edits.morphs.clear(); c.edits.commit() })}>{t('คืนหน้าทั้งหมด', 'Reset the face')}</Button>
    </>
  )
}

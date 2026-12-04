import { useMemo, useState } from 'react'
import { ChevronDown, ChevronRight } from 'lucide-react'
import { useLang } from '@/lib/lang'
import { cn } from '@/lib/util'
import { Count, ListRow, Note, SearchBox, VirtualList } from '@/ui'
import { BoneEditor } from './BoneEditor'
import type { Studio } from '@/viewer/studio'

export function BonePanel({ studio }: { studio: Studio }) {
  const { t } = useLang()
  const [text, setText] = useState('')
  const [closed, setClosed] = useState<ReadonlySet<number>>(new Set())
  const character = studio.character!, { bones, edits } = character

  const rows = useMemo(() => {
    const q = text.toLowerCase()
    if (q) return bones.flatMap((b, i) => (b.name.toLowerCase().includes(q) ? [{ i, depth: 0 }] : []))
    const list: { i: number; depth: number }[] = []
    const visit = (i: number, depth: number) => {
      list.push({ i, depth })
      if (!closed.has(i)) for (const c of bones[i].children) visit(c, depth + 1)
    }
    bones.forEach((b, i) => { if (b.parent < 0) visit(i, 0) })
    return list
  }, [bones, text, closed])

  const toggle = (i: number) => setClosed((s) => {
    const next = new Set(s)
    if (!next.delete(i)) next.add(i)
    return next
  })
  if (!bones.length) return <Note>{t('โมเดลนี้ไม่มีกระดูก', 'This model has no bones')}</Note>
  return (
    <>
      <div className="flex items-center gap-2"><SearchBox value={text} onChange={setText} placeholder={t('ค้นหากระดูก', 'Search bones')} /><Count value={rows.length} /></div>
      <VirtualList count={rows.length} rowHeight={24} scrollTo={rows.findIndex((r) => r.i === studio.selected)} render={(n) => {
        const { i, depth } = rows[n], bone = bones[i], Icon = closed.has(i) ? ChevronRight : ChevronDown
        return (
          <div className="flex h-full items-center" style={{ paddingLeft: Math.min(depth, 14) * 10 }}>
            {!text && bone.children.length ? <button type="button" aria-label={bone.name} className="text-neutral-500" onClick={() => toggle(i)}><Icon className="size-3.5" /></button> : <span className="w-3.5" />}
            <ListRow active={i === studio.selected} onClick={() => studio.select(i)}>
              <span className={cn('truncate', edits.offsets.has(bone.name) && 'text-emerald-300')}>{bone.name}</span>
            </ListRow>
          </div>
        )
      }} />
      <div className="max-h-[62%] shrink-0 overflow-y-auto pr-1">
        <BoneEditor studio={studio} />
      </div>
    </>
  )
}

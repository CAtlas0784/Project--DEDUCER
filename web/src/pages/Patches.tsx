import { useMemo, useState } from 'react'
import { get, type PatchDiff, type PatchInfo, type Row } from '@/lib/api'
import { useDebounced, useLoad } from '@/lib/hooks'
import { useLang } from '@/lib/lang'
import { baseName, bytes, cellText, cn, num } from '@/lib/util'
import { Badge, Count, ListRow, Note, Page, Panel, SearchBox, Select, Spinner, Tabs, VirtualList } from '@/ui'

export default function Patches() {
  const { t } = useLang()
  const { data, error } = useLoad((signal) => get<PatchInfo[]>('patches', {}, signal), [])
  const [chosen, setChosen] = useState<number>()
  const [kind, setKind] = useState<'' | 'changed' | 'added'>('')
  const [text, setText] = useState('')
  const [path, setPath] = useState('')
  const q = useDebounced(text.toLowerCase())
  const patch = data?.find((p) => p.patch === chosen) ?? data?.at(-1)
  const files = useMemo(() => (patch?.files ?? []).filter((f) => (!kind || f.kind === kind) && f.path.toLowerCase().includes(q)), [patch, kind, q])
  if (error) return <Note error>{error}</Note>
  if (!data) return <Spinner />
  if (!patch) return <Note>{t('ไม่มีแพตช์', 'No patches')}</Note>
  return (
    <Page title={t('เทียบแพตช์', 'Patch diff')} actions={
      <Select aria-label={t('แพตช์', 'Patch')} value={patch.patch} onChange={(e) => { setChosen(+e.target.value); setPath('') }}>
        {data.map((p) => <option key={p.patch} value={p.patch}>{p.version} ({num(p.files.length)})</option>)}
      </Select>}>
      <Panel className="w-72 shrink-0">
        <div className="flex items-center gap-2"><SearchBox value={text} onChange={setText} placeholder={t('ค้นหาไฟล์', 'Search files')} /><Count value={files.length} /></div>
        <Tabs value={kind} onChange={setKind} items={[['', t('ทั้งหมด', 'All')], ['changed', t('แก้', 'Changed')], ['added', t('ใหม่', 'New')]]} />
        {files.length ? <VirtualList count={files.length} render={(i) => (
          <ListRow active={files[i].path === path} title={files[i].path} onClick={() => setPath(files[i].path)}>
            <Badge tone={files[i].kind === 'added' ? 'green' : 'amber'}>{files[i].kind === 'added' ? '+' : '~'}</Badge><span className="truncate">{baseName(files[i].path)}</span>
          </ListRow>
        )} /> : <Note>{t('ไม่พบไฟล์', 'No files')}</Note>}
      </Panel>
      {path ? <Diff key={`${patch.patch}${path}`} path={path} patch={patch.patch} /> : <Note>{t('เลือกไฟล์ทางซ้าย', 'Pick a file on the left')}</Note>}
    </Page>
  )
}

type Line = { op: string; text: string }

function Diff({ path, patch }: { path: string; patch: number }) {
  const { t } = useLang()
  const { data, error } = useLoad((signal) => get<PatchDiff>('patchdiff', { path, patch }, signal), [path, patch])
  const lines = useMemo(() => {
    if (!data) return []
    const list: Line[] = []
    const keyOf = (r: Row) => (data.key ? `${data.key} ${cellText(r[data.key])}  ` : '')
    for (const c of data.changed ?? []) {
      list.push({ op: '@', text: `${data.key ?? ''} ${cellText(c.key)}` })
      for (const f of c.fields) list.push({ op: '-', text: `${f.name}: ${cellText(f.before)}` }, { op: '+', text: `${f.name}: ${cellText(f.after)}` })
    }
    for (const r of data.removed ?? []) list.push({ op: '-', text: keyOf(r) + cellText(r) })
    for (const r of data.added ?? []) list.push({ op: '+', text: keyOf(r) + cellText(r) })
    for (const h of data.hunks ?? []) list.push({ op: '@', text: `${t('บรรทัด', 'line')} ${h.oldStart},${h.oldCount} → ${h.newStart},${h.newCount}` }, ...h.lines)
    return list
  }, [data, t])
  const [open, setOpen] = useState<Line | null>(null)
  if (error) return <Note error>{error}</Note>
  if (!data) return <Spinner />
  const label = (p: PatchDiff['to']) => (p.patch ? p.version : 'base')
  return (
    <Panel className="flex-1">
      <div className="flex flex-wrap items-center gap-2">
        <span className="min-w-0 flex-1 truncate" title={path}>{path}</span>
        <span className="font-mono text-neutral-400">{data.from ? `${label(data.from)} (${bytes(data.fromSize)})` : t('ไม่มีก่อนหน้า', 'none before')} → {label(data.to)} ({bytes(data.toSize)})</span>
        {data.kind === 'table' && <><Badge tone="green">+{num(data.added?.length ?? 0)}</Badge><Badge tone="red">-{num(data.removed?.length ?? 0)}</Badge><Badge tone="amber">~{num(data.changed?.length ?? 0)}</Badge></>}
      </div>
      {data.identical ? <Note>{t('เนื้อหาเหมือนเดิม', 'The contents are identical')}</Note>
        : !lines.length ? <Note>{data.kind === 'binary' ? t('ไฟล์ไบนารี เทียบรายบรรทัดไม่ได้', 'Binary file: no line diff') : t('ไม่มีอะไรต่าง', 'No differences')}</Note>
          : <div className="flex min-h-0 flex-1 rounded-lg bg-well"><VirtualList count={lines.length} rowHeight={20} render={(i) => {
            const l = lines[i]
            return <button type="button" onClick={() => setOpen(l)} className={cn('block h-5 w-full truncate px-2 text-left font-mono text-[11px] leading-5', l.op === '+' ? 'bg-emerald-500/10 text-emerald-200' : l.op === '-' ? 'bg-rose-500/10 text-rose-200' : l.op === '@' ? 'bg-white/[.05] text-sky-300' : 'text-neutral-400')}>{l.op === '@' ? '' : l.op} {l.text}</button>
          }} /></div>}
      {open && <pre className="max-h-48 shrink-0 overflow-auto rounded-lg bg-well p-2 font-mono text-[11px] whitespace-pre-wrap break-words text-neutral-300">{open.text}</pre>}
    </Panel>
  )
}

import { useEffect, useMemo, useRef, useState } from 'react'
import { Download } from 'lucide-react'
import { asList, get, request, type Command, type Page as Paging, type ProtoFile } from '@/lib/api'
import { listPaged, useDebounced, useLoad } from '@/lib/hooks'
import { useLang } from '@/lib/lang'
import { Badge, Button, Count, Grid, ListRow, Note, Page, Panel, SearchBox, Spinner, Tabs, VirtualList, type Column } from '@/ui'
import { useExport } from './Files'

async function protoText(path: string, signal: AbortSignal) {
  const response = await request('protocol/file', { path }, { signal })
  if (!response.headers.get('content-type')?.includes('json')) return response.text()
  const value: unknown = await response.json()
  return typeof value === 'string' ? value : String((value as { text?: string }).text ?? '')
}

export default function Protocol() {
  const { t } = useLang()
  const [tab, setTab] = useState<'commands' | 'files'>('commands')
  const [text, setText] = useState('')
  const [open, setOpen] = useState<{ path: string; message?: string } | null>(null)
  const q = useDebounced(text)
  const exporter = useExport()
  const commands = useLoad((signal) => get<Command[] | Paging<Command>>('protocol/commands', { q }, signal).then(asList), [q])
  const files = useLoad((signal) => get<ProtoFile[] | Paging<ProtoFile>>('protocol/files', {}, signal).then(asList), [])
  const shown = useMemo(() => (files.data ?? []).filter((f) => `${f.path} ${f.messages?.join(' ')}`.toLowerCase().includes(q.toLowerCase())), [files.data, q])
  const columns = useMemo<Column<Command>[]>(() => [
    { key: 'id', label: 'ID', width: 80, render: (c) => <span className="font-mono">{c.id}</span> },
    { key: 'name', label: t('ชื่อ', 'Name'), width: 260, render: (c) => c.name },
    { key: 'direction', label: t('ทิศทาง', 'Direction'), width: 80, render: (c) => c.direction && <Badge tone={/^c/i.test(c.direction) ? 'blue' : 'green'}>{c.direction}</Badge> },
    { key: 'message', label: t('ข้อความ', 'Message'), width: 200, render: (c) => c.message },
    { key: 'comment', label: t('หมายเหตุ', 'Comment'), width: 300, render: (c) => c.comment },
  ], [t])
  const openMessage = (message?: string | null) => {
    const file = message && files.data?.find((f) => f.messages?.includes(message))
    if (file) setOpen({ path: file.path, message })
  }
  return (
    <Page title={t('โปรโตคอล', 'Protocol')} actions={<>
      <Button loading={exporter.busy} icon={<Download />} onClick={() => void exporter.run([], 'protocol')}>{t('ส่งออก .proto', 'Export .proto')}</Button>
      <Tabs value={tab} onChange={setTab} items={[['commands', t('คำสั่ง', 'Commands')], ['files', t('ไฟล์', 'Files')]]} /></>}>
      <Panel className="flex-1">
        <div className="flex items-center gap-2"><SearchBox value={text} onChange={setText} placeholder={t('ค้นหาชื่อหรือ ID', 'Search name or ID')} /><Count value={tab === 'commands' ? commands.data?.length ?? 0 : shown.length} /></div>
        {tab === 'commands'
          ? commands.error ? <Note error>{commands.error}</Note> : !commands.data ? <Spinner /> : !commands.data.length ? <Note>{t('ไม่พบคำสั่ง', 'No commands')}</Note>
            : <Grid columns={columns} data={listPaged(commands.data)} onSelect={(i) => openMessage(commands.data![i].message)} />
          : files.error ? <Note error>{files.error}</Note> : !files.data ? <Spinner /> : !shown.length ? <Note>{t('ไม่พบไฟล์', 'No files')}</Note>
            : <VirtualList count={shown.length} render={(i) => <ListRow active={open?.path === shown[i].path} title={shown[i].path} onClick={() => setOpen({ path: shown[i].path })}><span className="min-w-0 flex-1 truncate">{shown[i].name}</span><Count value={shown[i].messages?.length ?? 0} /></ListRow>} />}
      </Panel>
      {open && <ProtoView {...open} />}
    </Page>
  )
}

function ProtoView({ path, message }: { path: string; message?: string }) {
  const { data, error } = useLoad((signal) => protoText(path, signal), [path])
  const mark = useRef<HTMLSpanElement>(null)
  useEffect(() => { mark.current?.scrollIntoView({ block: 'start' }) }, [data, message])
  const at = message && data ? data.search(new RegExp(`\\bmessage\\s+${message.replace(/\W/g, '')}\\b`)) : -1
  return (
    <Panel className="w-[45%] shrink-0">
      <span className="truncate text-neutral-400" title={path}>{path}</span>
      {error ? <Note error>{error}</Note> : data === undefined ? <Spinner />
        : <pre className="min-h-0 flex-1 overflow-auto rounded-lg bg-well p-2 font-mono text-[11px] text-neutral-300">{at < 0 ? data : <>{data.slice(0, at)}<span ref={mark} />{data.slice(at)}</>}</pre>}
    </Panel>
  )
}

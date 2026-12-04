import { useMemo, useState } from 'react'
import { Download } from 'lucide-react'
import type { PageProps } from '@/App'
import { get, type Page as Paging, type Row, type TableData, type TableItem } from '@/lib/api'
import { go, useDebounced, useLoad, usePaged } from '@/lib/hooks'
import { useLang } from '@/lib/lang'
import { cellText } from '@/lib/util'
import { Button, Count, Grid, ListRow, Note, Page, PagedList, Panel, PatchBadges, SearchBox, Select, Spinner, Tabs, type Column } from '@/ui'
import { useExport } from './Files'

export default function Tables({ params }: PageProps) {
  const { t } = useLang()
  const path = params.get('path') ?? ''
  const [tab, setTab] = useState<'tables' | 'text'>('tables')
  const [text, setText] = useState('')
  const q = useDebounced(text)
  const list = usePaged<TableItem>((offset, limit, signal) => get<Paging<TableItem>>('tables', { q, offset, limit }, signal), [q])
  return (
    <Page title={t('ตารางและข้อความ', 'Tables & text')} actions={<Tabs value={tab} onChange={setTab} items={[['tables', t('ตาราง', 'Tables')], ['text', t('ข้อความ', 'Text')]]} />}>
      {tab === 'tables' ? <>
        <Panel className="w-64 shrink-0">
          <div className="flex items-center gap-2"><SearchBox value={text} onChange={setText} placeholder={t('ค้นหาตาราง', 'Search tables')} /><Count value={list.total} /></div>
          <PagedList data={list} empty={t('ไม่พบตาราง', 'No tables')} render={(item) => (
            <ListRow active={item.path === path} title={item.path} onClick={() => go('tables', { path: item.path })}><span className="min-w-0 flex-1 truncate">{item.name}</span>{item.patches.length > 1 && <Count value={item.patches.length} />}</ListRow>
          )} />
        </Panel>
        {path ? <TableView key={path} path={path} /> : <Note>{t('เลือกตารางทางซ้าย', 'Pick a table on the left')}</Note>}
      </> : <TextView />}
    </Page>
  )
}

function TableView({ path }: { path: string }) {
  const { t } = useLang()
  const [patch, setPatch] = useState('')
  const exporter = useExport()
  const item = useLoad((signal) => get<Paging<TableItem>>('tables', { q: path, limit: 5 }, signal), [path])
  const patches = item.data?.items.find((i) => i.path === path)?.patches ?? []
  return <RowGrid title={path} load={(query, signal) => get<TableData>('table', { path, patch, ...query }, signal)} deps={path + patch} actions={<>
    <PatchBadges patches={patches} />
    {patches.length > 1 && <Select aria-label={t('แพตช์', 'Patch')} value={patch} onChange={(e) => setPatch(e.target.value)}>
      <option value="">{t('ล่าสุด', 'Latest')}</option>
      {patches.map((p) => <option key={p.patch} value={p.patch}>{p.patch ? p.version : 'base'}</option>)}
    </Select>}
    <Button loading={exporter.busy} icon={<Download />} onClick={() => void exporter.run([path], 'json')}>JSON</Button>
  </>} />
}

// Used only when the host has no `text/languages` route.
const fallbackLanguages = ['th', 'en', 'cn', 'tw', 'jp', 'kr', 'de', 'fr', 'es', 'pt', 'ru', 'id', 'vi']

function TextView() {
  const { t } = useLang()
  const [lang, setLang] = useState('th')
  const listed = useLoad((signal) => get<{ lang: string }[]>('text/languages', {}, signal).then((l) => l.map((x) => x.lang)).catch(() => fallbackLanguages), [])
  const languages = listed.data ?? [lang]
  return <RowGrid title={t('ข้อความในเกม', 'Game text')} load={(query, signal) => get<TableData>('text', { lang, ...query }, signal)} deps={lang} actions={
    <Select aria-label={t('ภาษา', 'Language')} value={lang} onChange={(e) => setLang(e.target.value)}>{languages.map((l) => <option key={l}>{l}</option>)}</Select>
  } />
}

type Query = { offset: number; limit: number; q: string }

function RowGrid({ title, load, deps, actions }: { title: string; load: (query: Query, signal: AbortSignal) => Promise<TableData>; deps: string; actions: React.ReactNode }) {
  const { t } = useLang()
  const [text, setText] = useState('')
  const [selected, setSelected] = useState(-1)
  const [info, setInfo] = useState<TableData | null>(null)
  const [schema, setSchema] = useState(false)
  const q = useDebounced(text)
  const data = usePaged<Row>(async (offset, limit, signal) => {
    const page = await load({ offset, limit, q }, signal)
    if (offset === 0) {
      setInfo(page)
      setSelected(-1)
    }
    return { total: page.total, items: page.rows }
  }, [deps, q])
  const columns = useMemo<Column<Row>[]>(() => (info?.columns ?? []).map((c) => {
    const widest = Math.max(c.name.length, ...info!.rows.slice(0, 30).map((r) => cellText(r[c.name]).length))
    return { key: c.name, label: c.name, title: [`${c.repeated ? 'repeated ' : ''}${c.type}`, c.comment].filter(Boolean).join('\n'), width: Math.min(360, Math.max(64, widest * 7 + 20)), render: (r) => cellText(r[c.name]) }
  }), [info])
  const row = selected >= 0 ? data.row(selected) : undefined
  return (
    <div className="flex min-w-0 flex-1 flex-col gap-2">
      <div className="flex items-center gap-2"><span className="min-w-0 flex-1 truncate text-neutral-400" title={title}>{title}</span>{actions}</div>
      <div className="flex items-center gap-2">
        <SearchBox value={text} onChange={setText} placeholder={t('ค้นหาในตาราง', 'Search rows')} /><Count value={data.total} />
        <Button active={schema} onClick={() => setSchema(!schema)}>{t('โครงสร้าง', 'Schema')}</Button>
      </div>
      {!!info?.unknownFields && <span className="text-amber-300">{t(`มี ${info.unknownFields} ค่าที่ไม่อยู่ในโครงสร้าง`, `${info.unknownFields} values are not in the schema`)}</span>}
      <div className="flex min-h-0 flex-1 gap-2">
        {data.error ? <Note error>{data.error}</Note> : data.loading ? <Spinner /> : !data.total ? <Note>{t('ไม่มีแถว', 'No rows')}</Note>
          : <Grid columns={columns} data={data} selected={selected} onSelect={setSelected} />}
        {(schema || row) && <pre className="w-80 shrink-0 overflow-auto rounded-lg bg-card p-2.5 font-mono text-[11px] whitespace-pre-wrap break-words text-neutral-300">{schema ? info?.schema : JSON.stringify(row, null, 2)}</pre>}
      </div>
    </div>
  )
}

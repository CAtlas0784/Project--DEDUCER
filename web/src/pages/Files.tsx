import { useMemo, useState } from 'react'
import { Download } from 'lucide-react'
import type { PageProps } from '@/App'
import {
  get, request, send,
  type ExportResult, type FileItem, type Page as Paging, type PatchInfo,
} from '@/lib/api'
import { useDebounced, useLoad, usePaged } from '@/lib/hooks'
import { useLang } from '@/lib/lang'
import { baseName, bytes, errorText, num } from '@/lib/util'
import { Badge, Button, Count, Grid, Input, Note, Page, Panel, PatchBadges, SearchBox, Select, Spinner, toast, type Column } from '@/ui'
import AssetInspectorPanel from '@/ui/AssetInspectorPanel'

/** Shared by the pages that offer an export button. */
export function useExport() {
  const { t } = useLang()
  const [busy, setBusy] = useState(false)
  /** The last file written, so its folder can be opened. */
  const [last, setLast] = useState('')
  const reveal = (path = last) => { send('POST', 'reveal', { path }).catch((error) => toast(errorText(error), true)) }
  const run = async (paths: string[], kind: string, anim?: string) => {
    setBusy(true)
    try {
      const r = await send<ExportResult>('POST', 'export', { paths, kind, anim })
      if (r.written.length) {
        const file = r.written[0]
        setLast(file)
        toast(t(`ส่งออก ${num(r.written.length)} ไฟล์แล้ว`, `Exported ${num(r.written.length)} files`), false, { label: t('เปิดที่เก็บ', 'Show in folder'), run: () => reveal(file) })
      }
      if (r.errors.length) toast(`${t('ส่งออกไม่ได้', 'Failed')} ${num(r.errors.length)}: ${r.errors[0].path}: ${r.errors[0].error}`, true)
    } catch (error) { toast(errorText(error), true) }
    setBusy(false)
  }
  return { busy, run, last, reveal }
}

export default function Files({ params }: PageProps) {
  const { t } = useLang()
  const [text, setText] = useState(params.get('q') ?? '')
  const [dirText, setDir] = useState('')
  const [extText, setExt] = useState('')
  const [patch, setPatch] = useState('')
  const [selected, setSelected] = useState<FileItem | null>(null)
  const [marked, setMarked] = useState<ReadonlySet<string>>(new Set())
  const q = useDebounced(text), dir = useDebounced(dirText), ext = useDebounced(extText.replace(/^\./, ''))
  const patches = useLoad((signal) => get<PatchInfo[]>('patches', {}, signal), [])
  const exporter = useExport()
  const data = usePaged<FileItem>((offset, limit, signal) => get<Paging<FileItem>>('files', { q, dir, ext, patch, offset, limit }, signal), [q, dir, ext, patch])
  const columns = useMemo<Column<FileItem>[]>(() => [
    { key: 'mark', label: '', width: 34, render: (f) => <input type="checkbox" aria-label={f.path} checked={marked.has(f.path)} onClick={(e) => e.stopPropagation()} onChange={() => setMarked((s) => {
      const next = new Set(s)
      if (!next.delete(f.path)) next.add(f.path)
      return next
    })} /> },
    { key: 'name', label: t('ชื่อ', 'Name'), width: 240, render: (f) => <span title={f.path}>{baseName(f.path)}</span> },
    { key: 'size', label: t('ขนาด', 'Size'), width: 80, render: (f) => bytes(f.size) },
    { key: 'patch', label: t('แพตช์', 'Patch'), width: 200, render: (f) => <PatchBadges patches={f.patches} /> },
    { key: 'dir', label: t('โฟลเดอร์', 'Folder'), width: 460, render: (f) => <span className="text-neutral-500">{f.path.slice(0, f.path.lastIndexOf('/'))}</span> },
  ], [marked, t])
  return (
    <Page title={t('ไฟล์', 'Files')} actions={<>
      <Count value={data.total} />
      {marked.size > 0 && <><Button variant="ghost" onClick={() => setMarked(new Set())}>{t('ล้างที่เลือก', 'Clear selection')}</Button>
        <Button variant="primary" loading={exporter.busy} icon={<Download />} onClick={() => void exporter.run([...marked], 'raw')}>{t('ส่งออก', 'Export')} {num(marked.size)}</Button></>}
    </>}>
      <div className="flex min-w-0 flex-1 flex-col gap-2">
        <div className="flex gap-2">
          <SearchBox value={text} onChange={setText} placeholder={t('ค้นหาไฟล์', 'Search files')} />
          <Input className="!w-44" value={dirText} onChange={(e) => setDir(e.target.value)} placeholder={t('โฟลเดอร์', 'Folder')} aria-label={t('โฟลเดอร์', 'Folder')} />
          <Input className="!w-24" value={extText} onChange={(e) => setExt(e.target.value)} placeholder={t('นามสกุล', 'Type')} aria-label={t('นามสกุล', 'Type')} />
          <Select className="!h-8" value={patch} onChange={(e) => setPatch(e.target.value)} aria-label={t('แพตช์', 'Patch')}>
            <option value="">{t('ทุกแพตช์', 'All patches')}</option>
            {patches.data?.map((p) => <option key={p.patch} value={p.patch}>{p.version}</option>)}
          </Select>
        </div>
        {data.loading ? <Spinner /> : !data.total && !data.error ? <Note>{t('ไม่พบไฟล์', 'No files found')}</Note>
          : <Grid columns={columns} data={data} onSelect={(i) => setSelected(data.row(i) ?? null)} isSelected={(f) => f.path === selected?.path} />}
      </div>
      {selected && (
        <FilesInspector
          key={selected.path}
          file={selected}
          exporter={exporter}
          onNavigate={(nextPath) => setSelected({ path: nextPath, size: 0, ext: nextPath.split('.').pop() ?? '', patches: [] })}
        />
      )}
    </Page>
  )
}

const textTypes = new Set(['json', 'csv', 'ini', 'txt', 'xml', 'proto', 'lua', 'md', 'html', 'js', 'css', 'uplugin', 'uproject'])
const limit = 4 << 20

function hex(data: Uint8Array) {
  const lines: string[] = []
  for (let i = 0; i < Math.min(data.length, 4096); i += 16) {
    const row = [...data.subarray(i, i + 16)]
    lines.push(`${i.toString(16).padStart(6, '0')}  ${row.map((b) => b.toString(16).padStart(2, '0')).join(' ').padEnd(47)}  ${row.map((b) => (b > 31 && b < 127 ? String.fromCharCode(b) : '.')).join('')}`)
  }
  return lines.join('\n')
}

function decode(data: Uint8Array) {
  if (data[0] === 0xff && data[1] === 0xfe) return new TextDecoder('utf-16le').decode(data)
  return new TextDecoder().decode(data)
}

function FilesInspector({
  file,
  exporter,
  onNavigate,
}: {
  file: FileItem
  exporter: ReturnType<typeof useExport>
  onNavigate: (nextPath: string) => void
}) {
  const { t } = useLang()
  const [patch, setPatch] = useState('')
  const name = baseName(file.path)
  const tooBig = file.size > limit
  const legacyContent = useLoad(patch === '' || tooBig ? null : async (signal) => {
    const data = new Uint8Array(await (await request('raw', { path: file.path, patch }, { signal })).arrayBuffer())
    return textTypes.has(file.ext) ? decode(data).slice(0, 300_000) : hex(data)
  }, [file.path, file.ext, patch, tooBig])

  if (patch === '') {
    return (
      <div className="flex shrink-0 flex-col gap-1.5">
        {file.patches.length > 1 && (
          <Select aria-label={t('แพตช์', 'Patch')} value={patch} onChange={(e) => setPatch(e.target.value)}>
            <option value="">{t('เวอร์ชันล่าสุด (On-Demand Inspector)', 'Latest (On-Demand Inspector)')}</option>
            {file.patches.map((p) => <option key={`${p.patch}${p.package}`} value={p.patch}>{p.patch ? p.version : 'base'}</option>)}
          </Select>
        )}
        <AssetInspectorPanel
          path={file.path}
          patches={file.patches}
          exporter={exporter}
          onNavigateAsset={onNavigate}
        />
      </div>
    )
  }

  return (
    <Panel className="w-96 shrink-0">
      <div className="break-all" title={file.path}>{name} <Badge>{bytes(file.size)}</Badge></div>
      <div className="flex flex-wrap gap-1.5">
        <Button loading={exporter.busy} icon={<Download />} onClick={() => void exporter.run([file.path], 'raw')}>{t('ส่งออก', 'Export')}</Button>
        <Select aria-label={t('แพตช์', 'Patch')} value={patch} onChange={(e) => setPatch(e.target.value)}>
          <option value="">{t('ล่าสุด', 'Latest')}</option>
          {file.patches.map((p) => <option key={`${p.patch}${p.package}`} value={p.patch}>{p.patch ? p.version : 'base'}</option>)}
        </Select>
      </div>
      {tooBig ? <Note>{t('ไฟล์ใหญ่เกินจะแสดง ส่งออกแทนได้', 'Too big to preview; export it instead')}</Note>
        : legacyContent.loading ? <Spinner /> : legacyContent.error ? <Note error>{legacyContent.error}</Note>
          : <pre className="min-h-0 flex-1 overflow-auto rounded-lg bg-well p-2 font-mono text-[10px] leading-4 text-neutral-300">{legacyContent.data}</pre>}
    </Panel>
  )
}

import { useMemo, useState } from 'react'
import { Download, FolderOpen, KeyRound, Trash2 } from 'lucide-react'
import type { PageProps } from '@/App'
import { get, send, type ContainerRecord, type ContainerScanSummary, type KeyDiscoveryIssue, type KeyMappingSummary, type PipelineHistoryEntry } from '@/lib/api'
import { listPaged, useDebounced, useLoad } from '@/lib/hooks'
import { useLang } from '@/lib/lang'
import { bytes, errorText, num } from '@/lib/util'
import { Badge, Button, Count, Grid, Note, Page, Panel, SearchBox, Select, Spinner, Tabs, toast, type Column } from '@/ui'

export default function Diagnostics({ params }: PageProps) {
  const { t } = useLang()
  const [tab, setTab] = useState<'containers' | 'keys' | 'logs'>('containers')
  const [text, setText] = useState(params.get('q') ?? '')
  const [fileType, setFileType] = useState('')
  const [keyStatus, setKeyStatus] = useState('')
  const [selected, setSelected] = useState<ContainerRecord | null>(null)
  const [busy, setBusy] = useState(false)
  const [lastReport, setLastReport] = useState('')
  const q = useDebounced(text)

  const containers = useLoad((signal) => get<{ summary: ContainerScanSummary | null; total: number; items: ContainerRecord[] }>(
    'containers', { q, fileType, keyStatus, limit: 2000 }, signal), [q, fileType, keyStatus])
  const keys = useLoad((signal) => get<{ mappings: KeyMappingSummary[]; issues: KeyDiscoveryIssue[] }>('keys', {}, signal), [tab])
  const history = useLoad((signal) => get<PipelineHistoryEntry[]>('pipeline/history', {}, signal), [tab])
  const logs = useLoad((signal) => get<string[]>('pipeline/logs', {}, signal), [tab])

  const containerCols = useMemo<Column<ContainerRecord>[]>(() => [
    { key: 'name', label: 'Container', width: 270, render: (c) => <span title={c.containerPath ?? ''}>{c.containerName}</span> },
    { key: 'type', label: t('ชนิด', 'Type'), width: 95, render: (c) => <Badge>{c.fileType === 'UtocUcas' ? '.utoc/.ucas' : c.fileType === 'Pak' ? '.pak' : 'unknown'}</Badge> },
    { key: 'size', label: t('ขนาด', 'Size'), width: 85, render: (c) => (c.fileSizeBytes != null ? bytes(c.fileSizeBytes) : '–') },
    { key: 'guid', label: 'Key GUID', width: 150, render: (c) => <span className="font-mono text-[10px] text-neutral-400">{c.keyGuid ? `${c.keyGuid.slice(0, 13)}…` : '–'}</span> },
    { key: 'keyStatus', label: 'Key', width: 145, render: (c) => <Badge tone={c.keyStatus === 'KEY_VALIDATED' || c.keyStatus === 'NOT_REQUIRED' ? 'green' : 'red'}>{c.keyStatus}</Badge> },
    { key: 'indexStatus', label: 'Index', width: 135, render: (c) => <Badge tone={c.indexStatus === 'READABLE' ? 'green' : 'amber'}>{c.indexStatus}</Badge> },
    { key: 'known', label: 'TSV', width: 70, render: (c) => num(c.knownPathCount) },
    { key: 'pkgs', label: 'Packages', width: 80, render: (c) => (c.packageCount != null ? num(c.packageCount) : c.fileCount != null ? num(c.fileCount) : '–') },
  ], [t])

  const keyCols = useMemo<Column<KeyMappingSummary>[]>(() => [
    { key: 'guid', label: 'Key GUID', width: 290, render: (k) => <span className="font-mono text-[11px]">{k.formattedGuid}</span> },
    { key: 'source', label: t('แหล่งที่มา', 'Source'), width: 210, render: (k) => k.sourceName },
    { key: 'status', label: t('สถานะ', 'Status'), width: 165, render: (k) => <Badge tone={k.status === 'KEY_VALIDATED' ? 'green' : k.status === 'KEY_FOUND_UNVALIDATED' ? 'blue' : 'red'}>{k.status}</Badge> },
    { key: 'count', label: 'Containers', width: 85, render: (k) => num(k.containerNames.length) },
    {
      key: 'action', label: '', width: 80, render: (k) => k.removable ? (
        <Button variant="danger" icon={<Trash2 />} onClick={(e) => {
          e.stopPropagation()
          void removeKey(k.guid)
        }} />
      ) : null,
    },
  ], [t])

  const removeKey = async (guid: string) => {
    try {
      await send('DELETE', 'keys', undefined, { guid })
      toast(t('ลบคีย์ออกจาก Keystore แล้ว', 'Removed stored key mapping'))
      keys.reload()
      containers.reload()
    } catch (e) { toast(errorText(e), true) }
  }

  const exportReport = async () => {
    setBusy(true)
    try {
      const res = await send<{ jsonPath: string; markdownPath: string }>('POST', 'pipeline/report')
      setLastReport(res.markdownPath)
      toast(t('สร้าง Diagnostic Report (Redacted) แล้ว', 'Exported redacted diagnostic report'))
    } catch (e) { toast(errorText(e), true) }
    setBusy(false)
  }

  return (
    <Page
      title={t('วิเคราะห์เชิงลึก (Diagnostics)', 'Advanced Diagnostics')}
      actions={
        <>
          <Tabs value={tab} onChange={setTab} items={[
            ['containers', `${t('Containers', 'Containers')} (${num(containers.data?.total ?? 0)})`],
            ['keys', `${t('Key GUID Mapping', 'Key GUID Mapping')} (${num(keys.data?.mappings.length ?? 0)})`],
            ['logs', t('ประวัติและ Logs', 'History & Logs')],
          ]} />
          <Button icon={<Download />} loading={busy} onClick={() => void exportReport()}>
            {t('ส่งออก Report', 'Export Report')}
          </Button>
          {lastReport && (
            <Button icon={<FolderOpen />} onClick={() => void send('POST', 'reveal', { path: lastReport })}>
              {t('เปิดไฟล์ Report', 'Show report')}
            </Button>
          )}
        </>
      }
    >
      {tab === 'containers' && (
        <>
          <div className="flex min-w-0 flex-1 flex-col gap-2">
            <div className="flex flex-wrap items-center gap-2">
              <SearchBox value={text} onChange={setText} placeholder={t('ค้นหา Container, Package หรือ Key GUID', 'Search container, package or Key GUID')} />
              <Select className="!h-8" value={fileType} onChange={(e) => setFileType(e.target.value)}>
                <option value="">{t('ทุกชนิดไฟล์', 'All types')}</option>
                <option value="Pak">.pak</option>
                <option value="UtocUcas">.utoc/.ucas</option>
              </Select>
              <Select className="!h-8" value={keyStatus} onChange={(e) => setKeyStatus(e.target.value)}>
                <option value="">{t('ทุกสถานะคีย์', 'All key statuses')}</option>
                {['NOT_REQUIRED', 'KEY_VALIDATED', 'KEY_MISSING', 'KEY_INVALID', 'KEY_VALIDATION_UNKNOWN'].map((s) => <option key={s} value={s}>{s}</option>)}
              </Select>
              <Count value={containers.data?.total ?? 0} />
            </div>
            {containers.error ? <Note error>{containers.error}</Note> : !containers.data ? <Spinner />
              : containers.data.items.length === 0 ? <Note>{t('ไม่พบ Container', 'No containers found')}</Note>
                : <Grid columns={containerCols} data={listPaged(containers.data.items)} onSelect={(i) => setSelected(containers.data!.items[i])} isSelected={(c) => c.containerName === selected?.containerName} />}
          </div>
          {selected && (
            <Panel className="w-88 shrink-0 !gap-2.5 overflow-y-auto">
              <div className="font-semibold break-all">{selected.containerName}</div>
              <div className="flex flex-wrap gap-1.5">
                <Badge>{selected.fileType}</Badge>
                <Badge tone={selected.keyStatus === 'KEY_VALIDATED' || selected.keyStatus === 'NOT_REQUIRED' ? 'green' : 'red'}>{selected.keyStatus}</Badge>
                <Badge tone={selected.indexStatus === 'READABLE' ? 'green' : 'amber'}>{selected.indexStatus}</Badge>
              </div>
              <div className="flex flex-col gap-1 rounded-lg bg-well p-2.5 text-[11px]">
                <span className="text-neutral-500">Key GUID</span>
                <span className="font-mono break-all text-neutral-200">{selected.keyGuid ?? '–'}</span>
                <span className="mt-1 text-neutral-500">{t('แหล่งคีย์ (ไม่แสดงค่าคีย์)', 'Key source (value never shown)')}</span>
                <span className="text-neutral-300">{selected.keySource}</span>
                <span className="mt-1 text-neutral-500">{t('ไฟล์ร่วมชุด', 'Companion files')}</span>
                <span className="font-mono break-all text-neutral-400">{selected.companionFiles.join(', ') || '–'}</span>
                <span className="mt-1 text-neutral-500">Payload / Extraction</span>
                <span className="text-neutral-300">{selected.payloadStatus} / {selected.extractionStatus}</span>
                {selected.error && <span className="mt-1 text-rose-300">{selected.error}</span>}
              </div>
              <div className="text-[11px] font-semibold text-neutral-400">{t('หลักฐานที่ตรวจเจอ', 'Evidence')}</div>
              <ul className="flex flex-col gap-1 text-[11px] text-neutral-300">
                {selected.evidence.map((ev, i) => <li key={i} className="rounded bg-well px-2 py-1">{ev}</li>)}
              </ul>
            </Panel>
          )}
        </>
      )}

      {tab === 'keys' && (
        <Panel className="flex-1">
          <div className="flex items-center gap-2 text-neutral-300">
            <KeyRound className="size-4 text-amber-300" />
            <span>{t('ความสัมพันธ์ Key GUID → แหล่งคีย์ที่อนุญาต (ซ่อนค่าคีย์ลับทั้งหมด)', 'Key GUID → authorized key source mappings (secret key material is never displayed)')}</span>
          </div>
          {keys.data?.issues && keys.data.issues.length > 0 && (
            <div className="flex flex-col gap-1">
              {keys.data.issues.map((iss, i) => (
                <div key={i} className="rounded bg-rose-950/40 px-2.5 py-1.5 text-[11px] text-rose-200">[{iss.sourceName}] {iss.status}: {iss.message}</div>
              ))}
            </div>
          )}
          {keys.error ? <Note error>{keys.error}</Note> : !keys.data ? <Spinner />
            : keys.data.mappings.length === 0 ? <Note>{t('ยังไม่พบ Key GUID mapping', 'No Key GUID mappings found')}</Note>
              : <Grid columns={keyCols} data={listPaged(keys.data.mappings)} />}
        </Panel>
      )}

      {tab === 'logs' && (
        <div className="flex min-h-0 flex-1 flex-col gap-2.5">
          <Panel className="max-h-56">
            <div className="font-semibold text-neutral-200">{t('ประวัติการรัน Pipeline', 'Pipeline Run History')}</div>
            <div className="min-h-0 flex-1 overflow-auto">
              {(history.data?.length ?? 0) === 0 ? <Note>{t('ยังไม่มีประวัติ', 'No run history yet')}</Note> : (
                <div className="flex flex-col gap-1">
                  {history.data!.map((h) => (
                    <div key={h.runId} className="flex flex-wrap items-center gap-2 rounded bg-well px-2.5 py-1.5 text-[11px]">
                      <Badge tone={h.finalState === 'COMPLETED' ? 'green' : 'amber'}>{h.finalState}</Badge>
                      <span className="font-mono text-neutral-400">{h.build}</span>
                      <span>{h.scope}</span>
                      <span className="flex-1 truncate text-neutral-300">{h.summaryMessage}</span>
                    </div>
                  ))}
                </div>
              )}
            </div>
          </Panel>
          <Panel className="flex-1">
            <div className="font-semibold text-neutral-200">{t('บันทึกการทำงาน (ซ่อนคีย์ลับแล้ว)', 'Redacted Pipeline Logs')}</div>
            <pre className="min-h-0 flex-1 overflow-auto rounded-lg bg-well p-2.5 font-mono text-[11px] leading-5 text-neutral-300">
              {(logs.data ?? []).join('\n') || t('ไม่มีบันทึก', 'No log entries')}
            </pre>
          </Panel>
        </div>
      )}
    </Page>
  )
}

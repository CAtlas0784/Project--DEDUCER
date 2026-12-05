import { useMemo, useState } from 'react'
import { Download, FolderOpen, KeyRound, Trash2 } from 'lucide-react'
import type { PageProps } from '@/App'
import {
  get, send,
  type ContainerRecord, type ContainerScanSummary, type FileAccountingSummary,
  type KeyCoverageSummary, type KeyDiscoveryIssue, type KeyMappingSummary, type KeyProviderReport,
  type MissingGuidRecord, type PeBinaryInspection, type PipelineHistoryEntry, type PipelineStatus,
} from '@/lib/api'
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
  const keys = useLoad((signal) => get<{
    mappings: KeyMappingSummary[]; issues: KeyDiscoveryIssue[]; coverage?: KeyCoverageSummary | null; providers?: KeyProviderReport[]
    executableInspections?: PeBinaryInspection[]; missingGuids?: MissingGuidRecord[]
  }>('keys', {}, signal), [tab])
  const pipelineStatus = useLoad((signal) => get<PipelineStatus>('pipeline/status', {}, signal), [tab])
  const history = useLoad((signal) => get<PipelineHistoryEntry[]>('pipeline/history', {}, signal), [tab])
  const logs = useLoad((signal) => get<string[]>('pipeline/logs', {}, signal), [tab])

  const containerCols = useMemo<Column<ContainerRecord>[]>(() => [
    { key: 'name', label: 'Container', width: 250, render: (c) => <span title={c.containerPath ?? ''}>{c.containerName}{c.isDuplicateArchive ? ' (dup)' : ''}</span> },
    { key: 'type', label: t('ชนิด', 'Type'), width: 95, render: (c) => <Badge>{c.fileType === 'UtocUcas' ? '.utoc/.ucas' : c.fileType === 'Pak' ? '.pak' : 'unknown'}</Badge> },
    { key: 'size', label: t('ขนาด', 'Size'), width: 85, render: (c) => (c.fileSizeBytes != null ? bytes(c.fileSizeBytes) : '–') },
    { key: 'guid', label: 'Key GUID', width: 145, render: (c) => <span className="font-mono text-[10px] text-neutral-400">{c.keyGuid ? `${c.keyGuid.slice(0, 13)}…` : '–'}</span> },
    { key: 'keyStatus', label: 'Key', width: 135, render: (c) => <Badge tone={c.keyStatus === 'KEY_VALIDATED' || c.keyStatus === 'NOT_REQUIRED' ? 'green' : 'red'}>{c.keyStatus}</Badge> },
    { key: 'indexStatus', label: 'Index', width: 130, render: (c) => <Badge tone={c.indexStatus === 'READABLE' ? 'green' : 'amber'}>{c.indexStatus}</Badge> },
    { key: 'ext', label: 'Extracted', width: 85, render: (c) => (c.extractedCount > 0 ? `${num(c.verifiedCount)}/${num(c.extractedCount)}` : '–') },
    { key: 'pkgs', label: 'Packages', width: 75, render: (c) => (c.packageCount != null ? num(c.packageCount) : c.fileCount != null ? num(c.fileCount) : '–') },
  ], [t])

  const keyCols = useMemo<Column<KeyMappingSummary>[]>(() => [
    { key: 'guid', label: 'Key GUID', width: 245, render: (k) => <span className="font-mono text-[11px]">{k.formattedGuid}</span> },
    { key: 'origin', label: t('ต้นกำเนิด', 'Origin'), width: 175, render: (k) => <Badge tone={k.origin === 'AUTHORIZED_PROVIDER' || k.origin === 'EXECUTABLE_STATIC_ANALYSIS' ? 'green' : k.origin === 'MANUALLY_PROVIDED' || k.origin === 'CONFIG_IMPORTED' ? 'blue' : 'plain'}>{k.origin ?? 'NONE'}</Badge> },
    { key: 'source', label: t('แหล่งที่มา', 'Source'), width: 170, render: (k) => <span title={k.provenanceDetail ?? k.sourceName}>{k.sourceName}</span> },
    { key: 'status', label: t('สถานะ', 'Status'), width: 155, render: (k) => <Badge tone={k.status === 'KEY_VALIDATED' ? 'green' : k.status === 'KEY_FOUND_UNVALIDATED' ? 'blue' : 'red'}>{k.validationState ?? k.status}</Badge> },
    { key: 'sourcesCount', label: 'Sources', width: 70, render: (k) => num(k.candidateSourceCount ?? (k.sourceName === 'None' ? 0 : 1)) },
    { key: 'count', label: 'Containers', width: 80, render: (k) => num(k.containerNames.length) },
    { key: 'evidence', label: t('หลักฐาน', 'Validation evidence'), width: 220, render: (k) => <span className="truncate text-[11px] text-neutral-400" title={k.validationEvidence ?? k.statusReason ?? ''}>{k.validationEvidence ?? k.statusReason ?? '–'}</span> },
    {
      key: 'action', label: '', width: 65, render: (k) => k.removable ? (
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

  const summary = containers.data?.summary
  const cov = keys.data?.coverage
  const accounting: FileAccountingSummary | null | undefined = pipelineStatus.data?.fileAccounting
  const peList = keys.data?.executableInspections ?? []
  const missingList = keys.data?.missingGuids ?? []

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
            {summary && (
              <div className="grid grid-cols-2 gap-2 text-[11px] lg:grid-cols-4">
                <div className="rounded-lg bg-card px-3 py-2">
                  <div className="text-neutral-500">{t('ไฟล์จริงบนดิสก์ (Physical)', 'Physical archive files')}</div>
                  <div className="font-mono font-semibold text-white">{num(summary.physicalArchiveFiles ?? 0)} ({num(summary.physicalPakFiles ?? 0)} pak · {num(summary.physicalUtocFiles ?? 0)} utoc · {num(summary.physicalUcasFiles ?? 0)} ucas)</div>
                </div>
                <div className="rounded-lg bg-card px-3 py-2">
                  <div className="text-neutral-500">{t('VFS Readers', 'VFS Readers')}</div>
                  <div className="font-mono font-semibold text-white">{num((summary.vfsPakReaders ?? 0) + (summary.vfsUtocReaders ?? 0))} ({num(summary.vfsPakReaders ?? 0)} pak · {num(summary.vfsUtocReaders ?? 0)} utoc)</div>
                </div>
                <div className="rounded-lg bg-card px-3 py-2">
                  <div className="text-neutral-500">{t('Logical Containers', 'Logical Containers')}</div>
                  <div className="font-mono font-semibold text-white">{num(summary.totalContainers)} ({num(summary.uniqueContainerNames ?? summary.totalContainers)} unique · {num(summary.duplicateContainers ?? 0)} dup)</div>
                </div>
                <div className="rounded-lg bg-card px-3 py-2">
                  <div className="text-neutral-500">{t('ชุดที่ล็อก (.pak / .utoc)', 'Locked (.pak / .utoc)')}</div>
                  <div className="font-mono font-semibold text-amber-300">{num(summary.waitingForKeyContainers)} ({num(summary.lockedPakContainers)} pak · {num(summary.lockedUtocContainers)} utoc)</div>
                </div>
              </div>
            )}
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
                : <Grid columns={containerCols} data={listPaged(containers.data.items)} onSelect={(i) => setSelected(containers.data!.items[i])} isSelected={(c) => c.containerName === selected?.containerName && c.containerPath === selected?.containerPath} />}
          </div>
          {selected && (
            <Panel className="w-88 shrink-0 !gap-2.5 overflow-y-auto">
              <div className="font-semibold break-all">{selected.containerName}</div>
              <div className="flex flex-wrap gap-1.5">
                <Badge>{selected.fileType}</Badge>
                <Badge tone={selected.keyStatus === 'KEY_VALIDATED' || selected.keyStatus === 'NOT_REQUIRED' ? 'green' : 'red'}>{selected.keyStatus}</Badge>
                <Badge tone={selected.indexStatus === 'READABLE' ? 'green' : 'amber'}>{selected.indexStatus}</Badge>
                {selected.isDuplicateArchive && <Badge tone="amber">Duplicate Copy</Badge>}
              </div>
              <div className="flex flex-col gap-1 rounded-lg bg-well p-2.5 text-[11px]">
                <span className="text-neutral-500">Key GUID</span>
                <span className="font-mono break-all text-neutral-200">{selected.keyGuid ?? '–'}</span>
                <span className="mt-1 text-neutral-500">{t('แหล่งคีย์ (ไม่แสดงค่าคีย์)', 'Key source (value never shown)')}</span>
                <span className="text-neutral-300">{selected.keySource}</span>
                <span className="mt-1 text-neutral-500">{t('ไฟล์ร่วมชุด', 'Companion files')} ({num(selected.physicalFileCount ?? selected.companionFiles.length)})</span>
                <span className="font-mono break-all text-neutral-400">{selected.companionFiles.join(', ') || '–'}</span>
                <span className="mt-1 text-neutral-500">Payload / Extraction</span>
                <span className="text-neutral-300">{selected.payloadStatus} / {selected.extractionStatus} ({num(selected.verifiedCount)}/{num(selected.extractedCount)} verified)</span>
                {selected.validationEvidence && (
                  <>
                    <span className="mt-1 text-neutral-500">Validation evidence</span>
                    <span className="text-emerald-300">{selected.validationEvidence}</span>
                  </>
                )}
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
        <Panel className="flex-1 !gap-3">
          {cov && (
            <div className="flex flex-wrap items-center justify-between gap-2 rounded-lg bg-well p-3 text-[12px]">
              <div className="flex flex-wrap items-center gap-2">
                <Badge tone={cov.isAllKeysComplete ? 'green' : 'amber'}>{cov.completionGate}</Badge>
                <span className="font-mono font-semibold text-white">{num(cov.validatedGuidCount)} / {num(cov.expectedGuidCount)} ({cov.coveragePercent}%)</span>
                <span className="text-neutral-300">
                  {t('อัตโนมัติ', 'Auto')}: <strong className="text-white">{num(cov.automaticallyDiscoveredValidatedCount ?? 0)}</strong> · {t('ผู้ใช้', 'Manual')}: <strong className="text-sky-300">{num(cov.manuallyProvidedValidatedCount ?? 0)}</strong> · {t('คอนฟิก', 'Config')}: <strong className="text-sky-200">{num(cov.configImportedValidatedCount ?? 0)}</strong>
                </span>
                <span className="text-neutral-400">
                  Missing: {num(cov.missingKeyGuidCount)} · Invalid/Rejected: {num(cov.invalidKeyGuidCount + (cov.staticCandidatesRejectedCount ?? 0))} · Unverified: {num(cov.candidateUnverifiedGuidCount)}
                </span>
              </div>
              <span className="text-[11px] text-neutral-400">Providers ok/fail: {cov.providerSuccessCount}/{cov.providerFailureCount}</span>
            </div>
          )}
          {accounting && (
            <div className="flex flex-col gap-1 rounded-lg border border-edge bg-well/60 px-3 py-2 text-[11px] text-neutral-300">
              <div className="font-medium text-neutral-200">
                {t('การกระทบยอดจำนวนไฟล์ทั้งหมด (Mutually Exclusive)', 'File accounting reconciliation (Mutually Exclusive)')}: Mounted {num(accounting.discoveredUniqueFiles)} = Extracted {num(accounting.mountedExtractedTotal ?? accounting.extractedTotal)} + Unsupported {num(accounting.unsupportedTotal ?? 0)} ({num(accounting.onDemandPreviewableTotal ?? 0)} on-demand / {num(accounting.genuineUnsupportedTotal ?? 0)} no-parser) + Failed {num(accounting.failedTotal)} + Pending {num(accounting.pendingTotal ?? accounting.pendingFullNonCoreFiles)} · Derived +{num(accounting.derivedArtifactsTotal ?? 0)} (Total Ext {num(accounting.extractedTotal)}) · TSV locked {num(accounting.indexedKnownLocked)}
              </div>
              <div className="text-neutral-400">{accounting.reconciliationNote}</div>
            </div>
          )}
          {peList.length > 0 && (
            <div className="flex flex-col gap-1 rounded-lg border border-edge bg-well/60 px-3 py-2 text-[11px]">
              <div className="font-medium text-neutral-200">{t('ผลการสแกน Binary ภายในเครื่อง (Read-only PE Analysis)', 'Static Executable Binary Inspection (Read-only)')}</div>
              {peList.map((pe) => (
                <div key={pe.fileName} className="flex flex-wrap items-center gap-2 text-neutral-300">
                  <Badge tone={pe.isPackedOrProtected ? 'amber' : 'plain'}>{pe.fileName}</Badge>
                  <span>Entropy {pe.maxCodeEntropy.toFixed(3)} · Hits {pe.patternMatches} (Unique {pe.uniqueCandidatesCount})</span>
                  {pe.packedOrProtectedSections.length > 0 && <span className="text-amber-300">[{pe.packedOrProtectedSections.join(', ')}]</span>}
                  <span className="text-neutral-400">{pe.verdict}</span>
                </div>
              ))}
            </div>
          )}
          <div className="flex items-center gap-2 text-neutral-300">
            <KeyRound className="size-4 text-amber-300" />
            <span>{t('ความสัมพันธ์ Key GUID → แหล่งคีย์ที่อนุญาต (ซ่อนค่าคีย์ลับทั้งหมด)', 'Key GUID → authorized key source mappings (secret key material is never displayed)')}</span>
            {missingList.length > 0 && <span className="ml-auto text-[11px] text-amber-300">{t(`Missing GUIDs: ${num(missingList.length)} ชุด (Reports/missing_guids.json)`, `${num(missingList.length)} Missing GUIDs (Reports/missing_guids.json)`)}</span>}
          </div>
          {missingList.length > 0 && (
            <div className="flex flex-col gap-1.5 rounded-lg border border-amber-500/30 bg-amber-500/5 px-3 py-2 text-[11px]">
              <div className="font-medium text-amber-200">
                {t(`Missing Key GUIDs (${num(missingList.length)})`, `Missing Key GUIDs (${num(missingList.length)})`)}
              </div>
              {missingList.map((mg) => (
                <div key={mg.guid} className="flex flex-col gap-1 border-t border-white/[.06] pt-1 text-neutral-300">
                  <div className="flex flex-wrap items-center gap-2">
                    <span className="font-mono text-amber-300">{mg.formattedGuid}</span>
                    <Badge tone="amber">{mg.status}</Badge>
                    <span className="text-neutral-400">{bytes(mg.totalBytes)}</span>
                    {mg.containers.map((c) => (
                      <span key={c.containerName} className="font-mono text-[10px] text-neutral-400">
                        {c.containerName} ({c.packageFolder}{c.unencryptedPackageIds?.length ? ` · TOC IDs: ${c.unencryptedPackageIds.join(', ')}` : ''})
                      </span>
                    ))}
                  </div>
                  {mg.blockerSummary && <div className="text-neutral-400">{mg.blockerSummary}</div>}
                </div>
              ))}
            </div>
          )}
          {keys.data?.providers && keys.data.providers.length > 0 && (
            <div className="flex flex-wrap gap-1.5">
              {keys.data.providers.map((p) => (
                <Badge key={p.providerId} tone={p.status === 'AVAILABLE' ? 'green' : p.status === 'NOT_CONFIGURED' ? 'plain' : 'red'} title={`${p.authorizationScope}: ${p.message ?? ''}`}>
                  {p.providerId}: {p.status} ({num(p.candidatesDiscovered)})
                </Badge>
              ))}
            </div>
          )}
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

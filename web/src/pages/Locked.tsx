import { useMemo, useState } from 'react'
import { AlertTriangle, Check, Copy, FileUp, KeyRound, ShieldAlert, X } from 'lucide-react'
import {
  get, send,
  type AssetAvailabilityStatus, type ContainerRecord, type ContainerScanSummary,
  type KeyImportPreview, type KeyImportResult, type KnownAssetImportPreview, type KnownAssetPage, type KnownAssetRecord,
} from '@/lib/api'
import { go, listPaged, useDebounced, useLoad, usePaged } from '@/lib/hooks'
import { useLang } from '@/lib/lang'
import { bytes, cn, errorText, num } from '@/lib/util'
import { Badge, Button, Count, Grid, Input, Note, Page, Panel, SearchBox, Select, Spinner, Tabs, toast, type Column } from '@/ui'

const statusTone = (s: AssetAvailabilityStatus): 'plain' | 'green' | 'amber' | 'red' | 'blue' => {
  if (s === 'EXTRACTED_VERIFIED' || s === 'PAYLOAD_READABLE') return 'green'
  if (s === 'KEY_MISSING' || s === 'INDEX_LOCKED' || s === 'ERROR' || s === 'CORRUPTED') return 'red'
  if (s === 'FILE_MISSING' || s === 'UNSUPPORTED_FORMAT' || s === 'EXTRACTED_UNVERIFIED') return 'amber'
  return 'blue'
}

const statusLabel = (s: AssetAvailabilityStatus, t: (th: string, en: string) => string) => {
  switch (s) {
    case 'KNOWN_PATH_ONLY': return t('รู้ชื่อแล้ว (ยังไม่ได้เปิดเนื้อหา)', 'Known path, payload not inspected')
    case 'KEY_MISSING': return t('ไม่มีคีย์ที่ใช้ได้', 'Key unavailable')
    case 'INDEX_LOCKED': return t('สารบัญถูกล็อก', 'Index unreadable')
    case 'PAYLOAD_READABLE': return t('เปิดอ่านได้', 'Readable')
    case 'EXTRACTED_VERIFIED': return t('แตกไฟล์และตรวจผ่าน', 'Extraction verified')
    case 'EXTRACTED_UNVERIFIED': return t('แตกไฟล์แล้ว (ไม่มียืนยันรูปแบบ)', 'Extracted (unverified)')
    case 'FILE_MISSING': return t('ไม่พบไฟล์แพ็กเกจบนดิสก์', 'Container file missing')
    default: return s
  }
}

export default function Locked() {
  const { t } = useLang()
  const [tab, setTab] = useState<'known' | 'attention' | 'import'>('known')
  const [text, setText] = useState('')
  const [container, setContainer] = useState('')
  const [category, setCategory] = useState('')
  const [statusFilter, setStatusFilter] = useState('')
  const [selected, setSelected] = useState<KnownAssetRecord | null>(null)
  const [copiedKey, setCopiedKey] = useState('')
  const q = useDebounced(text)

  const knownMeta = useLoad((signal) => get<KnownAssetPage>('known-assets/meta', {}, signal), [])
  const known = usePaged<KnownAssetRecord>(
    (offset, limit, signal) => get<KnownAssetPage>('known-assets', {
      q, container, category, status: statusFilter, offset, limit, facets: offset === 0 ? '1' : undefined,
    }, signal),
    [q, container, category, statusFilter],
  )
  const containers = useLoad((signal) => get<{ summary: ContainerScanSummary | null; total: number; items: ContainerRecord[] }>('containers', { limit: 1000 }, signal), [])

  const copyText = async (value: string, tag: string) => {
    try {
      await navigator.clipboard.writeText(value)
      setCopiedKey(tag)
      setTimeout(() => setCopiedKey(''), 1500)
    } catch { toast(t('คัดลอกไม่สำเร็จ', 'Copy failed'), true) }
  }

  const columns = useMemo<Column<KnownAssetRecord>[]>(() => [
    { key: 'assetName', label: t('ชื่อ Asset', 'Asset'), width: 220, render: (r) => <span title={r.packagePath}>{r.assetName}</span> },
    { key: 'category', label: t('หมวด (อนุมาน)', 'Category'), width: 110, render: (r) => <Badge>{r.category}</Badge> },
    {
      key: 'status', label: t('สถานะ', 'Status'), width: 205, render: (r) => (
        <Badge tone={statusTone(r.status)} title={r.statusReason}>{statusLabel(r.status, t)}</Badge>
      ),
    },
    { key: 'container', label: t('ชุดไฟล์ (Container)', 'Container'), width: 260, render: (r) => <span className="font-mono text-[11px]">{r.containerName}</span> },
    { key: 'path', label: 'Package Path', width: 440, render: (r) => <span className="font-mono text-[11px] text-neutral-400">{r.packagePath}</span> },
  ], [t])

  const meta = knownMeta.data?.metadata
  const facets = knownMeta.data?.facets
  const summary = containers.data?.summary
  const hasFilters = !!(text || container || category || statusFilter)

  return (
    <Page
      title={t('ไฟล์ที่ล็อก & ดัชนีชื่อที่รู้', 'Locked Assets & Known Index')}
      actions={
        <>
          {meta && <span className="text-[11px] text-neutral-400">
            {num(meta.validRows)} {t('ชื่อที่รู้', 'known paths')} · {num(meta.uniqueContainers)} {t('แพ็กใน TSV', 'TSV containers')} · {t('Build', 'Build')} {meta.sourceBuild}
          </span>}
          <Tabs value={tab} onChange={setTab} items={[
            ['known', `${t('ชื่อที่รู้', 'Known assets')} (${num(meta?.validRows ?? 0)})`],
            ['attention', `${t('รายการที่ติดปัญหา / คีย์', 'Needs attention')} (${num(summary?.waitingForKeyContainers ?? 0)})`],
            ['import', t('นำเข้า TSV', 'Import TSV')],
          ]} />
        </>
      }
    >
      <div className="flex min-w-0 flex-1 flex-col gap-2.5">
        {/* Version mismatch alert if TSV build differs from live game */}
        {meta?.versionMismatch && (
          <div className="flex items-center gap-2 rounded-xl border border-amber-500/30 bg-amber-500/10 px-3 py-2 text-amber-200">
            <AlertTriangle className="size-4 shrink-0" />
            <span>{meta.mismatchWarning}</span>
          </div>
        )}

        {tab === 'known' && (
          <>
            {/* Overview strip built strictly from real measured counts */}
            {(meta || summary) && (
              <div className="grid grid-cols-2 gap-2 lg:grid-cols-4">
                <SummaryBox
                  title={t('ชุดที่ล็อกจากการสแกนจริง', 'Locked containers (live scan)')}
                  value={summary ? num(summary.lockedPakContainers + summary.lockedUtocContainers) : '–'}
                  note={summary ? `${num(summary.lockedPakContainers)} .pak + ${num(summary.lockedUtocContainers)} .utoc · ${bytes(summary.lockedBytes)}` : t('ยังไม่ได้สแกน', 'Not scanned')}
                />
                <SummaryBox
                  title={t('ชื่อในดัชนี (TSV)', 'Known paths in TSV')}
                  value={meta ? num(meta.validRows) : '0'}
                  note={meta ? `${num(meta.uniqueContainers)} ${t('ชุดใน TSV (ไม่ใช่ทั้งหมดของเกม)', 'containers in TSV (subset)')}` : t('ยังไม่ได้นำเข้า TSV', 'No TSV imported')}
                />
                <SummaryBox
                  title={t('แหล่งข้อมูลและวันที่', 'Evidence source')}
                  value={meta?.sourceBuild || '–'}
                  note={meta ? `${meta.sourceFilename}${meta.reportDate ? ` · ${meta.reportDate}` : ''}` : '–'}
                />
                <div className="flex flex-col justify-center gap-1 rounded-xl bg-card px-3 py-2">
                  <span className="text-[10px] text-neutral-500">{t('หมวดหลักจาก TSV (อนุมานจาก path)', 'Top inferred categories')}</span>
                  <div className="flex flex-wrap gap-1">
                    {(facets?.categories ?? []).slice(0, 4).map((c) => (
                      <button key={c.name} type="button" onClick={() => setCategory(category === c.name ? '' : c.name)}
                        className={cn('rounded px-1.5 py-0.5 text-[10px]', category === c.name ? 'bg-white text-neutral-950 font-semibold' : 'bg-white/[.07] text-neutral-300 hover:bg-white/[.14]')}>
                        {c.name} {num(c.count)}
                      </button>
                    ))}
                  </div>
                </div>
              </div>
            )}

            {/* Search & filters */}
            <div className="flex flex-wrap items-center gap-2">
              <SearchBox value={text} onChange={setText} placeholder={t('ค้นหา Package Path, ชื่อ Asset, โฟลเดอร์ หรือ Container (เช่น AshleyBoss, Hugin, SeqRes)', 'Search package path, asset, folder or container')} />
              <Select className="!h-8 max-w-52" value={container} onChange={(e) => setContainer(e.target.value)} aria-label="Container">
                <option value="">{t('ทุก Container ใน TSV', 'All containers')}</option>
                {(facets?.containers ?? []).map((c) => <option key={c.name} value={c.name}>{c.name} ({num(c.count)})</option>)}
              </Select>
              <Select className="!h-8" value={category} onChange={(e) => setCategory(e.target.value)} aria-label={t('หมวด', 'Category')}>
                <option value="">{t('ทุกหมวด', 'All categories')}</option>
                {(facets?.categories ?? []).map((c) => <option key={c.name} value={c.name}>{c.name} ({num(c.count)})</option>)}
              </Select>
              <Select className="!h-8" value={statusFilter} onChange={(e) => setStatusFilter(e.target.value)} aria-label={t('สถานะ', 'Status')}>
                <option value="">{t('ทุกสถานะ', 'All statuses')}</option>
                {(facets?.statuses ?? []).map((s) => <option key={s.status} value={s.status}>{s.status} ({num(s.count)})</option>)}
              </Select>
              {hasFilters && (
                <Button variant="ghost" icon={<X />} onClick={() => { setText(''); setContainer(''); setCategory(''); setStatusFilter('') }}>
                  {t('ล้างตัวกรอง', 'Clear')}
                </Button>
              )}
              <Count value={known.total} />
            </div>

            <div className="flex min-h-0 flex-1 gap-2.5">
              <div className="flex min-w-0 flex-1 flex-col">
                {knownMeta.data && !knownMeta.data.loaded ? (
                  <Panel className="flex-1 items-center justify-center">
                    <Note>{t('ยังไม่มีไฟล์ดัชนีชื่อที่ล็อก — นำเข้า locked_known_names.tsv เพื่อค้นหา 57,568 รายการ', 'No Known Asset Index imported yet — import locked_known_names.tsv')}</Note>
                    <Button variant="primary" icon={<FileUp />} onClick={() => setTab('import')}>{t('นำเข้า TSV', 'Import TSV')}</Button>
                  </Panel>
                ) : known.loading ? <Spinner /> : !known.total && !known.error ? (
                  <Note>{t('ไม่พบรายการที่ตรงกับคำค้นหรือตัวกรอง', 'No matching known assets')}</Note>
                ) : (
                  <Grid columns={columns} data={known} onSelect={(i) => setSelected(known.row(i) ?? null)} isSelected={(r) => r.id === selected?.id} />
                )}
              </div>

              {selected && (
                <Panel className="w-88 shrink-0 !gap-3 overflow-y-auto">
                  <div className="font-semibold break-all">{selected.assetName}</div>
                  <div className="flex flex-wrap gap-1.5">
                    <Badge tone={statusTone(selected.status)}>{selected.status}</Badge>
                    <Badge>{selected.category} ({t('อนุมาน', 'inferred')})</Badge>
                    <Badge tone="blue">{selected.sourceBuild}</Badge>
                  </div>
                  <div className="rounded-lg bg-well p-2.5 text-[11px] text-neutral-300">
                    <div className="font-medium text-white">{statusLabel(selected.status, t)}</div>
                    <div className="mt-1 text-neutral-400">{selected.statusReason}</div>
                  </div>
                  <div className="flex flex-col gap-1.5 rounded-lg bg-well p-2.5 text-[11px]">
                    <span className="text-neutral-500">Package Path</span>
                    <span className="font-mono break-all text-neutral-200">{selected.packagePath}</span>
                    <Button icon={copiedKey === 'path' ? <Check /> : <Copy />} onClick={() => void copyText(selected.packagePath, 'path')}>
                      {copiedKey === 'path' ? t('คัดลอกแล้ว', 'Copied') : t('คัดลอก Package Path', 'Copy Package Path')}
                    </Button>
                    <span className="mt-1.5 text-neutral-500">Container</span>
                    <span className="font-mono break-all text-neutral-200">{selected.containerName}</span>
                    <Button icon={copiedKey === 'cont' ? <Check /> : <Copy />} onClick={() => void copyText(selected.containerName, 'cont')}>
                      {copiedKey === 'cont' ? t('คัดลอกแล้ว', 'Copied') : t('คัดลอก Container Name', 'Copy Container Name')}
                    </Button>
                    <span className="mt-1.5 text-neutral-500">{t('หลักฐานอ้างอิง', 'Evidence source')}</span>
                    <span className="text-neutral-300">{selected.evidenceSource}</span>
                  </div>
                  {/* Never render fake thumbnail or preview when content cannot be read */}
                  {selected.status !== 'PAYLOAD_READABLE' && selected.status !== 'EXTRACTED_VERIFIED' && (
                    <div className="rounded-lg border border-white/[.06] p-2.5 text-[11px] text-neutral-400">
                      {t('ไม่สามารถแสดงตัวอย่างหรือเนื้อหาจริงได้ เนื่องจากเปิดเนื้อหาของแพ็กเกจนี้ไม่ได้', 'Preview unavailable: this asset resides in an unreadable container and only its path hash match is known.')}
                    </div>
                  )}
                  <Button onClick={() => go('diagnostics', { q: selected.containerName })}>
                    {t('ตรวจดู Container นี้เชิงลึก', 'Inspect container diagnostics')}
                  </Button>
                </Panel>
              )}
            </div>
          </>
        )}

        {tab === 'attention' && <AttentionTab containers={containers.data?.items ?? []} onUpdated={() => { containers.reload(); knownMeta.reload() }} />}
        {tab === 'import' && <TsvImportTab existingMeta={meta} onImported={() => { knownMeta.reload(); containers.reload(); setTab('known') }} />}
      </div>
    </Page>
  )
}

function AttentionTab({ containers, onUpdated }: { containers: ContainerRecord[]; onUpdated: () => void }) {
  const { t } = useLang()
  const [group, setGroup] = useState<'all' | 'missing_key' | 'index_locked' | 'missing_file' | 'error'>('all')
  const [guidInput, setGuidInput] = useState('')
  const [keyInput, setKeyInput] = useState('')
  const [selectedFilePath, setSelectedFilePath] = useState('')
  const [keyPreview, setKeyPreview] = useState<KeyImportPreview | null>(null)
  const [busy, setBusy] = useState(false)

  const blocked = useMemo(() => containers.filter((c) => {
    if (c.payloadStatus === 'READABLE' && c.indexStatus === 'READABLE') return false
    if (c.indexStatus === 'PARTIAL_METADATA' && c.keyStatus === 'NOT_REQUIRED') return false
    if (group === 'missing_key') return c.keyStatus === 'KEY_MISSING' || c.keyStatus === 'KEY_INVALID' || c.keyStatus === 'KEY_VALIDATION_UNKNOWN'
    if (group === 'index_locked') return c.indexStatus === 'LOCKED' || c.indexStatus === 'PARTIAL_METADATA'
    if (group === 'missing_file') return c.indexStatus === 'FILE_MISSING'
    if (group === 'error') return c.indexStatus === 'CORRUPTED' || c.indexStatus === 'UNSUPPORTED_FORMAT' || c.indexStatus === 'ERROR'
    return true
  }), [containers, group])

  const columns = useMemo<Column<ContainerRecord>[]>(() => [
    { key: 'name', label: 'Container', width: 280, render: (c) => c.containerName },
    { key: 'type', label: t('ชนิด', 'Type'), width: 90, render: (c) => <Badge>{c.fileType === 'UtocUcas' ? '.utoc/.ucas' : c.fileType === 'Pak' ? '.pak' : '?'}</Badge> },
    { key: 'key', label: t('สถานะคีย์', 'Key status'), width: 150, render: (c) => <Badge tone={c.keyStatus === 'KEY_VALIDATED' ? 'green' : 'red'}>{c.keyStatus}</Badge> },
    { key: 'index', label: t('สถานะ Index', 'Index'), width: 140, render: (c) => <Badge tone="amber">{c.indexStatus}</Badge> },
    { key: 'known', label: t('ชื่อที่รู้', 'Known paths'), width: 95, render: (c) => num(c.knownPathCount) },
    { key: 'size', label: t('ขนาด', 'Size'), width: 90, render: (c) => (c.fileSizeBytes ? bytes(c.fileSizeBytes) : '–') },
  ], [t])

  const previewBatch = async (overridePath?: string) => {
    setBusy(true)
    try {
      const res = await send<KeyImportPreview>('POST', 'keys/preview', {
        guid: guidInput || undefined,
        key: overridePath ? undefined : (keyInput || undefined),
        filePath: overridePath ?? (selectedFilePath || undefined),
      })
      setKeyPreview(res)
    } catch (e) { toast(errorText(e), true) }
    setBusy(false)
  }

  const submitKey = async () => {
    setBusy(true)
    try {
      const res = await send<KeyImportResult>('POST', 'keys/import', {
        guid: guidInput || undefined,
        key: selectedFilePath ? undefined : keyInput,
        filePath: selectedFilePath || undefined,
      })
      toast(t(`บันทึกคีย์ที่ได้รับอนุญาตแล้ว (${num(res.importedCount)} รายการ) — กำลังตรวจสอบและแตกไฟล์เพิ่ม`, `Imported ${num(res.importedCount)} key(s) securely — re-validating & resuming`))
      setKeyInput('')
      setSelectedFilePath('')
      setKeyPreview(null)
      onUpdated()
    } catch (e) { toast(errorText(e), true) }
    setBusy(false)
  }

  const pickKeyFile = async () => {
    setBusy(true)
    try {
      const picked = await send<{ path: string | null }>('POST', 'system/pick-file', {
        title: t('เลือกไฟล์ชุดคีย์ที่ได้รับอนุญาต (.json, .txt, .tsv, .csv)', 'Select authorized key bundle (.json, .txt, .tsv, .csv)'),
        filter: 'Key bundles (*.json;*.txt;*.tsv;*.csv)|*.json;*.txt;*.tsv;*.csv|All files (*.*)|*.*',
      })
      if (!picked.path) { setBusy(false); return }
      setSelectedFilePath(picked.path)
      const res = await send<KeyImportPreview>('POST', 'keys/preview', { filePath: picked.path })
      setKeyPreview(res)
    } catch (e) { toast(errorText(e), true) }
    setBusy(false)
  }

  return (
    <div className="flex min-w-0 flex-1 flex-col gap-2.5">
      <Panel className="!gap-2.5 !p-3">
        <div className="flex flex-wrap items-center justify-between gap-2">
          <div className="flex items-center gap-2 font-semibold text-neutral-200">
            <KeyRound className="size-4 text-amber-300" />
            {t('นำเข้าคีย์หรือชุดคีย์แบบ Batch (เข้ารหัสด้วย Windows DPAPI ไม่เขียนลง log)', 'Import authorized key or batch bundle (encrypted via Windows DPAPI, never logged)')}
          </div>
          <Button icon={<FileUp />} loading={busy} onClick={() => void pickKeyFile()}>{t('เลือกไฟล์ชุดคีย์…', 'Choose key bundle…')}</Button>
        </div>
        <div className="flex flex-wrap items-center gap-2">
          <Input className="max-w-72 font-mono" value={guidInput} onChange={(e) => { setGuidInput(e.target.value); setKeyPreview(null) }} placeholder={t('GUID (เว้นว่างถ้าป้อนไฟล์/ชุดคีย์ หรือคีย์หลัก)', 'GUID (blank for batch or primary GUID)')} />
          <Input type="password" className="min-w-64 flex-1 font-mono" value={keyInput} onChange={(e) => { setKeyInput(e.target.value); setSelectedFilePath(''); setKeyPreview(null) }} placeholder={t('วางคีย์ 64 หลัก หรือข้อความชุดคีย์ (JSON / <GUID> <key>)', '64-hex key or batch lines (JSON / <GUID> <key>)')} />
          <Button loading={busy} disabled={!keyInput.trim() && !selectedFilePath} onClick={() => void previewBatch()}>{t('ตรวจพรีวิว', 'Preview')}</Button>
          <Button variant="primary" loading={busy} disabled={!keyInput.trim() && !selectedFilePath} onClick={() => void submitKey()}>{t('บันทึกและตรวจสอบคีย์', 'Save & validate')}</Button>
        </div>
        {selectedFilePath && (
          <div className="text-[11px] text-neutral-400">{t('ไฟล์ที่เลือก', 'Selected bundle')}: <span className="font-mono text-neutral-200">{selectedFilePath}</span></div>
        )}
        {keyPreview && (
          <div className="flex flex-col gap-1.5 rounded-lg bg-well p-2.5 text-[11px]">
            <div className="flex flex-wrap gap-1.5">
              <Badge tone={keyPreview.canImport ? 'green' : 'red'}>{num(keyPreview.uniqueGuidsCount)} {t('GUID ที่ไม่ซ้ำ', 'unique GUIDs')}</Badge>
              <Badge tone="blue">{num(keyPreview.matchingMissingGuidsCount)} {t('ปลดล็อก GUID ที่ขาดอยู่', 'unlock missing GUIDs')}</Badge>
              {keyPreview.duplicateInputCount > 0 && <Badge tone="amber">{num(keyPreview.duplicateInputCount)} {t('ซ้ำ', 'duplicates')}</Badge>}
              {keyPreview.conflictCount > 0 && <Badge tone="red">{num(keyPreview.conflictCount)} {t('คีย์ขัดแย้ง', 'conflicts')}</Badge>}
              <Badge>{t('คาดการณ์ความครอบคลุม', 'Projected coverage')}: {num(keyPreview.projectedValidatedGuidsCount)}/{num(keyPreview.currentExpectedGuidsCount)} ({keyPreview.projectedCoveragePercent}%)</Badge>
            </div>
            {keyPreview.errors.length > 0 && (
              <div className="text-rose-300">{keyPreview.errors.slice(0, 3).join(' · ')}</div>
            )}
          </div>
        )}
      </Panel>

      <div className="flex items-center gap-2">
        <Tabs value={group} onChange={setGroup} items={[
          ['all', t('ทั้งหมดที่ติดปัญหา', 'All blocked')],
          ['missing_key', t('ขาดคีย์', 'Missing key')],
          ['index_locked', t('สารบัญล็อก', 'Index locked')],
          ['missing_file', t('ไฟล์หาย', 'File missing')],
          ['error', t('เสียหาย/ไม่รองรับ', 'Corrupt/Unsupported')],
        ]} />
        <Count value={blocked.length} />
      </div>

      {blocked.length === 0
        ? <Note>{t('ไม่มีรายการที่ติดปัญหาในหมวดนี้', 'No blocked containers in this category')}</Note>
        : <Grid columns={columns} data={listPaged(blocked)} onSelect={(i) => go('diagnostics', { q: blocked[i].containerName })} />}
    </div>
  )
}

function TsvImportTab({ existingMeta, onImported }: { existingMeta?: KnownAssetPage['metadata']; onImported: () => void }) {
  const { t } = useLang()
  const [path, setPath] = useState(existingMeta?.sourcePath ?? '')
  const [sourceBuild, setSourceBuild] = useState('')
  const [preview, setPreview] = useState<KnownAssetImportPreview | null>(null)
  const [busy, setBusy] = useState(false)

  const pickTsv = async () => {
    try {
      const picked = await send<{ path: string | null }>('POST', 'system/pick-file', {
        title: t('เลือกไฟล์ locked_known_names.tsv', 'Select locked_known_names.tsv'),
        filter: 'TSV files (*.tsv;*.txt)|*.tsv;*.txt|All files (*.*)|*.*',
      })
      if (picked.path) {
        setPath(picked.path)
        setPreview(null)
      }
    } catch (e) { toast(errorText(e), true) }
  }

  const analyze = async () => {
    setBusy(true)
    try {
      const res = await send<KnownAssetImportPreview>('POST', 'known-assets/analyze', { path, sourceBuild: sourceBuild || undefined })
      setPreview(res)
    } catch (e) { toast(errorText(e), true) }
    setBusy(false)
  }

  const doImport = async (confirmReplace: boolean) => {
    setBusy(true)
    try {
      await send<KnownAssetImportPreview>('POST', 'known-assets/import', { path, sourceBuild: sourceBuild || undefined, confirmReplace })
      toast(t('นำเข้า Known Asset Index สำเร็จ', 'Imported Known Asset Index'))
      onImported()
    } catch (e) { toast(errorText(e), true) }
    setBusy(false)
  }

  return (
    <Panel className="max-w-3xl !gap-3 !p-4 overflow-y-auto">
      <div className="font-semibold text-white">{t('นำเข้า Known Asset Index (locked_known_names.tsv)', 'Import Known Asset Index (locked_known_names.tsv)')}</div>
      <p className="text-neutral-400">
        {t('รองรับ UTF-8 / BOM, TAB delimiter และ CRLF/LF โดยไม่มี header ระบบจะนำเข้าแบบ atomic เพื่อไม่ให้ดัชนีเดิมเสียหายหากไฟล์ผิดพลาด และไม่แก้ไขไฟล์ต้นฉบับ', 'Supports UTF-8/BOM, TAB delimiter, CRLF/LF (headerless). Atomic import protects any existing index and never modifies your source TSV.')}
      </p>
      <div className="flex flex-wrap gap-2">
        <Input className="min-w-64 flex-1 font-mono" value={path} onChange={(e) => { setPath(e.target.value); setPreview(null) }} placeholder="output/reports/locked_known_names.tsv" />
        <Button icon={<FileUp />} onClick={() => void pickTsv()}>{t('เลือกไฟล์…', 'Browse…')}</Button>
        <Input className="!w-36 font-mono" value={sourceBuild} onChange={(e) => setSourceBuild(e.target.value)} placeholder={t('Build (ถ้าทราบ)', 'Build (optional)')} />
        <Button variant="primary" loading={busy} disabled={!path.trim()} onClick={() => void analyze()}>{t('ตรวจสอบไฟล์ก่อนนำเข้า', 'Analyze TSV')}</Button>
      </div>

      {preview && (
        <div className="flex flex-col gap-2 rounded-xl bg-well p-3">
          {!preview.canImport ? (
            <div className="flex items-center gap-2 text-rose-300"><ShieldAlert className="size-4 shrink-0" />{preview.fatalError}</div>
          ) : (
            <>
              <div className="flex flex-wrap gap-2">
                <Badge tone="green">{num(preview.metadata.validRows)} {t('แถวที่ถูกต้อง', 'valid rows')}</Badge>
                <Badge tone="blue">{num(preview.metadata.uniqueContainers)} {t('แพ็กเกจ', 'containers')}</Badge>
                <Badge>{num(preview.metadata.uniquePackagePaths)} {t('เส้นทาง', 'paths')}</Badge>
                <Badge tone={preview.metadata.duplicateRows ? 'amber' : 'plain'}>{num(preview.metadata.duplicateRows)} {t('ซ้ำ', 'duplicates')}</Badge>
                <Badge tone={preview.metadata.invalidRows ? 'red' : 'plain'}>{num(preview.metadata.invalidRows)} {t('ผิดรูปแบบ', 'invalid')}</Badge>
                <Badge>Build {preview.metadata.sourceBuild}</Badge>
              </div>
              {preview.metadata.versionMismatch && (
                <div className="text-amber-300">{preview.metadata.mismatchWarning}</div>
              )}
              {preview.hasExistingIndex && (
                <div className="text-neutral-400">
                  {t(`มีดัชนีเดิมอยู่แล้ว (${num(preview.existingRecordCount)} รายการ, Build ${preview.existingSourceBuild ?? 'unknown'}) — กดยืนยันเพื่อเขียนทับอย่างปลอดภัย`, `Existing index has ${num(preview.existingRecordCount)} records (Build ${preview.existingSourceBuild ?? 'unknown'}) — confirm to replace atomically.`)}
                </div>
              )}
              <div>
                <Button variant="primary" loading={busy} onClick={() => void doImport(true)}>
                  {preview.hasExistingIndex ? t('ยืนยันนำเข้าและแทนที่ดัชนีเดิม', 'Confirm replace & import') : t('ยืนยันนำเข้า', 'Confirm import')}
                </Button>
              </div>
            </>
          )}
        </div>
      )}
    </Panel>
  )
}

function SummaryBox({ title, value, note }: { title: string; value: string; note: string }) {
  return (
    <div className="flex flex-col gap-0.5 rounded-xl bg-card px-3 py-2">
      <span className="text-[10px] text-neutral-500">{title}</span>
      <span className="font-mono text-base font-semibold text-white">{value}</span>
      <span className="truncate text-[10px] text-neutral-400">{note}</span>
    </div>
  )
}

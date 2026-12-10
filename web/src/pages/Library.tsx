import { useEffect, useMemo, useState } from 'react'
import { CheckCircle2, ExternalLink, FolderOpen, HelpCircle, RotateCcw, ShieldAlert } from 'lucide-react'
import type { PageProps } from '@/App'
import {
  get, send, url,
  type AssetProvenanceSnapshot, type ExtractedAssetRecord, type ExtractedLibraryResponse,
  type FailedExtractionItem, type Page as Paging,
  type UnsupportedExtractionItem, type UnsupportedLibraryResponse,
} from '@/lib/api'
import { go, listPaged, useDebounced, useLoad, usePaged } from '@/lib/hooks'
import { useLang } from '@/lib/lang'
import { baseName, bytes, errorText, num } from '@/lib/util'
import AssetInspectorPanel from '@/ui/AssetInspectorPanel'
import { Badge, Button, Count, Grid, Note, Page, Panel, SearchBox, Select, Spinner, Tabs, toast, type Column } from '@/ui'

export default function Library({ params }: Partial<PageProps> = {}) {
  const { t } = useLang()
  const [tab, setTab] = useState<'extracted' | 'unsupported' | 'failed'>('extracted')
  const [text, setText] = useState('')
  const [category, setCategory] = useState('')
  const [format, setFormat] = useState('')
  const [supportTier, setSupportTier] = useState('')
  const [capability, setCapability] = useState('')
  const [className, setClassName] = useState('')
  const [status, setStatus] = useState('')
  const [selected, setSelected] = useState<ExtractedAssetRecord | null>(null)
  const [detailMode, setDetailMode] = useState<'output' | 'inspect'>('output')
  const [selectedUnsup, setSelectedUnsup] = useState<UnsupportedExtractionItem | null>(null)
  const [selectedFailed, setSelectedFailed] = useState<FailedExtractionItem | null>(null)
  const [inspectOverride, setInspectOverride] = useState<string | null>(null)
  const [badImgPath, setBadImgPath] = useState('')
  const [textPreview, setTextPreview] = useState<{ path: string; content: string; truncated: boolean } | null>(null)
  const q = useDebounced(text)

  const inspectParam = params?.get('inspect') ?? ''
  useEffect(() => {
    if (!inspectParam) return
    setTab('unsupported')
    setInspectOverride(inspectParam)
  }, [inspectParam])

  const extracted = usePaged<ExtractedAssetRecord>(
    (offset, limit, signal) => get<ExtractedLibraryResponse>('library/extracted', { q, category, format, status, offset, limit }, signal),
    [q, category, format, status],
  )
  const unsupported = usePaged<UnsupportedExtractionItem>(
    (offset, limit, signal) => get<UnsupportedLibraryResponse>('library/unsupported', { q, category, format, supportTier, capability, className, offset, limit }, signal),
    [q, category, format, supportTier, capability, className],
  )
  const meta = useLoad((signal) => get<ExtractedLibraryResponse>('library/extracted', { format, limit: 1 }, signal), [q, category, format, status])
  const unsupMeta = useLoad((signal) => get<UnsupportedLibraryResponse>('library/unsupported', { limit: 1 }, signal), [tab])
  const failed = useLoad((signal) => get<Paging<FailedExtractionItem>>('library/failed', { q, limit: 500 }, signal), [tab, q])

  const activeSourcePath = tab === 'extracted' ? selected?.sourcePath : tab === 'unsupported' ? selectedUnsup?.sourcePath : undefined
  const provenance = useLoad(
    activeSourcePath ? (signal) => get<AssetProvenanceSnapshot>('asset/provenance', { path: activeSourcePath }, signal) : null,
    [activeSourcePath],
  )

  useEffect(() => {
    if (!selected || !['json', 'proto', 'text'].includes(selected.format)) {
      setTextPreview(null)
      return
    }
    const ac = new AbortController()
    fetch(url('library/file', { path: selected.outputPath }), { signal: ac.signal })
      .then(async (r) => {
        if (!r.ok) return
        const full = await r.text()
        const truncated = full.length > 24_000
        setTextPreview({ path: selected.outputPath, content: truncated ? `${full.slice(0, 24_000)}\n…` : full, truncated })
      })
      .catch(() => {})
    return () => ac.abort()
  }, [selected?.outputPath, selected?.format])

  const columns = useMemo<Column<ExtractedAssetRecord>[]>(() => [
    { key: 'name', label: t('ไฟล์', 'File'), width: 240, render: (e) => <span title={e.outputPath}>{baseName(e.outputPath)}</span> },
    { key: 'category', label: t('หมวด', 'Category'), width: 95, render: (e) => <Badge>{e.category}</Badge> },
    { key: 'format', label: t('รูปแบบ', 'Format'), width: 75, render: (e) => <Badge tone="blue">{e.format}</Badge> },
    {
      key: 'status', label: t('การตรวจสอบ', 'Verification'), width: 170, render: (e) => (
        <Badge tone={e.status === 'EXTRACTED_VERIFIED' ? 'green' : 'amber'}>
          {e.status === 'EXTRACTED_VERIFIED' ? t('ตรวจผ่านแล้ว', 'Verified') : t('ยังไม่มียืนยันรูปแบบ', 'Unverified')}
        </Badge>
      ),
    },
    { key: 'size', label: t('ขนาด', 'Size'), width: 85, render: (e) => bytes(e.sizeBytes) },
    { key: 'path', label: t('เส้นทางปลายทาง', 'Output path'), width: 380, render: (e) => <span className="text-neutral-500">{e.outputPath}</span> },
  ], [t])

  const unsupportedColumns = useMemo<Column<UnsupportedExtractionItem>[]>(() => [
    { key: 'name', label: t('ไฟล์ต้นทาง', 'Source file'), width: 240, render: (u) => <span title={u.sourcePath}>{baseName(u.sourcePath)}</span> },
    { key: 'class', label: t('คลาส UObject', 'Class'), width: 155, render: (u) => <Badge tone="blue">{u.primaryClass ?? u.category}</Badge> },
    {
      key: 'tier', label: t('การรองรับ', 'Support'), width: 215, render: (u) => (
        <div className="flex flex-wrap items-center gap-1">
          <Badge tone={u.supportTier === 'NO_PARSER' ? 'amber' : 'green'}>
            {u.supportTier === 'NO_PARSER' ? 'NO_PARSER' : 'ON_DEMAND'}
          </Badge>
          {u.previewCapability && <Badge tone="blue">{u.previewCapability}</Badge>}
        </div>
      ),
    },
    { key: 'format', label: t('รูปแบบ', 'Format'), width: 75, render: (u) => <Badge>{u.format}</Badge> },
    { key: 'size', label: t('ขนาดเดิม', 'Source size'), width: 85, render: (u) => bytes(u.sizeBytes) },
    { key: 'reason', label: t('รายละเอียด', 'Details'), width: 290, render: (u) => <span className="text-neutral-400">{u.reason}</span> },
  ], [t])

  const failedColumns = useMemo<Column<FailedExtractionItem>[]>(() => [
    { key: 'source', label: t('ไฟล์ต้นทาง', 'Source path'), width: 360, render: (f) => f.sourcePath },
    { key: 'format', label: t('รูปแบบ', 'Format'), width: 80, render: (f) => <Badge>{f.format}</Badge> },
    { key: 'attempts', label: t('ครั้งที่ลอง', 'Attempts'), width: 80, render: (f) => num(f.attempts) },
    { key: 'error', label: t('สาเหตุ', 'Error'), width: 360, render: (f) => <span className="text-rose-300">{f.error}</span> },
  ], [t])

  const reveal = (path?: string) => {
    send('POST', 'reveal', { path }).catch((e) => toast(errorText(e), true))
  }

  const retryFailed = async () => {
    try {
      await send('POST', 'pipeline/retry')
      toast(t('เริ่มลองแตกไฟล์รายการที่พลาดใหม่แล้ว', 'Started retrying failed items'))
      go('home')
    } catch (e) { toast(errorText(e), true) }
  }

  const openViewer = (item: ExtractedAssetRecord) => {
    const p = item.sourcePath
    if (item.outputPath.endsWith('.seq.json')) go('timeline', { path: p })
    else if (item.category === 'Animations' || item.outputPath.endsWith('.anim.json')) go('models', { anim: p })
    else if (item.category === 'Worlds' || p.endsWith('.umap')) go('world', { path: p })
    else if (item.format === 'ttf' || item.format === 'otf') setDetailMode('inspect')
    else if (item.format === 'json' && p.endsWith('.data')) go('tables', { path: p })
    else if (item.format === 'proto' || p.endsWith('.proto')) go('protocol', { path: p })
    else if (item.format === 'wav') go('audio', { path: p })
    else if (item.format === 'glb') go('models', { path: p })
    else if (item.format === 'webm') go('videos', { path: p })
    else go('files', { q: baseName(p) })
  }

  return (
    <Page
      title={t('คลังไฟล์ที่แตกแล้ว', 'Extracted Library')}
      actions={
        <>
          {meta.data && (
            <div className="flex items-center gap-2 text-[11px] text-neutral-400">
              <Badge tone="green"><CheckCircle2 className="mr-1 inline size-3" />{num(meta.data.verifiedCount)} {t('ตรวจผ่าน', 'verified')}</Badge>
              {meta.data.unverifiedCount > 0 && <Badge tone="amber">{num(meta.data.unverifiedCount)} {t('ยังไม่มียืนยันรูปแบบ', 'unverified')}</Badge>}
              {(meta.data.unsupportedCount ?? 0) > 0 && <Badge tone="plain"><HelpCircle className="mr-1 inline size-3" />{num(meta.data.unsupportedCount!)} {t('ไม่รองรับ/On-demand', 'unsupported')}</Badge>}
              {meta.data.failedCount > 0 && <Badge tone="red"><ShieldAlert className="mr-1 inline size-3" />{num(meta.data.failedCount)} {t('พลาด', 'failed')}</Badge>}
            </div>
          )}
          <Tabs value={tab} onChange={(nextTab) => { setTab(nextTab); setCategory(''); setFormat(''); setSupportTier(''); setClassName(''); setStatus(''); setInspectOverride(null); }} items={[
            ['extracted', `${t('ไฟล์ที่แตกแล้ว', 'Extracted')} (${num(meta.data?.total ?? extracted.total)})`],
            ['unsupported', `${t('ไม่รองรับ / On-demand', 'Unsupported')} (${num(unsupMeta.data?.total ?? meta.data?.unsupportedCount ?? 0)})`],
            ['failed', `${t('ผิดพลาด', 'Failed')} (${num(failed.data?.total ?? 0)})`],
          ]} />
          <Button icon={<FolderOpen />} onClick={() => reveal(meta.data?.outputFolder)}>
            {t('เปิดโฟลเดอร์', 'Open folder')}
          </Button>
        </>
      }
    >
      {tab === 'extracted' ? (
        <>
          <div className="flex min-w-0 flex-1 flex-col gap-2">
            <div className="flex flex-wrap items-center gap-2">
              <SearchBox value={text} onChange={setText} placeholder={t('ค้นหาไฟล์ที่แตกแล้ว (ไม่รวมไฟล์ที่ล็อก)', 'Search extracted files (excludes locked paths)')} />
              <Select className="!h-8" value={category} onChange={(e) => setCategory(e.target.value)} aria-label={t('หมวด', 'Category')}>
                <option value="">{t('ทุกหมวด', 'All categories')}</option>
                {(meta.data?.categories?.length
                  ? meta.data.categories.map((c) => c.name)
                  : ['Textures', 'Models', 'Animations', 'Materials', 'Curves', 'VFX', 'Physics', 'Worlds', 'Audio', 'Video', 'Tables', 'Cutscenes', 'Scripts', 'Fonts', 'Blueprints', 'Localization', 'Protocol', 'Shaders', 'EngineAsset', 'Text', 'Other']).map((c) => <option key={c} value={c}>{c}</option>)}
              </Select>
              <Select className="!h-8" value={format} onChange={(e) => setFormat(e.target.value)} aria-label={t('รูปแบบ', 'Format')}>
                <option value="">{t('ทุกรูปแบบ', 'All formats')}</option>
                {(meta.data?.formats?.length
                  ? meta.data.formats.map((f) => f.name)
                  : ['json', 'proto', 'png', 'svg', 'glb', 'wav', 'webm', 'ttf', 'otf', 'text']).map((f) => <option key={f} value={f}>{f}</option>)}
              </Select>
              <Select className="!h-8" value={status} onChange={(e) => setStatus(e.target.value)} aria-label={t('สถานะ', 'Status')}>
                <option value="">{t('ทุกสถานะ', 'All verification')}</option>
                <option value="EXTRACTED_VERIFIED">{t('ตรวจผ่านแล้ว (Verified)', 'Verified')}</option>
                <option value="EXTRACTED_UNVERIFIED">{t('ยังไม่มียืนยัน (Unverified)', 'Unverified')}</option>
              </Select>
              <Count value={extracted.total} />
            </div>

            {extracted.loading ? <Spinner /> : !extracted.total && !extracted.error ? (
              <Panel className="flex-1 items-center justify-center">
                <Note>{t('ยังไม่มีไฟล์ที่แตกแล้วในหน้านี้ — กด "แตกไฟล์ที่รองรับทั้งหมด" จากหน้าหลัก หรือส่งออกจากหน้าไฟล์', 'No extracted files yet — run extraction from Home or export files from Files')}</Note>
                <Button variant="primary" onClick={() => go('home')}>{t('ไปหน้าหลัก', 'Go to Home')}</Button>
              </Panel>
            ) : (
              <Grid columns={columns} data={extracted} onSelect={(i) => { setSelected(extracted.row(i) ?? null); setInspectOverride(null) }} isSelected={(r) => r.outputPath === selected?.outputPath} />
            )}
          </div>

          {selected && (
            <div className="flex shrink-0 flex-col gap-1.5">
              <div className="flex items-center justify-between gap-1.5 rounded-lg bg-card p-1">
                <Button variant={detailMode === 'output' ? 'primary' : 'ghost'} onClick={() => setDetailMode('output')}>
                  {t('ไฟล์ผลลัพธ์', 'Output file')}
                </Button>
                <Button variant={detailMode === 'inspect' ? 'primary' : 'ghost'} onClick={() => setDetailMode('inspect')}>
                  {t('ตัววิเคราะห์เชิงลึก', 'Rich inspector')}
                </Button>
              </div>
              {detailMode === 'inspect' ? (
                <div className="flex min-h-0 flex-1 flex-col gap-1.5">
                  {inspectOverride && inspectOverride !== selected.sourcePath && (
                    <Button onClick={() => setInspectOverride(null)}>
                      ← {t('กลับไปไฟล์ที่เลือก', 'Back to selected')}: {baseName(selected.sourcePath)}
                    </Button>
                  )}
                  <AssetInspectorPanel
                    key={inspectOverride ?? selected.sourcePath}
                    path={inspectOverride ?? selected.sourcePath}
                    onNavigateAsset={(nextPath) => setInspectOverride(nextPath)}
                  />
                </div>
              ) : (
                <Panel className="w-88 shrink-0 !gap-3 overflow-y-auto">
                  <div className="font-semibold break-all">{baseName(selected.outputPath)}</div>
                  <div className="flex flex-wrap gap-1.5">
                    <Badge tone={selected.status === 'EXTRACTED_VERIFIED' ? 'green' : 'amber'}>{selected.status}</Badge>
                    <Badge tone="blue">{selected.format}</Badge>
                    <Badge>{bytes(selected.sizeBytes)}</Badge>
                  </div>
                  <div className="text-[11px] text-neutral-300">{selected.verificationReason}</div>
                  {(selected.format === 'png' || selected.format === 'svg') && badImgPath !== selected.outputPath && (
                    <div className="flex h-40 items-center justify-center rounded-lg bg-well bg-[repeating-conic-gradient(#222_0_25%,#181818_0_50%)] bg-size-[16px_16px] p-2">
                      <img
                        src={url('library/file', { path: selected.outputPath })}
                        alt={baseName(selected.outputPath)}
                        className="max-h-full max-w-full object-contain"
                        onError={() => setBadImgPath(selected.outputPath)}
                      />
                    </div>
                  )}
                  {selected.format === 'wav' && (
                    <audio controls className="w-full" src={url('library/file', { path: selected.outputPath })} />
                  )}
                  {selected.format === 'webm' && (
                    <video controls className="max-h-48 w-full rounded bg-black" src={url('library/file', { path: selected.outputPath })} />
                  )}
                  {['json', 'proto', 'text'].includes(selected.format) && textPreview?.path === selected.outputPath && (
                    <pre className="max-h-52 overflow-auto rounded-lg bg-well p-2 font-mono text-[10px] leading-relaxed whitespace-pre-wrap text-neutral-200">{textPreview.content}</pre>
                  )}
                  <div className="flex flex-col gap-1 rounded-lg bg-well p-2 text-[11px]">
                    <span className="text-neutral-500">{t('ไฟล์ต้นทางในเกม', 'Source path')}</span>
                    <span className="font-mono break-all text-neutral-300">{selected.sourcePath}</span>
                    {(selected.sourceContainerPath || provenance.data?.containerName) && (
                      <>
                        <span className="mt-1 text-neutral-500">{t('คอนเทนเนอร์ / Key Provenance', 'Container / Key provenance')}</span>
                        <span className="font-mono break-all text-neutral-300">
                          {provenance.data?.containerName ?? selected.sourceContainerPath}
                          {provenance.data?.containerType ? ` (${provenance.data.containerType})` : ''}
                          {provenance.data?.keyGuid ? ` · GUID ${provenance.data.keyGuid}` : ''}
                        </span>
                        {provenance.data && (
                          <span className="text-neutral-400">
                            {provenance.data.keyOrigin} · {provenance.data.keyStatus} ({provenance.data.keySource})
                          </span>
                        )}
                      </>
                    )}
                    <span className="mt-1 text-neutral-500">{t('ตำแหน่งไฟล์ปลายทาง', 'Output path')}</span>
                    <span className="font-mono break-all text-neutral-300">{selected.fullOutputPath}</span>
                    <span className="mt-1 text-neutral-500">SHA-256</span>
                    <span className="font-mono break-all text-[10px] text-neutral-400">{selected.sha256}</span>
                  </div>
                  <div className="flex flex-wrap gap-2">
                    <Button variant="primary" icon={<FolderOpen />} onClick={() => reveal(selected.fullOutputPath)}>
                      {t('เปิดที่เก็บไฟล์', 'Show in Explorer')}
                    </Button>
                    <Button icon={<ExternalLink />} onClick={() => openViewer(selected)}>
                      {t('เปิดดูในแอป', 'Open in viewer')}
                    </Button>
                  </div>
                </Panel>
              )}
            </div>
          )}
        </>
      ) : tab === 'unsupported' ? (
        <>
          <div className="flex min-w-0 flex-1 flex-col gap-2">
            <div className="flex flex-wrap items-center gap-2">
              <SearchBox value={text} onChange={setText} placeholder={t('ค้นหาไฟล์ on-demand, คลาส (Curve/Material/Anim) หรือเหตุผล', 'Search on-demand assets, UObject classes, or paths')} />
              <Select className="!h-8" value={supportTier} onChange={(e) => setSupportTier(e.target.value)} aria-label={t('ระดับการรองรับ', 'Support tier')}>
                <option value="">{t('ทุกระดับการรองรับ', 'All tiers')}</option>
                {(unsupMeta.data?.byTier ?? []).map((tier) => (
                  <option key={tier.name} value={tier.name}>
                    {tier.name === 'ON_DEMAND_VIEWABLE' ? t('เปิดดูได้ On-Demand', 'On-Demand Viewable') : t('ไบนารีไม่มี Parser', 'No Parser (Raw)')} ({num(tier.count)})
                  </option>
                ))}
              </Select>
              <Select className="!h-8" value={capability} onChange={(e) => setCapability(e.target.value)} aria-label={t('ความสามารถพรีวิว', 'Preview capability')}>
                <option value="">{t('ทุกความสามารถพรีวิว', 'All capabilities')}</option>
                {(unsupMeta.data?.byCapability ?? []).map((cap) => (
                  <option key={cap.name} value={cap.name}>{cap.name} ({num(cap.count)})</option>
                ))}
              </Select>
              <Select className="!h-8 max-w-52" value={className} onChange={(e) => setClassName(e.target.value)} aria-label={t('คลาส UObject', 'UObject class')}>
                <option value="">{t('ทุกคลาส UObject', 'All classes')}</option>
                {(unsupMeta.data?.byClass ?? []).map((c) => <option key={c.name} value={c.name}>{c.name} ({num(c.count)})</option>)}
              </Select>
              <Select className="!h-8" value={category} onChange={(e) => setCategory(e.target.value)} aria-label={t('หมวด', 'Category')}>
                <option value="">{t('ทุกหมวด', 'All categories')}</option>
                {(unsupMeta.data?.byCategory ?? []).map((c) => <option key={c.name} value={c.name}>{c.name} ({num(c.count)})</option>)}
              </Select>
              <Select className="!h-8" value={format} onChange={(e) => setFormat(e.target.value)} aria-label={t('รูปแบบ', 'Format')}>
                <option value="">{t('ทุกรูปแบบ', 'All formats')}</option>
                {(unsupMeta.data?.byFormat ?? []).map((f) => <option key={f.name} value={f.name}>{f.name} ({num(f.count)})</option>)}
              </Select>
              <Count value={unsupported.total} />
            </div>

            {unsupported.loading ? <Spinner /> : !unsupported.total && !unsupported.error ? (
              <Panel className="flex-1 items-center justify-center">
                <Note>{t('ไม่มีรายการในเงื่อนไขที่เลือก', 'No records match these filters')}</Note>
              </Panel>
            ) : (
              <Grid
                columns={unsupportedColumns}
                data={unsupported}
                onSelect={(i) => {
                  const row = unsupported.row(i) ?? null
                  setSelectedUnsup(row)
                  setInspectOverride(null)
                }}
                isSelected={(u) => u.sourcePath === selectedUnsup?.sourcePath}
              />
            )}
          </div>

          {(selectedUnsup || inspectOverride) && (
            <div className="flex shrink-0 flex-col gap-1.5">
              {selectedUnsup && inspectOverride && inspectOverride !== selectedUnsup.sourcePath && (
                <Button onClick={() => setInspectOverride(null)}>
                  ← {t('กลับไปไฟล์ที่เลือก', 'Back to selected')}: {baseName(selectedUnsup.sourcePath)}
                </Button>
              )}
              <AssetInspectorPanel
                key={inspectOverride ?? selectedUnsup!.sourcePath}
                path={inspectOverride ?? selectedUnsup!.sourcePath}
                onNavigateAsset={(nextPath) => setInspectOverride(nextPath)}
              />
            </div>
          )}
        </>
      ) : (
        <>
          <Panel className="min-w-0 flex-1">
            <div className="flex flex-wrap items-center justify-between gap-2">
              <SearchBox value={text} onChange={setText} placeholder={t('ค้นหารายการที่ล้มเหลวหรือข้อความ error', 'Search failed assets or error reason')} />
              {(failed.data?.total ?? 0) > 0 && (
                <Button variant="primary" icon={<RotateCcw />} onClick={() => void retryFailed()}>
                  {t('ลองใหม่รายการที่พลาด', 'Retry failed')}
                </Button>
              )}
            </div>
            {failed.error ? <Note error>{failed.error}</Note> : !failed.data ? <Spinner />
              : failed.data.items.length === 0 ? <Note>{t('ไม่มีรายการที่ล้มเหลว', 'No failed extractions')}</Note>
                : <Grid columns={failedColumns} data={listPaged(failed.data.items)} onSelect={(i) => setSelectedFailed(failed.data!.items[i] ?? null)} isSelected={(f) => f.sourcePath === selectedFailed?.sourcePath} />}
          </Panel>
          {selectedFailed && (
            <AssetInspectorPanel key={selectedFailed.sourcePath} path={selectedFailed.sourcePath} />
          )}
        </>
      )}
    </Page>
  )
}

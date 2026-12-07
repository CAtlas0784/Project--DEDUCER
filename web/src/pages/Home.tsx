import { useEffect, useState } from 'react'
import { Activity, AlertTriangle, CheckCircle2, ChevronDown, FolderOpen, FolderSearch, KeyRound, Pause, Play, RefreshCw, RotateCcw, Square, Stethoscope } from 'lucide-react'
import { get, send, type PipelineStatus } from '@/lib/api'
import { go, useLoad } from '@/lib/hooks'
import { useLang } from '@/lib/lang'
import { bytes, cn, errorText, num } from '@/lib/util'
import { Badge, Button, Note, Page, Panel, Spinner, toast } from '@/ui'

const activeStates = new Set([
  'PREFLIGHT', 'DETECTING_GAME', 'SCANNING_CONTAINERS', 'LOADING_INDEX',
  'DISCOVERING_KEYS', 'VALIDATING_KEYS', 'PLANNING', 'DECRYPTING_INDEX', 'EXTRACTING', 'VERIFYING',
])

export default function Home() {
  const { language, t } = useLang()
  const { data, error, loading, reload } = useLoad((signal) => get<PipelineStatus>('pipeline/status', {}, signal), [])
  const [busy, setBusy] = useState(false)

  useEffect(() => {
    if (loading || !data || !activeStates.has(data.state)) return
    const timer = setTimeout(reload, 800)
    return () => clearTimeout(timer)
  }, [data, loading, reload])

  const act = async (fn: () => Promise<unknown>) => {
    setBusy(true)
    try {
      await fn()
      reload()
    } catch (e) {
      toast(errorText(e), true)
    }
    setBusy(false)
  }

  const pickGameFolder = () => act(async () => {
    const res = await send<{ path: string | null }>('POST', 'system/pick-folder', {
      title: t('เลือกโฟลเดอร์ติดตั้งเกมเพื่อให้ DEDUCER ตรวจสอบอัตโนมัติ', 'Select the Silver Palace installation folder'),
    })
    if (!res.path) return
    await send('PUT', 'settings', { gameDir: res.path })
    toast(t('บันทึกโฟลเดอร์เกมและเริ่มตรวจสอบอัตโนมัติแล้ว', 'Saved game folder and started automatic scan'))
  })

  const openOutputFolder = () => act(async () => {
    await send('POST', 'reveal', {})
  })

  if (error && !data) return <Page title={t('อัตโนมัติ', 'Home')}><Note error>{error}</Note></Page>
  if (!data) {
    return (
      <Page title={t('อัตโนมัติ', 'Home')}>
        <div className="flex flex-1 flex-col items-center justify-center gap-3 text-neutral-400">
          <Spinner />
          <p className="text-xs">{t('กำลังเชื่อมต่อระบบหลังบ้านและตรวจสถานะล่าสุด…', 'Connecting to backend and loading current pipeline status…')}</p>
        </div>
      </Page>
    )
  }

  const running = activeStates.has(data.state)
  const paused = data.state === 'PAUSED'
  const waiting = data.state === 'WAITING_FOR_INPUT'
  const pct = data.total > 0 ? Math.min(100, Math.round((data.done / data.total) * 100)) : null

  const headline = language === 'th' ? data.headlineTh : data.headlineEn
  const detail = language === 'th' ? data.detailTh : data.detailEn
  const cov = data.keyCoverage
  const categories = Object.entries(data.extractedByCategory ?? {}).filter(([, c]) => c > 0)

  return (
    <Page
      title={t('หน้าหลัก — ตรวจสอบและแตกไฟล์อัตโนมัติ', 'Home — Automatic Processing')}
      actions={
        <>
          <Button icon={<FolderOpen />} loading={busy} onClick={() => void openOutputFolder()}>
            {t('เปิดโฟลเดอร์ผลลัพธ์', 'Open output folder')}
          </Button>
          <Button icon={<Stethoscope />} onClick={() => go('diagnostics')}>
            {t('วิเคราะห์เชิงลึก', 'Diagnostics')}
          </Button>
        </>
      }
    >
      <div className="flex min-h-0 flex-1 flex-col gap-3 overflow-y-auto pr-1">
        {/* Primary beginner-friendly status card */}
        <Panel className="!gap-3 !p-4">
          <div className="flex flex-wrap items-start justify-between gap-3">
            <div className="flex min-w-0 flex-1 items-start gap-3">
              <div className={cn(
                'mt-0.5 flex size-9 shrink-0 items-center justify-center rounded-xl',
                data.state === 'COMPLETED' ? 'bg-emerald-500/15 text-emerald-300'
                  : data.state === 'FAILED' ? 'bg-rose-500/15 text-rose-300'
                    : waiting || data.state === 'PARTIAL_COMPLETED' ? 'bg-amber-500/15 text-amber-300'
                      : 'bg-sky-500/15 text-sky-300',
              )}>
                {data.state === 'COMPLETED' ? <CheckCircle2 className="size-5" />
                  : waiting || data.state === 'PARTIAL_COMPLETED' || data.state === 'FAILED' ? <AlertTriangle className="size-5" />
                    : <Activity className={cn('size-5', running && 'animate-pulse')} />}
              </div>
              <div className="min-w-0 flex-1">
                <div className="flex flex-wrap items-center gap-2">
                  <h2 className="text-base font-semibold text-white">{headline}</h2>
                  {data.gameBuild && data.gameBuild !== 'unassociated' && <Badge tone="blue">{t('เวอร์ชัน', 'Build')} {data.gameBuild}</Badge>}
                  {cov && (
                    <Badge tone={cov.isAllKeysComplete ? 'green' : 'amber'}>
                      {cov.isAllKeysComplete
                        ? t('คีย์ครบ 100%', 'All keys 100%')
                        : t(`คีย์ ${num(cov.validatedGuidCount)}/${num(cov.expectedGuidCount)} (${cov.coveragePercent}%) · ยังไม่ครบ`, `Keys ${num(cov.validatedGuidCount)}/${num(cov.expectedGuidCount)} (${cov.coveragePercent}%) · NOT COMPLETE`)}
                    </Badge>
                  )}
                </div>
                <p className="mt-1 text-neutral-300">{detail}</p>
                {data.gameDir && (
                  <p className="mt-1 truncate text-[11px] text-neutral-500" title={data.gameDir}>
                    {t('โฟลเดอร์เกม', 'Game folder')}: {data.gameDir}
                  </p>
                )}
              </div>
            </div>

            <div className="flex flex-wrap items-center gap-2">
              {waiting && (
                <Button variant="primary" icon={<FolderSearch />} loading={busy} onClick={() => void pickGameFolder()}>
                  {t('เลือกโฟลเดอร์เกม', 'Choose game folder')}
                </Button>
              )}
              {running && (
                <>
                  <Button icon={<Pause />} loading={busy} onClick={() => void act(() => send('POST', 'pipeline/pause'))}>
                    {t('พักชั่วคราว', 'Pause')}
                  </Button>
                  <Button variant="danger" icon={<Square />} loading={busy} onClick={() => void act(() => send('POST', 'pipeline/cancel'))}>
                    {t('ยกเลิก', 'Cancel')}
                  </Button>
                </>
              )}
              {paused && (
                <>
                  <Button variant="primary" icon={<Play />} loading={busy} onClick={() => void act(() => send('POST', 'pipeline/resume'))}>
                    {t('ทำต่อ', 'Resume')}
                  </Button>
                  <Button variant="danger" icon={<Square />} loading={busy} onClick={() => void act(() => send('POST', 'pipeline/cancel'))}>
                    {t('ยกเลิก', 'Cancel')}
                  </Button>
                </>
              )}
              {!running && !paused && !waiting && (
                <>
                  <Button icon={<RefreshCw />} loading={busy} onClick={() => void act(() => send('POST', 'pipeline/start', { scope: 'Core' }))}>
                    {t('ตรวจซ้ำ / ทำต่อ', 'Scan & Resume')}
                  </Button>
                  <Button variant="primary" icon={<Play />} loading={busy} onClick={() => void act(() => send('POST', 'pipeline/start', { scope: 'Full' }))}>
                    {t('แตกไฟล์ที่รองรับทั้งหมด', 'Extract all supported')}
                  </Button>
                  {data.assetsFailed > 0 && (
                    <Button icon={<RotateCcw />} loading={busy} onClick={() => void act(() => send('POST', 'pipeline/retry'))}>
                      {t('ลองใหม่รายการที่พลาด', 'Retry failed')} ({num(data.assetsFailed)})
                    </Button>
                  )}
                </>
              )}
            </div>
          </div>

          {/* Real progress bar with speed when meaningful */}
          {(running || paused || (data.total > 0 && data.done > 0 && data.done < data.total)) && (
            <div className="flex flex-col gap-1.5 rounded-lg bg-well p-2.5">
              <div className="flex items-center justify-between gap-2 text-[11px] text-neutral-300">
                <span className="truncate">{data.currentItem || t('กำลังจัดเตรียมข้อมูล…', 'Preparing…')}</span>
                <span className="shrink-0 font-mono">
                  {data.total > 0 ? `${num(data.done)} / ${num(data.total)} (${pct}%)` : t('กำลังนับ…', 'Scanning…')}
                  {(data.itemsPerSecond ?? 0) > 0 && ` · ${data.itemsPerSecond} /s`}
                  {(data.bytesPerSecond ?? 0) > 0 && ` · ${bytes(data.bytesPerSecond!)}/s`}
                </span>
              </div>
              <div className="h-2 overflow-hidden rounded-full bg-white/[.06]">
                <div
                  className={cn('h-full rounded-full transition-all', pct === null ? 'w-1/3 animate-pulse bg-sky-400/80' : 'bg-emerald-400')}
                  style={pct === null ? undefined : { width: `${pct}%` }}
                />
              </div>
              {running && data.recentLogs.length > 0 && (
                <div className="mt-1 flex flex-col gap-0.5 border-t border-white/[.05] pt-1.5 font-mono text-[10px] text-neutral-400">
                  {data.recentLogs.slice(-4).map((line, i) => (
                    <div key={i} className="truncate">{line}</div>
                  ))}
                </div>
              )}
            </div>
          )}
        </Panel>

        {/* Real measured metrics */}
        <div className="grid grid-cols-2 gap-2.5 lg:grid-cols-4">
          <MetricCard
            label={t('แพ็กเกจเกมทั้งหมด', 'Game packages')}
            value={`${num(data.containersReadable)} / ${num(data.containersTotal)}`}
            sub={data.totalBytes
              ? `${bytes(data.readableBytes ?? 0)} ${t('เปิดได้', 'readable')} · ${bytes(data.lockedBytes ?? 0)} ${t('ล็อกอยู่', 'locked')}`
              : `${num(data.containersWaitingForKey)} ${t('รอคีย์', 'waiting key')}`}
            onClick={() => go('diagnostics')}
          />
          <MetricCard
            label={t('ความครอบคลุมคีย์', 'Key coverage')}
            value={cov ? `${num(cov.validatedGuidCount)} / ${num(cov.expectedGuidCount)}` : (data.hasMainKey ? '1' : '0')}
            sub={cov
              ? `${cov.coveragePercent}% · ${t('อัตโนมัติ', 'Auto')} ${num(cov.automaticallyDiscoveredValidatedCount ?? 0)} · ${t('นำเข้าเอง/คอนฟิก', 'Manual/Config')} ${num((cov.manuallyProvidedValidatedCount ?? 0) + (cov.configImportedValidatedCount ?? 0))} · ${cov.isAllKeysComplete ? t('ครบทั้งหมดแล้ว', 'Complete') : t(`ขาด ${num(cov.missingKeyGuidCount)}`, `Missing ${num(cov.missingKeyGuidCount)}`)}`
              : t('กำลังตรวจสอบ', 'Checking')}
            tone={cov?.isAllKeysComplete ? 'green' : 'amber'}
            onClick={() => go('locked')}
          />
          <MetricCard
            label={t('รายการ Asset & ดัชนีชื่อที่รู้', 'Assets & Known Index')}
            value={data.fileAccounting ? num(data.fileAccounting.discoveredUniqueFiles) : num(data.assetsDiscovered)}
            sub={data.fileAccounting
              ? t(
                  `Mount ${num(data.fileAccounting.discoveredUniqueFiles)} = แตก ${num(data.fileAccounting.mountedExtractedTotal ?? data.fileAccounting.extractedTotal)} + Sidecar ${num(data.fileAccounting.sidecarLinkedTotal ?? 0)} + ไม่รองรับ ${num(data.fileAccounting.unsupportedTotal ?? 0)} + พลาด ${num(data.fileAccounting.failedTotal)} + รอ ${num(data.fileAccounting.pendingTotal ?? data.fileAccounting.pendingFullNonCoreFiles)}`,
                  `Mounted ${num(data.fileAccounting.discoveredUniqueFiles)} = Extracted ${num(data.fileAccounting.mountedExtractedTotal ?? data.fileAccounting.extractedTotal)} + Sidecars ${num(data.fileAccounting.sidecarLinkedTotal ?? 0)} + Unsupported ${num(data.fileAccounting.unsupportedTotal ?? 0)} + Failed ${num(data.fileAccounting.failedTotal)} + Pending ${num(data.fileAccounting.pendingTotal ?? data.fileAccounting.pendingFullNonCoreFiles)}`,
                )
              : data.hasKnownIndex
                ? t(`นำเข้าดัชนีแล้ว ${num(data.knownPathsTotal)} ชื่อ (เฉพาะชื่อที่ล็อก)`, `Imported ${num(data.knownPathsTotal)} known locked names`)
                : t('ยังไม่มีดัชนีชื่อไฟล์ที่ล็อก', 'No known index loaded')}
            onClick={() => go('locked')}
          />
          <MetricCard
            label={t('แตกไฟล์และตรวจผ่าน', 'Extracted & verified')}
            value={num(data.assetsVerified)}
            sub={`${num(data.assetsExtracted)} ${t('ทั้งหมด', 'total')} · ${bytes(data.outputBytes)}${(data.assetsSkippedUnchanged ?? 0) > 0 ? ` · ${t('ข้ามเดิม', 'skipped')} ${num(data.assetsSkippedUnchanged!)}` : ''}`}
            tone="green"
            onClick={() => go('library')}
          />
        </div>

        {/* Category breakdown strip when assets have been extracted */}
        {categories.length > 0 && (
          <Panel className="!gap-2 !p-3">
            <div className="text-[11px] font-semibold text-neutral-400">{t('ไฟล์ที่แตกและตรวจผ่านแยกตามหมวดหมู่', 'Extracted & verified assets by category')}</div>
            <div className="flex flex-wrap gap-1.5">
              {categories.map(([cat, count]) => (
                <Badge key={cat} tone="blue">{cat}: {num(count)}</Badge>
              ))}
              {(data.assetsSidecarLinked ?? 0) > 0 && (
                <Badge tone="plain">{t('Sidecars (.ubulk)', 'Sidecars (.ubulk)')}: {num(data.assetsSidecarLinked!)}</Badge>
              )}
              {(data.assetsSkippedUnchanged ?? 0) > 0 && (
                <Badge tone="plain">{t('ข้ามไฟล์เดิมที่ไม่เปลี่ยน', 'Skipped unchanged')}: {num(data.assetsSkippedUnchanged!)}</Badge>
              )}
              {(data.assetsUnsupported ?? 0) > 0 && (
                <Badge tone="amber">{t('ไม่รองรับ/On-demand', 'Unsupported')}: {num(data.assetsUnsupported!)}</Badge>
              )}
              {data.assetsFailed > 0 && (
                <Badge tone="red">{t('ล้มเหลว', 'Failed')}: {num(data.assetsFailed)}</Badge>
              )}
            </div>
          </Panel>
        )}

        {/* Plain-language guidance cards when user action may be helpful */}
        {(data.containersWaitingForKey > 0 || !data.hasMainKey) && (
          <Panel className="!gap-2 !p-3.5 border border-amber-500/20">
            <div className="flex flex-wrap items-center justify-between gap-2">
              <div className="flex items-center gap-2 text-amber-300 font-medium">
                <KeyRound className="size-4 shrink-0" />
                {!data.hasMainKey
                  ? t('ยังไม่มีคีย์หลักของเกม — ระบบเปิดเฉพาะไฟล์ที่ไม่เข้ารหัสได้ ส่วนชุดที่ล็อกยังรอคีย์ที่ได้รับอนุญาต', 'No primary key is configured — unencrypted files work, while encrypted packs wait for authorized keys')
                  : t(`พบ ${num(data.containersWaitingForKey)} ชุดข้อมูลที่ต้องใช้คีย์เฉพาะชุดซึ่งยังไม่มีในแหล่งที่อนุญาต (ส่วนที่เปิดได้ ${num(data.containersReadable)} ชุดยังใช้งานได้ปกติ)`, `${num(data.containersWaitingForKey)} package(s) require per-package keys not present in any authorized source (${num(data.containersReadable)} readable packages continue normally)`)}
              </div>
              <Button onClick={() => go('locked')}>
                {t('นำเข้าชุดคีย์ / ดูรายการที่ล็อก', 'Import key bundle / Locked items')}
              </Button>
            </div>
          </Panel>
        )}

        {data.knownIndexVersionMismatch && data.knownIndexWarning && (
          <Panel className="!gap-1 !p-3 border border-amber-500/20 text-amber-200">
            <div className="font-semibold">{t('แจ้งเตือนเวอร์ชันดัชนีไม่ตรงกัน', 'Index build mismatch notice')}</div>
            <div className="text-neutral-300">{data.knownIndexWarning}</div>
          </Panel>
        )}

        {/* Quick beginner shortcuts */}
        <Panel className="!gap-2 !p-3.5">
          <div className="font-semibold text-neutral-200">{t('เริ่มต้นใช้งานต่อ', 'Explore your game data')}</div>
          <div className="flex flex-wrap gap-2">
            <Button onClick={() => go('library')}>{t('เปิดคลังไฟล์ที่แตกแล้ว', 'Browse extracted library')}</Button>
            <Button onClick={() => go('locked')}>
              {data.knownPathsTotal > 0
                ? t(`ค้นหาไฟล์ที่รู้ชื่อ (${num(data.knownPathsTotal)})`, `Search known locked paths (${num(data.knownPathsTotal)})`)
                : t('ค้นหาไฟล์ที่รู้ชื่อ', 'Search known locked paths')}
            </Button>
            <Button onClick={() => go('models')}>{t('ดูโมเดล 3D', '3D Models')}</Button>
            <Button onClick={() => go('timeline')}>{t('เล่นไทม์ไลน์คัตซีน', 'Cutscene Timelines')}</Button>
            <Button onClick={() => go('tables')}>{t('อ่านตารางและข้อความ', 'Tables & Text')}</Button>
          </div>
          {data.freeDiskBytes > 0 && (
            <div className="mt-1 text-[11px] text-neutral-500">
              {t('พื้นที่ว่างในดิสก์ปลายทาง', 'Available disk space')}: {bytes(data.freeDiskBytes)} · {t('ตำแหน่งเก็บไฟล์', 'Library path')}: {data.outputFolder}
            </div>
          )}
        </Panel>

        {/* Expandable technical Diagnostics / Details area (hidden from beginners by default) */}
        <details className="rounded-xl border border-white/[.06] bg-card p-3.5 text-[12px] text-neutral-300">
          <summary className="flex cursor-pointer list-none items-center justify-between font-semibold text-neutral-200">
            <span>{t('รายละเอียดเชิงเทคนิค (Diagnostics / Details)', 'Technical Diagnostics / Details')}</span>
            <ChevronDown className="size-4 text-neutral-400" />
          </summary>
          <div className="mt-3 flex flex-col gap-2.5">
            <div className="grid grid-cols-2 gap-2 text-[11px] lg:grid-cols-4">
              <div className="rounded-lg bg-well p-2">
                <div className="text-neutral-500">{t('ไฟล์แพ็กเกจบนดิสก์', 'Physical archive files')}</div>
                <div className="font-mono text-white">{num(data.physicalArchiveFiles ?? 0)}</div>
              </div>
              <div className="rounded-lg bg-well p-2">
                <div className="text-neutral-500">{t('ล็อกตามชนิด (.pak / .utoc)', 'Locked (.pak / .utoc)')}</div>
                <div className="font-mono text-white">{num(data.lockedPakContainers ?? 0)} / {num(data.lockedUtocContainers ?? 0)}</div>
              </div>
              <div className="rounded-lg bg-well p-2">
                <div className="text-neutral-500">{t('ขนาดข้อมูลรวม', 'Total archive bytes')}</div>
                <div className="font-mono text-white">{bytes(data.totalBytes ?? 0)}</div>
              </div>
              <div className="rounded-lg bg-well p-2">
                <div className="text-neutral-500">{t('สถานะการค้นหาคีย์', 'Key discovery')}</div>
                <div className="truncate text-white" title={data.keyDiscoveryReason}>{data.keyDiscoveryReason || '–'}</div>
              </div>
            </div>
            {data.providerReports && data.providerReports.length > 0 && (
              <div className="flex flex-col gap-1">
                <div className="text-[11px] font-semibold text-neutral-400">{t('แหล่งค้นหาคีย์ที่ตรวจสอบ', 'Authorized key providers')}</div>
                <div className="grid gap-1 lg:grid-cols-2">
                  {data.providerReports.map((p) => (
                    <div key={p.providerId} className="flex items-center justify-between gap-2 rounded bg-well px-2.5 py-1.5 text-[11px]">
                      <span className="truncate text-neutral-200">{p.displayName}</span>
                      <Badge tone={p.status === 'AVAILABLE' ? 'green' : p.status === 'NOT_CONFIGURED' ? 'plain' : 'red'}>
                        {p.status} ({num(p.candidatesDiscovered)})
                      </Badge>
                    </div>
                  ))}
                </div>
              </div>
            )}
            <div className="flex gap-2">
              <Button onClick={() => go('diagnostics')}>{t('เปิดหน้า Diagnostics เต็มรูปแบบ', 'Open full Diagnostics')}</Button>
            </div>
          </div>
        </details>
      </div>
    </Page>
  )
}

function MetricCard({ label, value, sub, tone = 'plain', onClick }: {
  label: string; value: string; sub: string; tone?: 'plain' | 'green' | 'amber'; onClick?: () => void
}) {
  return (
    <button type="button" onClick={onClick}
      className="flex flex-col gap-1 rounded-xl bg-card p-3.5 text-left transition-colors hover:bg-white/[.05]">
      <span className="text-[11px] text-neutral-400">{label}</span>
      <span className={cn('font-mono text-xl font-semibold', tone === 'green' ? 'text-emerald-300' : tone === 'amber' ? 'text-amber-300' : 'text-white')}>{value}</span>
      <span className="line-clamp-2 text-[11px] leading-tight text-neutral-500">{sub}</span>
    </button>
  )
}

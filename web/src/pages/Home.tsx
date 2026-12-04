import { useEffect, useState } from 'react'
import { AlertTriangle, CheckCircle2, FolderOpen, FolderSearch, KeyRound, Pause, Play, RefreshCw, RotateCcw, Sparkles, Square, Stethoscope } from 'lucide-react'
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
  const { data, error, reload } = useLoad((signal) => get<PipelineStatus>('pipeline/status', {}, signal), [])
  const [busy, setBusy] = useState(false)

  useEffect(() => {
    if (!data || !activeStates.has(data.state)) return
    const timer = setTimeout(reload, 800)
    return () => clearTimeout(timer)
  }, [data?.state, data?.done, data?.updatedAt, reload])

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

  if (error) return <Page title={t('อัตโนมัติ', 'Home')}><Note error>{error}</Note></Page>
  if (!data) return <Page title={t('อัตโนมัติ', 'Home')}><Spinner /></Page>

  const running = activeStates.has(data.state)
  const paused = data.state === 'PAUSED'
  const waiting = data.state === 'WAITING_FOR_INPUT'
  const pct = data.total > 0 ? Math.min(100, Math.round((data.done / data.total) * 100)) : null

  const headline = language === 'th' ? data.headlineTh : data.headlineEn
  const detail = language === 'th' ? data.detailTh : data.detailEn

  return (
    <Page
      title={t('หน้าหลัก — ตรวจสอบและแตกไฟล์อัตโนมัติ', 'Home — Automatic Processing')}
      actions={
        <>
          <Button icon={<FolderOpen />} loading={busy} onClick={() => void openOutputFolder()}>
            {t('เปิดโฟลเดอร์ผลลัพธ์', 'Open output folder')}
          </Button>
          <Button icon={<Stethoscope />} onClick={() => go('diagnostics')}>
            {t('ดูรายละเอียด', 'View details')}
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
                    : <Sparkles className={cn('size-5', running && 'animate-pulse')} />}
              </div>
              <div className="min-w-0 flex-1">
                <div className="flex flex-wrap items-center gap-2">
                  <h2 className="text-base font-semibold text-white">{headline}</h2>
                  {data.gameBuild && data.gameBuild !== 'unassociated' && <Badge tone="blue">{t('เวอร์ชัน', 'Build')} {data.gameBuild}</Badge>}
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
                    {t('สแกนซ้ำ', 'Re-scan')}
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

          {/* Real progress bar */}
          {(running || paused || (data.total > 0 && data.done > 0 && data.done < data.total)) && (
            <div className="flex flex-col gap-1.5 rounded-lg bg-well p-2.5">
              <div className="flex items-center justify-between text-[11px] text-neutral-300">
                <span className="truncate">{data.currentItem || t('กำลังจัดเตรียมข้อมูล…', 'Preparing…')}</span>
                <span className="shrink-0 font-mono">
                  {data.total > 0 ? `${num(data.done)} / ${num(data.total)} (${pct}%)` : t('กำลังนับ…', 'Scanning…')}
                </span>
              </div>
              <div className="h-2 overflow-hidden rounded-full bg-white/[.06]">
                <div
                  className={cn('h-full rounded-full transition-all', pct === null ? 'w-1/3 animate-pulse bg-sky-400/80' : 'bg-emerald-400')}
                  style={pct === null ? undefined : { width: `${pct}%` }}
                />
              </div>
            </div>
          )}
        </Panel>

        {/* Real measured metrics */}
        <div className="grid grid-cols-2 gap-2.5 lg:grid-cols-4">
          <MetricCard
            label={t('ชุดไฟล์ที่ตรวจพบ', 'Containers scanned')}
            value={num(data.containersScanned)}
            sub={`${num(data.containersReadable)} ${t('เปิดได้', 'readable')} · ${num(data.containersWaitingForKey)} ${t('รอคีย์', 'waiting key')}`}
            onClick={() => go('diagnostics')}
          />
          <MetricCard
            label={t('รายการ Asset ที่พบ', 'Assets discovered')}
            value={num(data.assetsDiscovered)}
            sub={data.hasKnownIndex ? `${num(data.knownPathsTotal)} ${t('ชื่อจากดัชนีล็อก', 'known locked paths')}` : t('ยังไม่มีดัชนีชื่อไฟล์ที่ล็อก', 'No known locked index loaded')}
            onClick={() => go('locked')}
          />
          <MetricCard
            label={t('แตกไฟล์และตรวจผ่าน', 'Extracted & verified')}
            value={num(data.assetsVerified)}
            sub={`${num(data.assetsExtracted)} ${t('ไฟล์ทั้งหมด', 'total extracted')} · ${bytes(data.outputBytes)}`}
            tone="green"
            onClick={() => go('library')}
          />
          <MetricCard
            label={t('รอคีย์ / ต้องตรวจสอบ', 'Needs attention')}
            value={num(data.containersWaitingForKey + data.assetsFailed + data.containersMissingFile)}
            sub={data.assetsFailed > 0
              ? `${num(data.assetsFailed)} ${t('รายการแตกไฟล์ไม่สำเร็จ', 'failed items')}`
              : data.containersWaitingForKey > 0
                ? t('มีชุดข้อมูลที่ยังไม่มีคีย์ที่ใช้ได้', 'Waiting for authorized keys')
                : t('ไม่มีรายการติดปัญหา', 'No failed items')}
            tone={data.containersWaitingForKey + data.assetsFailed > 0 ? 'amber' : 'plain'}
            onClick={() => go('locked')}
          />
        </div>

        {/* Plain-language guidance cards when user action may be helpful */}
        {(data.containersWaitingForKey > 0 || !data.hasMainKey) && (
          <Panel className="!gap-2 !p-3.5 border border-amber-500/20">
            <div className="flex flex-wrap items-center justify-between gap-2">
              <div className="flex items-center gap-2 text-amber-300 font-medium">
                <KeyRound className="size-4 shrink-0" />
                {!data.hasMainKey
                  ? t('ยังไม่มีคีย์หลักของเกม — ระบบเปิดเฉพาะไฟล์ที่ไม่เข้ารหัสได้ แต่ชุดที่เข้ารหัสยังรอคีย์ของคุณ', 'No primary key is configured — unencrypted files work, while encrypted packs are waiting for your authorized key')
                  : t(`พบ ${num(data.containersWaitingForKey)} ชุดข้อมูลที่ต้องใช้คีย์เฉพาะชุดซึ่งยังไม่มีในเครื่อง (ส่วนอื่นที่เปิดได้ยังคงใช้งานได้ตามปกติ)`, `${num(data.containersWaitingForKey)} pack(s) require keys not currently available; all readable content remains accessible`)}
              </div>
              <Button onClick={() => go('locked')}>
                {t('จัดการคีย์และดูรายการที่ล็อก', 'Manage keys & locked items')}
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
            <Button onClick={() => go('locked')}>{t('ค้นหาไฟล์ที่รู้ชื่อ (57,568+)', 'Search known locked paths')}</Button>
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
      <span className="truncate text-[11px] text-neutral-500">{sub}</span>
    </button>
  )
}

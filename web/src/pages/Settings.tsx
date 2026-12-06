import { useState, type ReactNode } from 'react'
import { Cpu, FolderOpen, FolderSearch, Layers, RefreshCw, Trash2, X } from 'lucide-react'
import { get, send, type Settings as Data, type Status } from '@/lib/api'
import { useLoad } from '@/lib/hooks'
import { useLang } from '@/lib/lang'
import { bytes, errorText, num } from '@/lib/util'
import { Badge, Button, Check, Note, Page, Panel, Spinner, Tabs, toast } from '@/ui'
import { EnvironmentDoctor } from '@/ui/EnvironmentDoctor'

type EngineCapability = { feature: string; status: string; note: string }
type EngineProfile = {
  id: string; gameName: string; engine: string; engineVersion: string
  adapterId: string; preferredRendererId: string; gameDir?: string | null; gameDetected: boolean
  supportedFeatures: string[]; unsupportedFeatures: string[]; knownLimitations: string[]; renderPipeline?: string | null
}
type EngineBackend = {
  id: string; displayName: string; engine: string; processIsolated: boolean
  availability: string; runtimePath?: string | null; detail: string; capabilities: EngineCapability[]
}
type EngineProfilesResponse = {
  activeProfileId: string; activeRendererId: string; profiles: EngineProfile[]; backends: EngineBackend[]
}

export default function Settings() {
  const { t, language, setLanguage } = useLang()
  const settings = useLoad((signal) => get<Data>('settings', {}, signal), [])
  const status = useLoad((signal) => get<Status>('status', {}, signal), [])
  const memory = useLoad((signal) => get<{ managedBytes: number; workingSetBytes: number }>('system/memory', {}, signal), [])
  const engines = useLoad((signal) => get<EngineProfilesResponse>('engine/profiles', {}, signal), [])
  const [busy, setBusy] = useState(false)

  const selectProfile = async (id: string) => {
    setBusy(true)
    try {
      await send('POST', 'engine/profile/select', { id })
      engines.reload()
      toast(t('เปลี่ยนโปรไฟล์เกมและตัวประมวลผลภาพแล้ว', 'Switched game profile & renderer backend'))
    } catch (error) { toast(errorText(error), true) }
    setBusy(false)
  }

  const selectRenderer = async (id: string) => {
    setBusy(true)
    try {
      await send('POST', 'engine/renderer/select', { id })
      engines.reload()
      toast(t('เปลี่ยนตัวเรนเดอร์แล้ว', 'Switched renderer backend'))
    } catch (error) { toast(errorText(error), true) }
    setBusy(false)
  }

  const trimMemory = async () => {
    setBusy(true)
    try {
      const res = await send<{ freedWorkingSetBytes: number; afterWorkingSetBytes: number }>('POST', 'system/trim-memory')
      toast(`${t('คืน RAM', 'Reclaimed RAM')} ${bytes(res.freedWorkingSetBytes)} (${t('เหลือ', 'now')} ${bytes(res.afterWorkingSetBytes)})`)
      memory.reload()
    } catch (error) { toast(errorText(error), true) }
    setBusy(false)
  }

  const clearCache = async () => {
    setBusy(true)
    try {
      const { freedBytes } = await send<{ freedBytes: number }>('POST', 'cache/clear')
      toast(`${t('คืนพื้นที่', 'Freed')} ${bytes(freedBytes)}`)
      settings.reload()
    } catch (error) { toast(errorText(error), true) }
    setBusy(false)
  }

  const clearLibrary = async () => {
    setBusy(true)
    try {
      const { freedBytes } = await send<{ freedBytes: number }>('POST', 'system/clear-library', { includeMediaCache: true })
      toast(`${t('ล้างไฟล์ที่แตกและแคชแล้ว คืนพื้นที่', 'Cleared extracted library & cache, freed')} ${bytes(freedBytes)}`)
      settings.reload()
    } catch (error) { toast(errorText(error), true) }
    setBusy(false)
  }

  const pickGame = async () => {
    setBusy(true)
    try {
      const res = await send<{ path: string | null }>('POST', 'system/pick-folder', {
        title: t('เลือกโฟลเดอร์ติดตั้งเกม Silver Palace', 'Select Silver Palace installation folder'),
      })
      if (res.path) {
        await send('PUT', 'settings', { gameDir: res.path })
        toast(t('อัปเดตโฟลเดอร์เกมแล้ว', 'Updated game folder'))
        settings.reload()
        status.reload()
      }
    } catch (error) { toast(errorText(error), true) }
    setBusy(false)
  }

  const detectGame = async () => {
    setBusy(true)
    try {
      const res = await send<{ candidates: { path: string; source: string }[]; current: string }>('POST', 'system/detect-game')
      if (res.candidates.length > 0) {
        await send('PUT', 'settings', { gameDir: res.candidates[0].path })
        toast(t(`พบเกมจาก ${res.candidates[0].source}`, `Detected game via ${res.candidates[0].source}`))
        settings.reload()
        status.reload()
      } else {
        toast(t('ไม่พบโฟลเดอร์เกมในตำแหน่งมาตรฐาน กรุณาเลือกเอง', 'No installation found automatically; please pick the folder'), true)
      }
    } catch (error) { toast(errorText(error), true) }
    setBusy(false)
  }

  const pickDecoder = async () => {
    setBusy(true)
    try {
      const res = await send<{ path: string | null }>('POST', 'system/pick-file', {
        title: t('เลือก vgmstream-cli.exe', 'Select vgmstream-cli.exe'),
        filter: 'vgmstream-cli.exe|vgmstream-cli.exe|Executable (*.exe)|*.exe|All files (*.*)|*.*',
      })
      if (res.path) {
        await send('PUT', 'settings', { audioDecoder: res.path })
        toast(t('อัปเดตตัวถอดเสียงแล้ว', 'Updated sound decoder'))
        settings.reload()
      }
    } catch (error) { toast(errorText(error), true) }
    setBusy(false)
  }

  const clearDecoder = async () => {
    setBusy(true)
    try {
      await send('PUT', 'settings', { audioDecoder: '' })
      toast(t('ล้างตัวถอดเสียงแล้ว', 'Cleared sound decoder'))
      settings.reload()
    } catch (error) { toast(errorText(error), true) }
    setBusy(false)
  }

  const toggle = async (patch: Partial<Data>) => {
    try {
      await send('PUT', 'settings', patch)
      settings.reload()
    } catch (error) { toast(errorText(error), true) }
  }

  const pickBlender = async () => {
    setBusy(true)
    try {
      const res = await send<{ path: string | null }>('POST', 'system/pick-file', {
        title: t('เลือกไฟล์ blender.exe', 'Select blender.exe'),
        filter: 'blender.exe|blender.exe|Executable (*.exe)|*.exe|All files (*.*)|*.*',
      })
      if (res.path) {
        await send('PUT', 'settings', { blenderPath: res.path })
        toast(t('อัปเดตพาธ Blender แล้ว', 'Updated Blender path'))
        settings.reload()
        engines.reload()
      }
    } catch (error) { toast(errorText(error), true) }
    setBusy(false)
  }

  const clearBlender = async () => {
    setBusy(true)
    try {
      await send('PUT', 'settings', { blenderPath: '' })
      toast(t('ล้างพาธ Blender แล้ว (ใช้การตรวจหาอัตโนมัติ)', 'Cleared Blender path (using auto-detect)'))
      settings.reload()
      engines.reload()
    } catch (error) { toast(errorText(error), true) }
    setBusy(false)
  }

  const pickUeFolder = async () => {
    setBusy(true)
    try {
      const res = await send<{ path: string | null }>('POST', 'system/pick-folder', {
        title: t('เลือกโฟลเดอร์ Unreal Engine 5.4 (UE_5.4)', 'Select Unreal Engine 5.4 folder (UE_5.4)'),
      })
      if (res.path) {
        await send('PUT', 'settings', { unrealEnginePath: res.path })
        toast(t('อัปเดตพาธ Unreal Engine 5.4 แล้ว', 'Updated Unreal Engine 5.4 path'))
        settings.reload()
        engines.reload()
      }
    } catch (error) { toast(errorText(error), true) }
    setBusy(false)
  }

  const pickUeProject = async () => {
    setBusy(true)
    try {
      const res = await send<{ path: string | null }>('POST', 'system/pick-file', {
        title: t('เลือกไฟล์ .uproject ของ UE 5.4', 'Select UE 5.4 .uproject file'),
        filter: 'Unreal Project (*.uproject)|*.uproject|All files (*.*)|*.*',
      })
      if (res.path) {
        await send('PUT', 'settings', { unrealProjectPath: res.path })
        toast(t('อัปเดตไฟล์ .uproject แล้ว', 'Updated UE 5.4 .uproject path'))
        settings.reload()
        engines.reload()
      }
    } catch (error) { toast(errorText(error), true) }
    setBusy(false)
  }

  const s = settings.data, c = status.data?.counts
  return (
    <Page title={t('ตั้งค่า', 'Settings')}>
      <Panel className="h-fit w-full max-w-2xl !gap-4 !p-4">
        <Line label={t('ภาษา', 'Language')}><Tabs value={language} onChange={setLanguage} items={[['th', 'ไทย'], ['en', 'English']]} /></Line>
        {settings.error ? <Note error>{settings.error}</Note> : !s ? <Spinner /> : <>
          <Line label={t('การทำงานอัตโนมัติ', 'Automation')}>
            <div className="flex flex-col gap-2">
              <Check label={t('เริ่มสแกนและตรวจสอบอัตโนมัติเมื่อเปิดโปรแกรม', 'Start automatic scan & validation on application launch')}
                checked={s.autoProcessOnLaunch ?? true} onChange={(v) => void toggle({ autoProcessOnLaunch: v })} />
              <Check label={t('แตกไฟล์ที่รองรับทั้งหมดอัตโนมัติตอนเปิดโปรแกรม (อาจใช้เวลาและพื้นที่ดิสก์มาก)', 'Automatically extract all supported assets on launch (may take longer & use more disk space)')}
                checked={s.autoExtractAllOnLaunch ?? false} onChange={(v) => void toggle({ autoExtractAllOnLaunch: v })} />
            </div>
          </Line>
          <Line label={t('แคช', 'Cache')}>
            <span className="font-mono">{bytes(s.cacheBytes)}</span>
            <Button variant="danger" loading={busy} icon={<Trash2 />} onClick={() => void clearCache()}>{t('ล้างแคช', 'Clear cache')}</Button>
            <Button variant="danger" loading={busy} icon={<Trash2 />} onClick={() => void clearLibrary()}>{t('ล้างไฟล์ที่แตกแล้ว & แคช', 'Clear extracted library')}</Button>
          </Line>
          <Line label={t('หน่วยความจำ', 'Memory')}>
            <span className="font-mono">{memory.data ? bytes(memory.data.workingSetBytes) : '—'}</span>
            <Button loading={busy} icon={<RefreshCw />} onClick={() => void trimMemory()}>{t('คืน RAM', 'Reclaim RAM')}</Button>
          </Line>
          <Line label={t('โฟลเดอร์แคช', 'Cache folder')}><span className="break-all text-neutral-400">{s.cacheDir}</span></Line>
          <Line label={t('โฟลเดอร์ส่งออก', 'Export folder')}>
            <span className="break-all text-neutral-400">{s.outputDir}</span>
            <Button icon={<FolderOpen />} onClick={() => { send('POST', 'reveal', {}).catch((error) => toast(errorText(error), true)) }}>{t('เปิด', 'Open')}</Button>
          </Line>
          <Line label={t('โฟลเดอร์เกม', 'Game folder')}>
            <span className="break-all text-neutral-400">{s.gameDir || status.data?.gameDir || t('ยังไม่ได้ตั้งค่า', 'Not configured')}</span>
            <Button icon={<FolderSearch />} loading={busy} onClick={() => void pickGame()}>{t('เลือก…', 'Browse…')}</Button>
            <Button icon={<RefreshCw />} loading={busy} onClick={() => void detectGame()}>{t('ตรวจหาอัตโนมัติ', 'Auto-detect')}</Button>
          </Line>
          <Line label={t('ตัวถอดเสียง', 'Sound decoder')}>
            <span className="break-all text-neutral-400">{s.audioDecoder || t('ยังไม่ได้ตั้งค่า (วิดีโอและเสียงจะเงียบ)', 'Not configured (video & audio will be silent)')}</span>
            <Button icon={<FolderSearch />} loading={busy} onClick={() => void pickDecoder()}>{t('เลือก…', 'Browse…')}</Button>
            {s.audioDecoder && <Button icon={<X />} loading={busy} onClick={() => void clearDecoder()}>{t('ล้าง', 'Clear')}</Button>}
          </Line>
        </>}
        {c && <Line label={t('เปิดได้', 'Readable')}><span className="text-neutral-400">{num(c.files)} {t('ไฟล์', 'files')} · {num(c.paks)} pak · {num(c.utocs)} utoc</span></Line>}
        {c && <Line label={t('ล็อก', 'Locked')}><span className="text-neutral-400">{num(c.lockedPaks)} pak · {num(c.lockedUtocs)} utoc</span></Line>}
      </Panel>

      <EnvironmentDoctor onChanged={() => { settings.reload(); engines.reload() }} />

      {engines.data && (
        <Panel className="mt-4 h-fit w-full max-w-4xl !gap-4 !p-4">
          <div className="flex items-center gap-2 font-semibold text-neutral-100">
            <Cpu className="size-4 text-sky-400" />
            <span>{t('โปรไฟล์เกมและสถาปัตยกรรมหลายเอนจิน', 'Multi-Engine Game Profiles & Renderer Backends')}</span>
          </div>
          <div className="grid gap-3 md:grid-cols-2">
            {engines.data.profiles.map((p) => {
              const active = p.id === engines.data!.activeProfileId
              return (
                <div key={p.id} className={`rounded-xl border p-3 text-xs ${active ? 'border-sky-400/50 bg-sky-500/10' : 'border-white/[.08] bg-black/25'}`}>
                  <div className="flex items-center justify-between gap-2">
                    <span className="font-semibold text-white">{p.gameName}</span>
                    <div className="flex items-center gap-1.5">
                      <Badge tone={p.gameDetected ? 'green' : 'amber'}>{p.gameDetected ? t('พบเกมในเครื่อง', 'Detected') : t('ยังไม่พบ', 'Not Found')}</Badge>
                      <Badge tone="blue">{p.engine}</Badge>
                    </div>
                  </div>
                  <div className="mt-1 text-[11px] text-neutral-300">{p.engineVersion}</div>
                  <div className="mt-1 font-mono text-[10px] text-neutral-400">Adapter: {p.adapterId} · Preferred: {p.preferredRendererId}</div>
                  {p.renderPipeline && <div className="mt-0.5 text-[10px] text-neutral-400">Pipeline: {p.renderPipeline}</div>}
                  <div className="mt-2 flex items-center justify-between gap-2">
                    <span className="truncate text-[10px] text-neutral-500">{p.knownLimitations[0]}</span>
                    <Button disabled={busy || active} onClick={() => void selectProfile(p.id)}>
                      {active ? t('ใช้งานอยู่', 'Active') : t('เลือกโปรไฟล์', 'Select')}
                    </Button>
                  </div>
                </div>
              )
            })}
          </div>

          <div className="flex items-center gap-2 pt-1 font-semibold text-neutral-200">
            <Layers className="size-4 text-emerald-400" />
            <span>{t('แบ็กเอนด์เรนเดอร์ที่ติดตั้ง', 'Registered Renderer Backends')}</span>
          </div>
          <div className="grid gap-2 md:grid-cols-2">
            {engines.data.backends.map((b) => {
              const active = b.id === engines.data!.activeRendererId
              const tone = b.availability === 'Available' ? 'green' : b.availability === 'BundleExportOnly' ? 'blue' : 'amber'
              return (
                <div key={b.id} className={`rounded-xl border p-3 text-xs ${active ? 'border-emerald-400/50 bg-emerald-500/10' : 'border-white/[.08] bg-black/25'}`}>
                  <div className="flex items-center justify-between gap-2">
                    <span className="font-medium text-white">{b.displayName}</span>
                    <Badge tone={tone}>{b.availability}</Badge>
                  </div>
                  <div className="mt-1 text-[11px] text-neutral-400">{b.detail}</div>
                  {b.capabilities?.length > 0 && (
                    <div className="mt-2 flex flex-wrap gap-1">
                      {b.capabilities.slice(0, 4).map((cap) => (
                        <Badge key={cap.feature} tone={cap.status === 'Native' ? 'green' : cap.status === 'Reconstructed' ? 'blue' : 'amber'}>
                          {cap.feature}: {cap.status}
                        </Badge>
                      ))}
                    </div>
                  )}
                  <div className="mt-2 flex items-center justify-between text-[10px] text-neutral-500">
                    <span>{b.processIsolated ? 'Isolated Process' : 'In-App WebGL2'}</span>
                    <Button disabled={busy || active} onClick={() => void selectRenderer(b.id)}>
                      {active ? t('กำลังใช้งาน', 'Selected') : t('ใช้ตัวนี้', 'Use Backend')}
                    </Button>
                  </div>
                </div>
              )
            })}
          </div>
          {s && (
            <div className="mt-2 flex flex-col gap-2 border-t border-white/[.08] pt-3 text-xs">
              <Line label={t('Blender (blender.exe)', 'Blender (blender.exe)')}>
                <span className="break-all text-neutral-400">{s.blenderPath || t('ตรวจหาอัตโนมัติ (ยังไม่ได้กำหนด)', 'Auto-detect (not set)')}</span>
                <Button icon={<FolderSearch />} loading={busy} onClick={() => void pickBlender()}>{t('เลือก…', 'Browse…')}</Button>
                {s.blenderPath && <Button icon={<X />} loading={busy} onClick={() => void clearBlender()}>{t('ล้าง', 'Clear')}</Button>}
              </Line>
              <Line label={t('โฟลเดอร์ UE 5.4', 'UE 5.4 folder')}>
                <span className="break-all text-neutral-400">{s.unrealEnginePath || t('ตรวจหาอัตโนมัติ (ยังไม่ได้กำหนด)', 'Auto-detect (not set)')}</span>
                <Button icon={<FolderSearch />} loading={busy} onClick={() => void pickUeFolder()}>{t('เลือก…', 'Browse…')}</Button>
              </Line>
              <Line label={t('โปรเจกต์ UE 5.4', 'UE 5.4 .uproject')}>
                <span className="break-all text-neutral-400">{s.unrealProjectPath || 'unreal_poc/DeducerUe54Poc/DeducerUe54Poc.uproject'}</span>
                <Button icon={<FolderSearch />} loading={busy} onClick={() => void pickUeProject()}>{t('เลือก…', 'Browse…')}</Button>
              </Line>
              <Line label={t('ค่าเริ่มต้นเรนเดอร์', 'Render defaults')}>
                <span className="font-mono text-neutral-300">
                  {s.defaultRenderWidth ?? 1280}x{s.defaultRenderHeight ?? 720} · {s.defaultRenderSamples ?? 24} samples · timeout {s.renderTimeoutSeconds ?? 240}s
                </span>
              </Line>
            </div>
          )}
        </Panel>
      )}
    </Page>
  )
}

const Line = ({ label, children }: { label: string; children: ReactNode }) => (
  <div className="flex flex-wrap items-center gap-3"><span className="w-32 shrink-0 text-neutral-500">{label}</span>{children}</div>
)

import { useState, type ReactNode } from 'react'
import { FolderOpen, FolderSearch, RefreshCw, Trash2, X } from 'lucide-react'
import { get, send, type Settings as Data, type Status } from '@/lib/api'
import { useLoad } from '@/lib/hooks'
import { useLang } from '@/lib/lang'
import { bytes, errorText, num } from '@/lib/util'
import { Button, Check, Note, Page, Panel, Spinner, Tabs, toast } from '@/ui'

export default function Settings() {
  const { t, language, setLanguage } = useLang()
  const settings = useLoad((signal) => get<Data>('settings', {}, signal), [])
  const status = useLoad((signal) => get<Status>('status', {}, signal), [])
  const memory = useLoad((signal) => get<{ managedBytes: number; workingSetBytes: number }>('system/memory', {}, signal), [])
  const [busy, setBusy] = useState(false)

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
    </Page>
  )
}

const Line = ({ label, children }: { label: string; children: ReactNode }) => (
  <div className="flex flex-wrap items-center gap-3"><span className="w-32 shrink-0 text-neutral-500">{label}</span>{children}</div>
)

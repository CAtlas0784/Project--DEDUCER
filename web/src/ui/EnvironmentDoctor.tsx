import { useState } from 'react'
import { AlertTriangle, CheckCircle2, ChevronDown, ChevronRight, Download, FolderArchive, FolderSearch, RefreshCw, Wrench, XCircle } from 'lucide-react'
import { get, send, type EnvironmentCheckReport, type EnvironmentToolItem } from '@/lib/api'
import { useLoad } from '@/lib/hooks'
import { useLang } from '@/lib/lang'
import { errorText } from '@/lib/util'
import { Badge, Button, Panel, Spinner, toast } from '@/ui'

export function EnvironmentDoctor({ compact = false, onChanged }: { compact?: boolean; onChanged?: () => void }) {
  const { language, t } = useLang()
  const report = useLoad((signal) => get<EnvironmentCheckReport>('environment/check', {}, signal), [])
  const [busyId, setBusyId] = useState<string | null>(null)
  const [installLog, setInstallLog] = useState<string | null>(null)
  const [showUeGuide, setShowUeGuide] = useState(false)

  const refresh = () => {
    report.reload()
    onChanged?.()
  }

  const openDownload = async (id: string) => {
    setBusyId(id)
    try {
      await send('POST', 'environment/open-download', { id })
    } catch (e) {
      toast(errorText(e), true)
    } finally {
      setBusyId(null)
    }
  }

  const installWinget = async (item: EnvironmentToolItem) => {
    const ok = window.confirm(t(
      `ต้องการติดตั้ง ${item.name} (${item.fix.wingetId}) ผ่าน winget ตอนนี้หรือไม่?`,
      `Install ${item.name} (${item.fix.wingetId}) via winget now?`))
    if (!ok) return
    setBusyId(item.id)
    setInstallLog(null)
    try {
      const res = await send<{ ok: boolean; exitCode: number; output: string }>('POST', 'environment/install-winget', { id: item.id })
      setInstallLog(res.output || `winget exit ${res.exitCode}`)
      if (res.ok) toast(t(`ติดตั้ง ${item.name} สำเร็จ`, `Installed ${item.name}`))
      else toast(t(`ติดตั้ง ${item.name} ไม่สำเร็จ (ดูรายละเอียดด้านล่าง)`, `${item.name} install failed`), true)
      refresh()
    } catch (e) {
      toast(errorText(e), true)
    } finally {
      setBusyId(null)
    }
  }

  const browseTool = async (item: EnvironmentToolItem) => {
    setBusyId(item.id)
    try {
      if (item.id === 'unreal54') {
        const res = await send<{ path: string | null }>('POST', 'system/pick-folder', {
          title: t('เลือกโฟลเดอร์ Unreal Engine 5.4 (UE_5.4)', 'Select Unreal Engine 5.4 folder (UE_5.4)'),
        })
        if (res.path) {
          await send('PUT', 'settings', { unrealEnginePath: res.path })
          toast(t('อัปเดตโฟลเดอร์ UE 5.4 แล้ว', 'Updated UE 5.4 folder'))
          refresh()
        }
      } else {
        const title = item.id === 'blender'
          ? t('เลือกไฟล์ blender.exe', 'Select blender.exe')
          : t('เลือกไฟล์ vgmstream-cli.exe', 'Select vgmstream-cli.exe')
        const filter = item.id === 'blender'
          ? 'blender.exe|blender.exe|Executable (*.exe)|*.exe|All files (*.*)|*.*'
          : 'vgmstream-cli.exe|vgmstream-cli.exe|Executable (*.exe)|*.exe|All files (*.*)|*.*'
        const res = await send<{ path: string | null }>('POST', 'system/pick-file', { title, filter })
        if (res.path) {
          await send('PUT', 'settings', item.id === 'blender' ? { blenderPath: res.path } : { audioDecoder: res.path })
          toast(t(`บันทึกที่อยู่ ${item.name} แล้ว`, `Saved ${item.name} path`))
          refresh()
        }
      }
    } catch (e) {
      toast(errorText(e), true)
    } finally {
      setBusyId(null)
    }
  }

  const importVgmZip = async () => {
    setBusyId('vgmstream')
    try {
      const picked = await send<{ path: string | null }>('POST', 'system/pick-file', {
        title: t('เลือกไฟล์ vgmstream-win64.zip', 'Select vgmstream-win64.zip'),
        filter: 'Zip archives (*.zip)|*.zip|All files (*.*)|*.*',
      })
      if (picked.path) {
        await send('POST', 'environment/import-vgmstream-zip', { zipPath: picked.path })
        toast(t('นำเข้า vgmstream และตั้งค่าให้แล้ว', 'Imported vgmstream and configured audio decoder'))
        refresh()
      }
    } catch (e) {
      toast(errorText(e), true)
    } finally {
      setBusyId(null)
    }
  }

  const items = (report.data?.items ?? []).filter((it) => {
    if (it.id === 'renderScripts' && it.status === 'found') return false
    if (compact && it.id === 'unreal54') return false
    return true
  })

  return (
    <Panel className={compact ? '!gap-3 !p-3' : 'mt-4 h-fit w-full max-w-4xl !gap-3 !p-4'}>
      <div className="flex flex-wrap items-center justify-between gap-2">
        <div className="flex items-center gap-2 font-semibold text-neutral-100">
          <Wrench className="size-4 text-emerald-400" />
          <span>{t('ตรวจความพร้อมเครื่องมือเสริม (Setup Doctor)', 'Optional Tools & Requirements (Setup Doctor)')}</span>
        </div>
        <Button icon={<RefreshCw />} loading={report.loading} onClick={refresh}>{t('ตรวจอีกครั้ง', 'Re-check')}</Button>
      </div>
      <p className="text-[11px] text-neutral-400">
        {t('เครื่องมือเหล่านี้ไม่บังคับ — แอปหลักใช้งานได้ทันที แต่ถ้าติดตั้งเพิ่มจะปลดล็อกเสียงและภาพเรนเดอร์คุณภาพสูง',
          'All tools below are optional — the core app works without them, and installing them unlocks audio and high-quality rendering.')}
      </p>

      {report.loading && !report.data ? <Spinner /> : report.error ? (
        <p className="text-xs text-amber-300">{report.error}</p>
      ) : (
        <div className="flex flex-col gap-2.5">
          {items.map((item) => {
            const busy = busyId === item.id
            const badge = item.status === 'found'
              ? { tone: 'green' as const, icon: <CheckCircle2 className="size-3.5 text-emerald-400" />, label: t('พร้อมใช้งาน', 'Ready') }
              : item.status === 'outdated' || item.status === 'misconfigured'
                ? { tone: 'amber' as const, icon: <AlertTriangle className="size-3.5 text-amber-400" />, label: item.status === 'outdated' ? t('เวอร์ชันเก่า', 'Outdated') : t('พาธไม่ถูกต้อง', 'Invalid path') }
                : { tone: 'amber' as const, icon: <XCircle className="size-3.5 text-neutral-400" />, label: t('ยังไม่มี (ไม่บังคับ)', 'Missing (Optional)') }

            return (
              <div key={item.id} className="rounded-xl border border-white/[.08] bg-black/25 p-3 text-xs">
                <div className="flex flex-wrap items-center justify-between gap-2">
                  <div className="flex items-center gap-2">
                    {badge.icon}
                    <span className="font-semibold text-white">{item.name}</span>
                    {item.version && <Badge tone="blue">v{item.version}</Badge>}
                    <Badge tone={badge.tone}>{badge.label}</Badge>
                  </div>
                  {item.source && <span className="text-[10px] text-neutral-500">{item.source}</span>}
                </div>

                <p className="mt-1 text-[11px] text-neutral-300">
                  {language === 'th' ? item.unlocksTh : item.unlocksEn}
                </p>
                {item.foundPath && <p className="mt-1 break-all font-mono text-[10px] text-neutral-400">{item.foundPath}</p>}
                {item.status !== 'found' && (
                  <p className="mt-1 text-[10px] text-neutral-500">
                    {(language === 'th' ? item.fix.hintTh : item.fix.hintEn) || item.detail}
                  </p>
                )}

                {item.id !== 'renderScripts' && (
                  <div className="mt-2 flex flex-wrap items-center gap-2">
                    {item.id === 'blender' && report.data?.wingetAvailable && item.status !== 'found' && (
                      <Button variant="primary" icon={<Download />} loading={busy} onClick={() => void installWinget(item)}>
                        {t('ติดตั้งให้ (winget)', 'Install via winget')}
                      </Button>
                    )}
                    {item.id === 'vgmstream' && (
                      <Button icon={<FolderArchive />} loading={busy} onClick={() => void importVgmZip()}>
                        {t('นำเข้าจากไฟล์ .zip', 'Import .zip')}
                      </Button>
                    )}
                    {item.fix.url && (
                      <Button icon={<Download />} loading={busy} onClick={() => void openDownload(item.id)}>
                        {t('เปิดหน้าดาวน์โหลด', 'Download page')}
                      </Button>
                    )}
                    <Button icon={<FolderSearch />} loading={busy} onClick={() => void browseTool(item)}>
                      {item.id === 'unreal54' ? t('เลือกโฟลเดอร์…', 'Browse folder…') : t('ฉันติดตั้งแล้ว เลือกไฟล์เอง', 'Browse .exe…')}
                    </Button>
                    {item.id === 'unreal54' && (
                      <button type="button" onClick={() => setShowUeGuide((v) => !v)}
                        className="flex items-center gap-1 text-[11px] text-neutral-400 hover:text-white">
                        {showUeGuide ? <ChevronDown className="size-3.5" /> : <ChevronRight className="size-3.5" />}
                        {t('วิธีติดตั้ง UE 5.4 (ขั้นสูง)', 'UE 5.4 setup guide')}
                      </button>
                    )}
                  </div>
                )}

                {item.id === 'unreal54' && showUeGuide && (
                  <ol className="mt-2 list-decimal space-y-1 pl-5 text-[11px] text-neutral-400">
                    <li>{t('ติดตั้ง Epic Games Launcher แล้วลง Unreal Engine 5.4 (ต้องใช้พื้นที่ว่าง ~40–60 GB)', 'Install Epic Games Launcher and Unreal Engine 5.4 (~40–60 GB disk space).')}</li>
                    <li>{t('เปิดโปรเจกต์ UE 5.4 แล้วเปิดใช้งาน plugin ชื่อ Python Editor Script Plugin', 'Open your UE 5.4 project and enable "Python Editor Script Plugin".')}</li>
                    <li>{t('กลับมากด "ตรวจอีกครั้ง" หรือเลือกโฟลเดอร์ UE_5.4 ด้านบน', 'Click "Re-check" or browse to the UE_5.4 folder above.')}</li>
                  </ol>
                )}
              </div>
            )
          })}
        </div>
      )}

      {installLog && (
        <pre className="max-h-40 overflow-auto rounded-lg bg-black/50 p-2 font-mono text-[10px] text-neutral-300">{installLog}</pre>
      )}
    </Panel>
  )
}

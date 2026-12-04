import { useState, type ReactNode } from 'react'
import { FolderOpen, Trash2 } from 'lucide-react'
import { get, send, type Settings as Data, type Status } from '@/lib/api'
import { useLoad } from '@/lib/hooks'
import { useLang } from '@/lib/lang'
import { bytes, errorText, num } from '@/lib/util'
import { Button, Note, Page, Panel, Spinner, Tabs, toast } from '@/ui'

export default function Settings() {
  const { t, language, setLanguage } = useLang()
  const settings = useLoad((signal) => get<Data>('settings', {}, signal), [])
  const status = useLoad((signal) => get<Status>('status', {}, signal), [])
  const [busy, setBusy] = useState(false)
  const clear = async () => {
    setBusy(true)
    try {
      const { freedBytes } = await send<{ freedBytes: number }>('POST', 'cache/clear')
      toast(`${t('คืนพื้นที่', 'Freed')} ${bytes(freedBytes)}`)
      settings.reload()
    } catch (error) { toast(errorText(error), true) }
    setBusy(false)
  }
  const s = settings.data, c = status.data?.counts
  return (
    <Page title={t('ตั้งค่า', 'Settings')}>
      <Panel className="h-fit w-full max-w-2xl !gap-4 !p-4">
        <Line label={t('ภาษา', 'Language')}><Tabs value={language} onChange={setLanguage} items={[['th', 'ไทย'], ['en', 'English']]} /></Line>
        {settings.error ? <Note error>{settings.error}</Note> : !s ? <Spinner /> : <>
          <Line label={t('แคช', 'Cache')}><span className="font-mono">{bytes(s.cacheBytes)}</span><Button variant="danger" loading={busy} icon={<Trash2 />} onClick={() => void clear()}>{t('ล้างแคช', 'Clear cache')}</Button></Line>
          <Line label={t('โฟลเดอร์แคช', 'Cache folder')}><span className="break-all text-neutral-400">{s.cacheDir}</span></Line>
          <Line label={t('โฟลเดอร์ส่งออก', 'Export folder')}><span className="break-all text-neutral-400">{s.outputDir}</span><Button icon={<FolderOpen />} onClick={() => { send('POST', 'reveal', {}).catch((error) => toast(errorText(error), true)) }}>{t('เปิด', 'Open')}</Button></Line>
        </>}
        {status.data && <Line label={t('โฟลเดอร์เกม', 'Game folder')}><span className="break-all text-neutral-400">{status.data.gameDir}</span></Line>}
        {c && <Line label={t('เปิดได้', 'Readable')}><span className="text-neutral-400">{num(c.files)} {t('ไฟล์', 'files')} · {num(c.paks)} pak · {num(c.utocs)} utoc</span></Line>}
        {c && <Line label={t('ล็อก', 'Locked')}><span className="text-neutral-400">{num(c.lockedPaks)} pak · {num(c.lockedUtocs)} utoc</span></Line>}
      </Panel>
    </Page>
  )
}

const Line = ({ label, children }: { label: string; children: ReactNode }) => (
  <div className="flex flex-wrap items-center gap-3"><span className="w-32 shrink-0 text-neutral-500">{label}</span>{children}</div>
)

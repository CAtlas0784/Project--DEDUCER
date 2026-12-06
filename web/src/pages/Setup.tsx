import { useEffect, useState, type FormEvent, type ReactNode } from 'react'
import { CheckCircle2, Circle } from 'lucide-react'
import { get, send } from '@/lib/api'
import { useLang } from '@/lib/lang'
import { errorText } from '@/lib/util'
import { Button, Input } from '@/ui'
import { EnvironmentDoctor } from '@/ui/EnvironmentDoctor'

type SetupView = { gameDir: string; gameFound: boolean; keySet: boolean; keyFrom: string; audioDecoder: string; decoderFound: boolean }

/**
 * First-run screen, shown instead of an error while the game folder or key is missing. Saving writes
 * config/settings.json and opens the game again; the key is sent once and never read back.
 */
export function Setup({ reason, done, skip }: { reason: string; done: () => void; skip?: () => void }) {
  const { t } = useLang()
  const [view, setView] = useState<SetupView | null>(null)
  const [form, setForm] = useState({ gameDir: '', aesKey: '', keyFrom: '', audioDecoder: '' })
  const [busy, setBusy] = useState(false)
  const [error, setError] = useState('')
  useEffect(() => {
    get<SetupView>('setup').then((v) => {
      setView(v)
      setForm({ gameDir: v.gameDir, aesKey: '', keyFrom: v.keyFrom, audioDecoder: v.audioDecoder })
    }).catch((e) => setError(errorText(e)))
  }, [])
  const field = (name: keyof typeof form) => ({ value: form[name], onChange: (e: { target: { value: string } }) => setForm({ ...form, [name]: e.target.value }) })
  const save = async (e: FormEvent) => {
    e.preventDefault()
    setBusy(true)
    setError('')
    try {
      const result = await send<{ ready: boolean; error?: string }>('POST', 'setup', form)
      if (result.ready) done()
      else setError(result.error ?? t('ยังเปิดเกมไม่ได้', 'The game could not be opened'))
    } catch (e) { setError(errorText(e)) } finally { setBusy(false) }
  }
  const keyReady = !!form.aesKey || !!form.keyFrom || !!view?.keySet
  return (
    <form onSubmit={save} className="mx-auto flex max-w-xl flex-col gap-5 px-6 py-10">
      <div className="flex flex-col gap-1">
        <h1 className="text-lg font-semibold">{t('ตั้งค่าครั้งแรก', 'First-time setup')}</h1>
        <p className="text-neutral-400">{t('บอกแอปว่าเกมอยู่ที่ไหน และใส่คีย์ของเกม แล้วกดเริ่มใช้งาน ค่าจะถูกเก็บใน config/settings.json ในเครื่องนี้เท่านั้น',
          'Tell the app where the game is and give it the game’s key, then start. The values are kept in config/settings.json on this computer only.')}</p>
      </div>
      <Step done={!!view?.gameFound || !!form.gameDir} title={t('1. โฟลเดอร์เกม', '1. Game folder')}
        hint={t('โฟลเดอร์ที่มีโฟลเดอร์ SilverPalace อยู่ข้างใน คลิกขวาที่โฟลเดอร์ใน Explorer แล้วเลือก "คัดลอกเป็นพาธ" มาวางได้',
          'The folder that has SilverPalace inside. In Explorer, right-click the folder, choose "Copy as path" and paste it here.')}>
        <Input {...field('gameDir')} placeholder="C:\Program Files\...\Silver Palace" spellCheck={false} />
      </Step>
      <Step done={keyReady} title={t('2. คีย์ AES ของเกม', '2. The game’s AES key')}
        hint={view?.keySet ? t('ตั้งคีย์ไว้แล้ว เว้นว่างไว้เพื่อใช้คีย์เดิม', 'A key is already set; leave this empty to keep it.')
          : t('hex 64 ตัว แอปนี้ไม่มีคีย์ให้ หรือใส่ที่อยู่ไฟล์ JSON ที่มี aes_keys.SilverPalace แทนก็ได้',
            '64 hexadecimal digits; this app does not come with one. Or give the path of a JSON file with aes_keys.SilverPalace.')}>
        <Input {...field('aesKey')} type="password" autoComplete="off" placeholder={view?.keySet ? t('(ใช้คีย์เดิม)', '(keep the key)') : '0x…'} spellCheck={false} />
        <Input {...field('keyFrom')} placeholder={t('หรือ ไฟล์ JSON ที่มีคีย์ (ไม่ใส่ก็ได้)', 'or a JSON file with the key (optional)')} spellCheck={false} />
      </Step>
      <Step done={!!form.audioDecoder} title={t('3. ตัวถอดเสียง (ไม่ใส่ก็ได้)', '3. Sound decoder (optional)')}
        hint={t('ที่อยู่ vgmstream-cli.exe ถ้าเว้นว่าง แอปใช้ได้ทุกอย่าง แค่ไม่มีเสียง', 'Path of vgmstream-cli.exe. Without it everything works, only silent.')}>
        <Input {...field('audioDecoder')} placeholder="C:\...\vgmstream-cli.exe" spellCheck={false} />
      </Step>
      <EnvironmentDoctor compact />
      {error && <p role="alert" className="rounded-lg bg-amber-500/10 px-3 py-2 text-amber-200">{error}</p>}
      {!error && reason && !view?.gameFound && !form.gameDir && <p className="text-[11px] text-neutral-500">{reason}</p>}
      <div className="flex justify-end gap-2">
        {skip && <Button type="button" onClick={skip}>{t('ข้ามไปหน้าหลัก (Auto Pipeline)', 'Skip to Home')}</Button>}
        <Button type="submit" variant="primary" loading={busy} disabled={busy || !form.gameDir || !keyReady}>{t('เริ่มใช้งาน', 'Start')}</Button>
      </div>
    </form>
  )
}

function Step({ done, title, hint, children }: { done: boolean; title: string; hint: string; children: ReactNode }) {
  return (
    <section className="flex flex-col gap-1.5 rounded-xl bg-card p-4">
      <h2 className="flex items-center gap-2 font-medium">
        {done ? <CheckCircle2 className="size-4 text-emerald-400" /> : <Circle className="size-4 text-neutral-500" />}{title}
      </h2>
      <p className="text-[11px] text-neutral-500">{hint}</p>
      {children}
    </section>
  )
}

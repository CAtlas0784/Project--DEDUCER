import type { CueSheet } from '@/lib/api'
import { useLang } from '@/lib/lang'
import { Check } from '@/ui'
import { cueKinds, type CuePlayer, type CueKind } from '@/viewer/audio'

/** Which kinds of sound play; only kinds this timeline has are offered. */
export function SoundKinds({ audio, sheet, refresh }: { audio: CuePlayer | null; sheet: CueSheet | null; refresh: () => void }) {
  const { t } = useLang()
  const names: Record<CueKind, string> = { voice: t('เสียงพูด', 'Voice'), sound: t('เสียงประกอบ', 'SFX'), music: t('เพลง', 'Music') }
  if (!audio) return null
  return (
    <span className="flex items-center gap-2.5 px-1">
      {cueKinds.map((kind) => {
        const has = !!sheet?.cues.some((c) => c.kind === kind)
        return <span key={kind} className={has ? '' : 'opacity-40'} title={has ? '' : t('ไทม์ไลน์นี้ไม่มีเสียงแบบนี้', 'This timeline has none')}>
          <Check label={names[kind]} checked={!audio.muted.has(kind)} onChange={(on) => { audio.resume(); audio.setMuted(kind, !on); refresh() }} />
        </span>
      })}
    </span>
  )
}

import { useRef, useState } from 'react'
import { Clapperboard } from 'lucide-react'
import { send } from '@/lib/api'
import { useLang } from '@/lib/lang'
import { errorText, stem } from '@/lib/util'
import { Button, Check, Select, toast } from '@/ui'
import type { CuePlayer } from '@/viewer/audio'
import { record } from '@/viewer/record'
import type { SequencePlayer } from '@/viewer/sequence'
import type { Viewport } from '@/viewer/viewport'

const heights = [720, 1080, 1440, 2160]
const optionsKey = 'deducer.videoExport'
type Stage = 'sound' | 'picture' | 'save'

/**
 * Saves the timeline as an MP4 in output/videos: the picture as the viewer shows it (game or free camera), with the
 * sound that is switched on. Runs from start to end whatever the clock shows.
 */
export function ExportVideo({ path, viewport, player, clock, audio, busy }: {
  path: string; viewport: Viewport; player: SequencePlayer; clock: { time: number; playing: boolean; gameCamera: boolean }
  audio: CuePlayer | null; busy: (on: boolean) => void
}) {
  const { t } = useLang()
  const [open, setOpen] = useState(false)
  const [options, setOptions] = useState<{ height: number; fps: number; sound: boolean }>(() => ({
    height: 1080, fps: 0, sound: true, ...JSON.parse(localStorage.getItem(optionsKey) ?? '{}'),
  }))
  const [progress, setProgress] = useState<{ stage: Stage; done: number } | null>(null)
  const abort = useRef<AbortController>(null)
  const change = (next: Partial<typeof options>) => {
    const value = { ...options, ...next }
    setOptions(value)
    localStorage.setItem(optionsKey, JSON.stringify(value))
  }

  const run = async () => {
    const { start, end, fps: seqFps } = player.root!.sequence
    const fps = options.fps || Math.max(1, Math.round(seqFps || 30))
    const height = options.height, width = Math.round((height * 16) / 9 / 2) * 2
    const job = (abort.current = new AbortController())
    clock.playing = false
    audio?.stopAll()
    busy(true)
    try {
      setProgress({ stage: 'sound', done: 0 })
      const sound = options.sound && audio?.cues.length ? await audio.mix(start, end) : null
      job.signal.throwIfAborted()
      viewport.hold(width, height)
      const draw = (time: number) => {
        player.evaluate(Math.min(end - 1e-4, time + 1e-6))
        viewport.activeCamera = clock.gameCamera ? player.camera : null
        viewport.draw()
      }
      // One frame first, so a game camera takes the new picture shape before its field of view is worked out.
      draw(start)
      setProgress({ stage: 'picture', done: 0 })
      const file = await record({
        name: `${stem(path)}_${height}p${fps}`,
        canvas: viewport.renderer.domElement, from: start, to: end, fps, draw, sound, signal: job.signal,
        onProgress: (done) => setProgress({ stage: 'picture', done }),
      })
      toast(t('บันทึกวิดีโอแล้ว', 'Video saved'), false, { label: t('เปิดที่เก็บ', 'Show in folder'), run: () => { void send('POST', 'reveal', { path: file }) } })
      setOpen(false)
    } catch (error) {
      if (!job.signal.aborted) toast(errorText(error), true)
    } finally {
      viewport.release()
      clock.time = Math.min(Math.max(clock.time, start), end)
      setProgress(null)
      busy(false)
    }
  }

  const words: Record<Stage, string> = { sound: t('รวมเสียง', 'Mixing sound'), picture: t('สร้างภาพ', 'Drawing frames'), save: t('บันทึกไฟล์', 'Saving') }
  return (
    <div className="relative">
      <Button active={open} icon={<Clapperboard />} onClick={() => setOpen(!open)}>{t('ส่งออกวิดีโอ', 'Export video')}</Button>
      {open && (
        <div className="absolute bottom-full left-0 z-20 mb-1.5 flex w-64 flex-col gap-2 rounded-xl border border-white/10 bg-card p-3 shadow-xl">
          <p className="text-[11px] text-neutral-500">{t('ทั้งไทม์ไลน์ เป็น MP4 ไปที่ output/videos ภาพตามกล้องที่เลือกอยู่ เสียงตามที่เปิดไว้',
            'The whole timeline as MP4 into output/videos, through the chosen camera, with the sound that is on.')}</p>
          <div className="flex gap-1.5">
            <Select aria-label={t('ขนาดภาพ', 'Picture size')} className="flex-1" value={options.height} disabled={!!progress} onChange={(e) => change({ height: +e.target.value })}>
              {heights.map((h) => <option key={h} value={h}>{h === 2160 ? '4K' : `${h}p`}</option>)}
            </Select>
            <Select aria-label={t('เฟรมต่อวินาที', 'Frames per second')} value={options.fps} disabled={!!progress} onChange={(e) => change({ fps: +e.target.value })}>
              <option value={0}>{t(`ตามฉาก (${Math.max(1, Math.round(player.root?.sequence.fps || 30))} fps)`, `Scene (${Math.max(1, Math.round(player.root?.sequence.fps || 30))} fps)`)}</option>
              {[24, 30, 60].map((f) => <option key={f} value={f}>{f} fps</option>)}
            </Select>
          </div>
          {!!audio?.cues.length && <Check label={t('มีเสียง', 'With sound')} checked={options.sound} onChange={(sound) => { if (!progress) change({ sound }) }} />}
          {progress ? (
            <>
              <div className="h-1.5 overflow-hidden rounded bg-white/10"><div className="h-full bg-sky-400" style={{ width: `${Math.round(progress.done * 100)}%` }} /></div>
              <div className="flex items-center justify-between">
                <span className="text-[11px] text-neutral-400">{words[progress.stage]} {progress.stage === 'picture' && `${Math.round(progress.done * 100)}%`}</span>
                <Button onClick={() => abort.current?.abort()}>{t('ยกเลิก', 'Cancel')}</Button>
              </div>
            </>
          ) : <Button variant="primary" onClick={run}>{t('เริ่ม', 'Start')}</Button>}
        </div>
      )}
    </div>
  )
}

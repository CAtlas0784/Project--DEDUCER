import { useEffect, useRef, useState } from 'react'
import { Download, Lock } from 'lucide-react'
import type { PageProps } from '@/App'
import { ApiError, asList, get, request, url, type CueSheet, type Page as Paging, type VideoItem } from '@/lib/api'
import { go, useLoad } from '@/lib/hooks'
import { useLang } from '@/lib/lang'
import { bytes, stem } from '@/lib/util'
import { Button, ListRow, Note, Page, Panel, Select, Spinner, VirtualList } from '@/ui'
import { CuePlayer, voiceKey } from '@/viewer/audio'
import { SoundKinds } from './SoundKinds'
import { useExport } from './Files'

export default function Videos({ params }: PageProps) {
  const { t } = useLang()
  const path = params.get('path') ?? ''
  const { data, error } = useLoad((signal) => get<VideoItem[] | Paging<VideoItem>>('videos', {}, signal).then(asList), [])
  return (
    <Page title={t('วิดีโอ', 'Videos')}>
      <Panel className="w-64 shrink-0">
        {error ? <Note error>{error}</Note> : !data ? <Spinner /> : !data.length ? <Note>{t('ไม่พบวิดีโอ', 'No videos')}</Note>
          : <VirtualList count={data.length} render={(i) => (
            <ListRow active={data[i].path === path} title={data[i].path} onClick={() => go('videos', { path: data[i].path })}>
              <span className="min-w-0 flex-1 truncate">{data[i].name ?? stem(data[i].path)}</span>{data[i].encrypted && <Lock className="size-3" />}<span className="font-mono text-[10px] text-neutral-500">{bytes(data[i].size ?? 0)}</span>
            </ListRow>
          )} />}
      </Panel>
      {path ? <VideoView key={path} path={path} /> : <Note>{t('เลือกวิดีโอทางซ้าย', 'Pick a video on the left')}</Note>}
    </Page>
  )
}

/** The game's videos are silent; their voices come from the dialogue graph that names the video. */
function VoicedVideo({ path }: { path: string }) {
  const { t } = useLang()
  const video = useRef<HTMLVideoElement>(null)
  const [voice, setVoice] = useState(() => localStorage.getItem(voiceKey) ?? 'English')
  const [sheet, setSheet] = useState<CueSheet | null>(null)
  const [, render] = useState(0)
  const [audio] = useState(() => new CuePlayer())
  useEffect(() => () => audio.dispose(), [audio])
  useEffect(() => {
    const abort = new AbortController()
    get<CueSheet>('audio/cues', { video: stem(path), voice }, abort.signal).then((s) => { setSheet(s); audio.setCues(s.cues) }).catch(() => { if (!abort.signal.aborted) setSheet(null) })
    return () => abort.abort()
  }, [path, voice, audio])
  useEffect(() => {
    let frame = 0
    const tick = () => {
      const v = video.current
      if (v) audio.update(v.currentTime, !v.paused && !v.ended, v.playbackRate)
      frame = requestAnimationFrame(tick)
    }
    frame = requestAnimationFrame(tick)
    return () => cancelAnimationFrame(frame)
  }, [audio])
  const lines = sheet?.cues.filter((c) => c.kind === 'voice') ?? []
  return (
    <>
      <video ref={video} controls src={url('video', { path })} onPlay={() => audio.resume()} className="min-h-0 flex-1 rounded-lg bg-black" />
      {sheet && sheet.cues.length > 0 && (
        <div className="flex items-center gap-2 text-[11px] text-neutral-400">
          {t('เสียงพูดจากบท', 'Voices from dialogue')} {sheet.scenario} · {lines.filter((c) => c.readable).length}/{lines.length}
          <Select aria-label={t('ภาษาเสียงพูด', 'Voice language')} value={sheet.voice} onChange={(e) => { localStorage.setItem(voiceKey, e.target.value); setVoice(e.target.value) }}>
            {sheet.voices.map((v) => <option key={v} value={v}>{v}</option>)}
          </Select>
          <SoundKinds audio={audio} sheet={sheet} refresh={() => render((n) => n + 1)} />
        </div>
      )}
    </>
  )
}

function VideoView({ path }: { path: string }) {
  const { t } = useLang()
  const exporter = useExport()
  // A video element cannot show why it failed, so ask for one byte first.
  const probe = useLoad(async (signal) => {
    try {
      const response = await request('video', { path }, { signal, headers: { range: 'bytes=0-0' } })
      await response.body?.cancel()
      return { encrypted: false, error: '' }
    } catch (e) {
      if (e instanceof ApiError) return { encrypted: e.status === 422 && e.body.encrypted === true, error: e.message }
      throw e
    }
  }, [path])
  const failure = probe.error ?? probe.data?.error
  return (
    <Panel className="flex-1">
      {probe.loading ? <Spinner /> : probe.data?.encrypted ? <Note>{t('วิดีโอนี้เข้ารหัส เล่นไม่ได้ แต่ส่งออก .usm ได้', 'This video is encrypted. It cannot play, but the .usm can be exported')}</Note>
        : failure ? <Note error>{failure}</Note>
          : <VoicedVideo path={path} />}
      <div className="flex items-center gap-2">
        <span className="min-w-0 flex-1 truncate text-neutral-400" title={path}>{path}</span>
        <Button loading={exporter.busy} icon={<Download />} onClick={() => void exporter.run([path], 'raw')}>.usm</Button>
        {probe.data && !failure && <Button loading={exporter.busy} icon={<Download />} onClick={() => void exporter.run([path], 'webm')}>.webm</Button>}
      </div>
    </Panel>
  )
}

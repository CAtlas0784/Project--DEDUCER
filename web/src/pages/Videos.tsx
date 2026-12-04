import { Download, Lock } from 'lucide-react'
import type { PageProps } from '@/App'
import { ApiError, asList, get, request, url, type Page as Paging, type VideoItem } from '@/lib/api'
import { go, useLoad } from '@/lib/hooks'
import { useLang } from '@/lib/lang'
import { bytes, stem } from '@/lib/util'
import { Button, ListRow, Note, Page, Panel, Spinner, VirtualList } from '@/ui'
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
          : <video controls src={url('video', { path })} className="min-h-0 flex-1 rounded-lg bg-black" />}
      <div className="flex items-center gap-2">
        <span className="min-w-0 flex-1 truncate text-neutral-400" title={path}>{path}</span>
        <Button loading={exporter.busy} icon={<Download />} onClick={() => void exporter.run([path], 'raw')}>.usm</Button>
        {probe.data && !failure && <Button loading={exporter.busy} icon={<Download />} onClick={() => void exporter.run([path], 'webm')}>.webm</Button>}
      </div>
    </Panel>
  )
}

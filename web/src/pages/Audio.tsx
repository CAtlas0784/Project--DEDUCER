import { useState } from 'react'
import { Lock } from 'lucide-react'
import { get, url, type AudioEventItem, type Page as Paging, type VoiceLine } from '@/lib/api'
import { useDebounced, useLoad, usePaged } from '@/lib/hooks'
import { useLang } from '@/lib/lang'
import { baseName } from '@/lib/util'
import { Badge, Count, ListRow, Note, Page, PagedList, Panel, SearchBox, Tabs } from '@/ui'

type Kind = 'events' | 'voices'

export default function Audio() {
  const { t } = useLang()
  const [kind, setKind] = useState<Kind>('events')
  const [text, setText] = useState('')
  const q = useDebounced(text)
  const [event, setEvent] = useState<AudioEventItem | null>(null)
  const [line, setLine] = useState<VoiceLine | null>(null)
  const status = useLoad((signal) => get<{ decoder: boolean; voices: string[] }>('audio/status', {}, signal), [])
  const events = usePaged<AudioEventItem>((offset, limit, signal) => get<Paging<AudioEventItem>>('audio/events', { q, offset, limit }, signal), [q])
  const voices = usePaged<VoiceLine>((offset, limit, signal) => get<Paging<VoiceLine>>('audio/voices', { q, offset, limit }, signal), [q])
  return (
    <Page title={t('เสียง', 'Sound')} actions={<Tabs value={kind} onChange={setKind} items={[['events', t('อีเวนต์เสียง', 'Sound events')], ['voices', t('เสียงพูด', 'Voice lines')]]} />}>
      <Panel className="w-80 shrink-0">
        <SearchBox value={text} onChange={setText} placeholder={kind === 'events' ? t('ค้นหาอีเวนต์ เช่น VO, Mus, CG', 'Search events, e.g. VO, Mus, CG') : t('ค้นหาฉากหรือเลขบทพูด', 'Search scene or line number')} />
        {kind === 'events'
          ? <PagedList data={events} empty={t('ไม่พบอีเวนต์', 'No events')} render={(e) => (
            <ListRow active={e.path === event?.path} title={e.path} onClick={() => setEvent(e)}>
              <span className="min-w-0 flex-1 truncate">{e.name}</span>
              {e.media.length === 0 ? <span className="text-[10px] text-neutral-600">{t('ไม่มีไฟล์', 'no file')}</span> : !e.media.some((m) => m.readable) && <Lock className="size-3 text-neutral-500" />}
            </ListRow>
          )} />
          : <PagedList data={voices} empty={t('ไม่พบเสียงพูด', 'No voice lines')} render={(v) => (
            <ListRow active={v.plotId === line?.plotId && v.variant === line?.variant} onClick={() => setLine(v)}>
              <span className="min-w-0 flex-1 truncate font-mono">{v.plotId}</span>
              <span className="text-[10px] text-neutral-500">{v.scenario}{v.variant && ` · ${v.variant}`}</span>
            </ListRow>
          )} />}
        <Count value={kind === 'events' ? events.total : voices.total} />
      </Panel>
      <Panel className="flex-1">
        {status.data && !status.data.decoder && <Note error>{t('ยังไม่ได้ตั้งตัวแปลงเสียง: ใส่ audio_decoder (vgmstream-cli.exe) ใน config/settings.json', 'No audio decoder: set audio_decoder (vgmstream-cli.exe) in config/settings.json')}</Note>}
        {kind === 'events' ? event ? <EventView item={event} /> : <Note>{t('เลือกอีเวนต์ทางซ้าย', 'Pick an event on the left')}</Note>
          : line ? <VoiceView line={line} /> : <Note>{t('เลือกบทพูดทางซ้าย', 'Pick a line on the left')}</Note>}
        <p className="mt-auto text-[11px] text-neutral-500">{t(
          'เสียงในไทม์ไลน์และวิดีโอเล่นอัตโนมัติตามบทพูดที่ผูกไว้ · อีเวนต์ที่มีหลายไฟล์ เกมจะสุ่มหรือเลือกตามสถานะตอนเล่น',
          'Timelines and videos play their sound by themselves from the dialogue tied to them · For events with several files the game picks one at run time')}</p>
      </Panel>
    </Page>
  )
}

function EventView({ item }: { item: AudioEventItem }) {
  const { t } = useLang()
  return (
    <div className="flex min-h-0 flex-col gap-2 overflow-y-auto">
      <div className="font-semibold">{item.name}</div>
      <div className="break-all text-[11px] text-neutral-500">{item.group}{item.duration > 0 && ` · ${item.duration.toFixed(2)} s`}</div>
      {item.media.length === 0 && <Note>{t('อีเวนต์นี้ไม่มีไฟล์เสียงของตัวเอง (เช่น เปลี่ยนสถานะหรือหยุดเสียง)', 'This event has no sound file of its own (it changes a state or stops a sound)')}</Note>}
      {item.media.map((m) => <Clip key={m.path} label={m.name} path={m.path} readable={m.readable} reason={m.reason} />)}
    </div>
  )
}

function VoiceView({ line }: { line: VoiceLine }) {
  return (
    <div className="flex min-h-0 flex-col gap-2 overflow-y-auto">
      <div className="font-semibold">{line.plotId} <span className="text-neutral-500">{line.scenario}{line.variant && ` · ${line.variant}`}</span></div>
      {Object.entries(line.files).map(([lang, path]) => <Clip key={lang} label={lang} path={path} readable={!!path} />)}
    </div>
  )
}

function Clip({ label, path, readable, reason }: { label: string; path: string | null; readable: boolean; reason?: string | null }) {
  const { t } = useLang()
  return (
    <div className="flex items-center gap-2 rounded-lg bg-well p-2" title={reason ? `${path ?? ''} — ${reason}` : (path ?? '')}>
      <span className="w-40 shrink-0 truncate text-neutral-300">{label}</span>
      {readable && path ? <audio controls preload="none" src={url('audio/wav', { path })} className="h-8 min-w-0 flex-1" />
        : <Badge tone="red" title={reason ?? undefined}>{t('อยู่ในแพ็กที่ล็อก', 'In a locked pack')}</Badge>}
      {path && <span className="hidden truncate font-mono text-[10px] text-neutral-600 xl:block">{baseName(path)}</span>}
    </div>
  )
}

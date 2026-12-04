import { useEffect, useState } from 'react'
import { Clapperboard, Pause, Play, Repeat, Square, StepBack, StepForward } from 'lucide-react'
import { get, type AnimItem, type Page } from '@/lib/api'
import { go, useDebounced, usePaged } from '@/lib/hooks'
import { useLang } from '@/lib/lang'
import { baseName, clock, errorText, isAbort, stem } from '@/lib/util'
import { Badge, Button, Check, Count, ListRow, PagedList, SearchBox, Select, toast } from '@/ui'
import type { Studio } from '@/viewer/studio'

const isAdditive = (a: AnimItem) => !!a.additive && a.additive !== 'none'

export function AnimationPanel({ studio }: { studio: Studio }) {
  const { t } = useLang()
  const [text, setText] = useState('')
  const q = useDebounced(text), model = studio.path
  const data = usePaged<AnimItem>((offset, limit, signal) => get<Page<AnimItem>>('anims', { model, q, offset, limit }, signal), [model, q])
  const { player } = studio
  const [picked, setPicked] = useState<AnimItem | null>(null)
  const scene = picked?.path === studio.basePath ? picked.timeline : null
  const open = async (a: AnimItem) => {
    setPicked(a)
    try {
      if (!isAdditive(a)) return await studio.playBase(a.path)
      if (!player.base) return toast(t('เลือกท่าหลักก่อน แล้วค่อยซ้อนท่าเสริม', 'Pick a base animation first'), true)
      await studio.toggleAdditive(a.path)
    } catch (error) { if (!isAbort(error)) toast(errorText(error), true) }
  }
  return (
    <>
      <div className="flex items-center gap-2"><SearchBox value={text} onChange={setText} placeholder={t('ค้นหาท่า', 'Search animations')} /><Count value={data.total} /></div>
      <PagedList data={data} empty={t('ไม่มีท่าที่ใช้กับโครงนี้', 'No animation fits this skeleton')} render={(a) => (
        <ListRow active={a.path === studio.basePath || player.additive.some((l) => l.path === a.path)} title={a.path} onClick={() => void open(a)}>
          <span className="min-w-0 flex-1 truncate">{a.name}</span>
          {a.timeline && <Badge tone="blue" title={t(`ใช้ในไทม์ไลน์ ${stem(a.timeline.scene)}`, `Used in the timeline ${stem(a.timeline.scene)}`)}>{t('ไทม์ไลน์', 'Timeline')}</Badge>}
          {isAdditive(a) && <Badge tone="amber" title={t('ซ้อนบนท่าหลัก', 'Layered on the base')}>+</Badge>}
          <span className="font-mono text-[10px] text-neutral-500">{a.duration.toFixed(2)}s</span>
        </ListRow>
      )} />
      {scene && <div className="flex items-center gap-2 rounded-lg bg-well p-2">
        <span className="min-w-0 flex-1 truncate text-neutral-400" title={scene.scene}>{t('ท่านี้อยู่ใน', 'Part of')} {stem(scene.scene)} · {clock(scene.at)}</span>
        <Button icon={<Clapperboard />} onClick={() => go('timeline', { path: scene.scene, at: String(scene.at) })}>{t('ไปไทม์ไลน์', 'Open timeline')}</Button>
      </div>}
      {player.additive.length > 0 && <div className="flex flex-col gap-1 rounded-lg bg-well p-2">
        <span className="text-neutral-500">{t('ท่าเสริม', 'Additive layers')}</span>
        {player.additive.map((l) => (
          <label key={l.path} className="flex items-center gap-2">
            <span className="min-w-0 flex-1 truncate" title={l.path}>{baseName(l.path)}</span>
            <input type="range" className="w-20" min={0} max={1} step={0.01} value={l.weight} aria-label={l.clip.name} onChange={(e) => { l.weight = +e.target.value; studio.changed() }} />
            <Button variant="ghost" title={t('เอาออก', 'Remove')} icon={<Square />} onClick={() => void studio.toggleAdditive(l.path)} />
          </label>
        ))}
      </div>}
      <Check label={t('คงความยาวกระดูกของโมเดล', 'Keep the model’s bone lengths')} checked={studio.character!.keepLengths}
        onChange={(v) => studio.edit((c) => { c.keepLengths = v })} />
    </>
  )
}

export function Transport({ studio }: { studio: Studio }) {
  const { t } = useLang()
  const { player } = studio, { base } = player
  const [, tick] = useState(0)
  useEffect(() => {
    if (!player.playing) return
    const timer = setInterval(() => tick((n) => n + 1), 50)
    return () => clearInterval(timer)
  }, [player, player.playing])
  const act = (f: () => void) => () => {
    f()
    studio.changed()
  }
  const last = base ? Math.max(1, base.frames - 1) : 1
  const frame = base?.duration ? Math.round((player.time / base.duration) * last) : 0
  return (
    <div className="flex flex-wrap items-center gap-1.5 rounded-xl bg-card p-2">
      <Button title={t('เฟรมก่อน', 'Previous frame')} disabled={!base} icon={<StepBack />} onClick={act(() => player.stepFrame(-1))} />
      <Button variant="primary" title={player.playing ? t('หยุด', 'Pause') : t('เล่น', 'Play')} disabled={!base} icon={player.playing ? <Pause /> : <Play />} onClick={act(() => player.toggle())} />
      <Button title={t('เฟรมถัดไป', 'Next frame')} disabled={!base} icon={<StepForward />} onClick={act(() => player.stepFrame(1))} />
      <Button title={t('กลับท่าเดิม', 'Back to rest pose')} disabled={!base} icon={<Square />} onClick={() => studio.stop()} />
      <input type="range" aria-label={t('เวลา', 'Time')} className="min-w-24 flex-1" disabled={!base} min={0} max={base?.duration || 1} step={0.001} value={player.time}
        onChange={(e) => { player.playing = false; player.seek(+e.target.value); studio.changed() }} />
      <span className="w-44 text-right whitespace-nowrap font-mono text-[11px] text-neutral-400">{clock(player.time)} / {clock(base?.duration ?? 0)} · {frame}</span>
      <Select aria-label={t('ความเร็ว', 'Speed')} value={player.speed} onChange={(e) => { player.speed = +e.target.value; studio.changed() }}>
        {[0.1, 0.25, 0.5, 1, 1.5, 2].map((s) => <option key={s} value={s}>{s}×</option>)}
      </Select>
      <Select aria-label={t('เปลี่ยนท่านุ่ม', 'Crossfade')} value={player.fadeSeconds} onChange={(e) => { player.fadeSeconds = +e.target.value; studio.changed() }}>
        {[0, 0.1, 0.25, 0.5, 1].map((s) => <option key={s} value={s}>{s ? t(`เชื่อม ${s} วิ`, `Fade ${s}s`) : t('ไม่เชื่อม', 'No fade')}</option>)}
      </Select>
      <Button title={t('วนซ้ำ', 'Loop')} active={player.loop} icon={<Repeat />} onClick={act(() => { player.loop = !player.loop })} />
    </div>
  )
}

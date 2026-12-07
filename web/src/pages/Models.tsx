import { useEffect, useRef, useState, useSyncExternalStore } from 'react'
import { Camera, Download, FolderOpen, Grid3x3, Move, Plus, Redo2, RotateCcw, RotateCw, Scaling, Shirt, Sparkles, Spline, SquareDashed, Undo2 } from 'lucide-react'
import type { PageProps } from '@/App'
import { get, type AnimResolveResult, type ModelItem, type Page as Paging } from '@/lib/api'
import { go, useDebounced, useLoad, usePaged } from '@/lib/hooks'
import { useLang } from '@/lib/lang'
import { bytes, download, stem } from '@/lib/util'
import { Badge, Button, Count, ListRow, Note, PagedList, Panel, SearchBox, Select, Spinner, Tabs } from '@/ui'
import type { GizmoMode, Lighting } from '@/viewer/viewport'
import { Studio } from '@/viewer/studio'
import { cameraKey, typing } from '@/viewer/navigator'
import type { PoseEdits } from '@/viewer/pose'
import { useExport } from './Files'
import { AnimationPanel, Transport } from './models/Animation'
import { BonePanel } from './models/Bones'
import { FacePanel } from './models/Face'
import { StudioCamera } from './models/CameraBar'
import { PartsPanel } from './models/Parts'
import { PosePanel } from './models/Poses'
import { ShapePanel } from './models/Shape'
import { ResolvedAnimPanel } from './models/ResolvedAnimPanel'
import { VfxPanel } from './models/VfxPanel'

type Tab = 'anim' | 'bones' | 'shape' | 'face' | 'poses' | 'parts' | 'vfx'
const hasEdits = (e: PoseEdits) => e.size !== 1 || e.offsets.size > 0 || e.morphs.size > 0
const none = () => () => {}

export default function Models({ params }: PageProps) {
  const path = params.get('path') ?? ''
  const animAsset = params.get('anim') ?? params.get('montage') ?? params.get('blendspace') ?? params.get('skeleton') ?? ''
  const host = useRef<HTMLDivElement>(null)
  const [studio, setStudio] = useState<Studio | null>(null)
  const [tab, setTab] = useState<Tab>('anim')
  const [targetModel, setTargetModel] = useState('')
  const autoPlayedRef = useRef('')
  const { t } = useLang()
  useSyncExternalStore(studio?.subscribe ?? none, () => studio?.version ?? 0)

  const resolvedAnim = useLoad(
    animAsset ? (signal) => get<AnimResolveResult>('anim/resolve', { path: animAsset }, signal) : null,
    [animAsset],
  )

  useEffect(() => {
    const s = new Studio(host.current!)
    setStudio(s)
    window.deducer = { studio: s }
    return () => s.dispose()
  }, [])

  useEffect(() => {
    autoPlayedRef.current = ''
    setTargetModel('')
    if (animAsset) setTab('anim')
  }, [animAsset])

  useEffect(() => {
    const r = resolvedAnim.data
    if (!r) return
    const next = targetModel || path || r.compatibleModels[0]?.path ||
      (r.canUseSkeletonRigFallback && r.skeletonFilePath ? `skelrig:${r.skeletonFilePath}` : '')
    if (next && next !== targetModel) setTargetModel(next)
  }, [resolvedAnim.data, path, targetModel])

  useEffect(() => {
    if (!studio) return
    if (animAsset && targetModel) {
      if (studio.path !== targetModel) void studio.open(targetModel)
      return
    }
    if (path && studio.path !== path) void studio.open(path)
  }, [studio, path, animAsset, targetModel])

  useEffect(() => {
    const r = resolvedAnim.data
    if (!studio || !r || studio.loading || !studio.character || studio.path !== targetModel) return
    const playKey = `${r.assetPath}|${targetModel}`
    if (autoPlayedRef.current === playKey) return
    autoPlayedRef.current = playKey

    let clipToPlay: string | null | undefined = null
    if (r.exportType === 'AnimSequence') clipToPlay = r.assetPath
    else if (r.exportType === 'AnimMontage') clipToPlay = r.montageSegments?.find((s) => s.loadable && s.animFilePath)?.animFilePath
    else if (r.exportType === 'BlendSpace' || r.exportType === 'BlendSpace1D' || r.exportType === 'AimOffsetBlendSpace') {
      clipToPlay = r.blendSamples?.find((s) => s.loadable && s.animFilePath)?.animFilePath
    }
    if (clipToPlay) void studio.playBase(clipToPlay).catch(() => {})
  }, [studio, studio?.loading, studio?.character, studio?.path, resolvedAnim.data, targetModel])

  useEffect(() => {
    if (!studio) return
    const modes: Record<string, GizmoMode> = { KeyW: 'translate', KeyE: 'rotate', KeyR: 'scale' }
    const key = (e: KeyboardEvent) => {
      const target = e.target as HTMLElement
      const k = e.code
      if (typing(e)) return
      if (e.ctrlKey && k === 'KeyZ') { e.preventDefault(); if (e.shiftKey) studio.redo(); else studio.undo() }
      else if (e.ctrlKey && k === 'KeyY') { e.preventDefault(); studio.redo() }
      else if (cameraKey(e, studio.viewport.nav, () => studio.focus(), () => studio.setLock(studio.lock === 'none' ? 'body' : 'none'))) return
      else if (e.ctrlKey || e.altKey || studio.viewport.nav.flying) return
      else if (modes[k]) studio.setMode(modes[k])
      else if (k === 'Escape') studio.select(-1)
      else if (k === 'Space' && !target.matches('button, input')) { e.preventDefault(); studio.player.toggle(); studio.changed() }
    }
    addEventListener('keydown', key)
    return () => removeEventListener('keydown', key)
  }, [studio])

  const ready = studio?.character ?? null
  return (
    <div className="flex h-full gap-2.5 p-3">
      <ModelList path={path} onAdd={ready ? (p) => void studio!.addPart(p) : undefined} />
      <div className="flex min-w-0 flex-1 flex-col gap-2.5">
        {studio && <Toolbar studio={studio} />}
        <div className="relative min-h-0 flex-1 overflow-hidden rounded-xl bg-card">
          <div ref={host} className="absolute inset-0" />
          {studio && ready && <StudioCamera studio={studio} />}
          {!path && !animAsset && <div className="pointer-events-none absolute inset-0"><Note>{t('เลือกโมเดลทางซ้าย', 'Pick a model on the left')}</Note></div>}
          {(studio?.loading || resolvedAnim.loading) && <div className="absolute inset-0"><Spinner /></div>}
          {(studio?.error || resolvedAnim.error) && <div className="absolute inset-0"><Note error>{studio?.error || resolvedAnim.error}</Note></div>}
        </div>
        {studio && ready && <Transport studio={studio} />}
      </div>
      {studio && (ready || resolvedAnim.data) && (
        <Panel className="w-84 shrink-0">
          <Tabs value={tab} onChange={setTab} items={[
            ['anim', t('ท่า', 'Anim')], ['bones', t('กระดูก', 'Bones')], ['shape', t('สัดส่วน', 'Shape')], ['face', t('หน้า', 'Face')], ['poses', t('บันทึก', 'Poses')], ['parts', t('ชิ้น', 'Parts')], ['vfx', 'VFX'],
          ]} />
          {tab === 'anim' && (
            <>
              {resolvedAnim.data && (
                <ResolvedAnimPanel
                  resolved={resolvedAnim.data}
                  selectedTarget={targetModel}
                  onSelectTarget={(nextTarget) => {
                    autoPlayedRef.current = ''
                    setTargetModel(nextTarget)
                  }}
                  onPlaySequence={(clipPath) => {
                    void studio.playBase(clipPath).catch(() => {})
                  }}
                  currentClipPath={studio.basePath}
                  playbackPaused={!studio.player.playing}
                />
              )}
              {ready && <AnimationPanel studio={studio} />}
            </>
          )}
          {ready && tab === 'bones' && <BonePanel studio={studio} />}
          {ready && tab === 'shape' && <ShapePanel studio={studio} />}
          {ready && tab === 'face' && <FacePanel studio={studio} />}
          {ready && tab === 'poses' && <PosePanel studio={studio} />}
          {ready && tab === 'parts' && <PartsPanel studio={studio} />}
          {ready && tab === 'vfx' && <VfxPanel studio={studio} />}
        </Panel>
      )}
    </div>
  )
}

function ModelList({ path, onAdd }: { path: string; onAdd?: (path: string) => void }) {
  const { t } = useLang()
  const [text, setText] = useState('')
  const [kind, setKind] = useState<'' | 'skeletal' | 'static'>('')
  const q = useDebounced(text)
  const data = usePaged<ModelItem>((offset, limit, signal) => get<Paging<ModelItem>>('models', { q, kind, offset, limit }, signal), [q, kind])
  return (
    <Panel className="w-64 shrink-0">
      <SearchBox value={text} onChange={setText} placeholder={t('ค้นหาโมเดล', 'Search models')} />
      <Tabs value={kind} onChange={setKind} items={[['', t('ทั้งหมด', 'All')], ['skeletal', t('มีกระดูก', 'Rigged')], ['static', t('ของนิ่ง', 'Static')]]} />
      <PagedList data={data} empty={t('ไม่พบโมเดล', 'No models')} rowHeight={40} render={(m) => (
        <div className="group flex h-full items-center">
          <ListRow active={m.path === path} title={m.path} onClick={() => go('models', { path: m.path })}>
            <span className="min-w-0 flex-1"><span className="block truncate">{m.name}</span><span className="text-[10px] text-neutral-500">{bytes(m.size)}</span></span>
            {m.kind === 'skeletal' && <Badge tone="blue">SK</Badge>}
          </ListRow>
          {onAdd && m.path !== path && <Button variant="ghost" title={t('เพิ่มเป็นชิ้นส่วน', 'Add as a part')} icon={<Plus />} onClick={() => onAdd(m.path)} />}
        </div>
      )} />
      <Count value={data.total} />
    </Panel>
  )
}

function Toolbar({ studio }: { studio: Studio }) {
  const { t } = useLang()
  const edits = studio.character?.edits
  const exporter = useExport()
  const modes: [GizmoMode, string, typeof Move][] = [['rotate', t('หมุน (E)', 'Rotate (E)'), RotateCw], ['translate', t('ย้าย (W)', 'Move (W)'), Move], ['scale', t('ขยาย (R)', 'Scale (R)'), Scaling]]
  const lights: [Lighting, string][] = [['studio', t('สตูดิโอ', 'Studio')], ['soft', t('นุ่ม', 'Soft')], ['outdoor', t('กลางแจ้ง', 'Outdoor')], ['flat', t('แบน', 'Flat')], ['rim', t('ขอบ', 'Rim')]]
  return (
    <div className="flex flex-wrap items-center gap-1.5">
      {modes.map(([mode, label, Icon]) => <Button key={mode} title={label} active={studio.mode === mode} icon={<Icon />} onClick={() => studio.setMode(mode)} />)}
      <span className="w-2" />
      <Button title={t('ย้อนกลับ', 'Undo')} icon={<Undo2 />} disabled={!edits?.canUndo} onClick={studio.undo} />
      <Button title={t('ทำซ้ำ', 'Redo')} icon={<Redo2 />} disabled={!edits?.canRedo} onClick={studio.redo} />
      <Button title={t('คืนท่า ขนาด และหน้าทั้งหมด', 'Reset pose, size and face')} icon={<RotateCcw />} disabled={!edits || !hasEdits(edits)} onClick={() => studio.edit((c) => c.resetAll())} />
      <span className="w-2" />
      <Button title={t('แสดงกระดูก', 'Show bones')} active={studio.showBones} icon={<Spline />} onClick={() => studio.setShowBones(!studio.showBones)} />
      <Button title={t('เลือกกระดูกผ้า ผม และกระดูกช่วยด้วย', 'Also pick cloth, hair and helper bones')} active={studio.viewport.pickHelpers} disabled={!studio.showBones} icon={<Shirt />} onClick={() => studio.setPickHelpers(!studio.viewport.pickHelpers)} />
      <Button title={t('โครงลวด', 'Wireframe')} active={studio.wireframe} icon={<SquareDashed />} onClick={() => studio.setWireframe(!studio.wireframe)} />
      <Button title={t('พื้นตาราง', 'Grid')} active={studio.grid} icon={<Grid3x3 />} onClick={() => studio.setGrid(!studio.grid)} />
      <Button title={t('Bloom (HDR VFX)', 'Bloom (HDR VFX)')} active={studio.bloom} icon={<Sparkles />} onClick={() => studio.setBloom(!studio.bloom)} />
      <Select aria-label={t('แสง', 'Lighting')} value={studio.lighting} onChange={(e) => studio.setLighting(e.target.value as Lighting)}>
        {lights.map(([id, label]) => <option key={id} value={id}>{label}</option>)}
      </Select>
      <Button className="ml-auto" disabled={!studio.character} loading={exporter.busy} icon={<Download />} onClick={() => void exporter.run(studio.character!.parts.map((p) => p.path), 'glb', studio.basePath || undefined)}>glTF</Button>
      {exporter.last && <Button title={t('เปิดโฟลเดอร์ที่เก็บไฟล์ที่ส่งออกล่าสุด', 'Open the folder of the last export')} icon={<FolderOpen />} onClick={() => exporter.reveal()}>{t('เปิดที่เก็บ', 'Show in folder')}</Button>}
      <Button disabled={!studio.character} icon={<Camera />} onClick={() => download(studio.viewport.screenshot(), `${stem(studio.path)}.png`)}>{t('ถ่ายภาพ', 'Screenshot')}</Button>
    </div>
  )
}

import { memo, useEffect, useMemo, useRef, useState, type PointerEvent } from 'react'
import { useVirtualizer } from '@tanstack/react-virtual'
import { Aperture, AudioLines, Eye, EyeOff, Globe, Loader2, Lock, Mic, Music, Maximize2, Minimize2, Pause, Play, Redo2, SkipBack, Sparkles, Undo2, Video, Volume2, VolumeX } from 'lucide-react'
import { Matrix4, PerspectiveCamera, Quaternion, Vector3, type Camera, type Mesh } from 'three'
import type { PageProps } from '@/App'
import { get, send, url, type CueSheet, type Section, type Sequence, type SequenceEnvironmentInfo } from '@/lib/api'
import { go, useDebounced, usePaged } from '@/lib/hooks'
import { useLang } from '@/lib/lang'
import { baseName, clock, cn, errorText, stem } from '@/lib/util'
import { Badge, Button, Count, ListRow, Note, PagedList, Panel, SearchBox, Select, Spinner } from '@/ui'
import { CameraBar, spots } from './models/CameraBar'
import { ExportVideo } from './TimelineExport'
import { record } from '@/viewer/record'
import { TimelineEnvPanel, type TimelineEnvLayers, type TimelineVfxFilter } from './TimelineEnvPanel'
import { ActorsNotInMap, TimelineEnvReason } from './TimelineEnvReason'
import { CuePlayer, voiceKey, type CueKind } from '@/viewer/audio'
import { SoundKinds } from './SoundKinds'
import { cameraKey, typing } from '@/viewer/navigator'
import { SequencePlayer, type Level } from '@/viewer/sequence'
import { TextureStore, textureMemory } from '@/viewer/textures'
import { Viewport } from '@/viewer/viewport'
import { levelKey, WorldSceneStreamer, type WorldStreamStats } from '@/viewer/world'
import { levelStateAt, type StoryLevels } from '@/viewer/storyLevels'
import { MapLightRig } from '@/viewer/mapLights'
import { MapEffects } from '@/viewer/mapEffects'
import { warmUp, warmUpStats, warmUpTimes, type WarmUpProgress } from '@/viewer/warmup'

type Snapshot = { time: number; hidden: string[] }
type TimelineSound = { voice: number; sound: number; music: number; locked: number }
type TimelineItem = { path: string; name?: string; group: string; role: 'scene' | 'part' | 'other'; hero: boolean; scene?: string; at?: number; sound?: TimelineSound | null }
type TimelinePage = { ready: boolean; lockedScenes: number; total: number; groups: { name: string; scenes: number; all: number }[]; items: TimelineItem[] }
type Bar = { start: number; end: number; label: string; path?: string; title?: string; dim?: boolean }
type Lane = { key: string; label: string; type: string; depth: number; bars: Bar[]; binding?: string; sound?: CueKind }

const colors: Record<string, string> = {
  voice: 'bg-pink-500/50', sound: 'bg-lime-500/40', music: 'bg-indigo-400/40',
  animation: 'bg-emerald-500/50', transform: 'bg-sky-500/50', cameraCut: 'bg-amber-500/50', shot: 'bg-violet-500/50', visibility: 'bg-rose-500/40', float: 'bg-teal-500/40', attach: 'bg-orange-500/40', vfx: 'bg-amber-400/50',
  levelVisibility: 'bg-cyan-500/40',
  // Played too (they were drawn grey): geometry caches, Niagara parameters, blueprint states, colours, fades, dialogue events.
  geocache: 'bg-lime-600/40', niagara: 'bg-amber-300/40', state: 'bg-fuchsia-500/40', color: 'bg-yellow-500/40', fade: 'bg-slate-400/50', event: 'bg-pink-400/40',
  // Event keys whose Director blueprint calls are understood (they drive the actor's state).
  call: 'bg-rose-400/40',
  slots: 'bg-rose-300/40',
  aspect: 'bg-sky-300/40',
  prestream: 'bg-zinc-300/40',
  slomo: 'bg-purple-500/40',
  shadow: 'bg-stone-400/50',
  lightBool: 'bg-yellow-300/40',
  gradeVector: 'bg-teal-400/40',
  materialParam: 'bg-fuchsia-400/40',
  materialSwap: 'bg-fuchsia-300/40',
  objectSwap: 'bg-indigo-300/40',
  // A 3D path baked from its spline (the actor moves along it). `customData` (custom primitive data) is read but has no
  // colour on purpose: no viewer material uses primitive data indices, so it stays grey.
  path: 'bg-sky-400/40',
}
const played = new Set(Object.keys(colors))

function makeLanes(level: Level, depth = 0, prefix = '', map = (time: number) => time, from = -Infinity, to = Infinity): Lane[] {
  const { sequence } = level
  const names = new Map(sequence.bindings.map((b) => [b.id, b.name]))
  const label = (s: Section, type: string) => {
    if (type === 'cameraCut') return names.get(s.binding ?? '') ?? ''
    if (type === 'levelVisibility') return `${s.shown === false ? 'Hide' : 'Show'} ${(s.levels ?? []).map(stem).join(', ')}`
    const path = s.anim ?? s.sequence ?? s.model
    return path ? stem(path) : ''
  }
  return sequence.tracks.flatMap((track, i) => {
    const lane: Lane = {
      key: `${prefix}${i}`, depth, type: track.type, binding: depth ? undefined : track.binding ?? undefined,
      label: [names.get(track.binding ?? ''), track.name || track.rawType].filter(Boolean).join(' · '),
      bars: track.sections.map((s) => ({ start: Math.max(from, map(s.start)), end: Math.min(to, map(s.end)), label: label(s, track.type), path: s.anim ?? s.sequence ?? undefined })).filter((b) => b.end > b.start),
    }
    if (track.type !== 'shot') return [lane]
    const children = level.shots.flatMap(({ section, level: child }, n) => {
      if (!child || !track.sections.includes(section)) return []
      const toParent = (time: number) => map(section.start + (time - child.sequence.start - (section.startOffset ?? 0)) / (section.playRate || 1))
      return makeLanes(child, depth + 1, `${prefix}${i}.${n}.`, toParent, Math.max(from, map(section.start)), Math.min(to, map(section.end)))
    })
    return [lane, ...children]
  })
}

/** One lane per kind of sound, above the sequence's own tracks. */
function soundLanes(sheet: CueSheet | null, end: number, t: (th: string, en: string) => string): Lane[] {
  const names: Record<CueKind, string> = { voice: `${t('เสียงพูด', 'Voice')} · ${sheet?.voice ?? ''}`, sound: t('เสียงประกอบ', 'Sound effects'), music: t('เพลง', 'Music') }
  return (['voice', 'sound', 'music'] as const).flatMap((kind) => {
    const cues = sheet?.cues.filter((c) => c.kind === kind) ?? []
    return cues.length ? [{
      key: `sound-${kind}`, label: names[kind], type: kind, depth: 0, sound: kind,
      bars: cues.map((c) => ({
        // Music without a known length plays on to the end of the timeline.
        start: c.time, end: c.loop || (kind === 'music' && c.duration <= 0) ? end : c.time + Math.max(c.duration, 0.3), label: c.text ?? (kind === 'voice' ? '' : c.label), dim: !c.readable,
        title: [c.text, c.label, c.readable ? '' : t('ไฟล์อยู่ในแพ็กที่ล็อก', 'The file is in a locked pack'), c.approximate ? t('เกมสุ่มเลือกไฟล์ตอนเล่น นี่คือไฟล์แรก', 'The game picks a file at run time; this is the first') : ''].filter(Boolean).join('\n'),
      })),
    }] : []
  })
}

/** The world transform of a level instance used as a cutscene's set; undefined for a map drawn where it is. */
function placementOf(info: SequenceEnvironmentInfo | null | undefined, map: string) {
  const at = info?.candidateMaps?.find((m) => m.mapPath === map)?.placement
  return at ? new Matrix4().compose(new Vector3(...at.position), new Quaternion(...at.quaternion), new Vector3(1, 1, 1)) : undefined
}

/** What the resolver adds to a placement since 0.7.22: the world the instance is placed in, and its cells holding the instance's copies. */
type PlacedIn = { world?: string | null; cells?: string[] | null }

/**
 * The world a level instance used as the set is placed in (Cut020_H's office stands in SP_OW_Main): drawn around it, at the
 * world's own coordinates, without the cells that hold the instance's own actor copies. Null for a map drawn where it is.
 */
function parentWorldOf(info: SequenceEnvironmentInfo | null | undefined, map: string) {
  const at = info?.candidateMaps?.find((m) => m.mapPath === map)?.placement
  const placedIn = at as (typeof at & PlacedIn) | null | undefined
  if (!at || !placedIn?.world || placedIn.world.toLowerCase() === map.toLowerCase()) return null
  return { world: placedIn.world, cells: placedIn.cells ?? [], center: [at.position[0], at.position[1], at.position[2]] as [number, number, number] }
}

export default function Timeline({ params }: PageProps) {
  const { t } = useLang()
  const path = params.get('path') ?? ''
  const host = useRef<HTMLDivElement>(null)
  const viewport = useRef<Viewport>(null)
  const clockRef = useRef({ time: 0, playing: false, speed: 1, gameCamera: true })
  const [player, setPlayer] = useState<SequencePlayer | null>(null)
  const [state, setState] = useState<{ error?: string; progress?: [number, number] }>({})
  const [, render] = useState(0)
  const refresh = () => render((n) => n + 1)
  const clockListeners = useRef(new Set<() => void>())
  const clockTextRef = useRef<HTMLSpanElement>(null)
  const wideRangeRef = useRef<HTMLInputElement>(null)
  const evalDirty = useRef(true)
  /** `name` or `name|bone`; kept as a name because every shot has its own copy of an actor. */
  /** Only the picture and the transport. */
  const [wide, setWide] = useState(false)
  const [recording, setRecording] = useState(false)
  const [bloom, setBloom] = useState(false)
  // The game camera's depth of field, for watching and for the exported video.
  const [focusBlur, setFocusBlur] = useState(true)
  const focusBlurRef = useRef(true)
  // Always on (user decision 2026-12-13): the game has shadows, so there is no switch. Shader preparation now compiles each
  // material once, which removed the cost that made them optional.
  const shadows = true
  const [lock, setLock] = useState('none')
  const history = useRef<{ past: Snapshot[]; future: Snapshot[] }>({ past: [], future: [] })
  const audio = useRef<CuePlayer>(null)
  const [sheet, setSheet] = useState<CueSheet | null>(null)
  const [soundError, setSoundError] = useState('')
  const [voice, setVoice] = useState(() => localStorage.getItem(voiceKey) ?? 'English')
  const [showEnv, setShowEnv] = useState(false)
  const [previewMode, setPreviewMode] = useState<'preview' | 'unreal'>('preview')
  const [ueBusy, setUeBusy] = useState(false)
  const [ueStatus, setUeStatus] = useState<string>('')
  const [ueError, setUeError] = useState<string | null>(null)
  const [ueImage, setUeImage] = useState<{ path: string; ts: number } | null>(null)
  const [envInfo, setEnvInfo] = useState<SequenceEnvironmentInfo | null>(null)
  const [manualMapPath, setManualMapPath] = useState('')
  const mapKey = (sequence: string) => `deducer.timelineMap:${sequence}`
  const [envLayers, setEnvLayers] = useState<TimelineEnvLayers>({ terrain: true, buildings: true, props: true, vegetation: true, other: true, atmosphere: true })
  const [envStats, setEnvStats] = useState<WorldStreamStats | null>(null)
  const [vfxFilter, setVfxFilter] = useState<TimelineVfxFilter>({ show: true, character: true, environment: true, particles: true })
  const envStreamerRef = useRef<WorldSceneStreamer | null>(null)
  /** The world a level-instance set is placed in, streamed around it (`parentWorldOf`). */
  const parentStreamerRef = useRef<WorldSceneStreamer | null>(null)
  const parentLoadedRef = useRef('')
  const [parentStats, setParentStats] = useState<WorldStreamStats | null>(null)
  const storyLevelsRef = useRef<StoryLevels | null>(null)
  /** The map's own lights; `mapLit` once a map with lights has loaded them. */
  const mapLightsRef = useRef<MapLightRig | null>(null)
  const mapEffectsRef = useRef<MapEffects | null>(null)
  const [mapLit, setMapLit] = useState(false)
  /** The map's lights have been read (or there are none): the scene's light set is final. */
  const [lightsReady, setLightsReady] = useState(false)
  const lightsReadyRef = useRef(false)
  /** Puts the scene in its state at a time and returns the camera; set once the player is ready. */
  const applyTimeRef = useRef<((time: number) => Camera) | null>(null)
  /** Shader warm-up before playing; null when done or not started. */
  const [warming, setWarming] = useState<WarmUpProgress | null>(null)
  const warmingRef = useRef(false)
  /** Every warm-up that started, with the key that started it (selftest diagnostics). */
  const warmRunsRef = useRef<string[]>([])
  /** The key of the last warm-up that ran to the end, and a counter that tells a run whether a newer one replaced it. */
  const warmedKeyRef = useRef('')
  const warmRunId = useRef(0)
  /** Play was pressed while the map was still streaming or shaders warming; starts once both are done (L16). */
  const [pendingPlay, setPendingPlay] = useState(false)
  /** The sequence's screen fade (Fade track), drawn over the view. */
  const fadeRef = useRef<HTMLDivElement>(null)
  const cullPos = useMemo(() => new Vector3(), [])
  /** Per level (`levelKey`), the first time the sequence shows one of its possessed actors there. */
  const possessedLevelsRef = useRef<Map<string, number>>(new Map())
  const envTexturesRef = useRef<TextureStore | null>(null)
  const envLoadedMapRef = useRef('')

  useEffect(() => {
    viewport.current?.setBloom(bloom && !!player && player.activeVfx().length > 0 && vfxFilter.show)
  }, [bloom, player, vfxFilter.show])

  useEffect(() => {
    const player = (audio.current = new CuePlayer())
    return () => {
      player.dispose()
      audio.current = null
    }
  }, [])

  // The same graph loads and unloads the dungeon's sublevels (Cut020 clears the banquet hall at its first frame).
  // The places of other worlds that this cutscene's map lists: the streamer leaves them out.
  const foreignLevelsRef = useRef<Promise<ReadonlySet<string>> | undefined>(undefined)
  useEffect(() => {
    storyLevelsRef.current = null
    foreignLevelsRef.current = undefined
    if (!path) return
    const abort = new AbortController()
    const story = get<StoryLevels>('story/levels', { path }, abort.signal)
    foreignLevelsRef.current = story.then((s) => new Set((s.foreign ?? []).map(levelKey)), () => new Set<string>())
    story.then((s) => {
      storyLevelsRef.current = s.levels.length ? s : null
      evalDirty.current = true
      // A map kept from the previous cutscene may have skipped a level this one's story uses.
      void envStreamerRef.current?.requireLevels(s.levels.map((l) => levelKey(l.path)))
    }).catch(() => {})
    return () => abort.abort()
  }, [path])

  // Sound comes from the dialogue graph that plays over this sequence.
  useEffect(() => {
    if (!path) return
    const abort = new AbortController()
    setSoundError('')
    get<CueSheet>('audio/cues', { path, voice }, abort.signal).then((s) => {
      setSheet(s)
      audio.current?.setCues(s.cues)
    }).catch((error) => {
      if (abort.signal.aborted) return
      setSheet(null)
      audio.current?.setCues([])
      setSoundError(errorText(error))
    })
    return () => abort.abort()
  }, [path, voice])

  useEffect(() => {
    const v = (viewport.current = new Viewport(host.current!))
    return () => {
      envStreamerRef.current?.dispose()
      envStreamerRef.current = null
      parentStreamerRef.current?.dispose()
      parentStreamerRef.current = null
      mapLightsRef.current?.dispose()
      mapLightsRef.current = null
      mapEffectsRef.current?.dispose()
      mapEffectsRef.current = null
      envTexturesRef.current?.dispose()
      envTexturesRef.current = null
      v.dispose()
      viewport.current = null
    }
  }, [])

  // Resolve real Game Environment metadata for the selected sequence
  useEffect(() => {
    setEnvInfo(null)
    // The previous cutscene's lights are not this one's: with the same map the lights effect does not re-run until the
    // map's first pass is done, and a warm-up started on the stale flag was aborted when it did.
    setLightsReady(false)
    setManualMapPath('')
    setEnvStats(null)
    setParentStats(null)
    envLoadedMapRef.current = ''
    parentLoadedRef.current = ''
    if (envStreamerRef.current) envStreamerRef.current.root.visible = false
    if (parentStreamerRef.current) parentStreamerRef.current.root.visible = false
    if (!path) return
    const abort = new AbortController()
    // The map chosen by hand for this cutscene comes back with the info, so it streams with the same stage.
    const resolved = (info: SequenceEnvironmentInfo) => {
      if (abort.signal.aborted) return
      const chosen = localStorage.getItem(mapKey(path)) ?? ''
      setEnvInfo(info)
      setManualMapPath(chosen)
      if (chosen || info.primaryMapPath) setShowEnv(true)
    }
    get<SequenceEnvironmentInfo>('sequence/environment', { path }, abort.signal)
      .then(resolved)
      // No environment info: play without a map rather than hold Play forever (L16).
      .catch(() => resolved({ sequencePath: path, resolutionStatus: 'none', method: '', confidence: '', provenance: [], candidateMaps: [], selectedCells: [] }))
    return () => abort.abort()
  }, [path])

  /** A map picked by hand is kept for this cutscene; picking the resolver's own goes back to Auto. */
  const chooseMap = (map: string) => {
    const manual = map === envInfo?.primaryMapPath ? '' : map
    if (path) {
      if (manual) localStorage.setItem(mapKey(path), manual)
      else localStorage.removeItem(mapKey(path))
    }
    setManualMapPath(manual)
  }

  // Lazily stream & display the real Game Environment without interrupting playback or audio
  const effectiveEnvMap = manualMapPath || envInfo?.primaryMapPath || ''
  useEffect(() => {
    const v = viewport.current
    if (!v) return
    const rig = mapLightsRef.current
    const useMap = showEnv && envLayers.atmosphere && mapLit && !!rig
    // The map's lights cast shadows. The setting is part of every shader, which are then prepared again.
    if (v.renderer.shadowMap.enabled !== shadows) {
      v.renderer.shadowMap.enabled = shadows
      v.scene.traverse((o) => { for (const m of [(o as Mesh).material ?? []].flat()) m.needsUpdate = true })
    }
    if (useMap) v.scene.add(rig.group)
    else rig?.group.removeFromParent()
    v.setLighting(showEnv && envLayers.atmosphere ? (useMap ? 'map' : 'outdoor') : 'studio', useMap ? rig.exposure ?? undefined : undefined)
    // That put back the map's exposure and the stand-in reflections: draw the frame again so the shot's apply, paused too.
    evalDirty.current = true
    if (!showEnv || !effectiveEnvMap) {
      if (envStreamerRef.current) envStreamerRef.current.root.visible = false
      return
    }
    envTexturesRef.current ??= new TextureStore(v.renderer, 2048)
    if (!envStreamerRef.current) {
      const streamer = new WorldSceneStreamer(envTexturesRef.current, (st) => setEnvStats(st))
      // Wire boxes stand in for meshes that could not be read: a map-debugging aid, not part of the scene.
      streamer.missingGroup.visible = false
      v.scene.add(streamer.root)
      envStreamerRef.current = streamer
    }
    const streamer = envStreamerRef.current
    streamer.root.visible = true
    streamer.layers.terrain.visible = envLayers.terrain
    streamer.layers.buildings.visible = envLayers.buildings
    streamer.layers.props.visible = envLayers.props
    streamer.layers.vegetation.visible = envLayers.vegetation
    streamer.layers.other.visible = envLayers.other
    if (envLoadedMapRef.current !== effectiveEnvMap) {
      if (!envInfo || (!manualMapPath && !player)) return
      envLoadedMapRef.current = effectiveEnvMap
      // cameraFocus is the stage (the shots' anchor, or the median of the actors), or the map's own focus when the stage is unknown.
      const center = envInfo?.cameraFocus ?? envInfo?.stageBounds?.center
      const stageCenter: [number, number, number] | null = center && center.length >= 3 ? [center[0], center[1], center[2]] : null
      const aspect = v.camera.aspect > 0 ? v.camera.aspect : 16 / 9
      const cameraFrustums = !manualMapPath && player ? player.collectCameraFrustums(aspect, clockRef.current.time) : undefined
      void streamer.loadMap(effectiveEnvMap, {
        skipSublevels: foreignLevelsRef.current,
        placement: placementOf(envInfo, effectiveEnvMap),
        stageCenter,
        recommendedCells: envInfo?.selectedCells ?? null,
        maxInitialDetailCells: cameraFrustums?.length ? 96 : 160,
        maxSublevels: 24,
        rangeScale: 0.5,
        cameraFrustums: cameraFrustums?.length ? cameraFrustums : undefined,
      })
    }
  }, [showEnv, effectiveEnvMap, envLayers, envInfo, mapLit, shadows, player, manualMapPath])

  // A level instance used as the set stands in a world (Cut020_H's office in SP_OW_Main): the shots that look out of it
  // see that world. Its cells within the game's loading ranges of the placement stream in a second streamer, at the
  // world's own coordinates; the cells holding the instance's own copies stay hidden, since the instance draws them.
  const parentWorld = useMemo(() => parentWorldOf(envInfo, effectiveEnvMap), [envInfo, effectiveEnvMap])
  useEffect(() => {
    const v = viewport.current
    if (!v) return
    if (!showEnv || !parentWorld) {
      if (parentStreamerRef.current) parentStreamerRef.current.root.visible = false
      return
    }
    envTexturesRef.current ??= new TextureStore(v.renderer, 2048)
    if (!parentStreamerRef.current) {
      const streamer = new WorldSceneStreamer(envTexturesRef.current, (st) => setParentStats(st))
      streamer.missingGroup.visible = false
      v.scene.add(streamer.root)
      parentStreamerRef.current = streamer
    }
    const streamer = parentStreamerRef.current
    streamer.root.visible = true
    streamer.layers.terrain.visible = envLayers.terrain
    streamer.layers.buildings.visible = envLayers.buildings
    streamer.layers.props.visible = envLayers.props
    streamer.layers.vegetation.visible = envLayers.vegetation
    streamer.layers.other.visible = envLayers.other
    const key = `${effectiveEnvMap}|${parentWorld.world}`
    if (parentLoadedRef.current === key || !envInfo || (!manualMapPath && !player)) return
    parentLoadedRef.current = key
    const aspect = v.camera.aspect > 0 ? v.camera.aspect : 16 / 9
    const cameraFrustums = !manualMapPath && player ? player.collectCameraFrustums(aspect, clockRef.current.time) : undefined
    // The instance is drawn by the main streamer: a sublevel entry for it in the world must not load it again.
    const own = levelKey(effectiveEnvMap)
    const skip = (foreignLevelsRef.current ?? Promise.resolve(new Set<string>())).then((s) => new Set([...s, own]), () => new Set([own]))
    void streamer.loadMap(parentWorld.world, {
      skipSublevels: skip,
      stageCenter: parentWorld.center,
      maxInitialDetailCells: cameraFrustums?.length ? 96 : 160,
      maxSublevels: 24,
      // The world's own loading ranges around the placement (the main grid's for its cells).
      rangeScale: 1,
      cameraFrustums: cameraFrustums?.length ? cameraFrustums : undefined,
    }).catch(() => {})
    // loadMap reset the level states synchronously; cells that arrive later follow these.
    if (parentWorld.cells.length) streamer.setLevelShown(new Map(parentWorld.cells.map((c) => [levelKey(c), false])))
  }, [showEnv, parentWorld, effectiveEnvMap, envLayers, envInfo, player, manualMapPath])

  // Level actors the sequence possesses: like the game, bind them only when their level is loaded, and let the
  // sequence's copy replace the map's (a door it opens, a lamp it hides).
  const envLoading = envStats?.loading ?? true
  // The map's first streaming pass is done (L16): latched, so later cell streaming neither holds Play nor
  // restarts the shader warm-up. Reset when the cutscene or the map changes.
  const [envFirstPass, setEnvFirstPass] = useState('')
  const envKey = `${path}|${effectiveEnvMap}`
  // The story's levels (a room's level instance a shot needs) are asked for once the sequence is read, usually after the map's
  // first pass: Play waits for that too, or the set comes in piece by piece after it starts.
  const [levelsAsked, setLevelsAsked] = useState('')
  // Only this cutscene's own load counts: the streamer also reports between loads (culling, the previous scene),
  // and a "not loading" from before the load starts would release Play over an empty set.
  const envSawLoading = useRef('')
  if (envStats?.loading) envSawLoading.current = envKey
  if (envStats && !envStats.loading && envStats.overview && envSawLoading.current === envKey && levelsAsked === envKey && envFirstPass !== envKey) setEnvFirstPass(envKey)
  const envReady = envFirstPass === envKey
  // The same latch for the world around a level instance. No overview needed: a world that fails to load ends its
  // pass too, and must not hold Play (L16).
  const [parentFirstPass, setParentFirstPass] = useState('')
  const parentKey = showEnv && parentWorld ? `${envKey}|${parentWorld.world}` : ''
  const parentSawLoading = useRef('')
  if (parentKey && parentStats?.loading) parentSawLoading.current = parentKey
  if (parentKey && parentStats && !parentStats.loading && parentSawLoading.current === parentKey && parentFirstPass !== parentKey) setParentFirstPass(parentKey)
  const parentReady = !parentKey || parentFirstPass === parentKey
  // The map's own lights, read once the map and its sublevels are known.
  useEffect(() => {
    const streamer = envStreamerRef.current
    const overview = streamer?.mapOverview
    if (!envReady) {
      // A new cutscene or map: the rig still holds the previous map's grade and exposure until this map has loaded.
      mapLightsRef.current?.clearMap()
      lightsReadyRef.current = false
      setMapLit(false)
      setLightsReady(false)
    }
    if (!showEnv || !effectiveEnvMap || !overview || !envReady) return
    const abort = new AbortController()
    const rig = (mapLightsRef.current ??= new MapLightRig())
    lightsReadyRef.current = false
    setLightsReady(false)
    // The world a level instance stands in brings the sky cube (seen through the windows) and fog the instance has none of.
    void rig.load(effectiveEnvMap, overview, abort.signal, placementOf(envInfo, effectiveEnvMap), parentWorld?.world).finally(() => {
      if (abort.signal.aborted) return
      setMapLit(rig.count > 0)
      lightsReadyRef.current = true
      setLightsReady(true)
      evalDirty.current = true
      const v = viewport.current, textures = envTexturesRef.current
      if (!v || !textures) return
      const effects = (mapEffectsRef.current ??= new MapEffects())
      v.scene.add(effects.group)
      void effects.load(rig.effects, textures, abort.signal).finally(() => { evalDirty.current = true })
    })
    return () => abort.abort()
  }, [showEnv, effectiveEnvMap, envReady, parentWorld?.world])

  // Each shot's own lights (its LGTMap). They only fill the fixed light pool, so shaders do not change and the
  // warm-up need not wait for them.
  useEffect(() => {
    if (!player?.root) mapLightsRef.current?.clearShots()
    if (!player?.root || !showEnv) return
    const abort = new AbortController()
    const rig = (mapLightsRef.current ??= new MapLightRig())
    // SPLevelPrestreamingTrack: the shot maps the game loads over each time range. Its LGTMaps are the shots' lights;
    // cuts without the track fall back to the shot-name rule.
    const loads = player.root.sequence.tracks.filter((t) => t.type === 'prestream').flatMap((t) => t.sections).filter((k) => k.shown !== false)
    const shotMaps = loads.length
      ? loads.flatMap((k) => (k.levels ?? []).filter((l) => /_LGTMap$/i.test(l)).map((map) => ({ start: k.start, end: k.end, map })))
      : player.root.shots.map((s) => s.section)
    void rig.loadShots(shotMaps, abort.signal).finally(() => { evalDirty.current = true })
    return () => abort.abort()
  }, [player, showEnv])

  // Shader warm-up: once the sequence, the map and its lights are in, visit every shot off screen.
  // Wait for the final light set: a program compiled under other lights is a different program.
  // Also wait for the scene's environment info, which may turn the map on (showEnv) a moment after opening.
  // Both must belong to this cutscene: for a render after a path change they are still the previous cutscene's, and a
  // warm-up started on that mix is aborted a moment later by the real one.
  const warmReady = !!player && player.root?.sequence.path === path && !!envInfo && (!envInfo.sequencePath || envInfo.sequencePath === path) && (!showEnv || !effectiveEnvMap || (envReady && lightsReady && parentReady))
  const warmKey = warmReady ? `${path}|${showEnv ? effectiveEnvMap : ''}|${mapLit}|${shadows}` : ''
  useEffect(() => {
    const v = viewport.current
    if (!warmKey || !player || !v || !applyTimeRef.current) return
    // Already prepared under exactly this key: a flicker of the readiness flags (the key goes '' and back) is not new
    // materials to compile, so a later seek or reload of a light must not hide the viewport again.
    if (warmedKeyRef.current === warmKey) return
    const run = ++warmRunId.current
    const c = clockRef.current
    const root = player.root
    if (!root) return
    const abort = new AbortController()
    const resume = c.time, wasPlaying = c.playing
    c.playing = false
    warmingRef.current = true
    warmRunsRef.current.push(warmKey)
    setWarming({ done: 0, total: 1 })
    const sections = [...root.shots.map((s) => s.section), ...root.cuts]
    const times = warmUpTimes(sections, root.sequence.start, root.sequence.end)
    const canvas = v.renderer.domElement
    canvas.style.visibility = 'hidden'
    v.suspended = true
    player.cullingEnabled = false
    void warmUp(v.renderer, v.scene, times, (t) => {
      const camera = applyTimeRef.current!(t)
      if (camera !== v.camera && (camera as PerspectiveCamera).isPerspectiveCamera && (camera as PerspectiveCamera).aspect !== v.camera.aspect) {
        ;(camera as PerspectiveCamera).aspect = v.camera.aspect
        ;(camera as PerspectiveCamera).updateProjectionMatrix()
      }
      camera.getWorldPosition(cullPos)
      envStreamerRef.current?.updateCulling(cullPos, 1400, 0.002, camera, v.renderer.shadowMap.enabled)
      parentStreamerRef.current?.updateCulling(cullPos, 1400, 0.002, camera, v.renderer.shadowMap.enabled)
      v.activeCamera = c.gameCamera ? player.camera : null
      return camera
    }, (camera) => v.sceneTarget(camera), () => v.renderNow(), setWarming, abort.signal)
      .catch(() => {})
      .finally(() => {
        // An aborted run ends later than its successor starts: only the latest run gives the viewport back.
        if (run !== warmRunId.current) return
        player.cullingEnabled = true
        canvas.style.visibility = ''
        v.suspended = false
        warmingRef.current = false
        setWarming(null)
        if (abort.signal.aborted) return
        warmedKeyRef.current = warmKey
        c.time = resume
        c.playing = wasPlaying
        evalDirty.current = true
      })
    return () => abort.abort()
    // eslint-disable-next-line react-hooks/exhaustive-deps
  }, [warmKey])

  // A held Play starts once the map has streamed and the warm-up is over (declared after the warm-up so a warm-up
  // starting in the same commit is seen through warmingRef).
  useEffect(() => {
    if (!pendingPlay || !warmReady || warming || warmingRef.current) return
    setPendingPlay(false)
    const c = clockRef.current, root = player?.root
    if (root && c.time >= root.sequence.end) c.time = root.sequence.start
    c.playing = true
    evalDirty.current = true
    refresh()
    // eslint-disable-next-line react-hooks/exhaustive-deps
  }, [pendingPlay, warmReady, warming])
  useEffect(() => setPendingPlay(false), [path])


  useEffect(() => {
    const streamer = envStreamerRef.current
    if (!player) return
    player.levelHidden.clear()
    const firstShown = new Map<string, number>()
    for (const a of player.placedActors()) {
      if (a.firstShown === null || /\/SeqRes\//i.test(a.level)) continue
      const key = levelKey(a.level)
      firstShown.set(key, Math.min(firstShown.get(key) ?? Infinity, a.firstShown))
    }
    possessedLevelsRef.current = firstShown
    evalDirty.current = true
    void streamer?.requireLevels(firstShown.keys())
    setLevelsAsked(`${path}|${effectiveEnvMap}`)
    if (!showEnv || !streamer || envLoading) { streamer?.setOwnedActors(new Set()); return }
    for (const a of player.placedActors()) {
      // Cinematic levels (a shot's ANIMap, LGTMap, FXMap) are loaded by the sequence itself.
      if (/\/SeqRes\//i.test(a.level)) continue
      if (!streamer.loadedLevels.has(levelKey(a.level))) player.levelHidden.add(a.id)
    }
    // Level copies of possessed actors are hidden only while a shot drives them (driveActorVisibility, per frame).
    streamer.setOwnedActors(new Set())
  }, [player, showEnv, envLoading, effectiveEnvMap])

  useEffect(() => {
    const v = viewport.current
    if (!v || !path) return
    const abort = new AbortController(), textures = new TextureStore(v.renderer, 0), p = new SequencePlayer(textures, abort.signal)
    const c = clockRef.current
    c.playing = false
    history.current = { past: [], future: [] }
    setLock('none')
    warmedKeyRef.current = '' // a new player has none of the shaders and textures the last one prepared
    setPlayer(null)
    setState({ progress: [0, 1] })
    void (async () => {
      try {
        const sequence = await get<Sequence>('sequence', { path }, abort.signal)
        let lastProgress = 0
        await p.load(sequence, (done, total) => {
          if (abort.signal.aborted) return
          const now = performance.now()
          if (done === total || now - lastProgress >= 80) {
            lastProgress = now
            setState({ progress: [done, total] })
          }
        })
        const at = Number(params.get('at'))
        c.time = Number.isFinite(at) && at > sequence.start ? Math.min(at, sequence.end) : sequence.start
        // Pre-compile shaders for every shot and actor up front so camera cuts do not hitch during playback.
        p.revealAll()
        await v.show(p.group)
        p.evaluate(Math.min(c.time, sequence.end - 1e-4), v.activeCamera ?? v.camera, !!v.activeCamera)
        abort.signal.throwIfAborted()
        // The whole set can be 100 m wide with parked props, so start at the game camera or at one character.
        v.setRange(0.03, 3000)
        const seen = p.inView(p.camera ?? v.camera)
        if (p.camera) v.nav.take(p.camera, Math.min(Math.max(seen?.distance ?? 3, 0.3), 12))
        else {
          const main = [...p.visible()].sort(([, a], [, b]) => b.character!.bones.length - a.character!.bones.length)[0]
          const at = main && p.extent(main[0])
          v.camera.position.set(1.2, 1.5, 4)
          v.orbit.target.set(0, 1, 0)
          if (at) v.nav.lookAt(at.middle, at.size * 1.5)
        }
        v.nav.setHome()
        let lastTime = c.time
        let lastCam = Boolean(p.camera)
        let lastAnchor = p.runtimeAnchor?.anchor ?? ''
        evalDirty.current = false
        const applyTime = (time: number) => {
          // The last section ends at `end`, so stay just inside it.
          const story = storyLevelsRef.current ? levelStateAt(storyLevelsRef.current, possessedLevelsRef.current, time) : null
          // The sequence's own level visibility sections act over the story graph's state while they run.
          const seqLevels = p.levelVisibilityAt(time, story)
          const levels = story || seqLevels.size ? new Map([...(story ?? []), ...seqLevels]) : null
          p.storyHiddenLevels = new Set(levels ? [...levels].filter(([, shown]) => !shown).map(([key]) => key) : [])
          p.evaluate(Math.min(time, sequence.end - 1e-4), v.activeCamera ?? v.camera, !!v.activeCamera)
          const fade = p.fadeAt(time), fadeEl = fadeRef.current
          if (fadeEl) {
            fadeEl.style.opacity = String(fade?.amount ?? 0)
            // The fade colour is linear; the page needs sRGB.
            if (fade) fadeEl.style.backgroundColor = `rgb(${fade.color.map((c) => Math.round(255 * Math.min(1, c <= 0.0031308 ? 12.92 * c : 1.055 * c ** (1 / 2.4) - 0.055))).join(',')})`
          }
          if (!focusBlurRef.current && p.camera) p.camera.userData.lens = null
          const camera = (c.gameCamera && p.camera) || v.camera
          if (levels) envStreamerRef.current?.setLevelShown(levels)
          const rig = mapLightsRef.current
          if (rig?.group.parent) {
            const grade = Object.keys(p.shotGrade).length ? p.shotGrade : null
            rig.update(camera, envStreamerRef.current?.hiddenLevels ?? new Set(), p.mapActorShown, time, p.shotActors, p.shotKeys, grade)
            // Each shot fixes its own exposure; a uniform, so no shader changes.
            if (rig.exposureNow != null) v.renderer.toneMappingExposure = rig.exposureNow
            v.setReflection(rig.reflection)
            v.setSky(rig.sky)
          }
          const effects = mapEffectsRef.current
          if (effects) {
            const filter = p.vfxFilter
            effects.group.visible = !!rig?.group.parent && filter?.show !== false && filter?.environment !== false
            if (effects.group.visible) effects.update(time, camera, envStreamerRef.current?.hiddenLevels ?? new Set())
          }
          // Bloom and vignette belong to the game camera's picture.
          if (camera !== v.camera) {
            camera.userData.post = rig?.group.parent ? rig.postNow : null
            camera.userData.grade = rig?.group.parent ? rig.gradeNow : null
            camera.userData.fog = rig?.group.parent ? rig.fogNow : null
          }
          envStreamerRef.current?.driveActorVisibility(p.mapActorShown, p.possessedNow)
          // A video export stops the frame loop, and the map's culling runs from it: without this the export drew the
          // map as culled from the camera of the last live frame, so places and props the shot shows were left out.
          if (v.holding && envStreamerRef.current && !warmingRef.current) {
            camera.updateMatrixWorld(true)
            camera.getWorldPosition(cullPos)
            envStreamerRef.current.updateCulling(cullPos, 1400, 0.002, camera, v.renderer.shadowMap.enabled)
            parentStreamerRef.current?.updateCulling(cullPos, 1400, 0.002, camera, v.renderer.shadowMap.enabled)
          }
          return camera
        }
        applyTimeRef.current = applyTime
        let cullFrame = 0
        let lastCullCam: Camera | null = null
        const lastCullPos = new Vector3()
        const lastCullDir = new Vector3(0, 0, -1)
        let lastCullFov = -1
        const cullDir = new Vector3()
        let lastFreeStreamAt = 0
        const lastFreeTarget = new Vector3()
        const lastFreeDir = new Vector3(0, 0, -1)
        v.onFrame = (delta) => {
          let stopped = false
          // Distance, screen-size and camera-frustum culling of the map from the camera in use. A finer ratio than
          // the World page's: a cutscene looks at small props, so only what is a few pixels wide drops out.
          const streamer = envStreamerRef.current
          // A seek or cut changes the camera at once: cull from the new one, not the pose of the last pass.
          const jumped = evalDirty.current || Math.abs(c.time - lastTime) > 0.25
          if (c.playing) {
            c.time += delta * c.speed * p.slomoAt(c.time)
            if (c.time >= sequence.end) {
              c.time = sequence.end
              c.playing = false
              stopped = true
            }
          }
          if (c.playing || stopped || evalDirty.current || c.time !== lastTime) {
            applyTime(c.time)
            lastTime = c.time
            evalDirty.current = false
            if (clockTextRef.current) clockTextRef.current.textContent = `${clock(c.time)} / ${clock(sequence.end)} · ${Math.round(c.time * sequence.fps)}`
            if (wideRangeRef.current) wideRangeRef.current.value = String(c.time)
            for (const fn of clockListeners.current) fn()
          }
          audio.current?.update(c.time, c.playing, c.speed * p.slomoAt(c.time))
          v.activeCamera = c.gameCamera ? p.camera : null
          if (!warmingRef.current) textureMemory.tick(v.scene, v.activeCamera ?? v.camera, v.renderer.domElement.clientHeight)
          if (streamer && !warmingRef.current) {
            const cam = v.activeCamera ?? v.camera
            if (cam !== v.camera && (cam as PerspectiveCamera).isPerspectiveCamera && (cam as PerspectiveCamera).aspect !== v.camera.aspect) {
              ;(cam as PerspectiveCamera).aspect = v.camera.aspect
              ;(cam as PerspectiveCamera).updateProjectionMatrix()
            }
            cam.getWorldPosition(cullPos)
            cam.getWorldDirection(cullDir)
            const fov = (cam as PerspectiveCamera).isPerspectiveCamera ? (cam as PerspectiveCamera).fov : -1
            if (
              jumped
              || cam !== lastCullCam
              || cullPos.distanceToSquared(lastCullPos) > 0.25
              || cullDir.dot(lastCullDir) < 0.9994
              || Math.abs(fov - lastCullFov) > 0.5
              || cullFrame++ % 16 === 0
            ) {
              lastCullCam = cam
              lastCullPos.copy(cullPos)
              lastCullDir.copy(cullDir)
              lastCullFov = fov
              window.deducerCull = streamer.updateCulling(cullPos, 1400, 0.002, cam, v.renderer.shadowMap.enabled)
              parentStreamerRef.current?.updateCulling(cullPos, 1400, 0.002, cam, v.renderer.shadowMap.enabled)
            }
            if (!c.gameCamera && !streamer.isLoading) {
              const now = performance.now()
              if (now - lastFreeStreamAt > 500 && (v.orbit.target.distanceToSquared(lastFreeTarget) > 400 || cullDir.dot(lastFreeDir) < 0.85)) {
                lastFreeStreamAt = now
                lastFreeTarget.copy(v.orbit.target)
                lastFreeDir.copy(cullDir)
                void streamer.streamAround(v.orbit.target, 16, v.camera)
                const around = parentStreamerRef.current
                if (around?.root.visible && !around.isLoading) void around.streamAround(v.orbit.target, 16, v.camera)
              }
            }
          }
          const hasCam = Boolean(p.camera), anchorName = p.runtimeAnchor?.anchor ?? ''
          if (stopped || (c.gameCamera && hasCam !== lastCam) || anchorName !== lastAnchor) {
            lastCam = hasCam
            lastAnchor = anchorName
            refresh()
          }
        }
        setState({})
        setPlayer(p)
        window.deducer = { player: p, viewport: v, clock: c, audio: audio.current, apply: applyTime, record, get world() { return envStreamerRef.current }, get parentWorld() { return parentStreamerRef.current },get lights() { return mapLightsRef.current }, get lightsReady() { return lightsReadyRef.current }, get warming() { return warmingRef.current }, get warmRuns() { return warmRunsRef.current }, get mapEffectStats() { return mapEffectsRef.current?.stats() }, get mapEffects() { return mapEffectsRef.current }, warmUpStats, textureMemory }
      } catch (error) {
        if (!abort.signal.aborted) setState({ error: errorText(error) })
      }
    })()
    return () => {
      abort.abort()
      v.onFrame = () => {}
      v.activeCamera = null
      p.dispose()
      textures.dispose()
    }
  }, [path])

  const c = clockRef.current, root = player?.root
  const extraLanes = useMemo(() => (root ? soundLanes(sheet, root.sequence.end, t) : []), [sheet, root, t])
  const seek = (time: number) => {
    if (!root) return
    c.time = Math.max(root.sequence.start, Math.min(root.sequence.end, time))
    evalDirty.current = true
    refresh()
  }
  const snapshot = (): Snapshot => ({ time: c.time, hidden: [...player!.hidden] })
  const remember = () => {
    const h = history.current
    h.past = [...h.past.slice(-99), snapshot()]
    h.future = []
  }
  const step = (from: 'past' | 'future', to: 'past' | 'future') => {
    const s = player && history.current[from].pop()
    if (!s) return
    history.current[to].push(snapshot())
    c.playing = false
    c.time = s.time
    player.hidden.clear()
    for (const id of s.hidden) player.hidden.add(id)
    evalDirty.current = true
    refresh()
  }
  const undo = () => step('past', 'future'), redo = () => step('future', 'past')
  const pointOf = (id: string, out: Vector3) => {
    const [name, bone] = id.split('|'), actor = player?.visible().get(name)
    return actor ? actor.character!.point(bone ? actor.character!.boneIndex(bone) : -1, out) : null
  }
  const free = () => {
    if (!c.gameCamera) return
    c.gameCamera = false
    if (player?.camera) viewport.current?.nav.take(player.camera, Math.min(Math.max(player.inView(player.camera)?.distance ?? 3, 0.3), 12))
    if (viewport.current) viewport.current.activeCamera = null
  }
  const lockTo = (id: string) => {
    setLock(id)
    const point = id !== 'none' && pointOf(id, new Vector3()), at = player?.extent(id.split('|')[0])
    if (!point || !at) return
    free()
    viewport.current?.nav.lookAt(point, at.size * (id.includes('|') ? 0.4 : 1.3))
  }
  const actors = player ? [...player.visible()] : []
  // Moving characters first; the list also holds props.
  const people = actors.filter(([, a]) => a.character!.bones.length > 1).sort(([, a], [, b]) => b.character!.bones.length - a.character!.bones.length)
  const focus = () => {
    const v = viewport.current
    if (!player || !v) return
    const near = player.inView(v.activeCamera ?? v.camera)?.name
    const name = lock !== 'none' ? lock : near ?? people[0]?.[0] ?? actors[0]?.[0], at = name && player.extent(name.split('|')[0])
    if (!name || !at) return
    free()
    const part = name.includes('|') && pointOf(name, new Vector3())
    v.nav.lookAt(part || at.middle, at.size * (part ? 0.4 : 1.3))
    refresh()
  }
  const options = [
    ...people.flatMap(([name, a]) => [[name, name], ...spots.filter(([bone]) => a.character!.boneIndex(bone) >= 0).map(([bone, th, en]) => [`${name}|${bone}`, `${name} · ${t(th, en)}`])]),
    ...actors.filter(([, a]) => a.character!.bones.length <= 1).map(([name]) => [name, name]),
  ]
  // What the picture shows comes first, so L locks to it.
  const seen = player && viewport.current && player.inView(viewport.current.activeCamera ?? viewport.current.camera)?.name
  const first = seen ?? options[0]?.[0] ?? 'none'
  if (lock !== 'none' && !options.some(([id]) => id === lock)) options.push([lock, lock.replace('|', ' · ')])
  useEffect(() => {
    const nav = viewport.current?.nav
    if (!nav || lock === 'none') return
    // While the actor is off screen the camera waits, and it catches up when the actor returns.
    const point = new Vector3()
    let known = false
    nav.follow = () => {
      if (pointOf(lock, point)) known = true
      return known ? point : null
    }
    return () => { nav.follow = () => null }
  }, [lock, player])
  const keys = useRef<(e: KeyboardEvent) => void>(() => {})
  keys.current = (e) => {
    const nav = viewport.current?.nav
    if (!nav || !player || typing(e)) return
    if (e.ctrlKey && e.code === 'KeyZ') { e.preventDefault(); if (e.shiftKey) redo(); else undo() }
    else if (e.ctrlKey && e.code === 'KeyY') { e.preventDefault(); redo() }
    else if (cameraKey(e, nav, focus, () => lockTo(lock === 'none' ? first : 'none'))) refresh()
    else if (e.code === 'KeyX' && !e.ctrlKey && !e.altKey) setWide(!wide)
    else if (e.code === 'Space' && !(e.target as HTMLElement).matches('button, input')) { e.preventDefault(); play() }
  }
  useEffect(() => {
    const key = (e: KeyboardEvent) => keys.current(e)
    addEventListener('keydown', key)
    return () => removeEventListener('keydown', key)
  }, [])
  // Dragging the picture takes over from the game camera.
  useEffect(() => {
    const canvas = host.current!
    let start: { x: number; y: number } | null = null
    const down = (e: globalThis.PointerEvent) => { start = { x: e.clientX, y: e.clientY } }
    const move = (e: globalThis.PointerEvent) => { if (start && e.buttons && Math.hypot(e.clientX - start.x, e.clientY - start.y) > 4) { start = null; takeOver.current() } }
    const wheel = () => takeOver.current()
    canvas.addEventListener('pointerdown', down, true)
    canvas.addEventListener('pointermove', move, true)
    canvas.addEventListener('wheel', wheel, { capture: true, passive: true })
    return () => {
      canvas.removeEventListener('pointerdown', down, true)
      canvas.removeEventListener('pointermove', move, true)
      canvas.removeEventListener('wheel', wheel, true)
    }
  }, [])
  const takeOver = useRef(() => {})
  takeOver.current = () => { if (player && c.gameCamera) { free(); refresh() } }
  const runUe54 = async (openInEditor: boolean) => {
    if (!path || ueBusy) return
    setUeBusy(true)
    setUeError(null)
    setUeStatus(openInEditor ? t('กำลังสร้างฉากและเปิด UE 5.4...', 'Building scene & launching UE 5.4...') : t('กำลังเรนเดอร์ผ่าน UE 5.4...', 'Rendering in UE 5.4...'))
    try {
      const res = await send<{ success: boolean; summary?: string; error?: string; outputImagePath?: string }>('POST', 'engine/native-render', {
        assetPath: path,
        kind: 'sequence',
        backendId: 'unreal-native',
        timeSec: clockRef.current.time,
        requireLiveRender: true,
        openInEditor,
      })
      if (res.success) {
        if (res.outputImagePath) setUeImage({ path: res.outputImagePath, ts: Date.now() })
        setUeStatus(res.outputImagePath ? `UE 5.4 OK: ${res.outputImagePath}` : (res.summary ?? 'UE 5.4 OK'))
      } else {
        setUeStatus('')
        setUeError(res.error ?? 'UE 5.4 Failed')
      }
    } catch (e) {
      setUeStatus('')
      setUeError(errorText(e))
    } finally {
      setUeBusy(false)
    }
  }
  const play = () => {
    audio.current?.resume()
    // The map is still streaming or shaders warming: hold the press instead of playing over an empty set.
    // A second press while held plays at once (a map that never finishes must not lock Play).
    // The warm-up is short and restores the clock itself, so a press during it is only held.
    if (warmingRef.current) { setPendingPlay(true); return }
    if (!pendingPlay && !c.playing && !warmReady) { setPendingPlay(true); return }
    setPendingPlay(false)
    if (root && !c.playing && c.time >= root.sequence.end) c.time = root.sequence.start
    c.playing = !c.playing
    refresh()
  }
  return (
    <div className="flex h-full gap-2.5 p-3">
      <div className={wide ? 'hidden' : 'flex min-h-0'}><SequenceList path={path} /></div>
      <div className="flex min-w-0 flex-1 flex-col gap-2.5">
        <div className="relative min-h-0 flex-[3] overflow-hidden rounded-xl bg-card">
          <div ref={host} className="absolute inset-0" />
          <div ref={fadeRef} className="pointer-events-none absolute inset-0 bg-black opacity-0" />
          {player && <Subtitle audio={audio.current} clock={c} listeners={clockListeners.current} />}
          {warming && (
            <div className="pointer-events-none absolute left-1/2 top-1/2 -translate-x-1/2 -translate-y-1/2 rounded-md bg-black/70 px-3 py-1.5 text-xs text-neutral-200">
              {t('กำลังเตรียมเชดเดอร์', 'Preparing shaders')} {Math.round((warming.done / Math.max(1, warming.total)) * 100)}%
            </div>
          )}
          {!warming && showEnv && !!effectiveEnvMap && (!envReady || !parentReady) && player && (
            <div className="pointer-events-none absolute left-1/2 top-3 -translate-x-1/2 rounded-md bg-black/70 px-3 py-1.5 text-xs text-neutral-200">
              {envReady
                ? <>{t('กำลังโหลดโลกรอบฉาก', 'Loading the world around the set')} {Math.round((parentStats?.progress ?? 0) * 100)}%</>
                : <>{t('กำลังโหลดแผนที่', 'Loading map')} {Math.round((envStats?.progress ?? 0) * 100)}%</>}
              {pendingPlay && t(' · จะเล่นเมื่อพร้อม (กดอีกครั้งเพื่อเล่นเลย)', ' · plays when ready (press again to play now)')}
            </div>
          )}
          {player && viewport.current && <CameraBar nav={viewport.current.nav} lock={lock} options={options} onLock={lockTo} onFocus={focus} first={first} />}
          {!path && <div className="pointer-events-none absolute inset-0"><Note>{t('เลือกไทม์ไลน์ทางซ้าย', 'Pick a timeline on the left')}</Note></div>}
          {state.progress && <div className="absolute inset-0 flex flex-col items-center justify-center bg-card/80"><div className="h-8"><Spinner /></div><span className="pt-8 font-mono text-neutral-500">{state.progress.join(' / ')}</span></div>}
          {state.error && <div className="absolute inset-0"><Note error>{state.error}</Note></div>}
          {ueImage && (
            <div className="absolute inset-3 z-20 flex flex-col overflow-hidden rounded-xl border border-emerald-400/40 bg-neutral-950/95 shadow-2xl">
              <div className="flex items-center justify-between border-b border-white/10 px-3 py-1.5 text-xs">
                <span className="truncate font-mono text-emerald-300" title={ueImage.path}>UE 5.4 Render · {ueImage.path}</span>
                <div className="flex items-center gap-1.5">
                  <Button onClick={() => void send('POST', 'reveal', { path: ueImage.path })}>{t('เปิดโฟลเดอร์', 'Open Folder')}</Button>
                  <Button variant="primary" disabled={ueBusy} onClick={() => void runUe54(true)}>{t('เปิดฉากใน UE 5.4', 'Open in UE 5.4')}</Button>
                  <Button onClick={() => setUeImage(null)}>{t('ปิด', 'Close')}</Button>
                </div>
              </div>
              <div className="flex min-h-0 flex-1 items-center justify-center bg-black p-2">
                <img src={url('engine/render-image', { path: ueImage.path, t: ueImage.ts })} alt="UE 5.4 Render" className="max-h-full max-w-full object-contain" />
              </div>
            </div>
          )}
        </div>
        {player && root && (
          <>
            <div className="flex flex-wrap items-center gap-1.5">
              <Button title={t('กลับต้น', 'To start')} icon={<SkipBack />} onClick={() => { remember(); seek(root.sequence.start) }} />
              <Button variant="primary" title={c.playing ? t('หยุด', 'Pause') : t('เล่น', 'Play')} icon={c.playing ? <Pause /> : <Play />} disabled={recording} onClick={play} />
              <span ref={clockTextRef} className="font-mono text-neutral-300">{clock(c.time)} / {clock(root.sequence.end)} · {Math.round(c.time * root.sequence.fps)}</span>
              <Select aria-label={t('ความเร็ว', 'Speed')} value={c.speed} onChange={(e) => { c.speed = +e.target.value; refresh() }}>
                {[0.25, 0.5, 1, 2].map((s) => <option key={s} value={s}>{s}×</option>)}
              </Select>
              <Button title={t('ย้อนกลับ (Ctrl+Z)', 'Undo (Ctrl+Z)')} icon={<Undo2 />} disabled={!history.current.past.length} onClick={undo} />
              <Button title={t('ทำซ้ำ (Ctrl+Y)', 'Redo (Ctrl+Y)')} icon={<Redo2 />} disabled={!history.current.future.length} onClick={redo} />
              <Button active={c.gameCamera} icon={<Video />} onClick={() => { if (c.gameCamera) free(); else c.gameCamera = true; refresh() }}>{c.gameCamera ? t('กล้องเกม', 'Game camera') : t('กล้องอิสระ', 'Free camera')}</Button>
              <Button active={showEnv} icon={<Globe />} onClick={() => setShowEnv((v) => !v)}>{t('ฉากเกมจริง', 'Game Environment')}</Button>
              <Button active={bloom} title={t('Bloom (HDR VFX)', 'Bloom (HDR VFX)')} icon={<Sparkles />} onClick={() => setBloom((b) => !b)}>{t('Bloom', 'Bloom')}</Button>
              <Button active={focusBlur} icon={<Aperture />} title={t('เบลอระยะตามเลนส์กล้องเกม (มีผลกับวิดีโอที่ export ด้วย)', "The game camera's depth of field (also in the exported video)")}
                onClick={() => { focusBlurRef.current = !focusBlurRef.current; setFocusBlur(focusBlurRef.current); evalDirty.current = true }}>{t('เบลอระยะ', 'Focus blur')}</Button>
              <div className="flex items-center rounded border border-white/[.12] bg-neutral-900/80 p-0.5 text-[11px]">
                <button type="button" onClick={() => setPreviewMode('preview')} className={`rounded px-2 py-0.5 ${previewMode === 'preview' ? 'bg-sky-500/25 text-sky-200 font-medium' : 'text-neutral-400 hover:text-neutral-200'}`}>{t('พรีวิว', 'Preview')}</button>
                <button type="button" onClick={() => setPreviewMode('unreal')} title={t('ทดลอง: เรนเดอร์ผ่าน Unreal Engine 5.4 ยังไม่ครบเท่าตัวพรีวิว', 'Experimental: rendering through Unreal Engine 5.4 is not yet as complete as the preview')} className={`rounded px-2 py-0.5 ${previewMode === 'unreal' ? 'bg-amber-500/25 text-amber-200 font-medium' : 'text-neutral-400 hover:text-neutral-200'}`}>UE 5.4 <span className="text-[9px] uppercase tracking-wide text-amber-300/80">{t('ทดลอง', 'Experimental')}</span></button>
              </div>
              {previewMode === 'unreal' && (
                <>
                  <Button disabled={ueBusy} onClick={() => void runUe54(false)}>{ueBusy ? t('กำลังทำงาน...', 'Working...') : t('เรนเดอร์เฟรม UE 5.4', 'Render UE 5.4')}</Button>
                  <Button variant="primary" disabled={ueBusy} onClick={() => void runUe54(true)}>{t('เปิดฉากใน UE 5.4', 'Open in UE 5.4')}</Button>
                  {ueStatus && <span className="max-w-64 truncate text-[11px] text-emerald-300" title={ueStatus}>{ueStatus}</span>}
                  {ueError && <span className="max-w-72 truncate text-[11px] text-rose-300" title={ueError}>{ueError}</span>}
                </>
              )}
              <Button active={wide} title={t('ขยายภาพ (X)', 'Large picture (X)')} icon={wide ? <Minimize2 /> : <Maximize2 />} onClick={() => setWide(!wide)}>{wide ? t('ย่อภาพ', 'Smaller') : t('ขยายภาพ', 'Larger')}</Button>
              {sheet && sheet.cues.length > 0 && (
                <>
                  <Select aria-label={t('ภาษาเสียงพูด', 'Voice language')} value={sheet.voice} onChange={(e) => { localStorage.setItem(voiceKey, e.target.value); setVoice(e.target.value) }}>
                    {sheet.voices.map((v) => <option key={v} value={v}>{v}</option>)}
                  </Select>
                  <SoundKinds audio={audio.current} sheet={sheet} refresh={refresh} />
                  <Button active={!!audio.current && audio.current.volume > 0} title={t('เปิด/ปิดเสียง', 'Sound on/off')} icon={audio.current && audio.current.volume > 0 ? <Volume2 /> : <VolumeX />}
                    onClick={() => { const a = audio.current; if (a) { a.resume(); a.volume = a.volume > 0 ? 0 : 1 } refresh() }} />
                </>
              )}
              {viewport.current && (
                <ExportVideo
                  path={path}
                  viewport={viewport.current}
                  player={player}
                  clock={c}
                  audio={audio.current}
                  busy={setRecording}
                  apply={(time) => applyTimeRef.current?.(time)}
                  previewMode={previewMode}
                  onUeVideo={(_vid, img) => { if (img) setUeImage({ path: img, ts: Date.now() }) }}
                />
              )}
              {wide && <input ref={wideRangeRef} type="range" aria-label={t('เวลา', 'Time')} className="min-w-40 flex-1" min={root.sequence.start} max={root.sequence.end} step={0.001} defaultValue={c.time} onPointerDown={remember} onChange={(e) => seek(+e.target.value)} />}
              {c.gameCamera && !player.camera && <span className="text-amber-300">{t('ช่วงนี้ไม่มีกล้องเกม', 'No game camera here')}</span>}
              {player.runtimeAnchor && (
                <span className="text-amber-300" title={player.runtimeAnchor.path}>
                  {t(`ตำแหน่งนี้เกมกำหนดตอนรัน (${player.runtimeAnchor.anchor})`, `Position set by game at run time (${player.runtimeAnchor.anchor})`)}
                </span>
              )}
            </div>
            {!wide && <Lanes key={path} player={player} clock={c} listeners={clockListeners.current} onDirty={() => { evalDirty.current = true }} seek={seek} remember={remember} refresh={refresh} extra={extraLanes} audio={audio.current} />}
          </>
        )}
      </div>
      {player && !wide && (
        <Panel className="w-68 shrink-0">
          <TimelineEnvPanel
            envInfo={envInfo}
            showEnv={showEnv}
            onToggleEnv={setShowEnv}
            manualMapPath={manualMapPath}
            onManualMap={chooseMap}
            layers={envLayers}
            onLayerChange={setEnvLayers}
            envStats={envStats}
            vfxFilter={vfxFilter}
            onVfxFilter={(next) => {
              setVfxFilter(next)
              player.vfxFilter = next
              evalDirty.current = true
            }}
            vfxSystems={player.activeVfx()}
          />
          <TimelineEnvReason envInfo={envInfo} manualMapPath={manualMapPath} onAuto={() => chooseMap(envInfo?.primaryMapPath ?? '')} />
          <SoundSummary sheet={sheet} error={soundError} />
          <span className="font-semibold">{t('ไฟล์ที่ขาด', 'Missing files')} <Count value={player.missing.length} /></span>
          <div className="min-h-0 flex-1 overflow-y-auto">
            {!player.missing.length && <Note>{t('ไม่มีไฟล์ขาด', 'Nothing is missing')}</Note>}
            <ActorsNotInMap items={player.missing.filter((m) => m.reason === 'actorNotInMap')} />
            {player.missing.filter((m) => m.reason !== 'actorNotInMap').map((m) => {
              const knownOnly = m.reason === 'knownPathOnly' || m.status === 'KNOWN_PATH_ONLY'
              const locked = m.reason === 'locked' || m.status === 'KEY_MISSING' || m.status === 'INDEX_LOCKED'
              const label = knownOnly ? t('รู้ชื่อ (ยังไม่อ่านเนื้อหา)', 'Known path only')
                : locked ? t('ล็อก / ขาดคีย์', 'Locked / Key missing')
                  : m.reason === 'notFound' || m.status === 'FILE_MISSING' ? t('ไม่พบไฟล์', 'File missing')
                    : m.reason
              return (
                <div key={m.path} className="mb-1 rounded-lg bg-well p-2" title={m.detail || m.path}>
                  <div className="flex flex-wrap items-center gap-1">
                    <Badge tone={locked ? 'red' : knownOnly ? 'blue' : 'amber'}>{label}</Badge>
                    {m.container && <Badge>{m.container}</Badge>}
                  </div>
                  <div className="mt-1 break-all text-neutral-300">{baseName(m.path)}</div>
                  {m.detail && <div className="mt-0.5 text-[10px] text-neutral-500">{m.detail}</div>}
                </div>
              )
            })}
          </div>
          <p className="text-[11px] text-neutral-500">{t('แทร็กสีเทาแสดงเวลาอย่างเดียว ยังไม่เล่น · เส้นประคือเสียงที่อยู่ในแพ็กที่ล็อก', 'Grey tracks show their time only; they do not play · Dashed bars are sounds in locked packs')}</p>
        </Panel>
      )}
    </div>
  )
}

function SoundSummary({ sheet, error }: { sheet: CueSheet | null; error: string }) {
  const { t } = useLang()
  if (error) return <div className="rounded-lg bg-well p-2 text-[11px] text-rose-300">{t('เสียง', 'Sound')}: {error}</div>
  if (!sheet) return <div className="text-[11px] text-neutral-500">{t('กำลังหาเสียง…', 'Looking for sound…')}</div>
  const locked = sheet.cues.filter((c) => !c.readable).length
  return (
    <div className="flex flex-col gap-1 rounded-lg bg-well p-2 text-[11px] text-neutral-400">
      <span className="font-semibold text-neutral-200">{t('เสียง', 'Sound')} <Count value={sheet.cues.length} /></span>
      {sheet.scenario ? <span title={sheet.candidates.join(', ')}>{t('บทพูด', 'Dialogue')} {sheet.scenario}</span>
        : <span>{t('ไม่พบบทพูดที่ผูกกับไทม์ไลน์นี้ เสียงผูกกับไฟล์หลักของฉาก (ชื่อลงท้าย MAINSEQ) ลองเปิดไฟล์นั้นแทน', 'No dialogue is tied to this timeline. Sound is tied to the main file of a cutscene (ending in MAINSEQ); open that one')}</span>}
      {locked > 0 && <span className="text-amber-300">{locked} {t('ไฟล์อยู่ในแพ็กที่ล็อก', 'files are in locked packs')}</span>}
      {sheet.cues.length > 0 && !sheet.cues.some((c) => c.text) && <span>{t('คำบรรยายของบทพูดอยู่ในไฟล์ที่ล็อก จึงไม่มีตัวหนังสือ', 'The dialogue subtitles are in locked files, so no text is shown')}</span>}
    </div>
  )
}

/** The line being spoken, when the game's subtitle text can be read. */
function Subtitle({ audio, clock, listeners }: { audio: CuePlayer | null; clock: { time: number }; listeners: Set<() => void> }) {
  const [text, setText] = useState('')
  useEffect(() => {
    const sync = () => {
      const next = audio?.active(clock.time).find((c) => c.kind === 'voice' && c.text)?.text ?? ''
      setText((prev) => (prev === next ? prev : next))
    }
    sync()
    listeners.add(sync)
    return () => { listeners.delete(sync) }
  }, [audio, clock, listeners])
  if (!text) return null
  return <div className="pointer-events-none absolute inset-x-0 bottom-6 flex justify-center px-8"><span className="rounded-lg bg-black/70 px-3 py-1.5 text-center text-sm text-white">{text}</span></div>
}

const SequenceList = memo(function SequenceList({ path }: { path: string }) {
  const { t } = useLang()
  const [text, setText] = useState('')
  const [group, setGroup] = useState(() => localStorage.getItem('deducer.timelineGroup') ?? '')
  const [role, setRole] = useState(() => localStorage.getItem('deducer.timelineRole') ?? 'scene')
  const [sound, setSound] = useState('')
  const [info, setInfo] = useState<Omit<TimelinePage, 'items' | 'total'> | null>(null)
  // Flips once when the background work is done; only then is the list loaded again.
  const [ready, setReady] = useState(false)
  const q = useDebounced(text)
  const data = usePaged<TimelineItem>(async (offset, limit, signal) => {
    const page = await get<TimelinePage>('timelines', { q, group, role, sound, offset, limit }, signal)
    if (offset === 0) setInfo(page)
    return page
  }, [q, group, role, sound, ready], 200, true)
  // Parts and sound are worked out in the background. Ask with a one-row page, so the list stays put (and does not
  // flash) while waiting.
  useEffect(() => {
    if (!info || info.ready) return
    const timer = setInterval(() => {
      get<TimelinePage>('timelines', { limit: 1 }).then((p) => { if (p.ready) setReady(true) }).catch(() => {})
    }, 3000)
    return () => clearInterval(timer)
  }, [info?.ready])
  const keep = (key: string, set: (v: string) => void) => (v: string) => { localStorage.setItem(key, v); set(v) }
  const groups = info?.groups ?? []
  return (
    <Panel className="w-72 shrink-0">
      <SearchBox value={text} onChange={setText} placeholder={t('ค้นหาไทม์ไลน์', 'Search timelines')} />
      <div className="grid grid-cols-2 gap-1">
        <Select aria-label={t('หมวด', 'Group')} className="col-span-2" value={group} onChange={(e) => keep('deducer.timelineGroup', setGroup)(e.target.value)}>
          <option value="">{t('ทุกหมวด', 'All groups')}</option>
          {groups.map((g) => <option key={g.name} value={g.name}>{groupName(g.name, t)} ({role === 'scene' ? g.scenes : g.all})</option>)}
        </Select>
        <Select aria-label={t('ชนิด', 'Kind')} value={role} onChange={(e) => keep('deducer.timelineRole', setRole)(e.target.value)}>
          <option value="scene">{t('ฉากที่เกมเล่น', 'Game scenes')}</option>
          <option value="part">{t('ชิ้นส่วนของฉาก', 'Scene parts')}</option>
          <option value="other">{t('ไฟล์ทำงานอื่น', 'Other files')}</option>
          <option value="">{t('ทั้งหมด', 'Everything')}</option>
        </Select>
        <Select aria-label={t('เสียง', 'Sound')} value={sound} onChange={(e) => setSound(e.target.value)}>
          <option value="">{t('เสียงอะไรก็ได้', 'Any sound')}</option>
          <option value="voice">{t('มีเสียงพูด', 'Has voice')}</option>
          <option value="music">{t('มีเพลง', 'Has music')}</option>
          <option value="sound">{t('มีเสียงประกอบ', 'Has effects')}</option>
          <option value="none">{t('ไม่มีเสียง', 'No sound')}</option>
        </Select>
      </div>
      {info && !info.ready && <span className="flex items-center gap-1.5 px-1 text-[11px] text-neutral-500"><Loader2 className="size-3 animate-spin" />{t('กำลังหาชิ้นส่วนและเสียงของแต่ละฉาก…', 'Finding each scene’s parts and sound…')}</span>}
      <PagedList data={data} empty={t('ไม่พบไทม์ไลน์', 'No timelines')} render={(s) => (
        <ListRow active={s.path === path} title={s.path} onClick={() => go('timeline', { path: s.path })}>
          <span className="min-w-0 flex-1 truncate">{shortName(s.name ?? stem(s.path))}</span>
          {s.hero && <Badge title={t('ฉบับฮีโร่ (_H)', 'Hero version (_H)')}>H</Badge>}
          <SoundBadges sound={s.sound} role={s.role} ready={!!info?.ready} />
        </ListRow>
      )} />
      <span className="flex justify-between px-1 text-[11px] text-neutral-500">
        <Count value={data.total} />
        {!!info?.lockedScenes && <span title={t('ฉากที่เกมเล่นแต่ไฟล์อยู่ในแพ็กที่ล็อก จึงไม่อยู่ในรายการ', 'Scenes the game plays whose files are locked, so they are not listed')}>{t(`ล็อก ${info.lockedScenes} ฉาก`, `${info.lockedScenes} scenes locked`)}</span>}
      </span>
    </Panel>
  )
})

/** The chapter is in the group and the hero mark is a badge, so story scenes read as `A001 S001 · Cut004`. */
const shortName = (name: string) => name.replace(/^Chapter[^_]+_/i, '').replace(/(_H)?_MAINSEQ$/i, '').replace(/^Act(\d+)_Sec(\d+)_/i, 'A$1 S$2 · ')

function SoundBadges({ sound, role, ready }: { sound?: TimelineSound | null; role: string; ready: boolean }) {
  const { t } = useLang()
  if (role !== 'scene') return null
  if (!sound) return ready ? <Badge title={t('อ่านเสียงของฉากนี้ไม่ได้', 'Could not read this scene’s sound')}>?</Badge> : null
  const playable = (n: number) => n > 0
  return (
    <>
      {playable(sound.voice) && <Badge tone="red" title={t(`เสียงพูด ${sound.voice}`, `${sound.voice} voice lines`)}><Mic className="size-3" /></Badge>}
      {playable(sound.music) && <Badge tone="blue" title={t('เพลง', 'Music')}><Music className="size-3" /></Badge>}
      {playable(sound.sound) && <Badge tone="green" title={t(`เสียงประกอบ ${sound.sound}`, `${sound.sound} effects`)}><AudioLines className="size-3" /></Badge>}
      {sound.locked > 0 && <Badge tone="amber" title={t(`${sound.locked} เสียงอยู่ในแพ็กที่ล็อก`, `${sound.locked} sounds are locked`)}><Lock className="inline size-3 mr-0.5" />{sound.locked}</Badge>}
    </>
  )
}

/** Folder words the game uses, said in the app's language; others are shown as they are. */
function groupName(name: string, t: (th: string, en: string) => string) {
  const chapter = /^Chapter(\w+)$/i.exec(name)
  if (chapter) return t(`เนื้อเรื่อง บท ${chapter[1]}`, `Story, chapter ${chapter[1]}`)
  const known: Record<string, [string, string]> = {
    characterShow: ['โชว์ตัวละคร', 'Character show'], ultimate: ['ท่าไม้ตาย', 'Ultimate'], characterCreation: ['สร้างตัวละคร', 'Character creation'],
    team: ['ทีม', 'Team'], plot: ['เนื้อเรื่องอื่น', 'Other story'], battleRepeatShow: ['ฉากต่อสู้', 'Battle show'],
  }
  const hit = known[name.charAt(0).toLowerCase() + name.slice(1)]
  return hit ? t(hit[0], hit[1]) : name
}

const labelWidth = 190, rowHeight = 24

function Lanes({ player, clock, listeners, onDirty, seek, remember, refresh, extra, audio }: {
  player: SequencePlayer; clock: { time: number }; listeners: Set<() => void>; onDirty: () => void
  seek: (time: number) => void; remember: () => void; refresh: () => void; extra: Lane[]; audio: CuePlayer | null
}) {
  const { t } = useLang()
  const { start, end } = player.root.sequence, length = Math.max(0.1, end - start)
  const [base] = useState(() => makeLanes(player.root))
  const extraKey = extra.map((l) => `${l.key}:${l.label}:${l.bars.length}`).join('|')
  const lanes = useMemo(() => [...extra, ...base], [extraKey, base])
  const [zoom, setZoom] = useState(() => Math.max(1, Math.min(200, 800 / length)))
  const scroller = useRef<HTMLDivElement>(null)
  const playheadRef = useRef<HTMLDivElement>(null)
  const sliderRef = useRef<HTMLDivElement>(null)
  const rows = useVirtualizer({ count: lanes.length, getScrollElement: () => scroller.current, estimateSize: () => rowHeight, overscan: 10 })
  const zoomBy = (factor: number, anchor: number) => setZoom((z) => {
    const next = Math.max(0.5, Math.min(1000, z * factor)), el = scroller.current
    if (el) requestAnimationFrame(() => { el.scrollLeft += anchor * (next / z - 1) })
    return next
  })
  useEffect(() => {
    const el = scroller.current!
    const wheel = (e: WheelEvent) => {
      if (!e.ctrlKey) return
      e.preventDefault()
      zoomBy(Math.exp(-e.deltaY / 300), e.clientX - el.getBoundingClientRect().left - labelWidth + el.scrollLeft)
    }
    el.addEventListener('wheel', wheel, { passive: false })
    return () => el.removeEventListener('wheel', wheel)
  }, [])
  const scrub = (e: PointerEvent<HTMLDivElement>) => {
    if (!e.buttons) return
    e.currentTarget.setPointerCapture(e.pointerId)
    seek(start + (e.clientX - e.currentTarget.getBoundingClientRect().left) / zoom)
  }
  const width = length * zoom
  const step = [0.05, 0.1, 0.25, 0.5, 1, 2, 5, 10, 30, 60, 300].find((s) => s * zoom >= 60) ?? 600
  useEffect(() => {
    const sync = () => {
      const x = (clock.time - start) * zoom
      if (playheadRef.current) playheadRef.current.style.left = `${labelWidth + x}px`
      if (sliderRef.current) sliderRef.current.setAttribute('aria-valuenow', String(clock.time))
    }
    sync()
    listeners.add(sync)
    return () => { listeners.delete(sync) }
  }, [clock, listeners, start, zoom])
  const toggle = (id: string) => {
    remember()
    if (!player.hidden.delete(id)) player.hidden.add(id)
    onDirty()
    refresh()
  }
  return (
    <div className="flex min-h-0 flex-[2] flex-col gap-1">
      <label className="flex items-center gap-2 text-neutral-500">{t('ซูม', 'Zoom')} <input type="range" className="w-40" min={-0.7} max={3} step={0.01} value={Math.log10(zoom)} onChange={(e) => setZoom(10 ** +e.target.value)} /> Ctrl + {t('ล้อเมาส์', 'wheel')}</label>
      <div ref={scroller} className="relative min-h-0 flex-1 overflow-auto rounded-xl bg-well select-none">
        <div className="relative" style={{ width: labelWidth + width + 40, height: rows.getTotalSize() + 24 }}>
          <div className="sticky top-0 z-20 flex h-6 bg-[#1f1f23]">
            <div className="sticky left-0 z-10 shrink-0 bg-[#1f1f23]" style={{ width: labelWidth }} />
            <div ref={sliderRef} role="slider" aria-label={t('เวลา', 'Time')} aria-valuenow={clock.time} aria-valuemin={start} aria-valuemax={end} tabIndex={0} className="relative cursor-ew-resize touch-none" style={{ width }} onPointerDown={(e) => { remember(); scrub(e) }} onPointerMove={scrub}
              onKeyDown={(e) => { const d = { ArrowLeft: -1, ArrowRight: 1 }[e.key]; if (d) { e.preventDefault(); seek(clock.time + d / (player.root.sequence.fps || 30)) } }}>
              {Array.from({ length: Math.min(2000, Math.floor(length / step) + 1) }, (_, i) => (
                <span key={i} className="absolute top-0 h-full border-l border-white/10 pl-1 font-mono text-[10px] leading-6 text-neutral-500" style={{ left: i * step * zoom }}>{+(start + i * step).toFixed(2)}</span>
              ))}
            </div>
          </div>
          <div ref={playheadRef} className="pointer-events-none absolute top-0 bottom-0 z-[15] w-px bg-rose-400" style={{ left: labelWidth + (clock.time - start) * zoom }} />
          {rows.getVirtualItems().map((row) => {
            const lane = lanes[row.index], hidden = (!!lane.binding && player.hidden.has(lane.binding)) || (!!lane.sound && !!audio?.muted.has(lane.sound))
            return (
              <div key={lane.key} className="absolute left-0 flex w-full border-b border-white/[.03]" style={{ top: row.start + 24, height: rowHeight }}>
                <div className="sticky left-0 z-10 flex shrink-0 items-center gap-1 bg-chrome pr-1" style={{ width: labelWidth, paddingLeft: 8 + lane.depth * 12 }} title={lane.label}>
                  <span className={cn('min-w-0 flex-1 truncate text-[11px]', played.has(lane.type) ? 'text-neutral-300' : 'text-neutral-600')}>{lane.label}</span>
                  {lane.sound && <button type="button" aria-label={hidden ? t('เปิดเสียง', 'Unmute') : t('ปิดเสียง', 'Mute')} className="text-neutral-500 hover:text-white" onClick={() => { audio?.resume(); audio?.setMuted(lane.sound!, !audio.muted.has(lane.sound!)); refresh() }}>{hidden ? <VolumeX className="size-3.5" /> : <Volume2 className="size-3.5" />}</button>}
                  {lane.binding && <button type="button" aria-label={hidden ? t('แสดง', 'Show') : t('ซ่อน', 'Hide')} className="text-neutral-500 hover:text-white" onClick={() => toggle(lane.binding!)}>{hidden ? <EyeOff className="size-3.5" /> : <Eye className="size-3.5" />}</button>}
                </div>
                <div className="relative" style={{ width }}>
                  {lane.bars.map((b, i) => (
                    <div key={i} title={`${b.title || b.label || lane.label} (${b.start.toFixed(2)}–${b.end.toFixed(2)})`} className={cn('absolute top-0.5 bottom-0.5 truncate rounded px-1 text-[10px] leading-5', colors[lane.type] ?? 'bg-neutral-700/60 text-neutral-400', (hidden || b.dim) && 'opacity-30', b.dim && 'border border-dashed border-white/40')}
                      style={{ left: Math.max(0, b.start - start) * zoom, width: Math.max(2, (Math.min(b.end, end) - Math.max(b.start, start)) * zoom - 1) }}>{b.label}</div>
                  ))}
                </div>
              </div>
            )
          })}
        </div>
      </div>
    </div>
  )
}

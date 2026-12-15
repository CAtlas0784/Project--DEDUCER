import * as THREE from 'three'
import { GeometryCacheMesh } from './geocache'
import { get, getBinary, send, type Binding, type CharacterInfo, type Key, type NiagaraVfxSystemData, type Section, type Sequence } from '@/lib/api'
import { Character, loadModel, type ModelFile } from './character'
import type { MaterialInfo } from './binary'
import { parseClip, type Clip } from './clip'
import { buildMaterial, driveMaterial, resetDrivenMaterial, tickAnimatedMaterials } from './material'
import type { TextureStore } from './textures'
import type { EmitterRuntimeDiagnostics } from '@/ui/VfxDebugPanel'
import { NiagaraVfxGroup } from './vfx'
import { levelKey } from './world'

const asNumber = (v: number | boolean) => Number(v)

/**
 * Cubic keys use Catmull-Rom tangents. Unreal's own tangents and weights are not in the contract,
 * so curved motion is an approximation; the values at the keys are exact.
 */
export function sampleKeys(keys: Key[], time: number) {
  const last = keys.length - 1
  if (last < 0) return undefined
  if (time <= keys[0].t) return asNumber(keys[0].v)
  if (time >= keys[last].t) return asNumber(keys[last].v)
  let lo = 0, hi = last - 1
  while (lo < hi) {
    const mid = (lo + hi + 1) >> 1
    if (keys[mid].t <= time) lo = mid
    else hi = mid - 1
  }
  const i = lo
  const k = keys[i], n = keys[i + 1], h = n.t - k.t, f = (time - k.t) / h, mode = (k.interp ?? 'cubic').toLowerCase()
  const a = asNumber(k.v), b = asNumber(n.v)
  if (mode.startsWith('const')) return a
  if (mode.startsWith('lin')) return a + (b - a) * f
  const slope = (j: number) => {
    const p = keys[Math.max(0, j - 1)], q = keys[Math.min(last, j + 1)]
    return j === 0 || j === last ? 0 : (asNumber(q.v) - asNumber(p.v)) / (q.t - p.t)
  }
  const f2 = f * f, f3 = f2 * f
  return (2 * f3 - 3 * f2 + 1) * a + (f3 - 2 * f2 + f) * h * slope(i) + (3 * f2 - 2 * f3) * b + (f3 - f2) * h * slope(i + 1)
}

type Sampler = (time: number) => number | undefined

/**
 * When the sequence first shows a possessed actor with a "shown" visibility key; null when it never does. Moving an
 * actor without a visibility track proves nothing: in Cut020 clouds of an unloaded level are bound that way.
 */
function firstShown(actor: { visibility: Section[] }, toRoot: (t: number) => number | null = (t) => t): number | null {
  let first: number | null = null
  for (const s of actor.visibility) {
    for (const keys of Object.values(s.channels ?? {})) {
      const shownKeys = keys.length === 0 ? [{ t: s.start }] : keys.filter((k) => k.v === true || (typeof k.v === 'number' && k.v >= 0.5))
      for (const k of shownKeys) {
        const t = k.t >= s.end ? null : toRoot(Math.max(k.t, s.start))
        if (t !== null && (first === null || t < first)) first = t
      }
    }
  }
  return first
}

/** Channel names ignore case and separators: "Location.X", "translation_x" and "tx" are the same channel. */
function samplers(section: Section) {
  const result = new Map<string, Sampler>()
  for (const [name, keys] of Object.entries(section.channels ?? {})) {
    const key = name.toLowerCase().replace(/[^a-z0-9]/g, '').replace(/^(location|translation|position)/, 't')
      .replace(/^(rotation|rotator)/, 'r').replace(/^scale(3d)?/, 's').replace(/^quat(ernion)?/, 'q')
      .replace(/^r?roll$/, 'rx').replace(/^r?pitch$/, 'ry').replace(/^r?yaw$/, 'rz')
    result.set(key, (time) => sampleKeys(keys, time))
  }
  return result
}

const degrees = Math.PI / 180

/** Unreal FRotator (degrees) to a three.js quaternion. */
export function rotatorToQuaternion(roll: number, pitch: number, yaw: number, out = new THREE.Quaternion()) {
  const [p, y, r] = [pitch, yaw, roll].map((v) => ((v % 360) * degrees) / 2)
  const sp = Math.sin(p), cp = Math.cos(p), sy = Math.sin(y), cy = Math.cos(y), sr = Math.sin(r), cr = Math.cos(r)
  const x = cr * sp * sy - sr * cp * cy, qy = -cr * sp * cy - sr * cp * sy, z = cr * cp * sy - sr * sp * cy, w = cr * cp * cy + sr * sp * sy
  return out.set(-x, -z, -qy, w)
}

/**
 * Two dialects. Baked: tx ty tz (metres) with qx qy qz qw, already in three.js space. Raw: location in Unreal
 * centimetres, rotation in Unreal degrees (x roll, y pitch, z yaw) and Unreal-axis scale. qw tells them apart.
 */
function applyTransform(channels: Map<string, Sampler>, time: number, object: THREE.Object3D) {
  const read = (name: string, fallback: number) => channels.get(name)?.(time) ?? fallback
  const { position: p, quaternion: q, scale: s } = object
  if (channels.has('qw')) {
    p.set(read('tx', p.x), read('ty', p.y), read('tz', p.z))
    q.set(read('qx', 0), read('qy', 0), read('qz', 0), read('qw', 1)).normalize()
    s.set(read('sx', 1), read('sy', 1), read('sz', 1))
    return
  }
  p.set(read('tx', p.x * 100) / 100, read('tz', p.y * 100) / 100, read('ty', p.z * 100) / 100)
  if (channels.has('rx') || channels.has('ry') || channels.has('rz')) rotatorToQuaternion(read('rx', 0), read('ry', 0), read('rz', 0), q)
  s.set(read('sx', s.x), read('sz', s.y), read('sy', s.z))
}

// An Unreal camera looks along +X; a three.js camera looks along -Z.
const cameraTurn = new THREE.Quaternion().setFromAxisAngle(new THREE.Vector3(0, 1, 0), -Math.PI / 2)

type FloatSampler = { kind: 'fov' | 'focal' | 'other' | LensKey; sections: Section[] }
/** What a sequence keys on its shot's lights, exposure volume, post-process grade and main-light trigger, in the component's own units. */
export interface ShotKeys {
  intensity?: number
  color?: [number, number, number]
  bias?: number
  main?: number
  castShadows?: boolean
  useTemperature?: boolean
  mainUseTemperature?: boolean
  colorSaturation?: [number, number, number, number]
  colorContrast?: [number, number, number, number]
}
const lightKeys: Record<string, keyof ShotKeys | undefined> = {
  intensity: 'intensity',
  lightcolor: 'color',
  settingsautoexposurebias: 'bias',
  overridemainlightparamintensity: 'main',
  castshadows: 'castShadows',
  busetemperature: 'useTemperature',
  overridemainlightparambusetemperature: 'mainUseTemperature',
  settingscolorsaturation: 'colorSaturation',
  settingscolorcontrast: 'colorContrast',
}
/** The game camera's lens: focus distance (cm), f-stop, focal length and sensor width (mm), foreground blur cap (of view width). */
const lensKeys = { lensfocus: 'focus', lensaperture: 'fstop', lensfocal: 'focal_mm', lenssensor: 'sensor', lensmaxforeground: 'maxForeground' } as const
type LensKey = (typeof lensKeys)[keyof typeof lensKeys]
type Actor = {
  binding: Binding; object: THREE.Group; character: Character | null; charKey: string | null; camera: THREE.PerspectiveCamera | null
  vfxGroup: NiagaraVfxGroup | null; vfxPath: string | null; isCharacterEffect: boolean
  transform: Section[]; animation: Section[]; visibility: Section[]; attach: Section[]; vfx: Section[]; floats: FloatSampler[]
  /** 3D path sections (`MovieScene3DPathTrack`): the spline already baked to viewer-space `tx ty tz` (metres); they set the position only. */
  path: Section[]
  geo: GeometryCacheMesh | null; geocache: Section[]
  /** Niagara user parameters over time (a `Width` float track on the component), by parameter name. */
  niagaraParams: { name: string; sections: Section[] }[]
  /** The blueprint's `Status` over time, and the value last applied to the mesh. */
  states: Section[]; shownState?: number; owner?: Actor
  /** Material slots switched on or off by event keys (`ShowMaterialSection`): channels `slotN`, 1 shown, 0 hidden. */
  slots: Section[]
  /** Camera picture shape by property name (`SensorAspect`, `bConstrainAspectRatio`, ...); `constant` marks the component's own value. */
  aspect: { name: string; constant: boolean; sections: Section[] }[]
  keyed: { key: keyof ShotKeys; sections: Section[] }[]
  castShadow: Section[]
  /** Material parameter curves per mesh slot (`ComponentMaterialTrack`): channels `s:Name` and `v:Name:r|g|b|a`. */
  matParams: { slot: number; sections: Section[] }[]
  /** Material set per mesh slot over time (`PrimitiveMaterialTrack`): the `index` channel picks from the section's `paths`. */
  matSwaps: { slot: number; sections: Section[] }[]
  /** Mesh set over time (`ObjectPropertyTrack` SkeletalMesh/StaticMesh), same `index`/`paths` form; -1 is the binding's own mesh. */
  meshSwaps: Section[]
  /** Character pool key of the binding's own mesh, and of each swapped-in mesh by model file. */
  baseKey: string | null
  swapKeys: Map<string, string>
  emptyAnchor: boolean
  lastAnimEvalTime?: number
}
type ActorSpec = { actor: Actor; key: string; modelPath: string; assemble: boolean; interval: [number, number]; swap?: boolean }
type PoolEntry = { all: Character[]; free: Character[] }
export type Level = { sequence: Sequence; actors: Map<string, Actor>; cuts: Section[]; shots: { section: Section; level: Level | null }[]; group: THREE.Group; up: Level | null; lastTime: number }

/** An attach target is looked up in the sequence itself, then in the sequences above it: a shot's `MoveActor` attaches to the main sequence's anchor actor. */
/**
 * A binding ID (FMovieSceneObjectBindingID) can name a binding in a parent sequence (ResolveParentIndex) or in a
 * sibling shot sequence: an FXSEQ cuts to the camera of its shot's ANISEQ. Look up the parents first, then their
 * other shot sequences.
 */
function findActor(level: Level, id: string): Actor | undefined {
  for (let l: Level | null = level; l; l = l.up) { const a = l.actors.get(id); if (a) return a }
  for (let l: Level | null = level.up; l; l = l.up)
    for (const { level: child } of l.shots) { const a = child && child !== level ? child.actors.get(id) : undefined; if (a) return a }
  return undefined
}
export type Missing = { path: string; reason: string; status?: string | null; container?: string | null; detail?: string | null }

function createLimiter(limit: number, signal?: AbortSignal) {
  let active = 0
  const queue: (() => void)[] = []
  return async <T>(fn: () => Promise<T>): Promise<T> => {
    signal?.throwIfAborted()
    if (active >= limit) await new Promise<void>((r) => queue.push(r))
    active++
    try {
      signal?.throwIfAborted()
      return await fn()
    } finally {
      active--
      queue.shift()?.()
    }
  }
}

function maxOverlap(intervals: [number, number][]) {
  const events: { t: number; d: number }[] = []
  for (const [s, e] of intervals) {
    if (!(e > s)) continue
    events.push({ t: s, d: 1 }, { t: e, d: -1 })
  }
  if (!events.length) return 1
  // Process endings before starts at identical boundary timestamps so back-to-back shots share cleanly.
  events.sort((x, y) => (x.t < y.t ? -1 : x.t > y.t ? 1 : x.d - y.d))
  let current = 0, peak = 1
  for (const ev of events) {
    current += ev.d
    if (current > peak) peak = current
  }
  return peak
}

function at(sections: Section[], time: number) {
  for (let i = sections.length - 1; i >= 0; i--) {
    const s = sections[i]
    if (time >= s.start && time < s.end) return s
  }
  return undefined
}
function lastEnded(sections: Section[], time: number) {
  for (let i = sections.length - 1; i >= 0; i--) if (time >= sections[i].end) return sections[i]
  return undefined
}
const innerTime = (s: Section, time: number) => (time - s.start) * (s.playRate || 1) + (s.startOffset ?? 0)

/** Loads a sequence with its shots, models and clips, and poses everything for a given time. */
export class SequencePlayer {
  readonly group = new THREE.Group()
  root!: Level
  missing: Missing[] = []
  /** The game camera at the last evaluated time. */
  camera: THREE.PerspectiveCamera | null = null
  hidden = new Set<string>()
  /** Actors placed in levels the environment did not load: the game cannot bind them, so they are not drawn. */
  levelHidden = new Set<string>()
  /** Levels (`levelKey`) the story graph has unloaded at the current time: their possessed actors are not drawn. */
  storyHiddenLevels: ReadonlySet<string> = new Set<string>()
  /** Level visibility sections of every (sub)sequence, in root time: sublevels shown or hidden while each runs. */
  readonly levelVisibility: { start: number; end: number; levels: string[]; shown: boolean }[] = []
  /** Fade sections in root time; `a`, `b` map root time back to the section's own (`local = (t - b) / a`). */
  readonly fades: { start: number; end: number; keys: Key[]; color: [number, number, number]; a: number; b: number }[] = []
  /** Slomo playback speed multipliers in root time. */
  readonly slomos: { start: number; end: number; keys: Key[]; a: number; b: number }[] = []
  /** After each evaluate: `level|actor` → shown, for possessed map actors the player draws no model for. */
  readonly mapActorShown = new Map<string, boolean>()
  /**
   * After each evaluate: `level|actor` of map actors an active shot is driving with its own model. Only then does the
   * player's copy stand in for the level's; outside those shots the actor stays where the level placed it.
   */
  readonly possessedNow = new Set<string>()
  /** After each evaluate: `level|actor` → object for actors placed in the active shot's own levels (its LGTMap
   *  lights among them), or null while the shot hides them. */
  readonly shotActors = new Map<string, THREE.Object3D | null>()
  /** Keyed light values now, by `level|actor` of the shot's light level. */
  readonly shotKeys = new Map<string, ShotKeys>()
  /** Keyed post-process colour grade overrides active at the last evaluated time. */
  readonly shotGrade: Record<string, number[]> = {}
  /** Non-null when the evaluated camera (or shot actors) attaches to a keyless spawnable anchor whose position the game sets at run time. */
  runtimeAnchor: { anchor: string; path: string } | null = null
  private cameraActor: { actor: Actor; level: Level; time: number } | null = null
  private fallbackAnchor: { anchor: string; path: string } | null = null
  cullingEnabled = true
  cullStats = { charsDrawn: 0, charsCulled: 0, charsAnimLodSkipped: 0, vfxDrawn: 0, vfxCulled: 0, geoDrawn: 0, geoCulled: 0 }
  private readonly evalFrustum = new THREE.Frustum()
  private readonly evalInvMat = new THREE.Matrix4()
  private readonly evalProjMat = new THREE.Matrix4()
  private readonly evalCamScratch = new THREE.PerspectiveCamera()
  private readonly evalCamPos = new THREE.Vector3()
  private readonly evalSphere = new THREE.Sphere()
  private readonly evalPos = new THREE.Vector3()
  private hasEvalFrustum = false

  /**
   * Every possessed actor placed in a level, with whether the sequence draws a model for it and the first time it
   * shows it, or null when it never does (Cut014 possesses 169 AmbientLight02 lights only to keep them hidden).
   */
  placedActors(): { id: string; level: string; actor: string; drawn: boolean; firstShown: number | null }[] {
    const out: { id: string; level: string; actor: string; drawn: boolean; firstShown: number | null }[] = []
    // `toRoot` turns a level's own time into the root sequence's, or null when that moment never plays.
    const walk = (lv: Level | null | undefined, toRoot: (t: number) => number | null) => {
      if (!lv) return
      for (const a of lv.actors.values()) {
        const b = a.binding
        if (b.level && b.actor) out.push({ id: b.id, level: b.level, actor: b.actor, drawn: !!b.model && !b.missing, firstShown: firstShown(a, toRoot) })
      }
      for (const { section, level: child } of lv.shots) {
        if (!child) continue
        // The inverse of evaluateLevel's child time; a key before the shot's range holds from its start.
        walk(child, (t) => {
          const parent = section.start + (t - child.sequence.start - (section.startOffset ?? 0)) / (section.playRate || 1)
          return parent >= section.end ? null : toRoot(Math.max(parent, section.start))
        })
      }
    }
    walk(this.root, (t) => t)
    return out
  }
  private channels = new WeakMap<Section, Map<string, Sampler>>()
  private firstChannel = new WeakMap<Section, { key: string; sample: Sampler } | null>()
  private clips = new Map<string, Promise<Clip | null>>()
  private ready = new Map<string, Clip>()
  /** Props repeat in every shot, so each model file is read once while loading. */
  private files = new Map<string, Promise<ModelFile>>()
  private characterInfos = new Map<string, Promise<CharacterInfo>>()
  private charPool = new Map<string, PoolEntry>()
  private attachedLevels = new WeakSet<Level>()
  private showingPreviewPool = false
  private vfxLoading = new WeakSet<Actor>()
  private textures: TextureStore
  private signal: AbortSignal

  constructor(textures: TextureStore, signal: AbortSignal) {
    this.textures = textures
    this.signal = signal
  }

  async load(sequence: Sequence, progress: (done: number, total: number) => void) {
    let done = 0, total = 0
    const tick = () => progress(++done, Math.max(total, 1))
    const seqRun = createLimiter(6, this.signal)
    const assetRun = createLimiter(6, this.signal)
    const specs: ActorSpec[] = []
    const clipPaths = new Set<string>()
    const shotJobs: Promise<void>[] = []

    const walk = (seq: Sequence, parent: THREE.Group, up: Level | null, open: Set<string>, range: [number, number], scaleA: number, offsetB: number): Level => {
      for (const m of seq.missing ?? []) this.miss(m.path, m.reason, m.status, m.container, m.detail)
      const level: Level = { sequence: seq, actors: new Map(), cuts: [], shots: [], group: new THREE.Group(), up, lastTime: seq.start }
      parent.add(level.group)
      const authoredEmptySpawnables = new Set<string>()
      const nonOriginLevelTx = new Set<string>()
      for (const t of seq.tracks) {
        if (!t.binding) continue
        if (t.rawType === 'MovieScene3DTransformTrack') {
          if (t.sections.every((s) => !s.channels || Object.keys(s.channels).length === 0)) authoredEmptySpawnables.add(t.binding)
          else { authoredEmptySpawnables.delete(t.binding); nonOriginLevelTx.add(t.binding) }
        } else if (t.rawType === 'LevelTransform') {
          const moved = t.sections.some((s) => ['tx', 'ty', 'tz'].some((k) => s.channels?.[k]?.some((key) => Math.abs(Number(key.v)) > 1e-4)))
          if (moved) nonOriginLevelTx.add(t.binding)
        }
      }
      for (const binding of seq.bindings) {
        const actor: Actor = {
          binding,
          object: new THREE.Group(),
          character: null,
          charKey: null,
          camera: null,
          vfxGroup: null,
          vfxPath: binding.kind === 'vfx' ? (binding.model ?? null) : null,
          isCharacterEffect: !!binding.parent || (binding.model?.toLowerCase().includes('/char/') ?? false),
          transform: [],
          animation: [],
          visibility: [],
          attach: [],
          vfx: [],
          floats: [],
          geo: null,
          geocache: [],
          niagaraParams: [],
          states: [],
          slots: [],
          aspect: [],
          keyed: [],
          castShadow: [],
          path: [],
          matParams: [],
          matSwaps: [],
          meshSwaps: [],
          baseKey: null,
          swapKeys: new Map(),
          emptyAnchor: binding.kind === 'spawnable' && authoredEmptySpawnables.has(binding.id) && !nonOriginLevelTx.has(binding.id),
        }
        level.actors.set(binding.id, actor)
        level.group.add(actor.object)
        if (binding.kind === 'camera') {
          // Near 0.1 m is Unreal's own default clip plane (10 cm): a 24-bit depth step grows with distance² / near, so
          // 0.02 gave 27 cm steps at 300 m (z-fighting of coplanar surfaces) and 0.1 gives 5 cm.
          actor.camera = new THREE.PerspectiveCamera(40, 16 / 9, 0.1, 5000)
          actor.camera.quaternion.copy(cameraTurn)
          actor.object.add(actor.camera)
        } else if (binding.kind === 'vfx' || binding.kind === 'geocache') {
          // Loaded in the asset pass below
        } else if (binding.model && !binding.model.toLowerCase().endsWith('.umap')) {
          const assemble = binding.assemble !== false
          const mats = binding.materials?.some(Boolean) ? `|${binding.materials.join(',')}` : ''
          specs.push({ actor, key: `${assemble ? 'a' : 'r'}:${binding.model}${mats}`, modelPath: binding.model, assemble, interval: range })
        } else if (binding.missing) {
          const what = typeof binding.missing === 'string' ? binding.missing : binding.name
          // "Map:PersistentLevel.Actor" = the map loaded but holds no actor by that name (often stripped at cook);
          // a bare package name = the map itself could not be found.
          this.miss(what, what.includes(':') ? 'actorNotInMap' : 'notFound')
        }
      }
      for (const t of seq.tracks) {
        const actor = t.binding ? level.actors.get(t.binding) : undefined
        if (t.type === 'cameraCut') level.cuts.push(...t.sections)
        else if (t.type === 'levelVisibility') {
          for (const s of t.sections) {
            const start = Math.max(range[0], scaleA * s.start + offsetB), end = Math.min(range[1], scaleA * s.end + offsetB)
            if (end > start && s.levels?.length) this.levelVisibility.push({ start, end, levels: s.levels.map(levelKey), shown: s.shown !== false })
          }
        } else if (t.type === 'fade') {
          for (const s of t.sections) {
            const start = Math.max(range[0], scaleA * s.start + offsetB), end = Math.min(range[1], scaleA * s.end + offsetB)
            const ch = s.channels
            if (end > start && ch?.value?.length) this.fades.push({ start, end, keys: ch.value, color: [Number(ch.r?.[0]?.v ?? 0), Number(ch.g?.[0]?.v ?? 0), Number(ch.b?.[0]?.v ?? 0)], a: scaleA, b: offsetB })
          }
        } else if (t.type === 'slomo') {
          for (const s of t.sections) {
            const start = Math.max(range[0], scaleA * s.start + offsetB), end = Math.min(range[1], scaleA * s.end + offsetB)
            const ch = s.channels
            if (end > start && ch?.value?.length) this.slomos.push({ start, end, keys: ch.value, a: scaleA, b: offsetB })
          }
        } else if (t.type === 'shot') {
          for (const section of t.sections) {
            const shot: Level['shots'][number] = { section, level: null }
            level.shots.push(shot)
            if (section.sequence && !open.has(section.sequence)) {
              const cs = Math.max(range[0], scaleA * section.start + offsetB)
              const ce = Math.min(range[1], scaleA * section.end + offsetB)
              const rate = section.playRate || 1
              total++
              shotJobs.push(seqRun(async () => {
                try {
                  const childSeq = await get<Sequence>('sequence', { path: section.sequence }, this.signal)
                  const childA = scaleA / rate
                  const childB = scaleA * (section.start - (childSeq.start + (section.startOffset ?? 0)) / rate) + offsetB
                  shot.level = walk(childSeq, level.group, level, new Set([...open, section.sequence!]), [cs, ce], childA, childB)
                } catch (error) {
                  if (!this.signal.aborted) this.miss(section.sequence!, error instanceof Error ? error.message : 'notFound')
                }
              }).finally(tick))
            }
          }
        } else if (actor && (t.type === 'transform' || t.type === 'animation' || t.type === 'visibility' || t.type === 'attach' || t.type === 'vfx' || t.type === 'geocache')) {
          actor[t.type].push(...t.sections)
          if (t.type === 'vfx' && !actor.vfxPath) {
            const firstVfx = t.sections.find((s) => s.vfx)?.vfx
            if (firstVfx) actor.vfxPath = firstVfx
          }
        }
        else if (actor && t.type === 'path') actor.path.push(...t.sections)
        else if (actor && t.type === 'state') actor.states.push(...t.sections)
        else if (actor && t.type === 'slots') actor.slots.push(...t.sections)
        else if (actor && t.type === 'aspect') actor.aspect.push({ name: t.name, constant: t.rawType === 'LevelCamera', sections: t.sections })
        else if (actor && t.type === 'niagara') actor.niagaraParams.push({ name: t.name, sections: t.sections })
        else if (actor && t.type === 'materialParam') actor.matParams.push({ slot: t.sections[0]?.slot ?? -1, sections: t.sections })
        else if (actor && t.type === 'materialSwap') actor.matSwaps.push({ slot: t.sections[0]?.slot ?? -1, sections: t.sections })
        else if (actor && t.type === 'objectSwap') actor.meshSwaps.push(...t.sections)
        else if (actor && t.type === 'shadow') {
          if (/castshadows$/i.test(t.name)) actor.keyed.push({ key: 'castShadows', sections: t.sections })
          else actor.castShadow.push(...t.sections)
        }
        else if (actor && t.type === 'lightBool') {
          const light = lightKeys[t.name.toLowerCase().replace(/[^a-z]/g, '')]
          if (light) actor.keyed.push({ key: light, sections: t.sections })
        }
        else if (actor && t.type === 'gradeVector') {
          const light = lightKeys[t.name.toLowerCase().replace(/[^a-z]/g, '')]
          if (light) actor.keyed.push({ key: light, sections: t.sections })
        }
        else if (actor && t.type === 'color') {
          if (/lightcolor$/i.test(t.name)) actor.keyed.push({ key: 'color', sections: t.sections })
        } else if (actor && t.type === 'float') {
          const name = t.name.toLowerCase().replace(/[^a-z]/g, '')
          const light = lightKeys[name]
          if (light) actor.keyed.push({ key: light, sections: t.sections })
          const kind: FloatSampler['kind'] = (lensKeys as Record<string, LensKey | undefined>)[name] ?? (name.includes('fieldofview') || name === 'fov' ? 'fov' : name.includes('focallength') ? 'focal' : 'other')
          if (kind !== 'other') actor.floats.push({ kind, sections: t.sections })
        }
        if (t.type === 'animation') for (const s of t.sections) if (s.anim) clipPaths.add(s.anim)
      }
      // A geometry cache's playback track may be on its component's binding; the actor draws it.
      for (const actor of level.actors.values()) {
        const parentActor = actor.geocache.length && actor.binding.parent ? level.actors.get(actor.binding.parent) : undefined
        if (parentActor?.binding.kind === 'geocache') parentActor.geocache.push(...actor.geocache)
      }
      // A component's states follow its actor's `Status` track.
      for (const actor of level.actors.values()) if (actor.binding.hidden && actor.binding.parent) actor.owner = level.actors.get(actor.binding.parent)
      // A light's keys are on its component's binding; the actor says which light it is.
      for (const actor of level.actors.values()) if (actor.keyed.length && actor.binding.parent) actor.owner ??= level.actors.get(actor.binding.parent)
      // Picture-shape keys sit on the CameraComponent binding; the camera actor holds the component's own values.
      for (const actor of level.actors.values()) {
        const up = actor.binding.parent ? level.actors.get(actor.binding.parent) : undefined
        if (up && up !== actor && actor.aspect.some((x) => !x.constant)) up.aspect.push(...actor.aspect.filter((x) => !x.constant))
      }
      // Deduplicate child NiagaraComponent* bindings that mirror their parent VFX actor
      for (const actor of level.actors.values()) {
        if (!actor.vfxPath || !actor.binding.parent) continue
        const parentActor = level.actors.get(actor.binding.parent)
        if (parentActor?.vfxPath && parentActor.vfxPath.toLowerCase() === actor.vfxPath.toLowerCase()) {
          if (actor.vfx.length) parentActor.vfx.push(...actor.vfx)
          // The component's parameter tracks drive the effect its actor plays.
          if (actor.niagaraParams.length) parentActor.niagaraParams.push(...actor.niagaraParams)
          if (!parentActor.visibility.length && actor.visibility.length) parentActor.visibility.push(...actor.visibility)
          if (!parentActor.attach.length && actor.attach.length) parentActor.attach.push(...actor.attach)
          actor.vfxPath = null
        }
      }
      return level
    }

    this.root = walk(sequence, this.group, null, new Set([sequence.path]), [-Infinity, Infinity], 1, 0)
    for (let i = 0; i < shotJobs.length; i++) await shotJobs[i]
    this.signal.throwIfAborted()

    // Meshes and materials that timeline tracks swap in: each mesh gets a pool of its own, each material is built once.
    const swapMaterials = new Set<string>()
    const everywhere: [number, number] = [-Infinity, Infinity]
    const scanSwaps = (lv: Level | null) => {
      if (!lv) return
      for (const a of lv.actors.values()) {
        for (const { sections } of a.matSwaps) for (const s of sections) for (const p of s.paths ?? []) swapMaterials.add(p)
        const assemble = a.binding.assemble !== false
        for (const s of a.meshSwaps) for (const p of s.paths ?? []) {
          if (p.toLowerCase().endsWith('.umap') || specs.some((x) => x.actor === a && x.modelPath === p && x.swap)) continue
          specs.push({ actor: a, key: `${assemble ? 'a' : 'r'}:${p}`, modelPath: p, assemble, interval: everywhere, swap: true })
        }
      }
      for (const sh of lv.shots) scanSwaps(sh.level)
    }
    scanSwaps(this.root)

    const byKey = new Map<string, ActorSpec[]>()
    for (const s of specs) {
      let list = byKey.get(s.key)
      if (!list) byKey.set(s.key, (list = []))
      list.push(s)
    }
    total += byKey.size + clipPaths.size
    progress(done, Math.max(total, 1))

    // Every effect is built before Play: a shot can be shorter than one effect takes to fetch and build
    // (Cut020's Shot028a lasts 0.76 s), and an effect still loading when its shot ends was never seen.
    const vfxActors: Actor[] = []
    const collect = (lv: Level | null) => {
      if (!lv) return
      for (const a of lv.actors.values()) if (a.vfxPath) vfxActors.push(a)
      for (const s of lv.shots) collect(s.level)
    }
    collect(this.root)
    total += vfxActors.length
    const geoActors: Actor[] = []
    const collectGeo = (lv: Level | null) => {
      if (!lv) return
      for (const a of lv.actors.values()) if (a.binding.kind === 'geocache' && a.binding.model) geoActors.push(a)
      for (const s of lv.shots) collectGeo(s.level)
    }
    collectGeo(this.root)
    total += geoActors.length

    const jobs: Promise<unknown>[] = []
    for (const actor of vfxActors) jobs.push(assetRun(async () => {
      if (actor.vfxGroup || this.vfxLoading.has(actor)) return
      this.vfxLoading.add(actor)
      try {
        const vfx = await NiagaraVfxGroup.load(actor.vfxPath!, this.textures, this.signal).catch(() => null)
        if (!vfx) return
        if (this.signal.aborted) { vfx.dispose(); return }
        vfx.group.visible = false
        actor.vfxGroup = vfx
        actor.isCharacterEffect ||= vfx.isCharacterEffect
      } finally {
        this.vfxLoading.delete(actor)
      }
    }).finally(tick))
    for (const actor of geoActors) jobs.push(assetRun(async () => {
      try {
        const geo = await GeometryCacheMesh.load(actor.binding.model!, await this.geometryMaterial(actor.binding.materials?.[0]), this.signal)
        if (this.signal.aborted) { geo.dispose(); return }
        actor.geo = geo
        actor.object.add(geo.mesh)
      } catch (error) {
        if (!this.signal.aborted) this.miss(actor.binding.model!, error instanceof Error ? error.message : 'notFound')
      }
    }).finally(tick))
    for (const path of clipPaths) jobs.push(assetRun(() => this.loadClip(path)).finally(tick))
    if (swapMaterials.size) {
      total++
      jobs.push(assetRun(() => this.loadSwapMaterials([...swapMaterials])).finally(tick))
    }
    for (const [key, group] of byKey) {
      const { modelPath, assemble } = group[0]
      const needed = maxOverlap(group.map((g) => g.interval))
      jobs.push(assetRun(async () => {
        const parts = assemble ? (await this.readCharacterInfo(modelPath)).parts : []
        const loadParts = parts.length ? parts : [{ path: modelPath, role: 'body' as const }]
        const pool: Character[] = []
        let fatal: unknown = null
        for (let k = 0; k < needed; k++) {
          this.signal.throwIfAborted()
          try {
            const character = new Character(this.textures)
            const errors = await character.load(loadParts, this.signal, this.readModel, false)
            if (k === 0) for (const e of errors) this.miss(e.path, e.error instanceof Error ? e.error.message : 'notFound')
            pool.push(character)
          } catch (error) {
            fatal = error
            break
          }
        }
        if (!pool.length) {
          if (fatal && !this.signal.aborted) this.miss(modelPath, fatal instanceof Error ? fatal.message : 'notFound')
          return
        }
        const overrides = group[0].swap ? undefined : group[0].actor.binding.materials
        if (overrides?.some(Boolean)) await this.applyOverrides(pool, overrides)
        this.charPool.set(key, { all: pool, free: [...pool] })
        for (const s of group) {
          if (s.swap) s.actor.swapKeys.set(s.modelPath, key)
          else { s.actor.charKey = key; s.actor.baseKey = key }
        }
      }).finally(tick))
    }
    await Promise.all(jobs)
    this.files.clear()
    this.characterInfos.clear()
    this.signal.throwIfAborted()
  }

  private async geometryMaterial(path: string | null | undefined): Promise<THREE.Material> {
    if (path) {
      const infos = await send<Record<string, MaterialInfo>>('POST', 'world/materials', { paths: [path] }).catch(() => ({}) as Record<string, MaterialInfo>)
      if (infos[path]) return buildMaterial(infos[path], this.textures)
      this.miss(path, 'notFound')
    }
    return new THREE.MeshStandardMaterial({ color: 0x808080, roughness: 0.6 })
  }

  /** A component's OverrideMaterials replace the mesh's own per slot (light cards are basic Planes set this way). */
  private async applyOverrides(pool: Character[], overrides: (string | null)[]) {
    const wanted = overrides.filter((m): m is string => !!m)
    let infos: Record<string, MaterialInfo> = {}
    try { infos = await send<Record<string, MaterialInfo>>('POST', 'world/materials', { paths: wanted }) } catch { return }
    const built = new Map<number, THREE.Material>()
    for (let i = 0; i < overrides.length; i++) {
      const info = overrides[i] ? infos[overrides[i]!] : undefined
      if (info) built.set(i, await buildMaterial(info, this.textures))
      else if (overrides[i]) this.miss(overrides[i]!, 'notFound')
    }
    if (!built.size) return
    for (const ch of pool) ch.group.traverse((o) => {
      const mesh = o as THREE.Mesh
      if (!mesh.isMesh) return
      const list = Array.isArray(mesh.material) ? [...mesh.material] : [mesh.material]
      for (const [slot, mat] of built) if (slot < list.length) list[slot] = mat
      mesh.material = list.length === 1 ? list[0] : list
    })
  }

  /** Materials that `PrimitiveMaterialTrack` keys put on a slot, built once and shared. */
  private swapMaterials = new Map<string, THREE.Material>()
  /** Material parameters a track keys that the viewer's material has no input for, as `parameter` (all materials). */
  readonly unappliedParams = new Set<string>()
  /** Original materials of a character's slots while a swap track has replaced them, by `part|slot`. */
  private swapped = new WeakMap<Character, Map<string, THREE.Material>>()

  private async loadSwapMaterials(paths: string[]) {
    let infos: Record<string, MaterialInfo> = {}
    try { infos = await send<Record<string, MaterialInfo>>('POST', 'world/materials', { paths }) } catch { return }
    for (const path of paths) {
      const info = infos[path]
      if (info) this.swapMaterials.set(path, await buildMaterial(info, this.textures))
      else this.miss(path, 'notFound')
    }
  }

  /** The material list the drawn mesh reads: its own when an override list replaced the part's (see `applyOverrides`). */
  private slotList(part: Character['parts'][number]): THREE.Material[] {
    return part.mesh && Array.isArray(part.mesh.material) ? part.mesh.material : part.materials
  }

  /** Puts `wanted` on a slot, or the slot's own material back when it is null. */
  private setSlotMaterial(character: Character, part: Character['parts'][number], slot: number, wanted: THREE.Material | null) {
    const list = this.slotList(part), key = `${part.path}|${slot}`
    const current = list[slot]
    const record = this.swapped.get(character)
    const original = record?.get(key)
    if (!current) return
    if (wanted) {
      if (current === wanted) return
      let own = record
      if (!own) this.swapped.set(character, (own = new Map()))
      if (!own.has(key)) own.set(key, current)
      wanted.visible = (original ?? current).visible
      list[slot] = wanted
    } else if (original) {
      list[slot] = original
      record!.delete(key)
    }
  }

  /** Gives a pooled character back its own materials after tracks changed them. */
  private restoreMaterials(character: Character) {
    const record = this.swapped.get(character)
    for (const part of character.parts) {
      const list = this.slotList(part)
      if (record) for (const [key, original] of record) {
        const [path, slot] = [key.slice(0, key.lastIndexOf('|')), Number(key.slice(key.lastIndexOf('|') + 1))]
        if (path === part.path && slot < list.length) list[slot] = original
      }
      for (const m of part.materials) resetDrivenMaterial(m)
    }
    record?.clear()
  }

  private miss(path: string, reason: string, status?: string | null, container?: string | null, detail?: string | null) {
    if (!this.missing.some((m) => m.path === path)) this.missing.push({ path, reason, status, container, detail })
  }

  private readModel = (path: string) => {
    let file = this.files.get(path)
    if (!file) this.files.set(path, (file = loadModel(path, this.signal)))
    return file
  }

  private readCharacterInfo(path: string) {
    let info = this.characterInfos.get(path)
    if (!info) {
      info = get<CharacterInfo>('model/character', { path }, this.signal).catch(() => ({ parts: [], skeleton: '' }))
      this.characterInfos.set(path, info)
    }
    return info
  }

  private loadClip(path: string) {
    let job = this.clips.get(path)
    if (!job) this.clips.set(path, (job = getBinary('anim', { path }, this.signal).then(parseClip).then(
      (clip) => { this.ready.set(path, clip); return clip },
      (error) => { if (!this.signal.aborted) this.miss(path, error instanceof Error ? error.message : 'notFound'); return null },
    )))
    return job
  }

  private read(section: Section) {
    let c = this.channels.get(section)
    if (!c) {
      c = samplers(section)
      this.channels.set(section, c)
      const first = c.entries().next()
      this.firstChannel.set(section, first.done ? null : { key: first.value[0], sample: first.value[1] })
    }
    return c
  }

  private firstSampler(section: Section) {
    this.read(section)
    return this.firstChannel.get(section) ?? null
  }

  /** Makes one instance of every pooled character temporarily visible so `compileAsync` compiles all shaders up front. */
  revealAll() {
    this.releaseAll()
    for (const pool of this.charPool.values()) {
      const ch = pool.all[0]
      if (!ch) continue
      ch.group.visible = true
      this.group.add(ch.group)
    }
    this.showingPreviewPool = true
  }

  private releaseAll() {
    const clearLevel = (level: Level) => {
      for (const a of level.actors.values()) a.character = null
      for (const s of level.shots) if (s.level) clearLevel(s.level)
      this.attachedLevels.delete(level)
    }
    if (this.root) clearLevel(this.root)
    for (const pool of this.charPool.values()) {
      pool.free = [...pool.all]
      for (const ch of pool.all) { this.restoreMaterials(ch); ch.group.removeFromParent() }
    }
  }

  vfxFilter = { show: true, character: true, environment: true, particles: true }
  private activeCameraRef?: THREE.Camera

  activeVfx(): { data: NiagaraVfxSystemData; attachSocket?: string | null; visible: boolean; isCharacter: boolean; runtimeStats?: EmitterRuntimeDiagnostics[] }[] {
    const out: { data: NiagaraVfxSystemData; attachSocket?: string | null; visible: boolean; isCharacter: boolean; runtimeStats?: EmitterRuntimeDiagnostics[] }[] = []
    const walk = (lv: Level | undefined) => {
      if (!lv) return
      for (const a of lv.actors.values()) {
        // Preloaded effects of shots not playing now are detached; only those in the scene count.
        if (a.vfxGroup?.group.parent) {
          out.push({
            data: a.vfxGroup.data,
            attachSocket: a.vfxGroup.attachSocket,
            visible: a.vfxGroup.group.visible,
            isCharacter: a.isCharacterEffect,
            runtimeStats: a.vfxGroup.getDiagnostics(),
          })
        }
      }
      for (const s of lv.shots) if (s.level) walk(s.level)
    }
    walk(this.root)
    return out
  }

  /**
   * `levelKey` → shown for every level a level visibility section names: what a running section sets (the later one
   * wins), else `base` (the story graph's state) or the opposite of what its sections set: Unreal restores a level
   * when its section ends, and the shot sublevels (`…_ANIMap`, `_LGTMap`, `_FXMap`) are only shown while their shot runs.
   */
  levelVisibilityAt(time: number, base?: ReadonlyMap<string, boolean> | null): Map<string, boolean> {
    const out = new Map<string, boolean>()
    for (const s of this.levelVisibility) for (const key of s.levels) if (!out.has(key)) out.set(key, base?.get(key) ?? !s.shown)
    for (const s of [...this.levelVisibility].sort((a, b) => a.start - b.start))
      if (time >= s.start && time < s.end) for (const key of s.levels) out.set(key, s.shown)
    return out
  }

  /** The screen fade at `time` (amount 0-1 and linear colour), or null when no fade section runs. */
  fadeAt(time: number): { amount: number; color: [number, number, number] } | null {
    const f = this.fades.find((s) => time >= s.start && time < s.end)
    return f ? { amount: Math.min(1, Math.max(0, sampleKeys(f.keys, (time - f.b) / f.a) ?? 0)), color: f.color } : null
  }

  /** Playback speed scale from Slomo tracks at `time` (default 1). */
  slomoAt(time: number): number {
    const s = this.slomos.find((x) => time >= x.start && time < x.end)
    const v = s ? sampleKeys(s.keys, (time - s.b) / s.a) : undefined
    return v !== undefined && Number.isFinite(v) ? Math.min(10, Math.max(0.05, v)) : 1
  }

  /** Off only for a before/after test (scripts/selftest/stale_cull.js): the old single pass. */
  static recullOnJump = true
  private readonly cullPosBefore = new THREE.Vector3()
  private readonly cullDirBefore = new THREE.Vector3()
  private readonly cullPosAfter = new THREE.Vector3()
  private readonly cullDirAfter = new THREE.Vector3()

  /**
   * Evaluates the sequence at `time`. The cull needs the camera of THIS time, but the game camera is posed by the
   * evaluation itself, so the pose handed in is the one of the previous call. After a jump (seek, camera cut, new
   * sequence) that is another shot's view (Q16: Cut020_H at 19.9 s drew 36 characters alone and 16 after 12 s), so
   * when the game camera ended up somewhere else than the pose the cull used, the time is evaluated once more with the
   * camera now posed. A playback step moves the camera well inside the cull's padding and stays a single pass.
   * `gameCamera`: the camera passed is the game camera (the one this player poses), not the free viewer camera.
   */
  evaluate(time: number, camera?: THREE.Camera, gameCamera?: boolean) {
    const prevGame = this.camera
    const used = camera ?? this.activeCameraRef
    const track = SequencePlayer.recullOnJump && this.cullingEnabled && !this.showingPreviewPool && !!used
      && (gameCamera ?? (camera !== undefined && camera === prevGame))
    let fovBefore = 0
    if (track) {
      used.updateMatrixWorld(true)
      used.getWorldPosition(this.cullPosBefore)
      used.getWorldDirection(this.cullDirBefore)
      fovBefore = (used as THREE.PerspectiveCamera).fov ?? 0
    }
    this.evaluateOnce(time, camera)
    const cam = this.camera as THREE.PerspectiveCamera | null
    if (!track || !cam) return
    cam.updateMatrixWorld(true)
    cam.getWorldPosition(this.cullPosAfter)
    cam.getWorldDirection(this.cullDirAfter)
    const moved = this.cullPosAfter.distanceTo(this.cullPosBefore) > 1 || this.cullDirAfter.dot(this.cullDirBefore) < 0.985
      || Math.abs((cam.fov ?? 0) - fovBefore) > 2
    if (moved) this.evaluateOnce(time, cam)
  }

  private evaluateOnce(time: number, camera?: THREE.Camera) {
    this.activeCameraRef = camera ?? this.activeCameraRef
    this.cullStats = { charsDrawn: 0, charsCulled: 0, charsAnimLodSkipped: 0, vfxDrawn: 0, vfxCulled: 0, geoDrawn: 0, geoCulled: 0 }
    const cullCam = this.cullingEnabled && !this.showingPreviewPool ? (camera ?? this.activeCameraRef) : undefined
    if (cullCam) {
      cullCam.updateMatrixWorld(true)
      cullCam.getWorldPosition(this.evalCamPos)
      this.evalInvMat.copy(cullCam.matrixWorld).invert()
      if ((cullCam as THREE.PerspectiveCamera).isPerspectiveCamera) {
        const pCam = cullCam as THREE.PerspectiveCamera
        this.evalCamScratch.fov = Math.min(130, Math.max(15, pCam.fov) * 1.1)
        this.evalCamScratch.aspect = pCam.aspect > 0 ? pCam.aspect : 16 / 9
        this.evalCamScratch.near = pCam.near
        this.evalCamScratch.far = pCam.far
        this.evalCamScratch.updateProjectionMatrix()
        this.evalProjMat.multiplyMatrices(this.evalCamScratch.projectionMatrix, this.evalInvMat)
      } else {
        this.evalProjMat.multiplyMatrices(cullCam.projectionMatrix, this.evalInvMat)
      }
      this.evalFrustum.setFromProjectionMatrix(this.evalProjMat)
      this.hasEvalFrustum = true
    } else {
      this.hasEvalFrustum = false
    }
    tickAnimatedMaterials(time)
    if (this.showingPreviewPool) {
      this.showingPreviewPool = false
      for (const pool of this.charPool.values()) pool.all[0]?.group.removeFromParent()
    }
    this.camera = null
    this.cameraActor = null
    this.runtimeAnchor = null
    this.fallbackAnchor = null
    this.mapActorShown.clear()
    this.possessedNow.clear()
    this.shotActors.clear()
    this.shotKeys.clear()
    for (const k of Object.keys(this.shotGrade)) delete this.shotGrade[k]
    this.releaseInactive(this.root, time, true)
    this.evaluateLevel(this.root, time)
    const camActor = this.cameraActor as { actor: Actor; level: Level; time: number } | null
    this.runtimeAnchor = (camActor && this.traceEmptyAnchor(camActor.actor, camActor.level, camActor.time))
      ?? this.fallbackAnchor
  }

  /**
   * Samples every shot/cut camera in the root sequence to build a union of padded world-space frustums
   * for open-world cell streaming. Temporarily suppresses VFX loading and restores `restoreTime` when done.
   */
  collectCameraFrustums(aspect = 16 / 9, restoreTime?: number): THREE.Frustum[] {
    if (!this.root) return []
    const seqStart = this.root.sequence.start
    const seqEnd = this.root.sequence.end
    const maxT = Math.max(seqStart, seqEnd - 1e-4)
    const clamp = (t: number) => Math.max(seqStart, Math.min(maxT, t))
    const sections = [...this.root.shots.map((s) => s.section), ...this.root.cuts]
    const raw: number[] = []
    if (sections.length) {
      for (const s of sections) {
        if (!(s.end > s.start)) continue
        raw.push(clamp(s.start + 0.05), clamp((s.start + s.end) * 0.5), clamp(s.end - 0.05))
      }
    }
    if (!raw.length) raw.push(clamp(seqStart), clamp((seqStart + seqEnd) * 0.5), maxT)
    raw.sort((a, b) => a - b)
    const times: number[] = []
    for (const t of raw) {
      if (!times.length || t - times[times.length - 1] >= 0.3 || t === maxT) times.push(t)
    }

    const frustums: THREE.Frustum[] = []
    const prevVfx = this.vfxFilter
    const prevCull = this.cullingEnabled
    this.cullingEnabled = false
    this.vfxFilter = { show: false, character: false, environment: false, particles: false }
    const tmpCam = new THREE.PerspectiveCamera()
    const inv = new THREE.Matrix4()
    const projScreen = new THREE.Matrix4()
    try {
      for (const t of times) {
        this.evaluate(t)
        this.group.updateMatrixWorld(true)
        const cam = this.camera as THREE.PerspectiveCamera | null
        if (!cam) continue
        tmpCam.fov = Math.min(130, Math.max(15, cam.fov) * 1.08)
        tmpCam.aspect = Math.max(aspect, 16 / 9)
        tmpCam.near = 0.1
        tmpCam.far = Math.max(cam.far || 1800, 1800)
        tmpCam.updateProjectionMatrix()
        inv.copy(cam.matrixWorld).invert()
        projScreen.multiplyMatrices(tmpCam.projectionMatrix, inv)
        frustums.push(new THREE.Frustum().setFromProjectionMatrix(projScreen))
      }
    } finally {
      this.vfxFilter = prevVfx
      this.cullingEnabled = prevCull
      if (restoreTime !== undefined) {
        this.evaluate(clamp(restoreTime))
        this.group.updateMatrixWorld(true)
      }
    }
    return frustums
  }

  private traceEmptyAnchor(actor: Actor, level: Level, time: number): { anchor: string; path: string } | null {
    const chain = [actor.binding.name]
    const seen = new Set<Actor>([actor])
    let cur: Actor = actor, curLevel: Level = level, curTime = time
    for (let depth = 0; depth < 16; depth++) {
      if (cur.emptyAnchor) return { anchor: cur.binding.name, path: chain.join(' -> ') }
      const attach = at(cur.attach, curTime)
      let next: Actor | undefined
      let nextLevel: Level | undefined
      if (attach?.binding) {
        for (let l: Level | null = curLevel; l; l = l.up) { const a = l.actors.get(attach.binding); if (a) { next = a; nextLevel = l; break } }
        if (!next) for (let l: Level | null = curLevel.up; l && !next; l = l.up)
          for (const { level: child } of l.shots) { const a = child && child !== curLevel ? child.actors.get(attach.binding) : undefined; if (a) { next = a; nextLevel = child!; break } }
      } else if (cur.binding.parent) {
        const a = curLevel.actors.get(cur.binding.parent)
        if (a) { next = a; nextLevel = curLevel }
      }
      if (!next || !nextLevel || seen.has(next)) break
      seen.add(next)
      chain.push(next.binding.name)
      cur = next
      curLevel = nextLevel
      curTime = nextLevel.lastTime
    }
    return null
  }

  private isActorVisible(actor: Actor, time: number) {
    const visible = at(actor.visibility, time)
    const channel = visible ? this.firstSampler(visible) : null
    const value = channel ? channel.sample(time) ?? 1 : 1
    // A channel named "hidden" is inverted.
    return !this.hidden.has(actor.binding.id) && !this.levelHidden.has(actor.binding.id)
      && !(actor.binding.level && this.storyHiddenLevels.size && this.storyHiddenLevels.has(levelKey(actor.binding.level))) && (channel?.key.includes('hidden') ? value < 0.5 : value >= 0.5)
  }

  private releaseCharacter(actor: Actor) {
    const ch = actor.character
    if (!ch) return
    ch.group.removeFromParent()
    actor.character = null
    if (actor.matParams.length || actor.matSwaps.length || actor.owner?.matParams.length) this.restoreMaterials(ch)
    if (actor.charKey) this.charPool.get(actor.charKey)?.free.push(ch)
  }

  private releaseInactive(level: Level, time: number, parentActive: boolean) {
    if (!parentActive) {
      if (!this.attachedLevels.has(level)) return
      this.attachedLevels.delete(level)
      level.group.removeFromParent()
      level.group.visible = false
      for (const a of level.actors.values()) {
        if (a.character) this.releaseCharacter(a)
        // Kept for the next time the shot plays (setTime rebuilds its state from the shot time); disposed with the player.
        if (a.vfxGroup) {
          a.vfxGroup.group.visible = false
          a.vfxGroup.group.removeFromParent()
        }
        if (a.object.parent) a.object.removeFromParent()
      }
      for (const s of level.shots) if (s.level) this.releaseInactive(s.level, 0, false)
      return
    }
    for (const a of level.actors.values()) if (a.character && !this.isActorVisible(a, time)) this.releaseCharacter(a)
    for (const { section, level: child } of level.shots) {
      if (!child) continue
      const active = time >= section.start && time < section.end
      if (!active) this.releaseInactive(child, 0, false)
      else this.releaseInactive(child, child.sequence.start + innerTime(section, time), true)
    }
  }

  private sampleKeys(actor: Actor, time: number) {
    const b = (actor.owner ?? actor).binding
    const values: ShotKeys = {}
    for (const track of actor.keyed) {
      const section = at(track.sections, time) ?? lastEnded(track.sections, time) ?? track.sections[0]
      if (!section) continue
      if (track.key === 'color') {
        const c = this.read(section), r = c.get('r'), g = c.get('g'), bl = c.get('b')
        const red = r?.(time), green = g?.(time), blue = bl?.(time)
        if (red !== undefined && green !== undefined && blue !== undefined) values.color = [red, green, blue]
      } else if (track.key === 'colorSaturation' || track.key === 'colorContrast') {
        const c = this.read(section)
        const rgba: [number, number, number, number] = [c.get('r')?.(time) ?? 1, c.get('g')?.(time) ?? 1, c.get('b')?.(time) ?? 1, c.get('a')?.(time) ?? 1]
        values[track.key] = rgba
        this.shotGrade[track.key === 'colorSaturation' ? 'ColorSaturation' : 'ColorContrast'] = rgba
      } else if (track.key === 'castShadows' || track.key === 'useTemperature' || track.key === 'mainUseTemperature') {
        const v = this.firstSampler(section)?.sample(time)
        if (v !== undefined) values[track.key] = v >= 0.5
      } else {
        const v = this.firstSampler(section)?.sample(time)
        if (v !== undefined) values[track.key] = v
      }
    }
    if (!b.level || !b.actor || !/\/SeqRes\//i.test(b.level)) return
    const key = `${levelKey(b.level)}|${b.actor.toLowerCase()}`
    this.shotKeys.set(key, { ...(this.shotKeys.get(key) ?? {}), ...values })
  }

  private evaluateLevel(level: Level, time: number) {
    level.lastTime = time
    this.attachedLevels.add(level)
    level.group.visible = true
    // An actor that is not shown but that a shown one hangs on (the main character holding a prop the shot shows) still has
    // to be placed: its place is the prop's. It stays in the scene without its own picture.
    this.neededParents = this.parentsOfShown(level, time)
    for (const actor of level.actors.values()) this.evaluateActor(actor, level, time)
    this.neededParents = new Set()
    for (const actor of level.actors.values()) if (actor.keyed.length) this.sampleKeys(actor, time)
    const cut = at(level.cuts, time)
    if (cut?.binding) {
      const camActor = findActor(level, cut.binding)
      if (camActor?.camera) {
        this.camera = camActor.camera
        this.cameraActor = { actor: camActor, level, time }
      }
    }
    for (const { section, level: child } of level.shots) {
      if (!child) continue
      if (time >= section.start && time < section.end) {
        if (child.group.parent !== level.group) level.group.add(child.group)
        // startOffset counts from the child's own start.
        this.evaluateLevel(child, child.sequence.start + innerTime(section, time))
      }
    }
  }

  /** Characters whose parts a state has hidden; they are pooled, so the next user shows them again. */
  private readonly stated = new WeakSet<Character>()

  /** Hides what the blueprint hides in the actor's `Status` now, such as a weapon that is put away. */
  private applyState(actor: Actor, character: Character, time: number) {
    const { state, model } = actor.binding
    // A mesh swapped in by a track is another mesh: the base mesh's hidden sections and slot keys do not apply to it.
    const swapped = actor.meshSwaps.length > 0 && actor.charKey !== actor.baseKey
    const hidden = swapped ? undefined : actor.binding.hidden
    if (!hidden && (swapped || !actor.slots.length) && !this.stated.has(character)) return
    const sections = actor.states.length ? actor.states : actor.owner?.states ?? []
    const section = at(sections, time) ?? lastEnded(sections, time)
    const value = Math.round((section && this.firstSampler(section)?.sample(time)) ?? state ?? 0)
    // -1 is the blueprint's `else` branch.
    const off = new Set(hidden?.[String(value)] ?? hidden?.['-1'] ?? [])
    // Event keys that switch single slots act from their first key on, over the state's choice.
    for (const s of swapped ? [] : actor.slots) {
      for (const [name, keys] of Object.entries(s.channels ?? {})) {
        if (!keys.length || time < keys[0].t) continue
        const index = Number(name.slice(4)), shown = (sampleKeys(keys, time) ?? 1) >= 0.5
        if (shown) off.delete(index)
        else off.add(index)
      }
    }
    const part = character.parts.find((p) => p.path === model) ?? character.parts[0]
    for (const slot of part.slots) {
      const material = part.materials[slot.index]
      material.visible = !off.has(slot.index)
      const through = material.userData.seeThrough as THREE.Material | undefined
      if (through) through.visible = material.visible
    }
    this.stated.add(character)
  }

  /** Hands the component's parameter tracks to the effect's simulation; `offset` turns the effect's time into the sequence's. */
  private driveNiagaraParams(actor: Actor, offset: number) {
    const vm = actor.vfxGroup?.vm
    if (!vm || !actor.niagaraParams.length) return
    for (const { name, sections } of actor.niagaraParams) {
      const value = (t: number) => {
        const section = at(sections, t) ?? lastEnded(sections, t) ?? sections[0]
        if (!section) return [0]
        const c = this.read(section)
        if (c.has('bool')) return [(c.get('bool')!(t) ?? 0) >= 0.5 ? -1 : 0]
        if (c.has('r')) return [c.get('r')?.(t) ?? 0, c.get('g')?.(t) ?? 0, c.get('b')?.(t) ?? 0, c.get('a')?.(t) ?? 1]
        if (c.has('x')) {
          const out: number[] = []
          for (const axis of ['x', 'y', 'z', 'w']) { const fn = c.get(axis); if (fn) out.push(fn(t) ?? 0) }
          return out.length ? out : [0]
        }
        return [this.firstSampler(section)?.sample(t) ?? 0]
      }
      const read = (local: number) => value(local + offset)
      vm.userAnim.set(name, read)
      vm.userAnim.set(`User.${name}`, read)
    }
  }

  /** Picks the character pool of the mesh the tracks name now (the binding's own mesh where none is set). */
  private applyMeshSwap(actor: Actor, time: number) {
    const section = at(actor.meshSwaps, time) ?? lastEnded(actor.meshSwaps, time)
    const index = section?.channels?.index?.length ? Math.round(sampleKeys(section.channels.index, time) ?? -1) : -1
    const path = index >= 0 ? section?.paths?.[index] : undefined
    // A mesh that could not be loaded keeps the binding's own.
    const want = (path ? actor.swapKeys.get(path) : undefined) ?? actor.baseKey
    if (want === actor.charKey) return
    this.releaseCharacter(actor)
    actor.charKey = want
  }

  /** Material swaps and material parameter curves of an actor's mesh slots at `time`. */
  private applyMaterials(actor: Actor, level: Level, time: number) {
    const host = actor.character ? actor : actor.binding.parent ? level.actors.get(actor.binding.parent) : undefined
    const character = host?.character
    if (!host || !character) return
    const part = character.parts.find((p) => p.path === host.binding.model) ?? character.parts[0]
    if (!part) return
    for (const { slot, sections } of actor.matSwaps) {
      if (slot < 0) continue
      const section = at(sections, time) ?? lastEnded(sections, time)
      const index = section?.channels?.index?.length ? Math.round(sampleKeys(section.channels.index, time) ?? -1) : -1
      const path = index >= 0 ? section?.paths?.[index] : undefined
      this.setSlotMaterial(character, part, slot, (path ? this.swapMaterials.get(path) : undefined) ?? null)
    }
    const scalars = new Map<number, Record<string, number>>(), vectors = new Map<number, Record<string, number[]>>()
    for (const { slot, sections } of actor.matParams) {
      const section = slot < 0 ? undefined : at(sections, time) ?? lastEnded(sections, time)
      if (!section) continue
      for (const [name, keys] of Object.entries(section.channels ?? {})) {
        const value = sampleKeys(keys, time)
        if (value === undefined) continue
        const parts = name.split(':')
        if (parts[0] === 's') (scalars.get(slot) ?? scalars.set(slot, {}).get(slot)!)[name.slice(2)] = value
        else if (parts[0] === 'v' && parts.length >= 3) {
          const channel = parts[parts.length - 1], parameter = name.slice(2, name.length - channel.length - 1)
          const rgba = (vectors.get(slot) ?? vectors.set(slot, {}).get(slot)!)[parameter] ??= [0, 0, 0, 1]
          rgba['rgba'.indexOf(channel)] = value
        }
      }
    }
    const list = this.slotList(part)
    for (const slot of new Set(actor.matParams.map((m) => m.slot))) {
      const material = slot >= 0 ? list[slot] : undefined
      if (!material) continue
      for (const name of driveMaterial(material, scalars.get(slot) ?? {}, vectors.get(slot) ?? {})) this.unappliedParams.add(name)
    }
  }

  private neededParents = new Set<Actor>()

  /** The actors a shown actor hangs on, directly or through other actors, that are themselves not shown. */
  private parentsOfShown(level: Level, time: number): Set<Actor> {
    const needed = new Set<Actor>()
    for (const actor of level.actors.values()) {
      if (!this.isActorVisible(actor, time)) continue
      let up: Actor | undefined = actor
      for (let depth = 0; up && depth < 8; depth++) {
        const attach = at(up.attach, time)
        const next: Actor | undefined = attach?.binding ? findActor(level, attach.binding) : up.binding.parent ? level.actors.get(up.binding.parent) : undefined
        if (!next || next === up) break
        if (!this.isActorVisible(next, time)) needed.add(next)
        up = next
      }
    }
    return needed
  }

  private evaluateActor(actor: Actor, level: Level, time: number) {
    const { object, camera } = actor
    const shown = this.isActorVisible(actor, time)
    // Not shown but carrying a shown actor: keep it in place, hide only what it draws itself.
    const carrier = !shown && !camera && this.neededParents.has(actor)
    const isVisible = shown
    object.visible = shown || carrier
    if (carrier) {
      if (actor.character) actor.character.group.visible = false
      if (actor.geo) actor.geo.mesh.visible = false
      if (actor.vfxGroup) actor.vfxGroup.group.visible = false
    }
    const b = actor.binding
    if (b.level && b.actor && !/\/SeqRes\//i.test(b.level)) {
      const key = `${levelKey(b.level)}|${b.actor.toLowerCase()}`
      if (!b.model || b.missing) this.mapActorShown.set(key, (this.mapActorShown.get(key) ?? true) && isVisible)
      else this.possessedNow.add(key)
    }
    if (!isVisible && !camera && !carrier) {
      if (b.level && b.actor && /\/SeqRes\//i.test(b.level)) this.shotActors.set(`${levelKey(b.level)}|${b.actor.toLowerCase()}`, null)
      if (object.parent) object.removeFromParent()
      return
    }
    const attach = at(actor.attach, time)
    // An attach track bound to its own actor (Cut014 Shot019a's eye effects) points at nothing: left as the parent it kept the
    // actor out of the scene for good, because an object is never added to itself.
    const attachFound = attach?.binding ? findActor(level, attach.binding) : undefined
    const attachTarget = attachFound === actor ? undefined : attachFound
    const parentTarget = attachTarget ?? (actor.binding.parent ? level.actors.get(actor.binding.parent) : undefined)
    if (!this.fallbackAnchor && parentTarget?.emptyAnchor) this.fallbackAnchor = { anchor: parentTarget.binding.name, path: `${actor.binding.name} -> ${parentTarget.binding.name}` }
    const parent = parentTarget?.object || level.group
    if (object.parent !== parent && parent !== object) parent.add(object)
    // Sections keep their last value after they end, like Unreal's "keep state".
    const transform = at(actor.transform, time) ?? lastEnded(actor.transform, time) ?? actor.transform[0]
    if (transform) applyTransform(this.read(transform), time, object)
    // A 3D path replaces the position (UE's path system overrides the location); rotation and scale stay the transform's.
    const path = at(actor.path, time) ?? lastEnded(actor.path, time)
    if (path) {
      const ch = this.read(path), p = object.position
      p.set(ch.get('tx')?.(time) ?? p.x, ch.get('ty')?.(time) ?? p.y, ch.get('tz')?.(time) ?? p.z)
    }
    if (b.level && b.actor && /\/SeqRes\//i.test(b.level)) this.shotActors.set(`${levelKey(b.level)}|${b.actor.toLowerCase()}`, object)
    if (actor.geo) {
      let geoVisible = true
      if (this.hasEvalFrustum) {
        object.updateMatrixWorld(true)
        actor.geo.worldSphere(this.evalSphere)
        this.evalSphere.radius = this.evalSphere.radius * 1.25 + 2
        const dist = Math.max(0, this.evalSphere.center.distanceTo(this.evalCamPos) - this.evalSphere.radius)
        if (dist > 10 && !this.evalFrustum.intersectsSphere(this.evalSphere)) geoVisible = false
      }
      actor.geo.mesh.visible = geoVisible
      if (geoVisible) {
        this.cullStats.geoDrawn++
        // Without a playback section the cache runs from its shot's start, as the component plays by itself.
        const play = at(actor.geocache, time) ?? lastEnded(actor.geocache, time)
        actor.geo.setTime(play ? (time - play.start) * (play.playRate || 1) + (play.startOffset ?? 0) : time - level.sequence.start)
      } else {
        this.cullStats.geoCulled++
      }
    }
    if (actor.vfxPath) {
      const vfxSec = actor.vfx.length ? at(actor.vfx, time) : null
      const spawnActive = actor.vfx.length === 0 || !!vfxSec
      const isChar = actor.isCharacterEffect || !!attachTarget?.character || !!actor.binding.parent
      const filterOk = this.vfxFilter.show && this.vfxFilter.particles && (isChar ? this.vfxFilter.character : this.vfxFilter.environment)
      const vfxVisible = isVisible && spawnActive && filterOk
      if (vfxVisible && !actor.vfxGroup && !this.vfxLoading.has(actor)) {
        this.vfxLoading.add(actor)
        void NiagaraVfxGroup.load(actor.vfxPath, this.textures, this.signal)
          .then((vfx) => {
            if (!vfx || this.signal.aborted) {
              vfx?.dispose()
              return
            }
            actor.vfxGroup = vfx
            actor.isCharacterEffect ||= vfx.isCharacterEffect
            actor.object.add(vfx.group)
            const localT = vfxSec ? Math.max(0, time - vfxSec.start + (vfxSec.startOffset ?? 0)) : time
            this.driveNiagaraParams(actor, time - localT)
            vfx.setTime(localT, this.activeCameraRef)
          })
          .catch(() => {})
          .finally(() => this.vfxLoading.delete(actor))
      }
      if (actor.vfxGroup) {
        if (vfxVisible && actor.vfxGroup.group.parent !== actor.object) actor.object.add(actor.vfxGroup.group)
        let drawVfx = vfxVisible
        if (drawVfx && this.hasEvalFrustum) {
          object.updateMatrixWorld(true)
          object.getWorldPosition(this.evalPos)
          const dist = this.evalPos.distanceTo(this.evalCamPos)
          const r = actor.vfxGroup.boundingRadiusMeters
          if (dist > 12 && !this.evalFrustum.intersectsSphere(this.evalSphere.set(this.evalPos, r))) {
            drawVfx = false
            this.cullStats.vfxCulled++
          }
        }
        actor.vfxGroup.group.visible = drawVfx
        if (drawVfx) {
          this.cullStats.vfxDrawn++
          actor.vfxGroup.attachSocket = attach?.socket ?? null
          if (attachTarget?.character && attach?.socket) {
            actor.vfxGroup.syncAttachment(attachTarget.character)
          }
          const localT = vfxSec ? Math.max(0, time - vfxSec.start + (vfxSec.startOffset ?? 0)) : time
          this.driveNiagaraParams(actor, time - localT)
          actor.vfxGroup.setTime(localT, this.activeCameraRef)
        }
      }
    }
    if (actor.meshSwaps.length && isVisible) this.applyMeshSwap(actor, time)
    if (actor.charKey && isVisible) {
      if (!actor.character) {
        const ch = this.charPool.get(actor.charKey)?.free.pop()
        if (ch) {
          ch.group.visible = true
          actor.character = ch
          object.add(ch.group)
        }
      }
      if (actor.character) {
        // Pose first, cull after: the animation moves a character, so judging by the last drawn pose left one that
        // walked into view culled for good. Only the rate of posing drops with distance.
        this.applyState(actor, actor.character, time)
        object.updateMatrixWorld(true)
        const dist = this.hasEvalFrustum ? this.evalCamPos.distanceTo(actor.character.worldSphere(this.evalSphere).center) : 0
        // By apparent size, not distance alone: a human at 50 m is small on screen, a boss many metres tall at 50 m is not,
        // and posing it every other frame read as stepping motion (Cut020_H about 0:50). A human keeps the old distances.
        const apparent = dist > 0 ? this.evalSphere.radius / dist : 1
        const lodPeriod = apparent < 0.03 ? 0.066 : apparent < 0.06 ? 0.033 : 0
        if (lodPeriod > 0 && actor.lastAnimEvalTime !== undefined && Math.abs(time - actor.lastAnimEvalTime) < lodPeriod) {
          this.cullStats.charsAnimLodSkipped++
        } else {
          actor.lastAnimEvalTime = time
          const section = at(actor.animation, time) ?? lastEnded(actor.animation, time)
          const clip = section?.anim ? this.ready.get(section.anim) : undefined
          if (section && clip && clip.duration > 0) {
            const t = innerTime(section, Math.min(time, section.end))
            const layer = { clip, weight: 1, time: t === clip.duration ? t : ((t % clip.duration) + clip.duration) % clip.duration }
            if (clip.additive === 'none') actor.character.evaluate(layer)
            else actor.character.evaluate(null, null, [layer])
          } else actor.character.evaluate(null)
        }
        let charDraw = true
        if (this.hasEvalFrustum) {
          object.updateMatrixWorld(true)
          actor.character.worldSphere(this.evalSphere)
          const charDist = Math.max(0, this.evalSphere.center.distanceTo(this.evalCamPos) - this.evalSphere.radius)
          if (charDist > 12 && !this.evalFrustum.intersectsSphere(this.evalSphere)) charDraw = false
        }
        actor.character.group.visible = charDraw
        if (charDraw) this.cullStats.charsDrawn++
        else this.cullStats.charsCulled++
      }
    }
    if (isVisible && (actor.matParams.length || actor.matSwaps.length)) this.applyMaterials(actor, level, time)
    const shadowTracks = actor.castShadow.length ? actor.castShadow : actor.owner?.castShadow ?? []
    if (shadowTracks.length) {
      const sec = at(shadowTracks, time) ?? lastEnded(shadowTracks, time) ?? shadowTracks[0]
      const cast = (sec ? this.firstSampler(sec)?.sample(time) ?? 1 : 1) >= 0.5
      object.traverse((o) => {
        const m = o as THREE.Mesh
        if (!m.isMesh) return
        m.castShadow = cast
        m.receiveShadow = true
        m.userData.shadowed = true
      })
    }
    if (camera) {
      // A keyed value wins while its section runs; otherwise the component's own.
      const shape = (name: string) => {
        for (const constant of [false, true])
          for (const a of actor.aspect) {
            if (a.name !== name || a.constant !== constant) continue
            const section = at(a.sections, time) ?? (constant ? a.sections[0] : undefined)
            const v = section && this.firstSampler(section)?.sample(time)
            if (v !== undefined) return v
          }
        return undefined
      }
      const sensor = shape('SensorAspect') ?? 16 / 9
      const constrain = (shape('bConstrainAspectRatio') ?? 0) >= 0.5
      // EAspectRatioAxisConstraint: 0 keep vertical FOV, 1 keep horizontal (the default), 2 keep the major axis.
      const axis = (shape('bOverrideAspectRatioAxisConstraint') ?? 0) >= 0.5 ? Math.round(shape('AspectRatioAxisConstraint') ?? 1) : 1
      // The aspect the horizontal FOV is spread over: with a letterbox the picture is the sensor's shape inside the canvas.
      const spread = constrain ? Math.min(camera.aspect, sensor) : axis === 0 || (axis === 2 && camera.aspect < 1) ? sensor : camera.aspect
      camera.userData.letterbox = constrain ? sensor : null
      let fovChanged = false
      const lens: Partial<Record<LensKey, number>> = {}
      for (const track of actor.floats) {
        const section = at(track.sections, time) ?? track.sections[0]
        const v = section && this.firstSampler(section)?.sample(time)
        if (v === undefined) continue
        if (track.kind !== 'fov' && track.kind !== 'focal' && track.kind !== 'other') { lens[track.kind] = v; continue }
        // Unreal's field of view is horizontal; focal lengths assume its default 24.89 mm wide sensor.
        const horizontal = track.kind === 'fov' ? v : (2 * Math.atan(24.89 / (2 * v))) / degrees
        if (horizontal) {
          const nextFov = (2 * Math.atan(Math.tan((horizontal * degrees) / 2) / spread)) / degrees
          if (Math.abs(nextFov - camera.fov) > 1e-4) {
            camera.fov = nextFov
            fovChanged = true
          }
        }
      }
      if (fovChanged) camera.updateProjectionMatrix()
      // Read by the viewport for depth of field.
      camera.userData.lens = lens.focus && lens.fstop && lens.focal_mm && lens.sensor ? lens : null
    }
  }

  /** The rigged actor nearest the middle of a camera's picture, with its distance. */
  inView(camera: THREE.PerspectiveCamera) {
    camera.updateWorldMatrix(true, false)
    const eye = new THREE.Vector3().setFromMatrixPosition(camera.matrixWorld), forward = new THREE.Vector3(0, 0, -1).transformDirection(camera.matrixWorld)
    let best: { name: string; distance: number } | null = null, bestScore = Infinity
    const rigs = [...this.visible()].filter(([, a]) => a.character!.bones.length > 1)
    // Characters have many bones; props such as guns only a few. Props count only when no character is there.
    const people = rigs.filter(([, a]) => a.character!.bones.length >= 60)
    for (const [name, a] of people.length ? people : rigs) {
      const to = a.character!.point(-1, new THREE.Vector3()).sub(eye), depth = to.dot(forward)
      if (depth < 0.1) continue
      // Off-centre counts most, then distance.
      const score = Math.sqrt(Math.max(0, to.lengthSq() - depth * depth)) / depth + depth / 100
      if (score < bestScore) { bestScore = score; best = { name, distance: depth } }
    }
    return best
  }
  /** Middle and size of an actor, taken from its bones as they are posed now. */
  extent(name: string) {
    const actor = this.visible().get(name)
    if (!actor) return null
    const { bones } = actor.character!, box = new THREE.Box3(), middle = actor.character!.point(-1, new THREE.Vector3()), p = new THREE.Vector3()
    const size = actor.character!.bounds().getSize(p).length() * actor.object.getWorldScale(new THREE.Vector3()).x
    // Helper bones can lie far from the mesh.
    for (const b of bones) if (p.setFromMatrixPosition(b.node.matrixWorld).distanceTo(middle) < size) box.expandByPoint(p)
    return box.isEmpty() ? { middle, size } : { middle: box.getCenter(new THREE.Vector3()), size: Math.max(box.getSize(p).length(), 0.1) }
  }

  /** Characters and props on screen now, by name. A shot's own copy wins over the outer one. */
  visible() {
    const found = new Map<string, Actor>()
    const walk = (level: Level) => {
      if (!level.group.visible) return
      for (const a of level.actors.values()) if (a.character && a.object.visible) found.set(a.binding.name, a)
      for (const s of level.shots) if (s.level) walk(s.level)
    }
    if (this.root) walk(this.root)
    return found
  }

  bounds() { return new THREE.Box3().setFromObject(this.group) }

  dispose() {
    this.releaseAll()
    const disposeVfx = (lv?: Level) => {
      if (!lv) return
      for (const a of lv.actors.values()) { a.vfxGroup?.dispose(); a.geo?.dispose() }
      for (const s of lv.shots) disposeVfx(s.level ?? undefined)
    }
    disposeVfx(this.root)
    for (const pool of this.charPool.values()) for (const ch of pool.all) ch.dispose()
    for (const m of this.swapMaterials.values()) m.dispose()
    this.swapMaterials.clear()
    this.charPool.clear()
    this.files.clear()
    this.characterInfos.clear()
    this.group.removeFromParent()
  }
}

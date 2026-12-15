import * as THREE from 'three'
import { get, getBinary, type WorldOverview } from '@/lib/api'
import { levelKey } from './world'
import type { PostSettings } from './grade'
import type { MapEffect } from './mapEffects'
import type { ShotKeys } from './sequence'
import { gradeValue, type Grade } from './film'

/** `GET world/lights`: the lights a level places (see `MapLightReader`). */
export interface MapLightJson {
  id: string
  actor: string
  kind: 'point' | 'spot' | 'rect' | 'directional'
  position: [number, number, number]
  direction: [number, number, number]
  /** `unit` × the component's own intensity, and the temperature tint `color` holds: for a sequence's keys. */
  unit?: number
  tint?: [number, number, number] | null
  useTemperature?: boolean
  tempTint?: [number, number, number] | null
  /** Candelas (inverse-squared), raw brightness (exponent falloff) or lux (directional). */
  intensity: number
  range: number
  color: [number, number, number]
  innerCone: number
  outerCone: number
  /** Unreal's falloff exponent; 0 for inverse-squared falloff. */
  exponent: number
  shadows: boolean
  sourceRadius: number
  maxDistance: number
  /** Which materials the light reaches: the game lights characters ("limited" materials) and the set apart. */
  affects?: 'both' | 'characters' | 'world' | 'none'
}
/** A reflection capture's authored cubemap, or the sky light's (`sky`, used outside every capture). */
export interface MapReflectionJson {
  shape: 'box' | 'sphere' | 'sky'
  position: [number, number, number]
  extent: [number, number, number]
  cubemap: string
  tint: [number, number, number]
  angle: number
}
export interface MapFogJson { density: number; falloff: number; height: number; start: number; maxOpacity: number; cutoff: number; color: [number, number, number] }

export interface MapLightingJson {
  fog?: MapFogJson | null
  reflections?: MapReflectionJson[] | null
  lights: MapLightJson[]
  sky: { sh: number[]; intensity: number; color: [number, number, number]; source: string | null } | null
  exposureEv100: number | null
  /** The characters' key light a shot sets; see `MapMainLight`. */
  /** EV100 of a manual-exposure volume, bounded or not (a shot's own exposure). */
  manualEv100?: number | null
  post?: PostSettings | null
  manualActor?: string | null
  mainActor?: string | null
  grades?: { priority: number; min?: [number, number, number] | null; max?: [number, number, number] | null; blendRadius: number; values: Grade }[] | null
  effects?: { system: string; position: [number, number, number]; rotation: [number, number, number, number]; scale: [number, number, number] }[] | null
  mainLight?: { intensity: number; color: [number, number, number]; direction: [number, number, number]; useTemperature?: boolean; tempTint?: [number, number, number] | null } | null
}

// Unreal's exponent falloff, pow(1 - saturate(d²/R²), E), is far tighter than three.js's window for large E. A
// negative decay marks such a light. Hundreds in the decay say which materials it reaches (+100 characters only,
// +200 the set only), so masking costs no uniform and no recompile. The patch runs before any material compiles,
// since this module loads first.
const falloff = 'float distanceFalloff = 1.0 / max( pow( lightDistance, decayExponent ), 0.01 );'
const CHARACTERS_ONLY = 100, WORLD_ONLY = 200
if (!THREE.ShaderChunk.lights_pars_begin.includes('decayMode')) {
  THREE.ShaderChunk.lights_pars_begin = THREE.ShaderChunk.lights_pars_begin.replace(falloff, `float decayMode = floor( ( decayExponent + 50.0 ) / 100.0 );
	#ifdef DEDUCER_CHARACTER
	if ( decayMode == 2.0 ) return 0.0;
	#else
	if ( decayMode == 1.0 ) return 0.0;
	#endif
	float decayE = decayExponent - decayMode * 100.0;
	if ( decayE < 0.0 ) return cutoffDistance > 0.0 ? pow( saturate( 1.0 - pow2( lightDistance / cutoffDistance ) ), - decayE ) : 1.0;
	float distanceFalloff = 1.0 / max( pow( lightDistance, decayE ), 0.01 );`)
}

// A directional light with a negative red channel reaches character materials only (the shot's main light).
const directional = 'light.color = directionalLight.color;'
if (!THREE.ShaderChunk.lights_pars_begin.includes('DEDUCER_DIRECTIONAL')) {
  THREE.ShaderChunk.lights_pars_begin = THREE.ShaderChunk.lights_pars_begin.replace(directional, `${directional} // DEDUCER_DIRECTIONAL
		#ifndef DEDUCER_CHARACTER
		if ( light.color.r < 0.0 ) light.color = vec3( 0.0 );
		#endif
		light.color = abs( light.color );`)
}

/** Marks a character's material: the game's "limited" materials, lit by the face and rim lights meant for them. */
export function markCharacterMaterial(material: THREE.Material) {
  const m = material as THREE.Material & { defines?: Record<string, string> }
  if (m.defines && 'DEDUCER_CHARACTER' in m.defines) return
  m.defines = { ...(m.defines ?? {}), DEDUCER_CHARACTER: '' }
  m.needsUpdate = true
}

const SHADOW_REACH = 9

function shadowed(light: THREE.SpotLight | THREE.DirectionalLight, size: number) {
  light.castShadow = true
  light.shadow.mapSize.set(size, size)
  light.shadow.bias = -0.0002
  light.shadow.normalBias = 0.03
}

interface Placed extends MapLightJson { level: string; world: THREE.Vector3; aim: THREE.Vector3; key?: string }
/** A shot's own light level and the root time range it is loaded in. */
interface ShotLights { start: number; end: number; level: string; lights: Placed[]; main: MapLightingJson['mainLight']; ev: number | null; reflections: Reflection[]; post: PostSettings | null; manualActor?: string; mainActor?: string }
interface Reflection { shape: MapReflectionJson['shape']; centre: THREE.Vector3; extent: THREE.Vector3; volume: number; texture: THREE.DataTexture }

/** `ReflectionCube.Width`/`Height`: RGBA half floats, which three.js turns into its PMREM cube itself. */
const ENV_WIDTH = 1024, ENV_HEIGHT = 512
const environments = new Map<string, Promise<THREE.DataTexture | null>>()
/** `whole`: keep a sky's lower half, which lighting takes as black; seen as a background it is part of the picture. */
function environment(r: MapReflectionJson, whole = false): Promise<THREE.DataTexture | null> {
  const black = r.shape === 'sky' && !whole
  const tint = r.tint.map((v) => v.toFixed(4)).join(',')
  const key = `${r.cubemap}|${tint}|${r.angle}|${black}`
  let found = environments.get(key)
  if (!found) {
    found = getBinary('world/cubemap', { path: r.cubemap, tint, angle: String(r.angle), sky: black ? '1' : '0' })
      .then((buffer) => {
        const texture = new THREE.DataTexture(new Uint16Array(buffer), ENV_WIDTH, ENV_HEIGHT, THREE.RGBAFormat, THREE.HalfFloatType)
        texture.mapping = THREE.EquirectangularReflectionMapping
        texture.colorSpace = THREE.LinearSRGBColorSpace
        texture.minFilter = texture.magFilter = THREE.LinearFilter
        texture.needsUpdate = true
        return texture
      })
      .catch(() => { environments.delete(key); return null })
    environments.set(key, found)
  }
  return found
}

async function reflectionsOf(list: MapReflectionJson[] | null | undefined, matrix: THREE.Matrix4): Promise<Reflection[]> {
  const loaded = await Promise.all((list ?? []).map(async (r) => {
    const texture = await environment(r)
    if (!texture) return null
    const extent = new THREE.Vector3(...r.extent)
    return { shape: r.shape, centre: new THREE.Vector3(...r.position).applyMatrix4(matrix), extent, volume: extent.x * extent.y * extent.z, texture }
  }))
  return loaded.filter((r) => r !== null)
}

function covers(r: Reflection, point: THREE.Vector3) {
  if (r.shape === 'sphere') return r.centre.distanceTo(point) <= r.extent.x
  return Math.abs(point.x - r.centre.x) <= r.extent.x && Math.abs(point.y - r.centre.y) <= r.extent.y && Math.abs(point.z - r.centre.z) <= r.extent.z
}

const xAxis = new THREE.Vector3(1, 0, 0)

/** `…/Shot002a/ShotSEQ/X_Shot002a_SHOTSEQ` → `…/Shot002a/LGT/X_Shot002a_LGTMap`, the shot's light level. */
export function shotLightMap(shotSequence: string): string {
  const pkg = shotSequence.replace(/\.[^/.]*$/, '')
  const cut = pkg.lastIndexOf('/')
  const dir = pkg.slice(0, cut).replace(/\/ShotSEQ$/i, '')
  return `${dir}/LGT/${pkg.slice(cut + 1).replace(/_SHOTSEQ$/i, '')}_LGTMap`
}

const POINTS = 16
const SPOTS = 12
// The first spot slots cast shadows; with the two directional lights the number of shadow maps never changes,
// which keeps every shader program as it is.
const SHADOW_SPOTS = 3

/**
 * The map's own lights in place of the generic studio rig: a fixed pool of point and spot lights (a fixed count,
 * so materials never recompile) filled with the lights that matter most to the current view, plus the level's
 * sun, the sky light's irradiance and the exposure its unbound post-process volume fixes.
 */
export class MapLightRig {
  readonly group = new THREE.Group()
  /** Display exposure for `renderer.toneMappingExposure`, from the level's EV100; null when the map sets none. */
  exposure: number | null = null
  /** Exposure now: the active shot's own when it sets one, else the map's (`exposure`). Set by `update`. */
  exposureNow: number | null = null
  /** The active shot's bloom and vignette. Set by `update`. */
  postNow: PostSettings | null = null
  /** Tuning against the game's own frames: one factor per falloff kind, and for the sky. */
  scale = { exponent: 1, squared: 1, sky: 1, sun: 1, main: 1 }
  /** What shiny surfaces reflect where the camera looks; null when the map has no authored cubemap. Set by `update`. */
  reflection: THREE.DataTexture | null = null
  private reflections: Reflection[] = []
  /** The map's own sky cube, for the background; null when the map has none. */
  sky: THREE.DataTexture | null = null
  /** The effects the levels place themselves; `MapEffects` runs them. */
  effects: MapEffect[] = []
  private grades: { level: string; priority: number; box: THREE.Box3 | null; blend: number; values: Grade }[] = []
  /** The colour grading at the camera, null where no volume grades. Set by `update`. */
  gradeNow: Grade | null = null
  private fogs: { level: string; fog: MapFogJson }[] = []
  /** The height fog of the levels shown. Set by `update`. */
  fogNow: MapFogJson | null = null

  private lights: Placed[] = []
  private shots: ShotLights[] = []
  private shotToken = 0
  private readonly points: THREE.PointLight[] = []
  private readonly spots: THREE.SpotLight[] = []
  private readonly sun = new THREE.DirectionalLight()
  /** The active shot's character key light (characters only). */
  private readonly main = new THREE.DirectionalLight()
  private mainShot: ShotLights | null | undefined = undefined
  private readonly probe = new THREE.LightProbe()
  private sunSource: Placed | null = null
  private skyBase: number[] | null = null
  private lastPos = new THREE.Vector3(Infinity, 0, 0)
  private lastDir = new THREE.Vector3()
  private frames = 0
  private lastOff = ''
  private loadToken = 0
  /** Keys (`level|id|actor`) of the lights in the pool after the last pick: they rank higher next time (hysteresis). */
  private pooled = new Set<string>()

  constructor() {
    for (let i = 0; i < POINTS; i++) { const l = new THREE.PointLight(0xffffff, 0); this.points.push(l); this.group.add(l) }
    for (let i = 0; i < SPOTS; i++) {
      const l = new THREE.SpotLight(0xffffff, 0)
      if (i < SHADOW_SPOTS) shadowed(l, 1024)
      this.spots.push(l)
      this.group.add(l, l.target)
    }
    // Not the characters' main light: the game does not let the set block it (the ceiling would, here).
    shadowed(this.sun, 2048)
    const box = this.sun.shadow.camera
    box.left = box.bottom = -SHADOW_REACH
    box.right = box.top = SHADOW_REACH
    box.near = 0.5
    box.far = 80
    this.sun.intensity = 0
    this.main.intensity = 0
    this.group.add(this.sun, this.sun.target, this.main, this.main.target, this.probe)
    this.probe.intensity = 0
  }

  get count() { return this.lights.length }
  get shotCount() { return this.shots.reduce((n, s) => n + s.lights.length, 0) }

  /**
   * Each shot's LGTMap: the lights the lighting artist placed for that shot alone, loaded by the shot's sequence
   * while it plays (`MovieSceneLevelVisibilityTrack`). Placed at the level origin, like the game streams it.
   */
  /** `map` names the LGTMap outright (the cut's prestreaming track); otherwise it is guessed from the shot's name. */
  async loadShots(sections: { start: number; end: number; sequence?: string | null; map?: string }[], signal?: AbortSignal) {
    const token = ++this.shotToken
    this.shots = []
    const found = await Promise.all(sections.filter((s) => s.map || s.sequence).map(async (s) => {
      const path = s.map ?? shotLightMap(s.sequence!)
      const data = await get<MapLightingJson>('world/lights', { path }, signal).catch(() => null)
      const level = levelKey(path)
      const lights = (data?.lights ?? []).filter((l) => l.kind !== 'directional' && l.affects !== 'none')
        .map((l): Placed => ({ ...l, level, world: new THREE.Vector3(...l.position), aim: new THREE.Vector3(...l.direction).normalize() }))
      const reflections = await reflectionsOf(data?.reflections, new THREE.Matrix4())
      return { start: s.start, end: s.end, level, lights, reflections, main: data?.mainLight ?? null, ev: data?.manualEv100 ?? null, post: data?.post ?? null, manualActor: data?.manualActor?.toLowerCase(), mainActor: data?.mainActor?.toLowerCase() }
    }))
    if (token !== this.shotToken || signal?.aborted) return
    this.shots = found.filter((s) => s.lights.length || s.main || s.ev != null || s.reflections.length || s.post)
    this.lastPos.set(Infinity, 0, 0)
  }

  /**
   * Reads the lights of the map and every sublevel, placed with the sublevel's own transform. `world` is the map a level
   * instance is placed in (its persistent level only, at the world's own coordinates). Only its sky cube (the background
   * seen through windows) and its height fog are taken, each where the instance has none: its sun and sky light would
   * light the interior through the ceiling while shadows are off, and its grades, lights and effects belong elsewhere.
   */
  /**
   * Forgets the previous map's look at once (Q17): lights, grade volumes, fog, sky, exposure, shot lights. The rig lives
   * as long as the page, and `load` only replaces them after the next map has streamed, so until then a cutscene on
   * another map was graded and exposed with the previous one's (ch001cut011h_9s7 kept Cut020_H's WhiteTemp 6800).
   * Drops a load or shot read still in flight.
   */
  /** The shot lights of the previous cutscene (`loadShots` fills them for the new player). */
  clearShots() {
    this.shotToken++
    this.shots = []
    this.lastPos.set(Infinity, 0, 0)
  }

  clearMap() {
    this.loadToken++
    this.lights = []
    this.sunSource = null
    this.skyBase = null
    this.exposure = null
    this.reflections = []
    this.reflection = null
    this.sky = null
    this.effects = []
    this.grades = []
    this.fogs = []
    this.exposureNow = null
    this.postNow = null
    this.gradeNow = null
    this.fogNow = null
    this.pooled = new Set()
    this.applyStatic()
  }

  async load(mapPath: string, overview: WorldOverview, signal?: AbortSignal, base = new THREE.Matrix4(), world?: string) {
    const token = ++this.loadToken
    this.lights = []
    this.sunSource = null
    this.skyBase = null
    this.exposure = null
    this.reflections = []
    this.reflection = null
    this.sky = null
    this.effects = []
    this.grades = []
    this.fogs = []
    const levels: { path: string; matrix: THREE.Matrix4; around?: boolean }[] = [{ path: mapPath, matrix: base.clone() }]
    for (const s of overview.streamingLevels) {
      if (s.state !== 'readable' || !s.packagePath) continue
      const m = new THREE.Matrix4().compose(new THREE.Vector3(...s.position), new THREE.Quaternion(...s.rotation), new THREE.Vector3(...s.scale))
      levels.push({ path: s.packagePath, matrix: base.clone().multiply(m) })
    }
    if (world && world !== mapPath) levels.push({ path: world, matrix: new THREE.Matrix4(), around: true })
    for (const lv of levels) {
      const data = await get<MapLightingJson>('world/lights', { path: lv.path }, signal).catch(() => null)
      if (token !== this.loadToken || signal?.aborted) return
      if (!data) continue
      const level = levelKey(lv.path)
      const turn = new THREE.Matrix3().setFromMatrix4(lv.matrix)
      if (lv.around) {
        if (data.fog && !this.fogs.length) this.fogs.push({ level, fog: data.fog })
        const skyCube = this.sky ? undefined : data.reflections?.find((r) => r.shape === 'sky')
        if (skyCube) {
          const texture = await environment(skyCube, true)
          if (token !== this.loadToken || signal?.aborted) return
          this.sky = texture
        }
        continue
      }
      for (const l of data.lights) {
        if (!(l.intensity > 0) || l.affects === 'none') continue
        const placed: Placed = { ...l, level, world: new THREE.Vector3(...l.position).applyMatrix4(lv.matrix), aim: new THREE.Vector3(...l.direction).applyMatrix3(turn).normalize() }
        if (l.kind === 'directional') { this.sunSource ??= placed; continue }
        this.lights.push(placed)
      }
      if (data.fog) this.fogs.push({ level, fog: { ...data.fog, height: new THREE.Vector3(0, data.fog.height, 0).applyMatrix4(lv.matrix).y } })
      for (const g of data.grades ?? []) {
        const box = g.min && g.max ? new THREE.Box3(new THREE.Vector3(...g.min), new THREE.Vector3(...g.max)).applyMatrix4(lv.matrix) : null
        this.grades.push({ level, priority: g.priority, box, blend: g.blendRadius, values: g.values })
      }
      for (const e of data.effects ?? []) {
        const local = new THREE.Matrix4().compose(new THREE.Vector3(...e.position), new THREE.Quaternion(...e.rotation), new THREE.Vector3(...e.scale))
        this.effects.push({ level, system: e.system, matrix: lv.matrix.clone().multiply(local) })
      }
      const reflections = await reflectionsOf(data.reflections, lv.matrix)
      if (token !== this.loadToken || signal?.aborted) return
      this.reflections.push(...reflections)
      const skyCube = this.sky ? undefined : data.reflections?.find((r) => r.shape === 'sky')
      if (skyCube) {
        const texture = await environment(skyCube, true)
        if (token !== this.loadToken || signal?.aborted) return
        this.sky = texture
      }
      if (data.sky && !this.skyBase) {
        this.skyBase = data.sky.sh.map((v, i) => v * data.sky!.intensity * data.sky!.color[i % 3])
      }
      // Unreal: exposure = 1 / (1.2 · 2^EV100).
      if (data.exposureEv100 != null && this.exposure == null) this.exposure = 1 / (1.2 * 2 ** data.exposureEv100)
    }
    this.applyStatic()
    this.lastPos.set(Infinity, 0, 0)
  }

  /** Sun and sky, after a load or a change of `scale`. */
  applyStatic() {
    this.mainShot = undefined
    const s = this.sunSource
    this.sun.intensity = s ? s.intensity * this.scale.sun : 0
    if (s) {
      this.sun.color.setRGB(s.color[0], s.color[1], s.color[2])
      // Placed far back along its direction; only the direction matters to a directional light.
      this.sun.position.copy(s.aim).multiplyScalar(-1000)
      this.sun.target.position.set(0, 0, 0)
    }
    if (this.skyBase) {
      this.probe.sh.fromArray(this.skyBase)
      this.probe.intensity = this.scale.sky
    } else this.probe.intensity = 0
    this.lastPos.set(Infinity, 0, 0)
  }

  private readonly lightFrustum = new THREE.Frustum()
  private readonly lightInvMat = new THREE.Matrix4()
  private readonly lightProjMat = new THREE.Matrix4()
  private readonly lightSphere = new THREE.Sphere()

  /**
   * Fills the pool with the lights that light the view most: lights on, inside the game's draw distance, ranked
   * by their strength where the camera looks. Re-picks only when the view or the loaded levels change.
   */
  update(camera: THREE.Camera, levelsOff: ReadonlySet<string>, actorShown?: ReadonlyMap<string, boolean>,
    time?: number, shotActors?: ReadonlyMap<string, THREE.Object3D | null>, keys?: ReadonlyMap<string, ShotKeys>,
    shotGrade?: Record<string, number[]> | null) {
    camera.updateMatrixWorld(true)
    this.lightInvMat.copy(camera.matrixWorld).invert()
    this.lightProjMat.multiplyMatrices(camera.projectionMatrix, this.lightInvMat)
    this.lightFrustum.setFromProjectionMatrix(this.lightProjMat)
    const pos = camera.getWorldPosition(new THREE.Vector3())
    const dir = camera.getWorldDirection(new THREE.Vector3())
    // The sequence hides some light actors itself (`level|actor` → shown).
    const hiddenActors = new Set([...(actorShown ?? [])].filter(([, shown]) => !shown).map(([key]) => key))
    // The active shot's lights. Those its sequence possesses follow their actor (moved, attached to a character,
    // hidden); the rest stay where the level puts them.
    const shot = time === undefined ? [] : this.shots.filter((s) => time >= s.start && time < s.end)
    const keyed = (level: string, actor?: string) => (actor ? keys?.get(`${level}|${actor}`) : undefined)
    const mainShot = shot.find((s) => s.main) ?? null
    this.setMain(mainShot)
    const mainKeys = mainShot ? keyed(mainShot.level, mainShot.mainActor) : undefined
    if (mainShot?.main) {
      this.main.intensity = (mainKeys?.main ?? mainShot.main.intensity) * this.scale.main
      const m = mainShot.main
      const baseTemp = m.useTemperature ?? false
      const wantTemp = mainKeys?.mainUseTemperature ?? baseTemp
      const tt = m.tempTint
      const mColor: [number, number, number] = baseTemp === wantTemp || !tt
        ? m.color
        : wantTemp
          ? [m.color[0] * tt[0], m.color[1] * tt[1], m.color[2] * tt[2]]
          : [tt[0] > 1e-4 ? m.color[0] / tt[0] : m.color[0], tt[1] > 1e-4 ? m.color[1] / tt[1] : m.color[1], tt[2] > 1e-4 ? m.color[2] / tt[2] : m.color[2]]
      this.main.color.setRGB(-Math.max(mColor[0], 1e-4), mColor[1], mColor[2])
    }
    // Unreal: exposure = 1 / (1.2 · 2^EV100).
    const exposed = shot.find((s) => s.ev != null)
    // Manual exposure: EV100 is minus the bias.
    const bias = exposed && keyed(exposed.level, exposed.manualActor)?.bias
    const ev = bias !== undefined ? -bias : exposed?.ev
    this.exposureNow = ev != null ? 1 / (1.2 * 2 ** ev) : this.exposure
    this.postNow = shot.find((s) => s.post)?.post ?? null
    let moving = false
    const shotLights: Placed[] = []
    for (const s of shot) for (const level_ of s.lights) {
      const key = `${level_.level}|${level_.actor.toLowerCase()}`
      let l = level_
      const values = keys?.get(key)
      if (values?.intensity !== undefined || values?.color || values?.castShadows !== undefined || values?.useTemperature !== undefined) {
        const restTemp = l.useTemperature ?? Boolean(l.tint)
        const activeTemp = values.useTemperature ?? restTemp
        const tt = l.tempTint ?? l.tint
        let col = values.color
        if (!col) {
          col = restTemp && tt ? [tt[0] > 1e-4 ? l.color[0] / tt[0] : l.color[0], tt[1] > 1e-4 ? l.color[1] / tt[1] : l.color[1], tt[2] > 1e-4 ? l.color[2] / tt[2] : l.color[2]] : l.color
        }
        const tint = activeTemp && tt ? tt : [1, 1, 1]
        l = {
          ...l,
          intensity: values.intensity !== undefined ? values.intensity * (l.unit ?? 1) : l.intensity,
          color: [col[0] * tint[0], col[1] * tint[1], col[2] * tint[2]],
          shadows: values.castShadows ?? l.shadows,
        }
        // Keys change from frame to frame: the pool must be filled again.
        moving = true
      }
      if (!shotActors?.has(key)) { shotLights.push(l); continue }
      const object = shotActors.get(key)
      if (!object) continue
      object.updateWorldMatrix(true, false)
      const q = object.getWorldQuaternion(new THREE.Quaternion())
      shotLights.push({ ...l, world: object.getWorldPosition(new THREE.Vector3()), aim: xAxis.clone().applyQuaternion(q) })
      moving = true
    }
    const off = [...levelsOff].sort().join(',') + '#' + [...hiddenActors].sort().join(',') + '#' + shot.map((s) => s.level).join(',')
    const baseGrade = this.gradeAt(pos, levelsOff)
    this.gradeNow = shotGrade ? { ...(baseGrade ?? {}), ...shotGrade } : baseGrade
    this.fogNow = this.fogs.find((f) => !levelsOff.has(f.level))?.fog ?? null
    // Also for meshes streamed while paused.
    this.aimShadows(pos.clone().addScaledVector(dir, 4))
    if (this.frames++ % 30 === 0) this.enrol()
    if (!moving && pos.distanceTo(this.lastPos) < 0.25 && dir.dot(this.lastDir) > 0.996 && off === this.lastOff) return
    this.lastPos.copy(pos)
    this.lastDir.copy(dir)
    this.lastOff = off
    const focus = pos.clone().addScaledVector(dir, 3)
    // Unreal picks per pixel; one pick for the subject: the smallest capture around it, else the sky's cubemap.
    const captures = [...shot.flatMap((s) => s.reflections), ...this.reflections]
    const inside = captures.filter((r) => r.shape !== 'sky' && covers(r, focus)).sort((a, b) => a.volume - b.volume)[0]
    this.reflection = (inside ?? captures.find((r) => r.shape === 'sky'))?.texture ?? null
    const rank = (l: Placed) => {
      if (levelsOff.has(l.level) || hiddenActors.has(`${l.level}|${l.actor.toLowerCase()}`)) return 0
      const fromCamera = l.world.distanceTo(pos)
      if (l.maxDistance > 0 && fromCamera > l.maxDistance) return 0
      if (fromCamera > l.range && !this.lightFrustum.intersectsSphere(this.lightSphere.set(l.world, l.range))) return 0
      const d = Math.min(l.world.distanceTo(focus), fromCamera)
      if (d >= l.range) return 0
      const strength = l.exponent > 0 ? l.intensity * (1 - (d / l.range) ** 2) ** l.exponent : l.intensity / Math.max(d * d, 1)
      // A light already in the pool keeps its place against one that ranks 25% higher: lights near the cut-off would
      // otherwise swap in and out as the camera (or a keyed shot light) moves, and the picture blinks.
      const key = (l.key ??= `${l.level}|${l.id}|${l.actor}`)
      return strength * Math.max(l.color[0], l.color[1], l.color[2]) * (this.pooled.has(key) ? 1.25 : 1)
    }
    const all = shotLights.length ? [...this.lights, ...shotLights] : this.lights
    const pick = (kind: (l: Placed) => boolean, n: number) => all.filter(kind).map((l) => ({ l, r: rank(l) }))
      .filter((x) => x.r > 0).sort((a, b) => b.r - a.r).slice(0, n).map((x) => x.l)
    const points = pick((l) => l.kind === 'point', POINTS)
    // The shadow slots go to the strongest lights the game lets cast; the rest fill the other slots.
    const ranked = pick((l) => l.kind !== 'point', SPOTS)
    const casting = ranked.filter((l) => l.shadows).slice(0, SHADOW_SPOTS)
    const spots: (Placed | undefined)[] = [...casting, ...Array<undefined>(SHADOW_SPOTS - casting.length), ...ranked.filter((l) => !casting.includes(l))]
    this.pooled = new Set([...points, ...ranked].map((l) => l.key!))
    this.enrol()
    this.points.forEach((light, i) => this.assign(light, points[i]))
    this.spots.forEach((light, i) => this.assign(light, spots[i]))
  }

  /** Unreal's directional intensity is lux, as three.js's (both light diffuse as albedo/π · E). */
  private setMain(shot: ShotLights | null) {
    if (shot === this.mainShot) return
    this.mainShot = shot
    const m = shot?.main
    this.main.intensity = m ? m.intensity * this.scale.main : 0
    if (!m) return
    // Negative red: characters only (see the lights_pars_begin patch).
    this.main.color.setRGB(-Math.max(m.color[0], 1e-4), m.color[1], m.color[2])
    // The direction the light travels (57 of 64 airship shots point down), so the light sits opposite it.
    this.main.position.set(...m.direction).multiplyScalar(-1000)
    this.main.target.position.set(0, 0, 0)
  }

  /** Volumes by priority, each over the last: fully inside, fading out over its blend radius. */
  private gradeAt(point: THREE.Vector3, levelsOff: ReadonlySet<string>): Grade | null {
    let grade: Grade | null = null
    for (const volume of [...this.grades].sort((a, b) => a.priority - b.priority)) {
      if (levelsOff.has(volume.level)) continue
      const away = volume.box ? volume.box.distanceToPoint(point) : 0
      const weight = away <= 0 ? 1 : volume.blend > 0 ? 1 - away / volume.blend : 0
      if (weight <= 0) continue
      grade ??= {}
      for (const [name, value] of Object.entries(volume.values)) {
        const under = gradeValue(grade, name) ?? value
        grade[name] = value.map((v, i) => under[i] + (v - under[i]) * weight)
      }
    }
    return grade
  }

  private readonly shadowX = new THREE.Vector3()
  private readonly shadowY = new THREE.Vector3()
  private readonly shadowZ = new THREE.Vector3()
  private static readonly up = new THREE.Vector3(0, 1, 0)

  /**
   * The sun's shadow box sits around what the camera looks at. Its centre moves in whole shadow-map texels along the
   * light's own axes: a box that follows the camera by fractions of a texel makes every shadow edge crawl and shimmer.
   */
  private aimShadows(centre: THREE.Vector3) {
    const light = this.sun
    const travel = light.target.position.clone().sub(light.position).normalize()
    if (!travel.lengthSq()) return
    // The shadow camera looks along `travel`; three.js's lookAt gives it z = -travel, x = up × z, y = z × x.
    const z = this.shadowZ.copy(travel).negate()
    const x = this.shadowX.crossVectors(MapLightRig.up, z)
    if (x.lengthSq() > 1e-6) {
      x.normalize()
      const y = this.shadowY.crossVectors(z, x)
      const texel = (2 * SHADOW_REACH) / light.shadow.mapSize.x
      const a = Math.round(centre.dot(x) / texel) * texel, b = Math.round(centre.dot(y) / texel) * texel
      centre = this.shadowZ.multiplyScalar(centre.dot(z)).addScaledVector(x, a).addScaledVector(y, b)
    }
    light.target.position.copy(centre)
    light.position.copy(centre).addScaledVector(travel, -40)
    light.target.updateMatrixWorld()
  }

  /** Meshes that arrived since the last call take part in the shadows. */
  private enrol() {
    this.group.parent?.traverse((o) => {
      const mesh = o as THREE.Mesh
      if (!mesh.isMesh || mesh.userData.shadowed) return
      mesh.userData.shadowed = true
      // Smoke, particles and glass cast nothing, and neither does a sky dome, which would shade the whole level.
      const solid = [mesh.material].flat().some((m) => m.depthWrite && m.blending === THREE.NormalBlending)
      mesh.geometry.boundingSphere ?? mesh.geometry.computeBoundingSphere()
      mesh.castShadow = solid && (mesh.geometry.boundingSphere?.radius ?? 0) < 60
      mesh.userData.baseCastShadow = mesh.castShadow
      mesh.receiveShadow = true
    })
  }

  private assign(light: THREE.PointLight | THREE.SpotLight, l: Placed | undefined) {
    if (!l) { light.intensity = 0; return }
    light.position.copy(l.world)
    light.color.setRGB(l.color[0], l.color[1], l.color[2])
    light.distance = l.range
    light.decay = (l.exponent > 0 ? -l.exponent : 2) + (l.affects === 'characters' ? CHARACTERS_ONLY : l.affects === 'world' ? WORLD_ONLY : 0)
    light.intensity = l.intensity * (l.exponent > 0 ? this.scale.exponent : this.scale.squared)
    if (light instanceof THREE.SpotLight) {
      // Unreal's cone angles are half-angles in degrees.
      light.angle = THREE.MathUtils.degToRad(Math.min(l.outerCone, 89))
      light.penumbra = l.outerCone > 0 ? 1 - Math.min(l.innerCone, l.outerCone) / l.outerCone : 0
      light.target.position.copy(l.world).add(l.aim)
    }
  }

  dispose() {
    this.loadToken++
    this.shotToken++
    this.group.removeFromParent()
    for (const l of [...this.points, ...this.spots, this.sun, this.main]) l.dispose()
  }
}

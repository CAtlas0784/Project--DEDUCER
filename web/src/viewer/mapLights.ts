import * as THREE from 'three'
import { get, type WorldOverview } from '@/lib/api'
import { levelKey } from './world'

/** `GET world/lights`: the lights a level places (see `MapLightReader`). */
export interface MapLightJson {
  id: string
  actor: string
  kind: 'point' | 'spot' | 'rect' | 'directional'
  position: [number, number, number]
  direction: [number, number, number]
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
}
export interface MapLightingJson {
  lights: MapLightJson[]
  sky: { sh: number[]; intensity: number; color: [number, number, number]; source: string | null } | null
  exposureEv100: number | null
}

// Unreal's exponent falloff, pow(1 - saturate(d²/R²), E), is far tighter than three.js's window for large E. A
// negative decay marks such a light; the patch runs before any material compiles, since this module loads first.
const falloff = 'float distanceFalloff = 1.0 / max( pow( lightDistance, decayExponent ), 0.01 );'
if (!THREE.ShaderChunk.lights_pars_begin.includes('decayExponent < 0.0')) {
  THREE.ShaderChunk.lights_pars_begin = THREE.ShaderChunk.lights_pars_begin.replace(falloff,
    `if ( decayExponent < 0.0 ) return cutoffDistance > 0.0 ? pow( saturate( 1.0 - pow2( lightDistance / cutoffDistance ) ), - decayExponent ) : 1.0;\n\t${falloff}`)
}

interface Placed extends MapLightJson { level: string; world: THREE.Vector3; aim: THREE.Vector3 }

const POINTS = 16
const SPOTS = 12

/**
 * The map's own lights in place of the generic studio rig: a fixed pool of point and spot lights (a fixed count,
 * so materials never recompile) filled with the lights that matter most to the current view, plus the level's
 * sun, the sky light's irradiance and the exposure its unbound post-process volume fixes.
 */
export class MapLightRig {
  readonly group = new THREE.Group()
  /** Display exposure for `renderer.toneMappingExposure`, from the level's EV100; null when the map sets none. */
  exposure: number | null = null
  /** Tuning against the game's own frames: one factor per falloff kind, and for the sky. */
  scale = { exponent: 1, squared: 1, sky: 1, sun: 1 }

  private lights: Placed[] = []
  private readonly points: THREE.PointLight[] = []
  private readonly spots: THREE.SpotLight[] = []
  private readonly sun = new THREE.DirectionalLight()
  private readonly probe = new THREE.LightProbe()
  private sunSource: Placed | null = null
  private skyBase: number[] | null = null
  private lastPos = new THREE.Vector3(Infinity, 0, 0)
  private lastDir = new THREE.Vector3()
  private lastOff = ''
  private loadToken = 0

  constructor() {
    for (let i = 0; i < POINTS; i++) { const l = new THREE.PointLight(0xffffff, 0); this.points.push(l); this.group.add(l) }
    for (let i = 0; i < SPOTS; i++) { const l = new THREE.SpotLight(0xffffff, 0); this.spots.push(l); this.group.add(l, l.target) }
    this.sun.intensity = 0
    this.group.add(this.sun, this.sun.target, this.probe)
    this.probe.intensity = 0
  }

  get count() { return this.lights.length }

  /** Reads the lights of the map and every sublevel, placed with the sublevel's own transform. */
  async load(mapPath: string, overview: WorldOverview, signal?: AbortSignal) {
    const token = ++this.loadToken
    this.lights = []
    this.sunSource = null
    this.skyBase = null
    this.exposure = null
    const levels: { path: string; matrix: THREE.Matrix4 }[] = [{ path: mapPath, matrix: new THREE.Matrix4() }]
    for (const s of overview.streamingLevels) {
      if (s.state !== 'readable' || !s.packagePath) continue
      const m = new THREE.Matrix4().compose(new THREE.Vector3(...s.position), new THREE.Quaternion(...s.rotation), new THREE.Vector3(...s.scale))
      levels.push({ path: s.packagePath, matrix: m })
    }
    for (const lv of levels) {
      const data = await get<MapLightingJson>('world/lights', { path: lv.path }, signal).catch(() => null)
      if (token !== this.loadToken || signal?.aborted) return
      if (!data) continue
      const level = levelKey(lv.path)
      const turn = new THREE.Matrix3().setFromMatrix4(lv.matrix)
      for (const l of data.lights) {
        if (!(l.intensity > 0)) continue
        const placed: Placed = { ...l, level, world: new THREE.Vector3(...l.position).applyMatrix4(lv.matrix), aim: new THREE.Vector3(...l.direction).applyMatrix3(turn).normalize() }
        if (l.kind === 'directional') { this.sunSource ??= placed; continue }
        this.lights.push(placed)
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

  /**
   * Fills the pool with the lights that light the view most: lights on, inside the game's draw distance, ranked
   * by their strength where the camera looks. Re-picks only when the view or the loaded levels change.
   */
  update(camera: THREE.Camera, levelsOff: ReadonlySet<string>, actorShown?: ReadonlyMap<string, boolean>) {
    const pos = camera.getWorldPosition(new THREE.Vector3())
    const dir = camera.getWorldDirection(new THREE.Vector3())
    // The sequence hides some light actors itself (`level|actor` → shown).
    const hiddenActors = new Set([...(actorShown ?? [])].filter(([, shown]) => !shown).map(([key]) => key))
    const off = [...levelsOff].sort().join(',') + '#' + [...hiddenActors].sort().join(',')
    if (pos.distanceTo(this.lastPos) < 0.25 && dir.dot(this.lastDir) > 0.996 && off === this.lastOff) return
    this.lastPos.copy(pos)
    this.lastDir.copy(dir)
    this.lastOff = off
    const focus = pos.clone().addScaledVector(dir, 3)
    const rank = (l: Placed) => {
      if (levelsOff.has(l.level) || hiddenActors.has(`${l.level}|${l.actor.toLowerCase()}`)) return 0
      const fromCamera = l.world.distanceTo(pos)
      if (l.maxDistance > 0 && fromCamera > l.maxDistance) return 0
      const d = Math.min(l.world.distanceTo(focus), fromCamera)
      if (d >= l.range) return 0
      const strength = l.exponent > 0 ? l.intensity * (1 - (d / l.range) ** 2) ** l.exponent : l.intensity / Math.max(d * d, 1)
      return strength * Math.max(l.color[0], l.color[1], l.color[2])
    }
    const pick = (kind: (l: Placed) => boolean, n: number) => this.lights.filter(kind).map((l) => ({ l, r: rank(l) }))
      .filter((x) => x.r > 0).sort((a, b) => b.r - a.r).slice(0, n).map((x) => x.l)
    const points = pick((l) => l.kind === 'point', POINTS)
    const spots = pick((l) => l.kind !== 'point', SPOTS)
    this.points.forEach((light, i) => this.assign(light, points[i]))
    this.spots.forEach((light, i) => this.assign(light, spots[i]))
  }

  private assign(light: THREE.PointLight | THREE.SpotLight, l: Placed | undefined) {
    if (!l) { light.intensity = 0; return }
    light.position.copy(l.world)
    light.color.setRGB(l.color[0], l.color[1], l.color[2])
    light.distance = l.range
    light.decay = l.exponent > 0 ? -l.exponent : 2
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
    this.group.removeFromParent()
    for (const l of [...this.points, ...this.spots, this.sun]) l.dispose()
  }
}

import * as THREE from 'three'
import type { TextureStore } from './textures'
import { NiagaraVfxGroup } from './vfx'

/** A Niagara system a level places itself (confetti, fire, dust), in the scene's space. */
export interface MapEffect { level: string; system: string; matrix: THREE.Matrix4 }

// The systems run as long as the level is loaded, so a scene starts with them already going.
const prewarm = 10
// Farther systems are not simulated or drawn.
const range = 60
// While playing, one effect may spend this long per frame catching up with the clock (ms), shared out over frames.
const catchUpBudgetMs = 4
const frustum = new THREE.Frustum()
const invMat = new THREE.Matrix4()
const projMat = new THREE.Matrix4()
const eye = new THREE.Vector3()
const sphere = new THREE.Sphere()

/** Runs the effects placed in the map's levels, which no sequence drives. */
export class MapEffects {
  readonly group = new THREE.Group()
  private items: { level: string; system: string; place: THREE.Group; vfx: NiagaraVfxGroup }[] = []
  private token = 0
  /** The effects' own clock. A system is simulated step by step, so it only ever runs forward. */
  private clock = prewarm
  private last = 0
  private lastCull = { drawn: 0, frustumCulled: 0, distanceCulled: 0, levelCulled: 0 }

  async load(effects: readonly MapEffect[], textures: TextureStore, signal?: AbortSignal) {
    const token = ++this.token
    this.clear()
    await Promise.all(effects.map(async (effect) => {
      const vfx = await NiagaraVfxGroup.load(effect.system, textures, signal).catch(() => null)
      if (!vfx) return
      if (token !== this.token || signal?.aborted) { vfx.dispose(); return }
      const place = new THREE.Group()
      effect.matrix.decompose(place.position, place.quaternion, place.scale)
      place.add(vfx.group)
      this.group.add(place)
      this.items.push({ level: effect.level, system: effect.system, place, vfx })
    }))
  }

  update(time: number, camera: THREE.Camera, levelsOff: ReadonlySet<string>) {
    // Playing advances it; a seek (or a warm-up visit) does not, or each jump would simulate all the time between.
    const step = time - this.last
    this.last = time
    if (step > 0 && step < 0.5) this.clock += step
    const live = step > 0 && step < 0.5
    camera.updateMatrixWorld(true)
    camera.getWorldPosition(eye)
    invMat.copy(camera.matrixWorld).invert()
    projMat.multiplyMatrices(camera.projectionMatrix, invMat)
    frustum.setFromProjectionMatrix(projMat)
    let drawn = 0, frustumCulled = 0, distanceCulled = 0, levelCulled = 0
    for (const item of this.items) {
      if (levelsOff.has(item.level)) {
        item.place.visible = false
        levelCulled++
        continue
      }
      const dist = item.place.position.distanceTo(eye)
      if (dist >= range) {
        item.place.visible = false
        distanceCulled++
        continue
      }
      const r = item.vfx.boundingRadiusMeters
      if (dist > 10 && !frustum.intersectsSphere(sphere.set(item.place.position, r))) {
        item.place.visible = false
        frustumCulled++
        continue
      }
      item.place.visible = true
      drawn++
      item.vfx.setTime(this.clock, camera, live ? catchUpBudgetMs : undefined)
    }
    this.lastCull = { drawn, frustumCulled, distanceCulled, levelCulled }
  }

  /** For debugging: how many effects were placed and what their emitters simulate on. */
  stats() {
    const targets: Record<string, number> = {}
    for (const item of this.items) for (const e of item.vfx.vm?.program.emitters ?? []) {
      const k = e.simTarget + (e.gpuShader?.hash ? '+shader' : '') + ((e.gpuShader?.dataInterfaces ?? []).some((d) => d.kind === 'unsupported') ? '+unsupportedDI' : '')
      targets[k] = (targets[k] ?? 0) + 1
    }
    let drawn = 0, runnable = 0
    const names: string[] = []
    for (const item of this.items) { const sim = item.vfx.vm; if (!sim) continue; runnable++; const d = new Set([...sim.gpuParticles().keys(), ...sim.gpuShaderData().keys()]); drawn += d.size; for (const n of d) names.push(n) }
    const noVm = this.items.filter((i) => !i.vfx.vm).map((i) => i.system.split('/').pop())
    return { effects: this.items.length, runnable, gpuDrawn: drawn, names, targets, noVm, culling: this.lastCull }
  }

  private clear() {
    for (const item of this.items) { item.place.removeFromParent(); item.vfx.dispose() }
    this.items = []
  }

  dispose() {
    this.token++
    this.clear()
    this.group.removeFromParent()
  }
}

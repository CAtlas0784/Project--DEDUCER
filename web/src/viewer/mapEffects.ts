import * as THREE from 'three'
import type { TextureStore } from './textures'
import { NiagaraVfxGroup } from './vfx'

/** A Niagara system a level places itself (confetti, fire, dust), in the scene's space. */
export interface MapEffect { level: string; system: string; matrix: THREE.Matrix4 }

// The systems run as long as the level is loaded, so a scene starts with them already going.
const prewarm = 10
// Farther systems are not simulated or drawn.
const range = 60

/** Runs the effects placed in the map's levels, which no sequence drives. */
export class MapEffects {
  readonly group = new THREE.Group()
  private items: { level: string; place: THREE.Group; vfx: NiagaraVfxGroup }[] = []
  private token = 0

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
      this.items.push({ level: effect.level, place, vfx })
    }))
  }

  update(time: number, camera: THREE.Camera, levelsOff: ReadonlySet<string>) {
    const eye = camera.getWorldPosition(new THREE.Vector3())
    for (const item of this.items) {
      item.place.visible = !levelsOff.has(item.level) && eye.distanceTo(item.place.position) < range
      if (item.place.visible) item.vfx.setTime(prewarm + time, camera)
    }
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

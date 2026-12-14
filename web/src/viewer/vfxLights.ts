import * as THREE from 'three'

/**
 * The light a particle effect asks for. It is not a three.js light: a scene's light counts are part of every
 * shader program, so a real light that appears or vanishes with its effect recompiles all materials (compiling
 * a cutscene ahead took minutes, and still stalled while playing). `VfxLightPool` shows the strongest ones.
 */
export class EffectLight extends THREE.Object3D {
  readonly color: THREE.Color
  intensity: number
  distance: number

  constructor(color: THREE.Color, intensity: number, distance: number) {
    super()
    this.color = color
    this.intensity = intensity
    this.distance = distance
    all.add(this)
  }

  dispose() {
    all.delete(this)
    this.removeFromParent()
  }
}

const all = new Set<EffectLight>()
const size = 4

/** A fixed number of point lights that stand in for the effects' lights, so the light count never changes. */
export class VfxLightPool {
  readonly group = new THREE.Group()
  private readonly lights = Array.from({ length: size }, () => new THREE.PointLight(0xffffff, 0, 1))
  private readonly frustum = new THREE.Frustum()
  private readonly invMat = new THREE.Matrix4()
  private readonly projMat = new THREE.Matrix4()
  private readonly sphere = new THREE.Sphere()
  private readonly eye = new THREE.Vector3()
  private readonly at = new THREE.Vector3()

  constructor() {
    this.group.add(...this.lights)
  }

  update(scene: THREE.Scene, camera: THREE.Camera) {
    camera.updateMatrixWorld(true)
    camera.getWorldPosition(this.eye)
    this.invMat.copy(camera.matrixWorld).invert()
    this.projMat.multiplyMatrices(camera.projectionMatrix, this.invMat)
    this.frustum.setFromProjectionMatrix(this.projMat)
    const wanted: { light: EffectLight; x: number; y: number; z: number; score: number }[] = []
    for (const light of all) {
      if (light.intensity <= 0) continue
      let node: THREE.Object3D | null = light
      while (node && node.visible && node !== scene) node = node.parent
      if (node !== scene) continue
      light.getWorldPosition(this.at)
      const r = Math.max(light.distance, 2)
      const d2 = this.at.distanceToSquared(this.eye)
      if (d2 > r * r && !this.frustum.intersectsSphere(this.sphere.set(this.at, r))) continue
      wanted.push({ light, x: this.at.x, y: this.at.y, z: this.at.z, score: light.intensity / (1 + d2) })
    }
    wanted.sort((a, b) => b.score - a.score)
    this.lights.forEach((slot, i) => {
      const w = wanted[i]
      slot.intensity = w?.light.intensity ?? 0
      if (!w) return
      slot.position.set(w.x, w.y, w.z)
      slot.color.copy(w.light.color)
      slot.distance = w.light.distance
    })
  }
}

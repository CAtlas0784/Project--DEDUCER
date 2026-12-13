import * as THREE from 'three'
import { getBinary } from '@/lib/api'

type Frame = { time: number; position: Float32Array; normal: Int8Array; index: Uint16Array | Uint32Array }

/**
 * An Unreal geometry cache (animated Alembic mesh) played back: every frame has its own topology, so the buffers are
 * sized for the largest one and a frame is copied in when the time reaches it. Format: `GeometryCacheReader`.
 */
export class GeometryCacheMesh {
  readonly mesh: THREE.Mesh
  readonly duration: number
  readonly localSphere: THREE.Sphere
  private shown = -1
  private readonly frames: Frame[]

  private constructor(frames: Frame[], material: THREE.Material) {
    this.frames = frames
    this.duration = frames[frames.length - 1].time
    let minX = Infinity, minY = Infinity, minZ = Infinity
    let maxX = -Infinity, maxY = -Infinity, maxZ = -Infinity
    for (const f of frames) {
      const p = f.position
      for (let i = 0; i < p.length; i += 3) {
        if (p[i] < minX) minX = p[i]
        if (p[i] > maxX) maxX = p[i]
        if (p[i + 1] < minY) minY = p[i + 1]
        if (p[i + 1] > maxY) maxY = p[i + 1]
        if (p[i + 2] < minZ) minZ = p[i + 2]
        if (p[i + 2] > maxZ) maxZ = p[i + 2]
      }
    }
    const cx = Number.isFinite(minX) ? (minX + maxX) * 0.5 : 0
    const cy = Number.isFinite(minY) ? (minY + maxY) * 0.5 : 0
    const cz = Number.isFinite(minZ) ? (minZ + maxZ) * 0.5 : 0
    const r = Number.isFinite(minX) ? Math.max(0.5, Math.hypot(maxX - minX, maxY - minY, maxZ - minZ) * 0.5) : 1
    this.localSphere = new THREE.Sphere(new THREE.Vector3(cx, cy, cz), r)

    const vertices = Math.max(...frames.map((f) => f.position.length / 3))
    const indices = Math.max(...frames.map((f) => f.index.length))
    const geometry = new THREE.BufferGeometry()
    const position = new THREE.BufferAttribute(new Float32Array(vertices * 3), 3).setUsage(THREE.DynamicDrawUsage)
    const normals = new THREE.InterleavedBuffer(new Int8Array(vertices * 4), 4).setUsage(THREE.DynamicDrawUsage)
    geometry.setAttribute('position', position)
    geometry.setAttribute('normal', new THREE.InterleavedBufferAttribute(normals, 3, 0, true))
    geometry.setIndex(new THREE.BufferAttribute(new Uint32Array(indices), 1).setUsage(THREE.DynamicDrawUsage))
    geometry.boundingSphere = this.localSphere.clone()
    this.mesh = new THREE.Mesh(geometry, material)
    // The bounds change every frame and are not worth recomputing.
    this.mesh.frustumCulled = false
    this.setTime(0)
  }

  worldSphere(out: THREE.Sphere): THREE.Sphere {
    return out.copy(this.localSphere).applyMatrix4(this.mesh.matrixWorld)
  }

  static async load(path: string, material: THREE.Material, signal?: AbortSignal) {
    const buffer = await getBinary('geocache', { path }, signal)
    const view = new DataView(buffer)
    const count = view.getUint32(4, true)
    const frames: Frame[] = []
    let at = 8
    for (let i = 0; i < count; i++) {
      const time = view.getFloat32(at, true), vertices = view.getUint32(at + 4, true), indices = view.getUint32(at + 8, true)
      at += 12
      const position = new Float32Array(buffer, at, vertices * 3)
      at += vertices * 12
      const normal = new Int8Array(buffer, at, vertices * 4)
      at += vertices * 4
      // Some cached vertices have a zero normal (degenerate Alembic points). Normalizing it gives NaN in the lighting, and
      // the blur and bloom passes then spread that NaN over the whole picture (the viewport turned blank or grey).
      for (let v = 0; v < vertices; v++) {
        if (normal[v * 4] === 0 && normal[v * 4 + 1] === 0 && normal[v * 4 + 2] === 0) normal[v * 4 + 1] = 127
      }
      const small = vertices <= 65535
      const index = small ? new Uint16Array(buffer, at, indices) : new Uint32Array(buffer, at, indices)
      at += small ? (indices + (indices % 2)) * 2 : indices * 4
      frames.push({ time, position, normal, index })
    }
    if (!frames.length) throw new Error('empty geometry cache')
    return new GeometryCacheMesh(frames, material)
  }

  /** Shows the last frame at or before `time` seconds, holding the ends. */
  setTime(time: number) {
    let low = 0, high = this.frames.length - 1
    while (low < high) {
      const mid = (low + high + 1) >> 1
      if (this.frames[mid].time <= time + 1e-4) low = mid
      else high = mid - 1
    }
    if (low === this.shown) return
    this.shown = low
    const frame = this.frames[low]
    const geometry = this.mesh.geometry
    const position = geometry.getAttribute('position') as THREE.BufferAttribute
    const normal = geometry.getAttribute('normal') as THREE.InterleavedBufferAttribute
    const index = geometry.index!
    ;(position.array as Float32Array).set(frame.position)
    ;(normal.data.array as Int8Array).set(frame.normal)
    ;(index.array as Uint32Array).set(frame.index)
    position.needsUpdate = normal.data.needsUpdate = index.needsUpdate = true
    geometry.setDrawRange(0, frame.index.length)
  }

  dispose() {
    this.mesh.removeFromParent()
    this.mesh.geometry.dispose()
  }
}

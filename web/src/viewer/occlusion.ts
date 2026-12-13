import * as THREE from 'three'

export interface OccluderEntry {
  geometry: THREE.BufferGeometry
  matrixWorld: THREE.Matrix4
  sphere: THREE.Sphere
}

const WIDTH = 64
const HEIGHT = 36

/**
 * Temporal hysteresis: an object is hidden only after it tested occluded in this many builds in a row (it was last
 * seen this many builds ago), and shown again at once. A test that flips on the 64x36 grid as the camera moves
 * (occluder set, cell edges, coarsest-LOD occluders) otherwise makes the object blink every other frame.
 */
const HIDE_AFTER = 3
const SEEN_SIZE = 1 << 20

const MIP_DIMS: readonly [number, number][] = [
  [WIDTH, HEIGHT],
  [WIDTH >> 1, HEIGHT >> 1],
  [WIDTH >> 2, HEIGHT >> 2],
  [Math.max(1, WIDTH >> 3), Math.max(1, HEIGHT >> 3)],
]

/**
 * Software Hierarchical-Z (Hi-Z) occlusion culler rasterized on a 64x36 buffer with a 4-level max-depth mip pyramid.
 * Renders large opaque single-sided occluder meshes, then tests candidate bounding spheres conservatively so objects
 * behind solid walls or buildings are skipped without popping through doorways or thin gaps.
 */
export class OcclusionCuller {
  private readonly levels = MIP_DIMS.map(([w, h]) => new Float32Array(w * h))
  private readonly invMatrix = new THREE.Matrix4()
  private readonly projScreen = new THREE.Matrix4()
  private readonly mvp = new THREE.Matrix4()
  private readonly nearPt = new THREE.Vector3()
  private readonly dir = new THREE.Vector3()
  private clipBuf = new Float32Array(256 * 4)
  /** Counts `build` calls; starts above `HIDE_AFTER` so objects never seen count as long hidden. */
  private buildIndex = 16
  /** Hash of (centre, radius) to the build in which the object last tested visible. Collisions only delay hiding. */
  private seen: Uint32Array | null = null
  /** The projection's depth terms, for turning a stored NDC depth back into metres; `perspective` false for others. */
  private perspective = false
  private p10 = 0
  private p14 = 0

  occludersDrawn = 0
  occluderTris = 0
  coveredPixels = 0

  build(
    camera: THREE.Camera,
    cameraPos: THREE.Vector3,
    frustum: THREE.Frustum,
    occluders: readonly OccluderEntry[],
    maxOccluders = 48,
    maxTriangles = 8000,
  ) {
    this.occludersDrawn = 0
    this.occluderTris = 0
    this.coveredPixels = 0
    this.buildIndex++
    const proj = camera instanceof THREE.PerspectiveCamera ? camera.projectionMatrix.elements : null
    this.perspective = proj !== null && proj[11] === -1
    if (proj) { this.p10 = proj[10]; this.p14 = proj[14] }
    const l0 = this.levels[0]
    l0.fill(1.0)

    if (!occluders.length) {
      this.buildMipPyramid()
      return
    }

    camera.updateMatrixWorld(true)
    this.invMatrix.copy(camera.matrixWorld).invert()
    this.projScreen.multiplyMatrices(camera.projectionMatrix, this.invMatrix)

    const ranked: { entry: OccluderEntry; score: number }[] = []
    for (const entry of occluders) {
      const sp = entry.sphere
      const d = Math.max(0, sp.center.distanceTo(cameraPos) - sp.radius)
      if (d > 160) continue
      if (!frustum.intersectsSphere(sp)) continue
      const posAttr = entry.geometry.getAttribute('position')
      if (!posAttr || posAttr.count < 3) continue
      const idx = entry.geometry.index
      const triCount = idx ? Math.floor(idx.count / 3) : Math.floor(posAttr.count / 3)
      if (triCount <= 0 || triCount > 2500) continue
      ranked.push({ entry, score: sp.radius / Math.max(1, d) })
    }
    ranked.sort((a, b) => b.score - a.score)

    let triBudget = maxTriangles
    const limit = Math.min(maxOccluders, ranked.length)
    for (let i = 0; i < limit; i++) {
      const { entry } = ranked[i]
      const posAttr = entry.geometry.getAttribute('position') as THREE.BufferAttribute
      const idx = entry.geometry.index
      const triCount = idx ? Math.floor(idx.count / 3) : Math.floor(posAttr.count / 3)
      if (triCount > triBudget) continue

      const vCount = posAttr.count
      if (this.clipBuf.length < vCount * 4) {
        this.clipBuf = new Float32Array(Math.max(vCount * 4, this.clipBuf.length * 2))
      }

      this.mvp.multiplyMatrices(this.projScreen, entry.matrixWorld)
      const me = this.mvp.elements
      const posArr = posAttr.array as ArrayLike<number>
      const itemSize = posAttr.itemSize
      const cb = this.clipBuf
      for (let v = 0; v < vCount; v++) {
        const vo = v * itemSize
        const vx = posArr[vo]
        const vy = posArr[vo + 1]
        const vz = posArr[vo + 2]
        const co = v * 4
        cb[co] = me[0] * vx + me[4] * vy + me[8] * vz + me[12]
        cb[co + 1] = me[1] * vx + me[5] * vy + me[9] * vz + me[13]
        cb[co + 2] = me[2] * vx + me[6] * vy + me[10] * vz + me[14]
        cb[co + 3] = me[3] * vx + me[7] * vy + me[11] * vz + me[15]
      }

      const idxArr = idx ? (idx.array as ArrayLike<number>) : null
      for (let t = 0; t < triCount; t++) {
        const i0 = idxArr ? idxArr[t * 3] : t * 3
        const i1 = idxArr ? idxArr[t * 3 + 1] : t * 3 + 1
        const i2 = idxArr ? idxArr[t * 3 + 2] : t * 3 + 2
        const c0 = i0 * 4
        const c1 = i1 * 4
        const c2 = i2 * 4
        const w0 = cb[c0 + 3]
        const w1 = cb[c1 + 3]
        const w2 = cb[c2 + 3]
        if (w0 <= 0.1 || w1 <= 0.1 || w2 <= 0.1) continue

        const inv0 = 1 / w0
        const inv1 = 1 / w1
        const inv2 = 1 / w2
        const sx0 = (cb[c0] * inv0 * 0.5 + 0.5) * WIDTH
        const sy0 = (0.5 - cb[c0 + 1] * inv0 * 0.5) * HEIGHT
        const z0 = cb[c0 + 2] * inv0 * 0.5 + 0.5

        const sx1 = (cb[c1] * inv1 * 0.5 + 0.5) * WIDTH
        const sy1 = (0.5 - cb[c1 + 1] * inv1 * 0.5) * HEIGHT
        const z1 = cb[c1 + 2] * inv1 * 0.5 + 0.5

        const sx2 = (cb[c2] * inv2 * 0.5 + 0.5) * WIDTH
        const sy2 = (0.5 - cb[c2 + 1] * inv2 * 0.5) * HEIGHT
        const z2 = cb[c2 + 2] * inv2 * 0.5 + 0.5

        // With sy pointing down, CCW front-facing triangles in NDC have negative 2D signed area.
        const area = (sx1 - sx0) * (sy2 - sy0) - (sy1 - sy0) * (sx2 - sx0)
        if (area >= -0.25) continue

        const minX = Math.max(0, Math.floor(Math.min(sx0, sx1, sx2)))
        const maxX = Math.min(WIDTH - 1, Math.floor(Math.max(sx0, sx1, sx2)))
        const minY = Math.max(0, Math.floor(Math.min(sy0, sy1, sy2)))
        const maxY = Math.min(HEIGHT - 1, Math.floor(Math.max(sy0, sy1, sy2)))
        if (minX > maxX || minY > maxY) continue

        const invArea = 1 / area
        for (let py = minY; py <= maxY; py++) {
          const cy = py + 0.5
          const row = py * WIDTH
          for (let px = minX; px <= maxX; px++) {
            const cx = px + 0.5
            // Because area < 0, points inside the front-facing triangle have all negative edge cross products.
            const e0 = (sx2 - sx1) * (cy - sy1) - (sy2 - sy1) * (cx - sx1)
            if (e0 > 0) continue
            const e1 = (sx0 - sx2) * (cy - sy2) - (sy0 - sy2) * (cx - sx2)
            if (e1 > 0) continue
            const e2 = (sx1 - sx0) * (cy - sy0) - (sy1 - sy0) * (cx - sx0)
            if (e2 > 0) continue

            const b0 = e0 * invArea
            const b1 = e1 * invArea
            const b2 = e2 * invArea
            const z = Math.min(1, Math.max(0, b0 * z0 + b1 * z1 + b2 * z2))
            const idxPx = row + px
            if (z < l0[idxPx]) l0[idxPx] = z
          }
        }
      }

      this.occludersDrawn++
      this.occluderTris += triCount
      triBudget -= triCount
      if (triBudget <= 0) break
    }

    for (let i = 0; i < l0.length; i++) if (l0[i] < 1.0) this.coveredPixels++
    this.buildMipPyramid()
  }

  private buildMipPyramid() {
    for (let lvl = 1; lvl < MIP_DIMS.length; lvl++) {
      const [pw, ph] = MIP_DIMS[lvl - 1]
      const [cw, ch] = MIP_DIMS[lvl]
      const prev = this.levels[lvl - 1]
      const curr = this.levels[lvl]
      for (let y = 0; y < ch; y++) {
        const y0 = y * 2
        const y1 = Math.min(ph - 1, y0 + 1)
        const y2 = y === ch - 1 && ph > ch * 2 ? ph - 1 : y1
        for (let x = 0; x < cw; x++) {
          const x0 = x * 2
          const x1 = Math.min(pw - 1, x0 + 1)
          const x2 = x === cw - 1 && pw > cw * 2 ? pw - 1 : x1
          let m = Math.max(prev[y0 * pw + x0], prev[y0 * pw + x1], prev[y1 * pw + x0], prev[y1 * pw + x1])
          if (x2 !== x1) m = Math.max(m, prev[y0 * pw + x2], prev[y1 * pw + x2])
          if (y2 !== y1) m = Math.max(m, prev[y2 * pw + x0], prev[y2 * pw + x1], prev[y2 * pw + x2])
          curr[y * cw + x] = m
        }
      }
    }
  }

  /**
   * Whether the sphere is hidden behind the occluders drawn by the last `build`. A sphere that tests occluded is
   * reported hidden only once it has done so in `HIDE_AFTER` builds running; one that tests visible shows at once.
   */
  isSphereOccluded(center: THREE.Vector3, radius: number, cameraPos: THREE.Vector3): boolean {
    if (this.occludersDrawn === 0) return false
    const seen = (this.seen ??= new Uint32Array(SEEN_SIZE))
    let h = Math.imul(Math.round(center.x * 100), 73856093) ^ Math.imul(Math.round(center.y * 100), 19349663)
      ^ Math.imul(Math.round(center.z * 100), 83492791) ^ Math.imul(Math.round(radius * 100), 40503)
    h ^= h >>> 15
    h = Math.imul(h, 2246822519)
    h ^= h >>> 13
    const slot = h & (SEEN_SIZE - 1)
    if (!this.testSphere(center, radius, cameraPos)) {
      seen[slot] = this.buildIndex
      return false
    }
    return this.buildIndex - seen[slot] >= HIDE_AFTER
  }

  private testSphere(center: THREE.Vector3, radius: number, cameraPos: THREE.Vector3): boolean {
    const dist = center.distanceTo(cameraPos)
    if (dist - radius <= 12) return false

    this.dir.subVectors(center, cameraPos).divideScalar(dist)
    this.nearPt.copy(center).addScaledVector(this.dir, -radius)

    const pe = this.projScreen.elements
    const nx = this.nearPt.x, ny = this.nearPt.y, nz = this.nearPt.z
    const nw = pe[3] * nx + pe[7] * ny + pe[11] * nz + pe[15]
    if (nw <= 0.1) return false
    const nearestZ = ((pe[2] * nx + pe[6] * ny + pe[10] * nz + pe[14]) / nw) * 0.5 + 0.5
    if (nearestZ <= 0) return false

    let minX = Infinity, maxX = -Infinity, minY = Infinity, maxY = -Infinity
    for (let mask = 0; mask < 8; mask++) {
      const cx = center.x + (mask & 1 ? radius : -radius)
      const cy = center.y + (mask & 2 ? radius : -radius)
      const cz = center.z + (mask & 4 ? radius : -radius)
      const w = pe[3] * cx + pe[7] * cy + pe[11] * cz + pe[15]
      if (w <= 0.1) return false
      const invW = 1 / w
      const sx = ((pe[0] * cx + pe[4] * cy + pe[8] * cz + pe[12]) * invW * 0.5 + 0.5) * WIDTH
      const sy = (0.5 - ((pe[1] * cx + pe[5] * cy + pe[9] * cz + pe[13]) * invW * 0.5)) * HEIGHT
      if (sx < minX) minX = sx
      if (sx > maxX) maxX = sx
      if (sy < minY) minY = sy
      if (sy > maxY) maxY = sy
    }

    const x0 = Math.max(0, Math.floor(minX) - 1)
    const x1 = Math.min(WIDTH - 1, Math.floor(maxX) + 1)
    const y0 = Math.max(0, Math.floor(minY) - 1)
    const y1 = Math.min(HEIGHT - 1, Math.floor(maxY) + 1)
    if (x0 > x1 || y0 > y1) return false

    if ((x1 - x0 + 1) * (y1 - y0 + 1) > WIDTH * HEIGHT * 0.55) return false

    let lvl = 0
    while (lvl < MIP_DIMS.length - 1 && ((x1 >> lvl) - (x0 >> lvl) > 3 || (y1 >> lvl) - (y0 >> lvl) > 3)) {
      lvl++
    }

    const [lw, lh] = MIP_DIMS[lvl]
    const buf = this.levels[lvl]
    const lx0 = Math.max(0, Math.min(lw - 1, x0 >> lvl))
    const lx1 = Math.max(0, Math.min(lw - 1, x1 >> lvl))
    const ly0 = Math.max(0, Math.min(lh - 1, y0 >> lvl))
    const ly1 = Math.max(0, Math.min(lh - 1, y1 >> lvl))

    let maxZ = 0
    for (let y = ly0; y <= ly1; y++) {
      const row = y * lw
      for (let x = lx0; x <= lx1; x++) {
        const z = buf[row + x]
        if (z > maxZ) maxZ = z
      }
    }
    if (this.perspective) {
      // Compare in metres, so the margin does not depend on the camera's near plane: an NDC margin means 2.5 m at
      // 50 m with near 0.02 but 0.1 m with near 0.5. depth = P14 / (ndc + P10), the far plane where nothing is drawn.
      const denom = (maxZ * 2 - 1) + this.p10
      if (!(denom < -1e-9)) return false
      const farthest = this.p14 / denom
      const wCentre = pe[3] * center.x + pe[7] * center.y + pe[11] * center.z + pe[15]
      return Math.min(nw, wCentre - radius) > farthest + Math.max(0.5, 0.02 * farthest)
    }
    const bias = Math.max(2e-5, (1 - maxZ) * 0.02)
    return nearestZ > maxZ + bias
  }
}

import * as THREE from 'three'
import { getBinary, url, ApiError } from '@/lib/api'
import { Container, type TextureJson } from './binary'

type Mip = { data?: Uint8Array; width: number; height: number }

/** One loaded texture: what the memory budget needs to know about it. */
interface Entry {
  key: string
  path: string
  srgb: boolean
  store: TextureStore
  texture: THREE.Texture
  /** Largest side of the full-size texture; the host reports it when it sent a smaller one. */
  full: number
  /** Largest side of the top mip that is on the GPU now. */
  level: number
  /** Cap the store allows (0 = none). */
  allowed: number
  bytes: number
  /** The smallest mips, kept on the CPU (a few KB) so an evicted texture shows a blurry picture instead of black. */
  tail: Mip[] | null
  /** Arrays, PNGs and single-level textures cannot change size. */
  fixed: boolean
  lastSeen: number
  want: number
  discovered: boolean
  born: number
  busy: boolean
}

const TAIL = 128
const mipBytes = (mips: Mip[], format: string, layers: number) => {
  let sum = 0
  for (const m of mips) {
    const px = m.width * m.height
    sum += format === 'rgba8' ? px * 4 : format === 'bc1' || format === 'bc4' ? Math.ceil(m.width / 4) * Math.ceil(m.height / 4) * 8 : Math.ceil(m.width / 4) * Math.ceil(m.height / 4) * 16
  }
  return sum * layers
}
const pow2 = (n: number) => 2 ** Math.ceil(Math.log2(Math.max(1, n)))

/** The memory policy is global (one budget for every store and the one GPU). Policy 'off' keeps the old behaviour. */
export const textureMemory = {
  get on() { try { return localStorage.getItem('deducerTexPolicy') !== 'off' } catch { return true } },
  get budgetMB() { try { return Number(localStorage.getItem('deducerTexBudgetMB')) || 1200 } catch { return 1200 } },
  initialCap: 512,
  /** Pixels of screen the texture should cover per UV unit: 2 keeps tiled and cropped UVs sharp. */
  density: 2,
  entries: new Map<THREE.Texture, Entry>(),
  frame: 0,
  holdFull: 0,
  tickMs: 0,
  evictions: 0,
  upgrades: 0,
  lastScene: null as THREE.Object3D | null,
  lastCamera: null as THREE.Camera | null,
  lastHeight: 1080,
  stats() {
    let gpu = 0, full = 0, evicted = 0, fixed = 0
    for (const e of this.entries.values()) {
      gpu += e.bytes
      if (e.level >= e.full) full++
      else if (e.level <= TAIL) evicted++
      if (e.fixed) fixed++
    }
    return { textures: this.entries.size, gpuMB: Math.round(gpu / 1048576), atFull: full, atTail: evicted, fixed, evictions: this.evictions, upgrades: this.upgrades, tickMs: Math.round(this.tickMs * 100) / 100 }
  },
  /** Called every frame; does its work every 10th. Marks the textures of visible meshes, upgrades the ones that need more, evicts the idle ones past the budget. */
  tick(scene: THREE.Object3D, camera: THREE.Camera, viewHeight: number) {
    this.lastScene = scene; this.lastCamera = camera; this.lastHeight = viewHeight
    if (++this.frame % 15 !== 0 || !this.on || !this.entries.size) return
    this.pass(scene, camera, viewHeight)
  },
  /** The textures a material holds (maps, uniforms of patched shaders). Scanning every key is slow, so the answer is kept for a while. */
  materialCache: new WeakMap<THREE.Material, { at: number; textures: THREE.Texture[] }>(),
  texturesOf(material: THREE.Material, frame: number): THREE.Texture[] {
    const cached = this.materialCache.get(material)
    if (cached && frame - cached.at < 300) return cached.textures
    const found = new Set<THREE.Texture>()
    const scan = (object: object) => {
      for (const key in object) { const v = (object as Record<string, unknown>)[key]; if (v && (v as THREE.Texture).isTexture) found.add(v as THREE.Texture) }
    }
    scan(material)
    const uniforms = (material as THREE.ShaderMaterial).uniforms
    if (uniforms) for (const key in uniforms) { const v = uniforms[key]?.value; if (v && (v as THREE.Texture).isTexture) found.add(v) }
    const through = material.userData?.seeThrough as THREE.Material | undefined
    if (through) scan(through)
    const textures = [...found].filter((t) => this.entries.has(t))
    this.materialCache.set(material, { at: frame, textures })
    return textures
  },
  pass(scene: THREE.Object3D, camera: THREE.Camera, viewHeight: number) {
    const t0 = performance.now()
    const frame = this.frame
    camera.updateMatrixWorld()
    const frustum = new THREE.Frustum().setFromProjectionMatrix(new THREE.Matrix4().multiplyMatrices(camera.projectionMatrix, camera.matrixWorldInverse))
    const camPos = new THREE.Vector3().setFromMatrixPosition(camera.matrixWorld)
    const persp = camera as THREE.PerspectiveCamera
    const projScale = persp.isPerspectiveCamera ? viewHeight / (2 * Math.tan(THREE.MathUtils.degToRad(persp.fov) / 2)) : viewHeight
    const sphere = new THREE.Sphere()
    const seen = new Set<Entry>()
    const touch = (value: unknown, px: number, visible: boolean) => {
      const e = value && (value as THREE.Texture).isTexture ? this.entries.get(value as THREE.Texture) : undefined
      if (!e) return
      e.discovered = true
      if (!visible) return
      if (!seen.has(e)) { seen.add(e); e.want = 0 }
      e.lastSeen = frame
      if (px > e.want) e.want = px
    }
    const visit = (node: THREE.Object3D, parentVisible: boolean) => {
      const visible = parentVisible && node.visible
      const mesh = node as THREE.Mesh
      if (mesh.isMesh || (node as THREE.Points).isPoints || (node as THREE.Line).isLine) {
        let px = 0
        let onScreen = visible
        if (visible) {
          const geometry = mesh.geometry
          if (!geometry.boundingSphere) geometry.computeBoundingSphere()
          if (geometry.boundingSphere) {
            sphere.copy(geometry.boundingSphere).applyMatrix4(node.matrixWorld)
            if (!(mesh as THREE.InstancedMesh).isInstancedMesh && !frustum.intersectsSphere(sphere)) onScreen = false
            else {
              const distance = Math.max(sphere.center.distanceTo(camPos) - sphere.radius, sphere.radius * 0.05, 0.01)
              px = (2 * sphere.radius * projScale) / distance
            }
          } else px = 4096
        }
        const materials = Array.isArray(mesh.material) ? mesh.material : [mesh.material]
        for (const material of materials) {
          if (!material) continue
          for (const texture of this.texturesOf(material, frame)) touch(texture, px, onScreen)
        }
      }
      for (const child of node.children) visit(child, visible)
    }
    visit(scene, true)
    // Upgrades first: what is on screen and sharper than what the GPU holds.
    let started = 0
    let total = 0
    for (const e of this.entries.values()) total += e.bytes
    for (const e of this.entries.values()) {
      if (e.fixed || e.busy || e.store.isDisposed) continue
      const cap = e.allowed > 0 ? Math.min(e.full, e.allowed) : e.full
      // A texture no mesh ever referenced is used by a shader the scan cannot see: give it its full size and keep it.
      if (!e.discovered && frame - e.born >= 45) { if (e.level < cap) { e.want = Number.POSITIVE_INFINITY; e.lastSeen = frame } continue }
      if (e.lastSeen !== frame) continue
      const target = this.holdFull > 0 ? cap : Math.min(cap, Math.max(TAIL * 2, pow2(e.want * this.density)))
      if (target > e.level && started < 3) { started++; void e.store.resize(e, target) }
    }
    // Budget: evict the idle ones, oldest first.
    const budget = this.budgetMB * 1048576
    if (total > budget && this.holdFull === 0) {
      const idle = [...this.entries.values()].filter((e) => !e.fixed && !e.busy && e.level > TAIL && e.discovered && frame - e.lastSeen >= 45).sort((a, b) => a.lastSeen - b.lastSeen)
      for (const e of idle) {
        if (total <= budget * 0.9) break
        total -= e.bytes
        e.store.evict(e)
        this.evictions++
      }
    }
    this.tickMs = performance.now() - t0
  },
  /** Export and recording must not see a blurry first frame: raise everything to full size and stop evicting until released. */
  async hold() {
    this.holdFull++
    for (let guard = 0; guard < 600; guard++) {
      let pending = 0
      for (const e of this.entries.values()) {
        if (e.fixed || e.store.isDisposed) continue
        const cap = e.allowed > 0 ? Math.min(e.full, e.allowed) : e.full
        if (e.busy) { pending++; continue }
        if (e.level < cap) { pending++; void e.store.resize(e, cap) }
      }
      if (!pending) break
      await new Promise((r) => setTimeout(r, 50))
    }
    return () => { this.holdFull-- }
  },
}

/** Loads DTEX textures once per path and owns their GPU memory. */
export class TextureStore {
  private items = new Map<string, Promise<THREE.Texture | null>>()
  private disposed = false
  private active = 0
  private queue: (() => void)[] = []
  readonly failed = new Map<string, string>()
  private renderer: THREE.WebGLRenderer
  private maxSize: number

  constructor(renderer: THREE.WebGLRenderer, maxSize = 2048) {
    this.renderer = renderer
    this.maxSize = maxSize
  }

  get isDisposed() { return this.disposed }

  private async gate<T>(fn: () => Promise<T>): Promise<T> {
    if (this.active >= 6) await new Promise<void>((r) => this.queue.push(r))
    this.active++
    try { return await fn() }
    finally { this.active--; this.queue.shift()?.() }
  }

  load(path: string, srgb: boolean) {
    const key = `${path}|${srgb}`
    let item = this.items.get(key)
    if (!item) this.items.set(key, (item = this.gate(() => (this.disposed ? Promise.resolve(null) : this.fetch(path, srgb)))))
    return item
  }

  private async fetch(path: string, srgb: boolean): Promise<THREE.Texture | null> {
    try {
      // With the memory policy on, a texture starts small and grows when a visible mesh needs more (textureMemory.tick).
      const cap = textureMemory.on && textureMemory.holdFull === 0 ? (this.maxSize > 0 ? Math.min(this.maxSize, textureMemory.initialCap) : textureMemory.initialCap) : this.maxSize
      const read = await this.read(path, srgb, cap).catch((error) => {
        // 422: a format the DTEX route cannot send. The PNG route decodes it on the host.
        if (error instanceof ApiError && error.status === 422) return null
        throw error
      })
      const texture = read ? this.build(read) : await this.png(path)
      texture.colorSpace = srgb ? THREE.SRGBColorSpace : THREE.NoColorSpace
      texture.wrapS = texture.wrapT = THREE.RepeatWrapping
      texture.anisotropy = Math.min(16, this.renderer.capabilities.getMaxAnisotropy())
      texture.needsUpdate = true
      if (this.disposed) { texture.dispose(); return null }
      this.renderer.initTexture(texture)
      const image = texture.image as { data?: unknown; width?: number; height?: number } | undefined
      const entry: Entry = {
        key: `${path}|${srgb}`, path, srgb, store: this, texture, full: 0, level: 0, allowed: this.maxSize, bytes: 0, tail: null, fixed: true,
        lastSeen: 0, want: 0, discovered: false, born: textureMemory.frame, busy: false,
      }
      if (read) {
        const top = read.mips[0]
        entry.level = Math.max(top.width, top.height)
        entry.full = Math.max(read.json.fullWidth ?? top.width, read.json.fullHeight ?? top.height)
        entry.bytes = mipBytes(read.mips, read.json.format, read.layers)
        entry.fixed = read.layers > 1 || read.mips.length <= 1
        if (!entry.fixed) entry.tail = read.mips.filter((m) => Math.max(m.width, m.height) <= TAIL).map((m) => ({ ...m, data: m.data!.slice() }))
        if (read.layers > 1 || read.mips.length <= 1) entry.bytes = Math.round(entry.bytes * (read.mips.length <= 1 && read.json.format === 'rgba8' ? 4 / 3 : 1))
      } else {
        entry.level = entry.full = Math.max(image?.width ?? 0, image?.height ?? 0)
        entry.bytes = Math.round((image?.width ?? 0) * (image?.height ?? 0) * 4 * 1.33)
      }
      if (textureMemory.on) textureMemory.entries.set(texture, entry)
      else textureMemory.entries.set(texture, { ...entry, fixed: true })
      this.strip(texture)
      return texture
    } catch (error) {
      this.failed.set(path, error instanceof Error ? error.message : String(error))
      return null
    }
  }

  /** Mipmaps are on the GPU now; drop CPU slices so they stop pinning the DTEX ArrayBuffer. */
  private strip(texture: THREE.Texture) {
    for (const mip of texture.mipmaps as { data?: Uint8Array; width: number; height: number }[]) if (Math.max(mip.width, mip.height) > TAIL) mip.data = undefined
    const image = texture.image as { data?: unknown } | undefined
    if (image && 'data' in image) image.data = undefined
  }

  private async read(path: string, srgb: boolean, cap: number) {
    const file = new Container<TextureJson>(await getBinary('texture', { path, maxSize: cap }), 'DTEX')
    const { json } = file
    const mips: Mip[] = json.mips.map((m) => ({ data: file.bytes(m.offset, m.length), width: m.width, height: m.height }))
    const layers = json.layers ?? 1
    if (json.format === 'rgba8') return { json, mips, layers, format: null as THREE.CompressedPixelFormat | null }
    const ext = this.renderer.extensions
    const s3tc = ext.has('WEBGL_compressed_texture_s3tc') && (!srgb || ext.has('WEBGL_compressed_texture_s3tc_srgb'))
    const rgtc = ext.has('EXT_texture_compression_rgtc') && !srgb
    const bptc = ext.has('EXT_texture_compression_bptc')
    const formats: Record<string, [THREE.CompressedPixelFormat, boolean]> = {
      bc1: [THREE.RGBA_S3TC_DXT1_Format, s3tc], bc3: [THREE.RGBA_S3TC_DXT5_Format, s3tc],
      bc4: [THREE.RED_RGTC1_Format, rgtc], bc5: [THREE.RED_GREEN_RGTC2_Format, rgtc],
      bc6h: [THREE.RGB_BPTC_UNSIGNED_Format, bptc], bc7: [THREE.RGBA_BPTC_Format, bptc],
    }
    const [format, supported] = formats[json.format]
    // WebGL needs the top level to be a whole number of blocks; otherwise ask the host for a PNG (one slice only).
    if (!supported || json.width % 4 || json.height % 4) return null
    return { json, mips, layers, format }
  }

  private build(read: NonNullable<Awaited<ReturnType<TextureStore['read']>>>): THREE.Texture {
    const { json, mips, layers, format } = read
    if (!format) {
      if (layers > 1) {
        const texture = new THREE.DataArrayTexture(mips[0].data, json.width, json.height, layers)
        texture.generateMipmaps = true
        texture.magFilter = THREE.LinearFilter
        texture.minFilter = THREE.LinearMipmapLinearFilter
        return texture
      }
      const texture = new THREE.DataTexture(mips[0].data, json.width, json.height, THREE.RGBAFormat)
      if (mips.length > 1) texture.mipmaps = mips as unknown as typeof texture.mipmaps
      else texture.generateMipmaps = true
      texture.magFilter = THREE.LinearFilter
      texture.minFilter = THREE.LinearMipmapLinearFilter
      return texture
    }
    const texture = layers > 1
      ? new THREE.CompressedArrayTexture(mips as unknown as THREE.CompressedTextureMipmap[], json.width, json.height, layers, format)
      : new THREE.CompressedTexture(mips as unknown as THREE.CompressedTextureMipmap[], json.width, json.height, format)
    texture.magFilter = THREE.LinearFilter
    texture.minFilter = mips.length > 1 ? THREE.LinearMipmapLinearFilter : THREE.LinearFilter
    return texture
  }

  /** Swaps the pictures of an existing texture (the materials keep pointing at the same object) and re-uploads. */
  private swap(e: Entry, mips: Mip[], upload: boolean) {
    const texture = e.texture
    const top = mips[0]
    texture.mipmaps = mips as unknown as typeof texture.mipmaps
    texture.image = (texture as THREE.DataTexture).isDataTexture ? { data: top.data, width: top.width, height: top.height } : { width: top.width, height: top.height }
    texture.dispose()
    texture.needsUpdate = true
    if (upload) this.renderer.initTexture(texture)
    e.level = Math.max(top.width, top.height)
  }

  async resize(e: Entry, target: number) {
    if (e.busy || e.fixed || this.disposed) return
    e.busy = true
    try {
      const read = await this.read(e.path, e.srgb, target)
      if (!read || this.disposed || read.layers > 1 || read.mips.length <= 1) return
      this.swap(e, read.mips, true)
      e.bytes = mipBytes(read.mips, read.json.format, 1)
      this.strip(e.texture)
      textureMemory.upgrades++
    } catch { /* keep what is on the GPU */ } finally { e.busy = false }
  }

  /** Frees the GPU copy except for the small mips kept on the CPU. */
  evict(e: Entry) {
    if (!e.tail || e.fixed || this.disposed) return
    this.swap(e, e.tail, false)
    e.bytes = mipBytes(e.tail, (e.texture as THREE.CompressedTexture).isCompressedTexture ? 'bc7' : 'rgba8', 1)
  }

  private async png(path: string) {
    const texture: THREE.Texture = await new THREE.TextureLoader().loadAsync(url('texture.png', { path, ...(this.maxSize ? { maxSize: this.maxSize } : {}) }))
    texture.flipY = false
    return texture
  }

  dispose() {
    this.disposed = true
    while (this.queue.length) this.queue.shift()?.()
    for (const item of this.items.values()) item.then((t) => { if (t) { textureMemory.entries.delete(t); t.dispose() } })
    this.items.clear()
  }
}

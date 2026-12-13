import * as THREE from 'three'
import { getBinary, url, ApiError } from '@/lib/api'
import { Container, type TextureJson } from './binary'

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
      const texture = (await this.native(path, srgb).catch((error) => {
        // 422: a format the DTEX route cannot send. The PNG route decodes it on the host.
        if (error instanceof ApiError && error.status === 422) return null
        throw error
      })) ?? (await this.png(path))
      texture.colorSpace = srgb ? THREE.SRGBColorSpace : THREE.NoColorSpace
      texture.wrapS = texture.wrapT = THREE.RepeatWrapping
      texture.anisotropy = Math.min(16, this.renderer.capabilities.getMaxAnisotropy())
      texture.needsUpdate = true
      if (this.disposed) { texture.dispose(); return null }
      this.renderer.initTexture(texture)
      // Mipmaps are on the GPU now; drop CPU slices so they stop pinning the DTEX ArrayBuffer.
      for (const mip of texture.mipmaps as { data?: Uint8Array }[]) mip.data = undefined
      const image = texture.image as { data?: unknown } | undefined
      if (image && 'data' in image) image.data = undefined
      return texture
    } catch (error) {
      this.failed.set(path, error instanceof Error ? error.message : String(error))
      return null
    }
  }

  private async native(path: string, srgb: boolean): Promise<THREE.Texture | null> {
    const file = new Container<TextureJson>(await getBinary('texture', { path, maxSize: this.maxSize }), 'DTEX')
    const { json } = file
    const mips = json.mips.map((m) => ({ data: file.bytes(m.offset, m.length), width: m.width, height: m.height }))
    const layers = json.layers ?? 1
    if (json.format === 'rgba8' && layers > 1) {
      const texture = new THREE.DataArrayTexture(mips[0].data, json.width, json.height, layers)
      texture.generateMipmaps = true
      texture.magFilter = THREE.LinearFilter
      texture.minFilter = THREE.LinearMipmapLinearFilter
      return texture
    }
    if (json.format === 'rgba8') {
      const texture = new THREE.DataTexture(mips[0].data, json.width, json.height, THREE.RGBAFormat)
      if (mips.length > 1) texture.mipmaps = mips as unknown as typeof texture.mipmaps
      else texture.generateMipmaps = true
      texture.magFilter = THREE.LinearFilter
      texture.minFilter = THREE.LinearMipmapLinearFilter
      return texture
    }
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
    const texture = layers > 1
      ? new THREE.CompressedArrayTexture(mips as unknown as THREE.CompressedTextureMipmap[], json.width, json.height, layers, format)
      : new THREE.CompressedTexture(mips as unknown as THREE.CompressedTextureMipmap[], json.width, json.height, format)
    texture.magFilter = THREE.LinearFilter
    texture.minFilter = mips.length > 1 ? THREE.LinearMipmapLinearFilter : THREE.LinearFilter
    return texture
  }

  private async png(path: string) {
    const texture: THREE.Texture = await new THREE.TextureLoader().loadAsync(url('texture.png', { path, ...(this.maxSize ? { maxSize: this.maxSize } : {}) }))
    texture.flipY = false
    return texture
  }

  dispose() {
    this.disposed = true
    while (this.queue.length) this.queue.shift()?.()
    for (const item of this.items.values()) item.then((t) => t?.dispose())
    this.items.clear()
  }
}

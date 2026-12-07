import * as THREE from 'three'
import { FullScreenQuad, Pass } from 'three/examples/jsm/postprocessing/Pass.js'
import { TextureStore } from './textures'

/** A shot's post-process (`camera.userData.post`): bloom and vignette intensity, and the game's gradient overlays. */
export interface PostSettings {
  bloom: number
  vignette: number
  para: { texture: string; color: number[]; angle: number; offset: number[]; scale: number[] }[]
}

const layers = [0, 1, 2]

/**
 * The picture's last step, on the tone-mapped image: the gradient overlays, then the vignette. The vignette is
 * Unreal's formula; how the game places an overlay is compiled into its shader, so rotation, offset and scale are
 * applied to the screen coordinates about the centre.
 */
export class GradePass extends Pass {
  private textures: TextureStore
  private loaded = new Map<string, THREE.Texture | null>()
  private material: THREE.ShaderMaterial
  private quad: FullScreenQuad

  constructor(renderer: THREE.WebGLRenderer) {
    super()
    this.textures = new TextureStore(renderer, 512)
    const uniforms: Record<string, THREE.IUniform> = { tDiffuse: { value: null }, vignette: { value: 0 }, aspect: { value: 1 } }
    for (const i of layers) {
      uniforms[`map${i}`] = { value: null }
      uniforms[`color${i}`] = { value: new THREE.Vector3() }
      // cos, sin, offset x, offset y — and the scale.
      uniforms[`place${i}`] = { value: new THREE.Vector4(1, 0, 0, 0) }
      uniforms[`size${i}`] = { value: new THREE.Vector2(1, 1) }
    }
    this.material = new THREE.ShaderMaterial({
      uniforms,
      vertexShader: 'varying vec2 vUv; void main() { vUv = uv; gl_Position = vec4(position.xy, 0.0, 1.0); }',
      fragmentShader: `
        uniform sampler2D tDiffuse; uniform float vignette, aspect;
        ${layers.map((i) => `uniform sampler2D map${i}; uniform vec3 color${i}; uniform vec4 place${i}; uniform vec2 size${i};`).join('\n')}
        varying vec2 vUv;
        float overlay(sampler2D map, vec4 place, vec2 size) {
          // Unreal's screen coordinates start at the top.
          vec2 p = vec2(vUv.x, 1.0 - vUv.y) - 0.5;
          p = vec2(place.x * p.x + place.y * p.y, place.x * p.y - place.y * p.x) / size + 0.5 - place.zw;
          return texture2D(map, clamp(p, 0.002, 0.998)).a;
        }
        void main() {
          vec4 picture = texture2D(tDiffuse, vUv);
          vec3 c = picture.rgb;
          ${layers.map((i) => `if (dot(color${i}, vec3(1.0)) > 0.0) c += color${i} * overlay(map${i}, place${i}, size${i});`).join('\n')}
          vec2 v = (vUv * 2.0 - 1.0) * vec2(1.0, 1.0 / aspect) * (1.41421356 / sqrt(1.0 + 1.0 / (aspect * aspect))) * vignette;
          float mask = 1.0 / pow(dot(v, v) + 1.0, 2.0);
          gl_FragColor = vec4(c * pow(mask, 1.0 / 2.2), picture.a);
        }`,
      depthTest: false,
      depthWrite: false,
    })
    this.quad = new FullScreenQuad(this.material)
  }

  set(post: PostSettings, aspect: number) {
    const u = this.material.uniforms
    u.vignette.value = post.vignette
    u.aspect.value = aspect
    for (const i of layers) {
      const layer = post.para[i]
      const map = layer ? this.map(layer.texture) : null
      u[`map${i}`].value = map
      if (!layer || !map) { u[`color${i}`].value.set(0, 0, 0); continue }
      const angle = THREE.MathUtils.degToRad(layer.angle)
      u[`color${i}`].value.fromArray(layer.color)
      u[`place${i}`].value.set(Math.cos(angle), Math.sin(angle), layer.offset[0], layer.offset[1])
      u[`size${i}`].value.set(layer.scale[0] || 1, layer.scale[1] || 1)
    }
  }

  /** The texture once it has arrived; the overlay stays off until then. */
  private map(path: string) {
    if (!this.loaded.has(path)) {
      this.loaded.set(path, null)
      void this.textures.load(path, false).then((t) => this.loaded.set(path, t))
    }
    return this.loaded.get(path) ?? null
  }

  render(renderer: THREE.WebGLRenderer, write: THREE.WebGLRenderTarget, read: THREE.WebGLRenderTarget) {
    this.material.uniforms.tDiffuse.value = read.texture
    renderer.setRenderTarget(this.renderToScreen ? null : write)
    this.quad.render(renderer)
  }

  dispose() {
    this.textures.dispose()
    this.material.dispose()
    this.quad.dispose()
  }
}

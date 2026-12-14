import * as THREE from 'three'
import { FullScreenQuad, Pass } from 'three/examples/jsm/postprocessing/Pass.js'
import type { MapFogJson } from './mapLights'

/** The game camera's lens (`camera.userData.lens`): focus distance (cm), f-stop, focal length and sensor width (mm). */
export type Lens = { focus: number; fstop: number; focal_mm: number; sensor: number; maxForeground?: number }

// Unreal's default cap of the blur radius, as a fraction of the view width (r.DOF.Kernel.Max*Radius).
const maxRadius = 0.025
const taps = 64

/**
 * Draws the scene for the post-process chain, with the only multisampled target of it, and applies the depth of
 * field of the thin-lens circle of confusion Unreal uses. The blur is gathered at half size, from a golden-angle
 * disk, and laid over the sharp picture where the circle is wider than a pixel or two. The map's height fog is laid
 * over the result by each pixel's depth, with Unreal's analytic integral (HeightFogCommon.ush).
 */
export class DofPass extends Pass {
  private scene: THREE.Scene
  private camera: THREE.Camera
  private target: THREE.WebGLRenderTarget
  private material: THREE.ShaderMaterial
  private blur: THREE.WebGLRenderTarget
  private combine: THREE.ShaderMaterial
  private quad: FullScreenQuad
  private lensed = false
  lastLateCount = 0
  lastLateSkipped = 0

  constructor(scene: THREE.Scene, camera: THREE.Camera) {
    super()
    this.scene = scene
    this.camera = camera
    this.needsSwap = false
    // Depth for the blur, stencil for the bangs over the eyes.
    const depth = new THREE.DepthTexture(1, 1, THREE.UnsignedInt248Type)
    depth.format = THREE.DepthStencilFormat
    this.target = new THREE.WebGLRenderTarget(1, 1, { type: THREE.HalfFloatType, samples: 4, stencilBuffer: true, depthTexture: depth,
      generateMipmaps: true, minFilter: THREE.LinearMipmapLinearFilter })
    this.material = new THREE.ShaderMaterial({
      uniforms: {
        tColor: { value: this.target.texture }, tDepth: { value: this.target.depthTexture },
        near: { value: 0.1 }, far: { value: 1000 }, aspect: { value: 1 },
        focus: { value: 1 }, scale: { value: 0 }, maxBack: { value: maxRadius }, maxFront: { value: maxRadius }, width: { value: 1 },
      },
      vertexShader: 'varying vec2 vUv; void main() { vUv = uv; gl_Position = vec4(position.xy, 0.0, 1.0); }',
      fragmentShader: `
        #include <packing>
        uniform sampler2D tColor; uniform sampler2D tDepth;
        uniform float near, far, aspect, focus, scale, maxBack, maxFront, width;
        varying vec2 vUv;
        // Distance along the view axis, in metres.
        float depthAt(vec2 uv) { return -perspectiveDepthToViewZ(texture2D(tDepth, uv).x, near, far); }
        // Blur radius as a fraction of the view width; negative in front of the focus plane.
        float coc(float d) { return clamp(scale * (d - focus) / max(d, 1e-3), -maxFront, maxBack); }
        void main() {
          float centerDepth = depthAt(vUv), center = abs(coc(centerDepth));
          vec4 sharp = texture2D(tColor, vUv);
          vec3 sum = sharp.rgb;
          float count = 1.0, reach = max(maxBack, maxFront);
          float spill = 0.0;
          for (int i = 0; i < ${taps}; i++) {
            float r = sqrt((float(i) + 0.5) / ${taps}.0) * reach;
            float a = float(i) * 2.39996323;
            vec2 uv = vUv + vec2(cos(a), sin(a) * aspect) * r;
            float d = depthAt(uv), s = abs(coc(d));
            // A sharp subject must not take colour from the blurred background behind it.
            if (d > centerDepth) s = min(s, center * 2.0);
            float w = smoothstep(r - reach * 0.05, r + reach * 0.05, s);
            // A wide blur has gaps between its taps: each reads a mip about as wide as the gap, so a bright point
            // does not come out as a pattern of dots. A sharp sample reads the picture itself.
            float lod = clamp(log2(min(s, r) * width * ${(3.2 / Math.sqrt(taps)).toFixed(4)}), 0.0, 5.0);
            sum += mix(sum / count, textureLod(tColor, uv, lod).rgb, w);
            count += 1.0;
            if (d < centerDepth) spill += w;
          }
          gl_FragColor = vec4(sum / count, clamp(spill / ${(taps * 0.15).toFixed(1)}, 0.0, 1.0));
        }`,
      depthTest: false,
      depthWrite: false,
    })
    this.blur = new THREE.WebGLRenderTarget(1, 1, { type: THREE.HalfFloatType, depthBuffer: false })
    this.combine = new THREE.ShaderMaterial({
      uniforms: {
        ...this.material.uniforms, tBlur: { value: this.blur.texture },
        // Density (0 is no fog), falloff, height and start distance; then lowest transmittance and cutoff distance.
        fog: { value: new THREE.Vector4() }, fogLimit: { value: new THREE.Vector2() }, fogColor: { value: new THREE.Color() },
        unproject: { value: new THREE.Matrix4() }, toWorld: { value: new THREE.Matrix4() },
      },
      vertexShader: this.material.vertexShader,
      fragmentShader: `
        #include <packing>
        uniform sampler2D tColor, tDepth, tBlur;
        uniform float near, far, focus, scale, maxBack, maxFront, width;
        uniform vec4 fog; uniform vec2 fogLimit; uniform vec3 fogColor; uniform mat4 unproject, toWorld;
        varying vec2 vUv;
        vec3 fogged(vec3 color, float depth) {
          // Pixels nothing was drawn in keep the viewer's backdrop.
          if (fog.x <= 0.0 || depth >= 1.0) return color;
          vec4 view = unproject * vec4(vec3(vUv, depth) * 2.0 - 1.0, 1.0);
          vec3 ray = mat3(toWorld) * (view.xyz / view.w);
          float eye = toWorld[3].y, observer = min(eye, fog.z + 655.36);
          ray.y += eye - observer;
          float len = length(ray);
          if (len <= fog.w || (fogLimit.y > 0.0 && len > fogLimit.y)) return color;
          float skip = fog.w / max(len, 1e-4);
          float from = observer + ray.y * skip;
          float falloff = max(-127.0, fog.y * ray.y * (1.0 - skip));
          float line = abs(falloff) > 0.01 ? (1.0 - exp2(-falloff)) / falloff : 0.693147 - 0.240227 * falloff;
          float amount = fog.x * exp2(-max(-127.0, fog.y * (from - fog.z))) * line * len * (1.0 - skip);
          float through = max(clamp(exp2(-amount), 0.0, 1.0), fogLimit.x);
          return color * through + fogColor * (1.0 - through);
        }
        void main() {
          vec4 sharp = textureLod(tColor, vUv, 0.0);
          // The scene's depth, for what is drawn over the blur.
          gl_FragDepth = texture2D(tDepth, vUv).x;
          if (scale <= 0.0) { gl_FragColor = vec4(fogged(sharp.rgb, gl_FragDepth), sharp.a); return; }
          float d = -perspectiveDepthToViewZ(texture2D(tDepth, vUv).x, near, far);
          float radius = abs(clamp(scale * (d - focus) / max(d, 1e-3), -maxFront, maxBack)) * width;
          vec4 soft = texture2D(tBlur, vUv);
          // A blurred neighbour spills over a sharp pixel, which the half-size gather records in alpha.
          float amount = max(smoothstep(0.75, 2.5, radius), soft.a);
          gl_FragColor = vec4(fogged(mix(sharp.rgb, soft.rgb, amount), texture2D(tDepth, vUv).x), sharp.a);
        }`,
      depthFunc: THREE.AlwaysDepth,
    })
    this.quad = new FullScreenQuad(this.material)
  }

  set(camera: THREE.PerspectiveCamera, lens: Lens | null) {
    this.camera = camera
    const u = this.material.uniforms
    this.lensed = Boolean(lens)
    if (!lens) { u.scale.value = 0; return }
    const focusMm = Math.max(lens.focus * 10, lens.focal_mm * 1.01)
    // Radius on the sensor for a point at infinity: f² / (N · (S − f)) / 2.
    const radius = (lens.focal_mm * lens.focal_mm) / (lens.fstop * (focusMm - lens.focal_mm)) / 2
    u.scale.value = radius / lens.sensor
    u.focus.value = focusMm / 1000
    u.near.value = camera.near
    u.far.value = camera.far
    u.aspect.value = camera.aspect
    u.maxFront.value = Math.min(lens.maxForeground ?? maxRadius, maxRadius)
  }

  setFog(camera: THREE.PerspectiveCamera, fog: MapFogJson | null) {
    const u = this.combine.uniforms
    u.fog.value.set(fog?.density ?? 0, fog?.falloff ?? 0, fog?.height ?? 0, fog?.start ?? 0)
    if (!fog) return
    u.fogLimit.value.set(1 - fog.maxOpacity, fog.cutoff)
    u.fogColor.value.setRGB(...fog.color)
    camera.updateMatrixWorld()
    u.unproject.value.copy(camera.projectionMatrixInverse)
    u.toWorld.value.copy(camera.matrixWorld)
    u.near.value = camera.near
    u.far.value = camera.far
  }

  setSize(width: number, height: number) {
    this.target.setSize(width, height)
    this.blur.setSize(Math.max(1, width >> 1), Math.max(1, height >> 1))
    this.material.uniforms.width.value = width
  }

  render(renderer: THREE.WebGLRenderer, _write: THREE.WebGLRenderTarget, read: THREE.WebGLRenderTarget) {
    // Unreal draws translucent effects after the depth of field (its materials' default), so they stay sharp
    // wherever the camera focuses: leave them out of the blurred picture and draw them over it.
    const late: THREE.Object3D[] = []
    let lateSkipped = 0
    if (this.lensed) {
      this.scene.traverseVisible((o) => {
        if (!o.name.startsWith('vfx:')) return
        if (o.userData.hasActiveParticles === false) { lateSkipped++; return }
        let hasDrawable = false
        o.traverseVisible((child) => {
          if (hasDrawable) return
          if ((child as THREE.InstancedMesh).isInstancedMesh) {
            if ((child as THREE.InstancedMesh).count > 0) hasDrawable = true
          } else if ((child as THREE.Mesh).isMesh || (child as THREE.Points).isPoints || (child as THREE.Line).isLine) {
            hasDrawable = true
          }
        })
        if (hasDrawable) late.push(o)
        else lateSkipped++
      })
    }
    this.lastLateCount = late.length
    this.lastLateSkipped = lateSkipped
    for (const effect of late) effect.visible = false
    renderer.setRenderTarget(this.target)
    renderer.clear()
    renderer.render(this.scene, this.camera)
    for (const effect of late) effect.visible = true
    if (this.lensed) {
      this.quad.material = this.material
      renderer.setRenderTarget(this.blur)
      this.quad.render(renderer)
    }
    this.quad.material = this.combine
    renderer.setRenderTarget(this.renderToScreen ? null : read)
    this.quad.render(renderer)
    const clearing = renderer.autoClear
    renderer.autoClear = false
    for (const effect of late) renderer.render(effect, this.camera)
    renderer.autoClear = clearing
  }

  dispose() {
    this.target.depthTexture?.dispose()
    this.target.dispose()
    this.blur.dispose()
    this.material.dispose()
    this.combine.dispose()
    this.quad.dispose()
  }
}

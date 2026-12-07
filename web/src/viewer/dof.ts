import * as THREE from 'three'
import { FullScreenQuad, Pass } from 'three/examples/jsm/postprocessing/Pass.js'

/** The game camera's lens (`camera.userData.lens`): focus distance (cm), f-stop, focal length and sensor width (mm). */
export type Lens = { focus: number; fstop: number; focal_mm: number; sensor: number; maxForeground?: number }

// Unreal's default cap of the blur radius, as a fraction of the view width (r.DOF.Kernel.Max*Radius).
const maxRadius = 0.025
const taps = 160

/**
 * Depth of field with the thin-lens circle of confusion Unreal uses. Draws the scene itself (it needs the depth),
 * then gathers each pixel from a golden-angle disk. Stands in for `RenderPass` while a lens is set.
 */
export class DofPass extends Pass {
  private scene: THREE.Scene
  private camera: THREE.Camera
  private target: THREE.WebGLRenderTarget
  private material: THREE.ShaderMaterial
  private quad: FullScreenQuad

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
          // Turn the disk differently per pixel, so a bright point blurs into a soft disk and not a ring of dots.
          float turn = fract(52.9829189 * fract(dot(gl_FragCoord.xy, vec2(0.06711056, 0.00583715)))) * 6.2831853;
          for (int i = 0; i < ${taps}; i++) {
            float r = sqrt((float(i) + 0.5) / ${taps}.0) * reach;
            float a = float(i) * 2.39996323 + turn;
            vec2 uv = vUv + vec2(cos(a), sin(a) * aspect) * r;
            float d = depthAt(uv), s = abs(coc(d));
            // A sharp subject must not take colour from the blurred background behind it.
            if (d > centerDepth) s = min(s, center * 2.0);
            float w = smoothstep(r - reach * 0.05, r + reach * 0.05, s);
            // A wide blur has gaps between its taps: each reads a mip about as wide as the gap, so a bright point
            // does not come out as a pattern of dots. A sharp sample reads the picture itself.
            float lod = clamp(log2(min(s, r) * width * ${(2.5 / Math.sqrt(taps)).toFixed(4)}), 0.0, 5.0);
            sum += mix(sum / count, textureLod(tColor, uv, lod).rgb, w);
            count += 1.0;
          }
          gl_FragColor = vec4(sum / count, sharp.a);
        }`,
      depthTest: false,
      depthWrite: false,
    })
    this.quad = new FullScreenQuad(this.material)
  }

  set(camera: THREE.PerspectiveCamera, lens: Lens) {
    this.camera = camera
    const u = this.material.uniforms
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

  setSize(width: number, height: number) {
    this.target.setSize(width, height)
    this.material.uniforms.width.value = width
  }

  render(renderer: THREE.WebGLRenderer, _write: THREE.WebGLRenderTarget, read: THREE.WebGLRenderTarget) {
    renderer.setRenderTarget(this.target)
    renderer.clear()
    renderer.render(this.scene, this.camera)
    renderer.setRenderTarget(this.renderToScreen ? null : read)
    this.quad.render(renderer)
  }

  dispose() {
    this.target.depthTexture?.dispose()
    this.target.dispose()
    this.material.dispose()
    this.quad.dispose()
  }
}

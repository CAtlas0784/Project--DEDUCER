import * as THREE from 'three'
import { FullScreenQuad, Pass } from 'three/examples/jsm/postprocessing/Pass.js'

/** A shot's post-process (`camera.userData.post`): bloom and vignette intensity. */
export interface PostSettings {
  bloom: number
  vignette: number
}

/**
 * The picture's last step, on the tone-mapped image: Unreal's vignette. The game also lays gradient overlays
 * ("Para") over its cutscenes; how they are placed is compiled into its shader, so they are not drawn.
 */
export class GradePass extends Pass {
  private material = new THREE.ShaderMaterial({
    uniforms: { tDiffuse: { value: null }, vignette: { value: 0 }, aspect: { value: 1 } },
    vertexShader: 'varying vec2 vUv; void main() { vUv = uv; gl_Position = vec4(position.xy, 0.0, 1.0); }',
    fragmentShader: `
      uniform sampler2D tDiffuse; uniform float vignette, aspect;
      varying vec2 vUv;
      void main() {
        vec4 picture = texture2D(tDiffuse, vUv);
        vec2 v = (vUv * 2.0 - 1.0) * vec2(1.0, 1.0 / aspect) * (1.41421356 / sqrt(1.0 + 1.0 / (aspect * aspect))) * vignette;
        float mask = 1.0 / pow(dot(v, v) + 1.0, 2.0);
        gl_FragColor = vec4(picture.rgb * pow(mask, 1.0 / 2.2), picture.a);
      }`,
    depthTest: false,
    depthWrite: false,
  })
  private quad = new FullScreenQuad(this.material)

  set(post: PostSettings, aspect: number) {
    this.material.uniforms.vignette.value = post.vignette
    this.material.uniforms.aspect.value = aspect
  }

  render(renderer: THREE.WebGLRenderer, write: THREE.WebGLRenderTarget, read: THREE.WebGLRenderTarget) {
    this.material.uniforms.tDiffuse.value = read.texture
    renderer.setRenderTarget(this.renderToScreen ? null : write)
    this.quad.render(renderer)
  }

  dispose() {
    this.material.dispose()
    this.quad.dispose()
  }
}

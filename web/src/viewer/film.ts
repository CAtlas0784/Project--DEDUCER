import * as THREE from 'three'
import { FullScreenQuad, Pass } from 'three/examples/jsm/postprocessing/Pass.js'

/** The grading in force at the camera: Unreal's setting names, each a number or X/Y/Z/W. */
export type Grade = Record<string, number[]>

// Unreal's defaults for what no volume overrides.
const defaults: Grade = {
  WhiteTemp: [6500], WhiteTint: [0], FilmSlope: [0.88], FilmToe: [0.55], FilmShoulder: [0.26], FilmBlackClip: [0], FilmWhiteClip: [0.04],
  ColorCorrectionShadowsMax: [0.09], ColorCorrectionHighlightsMin: [0.5], ColorCorrectionHighlightsMax: [1],
}
const parts = ['Saturation', 'Contrast', 'Gamma', 'Gain', 'Offset'] as const
const regions = ['Shadows', 'Midtones', 'Highlights'] as const
for (const part of parts) for (const region of ['', ...regions]) defaults[`Color${part}${region}`] = part === 'Offset' ? [0, 0, 0, 0] : [1, 1, 1, 1]

export function gradeValue(grade: Grade, name: string) { return grade[name] ?? defaults[name] }

/** Chromaticity of a white at `kelvin`, tinted along its isotherm, as Unreal's white balance takes it. */
function sourceWhite(kelvin: number, tint: number): [number, number] {
  const planck = (): [number, number] => {
    const u = (0.860117757 + 1.54118254e-4 * kelvin + 1.28641212e-7 * kelvin * kelvin) / (1 + 8.42420235e-4 * kelvin + 7.08145163e-7 * kelvin * kelvin)
    const v = (0.317398726 + 4.22806245e-5 * kelvin + 4.20481691e-8 * kelvin * kelvin) / (1 - 2.89741816e-5 * kelvin + 1.61456053e-7 * kelvin * kelvin)
    return [u, v]
  }
  const toXy = (u: number, v: number): [number, number] => [(3 * u) / (2 * u - 8 * v + 4), (2 * v) / (2 * u - 8 * v + 4)]
  const [u, v] = planck()
  const ud = (-1.13758118e9 - 1.91615621e6 * kelvin - 1.53177 * kelvin * kelvin) / (1.41213984e6 + 1189.62 * kelvin + kelvin * kelvin) ** 2
  const vd = (1.97471536e9 - 705674 * kelvin - 308.607 * kelvin * kelvin) / (6.19363586e6 - 179.456 * kelvin + kelvin * kelvin) ** 2
  const length = Math.hypot(ud, vd) || 1
  const onLocus = toXy(u, v), tinted = toXy(u + (vd / length) * tint * 0.05, v - (ud / length) * tint * 0.05)
  let white = onLocus
  if (kelvin >= 4000) {
    const t = (kelvin * 1.4388) / 1.438, i = 1 / t
    const x = t <= 7000 ? 0.244063 + (0.09911e3 + (2.9678e6 - 4.607e9 * i) * i) * i : 0.23704 + (0.24748e3 + (1.9018e6 - 2.0064e9 * i) * i) * i
    white = [x, -3 * x * x + 2.87 * x - 0.275]
  }
  return [white[0] + tinted[0] - onLocus[0], white[1] + tinted[1] - onLocus[1]]
}

/** Bradford adaptation from the source white to D65, acting on linear sRGB. */
function whiteBalance(kelvin: number, tint: number, out: THREE.Matrix3) {
  const toXyz = new THREE.Matrix3().set(0.4123908, 0.3575843, 0.1804808, 0.212639, 0.7151687, 0.0721923, 0.0193308, 0.1191948, 0.9505322)
  const cone = new THREE.Matrix3().set(0.8951, 0.2664, -0.1614, -0.7502, 1.7135, 0.0367, 0.0389, -0.0685, 1.0296)
  const white = ([x, y]: [number, number]) => new THREE.Vector3(x / y, 1, (1 - x - y) / y).applyMatrix3(cone)
  const from = white(sourceWhite(kelvin, tint)), to = white([0.3127, 0.329])
  const scale = new THREE.Matrix3().set(to.x / from.x, 0, 0, 0, to.y / from.y, 0, 0, 0, to.z / from.z)
  const adapt = cone.clone().invert().multiply(scale).multiply(cone)
  return out.copy(toXyz.clone().invert().multiply(adapt).multiply(toXyz))
}

/**
 * Unreal's way from scene light to the screen: white balance, colour correction in ACEScg by shadows, midtones and
 * highlights, then the film curve. Takes the place of three.js's tone mapping where the map grades its picture. The
 * engine's smaller steps (gamut expansion, blue correction, the red and glow modifiers) are left out.
 */
export class FilmPass extends Pass {
  private material: THREE.ShaderMaterial
  private quad: FullScreenQuad

  constructor() {
    super()
    const three = () => [new THREE.Vector3(1, 1, 1), new THREE.Vector3(1, 1, 1), new THREE.Vector3(1, 1, 1)]
    this.material = new THREE.ShaderMaterial({
      uniforms: {
        tDiffuse: { value: null }, exposure: { value: 1 }, balance: { value: new THREE.Matrix3() },
        saturation: { value: three() }, contrast: { value: three() }, invGamma: { value: three() }, gain: { value: three() }, offset: { value: three() },
        ranges: { value: new THREE.Vector3() }, curve: { value: new THREE.Vector3() }, clips: { value: new THREE.Vector2() },
      },
      vertexShader: 'varying vec2 vUv; void main() { vUv = uv; gl_Position = vec4(position.xy, 0.0, 1.0); }',
      fragmentShader: `
        uniform sampler2D tDiffuse; uniform float exposure; uniform mat3 balance;
        uniform vec3 saturation[3], contrast[3], invGamma[3], gain[3], offset[3], ranges, curve;
        uniform vec2 clips;
        varying vec2 vUv;
        const vec3 luma = vec3(0.2722287, 0.6740818, 0.0536895);
        const mat3 toAp1 = mat3(0.6131, 0.0702, 0.0206, 0.3395, 0.9163, 0.1096, 0.0474, 0.0135, 0.8698);
        const mat3 fromAp1 = mat3(1.7051, -0.1303, -0.0240, -0.6218, 1.1408, -0.1290, -0.0833, -0.0105, 1.1530);
        vec3 correct(vec3 c, int i) {
          c = max(vec3(0.0), mix(vec3(dot(c, luma)), c, saturation[i]));
          c = pow(c / 0.18, contrast[i]) * 0.18;
          c = pow(c, invGamma[i]);
          return c * gain[i] + offset[i];
        }
        vec3 film(vec3 c) {
          float slope = curve.x, toe = curve.y, shoulder = curve.z;
          c = mix(vec3(dot(c, luma)), c, 0.96);
          float toeScale = 1.0 + clips.x - toe, shoulderScale = 1.0 + clips.y - shoulder;
          float toeMatch;
          if (toe > 0.8) toeMatch = (1.0 - toe - 0.18) / slope + log(0.18) / log(10.0);
          else {
            float bt = (0.18 + clips.x) / toeScale - 1.0;
            toeMatch = log(0.18) / log(10.0) - 0.5 * log((1.0 + bt) / (1.0 - bt)) * (toeScale / slope);
          }
          float straightMatch = (1.0 - toe) / slope - toeMatch;
          float shoulderMatch = shoulder / slope - straightMatch;
          vec3 l = log(max(c, vec3(1e-6))) / log(10.0);
          vec3 straight = slope * (l + straightMatch);
          vec3 low = -clips.x + (2.0 * toeScale) / (1.0 + exp((-2.0 * slope / toeScale) * (l - toeMatch)));
          vec3 high = (1.0 + clips.y) - (2.0 * shoulderScale) / (1.0 + exp((2.0 * slope / shoulderScale) * (l - shoulderMatch)));
          low = mix(straight, low, vec3(lessThan(l, vec3(toeMatch))));
          high = mix(straight, high, vec3(greaterThan(l, vec3(shoulderMatch))));
          vec3 t = clamp((l - toeMatch) / (shoulderMatch - toeMatch), 0.0, 1.0);
          if (shoulderMatch < toeMatch) t = 1.0 - t;
          t = (3.0 - 2.0 * t) * t * t;
          vec3 mapped = mix(low, high, t);
          return max(vec3(0.0), mix(vec3(dot(mapped, luma)), mapped, 0.93));
        }
        void main() {
          vec4 scene = texture2D(tDiffuse, vUv);
          vec3 c = max(vec3(0.0), toAp1 * (balance * (scene.rgb * exposure)));
          float y = dot(c, luma);
          float shadows = 1.0 - smoothstep(0.0, ranges.x, y), highlights = smoothstep(ranges.y, ranges.z, y);
          c = correct(c, 0) * shadows + correct(c, 1) * (1.0 - shadows - highlights) + correct(c, 2) * highlights;
          vec3 screen = clamp(fromAp1 * film(max(c, vec3(0.0))), 0.0, 1.0);
          screen = mix(screen * 12.92, 1.055 * pow(screen, vec3(1.0 / 2.4)) - 0.055, vec3(greaterThan(screen, vec3(0.0031308))));
          gl_FragColor = vec4(screen, scene.a);
        }`,
      depthTest: false,
      depthWrite: false,
    })
    this.quad = new FullScreenQuad(this.material)
  }

  set(grade: Grade, exposure: number) {
    const u = this.material.uniforms
    const value = (name: string) => gradeValue(grade, name)
    // three.js's tone mapping, which this replaces, brightens by 1 / 0.6; the lights are tuned to that.
    u.exposure.value = exposure / 0.6
    whiteBalance(value('WhiteTemp')[0], value('WhiteTint')[0], u.balance.value)
    regions.forEach((region, i) => {
      // A region's value multiplies the overall one (adds, for the offset); the last part is a master for the three.
      const both = (part: string) => {
        const all = value(`Color${part}`), own = value(`Color${part}${region}`)
        const c = [0, 1, 2, 3].map((k) => (part === 'Offset' ? all[k] + own[k] : all[k] * own[k]))
        return [0, 1, 2].map((k) => (part === 'Offset' ? c[k] + c[3] : c[k] * c[3]))
      }
      u.saturation.value[i].fromArray(both('Saturation'))
      u.contrast.value[i].fromArray(both('Contrast'))
      u.invGamma.value[i].fromArray(both('Gamma').map((g) => 1 / Math.max(g, 1e-4)))
      u.gain.value[i].fromArray(both('Gain'))
      u.offset.value[i].fromArray(both('Offset'))
    })
    u.ranges.value.set(value('ColorCorrectionShadowsMax')[0], value('ColorCorrectionHighlightsMin')[0], value('ColorCorrectionHighlightsMax')[0])
    u.curve.value.set(value('FilmSlope')[0], value('FilmToe')[0], value('FilmShoulder')[0])
    u.clips.value.set(value('FilmBlackClip')[0], value('FilmWhiteClip')[0])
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

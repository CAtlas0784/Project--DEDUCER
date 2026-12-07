// GPU Niagara emitters have no VectorVM bytecode; their particle code is a compute shader in the game's shader
// library. The ones here are transcribed from its disassembly, constant by constant (method and how each value is
// identified: docs/NIAGARA_VFX_STEP_BY_STEP.md). Spawn counts still come from the system script. The game draws its
// random numbers on the GPU; here they come from the viewer's generator over the same ranges.
// Not carried over: a placed component's own user parameters (the system's defaults are used), the owner's scale in
// the noise lookup, and spawns past the viewer's particle cap.

import { Rng } from './niagaraVm'

export type GpuParticle = {
  id: number; age: number; life: number
  /** Unreal axes and centimetres, in the emitter's local space. */
  p: [number, number, number]; v: [number, number, number]
  size0: [number, number]; size: [number, number]
  /** As drawn this tick; `color0` is the one it spawned with. */
  color: [number, number, number, number]; color0: [number, number, number, number]
  rot: number; frame: number
  // Fixed for the particle's life: the shader seeds each of these draws with its UniqueID.
  r: number[]
}

/** The component's transform in Unreal terms: row axes of local space in world space, and its position (cm). */
export type GpuOwner = { x: [number, number, number]; y: [number, number, number]; z: [number, number, number]; at: [number, number, number] }

export const identityOwner: GpuOwner = { x: [1, 0, 0], y: [0, 1, 0], z: [0, 0, 1], at: [0, 0, 0] }

export type GpuKernel = {
  /** Vector field the shader samples. */
  field: string
  spawn: (id: number, box: number[]) => GpuParticle
  /** One tick; false when the particle has died. */
  update: (p: GpuParticle, dt: number, owner: GpuOwner, field: Float32Array) => boolean
}

// ShaderLUT of "ScaleSpriteSize.Uniform Curve Sprite Scale" (69 samples over normalised age).
const sizeCurve = [1, 1, 0.999, 0.997, 0.995, 0.992, 0.989, 0.984, 0.98, 0.975, 0.969, 0.962, 0.956, 0.948, 0.94, 0.932, 0.923, 0.913, 0.903, 0.893, 0.882, 0.87, 0.859, 0.846, 0.834, 0.821, 0.807, 0.793, 0.779, 0.764, 0.749, 0.734, 0.718, 0.702, 0.685, 0.668, 0.651, 0.634, 0.616, 0.598, 0.58, 0.562, 0.543, 0.524, 0.505, 0.485, 0.466, 0.446, 0.426, 0.405, 0.385, 0.365, 0.344, 0.323, 0.302, 0.281, 0.26, 0.238, 0.217, 0.196, 0.174, 0.152, 0.131, 0.109, 0.087, 0.065, 0.044, 0.022, 0]

function curve(lut: number[], t: number) {
  const at = Math.min(1, Math.max(0, t)) * (lut.length - 1), i = Math.floor(at)
  return lut[i] + (lut[Math.min(i + 1, lut.length - 1)] - lut[i]) * (at - i)
}

export const fieldSize = 32
const curlField = 'Engine/Plugins/FX/Niagara/Content/VectorFields/Assets/TilingCurl32.uasset'

/** Trilinear, tiled sample of a 32³ field (x fastest), at texture coordinates as the GPU takes them. */
export function sampleField(field: Float32Array, u: number, v: number, w: number, out: number[]) {
  const n = fieldSize
  const x = u * n - 0.5, y = v * n - 0.5, z = w * n - 0.5
  const x0 = Math.floor(x), y0 = Math.floor(y), z0 = Math.floor(z)
  const fx = x - x0, fy = y - y0, fz = z - z0
  const wrap = (i: number) => ((i % n) + n) % n
  out[0] = out[1] = out[2] = 0
  for (let c = 0; c < 8; c++) {
    const weight = (c & 1 ? fx : 1 - fx) * (c & 2 ? fy : 1 - fy) * (c & 4 ? fz : 1 - fz)
    const at = (wrap(x0 + (c & 1)) + wrap(y0 + ((c >> 1) & 1)) * n + wrap(z0 + ((c >> 2) & 1)) * n * n) * 3
    out[0] += field[at] * weight
    out[1] += field[at + 1] * weight
    out[2] += field[at + 2] * weight
  }
}

const sample = [0, 0, 0]
const offset = new Rng(1).next()

/** Position in the emitter's noise field, and its force: `[x, y, z]` in `sample`. */
function noise(p: GpuParticle, o: GpuOwner, field: Float32Array, frequency: number) {
  // The world position, shifted by one amount for the whole emitter (seeded without the particle); the field's
  // bounds are -500..500, -500..500, 0..1000.
  const [px, py, pz] = p.p
  const wx = o.x[0] * px + o.y[0] * py + o.z[0] * pz + o.at[0] + offset * 2662.4
  const wy = o.x[1] * px + o.y[1] * py + o.z[1] * pz + o.at[1] + offset * 512
  const wz = o.x[2] * px + o.y[2] * py + o.z[2] * pz + o.at[2] + offset * 1515.5
  sampleField(field, (wx * frequency + 500) / 1000, (wy * frequency + 500) / 1000, (wz * frequency) / 1000, sample)
}

/** Euler step with drag 0.8 under a world-space force (brought into local space) and the noise already sampled. */
function move(p: GpuParticle, dt: number, o: GpuOwner, x: number, z: number, strength: number) {
  const force = [
    o.x[0] * x + o.x[2] * z + sample[0] * strength,
    o.y[0] * x + o.y[2] * z + sample[1] * strength,
    o.z[0] * x + o.z[2] * z + sample[2] * strength,
  ]
  for (let k = 0; k < 3; k++) {
    p.v[k] = (p.v[k] + force[k] * dt) / (1 + 0.8 * dt)
    p.p[k] += p.v[k] * dt
  }
}

// The floor slab that kills the confetti: x -2000..6000, y -2490..2510, z -700..-600 (local, cm).
const inFloor = ([x, y, z]: number[]) => x > -2000 && x < 6000 && y > -2490 && y < 2510 && z > -700 && z < -600

// The confetti's size curve, then its alpha, both over normalised age.
const confettiSize = [0.5, 0.508, 0.531, 0.566, 0.61, 0.662, 0.717, 0.774, 0.83, 0.882, 0.928, 0.965, 0.99, 1, 0.997, 0.989, 0.98, 0.971, 0.961, 0.951, 0.94, 0.928, 0.916, 0.903, 0.889, 0.875, 0.861, 0.846, 0.831, 0.815, 0.799, 0.782, 0.765, 0.747, 0.729, 0.711, 0.692, 0.673, 0.654, 0.634, 0.614, 0.594, 0.574, 0.553, 0.532, 0.511, 0.489, 0.468, 0.446, 0.424, 0.402, 0.38, 0.358, 0.336, 0.313, 0.291, 0.268, 0.246, 0.223, 0.2, 0.178, 0.155, 0.133, 0.111, 0.0882, 0.066, 0.0439, 0.0219, 0]
const confettiAlpha = [0, 0.189, 0.378, 0.557, 0.718, 0.85, 0.946, 0.995, 0.997, 0.992, 0.987, 0.982, 0.977, 0.972, 0.967, 0.961, 0.956, 0.951, 0.946, 0.941, 0.936, 0.931, 0.926, 0.921, 0.916, 0.911, 0.906, 0.901, 0.896, 0.891, 0.885, 0.88, 0.875, 0.87, 0.865, 0.86, 0.855, 0.85]

/**
 * `Empty005` (`side` 1) and its mirror `Empty006` (-1): confetti along its velocity, each one frame of a 3×3
 * sheet. Their colour lies between the emitter's two constant colour curves; `AlphaScale` is 1.
 */
const confetti = (side: 1 | -1, height: [number, number], a: number[], b: number[]): GpuKernel => ({
  field: curlField,
  spawn: (id, box) => {
    const rng = new Rng(Math.imul(id + 1, 0x9e3779b1) | 0)
    const r = (from: number, to: number) => from + rng.next() * (to - from)
    const size: [number, number] = [5, r(...height)]
    const color: GpuParticle['color'] = [0.604167, 0.138937, 0.0177985, 1]
    return {
      id, age: 0, life: r(2, 4),
      p: [2000 + box[0] * r(-750, 750), side * 800 + box[1] * r(-250, 250), -600 + box[2] * r(0, 150)],
      v: [r(3500, 4900), side * r(140, 420), r(70, 140)],
      size0: size, size: [...size], color, color0: [...color], rot: 0, frame: Math.floor(r(0, 8.99)),
      // size factor, gravity x, gravity z, field strength, field frequency, brightness, colour mix
      r: [r(4, 6), side * r(0, 100), -100 - r(0, 700), r(10000, 15000), r(187.5, 437.5), r(0.2, 0.4), r(0, 1)],
    }
  },
  update: (p, dt, o, field) => {
    p.age += dt
    if (!(p.age < Math.max(p.life, 1e-5))) return false
    const t = p.age / p.life
    const [scale, gx, gz, strength, frequency, bright, mix] = p.r
    const s = curve(confettiSize, t) * scale
    p.size = [s * p.size0[0], s * p.size0[1]]
    noise(p, o, field, frequency)
    move(p, dt, o, gx, gz, strength)
    const c = (k: number) => (a[k] + (b[k] - a[k]) * mix) * bright
    p.color = [c(0), c(1), c(2), curve(confettiAlpha, t)]
    return !inFloor(p.p)
  },
})

/** `NS_OPW_AirborneDust_002`, emitter `Empty003`: sprite dust blown along world +X. */
const airborneDust: GpuKernel = {
  field: curlField,
  spawn: (id, box) => {
    const rng = new Rng(Math.imul(id + 1, 0x9e3779b1) | 0)
    const r = (from: number, to: number) => from + rng.next() * (to - from)
    const mix = r(0, 1)
    const color: GpuParticle['color'] = [0.466331 + mix * 0.112, 0.524421 + mix * 0.1935, 0.661458 + mix * 0.224, r(0.2, 0.6)]
    const size = r(20, 30)
    return {
      id, age: 0, life: r(2, 4),
      p: [box[0] * r(-250, 250), box[1] * r(-2500, 2500), box[2] * r(-900, 900)],
      v: [r(3750, 6750), 0, 0],
      size0: [size, size], size: [size, size], color, color0: [...color], rot: 0, frame: 0,
      // colour gain, alpha gain, size factor, wind, field strength, field frequency
      r: [r(2, 4), r(1.25, 2), r(0.5, 1.1), r(800, 1200), r(3500, 8000), r(62.5, 187.5)],
    }
  },
  update: (p, dt, o, field) => {
    p.age += dt
    if (!(p.age < Math.max(p.life, 1e-5))) return false
    const [gain, fade, scale, wind, strength, frequency] = p.r
    const s = curve(sizeCurve, p.age / p.life) * scale
    p.size = [s * p.size0[0], s * p.size0[1]]
    noise(p, o, field, frequency)
    // Wind along world X and gravity (0, 0, -50).
    move(p, dt, o, wind, -50, strength)
    p.color = [p.color0[0] * gain, p.color0[1] * gain, p.color0[2] * gain, p.color0[3] * fade]
    return true
  },
}

const kernels: Record<string, GpuKernel> = {
  'NS_OPW_AirborneDust_002/Empty003': airborneDust,
  'NS_OPW_AirborneDust_002/Empty005': confetti(1, [12, 16], [1.5, 0.52, 0, 1], [0.92, 0.15, 0.03, 1]),
  'NS_OPW_AirborneDust_002/Empty006': confetti(-1, [15, 18], [1.5, 0.62, 0, 1], [0.68, 0.1, 0.01, 1]),
}

export function gpuKernel(system: string, emitter: string): GpuKernel | null {
  const name = system.split('/').pop()!.replace(/\..*$/, '')
  return kernels[`${name}/${emitter}`] ?? null
}

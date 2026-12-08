// Runs a GPU Niagara emitter's compute shader, translated to JavaScript by the app (DxilToJs.cs), one particle at
// a time: it fills the constants the engine would, hands the shader that particle's attributes and reads them back.
// How each constant slot was identified: docs/NIAGARA_VFX_STEP_BY_STEP.md.

export type GpuModule = {
  default: (rt: unknown) => void
  /** `[kind, register, is integer, is 3D]`, kind 'c' | 's' | 't' | 'u'. */
  resources: [string, number, number, number][]
  /** Parameter block members: `[offset, length, is integer]` in 32-bit words. */
  members: [number, number, number][]
}

export type GpuDataInterface =
  | { kind: 'curve'; lut: ArrayLike<number>; min: number; invRange: number; samplesMinusOne: number }
  | { kind: 'vectorField'; min: [number, number, number]; max: [number, number, number] }
  | { kind: 'spriteInfo'; subImages: [number, number] }
  | { kind: 'array'; values: ArrayLike<number> }

export type GpuAttribute = { name: string; floats: number; ints: number }

/** The component's transform: the local axes and position in world space (Unreal axes, centimetres). */
export type GpuTransform = { x: [number, number, number]; y: [number, number, number]; z: [number, number, number]; at: [number, number, number] }

export type GpuParticleState = { f: Float32Array; i: Int32Array }

export type GpuTick = { dt: number; time: number; emitterAge: number; seed: number; owner: GpuTransform }

const maxWords = 1024

export class GpuShader {
  private words = new ArrayBuffer(maxWords * 4)
  private ci0 = new Int32Array(this.words)
  private cf0 = new Float32Array(this.words)
  private external = new ArrayBuffer(maxWords * 4)
  private srv: ArrayLike<number>[] = []
  private uav: (Float32Array | Int32Array)[] = []
  private counts = new Int32Array(8)
  private engine: number
  private seeds: number
  private uniqueIdSlot: number
  private rt: Record<string, unknown>
  /** Where each attribute's words sit among the float and the integer ones. */
  readonly layout = new Map<string, { float: number; floats: number; int: number; ints: number }>()
  readonly floatCount: number
  readonly intCount: number

  private module: GpuModule

  constructor(module: GpuModule, attributes: GpuAttribute[], dis: GpuDataInterface[], externals: Uint8Array, field: (u: number, v: number, w: number, out: number[]) => void) {
    this.module = module
    let floats = 0, ints = 0
    for (const a of attributes) {
      this.layout.set(a.name, { float: floats, floats: a.floats, int: ints, ints: a.ints })
      floats += a.floats
      ints += a.ints
    }
    this.floatCount = floats
    this.intCount = ints
    this.uniqueIdSlot = this.layout.get('UniqueID')?.int ?? -1

    // The engine's owner block: rotation, position, velocity, three axes, scale, tile — then the same for last frame.
    const sizes = [4, 3, 3, 3, 3, 3, 3, 4]
    const members = module.members
    const at = members.findIndex((_, i) => i + 16 <= members.length && sizes.concat(sizes).every((s, k) => members[i + k][1] === s))
    if (at < 0 || at + 21 > members.length && dis.length) throw new Error('shader parameter block not recognised')
    this.engine = members[at][0]
    this.seeds = members[at + 16][0]

    // Data-interface parameters follow the emitter's five words, in the script's order.
    let member = at + 21
    const take = (...lengths: number[]) => lengths.map((length) => {
      const m = members[member++]
      if (!m || m[1] !== length) throw new Error('data interface parameters not where expected')
      return m[0]
    })
    const luts: number[] = []
    const arrays: ArrayLike<number>[] = []
    for (const di of dis) {
      if (di.kind === 'curve') {
        const [min, inv, count, offset] = take(1, 1, 1, 1)
        this.cf0[min] = di.min
        this.cf0[inv] = di.invRange
        this.ci0[count] = di.samplesMinusOne
        this.ci0[offset] = luts.length
        for (let i = 0; i < di.lut.length; i++) luts.push(di.lut[i])
      } else if (di.kind === 'vectorField') {
        const [min, max] = take(3, 3)
        this.cf0.set(di.min, min)
        this.cf0.set(di.max, max)
      } else if (di.kind === 'spriteInfo') {
        const [enabled, subImages] = take(1, 2)
        this.ci0[enabled] = 1
        this.cf0.set(di.subImages, subImages)
      } else {
        const [counts] = take(2)
        this.ci0[counts] = di.values.length
        this.ci0[counts + 1] = Math.max(di.values.length - 1, 0)
        arrays.push(di.values)
      }
    }

    // t0 and t1 hold the incoming float and integer attributes, t2 the curve tables; arrays have their own buffers.
    const extra = module.resources.filter(([kind, register, , volume]) => kind === 't' && register > 2 && !volume).map((r) => r[1])
    if (extra.length < arrays.length) throw new Error('array buffers not found')
    this.srv[2] = Float32Array.from(luts)
    arrays.forEach((values, i) => { this.srv[extra[i]] = values })
    for (const [kind, register, isInt] of module.resources) {
      if (kind === 't' && register > 2 && !this.srv[register]) this.srv[register] = isInt ? new Int32Array(1) : new Float32Array(1)
      if (kind === 'u' && register > 2 && !this.uav[register]) this.uav[register] = isInt ? new Int32Array(64) : new Float32Array(64)
    }

    new Uint8Array(this.external).set(externals.subarray(0, maxWords * 4))
    const ci = [this.ci0, new Int32Array(this.external), new Int32Array(this.external)]
    const cf = [this.cf0, new Float32Array(this.external), new Float32Array(this.external)]

    const sample = [0, 0, 0, 0]
    const texZero = [0, 0, 0, 0, 0]
    const bits = new DataView(new ArrayBuffer(4))
    this.rt = {
      ci, cf, srv: this.srv, uav: this.uav,
      add: (_: number, offset: number, value: number) => {
        const old = this.counts[offset] ?? 0
        this.counts[offset] = old + value
        return old
      },
      atomic: (reg: number, op: number, offset: number, value: number) => {
        const buf = reg === 2 ? this.counts : this.uav[reg]
        if (!buf) return 0
        const old = (buf[offset] ?? 0) | 0
        let next = old
        switch (op) {
          case 1: next = old & value; break
          case 2: next = old | value; break
          case 3: next = old ^ value; break
          case 4: next = Math.min(old, value); break
          case 5: next = Math.max(old, value); break
          case 6: next = Math.min(old >>> 0, value >>> 0) | 0; break
          case 7: next = Math.max(old >>> 0, value >>> 0) | 0; break
          case 8: next = value | 0; break
        }
        buf[offset] = next
        return old
      },
      texLoad: () => texZero,
      rawLoad: () => texZero,
      sample: (_: number, u: number, v: number, w: number) => { field(u, v, w, sample); return sample },
      min: (a: number, b: number) => (a !== a ? b : b !== b ? a : Math.min(a, b)),
      max: (a: number, b: number) => (a !== a ? b : b !== b ? a : Math.max(a, b)),
      roundEven: (x: number) => { const r = Math.round(x); return r - x === 0.5 && r % 2 !== 0 ? r - 1 : r },
      floatBits: (x: number) => { bits.setFloat32(0, x); return bits.getInt32(0) },
      bitsFloat: (x: number) => { bits.setInt32(0, x); return bits.getFloat32(0) },
    }
  }

  /** A new particle with unique id `id`, or null when the shader kills it at once. */
  spawn(id: number, tick: GpuTick): GpuParticleState | null {
    return this.run({ f: new Float32Array(this.floatCount), i: new Int32Array(this.intCount) }, tick, id, true)
  }

  /** One tick of a living particle, in place; null when it has died. */
  update(p: GpuParticleState, tick: GpuTick): GpuParticleState | null {
    return this.run(p, tick, 0, false)
  }

  private run(p: GpuParticleState, tick: GpuTick, id: number, spawning: boolean) {
    const ci = this.ci0, cf = this.cf0, o = tick.owner
    // No spawn groups beyond the first.
    ci.fill(0x7fffffff, 4, 12)
    ci.fill(0, 12, 44)
    // Non-deterministic shaders seed RNG from cb0[0].w (EmitterTickCounter/RandomSeedOffset) + threadId (%21 = 0).
    // Keep %21 = 0 for single-thread buffer indexing, and give each particle its own deterministic seed in ci[3].
    if (spawning) {
      ci[3] = (tick.seed ^ Math.imul(id + 1, 0x9e3779b1)) | 0
    } else {
      const pid = this.uniqueIdSlot >= 0 ? p.i[this.uniqueIdSlot] : id
      const step = Math.round(tick.time * 60)
      ci[3] = (tick.seed ^ Math.imul(pid + 1, 0x9e3779b1) ^ Math.imul(step, 0x85ebca6b)) | 0
    }
    // Spawn count, float and integer attribute strides, where the incoming particle count is.
    ci.set([spawning ? 1 : 0, 1, 1, spawning ? -1 : 0], 44)
    ci[48] = 1 // where the survivors are counted
    cf[50] = tick.dt
    cf[51] = tick.dt > 0 ? 1 / tick.dt : 0
    cf[52] = tick.time
    ci[60] = tick.seed
    const engine = this.engine
    // Four matrices precede the owner block when the shader uses transforms: local to world, world to local, and
    // both again without scale (the same here).
    if (engine >= 132) {
      const toWorld = [...o.x, 0, ...o.y, 0, ...o.z, 0, ...o.at, 1]
      const dot = (a: number[]) => a[0] * o.at[0] + a[1] * o.at[1] + a[2] * o.at[2]
      const toLocal = [
        o.x[0], o.y[0], o.z[0], 0, o.x[1], o.y[1], o.z[1], 0, o.x[2], o.y[2], o.z[2], 0,
        -dot(o.x), -dot(o.y), -dot(o.z), 1,
      ]
      cf.set(toWorld, engine - 64)
      cf.set(toLocal, engine - 48)
      cf.set(toWorld, engine - 32)
      cf.set(toLocal, engine - 16)
    }
    for (const base of [engine, engine + 32]) {
      cf.fill(0, base, base + 32)
      cf.set(quaternion(o), base)
      cf.set(o.at, base + 4)
      cf.set(o.x, base + 12)
      cf.set(o.y, base + 16)
      cf.set(o.z, base + 20)
      cf.set([1, 1, 1], base + 24)
    }
    ci[this.seeds] = id
    cf[this.seeds + 1] = 1
    ci[this.seeds + 2] = tick.seed
    ci[this.seeds + 3] = 0
    cf[this.seeds + 4] = tick.emitterAge

    this.counts.fill(0)
    this.counts[0] = spawning ? 0 : 1
    const outF = new Float32Array(this.floatCount), outI = new Int32Array(Math.max(this.intCount, 1))
    this.srv[0] = p.f
    this.srv[1] = p.i
    this.uav[0] = outI
    this.uav[1] = outF
    this.uav[2] = this.counts
    this.module.default(this.rt)
    if (this.counts[1] !== 1) return null
    p.f.set(outF)
    p.i.set(outI.subarray(0, this.intCount))
    return p
  }
}

function quaternion({ x, y, z }: GpuTransform): [number, number, number, number] {
  const trace = x[0] + y[1] + z[2]
  if (trace > 0) {
    const s = Math.sqrt(trace + 1) * 2
    return [(y[2] - z[1]) / s, (z[0] - x[2]) / s, (x[1] - y[0]) / s, s / 4]
  }
  if (x[0] > y[1] && x[0] > z[2]) {
    const s = Math.sqrt(1 + x[0] - y[1] - z[2]) * 2
    return [s / 4, (y[0] + x[1]) / s, (z[0] + x[2]) / s, (y[2] - z[1]) / s]
  }
  if (y[1] > z[2]) {
    const s = Math.sqrt(1 + y[1] - x[0] - z[2]) * 2
    return [(y[0] + x[1]) / s, s / 4, (z[1] + y[2]) / s, (z[0] - x[2]) / s]
  }
  const s = Math.sqrt(1 + z[2] - x[0] - y[1]) * 2
  return [(z[0] + x[2]) / s, (z[1] + y[2]) / s, s / 4, (x[1] - y[0]) / s]
}

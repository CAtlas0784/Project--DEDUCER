// Drives a Niagara system's VectorVM scripts over time the way Unreal ticks them: system spawn once, then every step
// system update, particle update, and the spawns the system asked for. Steps are fixed, and state is kept every half
// second, so seeking anywhere gives the same particles as playing up to it.

import {
  base64Bytes, DataSet, decodeFlat, layoutOf, Rng, runScript,
  type Instr, type Layout, type VmEmitter, type VmExternal, type VmProgram, type VmScript,
} from './niagaraVm'
import { gpuKernel, identityOwner, type GpuKernel, type GpuOwner, type GpuParticle } from './niagaraGpu'

export const VM_STEP = 1 / 60
const CHECKPOINT_STEPS = 30
export const MAX_PARTICLES = 4000

type Prepared = { script: VmScript; code: Instr[]; layout: Layout; params: Uint8Array; literals: Uint8Array }

function prepare(script: VmScript | null): Prepared | null {
  if (!script) return null
  return { script, code: decodeFlat(script.code), layout: layoutOf(script.attributes), params: base64Bytes(script.paramData), literals: base64Bytes(script.literals) }
}

type EmitterState = { particles: DataSet | null; totalSpawned: number; rng: Rng; nextId: { value: number }; age: number; gpu: GpuParticle[] }
type State = { step: number; system: DataSet | null; emitters: EmitterState[] }

function cloneState(s: State): State {
  return {
    step: s.step,
    system: s.system?.clone() ?? null,
    emitters: s.emitters.map((e) => ({ particles: e.particles?.clone() ?? null, totalSpawned: e.totalSpawned, rng: new Rng(e.rng.state), nextId: { value: e.nextId.value }, age: e.age, gpu: e.gpu.map((q) => ({ ...q, p: [...q.p], v: [...q.v] }) as GpuParticle) })),
  }
}

/** Values the game fills in by name; anything not listed reads as zero and is reported. */
type Context = { emitters?: EmitterState[];  time: number; dt: number; systemAge: number; system?: DataSet | null; emitter?: { name: string; state: EmitterState; numParticles: number; seed: number }; spawn?: { count: number; startDt: number; interval: number; group: number } }

const IDENTITY = [1, 0, 0, 0, 0, 1, 0, 0, 0, 0, 1, 0, 0, 0, 0, 1]

export class VmSystemSim {
  readonly unknownParams = new Set<string>()
  readonly unsupported = new Set<string>()
  private readonly sysSpawn: Prepared | null
  private readonly sysUpdate: Prepared | null
  private readonly emitters: { data: VmEmitter; spawn: Prepared | null; update: Prepared | null; kernel: GpuKernel | null }[]
  /** Vector fields the GPU kernels sample, by asset path; fill them before `evaluate`. */
  readonly fields = new Map<string, Float32Array>()
  /** Where the component stands, for GPU kernels that work in world space. */
  owner: GpuOwner = identityOwner
  private readonly userData: Uint8Array
  private readonly user = new Map<string, number[]>()
  private readonly checkpoints = new Map<number, State>()
  private current: State

  readonly program: VmProgram

  constructor(program: VmProgram, userOverrides?: Record<string, number[]>) {
    this.program = program
    this.sysSpawn = prepare(program.systemSpawn)
    this.sysUpdate = prepare(program.systemUpdate)
    this.emitters = program.emitters.map((e) => ({ data: e, spawn: prepare(e.spawn), update: prepare(e.update), kernel: e.simTarget === 'CPUSim' ? null : gpuKernel(program.path, e.name) }))
    this.userData = base64Bytes(program.userData)
    const dv = new DataView(this.userData.buffer, this.userData.byteOffset, this.userData.byteLength)
    for (const p of program.userParams) {
      if (!p.lanes) continue
      this.user.set(p.name, [...p.lanes].map((lane, k) => {
        const at = p.offset + k * 4
        if (at + 4 > this.userData.byteLength) return 0
        return lane === 'i' ? dv.getInt32(at, true) : dv.getFloat32(at, true)
      }))
    }
    for (const [k, v] of Object.entries(userOverrides ?? {})) this.user.set(k, v)
    this.current = this.initial()
    this.checkpoints.set(0, cloneState(this.current))
  }

  /** True when every emitter that renders runs on the CPU VM (GPU emitters have no bytecode). */
  get runnable() {
    return this.sysUpdate != null && this.emitters.some((e) => (e.spawn && e.update) || e.kernel)
  }

  /** The vector fields to fetch before running. */
  get fieldPaths() { return [...new Set(this.emitters.flatMap((e) => (e.kernel ? [e.kernel.field] : [])))] }

  /** Particles of the transcribed GPU emitters after the last `evaluate`, by emitter name. */
  gpuParticles(): Map<string, GpuParticle[]> {
    return new Map(this.emitters.flatMap((e, i) => (e.kernel ? [[e.data.name, this.current.emitters[i].gpu] as const] : [])))
  }

  private initial(): State {
    return {
      step: 0,
      system: null,
      emitters: this.emitters.map((e, i) => ({
        particles: null, totalSpawned: 0, age: 0, nextId: { value: 0 },
        rng: new Rng((e.data.randomSeed ^ Math.imul(i + 1, 0x9e3779b1)) | 0), gpu: [],
      })),
    }
  }

  /** Particles of each emitter (by emitter name) at `time` seconds, in Unreal space. */
  evaluate(time: number): Map<string, DataSet | null> {
    const target = Math.max(0, Math.floor(time / VM_STEP + 1e-6))
    if (target < this.current.step) {
      let best = 0
      for (const k of this.checkpoints.keys()) if (k <= target && k > best) best = k
      this.current = cloneState(this.checkpoints.get(best)!)
    }
    while (this.current.step < target) {
      this.tick(this.current)
      if (this.current.step % CHECKPOINT_STEPS === 0 && !this.checkpoints.has(this.current.step)) this.checkpoints.set(this.current.step, cloneState(this.current))
    }
    const out = new Map<string, DataSet | null>()
    this.emitters.forEach((e, i) => out.set(e.data.name, this.current.emitters[i].particles))
    return out
  }

  /** One Unreal tick. */
  private tick(s: State) {
    const dt = VM_STEP
    const time = s.step * dt
    const rng = s.emitters[0]?.rng ?? new Rng(1)
    const ctx: Context = { time, dt, systemAge: time, emitters: s.emitters }

    // System: spawn on the first tick, then update every tick (including the first, like Unreal).
    if (!s.system && this.sysSpawn) s.system = this.runSystem(this.sysSpawn, null, ctx, rng)
    if (this.sysUpdate) s.system = this.runSystem(this.sysUpdate, s.system, ctx, rng)

    ctx.system = s.system
    this.emitters.forEach((e, i) => {
      const es = s.emitters[i]
      const name = e.data.name
      const state = s.system?.read(`${name}.ExecutionState`, 0)?.[0] ?? 0
      if (e.kernel) { this.tickKernel(e.kernel, es, s.system, name, state, dt); return }
      if (!e.update || !e.spawn) return
      if (state >= 2) { es.particles = null; return }
      const layout = e.update.layout
      const seed = e.data.randomSeed
      // Update what is alive.
      let next = new DataSet(layout, Math.max(16, (es.particles?.count ?? 0) + 16))
      if (es.particles && es.particles.count > 0) {
        this.runParticles(e.update, es.particles, next, es.particles.count, { ...ctx, emitter: { name, state: es, numParticles: es.particles.count, seed } }, es)
      }
      // Spawn what the system asked for.
      if (state === 0 && s.system) {
        for (const attr of this.spawnInfoNames(s.system, name)) {
          const info = s.system.read(attr, 0)
          if (!info) continue
          const [count, startDt, interval, group] = info
          const n = Math.min(Math.max(0, Math.round(count)), MAX_PARTICLES - next.count)
          if (n <= 0) continue
          next.ensure(next.count + n)
          this.runParticles(e.spawn, null, next, n, {
            ...ctx, emitter: { name, state: es, numParticles: next.count, seed }, spawn: { count: n, startDt, interval, group },
          }, es)
          es.totalSpawned += n
        }
      }
      es.particles = next
      es.age += dt
    })
    s.step++
  }

  private tickKernel(kernel: GpuKernel, es: EmitterState, system: DataSet | null, name: string, state: number, dt: number) {
    const field = this.fields.get(kernel.field)
    if (!field || state >= 2) { es.gpu = []; return }
    es.gpu = es.gpu.filter((p) => kernel.update(p, dt, this.owner, field))
    if (state !== 0 || !system) return
    const box = this.user.get('User.Location_Box Size') ?? [1, 1, 1]
    for (const attr of this.spawnInfoNames(system, name)) {
      const info = system.read(attr, 0)
      if (!info) continue
      const [count, startDt, interval] = info
      const n = Math.min(Math.max(0, Math.round(count)), MAX_PARTICLES - es.gpu.length)
      for (let i = 0; i < n; i++) {
        // Spawned part of the way through the tick, then updated for the rest of it.
        const p = kernel.spawn(es.totalSpawned++, box, this.owner, field)
        if (kernel.update(p, Math.max(0, dt - (startDt + i * interval)), this.owner, field)) es.gpu.push(p)
      }
    }
  }

  private spawnInfoNames(system: DataSet, emitter: string): string[] {
    const names: string[] = []
    for (const a of this.sysUpdate?.script.attributes ?? []) if (a.type === 'NiagaraSpawnInfo' && a.name.startsWith(emitter + '.')) names.push(a.name)
    void system
    return names
  }

  private runSystem(p: Prepared, input: DataSet | null, ctx: Context, rng: Rng): DataSet {
    const out = new DataSet(p.layout, 1)
    runScript(p.code, p.script.temps, {
      constants: this.constants(p, ctx), input, instance: this.instanceData(p, ctx), output: out, count: 1, rng, externals: p.script.externals,
      external: (fn, ins, insI, outs, count) => this.external(fn, ins, insI, outs, count), nextId: { value: 0 },
    })
    return out
  }

  private instanceData(p: Prepared, ctx: Context) {
    const params = p.script.instanceParams ?? []
    const floats: Float32Array[] = [], ints: Int32Array[] = []
    for (const param of params) {
      const v = this.instanceValue(param.name, ctx)
      if (!v) this.unknownParams.add(param.name)
      for (let k = 0; k < param.floats; k++) floats[param.floatStart + k] = Float32Array.of(v?.[k] ?? 0)
      for (let k = 0; k < param.ints; k++) ints[param.intStart + k] = Int32Array.of(v?.[k] ?? 0)
    }
    return { floats, ints }
  }

  private instanceValue(name: string, ctx: Context): number[] | null {
    const per = /^Engine\.(.+)\.(NumParticles|SpawnCountScale|TotalSpawnedParticles|InstanceSeed)$/.exec(name)
    if (per) {
      const index = this.emitters.findIndex((e) => e.data.name === per[1])
      const es = index >= 0 ? ctx.emitters?.[index] : undefined
      if (per[2] === 'SpawnCountScale') return [1]
      if (per[2] === 'NumParticles') return [es ? (this.emitters[index].kernel ? es.gpu.length : es.particles?.count ?? 0) : 0]
      if (per[2] === 'TotalSpawnedParticles') return [es?.totalSpawned ?? 0]
      return [index >= 0 ? this.emitters[index].data.randomSeed : 0]
    }
    switch (name) {
      case 'Engine.Owner.ExecutionState': return [0] // active
      case 'Engine.Owner.LODDistanceFraction': return [0] // nearest
      case 'Engine.System.RandomSeed': return [0]
    }
    return this.valueOf(name, ctx)
  }

  private runParticles(p: Prepared, input: DataSet | null, output: DataSet, count: number, ctx: Context, es: EmitterState) {
    runScript(p.code, p.script.temps, {
      constants: this.constants(p, ctx), input, output, count, rng: es.rng, externals: p.script.externals,
      external: (fn, ins, insI, outs, n) => this.external(fn, ins, insI, outs, n), nextId: es.nextId,
    })
  }

  /** The constant table: engine buffers, the parameter store filled in by name, then the literals. */
  private constants(p: Prepared, ctx: Context): DataView {
    const s = p.script
    const buf = new Uint8Array(s.engineBytes + p.params.byteLength + p.literals.byteLength)
    const dv = new DataView(buf.buffer)
    const frames = s.engineBytes / 640 >= 1 ? s.engineBytes / 640 : 0
    if (frames === 0) this.writeGlobal(dv, 0, ctx)
    for (let f = 0; f < frames; f++) this.writeEngine(dv, f * 640, ctx)
    buf.set(p.params, s.engineBytes)
    for (const param of s.params) {
      if (!param.lanes) continue
      const name = param.name.startsWith('PREV_') ? param.name.slice(5) : param.name
      const v = this.valueOf(name, ctx)
      if (!v) { this.unknownParams.add(name); continue }
      for (let k = 0; k < param.lanes.length; k++) {
        const at = s.engineBytes + param.offset + k * 4
        if (at + 4 > s.engineBytes + p.params.byteLength) break
        if (param.lanes[k] === 'i') dv.setInt32(at, v[k] ?? 0, true)
        else dv.setFloat32(at, v[k] ?? 0, true)
      }
    }
    buf.set(p.literals, s.engineBytes + p.params.byteLength)
    return dv
  }

  private writeGlobal(dv: DataView, at: number, ctx: Context) {
    dv.setFloat32(at + 0, ctx.dt, true) // WorldDeltaTime
    dv.setFloat32(at + 4, ctx.dt, true) // EngineDeltaTime
    dv.setFloat32(at + 8, 1 / ctx.dt, true) // EngineInvDeltaTime
    dv.setFloat32(at + 12, ctx.time, true) // EngineTime
    dv.setFloat32(at + 16, ctx.time, true) // EngineRealTime
    dv.setInt32(at + 20, 3, true) // QualityLevel
  }

  /** Global (32), System (64), Owner (512), Emitter (32): the 640 bytes before a particle script's parameters. */
  private writeEngine(dv: DataView, at: number, ctx: Context) {
    this.writeGlobal(dv, at, ctx)
    const sys = at + 32
    dv.setFloat32(sys + 12, ctx.systemAge, true) // EngineSystemAge
    dv.setInt32(sys + 20, Math.round(ctx.time / ctx.dt), true) // EngineTickCount
    dv.setInt32(sys + 24, this.emitters.length, true) // EngineEmitterCount
    dv.setInt32(sys + 28, this.emitters.length, true) // EngineAliveEmitterCount
    const owner = at + 96
    for (let m = 0; m < 6; m++) IDENTITY.forEach((v, k) => dv.setFloat32(owner + m * 64 + k * 4, v, true))
    dv.setFloat32(owner + 384 + 12, 1, true) // Rotation quat w
    dv.setFloat32(owner + 432, 1, true) // XAxis
    dv.setFloat32(owner + 448 + 4, 1, true) // YAxis
    dv.setFloat32(owner + 464 + 8, 1, true) // ZAxis
    for (let k = 0; k < 3; k++) dv.setFloat32(owner + 480 + k * 4, 1, true) // Scale
    const em = at + 608
    if (ctx.emitter) {
      dv.setInt32(em + 0, ctx.emitter.numParticles, true)
      dv.setInt32(em + 4, ctx.emitter.state.totalSpawned, true)
      dv.setFloat32(em + 8, 1, true) // SpawnCountScale
      dv.setFloat32(em + 12, ctx.emitter.state.age, true)
      dv.setInt32(em + 16, ctx.emitter.seed, true)
      dv.setInt32(em + 20, ctx.emitter.seed, true)
    }
  }

  private valueOf(name: string, ctx: Context): number[] | null {
    if (name.startsWith('__INTERNAL__')) return [0]
    const user = this.user.get(name)
    if (user) return user
    const em = ctx.emitter?.name
    switch (name) {
      case 'Engine.DeltaTime': case 'Engine.WorldDeltaTime': return [ctx.dt]
      case 'Engine.InverseDeltaTime': return [1 / ctx.dt]
      case 'Engine.Time': case 'Engine.RealTime': return [ctx.time]
      case 'Engine.ExecutionCount': return [ctx.spawn?.count ?? ctx.emitter?.numParticles ?? 1]
      case 'Engine.System.Age': return [ctx.systemAge]
      case 'Engine.System.TickCount': return [Math.round(ctx.time / ctx.dt)]
      case 'Engine.Owner.Position': case 'Engine.Owner.Velocity': case 'Engine.Owner.LWCTile': return [0, 0, 0]
      case 'Engine.Owner.Scale': return [1, 1, 1]
      case 'Engine.Owner.Rotation': return [0, 0, 0, 1]
      case 'Engine.Owner.SystemLocalToWorld': case 'Engine.Owner.SystemWorldToLocal': case 'Engine.Owner.SystemLocalToWorldNoScale':
      case 'Engine.Owner.SystemWorldToLocalNoScale': case 'Engine.Owner.SystemLocalToWorldTransposed': case 'Engine.Owner.SystemWorldToLocalTransposed':
        return IDENTITY
      case 'Engine.Emitter.NumParticles': return [ctx.emitter?.numParticles ?? 0]
      case 'Engine.Emitter.TotalSpawnedParticles': return [ctx.emitter?.state.totalSpawned ?? 0]
      case 'Engine.Emitter.SpawnCountScale': return [1]
      case 'Emitter.RandomSeed': return [ctx.emitter?.seed ?? this.emitters[0]?.data.randomSeed ?? 0]
    }
    // System and emitter values the system scripts computed this tick reach particle scripts by name.
    const fromSystem = ctx.system?.read(name, 0)
    if (fromSystem) return fromSystem
    if (em && name.startsWith(em + '.')) {
      switch (name.slice(em.length + 1)) {
        case 'InterpSpawnStartDt': return [ctx.spawn?.startDt ?? 0]
        case 'SpawnInterval': return [ctx.spawn?.interval ?? 0]
        case 'SpawnGroup': return [ctx.spawn?.group ?? 0]
        case 'SpawnRate': return [ctx.spawn && ctx.spawn.interval > 0 ? 1 / ctx.spawn.interval : 0]
        case 'DistanceTraveled': return [0]
      }
    }
    return null
  }

  private external(fn: VmExternal, ins: Float32Array[], insI: Int32Array[], outs: { f: Float32Array; i: Int32Array }[], count: number) {
    if (fn.lut && fn.lutChannels) {
      const ch = fn.lutChannels, lut = fn.lut, samples = Math.floor(lut.length / ch)
      const min = fn.lutMinTime ?? 0, range = Math.max(1e-6, (fn.lutMaxTime ?? 1) - min)
      const x = ins[0]
      for (let i = 0; i < count; i++) {
        const u = Math.min(Math.max(((x ? x[i] : 0) - min) / range, 0), 1) * (samples - 1)
        const a = Math.floor(u), b = Math.min(a + 1, samples - 1), w = u - a
        for (let c = 0; c < ch && c < outs.length; c++) outs[c].f[i] = lut[a * ch + c] * (1 - w) + lut[b * ch + c] * w
      }
      return
    }
    if (fn.function === 'GetSubUVDetails') {
      const [sx, sy] = fn.subImageSize ?? [1, 1]
      for (let i = 0; i < count; i++) {
        // Outputs: blend enabled (bool), then the sub image size.
        if (outs[0]) outs[0].i[i] = fn.subImageBlend ? -1 : 0
        if (outs[1]) outs[1].f[i] = sx
        if (outs[2]) outs[2].f[i] = sy
      }
      return
    }
    if (fn.values && fn.function === 'Get') {
      const per = Math.max(1, outs.length), len = Math.floor(fn.values.length / per)
      for (let i = 0; i < count; i++) {
        const idx = Math.min(Math.max(insI[0]?.[i] ?? 0, 0), Math.max(0, len - 1))
        for (let c = 0; c < outs.length; c++) outs[c].f[i] = fn.values[idx * per + c] ?? 0
      }
      return
    }
    if (fn.values && fn.function === 'Length') {
      const per = 1
      for (let i = 0; i < count; i++) outs[0].i[i] = Math.floor(fn.values.length / per)
      return
    }
    this.unsupported.add(`${fn.dataInterface}::${fn.function}`)
    for (const o of outs) o.f.fill(0, 0, count)
  }
}

/**
 * Particles in the renderer's terms: Unreal (X, Y, Z) cm become three.js (X, Z, Y) m, the same mapping as the rest
 * of the viewer. Attributes an emitter does not write keep the renderer's neutral value.
 */
/** A mesh orientation from Unreal axes: swapping Y and Z mirrors space, so the axis is mirrored and the angle reversed. */
function meshEuler(x: number, y: number, z: number, w: number) {
  const qx = -x, qy = -z, qz = -y, qw = w
  // Euler XYZ (three.js default order) from the quaternion.
  const m11 = 1 - 2 * (qy * qy + qz * qz), m12 = 2 * (qx * qy - qz * qw), m13 = 2 * (qx * qz + qy * qw)
  const m22 = 1 - 2 * (qx * qx + qz * qz), m23 = 2 * (qy * qz - qx * qw), m32 = 2 * (qy * qz + qx * qw), m33 = 1 - 2 * (qx * qx + qy * qy)
  const ry = Math.asin(Math.max(-1, Math.min(1, m13)))
  const [rx, rz] = Math.abs(m13) < 0.9999999 ? [Math.atan2(-m23, m33), Math.atan2(-m12, m11)] : [Math.atan2(m32, m22), 0]
  const deg = 180 / Math.PI
  return { rxDeg: rx * deg, ryDeg: ry * deg, rzDeg: rz * deg }
}

export function gpuSamples(particles: GpuParticle[]): import('./vfxSim').ParticleSample[] {
  return particles.map((p) => ({
    spawnIndex: p.id, age: p.age, lifetime: p.life, normalizedAge: p.age / p.life,
    px: p.p[0] / 100, py: p.p[2] / 100, pz: p.p[1] / 100,
    vx: p.v[0] / 100, vy: p.v[2] / 100, vz: p.v[1] / 100,
    sx: p.q ? p.size[0] : p.size[0] / 100, sy: p.q ? p.size[0] : p.size[1] / 100, sz: p.q ? p.size[0] : 1,
    r: p.color[0], g: p.color[1], b: p.color[2], a: p.color[3],
    subImage: p.frame, rotDeg: p.rot, ...(p.q ? meshEuler(...p.q) : { rxDeg: 0, ryDeg: 0, rzDeg: 0 }),
    d0: p.dyn?.[0] ?? 0, d1: p.dyn?.[1] ?? 0, d2: p.dyn?.[2] ?? 0, d3: p.dyn?.[3] ?? 0,
  }))
}

export function toParticleSamples(ds: DataSet | null): import('./vfxSim').ParticleSample[] {
  const out: import('./vfxSim').ParticleSample[] = []
  if (!ds) return out
  const get = (name: string) => ds.layout.byName.get(name)
  const pos = get('Position'), vel = get('Velocity'), col = get('Color'), size = get('SpriteSize'), rot = get('SpriteRotation')
  const sub = get('SubImageIndex'), age = get('Age'), life = get('Lifetime'), nage = get('NormalizedAge'), id = get('UniqueID')
  const align = get('SpriteAlignment'), facing = get('SpriteFacing')
  const scale = get('Scale'), orient = get('MeshOrientation'), dyn = get('DynamicMaterialParameter'), width = get('RibbonWidth')
  const f = (c: { kind: 'f' | 'i'; index: number }[] | undefined, k: number, i: number, d: number) => {
    const comp = c?.[k]
    if (!comp) return d
    return comp.kind === 'f' ? ds.floats[comp.index][i] : ds.ints[comp.index][i]
  }
  for (let i = 0; i < ds.count; i++) {
    const lifetime = f(life, 0, i, 1)
    const a = f(age, 0, i, 0)
    const euler = orient ? meshEuler(f(orient, 0, i, 0), f(orient, 1, i, 0), f(orient, 2, i, 0), f(orient, 3, i, 1)) : { rxDeg: 0, ryDeg: 0, rzDeg: 0 }
    const sx = size ? f(size, 0, i, 10) / 100 : scale ? f(scale, 0, i, 1) : width ? f(width, 0, i, 10) / 100 : 0.1
    const sy = size ? f(size, 1, i, 10) / 100 : scale ? f(scale, 2, i, 1) : sx
    out.push({
      spawnIndex: f(id, 0, i, i),
      age: a,
      lifetime,
      normalizedAge: nage ? f(nage, 0, i, 0) : lifetime > 0 ? a / lifetime : 0,
      px: f(pos, 0, i, 0) / 100, py: f(pos, 2, i, 0) / 100, pz: f(pos, 1, i, 0) / 100,
      vx: f(vel, 0, i, 0) / 100, vy: f(vel, 2, i, 0) / 100, vz: f(vel, 1, i, 0) / 100,
      sx, sy, sz: scale ? f(scale, 1, i, 1) : 1,
      r: f(col, 0, i, 1), g: f(col, 1, i, 1), b: f(col, 2, i, 1), a: f(col, 3, i, 1),
      subImage: f(sub, 0, i, 0),
      rotDeg: f(rot, 0, i, 0),
      ...euler,
      d0: f(dyn, 0, i, 0), d1: f(dyn, 1, i, 0), d2: f(dyn, 2, i, 0), d3: f(dyn, 3, i, 0),
      align: align ? [f(align, 0, i, 0), f(align, 2, i, 0), f(align, 1, i, 0)] : undefined,
      facing: facing ? [f(facing, 0, i, 0), f(facing, 2, i, 0), f(facing, 1, i, 0)] : undefined,
    })
  }
  return out
}

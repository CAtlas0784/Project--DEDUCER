// Runs Niagara's legacy VectorVM bytecode (UE 5.4) as cooked in the game: the system scripts work out how many
// particles each emitter spawns, then the particle spawn and update scripts move them. Everything runs in Unreal's own
// space (Z up, centimetres); callers convert when they read particles out.

export type VmParam = { name: string; offset: number; type: string; lanes: string }
export type VmAttribute = { name: string; type: string; lanes: string }
export type VmExternal = {
  function: string; owner: string; dataInterface: string; inputs: number; outputs: number
  lut?: number[] | null; lutChannels?: number; lutMinTime?: number; lutMaxTime?: number
  subImageSize?: number[] | null; subImageBlend?: boolean; values?: number[] | null
}
export type VmInstanceParam = { name: string; floatStart: number; floats: number; intStart: number; ints: number }
export type VmScript = {
  instanceParams?: VmInstanceParam[]
  usage: string; code: number[]; temps: number; engineBytes: number; paramSize: number
  paramData: string; literals: string; params: VmParam[]; attributes: VmAttribute[]; externals: VmExternal[]
}
export type VmGpuDi = {
  kind: string; className: string
  lut?: number[] | null; minTime?: number; invRange?: number; samplesMinusOne?: number
  fieldPath?: string | null; minBounds?: number[] | null; maxBounds?: number[] | null
  subImageSize?: number[] | null; values?: number[] | null
}
export type VmGpuShader = {
  hash: string; attributes: VmAttribute[]; dataInterfaces: VmGpuDi[]
  params: VmParam[]; paramData: string
}
export type VmEmitter = {
  name: string; simTarget: string; localSpace: boolean; deterministic: boolean; randomSeed: number
  spawn: VmScript | null; update: VmScript | null; renderers: string[]; gpuShader?: VmGpuShader | null
}
export type VmProgram = {
  path: string; systemSpawn: VmScript | null; systemUpdate: VmScript | null; emitters: VmEmitter[]
  userParams: VmParam[]; userData: string; warnings: string[]
}

// Opcodes, in EVectorVMOp order (see src/Deducer.Media/NiagaraVm.cs, validated on every script in the game).
const OP_NAMES = [
  'done', 'add', 'sub', 'mul', 'div', 'mad', 'lerp', 'rcp', 'rsq', 'sqrt', 'neg', 'abs', 'exp', 'exp2', 'log', 'log2', 'sin', 'cos',
  'tan', 'asin', 'acos', 'atan', 'atan2', 'ceil', 'floor', 'fmod', 'frac', 'trunc', 'clamp', 'min', 'max', 'pow', 'round', 'sign',
  'step', 'random', 'noise', 'cmplt', 'cmple', 'cmpgt', 'cmpge', 'cmpeq', 'cmpneq', 'select', 'addi', 'subi', 'muli', 'divi',
  'clampi', 'mini', 'maxi', 'absi', 'negi', 'signi', 'randomi', 'cmplti', 'cmplei', 'cmpgti', 'cmpgei', 'cmpeqi', 'cmpneqi',
  'bit_and', 'bit_or', 'bit_xor', 'bit_not', 'bit_lshift', 'bit_rshift', 'logic_and', 'logic_or', 'logic_xor', 'logic_not',
  'f2i', 'i2f', 'f2b', 'b2f', 'i2b', 'b2i', 'inputdata_float', 'inputdata_int32', 'inputdata_half', 'inputdata_noadvance_float',
  'inputdata_noadvance_int32', 'inputdata_noadvance_half', 'outputdata_float', 'outputdata_int32', 'outputdata_half',
  'acquireindex', 'external_func_call', 'exec_index', 'noise2D', 'noise3D', 'enter_stat_scope', 'exit_stat_scope', 'update_id',
  'acquire_id', 'half_to_float',
] as const
const OP = Object.fromEntries(OP_NAMES.map((n, i) => [n, i])) as Record<(typeof OP_NAMES)[number], number>

/** Ops whose sources are ints (or bool masks); the rest of the math ops read floats. */
const INT_SOURCES = new Set<number>([
  OP.select, OP.addi, OP.subi, OP.muli, OP.divi, OP.clampi, OP.mini, OP.maxi, OP.absi, OP.negi, OP.signi, OP.randomi, OP.cmplti, OP.cmplei,
  OP.cmpgti, OP.cmpgei, OP.cmpeqi, OP.cmpneqi, OP.bit_and, OP.bit_or, OP.bit_xor, OP.bit_not, OP.bit_lshift, OP.bit_rshift, OP.logic_and,
  OP.logic_or, OP.logic_xor, OP.logic_not, OP.i2f, OP.i2b, OP.b2f, OP.b2i,
])

export type Instr = { op: number; consts: number; args: number[] }

export function decodeFlat(code: number[]): Instr[] {
  const out: Instr[] = []
  for (let p = 0; p < code.length;) {
    const op = code[p], consts = code[p + 1], n = code[p + 2]
    out.push({ op, consts, args: code.slice(p + 3, p + 3 + n) })
    p += 3 + n
  }
  return out
}

export function base64Bytes(b64: string): Uint8Array {
  if (!b64) return new Uint8Array(0)
  if (typeof atob === 'function') return Uint8Array.from(atob(b64), (c) => c.charCodeAt(0))
  return new Uint8Array((globalThis as unknown as { Buffer: { from(s: string, e: string): Uint8Array } }).Buffer.from(b64, 'base64'))
}

/** Where each attribute's components live: float and int components are numbered separately, in attribute order. */
export type Layout = { floats: number; ints: number; byName: Map<string, { kind: 'f' | 'i'; index: number }[]> }

export function layoutOf(attributes: VmAttribute[]): Layout {
  let floats = 0, ints = 0
  const byName = new Map<string, { kind: 'f' | 'i'; index: number }[]>()
  for (const a of attributes) {
    const comps: { kind: 'f' | 'i'; index: number }[] = []
    for (const lane of a.lanes) comps.push(lane === 'i' ? { kind: 'i', index: ints++ } : { kind: 'f', index: floats++ })
    byName.set(a.name, comps)
  }
  return { floats, ints, byName }
}

/** A set of instances (particles, or the one system instance), component by component. */
export class DataSet {
  count = 0
  floats: Float32Array[]
  ints: Int32Array[]
  readonly layout: Layout
  capacity: number
  constructor(layout: Layout, capacity: number) {
    this.layout = layout
    this.capacity = capacity
    this.floats = Array.from({ length: layout.floats }, () => new Float32Array(capacity))
    this.ints = Array.from({ length: layout.ints }, () => new Int32Array(capacity))
  }
  ensure(capacity: number) {
    if (capacity <= this.capacity) return
    const grow = <T extends Float32Array | Int32Array>(a: T, make: (n: number) => T) => { const b = make(capacity); b.set(a); return b }
    this.floats = this.floats.map((a) => grow(a, (n) => new Float32Array(n)))
    this.ints = this.ints.map((a) => grow(a, (n) => new Int32Array(n)))
    this.capacity = capacity
  }
  clone(): DataSet {
    const d = new DataSet(this.layout, Math.max(1, this.count))
    d.count = this.count
    this.floats.forEach((a, i) => d.floats[i].set(a.subarray(0, this.count)))
    this.ints.forEach((a, i) => d.ints[i].set(a.subarray(0, this.count)))
    return d
  }
  /** Components of an attribute for one instance, or null when the data set has no such attribute. */
  read(name: string, instance: number): number[] | null {
    const comps = this.layout.byName.get(name)
    if (!comps) return null
    return comps.map((c) => (c.kind === 'f' ? this.floats[c.index][instance] : this.ints[c.index][instance]))
  }
}

/** Small, seedable and copyable, so a checkpoint can carry it. */
export class Rng {
  state: number
  constructor(state: number) { this.state = state }
  next(): number {
    let t = (this.state = (this.state + 0x6d2b79f5) | 0)
    t = Math.imul(t ^ (t >>> 15), t | 1)
    t ^= t + Math.imul(t ^ (t >>> 7), t | 61)
    return ((t ^ (t >>> 14)) >>> 0) / 4294967296
  }
}

export type ExternalCall = (fn: VmExternal, inputs: Float32Array[], inputsInt: Int32Array[], outputs: { f: Float32Array; i: Int32Array }[], count: number) => void

export type RunOptions = {
  constants: DataView
  input: DataSet | null
  output: DataSet
  count: number
  rng: Rng
  externals: VmExternal[]
  external: ExternalCall
  /** Data set 1 of the system scripts: what the engine knows about this instance (`inputdata 1 …`). */
  instance?: { floats: Float32Array[]; ints: Int32Array[] }
  /** Unique IDs handed out by acquire_id, carried between runs. */
  nextId: { value: number }
}

/** Runs one script over `count` instances. Instances whose acquireindex test fails are not written (that is how particles die). */
export function runScript(program: Instr[], temps: number, o: RunOptions) {
  const n = Math.max(1, o.count)
  const regBuf = Array.from({ length: temps }, () => new ArrayBuffer(n * 4))
  const regF = regBuf.map((b) => new Float32Array(b))
  const regI = regBuf.map((b) => new Int32Array(b))
  const scratchF = [new Float32Array(n), new Float32Array(n), new Float32Array(n)]
  const scratchI = scratchF.map((f) => new Int32Array(f.buffer))
  const c = o.constants
  const count = o.count

  const srcF = (instr: Instr, k: number): Float32Array => {
    const a = instr.args[k]
    if (instr.consts & (1 << k)) { const v = c.getFloat32(a, true); scratchF[k].fill(v); return scratchF[k] }
    return regF[a]
  }
  const srcI = (instr: Instr, k: number): Int32Array => {
    const a = instr.args[k]
    if (instr.consts & (1 << k)) { const v = c.getInt32(a, true); scratchI[k].fill(v); return scratchI[k] }
    return regI[a]
  }

  for (const ins of program) {
    const { op, args } = ins
    if (op === OP.done) break
    switch (op) {
      case OP.enter_stat_scope: case OP.exit_stat_scope: case OP.update_id: continue
      case OP.exec_index: { const d = regI[args[0]]; for (let i = 0; i < count; i++) d[i] = i; continue }
      case OP.inputdata_float: case OP.inputdata_noadvance_float: case OP.inputdata_half: case OP.inputdata_noadvance_half: {
        const src = (args[0] === 0 ? o.input : o.instance)?.floats[args[1]], d = regF[args[2]], adv = op === OP.inputdata_float || op === OP.inputdata_half
        for (let i = 0; i < count; i++) d[i] = src ? src[adv ? i : 0] : 0
        continue
      }
      case OP.inputdata_int32: case OP.inputdata_noadvance_int32: {
        const src = (args[0] === 0 ? o.input : o.instance)?.ints[args[1]], d = regI[args[2]], adv = op === OP.inputdata_int32
        for (let i = 0; i < count; i++) d[i] = src ? src[adv ? i : 0] : 0
        continue
      }
      case OP.acquireindex: {
        const keep = ins.consts & 1 ? null : regI[args[1]]
        const keepConst = ins.consts & 1 ? c.getInt32(args[1], true) : 0
        const d = regI[args[2]]
        o.output.ensure(o.output.count + count)
        for (let i = 0; i < count; i++) d[i] = (keep ? keep[i] : keepConst) !== 0 ? o.output.count++ : -1
        continue
      }
      case OP.outputdata_float: case OP.outputdata_half: case OP.outputdata_int32: {
        const idx = regI[args[1]]
        const comp = args[3]
        if (op === OP.outputdata_int32) {
          const dst = o.output.ints[comp], s = ins.consts & 1 ? null : regI[args[2]], k = ins.consts & 1 ? c.getInt32(args[2], true) : 0
          if (dst) for (let i = 0; i < count; i++) if (idx[i] >= 0) dst[idx[i]] = s ? s[i] : k
        } else {
          const dst = o.output.floats[comp], s = ins.consts & 1 ? null : regF[args[2]], k = ins.consts & 1 ? c.getFloat32(args[2], true) : 0
          if (dst) for (let i = 0; i < count; i++) if (idx[i] >= 0) dst[idx[i]] = s ? s[i] : k
        }
        continue
      }
      case OP.acquire_id: {
        const idx = regI[args[1]], tag = regI[args[2]]
        for (let i = 0; i < count; i++) { idx[i] = o.nextId.value++; tag[i] = 0 }
        continue
      }
      case OP.external_func_call: {
        const fn = args[0]
        const ext = o.externals[fn]
        if (!ext) continue
        const ins2: Float32Array[] = [], ins2i: Int32Array[] = []
        for (let k = 0; k < ext.inputs; k++) {
          const a = args[1 + k]
          if (a & 0x8000) { ins2.push(regF[a & 0x7fff]); ins2i.push(regI[a & 0x7fff]) }
          else { const f = new Float32Array(n).fill(c.getFloat32(a, true)); ins2.push(f); ins2i.push(new Int32Array(f.buffer)) }
        }
        const outs: { f: Float32Array; i: Int32Array }[] = []
        for (let k = 0; k < ext.outputs; k++) {
          const a = args[1 + ext.inputs + k]
          if (a === 0xffff) { const f = new Float32Array(n); outs.push({ f, i: new Int32Array(f.buffer) }) }
          else outs.push({ f: regF[a & 0x7fff], i: regI[a & 0x7fff] })
        }
        o.external(ext, ins2, ins2i, outs, count)
        continue
      }
    }

    // Math: sources, then the destination.
    const nIn = args.length - 1
    const dst = args[nIn]
    const intSrc = INT_SOURCES.has(op)
    const df = regF[dst], di = regI[dst]
    if (intSrc) {
      const a = srcI(ins, 0), b = nIn > 1 ? srcI(ins, 1) : a, cc = nIn > 2 ? srcI(ins, 2) : a
      switch (op) {
        case OP.select: for (let i = 0; i < count; i++) di[i] = a[i] !== 0 ? b[i] : cc[i]; break
        case OP.addi: for (let i = 0; i < count; i++) di[i] = (a[i] + b[i]) | 0; break
        case OP.subi: for (let i = 0; i < count; i++) di[i] = (a[i] - b[i]) | 0; break
        case OP.muli: for (let i = 0; i < count; i++) di[i] = Math.imul(a[i], b[i]); break
        case OP.divi: for (let i = 0; i < count; i++) di[i] = b[i] === 0 ? 0 : (a[i] / b[i]) | 0; break
        case OP.clampi: for (let i = 0; i < count; i++) di[i] = Math.min(Math.max(a[i], b[i]), cc[i]); break
        case OP.mini: for (let i = 0; i < count; i++) di[i] = Math.min(a[i], b[i]); break
        case OP.maxi: for (let i = 0; i < count; i++) di[i] = Math.max(a[i], b[i]); break
        case OP.absi: for (let i = 0; i < count; i++) di[i] = Math.abs(a[i]) | 0; break
        case OP.negi: for (let i = 0; i < count; i++) di[i] = -a[i] | 0; break
        case OP.signi: for (let i = 0; i < count; i++) di[i] = Math.sign(a[i]); break
        case OP.randomi: for (let i = 0; i < count; i++) di[i] = Math.floor(o.rng.next() * a[i]); break
        case OP.cmplti: for (let i = 0; i < count; i++) di[i] = a[i] < b[i] ? -1 : 0; break
        case OP.cmplei: for (let i = 0; i < count; i++) di[i] = a[i] <= b[i] ? -1 : 0; break
        case OP.cmpgti: for (let i = 0; i < count; i++) di[i] = a[i] > b[i] ? -1 : 0; break
        case OP.cmpgei: for (let i = 0; i < count; i++) di[i] = a[i] >= b[i] ? -1 : 0; break
        case OP.cmpeqi: for (let i = 0; i < count; i++) di[i] = a[i] === b[i] ? -1 : 0; break
        case OP.cmpneqi: for (let i = 0; i < count; i++) di[i] = a[i] !== b[i] ? -1 : 0; break
        case OP.bit_and: case OP.logic_and: for (let i = 0; i < count; i++) di[i] = a[i] & b[i]; break
        case OP.bit_or: case OP.logic_or: for (let i = 0; i < count; i++) di[i] = a[i] | b[i]; break
        case OP.bit_xor: case OP.logic_xor: for (let i = 0; i < count; i++) di[i] = a[i] ^ b[i]; break
        case OP.bit_not: case OP.logic_not: for (let i = 0; i < count; i++) di[i] = ~a[i]; break
        case OP.bit_lshift: for (let i = 0; i < count; i++) di[i] = a[i] << b[i]; break
        case OP.bit_rshift: for (let i = 0; i < count; i++) di[i] = a[i] >> b[i]; break
        case OP.i2f: for (let i = 0; i < count; i++) df[i] = a[i]; break
        case OP.i2b: for (let i = 0; i < count; i++) di[i] = a[i] > 0 ? -1 : 0; break
        case OP.b2f: for (let i = 0; i < count; i++) df[i] = a[i] !== 0 ? 1 : 0; break
        case OP.b2i: for (let i = 0; i < count; i++) di[i] = a[i] !== 0 ? 1 : 0; break
        default: throw new Error(`VectorVM op ${OP_NAMES[op] ?? op} is not implemented`)
      }
      continue
    }
    const a = srcF(ins, 0), b = nIn > 1 ? srcF(ins, 1) : a, cc = nIn > 2 ? srcF(ins, 2) : a
    switch (op) {
      case OP.add: for (let i = 0; i < count; i++) df[i] = a[i] + b[i]; break
      case OP.sub: for (let i = 0; i < count; i++) df[i] = a[i] - b[i]; break
      case OP.mul: for (let i = 0; i < count; i++) df[i] = a[i] * b[i]; break
      case OP.div: for (let i = 0; i < count; i++) df[i] = b[i] === 0 ? 0 : a[i] / b[i]; break
      case OP.mad: for (let i = 0; i < count; i++) df[i] = a[i] * b[i] + cc[i]; break
      case OP.lerp: for (let i = 0; i < count; i++) df[i] = a[i] + (b[i] - a[i]) * cc[i]; break
      case OP.rcp: for (let i = 0; i < count; i++) df[i] = a[i] === 0 ? 0 : 1 / a[i]; break
      case OP.rsq: for (let i = 0; i < count; i++) df[i] = a[i] <= 0 ? 0 : 1 / Math.sqrt(a[i]); break
      case OP.sqrt: for (let i = 0; i < count; i++) df[i] = a[i] <= 0 ? 0 : Math.sqrt(a[i]); break
      case OP.neg: for (let i = 0; i < count; i++) df[i] = -a[i]; break
      case OP.abs: for (let i = 0; i < count; i++) df[i] = Math.abs(a[i]); break
      case OP.exp: for (let i = 0; i < count; i++) df[i] = Math.exp(a[i]); break
      case OP.exp2: for (let i = 0; i < count; i++) df[i] = Math.pow(2, a[i]); break
      case OP.log: for (let i = 0; i < count; i++) df[i] = a[i] <= 0 ? 0 : Math.log(a[i]); break
      case OP.log2: for (let i = 0; i < count; i++) df[i] = a[i] <= 0 ? 0 : Math.log2(a[i]); break
      case OP.sin: for (let i = 0; i < count; i++) df[i] = Math.sin(a[i]); break
      case OP.cos: for (let i = 0; i < count; i++) df[i] = Math.cos(a[i]); break
      case OP.tan: for (let i = 0; i < count; i++) df[i] = Math.tan(a[i]); break
      case OP.asin: for (let i = 0; i < count; i++) df[i] = Math.asin(Math.max(-1, Math.min(1, a[i]))); break
      case OP.acos: for (let i = 0; i < count; i++) df[i] = Math.acos(Math.max(-1, Math.min(1, a[i]))); break
      case OP.atan: for (let i = 0; i < count; i++) df[i] = Math.atan(a[i]); break
      case OP.atan2: for (let i = 0; i < count; i++) df[i] = Math.atan2(a[i], b[i]); break
      case OP.ceil: for (let i = 0; i < count; i++) df[i] = Math.ceil(a[i]); break
      case OP.floor: for (let i = 0; i < count; i++) df[i] = Math.floor(a[i]); break
      case OP.fmod: for (let i = 0; i < count; i++) df[i] = b[i] === 0 ? 0 : a[i] % b[i]; break
      case OP.frac: for (let i = 0; i < count; i++) df[i] = a[i] - Math.floor(a[i]); break
      case OP.trunc: for (let i = 0; i < count; i++) df[i] = Math.trunc(a[i]); break
      case OP.clamp: for (let i = 0; i < count; i++) df[i] = Math.min(Math.max(a[i], b[i]), cc[i]); break
      case OP.min: for (let i = 0; i < count; i++) df[i] = Math.min(a[i], b[i]); break
      case OP.max: for (let i = 0; i < count; i++) df[i] = Math.max(a[i], b[i]); break
      case OP.pow: for (let i = 0; i < count; i++) df[i] = Math.pow(a[i], b[i]); break
      case OP.round: for (let i = 0; i < count; i++) df[i] = Math.round(a[i]); break
      case OP.sign: for (let i = 0; i < count; i++) df[i] = Math.sign(a[i]); break
      case OP.step: for (let i = 0; i < count; i++) df[i] = b[i] >= a[i] ? 1 : 0; break
      case OP.random: for (let i = 0; i < count; i++) df[i] = o.rng.next() * a[i]; break
      case OP.cmplt: for (let i = 0; i < count; i++) di[i] = a[i] < b[i] ? -1 : 0; break
      case OP.cmple: for (let i = 0; i < count; i++) di[i] = a[i] <= b[i] ? -1 : 0; break
      case OP.cmpgt: for (let i = 0; i < count; i++) di[i] = a[i] > b[i] ? -1 : 0; break
      case OP.cmpge: for (let i = 0; i < count; i++) di[i] = a[i] >= b[i] ? -1 : 0; break
      case OP.cmpeq: for (let i = 0; i < count; i++) di[i] = a[i] === b[i] ? -1 : 0; break
      case OP.cmpneq: for (let i = 0; i < count; i++) di[i] = a[i] !== b[i] ? -1 : 0; break
      case OP.f2i: for (let i = 0; i < count; i++) di[i] = Math.trunc(a[i]) | 0; break
      case OP.f2b: for (let i = 0; i < count; i++) di[i] = a[i] > 0 ? -1 : 0; break
      case OP.half_to_float: for (let i = 0; i < count; i++) df[i] = a[i]; break
      default: throw new Error(`VectorVM op ${OP_NAMES[op] ?? op} is not implemented`)
    }
  }
}

export { OP, OP_NAMES }

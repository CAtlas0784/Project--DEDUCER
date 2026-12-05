import { Quaternion, Vector3 } from 'three'
import { sampleCurve, type Clip } from './clip.ts'
import type { PoseData } from '../lib/api.ts'

/** Local transforms of a skeleton, parents always before children. */
export class Pose {
  readonly count: number
  readonly t: Float32Array
  readonly r: Float32Array
  readonly s: Float32Array
  constructor(count: number) {
    this.count = count
    this.t = new Float32Array(count * 3)
    this.r = new Float32Array(count * 4)
    this.s = new Float32Array(count * 3).fill(1)
    for (let i = 3; i < this.r.length; i += 4) this.r[i] = 1
  }
  copy(other: Pose) {
    this.t.set(other.t)
    this.r.set(other.r)
    this.s.set(other.s)
    return this
  }
}

const a = new Quaternion(), b = new Quaternion(), qDelta = new Quaternion(), qTmp = new Quaternion(), qInv = new Quaternion()
const value = [0, 0, 0, 0]

function readKeys(keys: Float32Array, size: number, frame: number) {
  const count = keys.length / size
  const lo = Math.min(Math.floor(frame), count - 1), hi = Math.min(lo + 1, count - 1), f = Math.min(frame - lo, 1)
  if (lo === hi || f === 0) {
    const base = lo * size
    for (let i = 0; i < size; i++) value[i] = keys[base + i]
    return
  }
  if (size === 4) a.fromArray(keys, lo * 4).slerp(b.fromArray(keys, hi * 4), f).normalize().toArray(value)
  else for (let i = 0; i < size; i++) value[i] = keys[lo * size + i] + (keys[hi * size + i] - keys[lo * size + i]) * f
}

function write(out: Float32Array, size: number, index: number) {
  for (let i = 0; i < size; i++) out[index * size + i] = value[i]
}

const frameAt = (clip: Clip, time: number) =>
  clip.duration > 0 ? (Math.max(0, Math.min(time, clip.duration)) / clip.duration) * Math.max(0, clip.frames - 1) : 0

/** Write the tracked bones of a clip. `map` gives the skeleton index of each clip bone, -1 when absent. */
export function sampleClip(clip: Clip, map: Int32Array, time: number, out: Pose, keepLengths?: Uint8Array) {
  const frame = frameAt(clip, time)
  const bones = clip.bones
  for (let i = 0; i < bones.length; i++) {
    const index = map[i]
    if (index < 0) continue
    const bone = bones[i]
    if (bone.t && !keepLengths?.[index]) { readKeys(bone.t, 3, frame); write(out.t, 3, index) }
    if (bone.r) { readKeys(bone.r, 4, frame); write(out.r, 4, index) }
    if (bone.s) { readKeys(bone.s, 3, frame); write(out.s, 3, index) }
  }
}

export function blendPose(from: Pose, to: Pose, weight: number, out: Pose) {
  for (let i = 0; i < out.t.length; i++) {
    out.t[i] = from.t[i] + (to.t[i] - from.t[i]) * weight
    out.s[i] = from.s[i] + (to.s[i] - from.s[i]) * weight
  }
  for (let i = 0; i < out.r.length; i += 4) a.fromArray(from.r, i).slerp(b.fromArray(to.r, i), weight).normalize().toArray(out.r, i)
}

/** Unreal stores additive scale as (scale - 1); some decoders return the plain ratio. The first key tells which. */
const scaleIsRatio = (keys: Float32Array) => Math.abs(keys[0] - 1) < 0.5

/** Layer an additive clip the way Unreal does: rotation delta before the base rotation, translation added. */
export function addClip(clip: Clip, map: Int32Array, time: number, weight: number, pose: Pose, parents: Int32Array) {
  const frame = frameAt(clip, time)
  const meshSpace = clip.additive === 'mesh'
  const deltas = meshSpace ? new Float32Array(pose.count * 4) : null
  const hasDelta = meshSpace ? new Uint8Array(pose.count) : null
  const bones = clip.bones
  for (let i = 0; i < bones.length; i++) {
    const index = map[i]
    if (index < 0) continue
    const bone = bones[i]
    if (bone.t) {
      readKeys(bone.t, 3, frame)
      for (let k = 0; k < 3; k++) pose.t[index * 3 + k] += value[k] * weight
    }
    if (bone.s) {
      readKeys(bone.s, 3, frame)
      const one = scaleIsRatio(bone.s) ? 1 : 0
      for (let k = 0; k < 3; k++) pose.s[index * 3 + k] *= 1 + (value[k] - one) * weight
    }
    if (bone.r) {
      readKeys(bone.r, 4, frame)
      qDelta.identity().slerp(qTmp.fromArray(value), weight)
      if (deltas && hasDelta) {
        qDelta.toArray(deltas, index * 4)
        hasDelta[index] = 1
      } else {
        qDelta.multiply(a.fromArray(pose.r, index * 4)).normalize().toArray(pose.r, index * 4)
      }
    }
  }
  if (!deltas || !hasDelta) return
  // Mesh-space additive: the deltas apply to component-space rotations.
  const before = new Float32Array(pose.count * 4), after = new Float32Array(pose.count * 4)
  for (let i = 0; i < pose.count; i++) {
    const p = parents[i]
    a.fromArray(pose.r, i * 4)
    if (p >= 0) a.premultiply(b.fromArray(before, p * 4))
    a.toArray(before, i * 4)
    if (hasDelta[i]) qTmp.fromArray(deltas, i * 4).multiply(a)
    else qTmp.copy(a)
    qTmp.toArray(after, i * 4)
    if (p >= 0) qInv.fromArray(after, p * 4).invert().multiply(qTmp)
    else qInv.copy(qTmp)
    qInv.normalize().toArray(pose.r, i * 4)
  }
}

export function sampleCurves(clip: Clip, time: number, weight: number, out: Map<string, number>) {
  for (const curve of clip.curves) {
    const key = curve.name.toLowerCase()
    out.set(key, (out.get(key) ?? 0) + sampleCurve(curve.times, curve.values, time) * weight)
  }
}

/**
 * A user edit relative to the animated pose: t is added, r is applied in bone space, s multiplies and reaches the children.
 * l scales only what is skinned to this bone. len stretches the bone along its own axis and moves the children.
 */
export type Offset = { t: Vector3; r: Quaternion; s: Vector3; l: Vector3; len: number }
export const newOffset = (): Offset => ({ t: new Vector3(), r: new Quaternion(), s: new Vector3(1, 1, 1), l: new Vector3(1, 1, 1), len: 1 })
export const minScale = 0.001, maxScale = 100
export const clampScale = (v: number) => (Number.isFinite(v) ? Math.min(maxScale, Math.max(minScale, v)) : 1)
export type EditKind = 't' | 'r' | 's'
export function resetOffset(o: Offset, kinds: readonly EditKind[]) {
  if (kinds.includes('t')) o.t.set(0, 0, 0)
  if (kinds.includes('r')) o.r.identity()
  if (kinds.includes('s')) { o.s.set(1, 1, 1); o.l.set(1, 1, 1); o.len = 1 }
}
const one = new Vector3(1, 1, 1)
export const isIdentity = (o: Offset) =>
  o.t.lengthSq() < 1e-14 && o.r.x ** 2 + o.r.y ** 2 + o.r.z ** 2 < 1e-12 && o.s.distanceToSquared(one) < 1e-12 && o.l.distanceToSquared(one) < 1e-12 && Math.abs(o.len - 1) < 1e-6

export class PoseEdits {
  offsets = new Map<string, Offset>()
  morphs = new Map<string, number>()
  size = 1
  /** `path` hides a part, `path|slot` one piece of it. */
  hidden = new Set<string>()
  private past: string[] = []
  private future: string[] = []
  private saved = this.text()

  data(): PoseData {
    const result: PoseData = { version: 1, bones: {}, morphs: {} }
    for (const [name, o] of this.offsets)
      if (!isIdentity(o)) result.bones[name] = {
        t: o.t.toArray(), r: o.r.toArray() as number[], s: o.s.toArray(),
        ...(o.l.equals(one) ? {} : { l: o.l.toArray() }), ...(o.len === 1 ? {} : { len: o.len }),
      }
    for (const [name, v] of this.morphs) if (v) result.morphs[name] = v
    if (this.size !== 1) result.size = this.size
    result.hidden = [...this.hidden].sort()
    return result
  }
  text() { return JSON.stringify(this.data()) }

  restore(data: PoseData) {
    this.offsets.clear()
    this.morphs.clear()
    this.size = clampScale(data.size ?? 1)
    if (data.hidden) this.hidden = new Set(data.hidden)
    for (const [name, o] of Object.entries(data.bones ?? {})) {
      const offset = newOffset()
      if (o.t) offset.t.fromArray(o.t)
      if (o.r) offset.r.fromArray(o.r as [number, number, number, number])
      if (o.s) offset.s.fromArray(o.s)
      if (o.l) offset.l.fromArray(o.l)
      if (o.len) offset.len = clampScale(o.len)
      this.offsets.set(name, offset)
    }
    for (const [name, v] of Object.entries(data.morphs ?? {})) this.morphs.set(name, v)
  }

  /** Take the present state as the start, without an undo step. */
  settle() { this.saved = this.text() }
  /** Call once an edit is finished, such as the end of a drag. */
  commit() {
    const now = this.text()
    if (now === this.saved) return
    this.past.push(this.saved)
    if (this.past.length > 200) this.past.shift()
    this.future = []
    this.saved = now
  }
  get canUndo() { return this.past.length > 0 }
  get canRedo() { return this.future.length > 0 }
  undo() { this.step(this.past, this.future) }
  redo() { this.step(this.future, this.past) }
  private step(from: string[], to: string[]) {
    const text = from.pop()
    if (text === undefined) return
    to.push(this.saved)
    this.saved = text
    this.restore(JSON.parse(text))
  }

  offset(name: string) {
    let o = this.offsets.get(name)
    if (!o) this.offsets.set(name, (o = newOffset()))
    return o
  }
}

export function mirrorName(name: string) {
  const swapped = name.replace(/(^|[_.\- ])(left|right|l|r)(?=$|[_.\- ])/i, (_, sep: string, side: string) => {
    const other = { l: 'r', r: 'l', left: 'right', right: 'left' }[side.toLowerCase()]!
    if (side === side.toUpperCase()) return sep + other.toUpperCase()
    return sep + (side[0] === side[0].toUpperCase() ? other[0].toUpperCase() + other.slice(1) : other)
  })
  return swapped === name ? null : swapped
}
export const isLeft = (name: string) => /(^|[_.\- ])(l|left)($|[_.\- ])/i.test(name)

const reflect = (v: Vector3, n: Vector3) => v.addScaledVector(n, -2 * v.dot(n))
type Frame = { world: Quaternion; parent: Quaternion }

/** Mirror an offset between two bones, using their rest rotations in model space. */
export function mirrorOffset(o: Offset, from: Frame, to: Frame, normal: Vector3): Offset {
  const model = from.world.clone().multiply(o.r).multiply(from.world.clone().invert())
  const axis = reflect(new Vector3(model.x, model.y, model.z), normal).negate()
  const mirrored = new Quaternion(axis.x, axis.y, axis.z, model.w)
  // Each axis of the target takes the scale of the source axis that lies closest to it after the reflection.
  const toLocal = to.world.clone().invert(), pick = [0, 0, 0]
  for (let k = 0; k < 3; k++) {
    const v = reflect(new Vector3().setComponent(k, 1).applyQuaternion(from.world), normal).applyQuaternion(toLocal).toArray().map(Math.abs)
    pick[v.indexOf(Math.max(...v))] = k
  }
  const scaled = (v: Vector3) => new Vector3(v.getComponent(pick[0]), v.getComponent(pick[1]), v.getComponent(pick[2]))
  return {
    r: to.world.clone().invert().multiply(mirrored).multiply(to.world).normalize(),
    t: reflect(o.t.clone().applyQuaternion(from.parent), normal).applyQuaternion(to.parent.clone().invert()),
    s: scaled(o.s), l: scaled(o.l), len: o.len,
  }
}

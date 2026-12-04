import { Container, type AnimJson, type ArrayRef } from './binary.ts'

export type Clip = {
  name: string; duration: number; frames: number; fps: number; additive: 'none' | 'local' | 'mesh'
  bones: { name: string; t?: Float32Array; r?: Float32Array; s?: Float32Array }[]
  curves: { name: string; times: Float32Array; values: Float32Array }[]
}

export function parseClip(buffer: ArrayBuffer): Clip {
  const file = new Container<AnimJson>(buffer, 'DANM')
  const { json } = file
  const keys = (ref: ArrayRef | null | undefined, size: number) => {
    if (!ref) return undefined
    const data = file.floats(ref)
    if (data.length !== size && data.length !== size * json.frames) throw new Error(`${json.name}: bad key count ${data.length}`)
    return data
  }
  return {
    name: json.name, duration: json.duration, frames: json.frames, fps: json.fps, additive: json.additive ?? 'none',
    bones: json.bones.map((b) => ({ name: b.name, t: keys(b.t, 3), r: keys(b.r, 4), s: keys(b.s, 3) })),
    curves: (json.curves ?? []).map((c) => ({ name: c.name, times: file.floats(c.times), values: file.floats(c.values) })),
  }
}

export function sampleCurve(times: Float32Array, values: Float32Array, time: number) {
  const last = times.length - 1
  if (last < 0) return 0
  if (time <= times[0]) return values[0]
  if (time >= times[last]) return values[last]
  let lo = 0, hi = last
  while (hi - lo > 1) {
    const mid = (lo + hi) >> 1
    if (times[mid] <= time) lo = mid
    else hi = mid
  }
  const f = (time - times[lo]) / (times[hi] - times[lo] || 1)
  return values[lo] + (values[hi] - values[lo]) * f
}

import { Quaternion, Vector3 } from 'three'
import type { BoneInfo, MaterialInfo, MorphGroup } from '../src/viewer/binary.ts'
import { BlobBuilder } from './container.ts'

const V = (x: number, y = x, z = x) => new Vector3(x, y, z)
const turn = (axis: 'x' | 'y' | 'z', angle: number) => new Quaternion().setFromAxisAngle(V(+(axis === 'x'), +(axis === 'y'), +(axis === 'z')), angle)

const joints = new Map<string, { name: string; parent: string | null; at: Vector3; turn: Quaternion }>()

/** Right-side bones have a rotated rest frame, as mirrored game rigs do. */
function joint(name: string, parent: string | null, x: number, y: number, z = 0) {
  joints.set(name, { name, parent, at: V(x, y, z), turn: name.endsWith('_r') ? turn('z', Math.PI) : new Quaternion() })
}

const fingers = [['thumb', 0.04], ['index', 0.025], ['middle', 0], ['ring', -0.02], ['pinky', -0.04]] as const
const sides = [['l', 1], ['r', -1]] as const

joint('root', null, 0, 0)
joint('pelvis', 'root', 0, 0.95)
joint('spine_01', 'pelvis', 0, 1.1)
joint('spine_02', 'spine_01', 0, 1.28)
joint('neck_01', 'spine_02', 0, 1.46)
joint('head', 'neck_01', 0, 1.54)
joint('jaw', 'head', 0, 1.58, 0.02)
joint('tongue_01', 'jaw', 0, 1.555, 0.06)
for (const [s, k] of sides) {
  joint(`eye_${s}`, 'head', 0.035 * k, 1.645, 0.085)
  joint(`eyelid_upper_${s}`, 'head', 0.035 * k, 1.655, 0.09)
  joint(`clavicle_${s}`, 'spine_02', 0.04 * k, 1.42)
  joint(`upperarm_${s}`, `clavicle_${s}`, 0.17 * k, 1.42)
  joint(`lowerarm_${s}`, `upperarm_${s}`, 0.43 * k, 1.42)
  joint(`hand_${s}`, `lowerarm_${s}`, 0.67 * k, 1.42)
  for (const [f, z] of fingers) for (let i = 1; i <= 3; i++) joint(`${f}_0${i}_${s}`, i === 1 ? `hand_${s}` : `${f}_0${i - 1}_${s}`, (0.7 + i * 0.035) * k, 1.42, z)
  joint(`thigh_${s}`, 'pelvis', 0.1 * k, 0.92)
  joint(`calf_${s}`, `thigh_${s}`, 0.1 * k, 0.5)
  joint(`foot_${s}`, `calf_${s}`, 0.1 * k, 0.09)
}
for (let i = 1; i <= 4; i++) joint(`hair_0${i}`, i === 1 ? 'head' : `hair_0${i - 1}`, 0, 1.75 - i * 0.1, -0.1 - i * 0.02)

const isFace = (n: string) => /^(jaw|tongue|eye)/.test(n)
const isHair = (n: string) => n.startsWith('hair')
const isTrunk = (n: string) => ['root', 'pelvis', 'spine_01', 'spine_02', 'neck_01', 'head'].includes(n)

export function skeleton(keep: (name: string) => boolean): BoneInfo[] {
  const list = [...joints.values()].filter((j) => keep(j.name))
  return list.map((j) => {
    const p = j.parent ? joints.get(j.parent)! : { at: V(0), turn: new Quaternion() }
    const back = p.turn.clone().invert()
    return {
      name: j.name, parent: list.findIndex((x) => x.name === j.parent), t: j.at.clone().sub(p.at).applyQuaternion(back).toArray(),
      r: back.multiply(j.turn).toArray() as number[], s: [1, 1, 1],
    }
  })
}

type Range = { first: number; count: number }

class MeshData {
  position: number[] = []
  normal: number[] = []
  uv: number[] = []
  skinIndex: number[] = []
  skinWeight: number[] = []
  sections: { material: number; index: number[] }[] = []
  get count() { return this.position.length / 3 }

  /** Skinned to `bone`, blending into `next` at the far end along `axis`. */
  ellipsoid(center: Vector3, radius: Vector3, material: number, detail = 12, bone = 0, next = bone, axis = V(0)): Range {
    const first = this.count, w = detail * 2, h = detail, index: number[] = []
    for (let y = 0; y <= h; y++) for (let x = 0; x <= w; x++) {
      const a = (x / w) * Math.PI * 2, b = (y / h) * Math.PI
      const d = V(-Math.cos(a) * Math.sin(b), Math.cos(b), Math.sin(a) * Math.sin(b))
      this.position.push(...d.clone().multiply(radius).add(center).toArray())
      this.normal.push(...d.clone().divide(radius).normalize().toArray())
      this.uv.push(x / w, y / h)
      const blend = next === bone ? 0 : Math.max(0, Math.min(1, (d.dot(axis) - 0.6) * 1.2))
      this.skinIndex.push(bone, next, 0, 0)
      this.skinWeight.push(1 - blend, blend, 0, 0)
    }
    for (let y = 0; y < h; y++) for (let x = 0; x < w; x++) {
      const i = first + y * (w + 1) + x
      if (y) index.push(i, i + w + 1, i + 1)
      if (y < h - 1) index.push(i + 1, i + w + 1, i + w + 2)
    }
    this.sections.push({ material, index })
    return { first, count: this.count - first }
  }
}

const material = (name: string, extra: Partial<MaterialInfo> = {}): MaterialInfo => ({
  name, baseColor: null, normal: null, orm: null, ormLayout: null, emissive: null, opacity: null,
  color: [1, 1, 1, 1], metallic: 0, roughness: 0.75, blend: 'opaque', alphaCutoff: 0.333, doubleSided: false, ...extra,
})
type Morph = { name: string; group: MorphGroup; ids: number[]; delta: number[] }

function dmdl(name: string, lods: MeshData[], materials: MaterialInfo[], bones: BoneInfo[] = [], morphs: Morph[] = []) {
  const blob = new BlobBuilder(), p = lods[0].position, skinned = bones.length > 0
  const limit = (pick: (...v: number[]) => number) => [0, 1, 2].map((k) => pick(...p.filter((_, i) => i % 3 === k)))
  return blob.pack('DMDL', {
    name, kind: skinned ? 'skeletal' : 'static', bounds: { min: limit(Math.min), max: limit(Math.max) }, materials, bones,
    lods: lods.map((m) => {
      let first = 0
      return {
        vertexCount: m.count, position: blob.add('f32', m.position), normal: blob.add('f32', m.normal), tangent: null,
        uvs: [blob.add('f32', m.uv)], color: null,
        skinIndex: skinned ? blob.add('u16', m.skinIndex) : null, skinWeight: skinned ? blob.add('f32', m.skinWeight) : null,
        index: blob.add('u32', m.sections.flatMap((s) => s.index)),
        sections: m.sections.map((s) => ({ material: s.material, first: (first += s.index.length) - s.index.length, count: s.index.length })),
      }
    }),
    morphs: morphs.map((m) => ({ name: m.name, group: m.group, index: blob.add('u32', m.ids), delta: blob.add('f32', m.delta) })),
  })
}

const tex = (name: string) => `Mock/Textures/${name}.uasset`
const at = (name: string) => joints.get(name)!.at

function body() {
  const bones = skeleton((n) => !isFace(n) && !isHair(n)), id = (n: string) => bones.findIndex((b) => b.name === n)
  const build = (detail: number) => {
    const m = new MeshData()
    const limb = (from: string, to: string, thick: number, mat: number) => {
      const axis = at(to).clone().sub(at(from)), length = axis.length()
      axis.normalize()
      const radius = V(thick).add(V(Math.abs(axis.x), Math.abs(axis.y), Math.abs(axis.z)).multiplyScalar(length / 2 - thick * 0.6))
      m.ellipsoid(at(from).clone().add(at(to)).multiplyScalar(0.5), radius, mat, detail, id(from), id(to), axis)
    }
    m.ellipsoid(V(0, 0.97, 0), V(0.16, 0.13, 0.11), 1, detail, id('pelvis'))
    m.ellipsoid(V(0, 1.16, 0), V(0.14, 0.16, 0.1), 1, detail, id('spine_01'), id('spine_02'), V(0, 1, 0))
    m.ellipsoid(V(0, 1.35, 0), V(0.17, 0.15, 0.11), 1, detail, id('spine_02'))
    limb('neck_01', 'head', 0.05, 0)
    for (const [s, k] of sides) {
      limb(`clavicle_${s}`, `upperarm_${s}`, 0.06, 1)
      limb(`upperarm_${s}`, `lowerarm_${s}`, 0.055, 1)
      limb(`lowerarm_${s}`, `hand_${s}`, 0.045, 0)
      m.ellipsoid(at(`hand_${s}`).clone().add(V(0.04 * k, 0, 0)), V(0.06, 0.02, 0.05), 0, detail, id(`hand_${s}`))
      for (const [f] of fingers) for (let i = 1; i <= 3; i++)
        m.ellipsoid(at(`${f}_0${i}_${s}`).clone().add(V(0.017 * k, 0, 0)), V(0.02, 0.009, 0.009), 0, Math.max(4, detail >> 1), id(`${f}_0${i}_${s}`))
      limb(`thigh_${s}`, `calf_${s}`, 0.08, 1)
      limb(`calf_${s}`, `foot_${s}`, 0.06, 1)
      m.ellipsoid(at(`foot_${s}`).clone().add(V(0, -0.04, 0.06)), V(0.05, 0.04, 0.12), 1, detail, id(`foot_${s}`))
    }
    return m
  }
  return dmdl('SK_Demo_Body', [build(12), build(6)], [
    material('MI_Skin', { baseColor: tex('T_Skin') }), material('MI_Cloth', { baseColor: tex('T_Cloth'), normal: tex('T_Bump_N') }),
  ], bones)
}

function face() {
  const bones = skeleton((n) => isFace(n) || isTrunk(n)), id = (n: string) => bones.findIndex((b) => b.name === n), m = new MeshData()
  const head = m.ellipsoid(V(0, 1.63, 0), V(0.085, 0.12, 0.1), 0, 24, id('head'))
  // Chin vertices follow the jaw.
  for (let i = head.first; i < head.first + head.count; i++)
    if (m.position[i * 3 + 1] < 1.565 && m.position[i * 3 + 2] > 0.02) m.skinIndex[i * 4] = id('jaw')
  const lids = {} as Record<string, Range>, brows = {} as Record<string, Range>
  for (const [s] of sides) {
    const e = at(`eye_${s}`)
    m.ellipsoid(e, V(0.017), 1, 10, id(`eye_${s}`))
    m.ellipsoid(e.clone().add(V(0, 0, 0.014)), V(0.007, 0.007, 0.005), 2, 8, id(`eye_${s}`))
    lids[s] = m.ellipsoid(e.clone().add(V(0, 0.022, 0.004)), V(0.02, 0.006, 0.016), 0, 8, id(`eyelid_upper_${s}`))
    brows[s] = m.ellipsoid(e.clone().add(V(0, 0.04, 0.002)), V(0.024, 0.004, 0.012), 2, 8, id('head'))
  }
  const c = V(0, 1.575, 0.088)
  const mouth = m.ellipsoid(c, V(0.025, 0.006, 0.01), 3, 12, id('jaw'))
  m.ellipsoid(c.clone().add(V(0, 0, -0.005)), V(0.012, 0.004, 0.02), 3, 8, id('tongue_01'))
  const morphs: Morph[] = []
  const morph = (name: string, group: MorphGroup, range: Range, move: (p: Vector3) => Vector3) => {
    const ids: number[] = [], delta: number[] = []
    for (let i = range.first; i < range.first + range.count; i++) {
      const d = move(new Vector3().fromArray(m.position, i * 3))
      if (d.lengthSq() < 1e-12) continue
      ids.push(i)
      delta.push(...d.toArray())
    }
    morphs.push({ name, group, ids, delta })
  }
  const spread = (x: number, y: number) => (p: Vector3) => p.clone().sub(c).multiply(V(x, y, 0))
  for (const [s] of sides) {
    const S = s.toUpperCase()
    morph(`Eye_Close_${S}`, 'eye', lids[s], () => V(0, -0.02, 0.012))
    morph(`Brow_Up_${S}`, 'brow', brows[s], () => V(0, 0.015, 0))
    morph(`Brow_Angry_${S}`, 'brow', brows[s], (p) => V(0, (Math.abs(p.x) - 0.035) * 0.7, 0))
  }
  morph('Mouth_Open', 'mouth', mouth, spread(-0.2, 2.4))
  morph('Mouth_Wide', 'mouth', mouth, spread(0.5, 0.3))
  morph('Mouth_Round', 'mouth', mouth, spread(-0.6, 1))
  morph('Mouth_Grin', 'mouth', mouth, (p) => V(p.x * 0.4, Math.abs(p.x) * 0.5, 0))
  morph('Head_Wide', 'other', head, (p) => V(p.x * 0.15, 0, 0))
  return dmdl('SK_Demo_Face', [m], [
    material('MI_Skin', { baseColor: tex('T_Skin') }), material('MI_Eye', { roughness: 0.15 }),
    material('MI_Dark', { color: [0.02, 0.02, 0.03, 1] }), material('MI_Mouth', { color: [0.5, 0.08, 0.1, 1] }),
  ], bones, morphs)
}

function hair() {
  const bones = skeleton((n) => isHair(n) || isTrunk(n)), id = (n: string) => bones.findIndex((b) => b.name === n), m = new MeshData()
  m.ellipsoid(V(0, 1.69, -0.03), V(0.096, 0.075, 0.095), 0, 16, id('head'))
  for (let i = 1; i <= 4; i++)
    m.ellipsoid(at(`hair_0${i}`).clone().add(V(0, -0.04, 0)), V(0.06 - i * 0.008, 0.065, 0.04), 0, 12, id(`hair_0${i}`), id(`hair_0${Math.min(4, i + 1)}`), V(0, -1, 0))
  return dmdl('SK_Demo_Hair', [m], [material('MI_Hair', { baseColor: tex('T_Hair'), opacity: tex('T_Hair'), blend: 'masked', doubleSided: true })], bones)
}

function prop() {
  const build = (detail: number) => {
    const m = new MeshData()
    m.ellipsoid(V(0, 0.5, 0), V(0.5), 0, detail)
    m.ellipsoid(V(0, 1.2, 0), V(0.22), 1, detail)
    return m
  }
  return dmdl('SM_Demo_Prop', [build(24), build(10), build(5)], [
    material('MI_Metal', { baseColor: tex('T_Cloth'), normal: tex('T_Bump_N'), orm: tex('T_Metal_MRA'), ormLayout: 'mra', metallic: 1, roughness: 1 }),
    material('MI_Glass', { baseColor: tex('T_Glass'), opacity: tex('T_Glass'), blend: 'translucent' }),
  ])
}

export const models: Record<string, () => Buffer> = {
  'Mock/Char/SK_Demo_Body.uasset': body, 'Mock/Char/SK_Demo_Face.uasset': face, 'Mock/Char/SK_Demo_Hair.uasset': hair, 'Mock/Prop/SM_Demo_Prop.uasset': prop,
}

type ClipSpec = {
  duration: number; frames: number; additive: 'none' | 'local' | 'mesh'; bounce?: number
  bones: Record<string, (phase: number) => Quaternion>; curves?: Record<string, number[][]>
}
const tau = Math.PI * 2, wave = (p: number) => Math.sin(p * tau)
const blink = [[0, 0], [0.4, 0], [0.5, 1], [0.6, 0], [1, 0]]

export const clips: Record<string, ClipSpec> = {
  AN_Demo_Walk: {
    duration: 1, frames: 31, additive: 'none', bounce: 0.02, curves: { Eye_Close_L: blink, Eye_Close_R: blink },
    bones: {
      thigh_l: (p) => turn('x', wave(p) * 0.5), thigh_r: (p) => turn('x', wave(p) * 0.5),
      calf_l: (p) => turn('x', Math.max(0, Math.cos(p * tau)) * 0.7), calf_r: (p) => turn('x', -Math.max(0, -Math.cos(p * tau)) * 0.7),
      upperarm_l: (p) => turn('z', -1.2).premultiply(turn('x', wave(p) * -0.4)), upperarm_r: (p) => turn('z', 1.2).premultiply(turn('x', wave(p) * -0.4)),
      hair_01: (p) => turn('x', wave(p) * 0.15), hair_02: (p) => turn('x', wave(p - 0.1) * 0.2),
    },
  },
  AN_Demo_Wave: {
    duration: 2, frames: 61, additive: 'none',
    curves: { Mouth_Open: [[0, 0], [0.5, 1], [1, 0.2], [1.5, 1], [2, 0]], Mouth_Grin: [[0, 0.3], [1, 1], [2, 0.3]] },
    bones: {
      upperarm_l: () => turn('z', -1.3), upperarm_r: () => turn('z', -0.4), lowerarm_r: (p) => turn('z', -1.2 + wave(p * 2) * 0.4),
      head: (p) => turn('z', wave(p) * 0.1), jaw: (p) => turn('x', Math.abs(wave(p)) * 0.2),
    },
  },
  AN_Demo_Lean_Add: { duration: 2, frames: 31, additive: 'local', bones: { spine_01: (p) => turn('z', wave(p) * 0.3) } },
  AN_Demo_Aim_MeshAdd: { duration: 2, frames: 31, additive: 'mesh', bones: { spine_02: (p) => turn('y', wave(p) * 0.6) } },
}

export const clipPath = (name: string) => `Mock/Anim/${name}.uasset`

export function danm(name: string) {
  const c = clips[name]
  if (!c) return null
  const blob = new BlobBuilder(), rest = new Map(skeleton(() => true).map((b) => [b.name, b])), steps = Array.from({ length: c.frames }, (_, f) => f / (c.frames - 1))
  const bones: object[] = Object.entries(c.bones).map(([bone, motion]) => {
    const base = new Quaternion().fromArray(rest.get(bone)!.r as [number, number, number, number])
    return { name: bone, t: null, s: null, r: blob.add('f32', steps.flatMap((p) => (c.additive === 'none' ? base.clone().multiply(motion(p)) : motion(p)).toArray())) }
  })
  if (c.bounce) bones.push({ name: 'pelvis', r: null, s: null, t: blob.add('f32', steps.flatMap((p) => [0, 0.95 + wave(p * 2) * c.bounce!, 0])) })
  return blob.pack('DANM', {
    name, duration: c.duration, fps: (c.frames - 1) / c.duration, frames: c.frames, additive: c.additive, bones,
    curves: Object.entries(c.curves ?? {}).map(([n, keys]) => ({ name: n, times: blob.add('f32', keys.map((k) => k[0])), values: blob.add('f32', keys.map((k) => k[1])) })),
  })
}

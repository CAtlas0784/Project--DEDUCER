import * as THREE from 'three'
import { getBinary, type PartRole } from '@/lib/api'
import { Container, type ArrayRef, type ModelJson, type MorphGroup } from './binary'
import type { Clip } from './clip'
import { aimBone, MAIN_BONE, solveLimb, type LimbStart } from './ik'
import { buildMaterial } from './material'
import { markCharacterMaterial } from './mapLights'
import { addClip, blendPose, clampScale, isIdentity, isLeft, mirrorName, mirrorOffset, newOffset, Pose, PoseEdits, resetOffset, sampleClip, sampleCurves, type EditKind, type Offset } from './pose'
import type { TextureStore } from './textures'

export type Part = {
  path: string; role: PartRole; name: string; visible: boolean; lod: number
  lods: { vertices: number; triangles: number }[]
  morphs: { name: string; group: MorphGroup }[]
  /** Material slots that have triangles. */
  slots: { index: number; name: string; visible: boolean }[]
}
export type ModelFile = Container<ModelJson>
export const loadModel = async (path: string, signal: AbortSignal): Promise<ModelFile> =>
  new Container<ModelJson>(
    path.startsWith('skelrig:')
      ? await getBinary('anim/skeleton-rig', { path: path.slice(8) }, signal)
      : await getBinary('model', { path }, signal),
    'DMDL',
  )

// Copies of one model, such as a prop used in many shots, share their buffers.
const geometries = new Map<string, Map<number, THREE.BufferGeometry>>()
const users = new WeakMap<THREE.BufferGeometry, { count: number; forget: () => void }>()

function acquireGeometry(path: string, lod: number, make: () => THREE.BufferGeometry) {
  let lods = geometries.get(path)
  if (!lods) geometries.set(path, (lods = new Map()))
  let geometry = lods.get(lod)
  if (!geometry) {
    geometry = make()
    lods.set(lod, geometry)
    users.set(geometry, { count: 0, forget: () => { lods.delete(lod); if (!lods.size) geometries.delete(path) } })
  }
  users.get(geometry)!.count++
  return geometry
}

function releaseGeometry(geometry: THREE.BufferGeometry) {
  const use = users.get(geometry)!
  if (--use.count) return
  use.forget()
  geometry.dispose()
}

type LoadedPart = Part & {
  json: ModelJson | null; file: Container<ModelJson> | null; bounds: { min: number[]; max: number[] }; skeleton: THREE.Skeleton | null
  group: THREE.Group; materials: THREE.Material[]; morphLower: string[]
  /** Only the active LOD lives on the GPU. */
  mesh: THREE.Mesh | THREE.SkinnedMesh | null
}
export type MasterBone = {
  name: string; parent: number; node: THREE.Bone; children: number[]
  /** Leaf under `node` that the mesh follows, so one bone can grow without its children. */
  skin: THREE.Bone
  /** 0-2: the local axis that runs along the bone. */
  axis: number
}
export type Layer = { clip: Clip; time: number; weight: number }
export type Limb = { upper: number; lower: number; end: number; reach: boolean }
export type LimbDrag = { limb: Limb; start: LimbStart; end: THREE.Quaternion; pole: THREE.Vector3 }

/** Key in `edits.morphs` of the crotch shape that the viewer makes itself; no skeleton has a bone there. */
export const CROTCH = 'shape:crotch'

/** Where the crotch shape sits, in hip widths: forward of and below the middle of the hip joints, and how far it reaches. */
const CROTCH_AT = { front: 0.3, down: 0.35, radius: 0.55 }
const matrix = new THREE.Matrix4(), position = new THREE.Vector3(), rotation = new THREE.Quaternion(), scale = new THREE.Vector3()

/** A model made of one or more parts that share one skeleton by bone name. Also used for single static meshes. */
export class Character {
  readonly group = new THREE.Group()
  parts: LoadedPart[] = []
  bones: MasterBone[] = []
  edits = new PoseEdits()
  /** Keep each bone's length from the model; only the root and pelvis follow animated translation. */
  keepLengths = false
  private textures: TextureStore
  private lengthMask = new Uint8Array()
  private byName = new Map<string, number>()
  private parents = new Int32Array()
  private rest = new Pose(0)
  private animated = new Pose(0)
  private blend = new Pose(0)
  private restWorld: { world: THREE.Quaternion; parent: THREE.Quaternion; position: THREE.Vector3 }[] = []
  private clipMaps = new WeakMap<Clip, Int32Array>()
  private morphValues = new Map<string, number>()
  private skinned: Set<number> | null = null
  private morphsDirty = true
  private hadBoneEdits = true
  private readonly restSphere = new THREE.Sphere()

  constructor(textures: TextureStore) { this.textures = textures }

  /** Parts that fail to load are returned; it throws only when none loads. */
  async load(parts: { path: string; role: PartRole; defaultVisible?: boolean }[], signal: AbortSignal, read = loadModel, retainFile = true) {
    const errors: { path: string; error: unknown }[] = []
    const files = await Promise.all(parts.map(async (p) => {
      try { return { ...p, file: await read(p.path, signal) } }
      catch (error) { errors.push({ path: p.path, error }); return null }
    }))
    signal.throwIfAborted()
    const loaded = files.filter((f) => f !== null)
    if (!loaded.length) throw errors[0]?.error ?? new Error('no parts')
    // The body decides the pose of bones that several parts share.
    loaded.sort((x, y) => +(y.role === 'body') - +(x.role === 'body'))
    for (const p of loaded) this.addBones(p.file.json)
    this.finishSkeleton()
    const allMaterials = await Promise.all(loaded.map((p) => Promise.all(p.file.json.materials.map((m) => buildMaterial(m, this.textures)))))
    if (signal.aborted) {
      for (const mats of allMaterials) for (const m of mats) m.dispose()
      this.dispose()
      signal.throwIfAborted()
    }
    // The game lights character ("limited") materials with their own face and rim lights.
    for (const mats of allMaterials) for (const m of mats) {
      markCharacterMaterial(m)
      if (m.userData.seeThrough) markCharacterMaterial(m.userData.seeThrough as THREE.Material)
    }
    for (let idx = 0; idx < loaded.length; idx++) {
      const p = loaded[idx], { json } = p.file, materials = allMaterials[idx]
      const morphs = (json.morphs ?? []).map(({ name, group }) => ({ name, group }))
      // The bangs' see-through copies go after the file's own materials; `geometry` draws their sections twice.
      const through = materials.flatMap((m) => (m.userData.seeThrough ? [m.userData.seeThrough as THREE.Material] : []))
      const part: LoadedPart = {
        path: p.path, role: p.role, name: json.name, visible: p.defaultVisible ?? true, lod: -1, json, file: p.file, bounds: json.bounds, mesh: null, group: new THREE.Group(),
        materials: materials.length ? [...materials, ...through] : [new THREE.MeshStandardMaterial()],
        lods: json.lods.map((l) => ({ vertices: l.vertexCount, triangles: l.index.count / 3 })),
        slots: json.materials.flatMap((m, index) => (json.lods.some((l) => l.sections.some((s) => s.material === index && s.count)) ? [{ index, name: m.name, visible: true }] : [])),
        morphs,
        morphLower: morphs.map((m) => m.name.toLowerCase()),
        skeleton: json.bones?.length ? this.partSkeleton(json) : null,
      }
      this.group.add(part.group)
      this.parts.push(part)
      if (p.defaultVisible === false) this.edits.hidden.add(p.path)
      if (signal.aborted) { this.dispose(); signal.throwIfAborted() }
      try { this.setLod(part, 0, !retainFile) } catch (error) { errors.push({ path: p.path, error }) }
      if (!retainFile) {
        part.file = null
        part.json = null
      }
    }
    this.bounds().getBoundingSphere(this.restSphere)
    return errors
  }

  private addBones(json: ModelJson) {
    json.bones?.forEach((b) => {
      const key = b.name.toLowerCase()
      if (this.byName.has(key)) return
      const parent = b.parent < 0 ? -1 : this.byName.get(json.bones![b.parent].name.toLowerCase()) ?? -1
      const node = new THREE.Bone()
      node.name = b.name
      node.position.fromArray(b.t)
      node.quaternion.fromArray(b.r as [number, number, number, number]).normalize()
      node.scale.fromArray(b.s)
      const index = this.bones.length
      const skin = new THREE.Bone()
      node.add(skin)
      this.bones.push({ name: b.name, parent, node, skin, axis: 0, children: [] })
      this.byName.set(key, index)
      if (parent < 0) this.group.add(node)
      else {
        this.bones[parent].node.add(node)
        this.bones[parent].children.push(index)
      }
    })
  }

  private finishSkeleton() {
    const n = this.bones.length
    this.parents = Int32Array.from(this.bones, (b) => b.parent)
    this.rest = new Pose(n)
    this.animated = new Pose(n)
    this.blend = new Pose(n)
    this.lengthMask = Uint8Array.from(this.bones, (b) => +(b.parent >= 0 && !/^(root|pelvis|hips?)$/i.test(b.name)))
    this.bones.forEach(({ node, parent }, i) => {
      node.position.toArray(this.rest.t, i * 3)
      node.quaternion.toArray(this.rest.r, i * 4)
      node.scale.toArray(this.rest.s, i * 3)
      const up = parent < 0 ? { world: new THREE.Quaternion(), position: new THREE.Vector3() } : this.restWorld[parent]
      this.restWorld[i] = {
        parent: up.world,
        world: up.world.clone().multiply(node.quaternion),
        position: node.position.clone().applyQuaternion(up.world).add(up.position),
      }
    })
    this.animated.copy(this.rest)
    this.findAxes()
  }

  /** The bone axis points at the child with the most bones below it; a leaf continues the line from its parent. */
  private findAxes() {
    const below = this.bones.map(() => 1)
    for (let i = this.bones.length - 1; i >= 0; i--) if (this.bones[i].parent >= 0) below[this.bones[i].parent] += below[i]
    const t = (k: number) => new THREE.Vector3().fromArray(this.rest.t, k * 3)
    this.bones.forEach((bone, i) => {
      const inverse = bone.node.quaternion.clone().invert()
      const child = bone.children.filter((c) => t(c).length() > 1e-3).sort((x, y) => below[y] - below[x])[0]
      const v = child !== undefined ? t(child) : t(i).applyQuaternion(inverse)
      if (v.length() < 1e-4) v.set(0, 0, 0).setComponent(bone.parent < 0 ? 0 : this.bones[bone.parent].axis, 1).applyQuaternion(inverse)
      const size = v.toArray().map(Math.abs)
      bone.axis = size.indexOf(Math.max(...size))
    })
  }

  /** Same bones for every part, but each part keeps the inverse of its own bind pose. */
  private partSkeleton(json: ModelJson) {
    const world: THREE.Matrix4[] = []
    const inverses = json.bones!.map((b, i) => {
      matrix.compose(position.fromArray(b.t), rotation.fromArray(b.r as [number, number, number, number]).normalize(), scale.fromArray(b.s))
      world[i] = b.parent < 0 ? matrix.clone() : world[b.parent].clone().multiply(matrix)
      return world[i].clone().invert()
    })
    return new THREE.Skeleton(json.bones!.map((b) => this.bones[this.boneIndex(b.name)].skin), inverses)
  }

  setLod(part: Part, lod: number, detachBuffer = false) {
    const p = part as LoadedPart
    lod = Math.max(0, Math.min(lod, p.lods.length - 1))
    if (lod === p.lod) return
    const geometry = acquireGeometry(p.path, lod, () => this.geometry(p, lod, detachBuffer))
    this.freeMesh(p)
    const skinned = p.skeleton && geometry.hasAttribute('skinIndex')
    const mesh = skinned ? new THREE.SkinnedMesh(geometry, p.materials) : new THREE.Mesh(geometry, p.materials)
    mesh.frustumCulled = false
    if (mesh instanceof THREE.SkinnedMesh) mesh.bind(p.skeleton!, new THREE.Matrix4())
    p.group.add(mesh)
    p.mesh = mesh
    p.lod = lod
    this.skinned = null
    this.morphsDirty = true
    this.applyMorphs()
  }

  private geometry(p: LoadedPart, index: number, detachBuffer: boolean) {
    const json = p.json!, file = p.file!
    const lod = json.lods[index], n = lod.vertexCount
    const geometry = new THREE.BufferGeometry()
    const set = (name: string, ref: ArrayRef | null | undefined, size: number) => {
      if (!ref) return
      const arr = file.array(ref, n * size)
      geometry.setAttribute(name, new THREE.BufferAttribute(detachBuffer ? arr.slice() : arr, size))
    }
    set('position', lod.position, 3)
    set('normal', lod.normal, 3)
    lod.uvs?.slice(0, 4).forEach((ref, i) => set(i ? `uv${i}` : 'uv', ref, 2))
    set('skinIndex', lod.skinIndex, 4)
    set('skinWeight', lod.skinWeight, 4)
    const indices = file.array(lod.index)
    geometry.setIndex(new THREE.BufferAttribute(detachBuffer ? indices.slice() : indices, 1))
    for (const s of lod.sections) {
      const index = Math.max(0, Math.min(s.material, p.materials.length - 1))
      geometry.addGroup(s.first, s.count, index)
      const through = p.materials[index].userData.seeThrough as THREE.Material | undefined
      if (through) geometry.addGroup(s.first, s.count, p.materials.indexOf(through))
    }
    if (!lod.normal) geometry.computeVertexNormals()
    if (index === 0 && json.morphs?.length) {
      geometry.morphTargetsRelative = true
      geometry.morphAttributes.position = json.morphs.map((m) => {
        const dense = new Float32Array(n * 3), ids = file.array(m.index), deltas = file.array(m.delta, m.index.count * 3)
        for (let i = 0; i < ids.length; i++) for (let k = 0; k < 3; k++) dense[ids[i] * 3 + k] = deltas[i * 3 + k]
        const attribute = new THREE.BufferAttribute(dense, 3)
        attribute.name = m.name
        return attribute
      })
    }
    const crotch = index === 0 ? this.crotchShape(p, geometry) : null
    if (crotch) {
      geometry.morphTargetsRelative = true
      ;(geometry.morphAttributes.position ??= []).push(crotch)
    }
    return geometry
  }

  /**
   * A shape key that swells the front of the crotch, made from the rest skeleton: centred in front of and below the
   * hip joints, fading out over about half the hip width, and only on skin that the pelvis or thighs move.
   */
  private crotchShape(p: LoadedPart, geometry: THREE.BufferGeometry) {
    const at = (name: string) => { const i = this.boneIndex(name); return i < 0 ? null : this.restWorld[i].position }
    const left = at('thigh_l'), right = at('thigh_r'), pelvis = at('pelvis'), spine = at('spine_01'), foot = at('foot_l'), toe = at('ball_l')
    const index = geometry.getAttribute('skinIndex'), weight = geometry.getAttribute('skinWeight'), place = geometry.getAttribute('position')
    const bones = p.json?.bones
    if (!left || !right || !pelvis || !spine || !foot || !toe || !index || !weight || !bones) return null
    const width = left.distanceTo(right)
    const up = spine.clone().sub(pelvis).normalize()
    const front = toe.clone().sub(foot)
    front.addScaledVector(up, -front.dot(up)).normalize()
    const middle = left.clone().add(right).multiplyScalar(0.5)
    const centre = middle.clone().addScaledVector(front, CROTCH_AT.front * width).addScaledVector(up, -CROTCH_AT.down * width)
    const radius = CROTCH_AT.radius * width
    const hips = new Set(bones.flatMap((b, i) => (/^(pelvis|thigh_[lr]|thigh_twist_01_[lr])$/i.test(b.name) ? [i] : [])))
    const delta = new Float32Array(place.count * 3), v = new THREE.Vector3(), d = new THREE.Vector3(), tmp = new THREE.Vector3()
    let any = false
    for (let i = 0; i < place.count; i++) {
      v.fromBufferAttribute(place, i)
      const t = v.distanceTo(centre) / radius
      if (t >= 1) continue
      let mask = 0
      for (let k = 0; k < 4; k++) if (hips.has(index.getComponent(i, k))) mask += weight.getComponent(i, k)
      // Front half only, so the buttocks between the legs do not move.
      const side = THREE.MathUtils.clamp((tmp.copy(v).sub(middle).dot(front) / width + 0.05) / 0.25, 0, 1)
      const f = (1 - t * t) ** 2 * mask * side
      if (f <= 0) continue
      d.copy(v).sub(centre).addScaledVector(front, radius * 0.5).multiplyScalar(f).toArray(delta, i * 3)
      any = true
    }
    if (!any) return null
    const attribute = new THREE.BufferAttribute(delta, 3)
    attribute.name = CROTCH
    return attribute
  }

  /** Whether some part has the made-up crotch shape. */
  get hasCrotch() { return this.parts.some((p) => (p.mesh?.morphTargetInfluences?.length ?? 0) > p.morphs.length) }

  /** Bones that move some skin, by index; a bone with none changes nothing when scaled. */
  skinnedBones() {
    if (this.skinned) return this.skinned
    const out = new Set<number>()
    for (const p of this.parts) {
      const g = p.mesh?.geometry, index = g?.getAttribute('skinIndex'), weight = g?.getAttribute('skinWeight'), bones = p.json?.bones
      if (!index || !weight || !bones) continue
      for (let v = 0; v < index.count; v++) for (let k = 0; k < 4; k++)
        if (weight.getComponent(v, k) > 0.01) out.add(this.boneIndex(bones[index.getComponent(v, k)].name))
    }
    return (this.skinned = out)
  }

  private freeMesh(p: LoadedPart) {
    if (!p.mesh) return
    p.group.remove(p.mesh)
    releaseGeometry(p.mesh.geometry)
    p.mesh = null
  }

  /** Show and hide as `edits.hidden` says. */
  applyVisible() {
    const { hidden } = this.edits
    for (const p of this.parts) {
      p.visible = p.group.visible = !hidden.has(p.path)
      for (const s of p.slots) {
        s.visible = p.materials[s.index].visible = !hidden.has(`${p.path}|${s.index}`)
        const through = p.materials[s.index].userData.seeThrough as THREE.Material | undefined
        if (through) through.visible = s.visible
      }
    }
  }
  setHidden(key: string, hidden: boolean) {
    if (hidden) this.edits.hidden.add(key)
    else this.edits.hidden.delete(key)
    this.edits.commit()
  }
  /** Make one slot glow, to show where it is. */
  highlight(part: Part | null, index = -1) {
    for (const p of this.parts) p.materials.forEach((m, i) => {
      if (!(m instanceof THREE.MeshStandardMaterial)) return
      const on = p === part && i === index
      if (on === !!m.userData.glow) return
      m.userData.glow ??= on ? { color: m.emissive.getHex(), map: m.emissiveMap, intensity: m.emissiveIntensity } : null
      if (on) { m.emissive.set(0x00c8ff); m.emissiveMap = null; m.emissiveIntensity = 0.7 }
      else {
        m.emissive.set(m.userData.glow.color)
        m.emissiveMap = m.userData.glow.map
        m.emissiveIntensity = m.userData.glow.intensity
        m.userData.glow = null
      }
      m.needsUpdate = true
    })
  }
  setWireframe(value: boolean) {
    for (const p of this.parts) {
      for (const m of p.materials) {
        if ('wireframe' in m) (m as THREE.MeshStandardMaterial | THREE.MeshBasicMaterial).wireframe = value
      }
    }
  }
  boneIndex(name: string) { return this.byName.get(name.toLowerCase()) ?? -1 }

  /** A twist, corrective, cloth, hair or socket bone. A skeleton without the usual body names has none. */
  isHelper(index: number) {
    return !MAIN_BONE.test(this.bones[index].name) && this.bones.some((b) => MAIN_BONE.test(b.name))
  }
  /** The bone itself, or the nearest body bone above a helper. */
  mainBone(index: number) {
    for (let i = index; i >= 0; i = this.bones[i].parent) if (!this.isHelper(i)) return i
    return index
  }

  /**
   * What moving this bone turns instead of stretching: a hand or foot reaches (two bones); a bone that is the
   * only body bone below its parent (upper arm, elbow, knee, head, finger joint) aims the parent.
   */
  limb(index: number): Limb | null {
    const bone = this.bones[index]
    if (!bone) return null
    const named = (i: number, pattern: RegExp) => i >= 0 && pattern.test(this.bones[i].name)
    const up = bone.parent
    if (/^(hand|foot)_[lr]$/i.test(bone.name)) {
      const top = up < 0 ? -1 : this.bones[up].parent
      return named(up, /^(lowerarm|calf)_[lr]$/i) && named(top, /^(upperarm|thigh)_[lr]$/i) ? { upper: top, lower: up, end: index, reach: true } : null
    }
    // The root and pelvis really move; a joint with several body bones below it (chest, hand) has no one to aim at.
    // A leaf sibling does not count: some parts add an unused neck_02 beside the head.
    const alone = named(index, MAIN_BONE) && named(up, MAIN_BONE) && !named(up, /^pelvis$/i)
      && this.bones[up].children.every((c) => c === index || !named(c, MAIN_BONE) || !this.bones[c].children.length)
    return alone ? { upper: up, lower: index, end: index, reach: false } : null
  }

  /** Remember where a limb is before a drag, so every step of the drag is solved from the same start. */
  startLimb(limb: Limb) {
    this.group.updateMatrixWorld(true)
    const at = (i: number) => this.bones[i].node.getWorldPosition(new THREE.Vector3())
    const turn = (node: THREE.Object3D) => node.getWorldQuaternion(new THREE.Quaternion())
    const upper = this.bones[limb.upper].node, lower = this.bones[limb.lower].node
    const start: LimbStart = {
      a: at(limb.upper), b: at(limb.lower), c: at(limb.end),
      parent: turn(upper.parent!), upper: turn(upper), lower: turn(lower),
    }
    // Elbows point back, down and away from the body; knees point forward.
    const foot = this.restWorld[this.boneIndex('foot_l')]?.position, toe = this.restWorld[this.boneIndex('ball_l')]?.position
    const pole = foot && toe ? toe.clone().sub(foot).setY(0).normalize() : new THREE.Vector3(0, 0, 1)
    if (/^upperarm/i.test(this.bones[limb.upper].name)) {
      const out = new THREE.Vector3(0, 1, 0).cross(pole).multiplyScalar(/_l$/i.test(this.bones[limb.upper].name) ? 0.5 : -0.5)
      pole.negate().add(out).setY(-0.5).normalize()
    } else pole.setY(0.3).normalize()
    return { limb, start, end: turn(this.bones[limb.end].node), pole }
  }

  /** Move the end of a limb to a world position by turning its bones; no bone changes length. */
  dragLimb({ limb, start, end, pole }: LimbDrag, target: THREE.Vector3, both = false) {
    const rotate = (index: number, local: THREE.Quaternion) => {
      this.edits.offset(this.bones[index].name).r.copy(rotation.fromArray(this.animated.r, index * 4).invert()).multiply(local).normalize()
      if (both) this.mirrorBone(index)
    }
    if (!limb.reach) return rotate(limb.upper, aimBone(start, target))
    const solved = solveLimb(start, target, pole)
    rotate(limb.upper, solved.upper)
    rotate(limb.lower, solved.lower)
    // The hand or foot keeps facing the way it did, so a foot stays flat while the knee bends.
    rotate(limb.end, solved.lowerWorld.clone().invert().multiply(end))
  }

  private clipMap(clip: Clip) {
    let map = this.clipMaps.get(clip)
    if (!map) this.clipMaps.set(clip, (map = Int32Array.from(clip.bones, (b) => this.boneIndex(b.name))))
    return map
  }
  matchedBones(clip: Clip) { return this.clipMap(clip).reduce((n, i) => n + +(i >= 0), 0) }

  /** Rest pose -> base clip -> crossfade -> additive layers -> user offsets -> bones and morphs. */
  evaluate(base: Layer | null, previous: Layer | null = null, additive: Layer[] = []) {
    const pose = this.animated.copy(this.rest)
    const mask = this.keepLengths ? this.lengthMask : undefined
    this.morphValues.clear()
    if (base) {
      sampleClip(base.clip, this.clipMap(base.clip), base.time, pose, mask)
      sampleCurves(base.clip, base.time, base.weight, this.morphValues)
    }
    if (previous && base && base.weight < 1) {
      this.blend.copy(this.rest)
      sampleClip(previous.clip, this.clipMap(previous.clip), previous.time, this.blend, mask)
      sampleCurves(previous.clip, previous.time, 1 - base.weight, this.morphValues)
      blendPose(this.blend, pose, base.weight, pose)
    }
    for (const layer of additive) {
      addClip(layer.clip, this.clipMap(layer.clip), layer.time, layer.weight, pose, this.parents)
      sampleCurves(layer.clip, layer.time, layer.weight, this.morphValues)
    }
    this.writeBones()
    this.applyMorphs()
  }

  /** Bones are always rebuilt from the animated pose, so offsets never accumulate. */
  private writeBones() {
    const { r, s } = this.animated
    const offsets = this.edits.offsets
    if (offsets.size === 0 && !this.hadBoneEdits) {
      for (let i = 0; i < this.bones.length; i++) {
        const { node } = this.bones[i]
        node.position.fromArray(this.animated.t, i * 3)
        node.quaternion.fromArray(r, i * 4)
        node.scale.fromArray(s, i * 3)
      }
      return
    }
    for (let i = 0; i < this.bones.length; i++) {
      const { node, name, skin, axis } = this.bones[i]
      this.basePosition(i, node.position)
      skin.scale.set(1, 1, 1)
      node.quaternion.fromArray(r, i * 4)
      node.scale.fromArray(s, i * 3)
      const o = offsets.get(name)
      if (o) {
        node.position.add(o.t)
        node.quaternion.multiply(o.r)
        node.scale.multiply(o.s)
        skin.scale.copy(o.l)
        skin.scale.setComponent(axis, o.l.getComponent(axis) * o.len)
      }
    }
    this.hadBoneEdits = offsets.size > 0
  }

  /** Animated position, moved along by the length edit of the parent. */
  private basePosition(i: number, out: THREE.Vector3) {
    out.fromArray(this.animated.t, i * 3)
    const p = this.bones[i].parent
    if (p < 0) return out
    const { name, axis } = this.bones[p], len = this.edits.offsets.get(name)?.len ?? 1
    return out.setComponent(axis, out.getComponent(axis) * len)
  }

  private applyMorphs() {
    if (!this.morphsDirty && this.morphValues.size === 0 && this.edits.morphs.size === 0) return
    let any = false
    for (const p of this.parts) {
      const influences = p.mesh?.morphTargetInfluences
      if (!influences || p.lod !== 0) continue
      const morphs = p.morphs, lower = p.morphLower
      for (let i = 0; i < morphs.length; i++) {
        const v = (this.morphValues.get(lower[i]) ?? 0) + (this.edits.morphs.get(morphs[i].name) ?? 0)
        influences[i] = v
        if (v !== 0) any = true
      }
      if (influences.length > morphs.length) {
        const c = this.edits.morphs.get(CROTCH) ?? 0
        influences[morphs.length] = c
        if (c !== 0) any = true
      }
    }
    this.morphsDirty = any
  }

  /** Turn a dragged local transform into an offset from the animated pose. */
  setLocal(index: number, target: THREE.Object3D, only = false, both = false) {
    const o = this.edits.offset(this.bones[index].name)
    o.t.copy(target.position).sub(this.basePosition(index, position))
    o.r.copy(rotation.fromArray(this.animated.r, index * 4).invert()).multiply(target.quaternion).normalize()
    scale.fromArray(this.animated.s, index * 3)
    const out = only ? o.l : o.s
    for (let k = 0; k < 3; k++) out.setComponent(k, clampScale(target.scale.getComponent(k) / (scale.getComponent(k) || 1)))
    if (both) this.mirrorBone(index)
  }
  /** What the scale gizmo should show for a bone. */
  gizmoScale(index: number, only: boolean, out: THREE.Vector3) {
    out.fromArray(this.animated.s, index * 3)
    const o = this.edits.offsets.get(this.bones[index].name)
    return o ? out.multiply(only ? o.l : o.s) : out
  }

  /** Change the edit of some bones, and of their twins when `both` is set. Commit separately. */
  adjust(indices: readonly number[], change: (offset: Offset, bone: MasterBone) => void, both = false) {
    for (const i of indices) {
      const bone = this.bones[i], o = this.edits.offset(bone.name)
      change(o, bone)
      if (both) this.mirrorBone(i)
      if (isIdentity(o)) this.edits.offsets.delete(bone.name)
    }
  }
  /** World position of a bone; without one, the middle of the body. */
  point(index: number, out: THREE.Vector3) {
    this.group.updateMatrixWorld()
    if (index < 0) index = this.bones.findIndex((b) => /^(pelvis|hips?)$/i.test(b.name))
    if (index < 0 && this.bones.length) index = this.bones.reduce((best, b, i) => (b.children.length > this.bones[best].children.length ? i : best), 0)
    return index < 0 ? this.bounds().getCenter(out).applyMatrix4(this.group.matrixWorld) : out.setFromMatrixPosition(this.bones[index].node.matrixWorld)
  }
  twin(index: number) {
    const other = mirrorName(this.bones[index].name)
    return other ? this.boneIndex(other) : -1
  }
  private mirrorBone(index: number) {
    const j = this.twin(index), o = this.edits.offsets.get(this.bones[index].name)
    if (j < 0 || !o) return
    if (isIdentity(o)) this.edits.offsets.delete(this.bones[j].name)
    else this.edits.offsets.set(this.bones[j].name, mirrorOffset(o, this.restWorld[index], this.restWorld[j], this.sideAxis()))
  }
  /** The bone and everything below it. */
  branch(index: number): number[] { return [index, ...this.bones[index].children.flatMap((c) => this.branch(c))] }
  reset(indices: readonly number[], kinds: readonly EditKind[] = ['t', 'r', 's'], both = false) {
    const all = new Set(indices)
    if (both) for (const i of indices) all.add(this.twin(i))
    all.delete(-1)
    this.adjust([...all], (o) => resetOffset(o, kinds))
    this.edits.commit()
  }
  resetEvery(kinds: readonly EditKind[]) {
    if (kinds.includes('s')) { this.edits.size = 1; this.edits.morphs.delete(CROTCH) }
    this.reset(this.bones.map((_, i) => i), kinds)
  }

  resetAll() {
    this.edits.offsets.clear()
    this.edits.morphs.clear()
    this.edits.size = 1
    this.edits.commit()
  }

  /** The left-right axis, measured from a pair of bones instead of assumed. */
  private sideAxis() {
    for (const [i, bone] of this.bones.entries()) {
      const other = isLeft(bone.name) ? mirrorName(bone.name) : null
      const j = other ? this.boneIndex(other) : -1
      if (j < 0) continue
      const d = this.restWorld[i].position.clone().sub(this.restWorld[j].position)
      if (d.length() < 1e-3) continue
      const size = d.toArray().map(Math.abs), k = size.indexOf(Math.max(...size))
      return new THREE.Vector3(+(k === 0), +(k === 1), +(k === 2))
    }
    return new THREE.Vector3(1, 0, 0)
  }

  /** 'left' / 'right' copies that side onto the other; 'swap' flips the whole pose. */
  mirror(source: 'left' | 'right' | 'swap') {
    const axis = this.sideAxis()
    const offsets = new Map<string, Offset>(), morphs = new Map<string, number>()
    const takes = (name: string) => source === 'swap' || isLeft(name) === (source === 'left')
    this.bones.forEach((bone, i) => {
      const otherName = mirrorName(bone.name), j = otherName ? this.boneIndex(otherName) : -1
      const offset = this.edits.offsets.get(bone.name) ?? newOffset()
      if (isIdentity(offset)) return
      if (j < 0) offsets.set(bone.name, source === 'swap' ? mirrorOffset(offset, this.restWorld[i], this.restWorld[i], axis) : offset)
      else if (takes(bone.name)) {
        if (source !== 'swap') offsets.set(bone.name, offset)
        offsets.set(this.bones[j].name, mirrorOffset(offset, this.restWorld[i], this.restWorld[j], axis))
      }
    })
    const names = new Map(this.parts.flatMap((p) => p.morphs).map((m) => [m.name.toLowerCase(), m.name]))
    for (const name of names.values()) {
      const other = names.get(mirrorName(name)?.toLowerCase() ?? ''), v = this.edits.morphs.get(name)
      if (!v) continue
      if (!other) morphs.set(name, v)
      else if (takes(name)) {
        if (source !== 'swap') morphs.set(name, v)
        morphs.set(other, v)
      }
    }
    this.edits.offsets = offsets
    this.edits.morphs = morphs
    this.edits.commit()
  }

  bounds() {
    const box = new THREE.Box3()
    for (const p of this.parts) {
      const { min, max } = p.bounds
      box.union(new THREE.Box3(new THREE.Vector3().fromArray(min), new THREE.Vector3().fromArray(max)))
    }
    return box
  }

  worldSphere(out: THREE.Sphere): THREE.Sphere {
    this.point(-1, out.center)
    out.radius = Math.max(1.2, this.restSphere.radius * this.group.matrixWorld.getMaxScaleOnAxis() * 1.45 + 1.0)
    return out
  }

  dispose() {
    for (const p of this.parts) {
      this.freeMesh(p)
      p.skeleton?.dispose()
      for (const m of p.materials) m.dispose()
    }
    this.parts = []
    this.group.removeFromParent()
  }
}

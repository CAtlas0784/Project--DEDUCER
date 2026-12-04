import * as THREE from 'three'
import { get, getBinary, type Binding, type CharacterInfo, type Key, type Section, type Sequence, type Track } from '@/lib/api'
import { Character, loadModel, type ModelFile } from './character'
import { parseClip, type Clip } from './clip'
import type { TextureStore } from './textures'

const asNumber = (v: number | boolean) => Number(v)

/**
 * Cubic keys use Catmull-Rom tangents. Unreal's own tangents and weights are not in the contract,
 * so curved motion is an approximation; the values at the keys are exact.
 */
export function sampleKeys(keys: Key[], time: number) {
  const last = keys.length - 1
  if (last < 0) return undefined
  if (time <= keys[0].t) return asNumber(keys[0].v)
  if (time >= keys[last].t) return asNumber(keys[last].v)
  let i = 0
  while (keys[i + 1].t <= time) i++
  const k = keys[i], n = keys[i + 1], h = n.t - k.t, f = (time - k.t) / h, mode = (k.interp ?? 'cubic').toLowerCase()
  const a = asNumber(k.v), b = asNumber(n.v)
  if (mode.startsWith('const')) return a
  if (mode.startsWith('lin')) return a + (b - a) * f
  const slope = (j: number) => {
    const p = keys[Math.max(0, j - 1)], q = keys[Math.min(last, j + 1)]
    return j === 0 || j === last ? 0 : (asNumber(q.v) - asNumber(p.v)) / (q.t - p.t)
  }
  const f2 = f * f, f3 = f2 * f
  return (2 * f3 - 3 * f2 + 1) * a + (f3 - 2 * f2 + f) * h * slope(i) + (3 * f2 - 2 * f3) * b + (f3 - f2) * h * slope(i + 1)
}

type Sampler = (time: number) => number | undefined

/** Channel names ignore case and separators: "Location.X", "translation_x" and "tx" are the same channel. */
function samplers(section: Section) {
  const result = new Map<string, Sampler>()
  for (const [name, keys] of Object.entries(section.channels ?? {})) {
    const key = name.toLowerCase().replace(/[^a-z0-9]/g, '').replace(/^(location|translation|position)/, 't')
      .replace(/^(rotation|rotator)/, 'r').replace(/^scale(3d)?/, 's').replace(/^quat(ernion)?/, 'q')
      .replace(/^r?roll$/, 'rx').replace(/^r?pitch$/, 'ry').replace(/^r?yaw$/, 'rz')
    result.set(key, (time) => sampleKeys(keys, time))
  }
  return result
}

const degrees = Math.PI / 180

/** Unreal FRotator (degrees) to a three.js quaternion. */
export function rotatorToQuaternion(roll: number, pitch: number, yaw: number, out = new THREE.Quaternion()) {
  const [p, y, r] = [pitch, yaw, roll].map((v) => ((v % 360) * degrees) / 2)
  const sp = Math.sin(p), cp = Math.cos(p), sy = Math.sin(y), cy = Math.cos(y), sr = Math.sin(r), cr = Math.cos(r)
  const x = cr * sp * sy - sr * cp * cy, qy = -cr * sp * cy - sr * cp * sy, z = cr * cp * sy - sr * sp * cy, w = cr * cp * cy + sr * sp * sy
  return out.set(-x, -z, -qy, w)
}

/**
 * Two dialects. Baked: tx ty tz (metres) with qx qy qz qw, already in three.js space. Raw: location in Unreal
 * centimetres, rotation in Unreal degrees (x roll, y pitch, z yaw) and Unreal-axis scale. qw tells them apart.
 */
function applyTransform(channels: Map<string, Sampler>, time: number, object: THREE.Object3D) {
  const read = (name: string, fallback: number) => channels.get(name)?.(time) ?? fallback
  const { position: p, quaternion: q, scale: s } = object
  if (channels.has('qw')) {
    p.set(read('tx', p.x), read('ty', p.y), read('tz', p.z))
    q.set(read('qx', 0), read('qy', 0), read('qz', 0), read('qw', 1)).normalize()
    s.set(read('sx', 1), read('sy', 1), read('sz', 1))
    return
  }
  p.set(read('tx', p.x * 100) / 100, read('tz', p.y * 100) / 100, read('ty', p.z * 100) / 100)
  if (channels.has('rx') || channels.has('ry') || channels.has('rz')) rotatorToQuaternion(read('rx', 0), read('ry', 0), read('rz', 0), q)
  s.set(read('sx', s.x), read('sz', s.y), read('sy', s.z))
}

// An Unreal camera looks along +X; a three.js camera looks along -Z.
const cameraTurn = new THREE.Quaternion().setFromAxisAngle(new THREE.Vector3(0, 1, 0), -Math.PI / 2)

type Actor = {
  binding: Binding; object: THREE.Group; character: Character | null; camera: THREE.PerspectiveCamera | null
  transform: Section[]; animation: Section[]; visibility: Section[]; attach: Section[]; floats: Track[]
}
export type Level = { sequence: Sequence; actors: Map<string, Actor>; cuts: Section[]; shots: { section: Section; level: Level | null }[]; group: THREE.Group }
export type Missing = { path: string; reason: string; status?: string | null; container?: string | null; detail?: string | null }

const at = (sections: Section[], time: number) => sections.findLast((s) => time >= s.start && time < s.end)
const innerTime = (s: Section, time: number) => (time - s.start) * (s.playRate || 1) + (s.startOffset ?? 0)

/** Loads a sequence with its shots, models and clips, and poses everything for a given time. */
export class SequencePlayer {
  readonly group = new THREE.Group()
  root!: Level
  missing: Missing[] = []
  /** The game camera at the last evaluated time. */
  camera: THREE.PerspectiveCamera | null = null
  hidden = new Set<string>()
  private channels = new WeakMap<Section, Map<string, Sampler>>()
  private clips = new Map<string, Promise<Clip | null>>()
  private ready = new Map<string, Clip>()
  /** Props repeat in every shot, so each model file is read once. */
  private files = new Map<string, Promise<ModelFile>>()
  private textures: TextureStore
  private signal: AbortSignal

  constructor(textures: TextureStore, signal: AbortSignal) {
    this.textures = textures
    this.signal = signal
  }

  async load(sequence: Sequence, progress: (done: number, total: number) => void) {
    const jobs: Promise<unknown>[] = []
    let done = 0
    const track = (job: Promise<unknown>) => { jobs.push(job.finally(() => progress(++done, jobs.length))) }
    this.root = await this.level(sequence, this.group, track, new Set([sequence.path]))
    // Shots add jobs while they load, so the list can grow here.
    for (let i = 0; i < jobs.length; i++) await jobs[i]
    this.signal.throwIfAborted()
  }

  private miss(path: string, reason: string, status?: string | null, container?: string | null, detail?: string | null) {
    if (!this.missing.some((m) => m.path === path)) this.missing.push({ path, reason, status, container, detail })
  }

  private async level(sequence: Sequence, parent: THREE.Group, track: (job: Promise<unknown>) => void, open: Set<string>): Promise<Level> {
    for (const m of sequence.missing ?? []) this.miss(m.path, m.reason, m.status, m.container, m.detail)
    const level: Level = { sequence, actors: new Map(), cuts: [], shots: [], group: new THREE.Group() }
    parent.add(level.group)
    for (const binding of sequence.bindings) {
      const actor: Actor = { binding, object: new THREE.Group(), character: null, camera: null, transform: [], animation: [], visibility: [], attach: [], floats: [] }
      level.actors.set(binding.id, actor)
      level.group.add(actor.object)
      if (binding.kind === 'camera') {
        actor.camera = new THREE.PerspectiveCamera(40, 16 / 9, 0.02, 5000)
        actor.camera.quaternion.copy(cameraTurn)
        actor.object.add(actor.camera)
      } else if (binding.model) track(this.loadActor(actor, binding.model, binding.assemble !== false))
      else if (binding.missing) this.miss(typeof binding.missing === 'string' ? binding.missing : binding.name, 'notFound')
    }
    for (const t of sequence.tracks) {
      const actor = t.binding ? level.actors.get(t.binding) : undefined
      if (t.type === 'cameraCut') level.cuts.push(...t.sections)
      else if (t.type === 'shot') {
        for (const section of t.sections) {
          const shot: Level['shots'][number] = { section, level: null }
          level.shots.push(shot)
          if (section.sequence && !open.has(section.sequence)) track(this.loadShot(shot, section.sequence, level.group, track, new Set([...open, section.sequence])))
        }
      } else if (actor && (t.type === 'transform' || t.type === 'animation' || t.type === 'visibility' || t.type === 'attach')) actor[t.type].push(...t.sections)
      else if (actor && t.type === 'float') actor.floats.push(t)
      if (t.type === 'animation') for (const s of t.sections) if (s.anim) track(this.loadClip(s.anim))
    }
    return level
  }

  private async loadShot(shot: Level['shots'][number], path: string, parent: THREE.Group, track: (job: Promise<unknown>) => void, open: Set<string>) {
    try { shot.level = await this.level(await get<Sequence>('sequence', { path }, this.signal), parent, track, open) }
    catch (error) { this.miss(path, error instanceof Error ? error.message : 'notFound') }
  }

  private readModel = (path: string) => {
    let file = this.files.get(path)
    if (!file) this.files.set(path, (file = loadModel(path, this.signal)))
    return file
  }

  private async loadActor(actor: Actor, path: string, assemble: boolean) {
    const parts = assemble ? await get<CharacterInfo>('model/character', { path }, this.signal).then((c) => c.parts, () => []) : []
    try {
      const character = new Character(this.textures)
      const errors = await character.load(parts.length ? parts : [{ path, role: 'body' }], this.signal, this.readModel)
      for (const e of errors) this.miss(e.path, e.error instanceof Error ? e.error.message : 'notFound')
      actor.character = character
      actor.object.add(character.group)
    } catch (error) {
      if (!this.signal.aborted) this.miss(path, error instanceof Error ? error.message : 'notFound')
    }
  }

  private loadClip(path: string) {
    let job = this.clips.get(path)
    if (!job) this.clips.set(path, (job = getBinary('anim', { path }, this.signal).then(parseClip).then(
      (clip) => { this.ready.set(path, clip); return clip },
      (error) => { if (!this.signal.aborted) this.miss(path, error instanceof Error ? error.message : 'notFound'); return null },
    )))
    return job
  }

  private read(section: Section) {
    let c = this.channels.get(section)
    if (!c) this.channels.set(section, (c = samplers(section)))
    return c
  }

  evaluate(time: number) {
    this.camera = null
    this.evaluateLevel(this.root, time)
  }

  private evaluateLevel(level: Level, time: number) {
    for (const actor of level.actors.values()) this.evaluateActor(actor, level, time)
    const cut = at(level.cuts, time)
    if (cut?.binding) this.camera = level.actors.get(cut.binding)?.camera ?? this.camera
    for (const { section, level: child } of level.shots) {
      if (!child) continue
      const active = time >= section.start && time < section.end
      child.group.visible = active
      // startOffset counts from the child's own start.
      if (active) this.evaluateLevel(child, child.sequence.start + innerTime(section, time))
    }
  }

  private evaluateActor(actor: Actor, level: Level, time: number) {
    const { object, character, camera } = actor
    const attach = at(actor.attach, time)
    const parent = (attach?.binding && level.actors.get(attach.binding)?.object) || level.group
    if (object.parent !== parent && parent !== object) parent.add(object)
    // Sections keep their last value after they end, like Unreal's "keep state".
    const transform = at(actor.transform, time) ?? actor.transform.findLast((s) => time >= s.end) ?? actor.transform[0]
    if (transform) applyTransform(this.read(transform), time, object)
    const visible = at(actor.visibility, time)
    const channel = visible && [...this.read(visible).entries()][0]
    const value = channel ? channel[1](time) ?? 1 : 1
    // A channel named "hidden" is inverted.
    object.visible = !this.hidden.has(actor.binding.id) && (channel?.[0].includes('hidden') ? value < 0.5 : value >= 0.5)
    if (character) {
      const section = at(actor.animation, time) ?? actor.animation.findLast((s) => time >= s.end)
      const clip = section?.anim ? this.ready.get(section.anim) : undefined
      if (section && clip && clip.duration > 0) {
        const t = innerTime(section, Math.min(time, section.end))
        const layer = { clip, weight: 1, time: t === clip.duration ? t : ((t % clip.duration) + clip.duration) % clip.duration }
        if (clip.additive === 'none') character.evaluate(layer)
        else character.evaluate(null, null, [layer])
      } else character.evaluate(null)
    }
    if (camera) {
      for (const track of actor.floats) {
        const section = at(track.sections, time) ?? track.sections[0]
        const v = section && [...this.read(section).values()][0]?.(time)
        if (v === undefined) continue
        const name = track.name.toLowerCase().replace(/[^a-z]/g, '')
        // Unreal's field of view is horizontal; focal lengths assume its default 24.89 mm wide sensor.
        const horizontal = name.includes('fieldofview') || name === 'fov' ? v : name.includes('focallength') ? (2 * Math.atan(24.89 / (2 * v))) / degrees : 0
        if (horizontal) camera.fov = (2 * Math.atan(Math.tan((horizontal * degrees) / 2) / camera.aspect)) / degrees
      }
      camera.updateProjectionMatrix()
    }
  }

  /** The rigged actor nearest the middle of a camera's picture, with its distance. */
  inView(camera: THREE.PerspectiveCamera) {
    camera.updateWorldMatrix(true, false)
    const eye = new THREE.Vector3().setFromMatrixPosition(camera.matrixWorld), forward = new THREE.Vector3(0, 0, -1).transformDirection(camera.matrixWorld)
    let best: { name: string; distance: number } | null = null, bestScore = Infinity
    const rigs = [...this.visible()].filter(([, a]) => a.character!.bones.length > 1)
    // Characters have many bones; props such as guns only a few. Props count only when no character is there.
    const people = rigs.filter(([, a]) => a.character!.bones.length >= 60)
    for (const [name, a] of people.length ? people : rigs) {
      const to = a.character!.point(-1, new THREE.Vector3()).sub(eye), depth = to.dot(forward)
      if (depth < 0.1) continue
      // Off-centre counts most, then distance.
      const score = Math.sqrt(Math.max(0, to.lengthSq() - depth * depth)) / depth + depth / 100
      if (score < bestScore) { bestScore = score; best = { name, distance: depth } }
    }
    return best
  }
  /** Middle and size of an actor, taken from its bones as they are posed now. */
  extent(name: string) {
    const actor = this.visible().get(name)
    if (!actor) return null
    const { bones } = actor.character!, box = new THREE.Box3(), middle = actor.character!.point(-1, new THREE.Vector3()), p = new THREE.Vector3()
    const size = actor.character!.bounds().getSize(p).length() * actor.object.getWorldScale(new THREE.Vector3()).x
    // Helper bones can lie far from the mesh.
    for (const b of bones) if (p.setFromMatrixPosition(b.node.matrixWorld).distanceTo(middle) < size) box.expandByPoint(p)
    return box.isEmpty() ? { middle, size } : { middle: box.getCenter(new THREE.Vector3()), size: Math.max(box.getSize(p).length(), 0.1) }
  }

  /** Characters and props on screen now, by name. A shot's own copy wins over the outer one. */
  visible() {
    const found = new Map<string, Actor>()
    const walk = (level: Level) => {
      if (!level.group.visible) return
      for (const a of level.actors.values()) if (a.character && a.object.visible) found.set(a.binding.name, a)
      for (const s of level.shots) if (s.level) walk(s.level)
    }
    if (this.root) walk(this.root)
    return found
  }

  bounds() { return new THREE.Box3().setFromObject(this.group) }

  dispose() {
    const walk = (level: Level) => {
      for (const a of level.actors.values()) a.character?.dispose()
      for (const s of level.shots) if (s.level) walk(s.level)
    }
    if (this.root) walk(this.root)
    this.group.removeFromParent()
  }
}

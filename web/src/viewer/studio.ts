import { get, getBinary, type CharacterDiagnosticsReport, type CharacterInfo, type NiagaraVfxCatalogItem, type PartRole, type PoseData } from '@/lib/api'
import { baseName, errorText } from '@/lib/util'
import { Character, type LimbDrag, type Part } from './character'
import { parseClip, type Clip } from './clip'
import { tickAnimatedMaterials } from './material'
import { Player } from './player'
import { attach, disposeProp, findProps, loadProp, pairedClip, propTime, readClip, sockets, type Prop } from './props'
import { Vector3 } from 'three'
import { TextureStore } from './textures'
import { NiagaraVfxGroup } from './vfx'
import { Viewport, type GizmoMode, type Lighting } from './viewport'

type PartRef = { path: string; role: PartRole; defaultVisible?: boolean }
export type StudioVfxEntry = { path: string; name: string; socket: string | null; visible: boolean; vfx: NiagaraVfxGroup }

/** State of the Models page. React re-reads it whenever `version` changes. */
export class Studio {
  readonly viewport: Viewport
  readonly player = new Player()
  character: Character | null = null
  path = ''
  loading = false
  error = ''
  /** Parts and textures that could not be loaded. */
  problems: { path: string; error: string }[] = []
  basePath = ''
  selected = -1
  private limbDrag: LimbDrag | null = null
  mode: GizmoMode = 'rotate'
  /** The scale gizmo changes one bone without its children. */
  scaleOnly = false
  /** Edits also reach the matching bone on the other side. */
  symmetric = false
  /** What the camera follows: nothing, the body, or one bone by name. */
  lock: 'none' | 'body' | `bone:${string}` = 'body'
  lighting: Lighting = 'studio'
  grid = true
  wireframe = false
  showBones = false
  bloom = false
  private bloomTouched = false
  version = 0
  /** Weapons and items of this character set. */
  props: Prop[] = []
  /** Items in the set's folder that can be added. */
  propChoices: { path: string; name: string }[] = []
  diagnostics: CharacterDiagnosticsReport | null = null
  vfxEntries: StudioVfxEntry[] = []
  vfxVisible = true
  vfxCatalog: NiagaraVfxCatalogItem[] = []
  private vfxTime = 0
  private vfxAbort: AbortController | null = null
  private parts: PartRef[] = []
  private textures: TextureStore | null = null
  private abort: AbortController | null = null
  private animAbort: AbortController | null = null
  private listeners = new Set<() => void>()

  constructor(host: HTMLElement) {
    this.viewport = new Viewport(host)
    this.viewport.gizmo.setMode(this.mode)
    this.viewport.onFrame = (delta) => {
      const { character } = this
      this.vfxTime += delta
      const animTime = this.player.base ? this.player.time : this.vfxTime
      tickAnimatedMaterials(animTime)
      for (const entry of this.vfxEntries) {
        entry.vfx.group.visible = this.vfxVisible && entry.visible
        if (character && entry.vfx.group.visible) entry.vfx.syncAttachment(character)
        if (entry.vfx.group.visible) entry.vfx.setTime(animTime, this.viewport.camera)
      }
      if (!character) return
      const wasPlaying = this.player.playing
      this.player.update(character, delta)
      for (const p of this.props) {
        if (!p.character) continue
        attach(p, character)
        p.character.evaluate(p.clip && this.player.base ? { clip: p.clip, time: propTime(p.clip, this.player.time), weight: 1 } : null)
      }
      if (wasPlaying !== this.player.playing) this.changed()
      character.group.scale.setScalar(character.edits.size)
      this.viewport.followBone(character, this.selected, this.scaleOnly)
    }
    const point = new Vector3()
    this.viewport.nav.follow = () => {
      const { character, lock } = this
      // A camera that follows the bone under the cursor would drag it further and further away.
      if (!character || lock === 'none' || this.viewport.gizmo.dragging) return null
      const bone = lock === 'body' ? -1 : character.boneIndex(lock.slice(5))
      return lock !== 'body' && bone < 0 ? null : character.point(bone, point)
    }
    this.viewport.onPick = (bone) => this.select(bone)
    this.viewport.onDragStart = () => {
      const limb = this.limb()
      if (!limb) return
      this.player.playing = false
      this.limbDrag = this.character!.startLimb(limb)
    }
    this.viewport.onDrag = () => {
      if (!this.character || this.selected < 0) return
      if (this.limbDrag) this.character.dragLimb(this.limbDrag, this.viewport.target.position, this.symmetric)
      else this.character.setLocal(this.selected, this.viewport.target, this.scaleOnly, this.symmetric)
    }
    this.viewport.onDragEnd = () => {
      this.limbDrag = null
      this.character?.edits.commit()
      this.changed()
    }
  }

  subscribe = (listener: () => void) => {
    this.listeners.add(listener)
    return () => { this.listeners.delete(listener) }
  }
  changed = () => {
    this.character?.applyVisible()
    this.version++
    for (const l of this.listeners) l()
  }

  async open(path: string) {
    const abort = this.begin(path)
    this.diagnostics = null
    const [info, diag] = path.startsWith('skelrig:')
      ? [null, null]
      : await Promise.all([
          get<CharacterInfo>('model/character', { path }, abort.signal).catch(() => null),
          get<CharacterDiagnosticsReport>('model/character/diagnostics', { path }, abort.signal).catch(() => null),
        ])
    if (abort.signal.aborted) return
    this.diagnostics = diag
    const normalizeRole = (r: string): PartRole => (r === 'body' || r === 'face' || r === 'hair' || r === 'hat' ? r : 'other')
    const parts: PartRef[] = diag?.components?.length
      ? diag.components.filter((c) => c.state === 'readable').map((c) => ({ path: c.path, role: normalizeRole(c.role), defaultVisible: c.defaultActive }))
      : info?.parts?.length
        ? info.parts
        : [{ path, role: 'body' }]
    await this.build(parts.length ? parts : [{ path, role: 'body' }], abort)
  }

  /** Rebuild with one more or one fewer part; the pose and the animation stay. */
  async setParts(parts: PartRef[]) {
    const edits = this.character?.edits.data()
    await this.build(parts, this.begin(this.path), edits)
  }
  addPart(path: string) {
    if (!this.parts.some((p) => p.path === path)) return this.setParts([...this.parts, { path, role: 'other' }])
  }
  removePart(path: string) { return this.setParts(this.parts.filter((p) => p.path !== path)) }

  private begin(path: string) {
    this.abort?.abort()
    const abort = (this.abort = new AbortController())
    if (path !== this.path) {
      this.animAbort?.abort()
      this.player.play(null)
      this.player.additive = []
      this.basePath = ''
    }
    this.release()
    this.path = path
    this.loading = true
    this.error = ''
    this.problems = []
    this.changed()
    return abort
  }

  private async build(parts: PartRef[], abort: AbortController, edits?: PoseData) {
    this.parts = parts
    const textures = new TextureStore(this.viewport.renderer), character = new Character(textures)
    try {
      const failed = await character.load(parts, abort.signal)
      if (edits) {
        character.edits.restore(edits)
      }
      character.setWireframe(this.wireframe)
      if (!edits) for (const part of character.parts) {
        // Built-in weapons stand out in the rest pose, so they start hidden; the Parts tab shows them again.
        const weapon = (name: string) => /weapon/i.test(name)
        if (part.slots.some((x) => !weapon(x.name))) for (const x of part.slots) if (weapon(x.name)) character.edits.hidden.add(`${part.path}|${x.index}`)
      }
      character.edits.settle()
      character.applyVisible()
      character.evaluate(null)
      await this.viewport.show(character.group)
      abort.signal.throwIfAborted()
      this.character = character
      this.textures = textures
      this.problems = [
        ...failed.map((f) => ({ path: f.path, error: errorText(f.error) })),
        ...[...textures.failed].map(([path, error]) => ({ path, error })),
      ]
      this.viewport.frame(character.bounds())
      if (this.lock.startsWith('bone:') && character.boneIndex(this.lock.slice(5)) < 0) this.lock = 'body'
      this.viewport.showSkeleton(this.showBones ? character : null)
      void this.loadProps(parts.map((p) => p.path), textures, abort.signal)
      void this.loadInitialVfx(abort.signal)
    } catch (error) {
      character.dispose()
      textures.dispose()
      if (abort.signal.aborted) return
      this.error = errorText(error)
    }
    this.loading = false
    this.changed()
  }

  /** Find the set's items and put each on a socket: the first in the right hand, the next ones on the other sockets. */
  private async loadProps(parts: string[], textures: TextureStore, signal: AbortSignal) {
    try {
      const body = this.parts.find((p) => p.role === 'body')?.path ?? this.path
      const partSet = new Set(parts.map((p) => p.toLowerCase()))
      this.propChoices = (await findProps(body, parts, signal))
        .filter((m) => !partSet.has(m.path.toLowerCase()))
        .map((m) => ({ path: m.path, name: m.name }))
      const free = sockets(this.character!)
      this.changed()
      for (const [i, choice] of this.propChoices.entries()) {
        const prop = await loadProp(choice.path, free[Math.min(i, free.length - 1)] ?? '', textures, signal)
        if (signal.aborted) { disposeProp(prop); return }
        // Keep extra folder props hidden by default so rest pose stays clean; user can toggle in Parts/Props.
        prop.visible = false
        this.props = [...this.props, prop]
        await this.matchPropClip(prop)
        this.changed()
      }
    } catch (error) {
      if (!signal.aborted) this.problems = [...this.problems, { path: this.path, error: errorText(error) }]
      this.changed()
    }
  }
  /** Play the prop's own clip that goes with the body clip, if there is one. */
  private async matchPropClip(prop: Prop) {
    const paired = this.basePath ? pairedClip(prop, this.basePath) : null
    prop.clip = paired ? await readClip(paired.path).catch(() => null) : null
    if (!prop.chosen) prop.visible = prop.clip ? true : this.basePath ? !this.props.some((p) => p.clip) && prop === this.props[0] : prop === this.props[0]
  }
  setProp(prop: Prop, change: { socket?: string; visible?: boolean }) {
    Object.assign(prop, change)
    if (change.visible !== undefined) prop.chosen = true
    if (this.character) attach(prop, this.character)
    this.changed()
  }
  socketNames() { return this.character ? sockets(this.character) : [] }

  private async loadInitialVfx(signal: AbortSignal) {
    const autoVfx = this.diagnostics?.attachedVfx?.filter((v) => v.defaultActive) ?? []
    for (const v of autoVfx) {
      if (signal.aborted) return
      await this.addVfx(v.path, v.attachSocket ?? null)
    }
  }

  async addVfx(path: string, socket: string | null = null) {
    if (!this.textures) return
    if (this.vfxEntries.some((e) => e.path === path)) return
    this.vfxAbort ??= new AbortController()
    try {
      const vfx = await NiagaraVfxGroup.load(path, this.textures, this.vfxAbort.signal, socket)
      if (!vfx || this.vfxAbort.signal.aborted) { vfx?.dispose(); return }
      this.viewport.scene.add(vfx.group)
      if (this.character) vfx.syncAttachment(this.character)
      vfx.setTime(this.player.base ? this.player.time : this.vfxTime, this.viewport.camera)
      this.vfxEntries = [...this.vfxEntries, { path, name: vfx.data.name, socket, visible: true, vfx }]
      if (!this.bloomTouched && !this.bloom) {
        this.bloom = true
        this.viewport.setBloom(true)
      }
      this.changed()
    } catch (error) {
      this.problems = [...this.problems, { path, error: errorText(error) }]
      this.changed()
    }
  }

  removeVfx(path: string) {
    const existing = this.vfxEntries.find((e) => e.path === path)
    if (!existing) return
    this.viewport.scene.remove(existing.vfx.group)
    existing.vfx.dispose()
    this.vfxEntries = this.vfxEntries.filter((e) => e.path !== path)
    this.changed()
  }

  setVfxVisible(path: string, visible: boolean) {
    this.vfxEntries = this.vfxEntries.map((e) => (e.path === path ? { ...e, visible } : e))
    this.changed()
  }

  setVfxSocket(path: string, socket: string | null) {
    this.vfxEntries = this.vfxEntries.map((e) => {
      if (e.path !== path) return e
      e.vfx.attachSocket = socket
      if (this.character) e.vfx.syncAttachment(this.character)
      return { ...e, socket }
    })
    this.changed()
  }

  setAllVfxVisible(visible: boolean) {
    this.vfxVisible = visible
    this.changed()
  }

  async loadVfxCatalog(query = '') {
    try {
      const res = await get<{ total: number; items: NiagaraVfxCatalogItem[] }>('vfx/catalog', { q: query, limit: 60 })
      this.vfxCatalog = res.items ?? []
      this.changed()
    } catch {
      this.vfxCatalog = []
    }
  }

  private release() {
    this.vfxAbort?.abort()
    this.vfxAbort = null
    for (const e of this.vfxEntries) {
      this.viewport.scene.remove(e.vfx.group)
      e.vfx.dispose()
    }
    this.vfxEntries = []
    for (const p of this.props) disposeProp(p)
    this.props = []
    this.propChoices = []
    this.select(-1)
    this.viewport.showSkeleton(null)
    this.character?.dispose()
    this.textures?.dispose()
    this.character = this.textures = null
  }

  select(bone: number) {
    this.selected = bone
    this.viewport.select(this.character, bone, !!this.limb())
    this.changed()
  }
  setMode(mode: GizmoMode) {
    this.mode = mode
    this.viewport.gizmo.setMode(mode)
    this.select(this.selected)
  }
  /** The limb that moving the selected bone bends, if any. */
  private limb() {
    return this.mode === 'translate' && this.selected >= 0 ? this.character?.limb(this.selected) ?? null : null
  }
  setPickHelpers(value: boolean) {
    this.viewport.pickHelpers = value
    this.viewport.indexSkeleton()
    this.changed()
  }
  setOption(change: { scaleOnly?: boolean; symmetric?: boolean }) {
    Object.assign(this, change)
    this.changed()
  }
  setLock(lock: Studio['lock']) {
    this.lock = lock
    const point = this.viewport.nav.follow()
    if (point) this.viewport.nav.lookAt(point.clone())
    this.changed()
  }
  /** Bring the selected bone, or the whole body, to the middle of the picture. */
  focus() {
    const { character, viewport } = this
    if (!character) return
    const bone = this.selected, size = character.bounds().getSize(new Vector3()).length() * character.edits.size
    viewport.nav.lookAt(character.point(bone, new Vector3()), Math.max(size * (bone < 0 ? 1.5 : 0.35), 0.05))
  }
  setLighting(lighting: Lighting) {
    this.lighting = lighting
    this.viewport.setLighting(lighting)
    this.changed()
  }
  setGrid(value: boolean) {
    this.grid = value
    this.viewport.setGrid(value)
    this.changed()
  }
  setBloom(value: boolean) {
    this.bloom = value
    this.bloomTouched = true
    this.viewport.setBloom(value)
    this.changed()
  }
  setWireframe(value: boolean) {
    this.wireframe = value
    this.character?.setWireframe(value)
    this.changed()
  }
  setShowBones(value: boolean) {
    this.showBones = value
    this.viewport.showSkeleton(value ? this.character : null)
    this.changed()
  }
  setSlot(part: Part, index: number, visible: boolean) { this.edit((c) => c.setHidden(`${part.path}|${index}`, !visible)) }
  setPart(part: Part, change: { visible?: boolean; lod?: number }) {
    if (change.lod !== undefined) this.character?.setLod(part, change.lod)
    if (change.visible !== undefined) this.character?.setHidden(part.path, !change.visible)
    this.changed()
  }

  private async clip(path: string) {
    const clip = parseClip(await getBinary('anim', { path }, this.animAbort?.signal))
    if (this.character && !this.character.matchedBones(clip) && !clip.curves.length) throw new Error(`${baseName(path)}: no bone matches`)
    return clip
  }

  async playBase(path: string) {
    this.animAbort?.abort()
    const abort = (this.animAbort = new AbortController())
    const clip = await this.clip(path)
    if (abort.signal.aborted) return
    this.player.play(clip)
    this.basePath = path
    for (const p of this.props) p.clip = null
    await Promise.all(this.props.map((p) => this.matchPropClip(p)))
    for (const p of this.props) await this.matchPropClip(p)
    this.changed()
  }
  stop() {
    this.player.play(null)
    this.basePath = ''
    for (const p of this.props) { p.clip = null; if (!p.chosen) p.visible = p === this.props[0] }
    this.changed()
  }
  async toggleAdditive(path: string) {
    const { player } = this
    if (player.additive.some((l) => l.path === path)) player.additive = player.additive.filter((l) => l.path !== path)
    else {
      const owner = this.path
      const clip: Clip = await this.clip(path)
      if (owner !== this.path || player.additive.some((l) => l.path === path)) return
      player.additive = [...player.additive, { path, clip, weight: 1, time: 0 }]
    }
    this.changed()
  }

  /** Run one finished edit on the pose. */
  edit(change: (character: Character) => void) {
    if (!this.character) return
    change(this.character)
    this.changed()
  }
  undo = () => this.edit((c) => c.edits.undo())
  redo = () => this.edit((c) => c.edits.redo())

  dispose() {
    this.abort?.abort()
    this.animAbort?.abort()
    this.release()
    this.viewport.dispose()
  }
}

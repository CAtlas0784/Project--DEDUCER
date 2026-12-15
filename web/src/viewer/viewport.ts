import * as THREE from 'three'
import { OrbitControls } from 'three/examples/jsm/controls/OrbitControls.js'
import { TransformControls } from 'three/examples/jsm/controls/TransformControls.js'
import { RoomEnvironment } from 'three/examples/jsm/environments/RoomEnvironment.js'
import { EffectComposer } from 'three/examples/jsm/postprocessing/EffectComposer.js'
import { OutputPass } from 'three/examples/jsm/postprocessing/OutputPass.js'
import { RenderPass } from 'three/examples/jsm/postprocessing/RenderPass.js'
import { UnrealBloomPass } from 'three/examples/jsm/postprocessing/UnrealBloomPass.js'
import { DofPass, type Lens } from './dof'
import type { MapFogJson } from './mapLights'
import { FilmPass, type Grade } from './film'
import { VfxLightPool } from './vfxLights'
import { GradePass, type PostSettings } from './grade'
import type { Character } from './character'
import { Navigator } from './navigator'

/** `map`: the generic rig is off and the scene's own lights (see `MapLightRig`) light it. */
export type Lighting = 'studio' | 'soft' | 'outdoor' | 'flat' | 'rim' | 'map'
export type GizmoMode = 'rotate' | 'translate' | 'scale'

const presets: Record<Lighting, { env: number; key: number; fill: number; rim: number; ambient: number; hemi: number; color: number }> = {
  studio: { env: 0.32, key: 1.35, fill: 0.45, rim: 0.55, ambient: 0.08, hemi: 0.35, color: 0xfff6eb },
  soft: { env: 0.45, key: 0.75, fill: 0.45, rim: 0.15, ambient: 0.15, hemi: 0.4, color: 0xffffff },
  outdoor: { env: 0.38, key: 1.85, fill: 0.25, rim: 0.20, ambient: 0.10, hemi: 0.45, color: 0xffeed6 },
  flat: { env: 0, key: 0, fill: 0, rim: 0, ambient: 2.0, hemi: 0.2, color: 0xffffff },
  rim: { env: 0.15, key: 0.45, fill: 0.1, rim: 2.4, ambient: 0.05, hemi: 0.2, color: 0xcfe0ff },
  // Reflection captures in the airship use Brightness 0.1–0.15; everything else comes from the map's lights.
  map: { env: 0.15, key: 0, fill: 0, rim: 0, ambient: 0, hemi: 0, color: 0xffffff },
}

/** Scene, camera and helpers; pages drive it through `onFrame`. */
// Strength of this viewer's bloom per unit of the game's `BloomIntensity` (4 to 10 in cutscenes).
const shotBloomScale = 0.005

/**
 * WebGPU prototype switch (0.8.4 spike, docs/WEBGPU_PORT_PLAN.md). Off by default: nothing below runs unless
 * `localStorage.deducerRenderer = 'webgpu'` or `window.deducerWebGPU = true`. `WebGPURenderer` needs an async `init()`, so a
 * renderer is made ahead of time by `prepareRenderer()` (main.tsx awaits it at start); a `Viewport` made without one uses WebGL.
 */
let pendingGpu: THREE.WebGLRenderer | null = null
let gpuModule: typeof import('three/webgpu') | null = null
const wantsWebGPU = () => (window as unknown as { deducerWebGPU?: boolean }).deducerWebGPU === true || localStorage.getItem('deducerRenderer') === 'webgpu'
export async function prepareRenderer(): Promise<boolean> {
  if (!wantsWebGPU() || pendingGpu) return Boolean(pendingGpu)
  try {
    gpuModule ??= await import('three/webgpu')
    const r = new gpuModule.WebGPURenderer({ antialias: true, powerPreference: 'high-performance' })
    await r.init()
    // The WebGL renderer has these; the textures code reads them. BC formats are not asked for here yet (see the plan), so every texture takes the host's PNG path.
    const shim = r as unknown as { capabilities: unknown; extensions: unknown }
    shim.capabilities = { getMaxAnisotropy: () => 16 }
    shim.extensions = { has: () => false }
    pendingGpu = r as unknown as THREE.WebGLRenderer
    return true
  } catch (e) {
    console.warn('[deducer] WebGPU renderer failed to start, using WebGL:', e)
    return false
  }
}

export class Viewport {
  readonly renderer: THREE.WebGLRenderer
  readonly scene = new THREE.Scene()
  readonly camera = new THREE.PerspectiveCamera(40, 1, 0.01, 2000)
  /** Set to render through a game camera. */
  activeCamera: THREE.PerspectiveCamera | null = null
  readonly orbit: OrbitControls
  readonly gizmo: TransformControls
  readonly nav: Navigator
  onFrame: (delta: number) => void = () => {}
  onPick: (bone: number) => void = () => {}
  /** Whether clicks may select cloth, hair and other helper bones. */
  pickHelpers = false
  onDragStart: () => void = () => {}
  onDrag: () => void = () => {}
  onDragEnd: () => void = () => {}

  private host: HTMLElement
  private grid = new THREE.GridHelper(10, 20, 0x55555c, 0x2c2c31)
  private lights = {
    key: new THREE.DirectionalLight(),
    fill: new THREE.DirectionalLight(),
    rim: new THREE.DirectionalLight(),
    ambient: new THREE.AmbientLight(),
    hemi: new THREE.HemisphereLight(0xdce8ff, 0x3a3632, 0.35),
  }
  private helpers = new THREE.Group()
  private lines: THREE.LineSegments<THREE.BufferGeometry, THREE.Material> | null = null
  private points: THREE.Points<THREE.BufferGeometry, THREE.Material> | null = null
  private skeletonOwner: Character | null = null
  private selected = -1
  private proxy = new THREE.Object3D()
  private environment: THREE.WebGLRenderTarget
  private lighting: Lighting = 'studio'
  private observer: ResizeObserver
  private timer = new THREE.Timer()
  private down = { x: 0, y: 0 }
  private gizmoWasUsed = false
  private removeListeners: () => void
  private readonly effectLights = new VfxLightPool()
  private bloomEnabled = false
  /** True when `renderer` is a WebGPURenderer (prototype): the post chain is bypassed and ShaderMaterials are hidden. */
  gpu = false
  private gpuFrame = 0
  private composer: EffectComposer | null = null
  private renderPass: RenderPass | null = null
  private bloomPass: UnrealBloomPass | null = null
  private dofPass: DofPass | null = null
  private gradePass: GradePass | null = null
  private filmPass: FilmPass | null = null
  private outputPass: OutputPass | null = null
  private bloomThreshold = 1.45
  private bloomStrength = 0.36
  private bloomRadius = 0.35

  constructor(host: HTMLElement) {
    this.host = host
    if (pendingGpu) {
      this.renderer = pendingGpu
      this.gpu = true
      pendingGpu = null
      void prepareRenderer() // the next viewport (a page change) gets one too
    } else this.renderer = new THREE.WebGLRenderer({ antialias: true, alpha: false, stencil: true, powerPreference: 'high-performance' })
    this.renderer.setPixelRatio(Math.min(devicePixelRatio, 2))
    this.renderer.toneMapping = THREE.ACESFilmicToneMapping
    this.renderer.toneMappingExposure = 0.88
    this.renderer.outputColorSpace = THREE.SRGBColorSpace
    this.renderer.setClearColor(0x17171a, 1)
    const canvas = this.renderer.domElement
    canvas.style.cssText = 'display:block;width:100%;height:100%;touch-action:none'
    host.append(canvas)

    const Pmrem = this.gpu && gpuModule ? (gpuModule.PMREMGenerator as unknown as typeof THREE.PMREMGenerator) : THREE.PMREMGenerator
    const pmrem = new Pmrem(this.renderer), room = new RoomEnvironment()
    this.environment = pmrem.fromScene(room, 0.04)
    room.dispose()
    pmrem.dispose()
    this.scene.environment = this.environment.texture

    const { key, fill, rim, ambient, hemi } = this.lights
    key.position.set(2, 4, 4)
    fill.position.set(-4, 2, 3)
    rim.position.set(-2, 4, -5)
    this.scene.add(key, fill, rim, ambient, hemi, this.grid, this.helpers, this.effectLights.group)
    this.setLighting('studio')

    this.orbit = new OrbitControls(this.camera, canvas)
    this.orbit.enableDamping = true
    this.orbit.dampingFactor = 0.12
    this.camera.position.set(1, 1.5, 4)
    this.orbit.target.set(0, 1, 0)
    this.nav = new Navigator(this.camera, this.orbit, canvas)
    this.gizmo = new TransformControls(this.camera, canvas)
    this.gizmo.setSpace('local')
    this.gizmo.setSize(0.75)
    this.helpers.add(this.gizmo.getHelper())
    this.gizmo.addEventListener('dragging-changed', (e) => {
      this.orbit.enabled = !e.value
      this.gizmoWasUsed = true
      if (e.value) this.onDragStart()
      else this.onDragEnd()
    })
    this.gizmo.addEventListener('objectChange', () => this.onDrag())

    const down = (e: PointerEvent) => {
      this.down = { x: e.clientX, y: e.clientY }
      this.gizmoWasUsed = this.gizmo.dragging
    }
    const up = (e: PointerEvent) => {
      if (e.button === 0 && !this.gizmoWasUsed && Math.hypot(e.clientX - this.down.x, e.clientY - this.down.y) < 4) this.pick(e)
    }
    canvas.addEventListener('pointerdown', down)
    canvas.addEventListener('pointerup', up)
    this.removeListeners = () => {
      canvas.removeEventListener('pointerdown', down)
      canvas.removeEventListener('pointerup', up)
    }

    this.observer = new ResizeObserver(() => this.resize())
    this.observer.observe(host)
    this.resize()
    this.renderer.setAnimationLoop(this.tick)
  }

  /** While true the loop draws nothing, so a warm-up can prepare programs without compiling them one by one. */
  suspended = false

  private tick = (time: number) => {
    if (this.suspended) return
    this.timer.update(time)
    const delta = Math.min(this.timer.getDelta(), 0.1)
    this.onFrame(delta)
    if (!this.activeCamera) this.nav.update(delta)
    this.render()
  }

  /** While recording: the loop stops, the floor grid hides and the picture has a fixed size, drawn only by `draw`. */
  private held: number | null = null
  private heldGrid = false
  hold(width: number, height: number) {
    this.renderer.setAnimationLoop(null)
    if (this.held === null) { this.held = this.renderer.getPixelRatio(); this.heldGrid = this.grid.visible }
    this.grid.visible = false
    this.renderer.setPixelRatio(1)
    this.renderer.setSize(width, height, false)
    this.camera.aspect = width / height
    this.camera.updateProjectionMatrix()
    this.syncComposerSize(width, height, 1)
  }
  release() {
    if (this.held === null) return
    this.renderer.setPixelRatio(this.held)
    this.grid.visible = this.heldGrid
    this.held = null
    this.resize()
    this.timer.reset()
    this.renderer.setAnimationLoop(this.tick)
  }
  /** True while a recording holds the viewport: the frame loop (and so the page's `onFrame`) is stopped. */
  get holding() { return this.held !== null }
  draw() { this.render() }

  get bloom() { return this.bloomEnabled }

  setBloom(enabled: boolean, opts?: { threshold?: number; strength?: number; radius?: number }) {
    if (opts?.threshold !== undefined) this.bloomThreshold = opts.threshold
    if (opts?.strength !== undefined) this.bloomStrength = opts.strength
    if (opts?.radius !== undefined) this.bloomRadius = opts.radius
    this.bloomEnabled = enabled
    if (enabled) this.ensureComposer()
    if (this.bloomPass) {
      this.bloomPass.threshold = this.bloomThreshold
      this.bloomPass.strength = this.bloomStrength
      this.bloomPass.radius = this.bloomRadius
    }
  }

  private ensureComposer() {
    if (this.composer) return
    const size = this.renderer.getSize(new THREE.Vector2())
    const w = Math.max(1, size.x), h = Math.max(1, size.y)
    const pr = this.renderer.getPixelRatio()
    const target = new THREE.WebGLRenderTarget(Math.max(1, Math.floor(w * pr)), Math.max(1, Math.floor(h * pr)), {
      // Only full-screen passes write here; the scene is multisampled in its own target (`DofPass`).
      type: THREE.HalfFloatType,
    })
    const composer = new EffectComposer(this.renderer, target)
    composer.setPixelRatio(pr)
    composer.setSize(w, h)
    const renderPass = new RenderPass(this.scene, this.activeCamera ?? this.camera)
    const dofPass = new DofPass(this.scene, this.activeCamera ?? this.camera)
    const bloomPass = new UnrealBloomPass(new THREE.Vector2(w, h), this.bloomStrength, this.bloomRadius, this.bloomThreshold)
    const outputPass = new OutputPass()
    composer.addPass(renderPass)
    composer.addPass(dofPass)
    this.dofPass = dofPass
    composer.addPass(bloomPass)
    composer.addPass(outputPass)
    this.outputPass = outputPass
    this.filmPass = new FilmPass()
    composer.addPass(this.filmPass)
    this.gradePass = new GradePass()
    composer.addPass(this.gradePass)
    this.composer = composer
    this.renderPass = renderPass
    this.bloomPass = bloomPass
  }

  private syncComposerSize(w: number, h: number, pr = this.renderer.getPixelRatio()) {
    if (!this.composer || !this.bloomPass) return
    this.composer.setPixelRatio(pr)
    this.composer.setSize(w, h)
    this.bloomPass.resolution.set(w, h)
  }

  private resize() {
    const { clientWidth: w, clientHeight: h } = this.host
    if (!w || !h || this.held !== null) return
    this.renderer.setSize(w, h, false)
    this.camera.aspect = w / h
    this.camera.updateProjectionMatrix()
    this.syncComposerSize(w, h)
  }

  /** The target the scene is drawn into with `camera`: a program compiled for another one is not the one used. */
  sceneTarget(camera: THREE.Camera): THREE.WebGLRenderTarget | null {
    if (!(camera.userData.lens || camera.userData.post || camera.userData.grade || camera.userData.fog || this.bloomEnabled)) return null
    this.ensureComposer()
    return this.composer?.readBuffer ?? null
  }

  /** Draws one frame now through the same path as the render loop (canvas or bloom composer). */
  renderNow() { this.render() }

  get dofStats() {
    return this.dofPass ? { lateCount: this.dofPass.lastLateCount, lateSkipped: this.dofPass.lastLateSkipped } : null
  }

  private bars?: HTMLDivElement[]
  private barsKey = 'none'

  /** Black bars around a picture of aspect `target` (a camera that keeps its sensor's shape, `bConstrainAspectRatio`). */
  private drawBars(target: number | null) {
    const a = this.camera.aspect
    let css = ['', ''], key = 'none'
    if (target && Math.abs(a - target) > 0.01) {
      if (a > target) {
        const w = ((1 - target / a) / 2) * 100
        css = [`left:0;top:0;bottom:0;width:${w}%`, `right:0;top:0;bottom:0;width:${w}%`]
      } else {
        const h = ((1 - a / target) / 2) * 100
        css = [`top:0;left:0;right:0;height:${h}%`, `bottom:0;left:0;right:0;height:${h}%`]
      }
      key = css.join('|')
    }
    if (key === this.barsKey) return
    this.barsKey = key
    if (!this.bars) {
      if (getComputedStyle(this.host).position === 'static') this.host.style.position = 'relative'
      this.bars = [0, 1].map(() => this.host.appendChild(document.createElement('div')))
    }
    this.bars.forEach((bar, i) => (bar.style.cssText = key === 'none' ? 'display:none' : `position:absolute;background:#000;pointer-events:none;${css[i]}`))
  }

  private render() {
    if (!this.activeCamera) this.orbit.update()
    this.updateSkeleton()
    const camera = this.activeCamera ?? this.camera
    if (camera.aspect !== this.camera.aspect) {
      camera.aspect = this.camera.aspect
      camera.updateProjectionMatrix()
    }
    this.drawBars(this.activeCamera ? ((camera.userData.letterbox as number | null | undefined) ?? null) : null)
    this.effectLights.update(this.scene, camera)
    const lens = camera.userData.lens as Lens | null | undefined
    const post = camera.userData.post as PostSettings | null | undefined
    const fog = camera.userData.fog as MapFogJson | null | undefined
    if (this.gpu) {
      this.hideUnsupported()
      this.renderer.render(this.scene, camera)
      return
    }
    if (lens || post || camera.userData.grade || fog) this.ensureComposer()
    if ((lens || post || camera.userData.grade || fog || this.bloomEnabled) && this.composer && this.renderPass && this.dofPass && this.bloomPass && this.gradePass) {
      this.renderPass.camera = camera
      this.renderPass.enabled = false
      this.dofPass.enabled = true
      this.dofPass.set(camera, lens ?? null)
      this.dofPass.setFog(camera, fog ?? null)
      // The toggle's own bloom wins; else the shot's, scaled to this pass (Unreal's is a different bloom) and
      // with the threshold above screen white whatever the exposure.
      const shotBloom = post?.bloom ?? 0
      this.bloomPass.enabled = this.bloomEnabled || shotBloom > 0
      this.bloomPass.strength = this.bloomEnabled ? this.bloomStrength : shotBloom * shotBloomScale
      this.bloomPass.radius = this.bloomEnabled ? this.bloomRadius : 0.45
      this.bloomPass.threshold = this.bloomEnabled ? this.bloomThreshold : 1.5 / this.renderer.toneMappingExposure
      this.gradePass.enabled = Boolean(post) && post!.vignette > 0 // the pass is an identity at vignette 0
      // A graded map's picture goes to the screen Unreal's way instead of three.js's.
      const grade = camera.userData.grade as Grade | null | undefined
      this.outputPass!.enabled = !grade
      this.filmPass!.enabled = Boolean(grade)
      if (grade) this.filmPass!.set(grade, this.renderer.toneMappingExposure)
      if (post) this.gradePass.set(post, camera.aspect)
      this.composer.render()
    } else {
      this.renderer.render(this.scene, camera)
    }
  }

  private stand: THREE.Material | null = null
  /** WebGPU prototype: three's WebGPURenderer has no ShaderMaterial. Swap each for an invisible material (original kept in userData) every 10th frame. */
  private hideUnsupported() {
    if (this.gpuFrame++ % 10 !== 0) return
    this.stand ??= new THREE.MeshBasicMaterial({ visible: false })
    const swap = (m: THREE.Material) => ((m as THREE.ShaderMaterial).isShaderMaterial ? this.stand! : m)
    this.scene.traverse((o) => {
      const mesh = o as THREE.Mesh
      if (!mesh.material) return
      const was = mesh.material
      const now = Array.isArray(was) ? was.map(swap) : swap(was)
      if (Array.isArray(was) ? was.some((m, i) => m !== (now as THREE.Material[])[i]) : was !== now) {
        mesh.userData.webglMaterial = was
        mesh.material = now
        this.hidden++
      }
    })
  }
  /** Meshes whose ShaderMaterial the WebGPU prototype swapped out (diagnostic). */
  hidden = 0

  /** A map's own reflection source in place of the stand-in room; call after `setLighting('map')`. */
  setReflection(texture: THREE.Texture | null) {
    this.scene.environment = texture ?? this.environment.texture
    this.scene.environmentIntensity = texture ? 1 : presets[this.lighting].env
  }

  /** A map's sky cube behind everything the scene does not draw; `setLighting` removes it. */
  setSky(texture: THREE.Texture | null) {
    this.scene.background = texture
  }

  setLighting(name: Lighting, exposure?: number) {
    this.lighting = name
    this.scene.background = null
    this.scene.environment = this.environment.texture
    const p = presets[name]
    this.renderer.toneMappingExposure = exposure ?? 0.88
    this.scene.environmentIntensity = p.env
    this.lights.key.intensity = p.key
    this.lights.key.color.set(p.color)
    this.lights.fill.intensity = p.fill
    this.lights.rim.intensity = p.rim
    this.lights.ambient.intensity = p.ambient
    this.lights.hemi.intensity = p.hemi
  }
  setGrid(visible: boolean) { this.grid.visible = visible }

  /** Clip planes and grid for a scene of known size in metres. */
  setRange(near: number, far: number) {
    this.camera.near = near
    this.camera.far = far
    this.camera.updateProjectionMatrix()
    this.grid.scale.setScalar(1)
  }
  frame(box: THREE.Box3) {
    if (box.isEmpty()) return
    const center = box.getCenter(new THREE.Vector3()), radius = Math.max(box.getSize(new THREE.Vector3()).length() / 2, 0.02)
    const distance = radius / Math.sin(THREE.MathUtils.degToRad(this.camera.fov / 2)) / Math.min(1, this.camera.aspect)
    this.camera.near = distance / 500
    this.camera.far = distance * 100
    this.camera.position.copy(center).add(new THREE.Vector3(0.3, 0.12, 1).normalize().multiplyScalar(distance))
    this.camera.updateProjectionMatrix()
    this.orbit.target.copy(center)
    this.orbit.update()
    this.grid.scale.setScalar(10 ** Math.round(Math.log10(radius)))
    this.nav.setHome()
  }

  /** Compile shaders before the model enters the scene so the first frame does not stall. */
  async show(object: THREE.Object3D) {
    await this.renderer.compileAsync(object, this.camera, this.scene)
    this.scene.add(object)
  }

  showSkeleton(character: Character | null) {
    for (const item of [this.lines, this.points]) {
      item?.removeFromParent()
      item?.geometry.dispose()
      item?.material.dispose()
    }
    this.lines = this.points = null
    this.skeletonOwner = character
    if (!character?.bones.length) return
    const n = character.bones.length
    const buffer = (count: number) => new THREE.BufferAttribute(new Float32Array(count * 3), 3)
    const points = new THREE.BufferGeometry().setAttribute('position', buffer(n)).setAttribute('color', buffer(n))
    const lines = new THREE.BufferGeometry().setAttribute('position', buffer(n * 2))
    this.points = new THREE.Points(points, new THREE.PointsMaterial({ size: 6, sizeAttenuation: false, vertexColors: true, depthTest: false, transparent: true }))
    this.lines = new THREE.LineSegments(lines, new THREE.LineBasicMaterial({ color: 0x38bdf8, depthTest: false, transparent: true, opacity: 0.6 }))
    for (const item of [this.lines, this.points]) {
      item.frustumCulled = false
      item.renderOrder = 10
      this.helpers.add(item)
    }
    this.indexSkeleton()
  }

  /** Draw only the bones a click can select, plus the selected one. */
  indexSkeleton() {
    const { skeletonOwner: owner, points, lines } = this
    if (!owner || !points || !lines) return
    const shown = owner.bones.flatMap((_, i) => (this.pickHelpers || i === this.selected || !owner.isHelper(i) ? [i] : []))
    points.geometry.setIndex(shown)
    lines.geometry.setIndex(shown.flatMap((i) => [i * 2, i * 2 + 1]))
  }

  private updateSkeleton() {
    const { skeletonOwner: owner, points, lines } = this
    if (!owner || !points || !lines) return
    const p = points.geometry.attributes.position, c = points.geometry.attributes.color, l = lines.geometry.attributes.position
    const v = new THREE.Vector3()
    owner.group.updateMatrixWorld()
    owner.bones.forEach(({ node, parent, name }, i) => {
      v.setFromMatrixPosition(node.matrixWorld)
      p.setXYZ(i, v.x, v.y, v.z)
      l.setXYZ(i * 2, v.x, v.y, v.z)
      if (parent >= 0) v.setFromMatrixPosition(owner.bones[parent].node.matrixWorld)
      l.setXYZ(i * 2 + 1, v.x, v.y, v.z)
      if (i === this.selected) c.setXYZ(i, 1, 0.6, 0.05)
      else if (owner.edits.offsets.has(name)) c.setXYZ(i, 0.1, 0.8, 0.4)
      else c.setXYZ(i, 0.8, 0.85, 0.9)
    })
    p.needsUpdate = c.needsUpdate = l.needsUpdate = true
  }

  private pick(e: PointerEvent) {
    const owner = this.skeletonOwner
    if (!owner) return
    const rect = this.renderer.domElement.getBoundingClientRect(), v = new THREE.Vector3()
    // Screen pixels of each joint; null behind the camera.
    const at = owner.bones.map(({ node }) => {
      v.setFromMatrixPosition(node.matrixWorld).project(this.activeCamera ?? this.camera)
      return v.z > 1 ? null : { x: rect.left + ((v.x + 1) / 2) * rect.width - e.clientX, y: rect.top + ((1 - v.y) / 2) * rect.height - e.clientY }
    })
    const radius = 12
    let joint = -1, jointDistance = radius, line = -1, lineDistance = radius, helper = -1, helperDistance = radius
    owner.bones.forEach(({ parent }, i) => {
      const p = at[i]
      if (!p) return
      const d = Math.hypot(p.x, p.y)
      if (!this.pickHelpers && owner.isHelper(i)) {
        if (d < helperDistance) { helper = i; helperDistance = d }
        return
      }
      if (d < jointDistance) { joint = i; jointDistance = d }
      // The line from the parent to this joint belongs to the parent: clicking a forearm selects the forearm.
      const q = parent >= 0 ? at[parent] : null
      if (this.pickHelpers || !q || owner.isHelper(parent)) return
      const dx = p.x - q.x, dy = p.y - q.y
      const t = Math.min(1, Math.max(0, -(q.x * dx + q.y * dy) / (dx * dx + dy * dy || 1)))
      const away = Math.hypot(q.x + dx * t, q.y + dy * t)
      if (away < lineDistance) { line = parent; lineDistance = away }
    })
    const best = joint >= 0 ? joint : line >= 0 ? line : helper >= 0 ? owner.mainBone(helper) : -1
    if (best >= 0) this.onPick(best)
  }

  /**
   * The gizmo moves a stand-in beside the bone, because the bone itself is rewritten every frame.
   * With `world` the stand-in stays outside the skeleton, so bending the limb does not move it mid-drag.
   */
  select(character: Character | null, index: number, world = false) {
    this.gizmo.detach()
    this.proxy.removeFromParent()
    this.selected = index
    this.indexSkeleton()
    if (!character || index < 0) return
    const parent = world ? this.helpers : character.bones[index].node.parent!
    parent.add(this.proxy)
    this.gizmo.setSpace(world ? 'world' : 'local')
    this.followBone(character, index)
    this.gizmo.attach(this.proxy)
  }
  followBone(character: Character, index: number, only = false) {
    if (this.gizmo.dragging || index < 0) return
    const { node } = character.bones[index]
    if (this.proxy.parent === this.helpers) {
      node.getWorldPosition(this.proxy.position)
      this.proxy.quaternion.identity()
      this.proxy.scale.set(1, 1, 1)
      return
    }
    this.proxy.position.copy(node.position)
    this.proxy.quaternion.copy(node.quaternion)
    character.gizmoScale(index, only, this.proxy.scale)
  }
  get target() { return this.proxy }

  screenshot() {
    const grid = this.grid.visible
    this.grid.visible = this.helpers.visible = false
    // The same path as the screen, so bloom is in the picture too.
    this.render()
    const data = this.renderer.domElement.toDataURL('image/png')
    this.grid.visible = grid
    this.helpers.visible = true
    return data
  }

  dispose() {
    this.renderer.setAnimationLoop(null)
    this.removeListeners()
    this.nav.dispose()
    this.observer.disconnect()
    this.showSkeleton(null)
    this.gizmo.detach()
    this.gizmo.dispose()
    this.orbit.dispose()
    this.grid.dispose()
    this.environment.dispose()
    this.bloomPass?.dispose()
    this.dofPass?.dispose()
    this.gradePass?.dispose()
    this.filmPass?.dispose()
    this.composer?.dispose()
    this.timer.dispose()
    this.renderer.dispose()
    ;(this.renderer as { forceContextLoss?: () => void }).forceContextLoss?.()
    this.renderer.domElement.remove()
  }
}

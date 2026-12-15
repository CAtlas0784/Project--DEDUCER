import * as THREE from 'three'
import { get, getBinary, send, type WorldComponentNode, type WorldMeshRef, type WorldOverview, type WorldScenePage, type WorldStreamingCellInfo } from '@/lib/api'
import { Container, type MaterialInfo, type ModelJson } from './binary'
import { buildMaterial, foliageSpeciesVariant } from './material'
import { TextureStore } from './textures'
import { OcclusionCuller, type OccluderEntry } from './occlusion'

export type WorldLayerKey = 'terrain' | 'buildings' | 'props' | 'vegetation' | 'other'

export type ParsedWorldMesh = {
  geometries: THREE.BufferGeometry[]
  /** Unreal LOD number of each geometry. */
  lodSources: number[]
  screenSize: number[] | null
  minLod: number
  materials: THREE.Material[]
  bounds: THREE.Box3
  vertexCount: number
  triangleCount: number
}

export type StreamedNodeRecord = {
  node: WorldComponentNode
  meshRef: WorldMeshRef | null
  layer: WorldLayerKey
  sourceMapPath: string
  containerName: string
  object: THREE.Object3D
  vertexCount: number
  triangleCount: number
  isHlod: boolean
  /** World-space bounding sphere, used for distance / screen-size culling. */
  sphere?: THREE.Sphere
  /** Hidden by distance / size culling at the last pass; a hidden record needs to come a little closer to show again. */
  culled?: boolean
  /** Eligible large opaque single-sided occluder entry for software Hi-Z occlusion culling. */
  occluder?: OccluderEntry
  /** Per-instance culling and dynamic LOD state for InstancedMesh nodes. */
  instanceData?: {
    total: number
    matrices: Float32Array
    centers: Float32Array
    radii: Float32Array
    geometries: THREE.BufferGeometry[]
    lodSources: number[]
    screenSize: number[] | null
    minLod: number
    baseRadius: number
    lastLod: number
    lastCount: number
    lastHash: number
  }
}

export type WorldStreamStats = {
  overview: WorldOverview | null
  totalActors: number
  totalCells: number
  streamedCells: number
  totalSublevels: number
  streamedSublevels: number
  loadedNodes: number
  renderables: number
  instancedCount: number
  missingMeshCount: number
  loading: boolean
  progress: number
  warnings: string[]
}

export function classifyEnvironmentLayer(node: WorldComponentNode, meshRef?: WorldMeshRef | null): WorldLayerKey {
  const hay = `${meshRef?.objectPath ?? ''} ${meshRef?.filePath ?? ''} ${node.componentName} ${node.actorName}`.toLowerCase()
  if (/landscape|terrain|mountain|hill|vista|ground|floor_terrain|road|street|pavement|bridge|cliff|rock_large|water|river|lake|ocean/.test(hay)) {
    return 'terrain'
  }
  if (/tree|bush|shrub|grass|foliage|fern|flower|ivy|vine|leaf|leaves|hedge|moss|pine|oak|cypress|plant/.test(hay)) {
    return 'vegetation'
  }
  if (/bldn|building|house|wall|roof|facade|arch|pillar|column|stair|balcony|tower|gate|door|window|shop|mansion|cafe|bridge_struct|interior|room/.test(hay)) {
    return 'buildings'
  }
  if (/prop|chair|table|lamp|lantern|bench|barrel|crate|box|cart|sign|fence|chimney|balloon|manhole|kettle|sofa|bed|shelf|pot|vase|statue/.test(hay)) {
    return 'props'
  }
  return 'other'
}

function makeTransformMatrix(pos: [number, number, number], rot: [number, number, number, number], scale: [number, number, number]) {
  return new THREE.Matrix4().compose(
    new THREE.Vector3(pos[0], pos[1], pos[2]),
    new THREE.Quaternion(rot[0], rot[1], rot[2], rot[3]),
    new THREE.Vector3(scale[0], scale[1], scale[2]),
  )
}

/** Mesh LODs kept per asset (Unreal's limit). */
const MAX_LODS = 8
/** Fallback when a mesh's ScreenSize could not be read: LOD i beyond boundingRadius × factor[i] metres. */
const LOD_DISTANCE_FACTORS = [0, 6, 16, 40, 80, 160, 320, 640]

const lodCam = new THREE.Vector3()
const lodObj = new THREE.Vector3()

/**
 * Unreal's static mesh LOD choice (ComputeStaticMeshLOD). Screen size = 2 · max(P00, P11) / 2 · R / distance with
 * the camera's own projection, so a long cutscene lens keeps detail far away. Walking from the last LOD, the first
 * ScreenSize above the screen size wins, never below MinLOD; then the first shipped LOD at or after that number.
 */
class UnrealLod extends THREE.LOD {
  private readonly sizes: number[]
  private readonly sources: number[]
  private readonly minLod: number
  private readonly radius: number

  constructor(sizes: number[], sources: number[], minLod: number, radius: number) {
    super()
    this.sizes = sizes
    this.sources = sources
    this.minLod = minLod
    this.radius = radius
  }

  override update(camera: THREE.Camera) {
    const levels = this.levels
    if (levels.length < 2) return
    lodCam.setFromMatrixPosition(camera.matrixWorld)
    lodObj.setFromMatrixPosition(this.matrixWorld)
    const distance = Math.max(0.01, lodCam.distanceTo(lodObj))
    const p = camera.projectionMatrix.elements
    const screen = Math.max(Math.abs(p[0]), Math.abs(p[5])) * this.radius * this.matrixWorld.getMaxScaleOnAxis() / distance
    let want = this.minLod
    for (let i = this.sizes.length - 1; i >= 0; i--) {
      if (this.sizes[i] > screen) { want = Math.max(i, this.minLod); break }
    }
    let pick = levels.length - 1
    for (let i = 0; i < levels.length; i++) if (this.sources[i] >= want) { pick = i; break }
    for (let i = 0; i < levels.length; i++) levels[i].object.visible = i === pick
    ;(this as unknown as { _currentLevel: number })._currentLevel = pick
  }
}
/** Hide an object once its bounding radius is below this fraction of its distance (~0.5% of the view). */
const MIN_SCREEN_RATIO = 0.006

function maxAbsScale(s: [number, number, number]) {
  return Math.max(Math.abs(s[0]), Math.abs(s[1]), Math.abs(s[2]), 1e-3)
}

/** Grids that hold lighting probes / masks, never drawable geometry. */
const NON_GEOMETRY_GRID = /^(ProbeGI|ProjectionMask)/i
/** HLOD proxy meshes can also sit inside ordinary (non-HLOD) cells; detect them by name. */
const HLOD_PROXY = /_HLOD\d|HLODLayer|_PC_StaticMesh$/i
/** Fallback when the map's grid table did not give a loading range (MainGrid in SP_OW_Main is 240 m). */
const DEFAULT_LOADING_RANGE = 240

/** Distance on the ground plane (XZ) from a point to the cell's grid square; 0 when the point is inside it. */
export function cellDistanceXZ(cell: WorldStreamingCellInfo, p: THREE.Vector3): number {
  const dx = Math.max(0, Math.abs(p.x - cell.center[0]) - cell.extent[0])
  const dz = Math.max(0, Math.abs(p.z - cell.center[2]) - cell.extent[2])
  return Math.hypot(dx, dz)
}

/** Debug switch for checking what the loading rules leave out: `window.deducerLoadEverything = true` before a map opens. */
const loadEverything = () => (window as unknown as { deducerLoadEverything?: boolean }).deducerLoadEverything === true

type PlacedSublevel = WorldOverview['streamingLevels'][number] & { boundsMin?: number[] | null; boundsMax?: number[] | null }

/**
 * Ground distance from a point to a level instance's content. A cached overview may have no bounds: then the instance's
 * position stands for it, and one at the world origin (its content is elsewhere) counts as near.
 */
function sublevelDistanceXZ(sub: PlacedSublevel, p: THREE.Vector3): number {
  if (sub.sourceKind !== 'LevelInstance') return 0
  let { boundsMin: min, boundsMax: max } = sub
  if (!min || !max) {
    if (Math.hypot(sub.position[0], sub.position[2]) < 20) return 0
    min = max = sub.position
  }
  return Math.hypot(Math.max(0, min[0] - p.x, p.x - max[0]), Math.max(0, min[2] - p.z, p.z - max[2]))
}

/** Width of a distance ring. Inside one ring the biggest cells go first, so ground and roads beat props. */
const PRIORITY_RING_METERS = 40
/** Content toggled by quest state (on/off per save game): stream it after everything that is always visible. */
const CONDITIONAL_GRID = /^AndLogicOperator$/i

/**
 * Order in which cells inside the loading range are streamed: lower first.
 * Near rings first (what is around the player), and within a ring the largest cells first: in World
 * Partition the big grid levels hold the actors too large for small cells (ground shapes, roads, building
 * shells), which is what makes the scene read as a city; the 16 m cells are props laid on top of them.
 */
export function cellStreamPriority(cell: WorldStreamingCellInfo, dist: number): number {
  const ring = Math.floor(dist / PRIORITY_RING_METERS)
  const sizeRank = Math.log2(Math.max(1, cell.extent[0])) // 16 m → 4 … 16384 m → 14
  const conditional = CONDITIONAL_GRID.test(cell.gridName) ? 1e6 : 0
  return conditional + ring * 100 - sizeRank
}

const HLOD_LEVEL = /^HLOD(\d+)/i
const hlodInnerCache = new WeakMap<WorldStreamingCellInfo[], Map<number, number>>()

/** Loading range of each HLOD level's grid, read from the cells (HLOD0 → 400 m, HLOD1 → 600 m in SP_OW_Main). */
function hlodLevelRanges(cells: WorldStreamingCellInfo[]): Map<number, number> {
  let m = hlodInnerCache.get(cells)
  if (!m) {
    m = new Map()
    for (const c of cells) {
      const lvl = HLOD_LEVEL.exec(c.gridName)
      if (lvl && c.loadingRange && !m.has(+lvl[1])) m.set(+lvl[1], c.loadingRange)
    }
    hlodInnerCache.set(cells, m)
  }
  return m
}

/**
 * Unreal's World Partition rule: a cell streams in when the source is within its grid's loading range
 * of the cell's grid square. Selecting by nearest cell *centre* instead (the old behaviour) only ever
 * picked the tiny 16–32 m cells and skipped the larger cells that hold ground, roads and buildings.
 *
 * HLOD levels nest like the game: HLOD0 fills the ring between the detail range and its own range,
 * HLOD1 the ring beyond HLOD0, and so on — so proxies never draw on top of the real meshes they replace.
 */
const cellBoxScratch = new THREE.Box3()

/** True when a streaming cell's world AABB (expanded by adaptive or explicit `padMeters`) intersects any camera frustum. */
function cellIntersectsFrustums(
  cell: WorldStreamingCellInfo,
  source: THREE.Vector3,
  frustums: THREE.Frustum[],
  padMeters?: number,
): boolean {
  const hasBounds = [...cell.boundsMin, ...cell.boundsMax].every(Number.isFinite)
  if (hasBounds) {
    cellBoxScratch.min.set(cell.boundsMin[0], cell.boundsMin[1], cell.boundsMin[2])
    cellBoxScratch.max.set(cell.boundsMax[0], cell.boundsMax[1], cell.boundsMax[2])
  } else {
    cellBoxScratch.min.set(cell.center[0] - cell.extent[0], cell.center[1] - cell.extent[1], cell.center[2] - cell.extent[2])
    cellBoxScratch.max.set(cell.center[0] + cell.extent[0], cell.center[1] + cell.extent[1], cell.center[2] + cell.extent[2])
  }
  if (cellBoxScratch.max.y - cellBoxScratch.min.y < 1) {
    cellBoxScratch.min.y = Math.min(cellBoxScratch.min.y, source.y - 200)
    cellBoxScratch.max.y = Math.max(cellBoxScratch.max.y, source.y + 200)
  }
  const pad = padMeters ?? Math.min(8, Math.max(2, Math.max(cell.extent[0], cell.extent[2]) * 0.25))
  cellBoxScratch.expandByScalar(pad)
  return frustums.some((f) => f.intersectsBox(cellBoxScratch))
}

/**
 * World Partition data layers: an object (cell, level instance, actor) named in the layers it belongs to is drawn when it
 * names none, none that the map lists, or at least one that is on (`layerOn`: lower-case short name to on/off).
 */
export function dataLayersOn(names: readonly string[] | null | undefined, layerOn: ReadonlyMap<string, boolean>): boolean {
  if (!names || names.length === 0 || layerOn.size === 0) return true
  let known = false
  for (const n of names) {
    const on = layerOn.get(n.toLowerCase())
    if (on === undefined) continue
    if (on) return true
    known = true
  }
  return !known
}

/** Layers of a map by lower-case short name, from the overview: on when their initial state is Activated (see `WorldDataLayerInfo.active`). */
export function dataLayerStates(ov: WorldOverview | null): Map<string, boolean> {
  const m = new Map<string, boolean>()
  for (const l of ov?.dataLayers ?? []) {
    m.set(l.name.toLowerCase(), l.active)
    if (l.instanceName) m.set(l.instanceName.toLowerCase(), l.active)
  }
  return m
}

export function selectStreamingCells(
  cells: WorldStreamingCellInfo[],
  source: THREE.Vector3,
  opts: {
    hlod: boolean
    rangeScale?: number
    skip?: Set<string>
    detailRange?: number
    frustums?: THREE.Frustum[]
    nearRadius?: number
    frustumPad?: number
  },
): WorldStreamingCellInfo[] {
  const scale = opts.rangeScale ?? 1
  const detailRange = (opts.detailRange ?? DEFAULT_LOADING_RANGE) * scale
  const hlodRanges = opts.hlod ? hlodLevelRanges(cells) : null
  const nearRadius = opts.nearRadius ?? 6
  const frustums = !opts.hlod && opts.frustums && opts.frustums.length > 0 ? opts.frustums : null
  const picked: { cell: WorldStreamingCellInfo; dist: number }[] = []
  for (const c of cells) {
    if (c.isHlod !== opts.hlod || c.state !== 'readable' || !c.packagePath) continue
    if (opts.skip?.has(c.packagePath) || NON_GEOMETRY_GRID.test(c.gridName)) continue
    // A cell whose data layers all start off (Dawn, Night and Rain actors while the game is at noon, dry) is not loaded.
    if (c.dataLayerActive === false && !loadEverything()) continue
    if (![...c.center, c.extent[0], c.extent[2]].every(Number.isFinite)) continue
    const dist = cellDistanceXZ(c, source)
    const range = (c.loadingRange && c.loadingRange > 0 ? c.loadingRange : DEFAULT_LOADING_RANGE) * scale
    if (dist > range) continue
    if (hlodRanges && dist < hlodInnerRange(c, hlodRanges, detailRange, scale)) continue
    if (frustums && dist > nearRadius && !cellIntersectsFrustums(c, source, frustums, opts.frustumPad)) continue
    picked.push({ cell: c, dist })
  }
  picked.sort((a, b) => cellStreamPriority(a.cell, a.dist) - cellStreamPriority(b.cell, b.dist))
  return picked.map((p) => p.cell)
}

/** Inner edge of an HLOD cell's ring: the range of the level below it (detail range for HLOD0). */
function hlodInnerRange(c: WorldStreamingCellInfo, ranges: Map<number, number>, detailRange: number, scale: number): number {
  const lvl = HLOD_LEVEL.exec(c.gridName)
  const below = lvl ? ranges.get(+lvl[1] - 1) : undefined
  return below != null ? below * scale : detailRange
}

/** True when an HLOD cell should be drawn for this source (inside its ring). */
export function hlodCellActive(cells: WorldStreamingCellInfo[], c: WorldStreamingCellInfo, source: THREE.Vector3, rangeScale = 1): boolean {
  const dist = cellDistanceXZ(c, source)
  const range = (c.loadingRange && c.loadingRange > 0 ? c.loadingRange : DEFAULT_LOADING_RANGE) * rangeScale
  return dist <= range && dist >= hlodInnerRange(c, hlodLevelRanges(cells), DEFAULT_LOADING_RANGE * rangeScale, rangeScale)
}

/** `…/Dun_Airship_Assets01.umap` or `/Game/…/Dun_Airship_Assets01` → `dun_airship_assets01`. */
export function levelKey(path: string): string {
  return (path.split(/[\/]/).pop() ?? '').replace(/\.(umap|uasset)$/i, '').split('.')[0].toLowerCase()
}

export class WorldSceneStreamer {
  readonly root = new THREE.Group()
  readonly layers: Record<WorldLayerKey, THREE.Group> = {
    terrain: new THREE.Group(),
    buildings: new THREE.Group(),
    props: new THREE.Group(),
    vegetation: new THREE.Group(),
    other: new THREE.Group(),
  }
  readonly missingGroup = new THREE.Group()
  readonly hlodGroup = new THREE.Group()

  readonly nodeObjects = new Map<string, THREE.Object3D>()
  readonly nodeRecords = new Map<string, StreamedNodeRecord>()
  /** Levels streamed so far, by lower-case package name (e.g. dun_airship_assets01). */
  readonly loadedLevels = new Set<string>()
  /** Level actors a sequence possesses (`level|actor`, lower case): the sequence draws them, so the map copy is hidden. */
  private ownedActors = new Set<string>()
  private readonly ownedHidden = new Set<THREE.Object3D>()

  setOwnedActors(keys: Set<string>) {
    this.ownedActors = keys
    for (const o of this.ownedHidden) { o.userData.userHidden = false; o.visible = o.userData.levelOff !== true }
    this.ownedHidden.clear()
    this.byActor.clear()
    this.byLevel.clear()
    for (const rec of this.nodeRecords.values()) this.applyOwned(rec)
  }

  /** Map records by `level|actor`, for actors a sequence possesses but does not draw (blueprints such as lamps). */
  private readonly byActor = new Map<string, StreamedNodeRecord[]>()
  private readonly drivenHidden = new Set<THREE.Object3D>()
  /** The `level|actor` keys the last `driveActorVisibility` hid: a record streamed in afterwards follows them (Q19). */
  private drivenKeys = new Set<string>()

  /**
   * Shows or hides the map's own copy of possessed actors the sequence does not draw, as the sequence's
   * visibility says at the current time (`level|actor` → shown). Actors not listed go back to the map's state.
   */
  /**
   * Per frame: hides level actors a shot hides (`shown` false) and those a shot is drawing its own copy of
   * (`possessed`). Everything else is back where the level placed it, as Unreal restores possessed actors.
   */
  driveActorVisibility(shown: ReadonlyMap<string, boolean>, possessed: ReadonlySet<string> = new Set()) {
    for (const o of this.drivenHidden) if (!this.ownedHidden.has(o)) { o.userData.userHidden = false; o.visible = o.userData.levelOff !== true }
    this.drivenHidden.clear()
    const hide = [...possessed]
    for (const [key, visible] of shown) if (!visible) hide.push(key)
    this.drivenKeys = new Set(hide)
    for (const key of hide) {
      for (const rec of this.byActor.get(key) ?? []) {
        if (this.ownedHidden.has(rec.object)) continue
        rec.object.userData.userHidden = true
        rec.object.visible = false
        this.drivenHidden.add(rec.object)
      }
    }
  }

  /** Levels the story has unloaded at the current time (see `setLevelShown`). */
  private readonly levelsOff = new Set<string>()
  get hiddenLevels(): ReadonlySet<string> { return this.levelsOff }
  get mapOverview(): WorldOverview | null { return this.overview }
  get isLoading(): boolean { return this.loading || this.requiring > 0 }
  private readonly byLevel = new Map<string, StreamedNodeRecord[]>()

  /**
   * Loads and unloads sublevels the way the game's story graph does at the current time (`levelKey` → shown).
   * Levels not listed keep their state. Records streamed later follow the state they arrive in.
   */
  setLevelShown(state: ReadonlyMap<string, boolean>) {
    for (const [level, shown] of state) {
      if (shown !== this.levelsOff.has(level)) continue
      if (shown) this.levelsOff.delete(level)
      else this.levelsOff.add(level)
      for (const rec of this.byLevel.get(level) ?? []) this.applyLevel(rec, !shown)
    }
  }

  private applyLevel(rec: StreamedNodeRecord, off: boolean) {
    rec.object.userData.levelOff = off
    rec.object.visible = !off && rec.object.userData.userHidden !== true
  }

  private applyOwned(rec: StreamedNodeRecord) {
    const level = levelKey(rec.sourceMapPath)
    const inLevel = this.byLevel.get(level)
    if (inLevel) inLevel.push(rec)
    else this.byLevel.set(level, [rec])
    if (this.levelsOff.has(level)) this.applyLevel(rec, true)
    const key = `${level}|${rec.node.actorName.toLowerCase()}`
    const list = this.byActor.get(key)
    if (list) list.push(rec)
    else this.byActor.set(key, [rec])
    // The map streams in while the sequence stands still: a lamp that arrives after the last evaluation was drawn until
    // the next time change, though the shot hides it.
    if (this.drivenKeys.has(key) && !this.ownedHidden.has(rec.object)) {
      rec.object.userData.userHidden = true
      rec.object.visible = false
      this.drivenHidden.add(rec.object)
    }
    if (!this.ownedActors.size || !this.ownedActors.has(key)) return
    rec.object.userData.userHidden = true
    rec.object.visible = false
    this.ownedHidden.add(rec.object)
  }
  readonly cellGroups = new Map<string, THREE.Group>()

  private readonly textures: TextureStore
  private readonly meshCache = new Map<string, Promise<ParsedWorldMesh | null>>()
  private readonly overrideMatCache = new Map<string, Promise<THREE.Material>>()
  private readonly overrideInfoCache = new Map<string, MaterialInfo>()
  private readonly extraMaterials: THREE.Material[] = []
  /** Foliage LUT material copies per species (see `foliageSpeciesVariant`); `speciesApplied` counts nodes that got one. */
  private readonly speciesMaterials = new Map<string, THREE.Material>()
  speciesApplied = 0
  private readonly fallbackBoxGeom = new THREE.BoxGeometry(0.8, 0.8, 0.8)
  private readonly missingLineMat = new THREE.LineBasicMaterial({ color: 0xf59e0b, transparent: true, opacity: 0.45 })

  private disposed = false
  private activeAbort: AbortController | null = null
  private overview: WorldOverview | null = null
  /** Data layers of the map by lower-case short name: on or off at the start. Empty for a map without data layers. */
  private layerOn: ReadonlyMap<string, boolean> = new Map()
  private streamedCellPaths = new Set<string>()
  private streamedSublevels = 0
  /** What the first pass will load (sublevels kept, cells picked): the progress counts against these, not the whole world. */
  private plannedSublevels = 0
  private plannedCells = 0
  private actorSet = new Set<string>()
  private loadedNodeCount = 0
  private renderableCount = 0
  private instancedCount = 0
  private missingMeshCount = 0
  private warnings: string[] = []
  private loading = false
  private streamingCellsBusy = false
  private rangeScale = 1
  private includeHlod = false
  private onStats: (stats: WorldStreamStats) => void

  constructor(textures: TextureStore, onStats: (stats: WorldStreamStats) => void) {
    this.textures = textures
    this.onStats = onStats
    for (const k of Object.keys(this.layers) as WorldLayerKey[]) {
      this.layers[k].name = `layer:${k}`
      this.root.add(this.layers[k])
    }
    this.hlodGroup.name = 'layer:hlod'
    this.missingGroup.name = 'layer:missing'
    this.root.add(this.hlodGroup, this.missingGroup)
  }

  getStats(): WorldStreamStats {
    const totalCells = this.overview?.cells.filter((c) => !c.isHlod && c.state === 'readable').length ?? 0
    const totalSub = this.overview?.streamingLevels.filter((s) => s.state === 'readable').length ?? 0
    const plannedSub = this.plannedSublevels || totalSub
    const plannedCells = this.plannedCells || (this.overview?.cells.length ? 0 : totalCells)
    const denom = Math.max(1, plannedCells + plannedSub + 1)
    const done = (this.overview ? 1 : 0) + Math.min(plannedCells, this.streamedCellPaths.size) + Math.min(plannedSub, this.streamedSublevels)
    return {
      overview: this.overview,
      totalActors: Math.max(this.actorSet.size, this.overview?.persistentActorCount ?? 0),
      totalCells: this.overview?.cells.length ?? 0,
      streamedCells: this.streamedCellPaths.size,
      totalSublevels: this.overview?.streamingLevels.length ?? 0,
      streamedSublevels: this.streamedSublevels,
      loadedNodes: this.loadedNodeCount,
      renderables: this.renderableCount,
      instancedCount: this.instancedCount,
      missingMeshCount: this.missingMeshCount,
      loading: this.isLoading,
      progress: Math.min(1, done / denom),
      warnings: this.warnings.slice(0, 12),
    }
  }

  private emitStats() {
    if (!this.disposed) this.onStats(this.getStats())
  }

  setLayerVisible(layer: WorldLayerKey, visible: boolean) {
    this.layers[layer].visible = visible
  }

  setMissingVisible(visible: boolean) {
    this.missingGroup.visible = visible
  }

  setHlodVisible(visible: boolean) {
    this.hlodGroup.visible = visible
  }

  setWireframe(wireframe: boolean) {
    this.root.traverse((obj) => {
      if ((obj as THREE.Mesh).isMesh) {
        const mat = (obj as THREE.Mesh).material
        if (Array.isArray(mat)) mat.forEach((m) => { if ('wireframe' in m) (m as THREE.MeshStandardMaterial).wireframe = wireframe })
        else if (mat && 'wireframe' in mat) (mat as THREE.MeshStandardMaterial).wireframe = wireframe
      }
    })
  }

  private readonly cullFrustum = new THREE.Frustum()
  private readonly cullInvMatrix = new THREE.Matrix4()
  private readonly cullProjScreen = new THREE.Matrix4()
  private readonly cullSphere = new THREE.Sphere()
  private readonly cullPoint = new THREE.Vector3()
  private readonly streamCamScratch = new THREE.PerspectiveCamera()
  private readonly occlusion = new OcclusionCuller()
  private readonly occluderScratch: OccluderEntry[] = []
  occlusionEnabled = true
  lastCellSelection: { inRange: number; inFrustum: number; picked: number; frustumCount: number } | null = null

  /**
   * Full multi-stage scene culling:
   * 1) Distance & screen-size culling (with hysteresis),
   * 2) Camera-frustum culling (preserving near shadow casters when shadows are enabled),
   * 3) Software Hi-Z occlusion culling (using large opaque single-sided occluders),
   * 4) Per-instance culling & dynamic LOD for InstancedMesh foliage/props,
   * 5) Shadow-caster distance & size culling.
   */
  updateCulling(
    cameraPos: THREE.Vector3,
    maxDistanceMeters = 1400,
    minScreenRatio = MIN_SCREEN_RATIO,
    camera?: THREE.Camera,
    shadowsEnabled = false,
  ) {
    const t0 = performance.now()
    const proj = camera && (camera as THREE.PerspectiveCamera).isPerspectiveCamera ? camera.projectionMatrix.elements : null
    const zoom = proj ? Math.max(1, Math.max(Math.abs(proj[0]), Math.abs(proj[5])) / 2.747) : 1
    const projScreenScale = proj ? Math.max(Math.abs(proj[0]), Math.abs(proj[5])) : 0

    if (camera) {
      camera.updateMatrixWorld(true)
      this.cullInvMatrix.copy(camera.matrixWorld).invert()
      this.cullProjScreen.multiplyMatrices(camera.projectionMatrix, this.cullInvMatrix)
      this.cullFrustum.setFromProjectionMatrix(this.cullProjScreen)

      if (this.occlusionEnabled) {
        this.occluderScratch.length = 0
        for (const [, rec] of this.nodeRecords) {
          if (rec.occluder && !rec.isHlod && rec.object.userData.userHidden !== true && rec.object.userData.levelOff !== true
            && !(rec.object.userData.streamedOut === true && this.hlodGroup.visible)) {
            this.occluderScratch.push(rec.occluder)
          }
        }
        this.occlusion.build(camera, cameraPos, this.cullFrustum, this.occluderScratch)
      }
    }

    let shown = 0, hidden = 0, frustumCulled = 0, occlusionCulled = 0, distanceCulled = 0
    let instancesShown = 0, instancesCulled = 0, shadowCastersActive = 0, shadowCastersCulled = 0

    for (const [, rec] of this.nodeRecords) {
      if (rec.isHlod) continue
      if (rec.object.userData.userHidden === true || rec.object.userData.levelOff === true
        || (rec.object.userData.streamedOut === true && this.hlodGroup.visible)) {
        rec.object.visible = false
        hidden++
        continue
      }

      const sp = rec.sphere
      let visible: boolean
      // Hysteresis: a record that is shown stays up to 10% past the limits, one that is hidden returns 10% inside them.
      const slack = rec.culled ? 0.9 : 1.1
      let d = 0
      if (sp) {
        d = Math.max(0, sp.center.distanceTo(cameraPos) - sp.radius)
        visible = rec.layer === 'terrain' ? d <= maxDistanceMeters * 2 * slack : d <= maxDistanceMeters * slack && sp.radius * zoom * slack >= d * minScreenRatio
      } else {
        const p = rec.node.position
        d = Math.hypot(p[0] - cameraPos.x, p[1] - cameraPos.y, p[2] - cameraPos.z)
        visible = d <= maxDistanceMeters * slack
      }
      if (!visible) distanceCulled++

      let keptForShadow = false
      if (visible && camera && d > 8) {
        if (sp) {
          this.cullSphere.set(sp.center, sp.radius * 1.15 + 4)
        } else {
          const p = rec.node.position
          this.cullSphere.set(this.cullPoint.set(p[0], p[1], p[2]), 6)
        }
        if (!this.cullFrustum.intersectsSphere(this.cullSphere)) {
          if (shadowsEnabled && d <= 25 && (sp?.radius ?? 0) >= 1.5 && rec.object.userData.baseCastShadow === true) {
            keptForShadow = true
          } else {
            visible = false
            frustumCulled++
          }
        }
      }

      if (visible && !keptForShadow && camera && this.occlusionEnabled && !rec.instanceData && rec.layer !== 'terrain' && sp && d > 12) {
        if (this.occlusion.isSphereOccluded(sp.center, sp.radius, cameraPos)) {
          visible = false
          occlusionCulled++
        }
      }

      if (visible && rec.instanceData) {
        const data = rec.instanceData
        const inst = rec.object as THREE.InstancedMesh
        const total = data.total
        const outMat = inst.instanceMatrix.array as Float32Array
        const srcMat = data.matrices
        const centers = data.centers
        const radii = data.radii
        let visCount = 0
        let hash = 2166136261
        let minInstDist = Infinity
        const maxDist = rec.layer === 'terrain' ? maxDistanceMeters * 2 * slack : maxDistanceMeters * slack

        for (let i = 0; i < total; i++) {
          const cx = centers[i * 3], cy = centers[i * 3 + 1], cz = centers[i * 3 + 2]
          const r = radii[i]
          const instD = Math.max(0, Math.hypot(cx - cameraPos.x, cy - cameraPos.y, cz - cameraPos.z) - r)
          if (instD > maxDist) continue
          if (rec.layer !== 'terrain' && r * zoom * slack < instD * minScreenRatio) continue
          if (camera && instD > 8) {
            this.cullPoint.set(cx, cy, cz)
            this.cullSphere.set(this.cullPoint, r * 1.15 + 3)
            if (!this.cullFrustum.intersectsSphere(this.cullSphere)) continue
            if (this.occlusionEnabled && rec.layer !== 'terrain' && instD > 12) {
              if (this.occlusion.isSphereOccluded(this.cullPoint, r, cameraPos)) continue
            }
          }
          if (instD < minInstDist) minInstDist = instD
          hash = Math.imul(hash ^ (i + 1), 16777619)
          if (visCount !== data.lastCount || hash !== data.lastHash) {
            outMat.set(srcMat.subarray(i * 16, i * 16 + 16), visCount * 16)
          } else {
            // Still copy if any earlier element shifted; simpler and cheap to copy when visCount < total or hash differs.
            outMat.set(srcMat.subarray(i * 16, i * 16 + 16), visCount * 16)
          }
          visCount++
        }

        if (visCount === 0) {
          visible = false
          instancesCulled += total
        } else {
          instancesShown += visCount
          instancesCulled += total - visCount
          if (visCount !== data.lastCount || hash !== data.lastHash) {
            inst.count = visCount
            inst.instanceMatrix.needsUpdate = true
            data.lastCount = visCount
            data.lastHash = hash
          }
          if (data.geometries.length > 1) {
            let pick = data.geometries.length - 1
            if (data.screenSize && projScreenScale > 0) {
              const screen = projScreenScale * data.baseRadius / Math.max(0.01, minInstDist)
              let want = data.minLod
              for (let i = data.screenSize.length - 1; i >= 0; i--) {
                if (data.screenSize[i] > screen) { want = Math.max(i, data.minLod); break }
              }
              for (let i = 0; i < data.geometries.length; i++) if (data.lodSources[i] >= want) { pick = i; break }
            } else {
              pick = 0
              for (let i = 1; i < data.geometries.length; i++) {
                if (minInstDist >= data.baseRadius * LOD_DISTANCE_FACTORS[i]) pick = i
              }
            }
            if (pick !== data.lastLod) {
              inst.geometry = data.geometries[pick]
              data.lastLod = pick
            }
          }
        }
      }

      if (visible) {
        const allowShadow = shadowsEnabled && d <= 55 && !((sp?.radius ?? 1) < 0.35 && d > 18)
        const applyShadowCull = (o: THREE.Object3D) => {
          const m = o as THREE.Mesh
          if (!m.isMesh) return
          if (m.userData.baseCastShadow === undefined && m.userData.shadowed) m.userData.baseCastShadow = m.castShadow
          if (m.userData.baseCastShadow === true) {
            m.castShadow = allowShadow
            if (allowShadow) shadowCastersActive++
            else shadowCastersCulled++
          }
        }
        if ((rec.object as THREE.Mesh).isMesh) {
          applyShadowCull(rec.object)
        } else {
          rec.object.traverse(applyShadowCull)
        }
      }

      rec.culled = !visible
      rec.object.visible = visible
      if (visible) shown++
      else hidden++
    }

    return {
      shown,
      hidden,
      frustumCulled,
      occlusionCulled,
      distanceCulled,
      instancesShown,
      instancesCulled,
      shadowCastersActive,
      shadowCastersCulled,
      occludersDrawn: camera && this.occlusionEnabled ? this.occlusion.occludersDrawn : 0,
      occluderTris: camera && this.occlusionEnabled ? this.occlusion.occluderTris : 0,
      cullMs: +(performance.now() - t0).toFixed(2),
    }
  }

  /**
   * What the scene shows at a point of the screen (x, y in -1..1): every streamed object the ray crosses, nearest
   * first, with where it came from. For inspecting a map, not for gameplay.
   */
  probe(x: number, y: number, camera: THREE.Camera, max = 6, root: THREE.Object3D = this.root) {
    const ray = new THREE.Raycaster()
    ray.setFromCamera(new THREE.Vector2(x, y), camera)
    const byObject = new Map<THREE.Object3D, StreamedNodeRecord>()
    for (const rec of this.nodeRecords.values()) byObject.set(rec.object, rec)
    const shown = (o: THREE.Object3D | null): boolean => { for (; o; o = o.parent) if (!o.visible) return false; return true }
    const hits = ray.intersectObject(root, true).filter((h) => !(h.object as THREE.Line).isLine && shown(h.object))
    const out: { distance: number; component: string; mesh: string; map: string; layer: string; material: string; blend: string; instance?: number; obj: string }[] = []
    for (const h of hits) {
      let rec: StreamedNodeRecord | undefined
      for (let o: THREE.Object3D | null = h.object; o && !rec; o = o.parent) rec = byObject.get(o)
      const mats = ([] as THREE.Material[]).concat((h.object as THREE.Mesh).material ?? [])
      const group = (h.object as THREE.Mesh).geometry?.groups?.find((g) => h.faceIndex != null && h.faceIndex * 3 >= g.start && h.faceIndex * 3 < g.start + g.count)
      const mat = mats[group?.materialIndex ?? 0] ?? mats[0]
      out.push({
        distance: +h.distance.toFixed(2),
        component: rec?.node.componentName ?? h.object.name,
        mesh: (rec?.meshRef?.objectPath ?? '').split('/').pop() ?? '',
        map: (rec?.sourceMapPath ?? '').split('/').pop() ?? '',
        layer: rec?.layer ?? '',
        material: mat?.name ?? '',
        blend: mat ? `${mat.transparent ? 'translucent' : 'opaque'} a=${mat.opacity} test=${mat.alphaTest} map=${!!(mat as THREE.MeshStandardMaterial).map} alphaMap=${!!(mat as THREE.MeshStandardMaterial).alphaMap} ${JSON.stringify(mat.userData)}`.slice(0, 300) : '',
        instance: h.instanceId,
        obj: `${h.object.type}#${h.object.id} v=${(h.object as THREE.Mesh).geometry?.attributes?.position?.count} g=${(h.object as THREE.Mesh).geometry?.groups?.length} parent=${h.object.parent?.name}#${h.object.parent?.id}`,
      })
      if (out.length >= max) break
    }
    return out
  }

  /** Debug: every shown surface straight above and below a world point (x, z), from `top` down. */
  probeDown(x: number, z: number, top: number) {
    const ray = new THREE.Raycaster(new THREE.Vector3(x, top, z), new THREE.Vector3(0, -1, 0))
    const byObject = new Map<THREE.Object3D, StreamedNodeRecord>()
    for (const rec of this.nodeRecords.values()) byObject.set(rec.object, rec)
    const shown = (o: THREE.Object3D | null): boolean => { for (; o; o = o.parent) if (!o.visible) return false; return true }
    return ray.intersectObject(this.root, true).filter((h) => !(h.object as THREE.Line).isLine && shown(h.object)).slice(0, 8).map((h) => {
      let rec: StreamedNodeRecord | undefined
      for (let o: THREE.Object3D | null = h.object; o && !rec; o = o.parent) rec = byObject.get(o)
      const mats = ([] as THREE.Material[]).concat((h.object as THREE.Mesh).material ?? [])
      const group = (h.object as THREE.Mesh).geometry?.groups?.find((g) => h.faceIndex != null && h.faceIndex * 3 >= g.start && h.faceIndex * 3 < g.start + g.count)
      return { y: h.point.y, desc: `${(rec?.sourceMapPath ?? '').split('/').pop()} ${(rec?.meshRef?.objectPath ?? h.object.name).split('/').pop()} [${(mats[group?.materialIndex ?? 0] ?? mats[0])?.name}] hlod=${rec?.isHlod}` }
    })
  }

  async loadMap(
    mapPath: string,
    opts?: {
      stageCenter?: [number, number, number] | null
      recommendedCells?: string[] | null
      maxInitialDetailCells?: number
      maxSublevels?: number
      includeHlod?: boolean
      /** Multiplies every grid's loading range (1 = what the game uses). */
      rangeScale?: number
      cameraFrustums?: THREE.Frustum[]
      /** `levelKey`s of sublevels not to load (another world's places). `requireLevels` loads one after all. */
      skipSublevels?: Promise<ReadonlySet<string>>
      /** Where the whole map stands, for a level instance the cutscene plays at its place in the world. */
      placement?: THREE.Matrix4
    },
  ) {
    this.resetScene()
    this.skipSublevels = opts?.skipSublevels ?? null
    this.base = opts?.placement?.clone() ?? new THREE.Matrix4()
    const ac = new AbortController()
    this.activeAbort = ac
    this.loading = true
    // Until the cells are picked, expect the cutscene's own cells (so the percentage does not jump back).
    this.plannedCells = opts?.recommendedCells?.length ?? 0
    this.emitStats()

    try {
      const ov = await get<WorldOverview>('world/overview', { path: mapPath }, ac.signal)
      if (ac.signal.aborted || this.disposed) return
      this.overview = ov
      this.layerOn = dataLayerStates(ov)
      // Pick the cells now, so the progress counts against the final number from the start (it used to expect the
      // cutscene's 16, then 160 after the sublevels: 49 % fell to 23 %).
      const focus = ov.cells.length > 0
        ? (opts?.stageCenter ? new THREE.Vector3(opts.stageCenter[0], opts.stageCenter[1], opts.stageCenter[2]) : this.pickInitialFocus(ov))
        : null
      this.rangeScale = opts?.rangeScale ?? 1
      this.includeHlod = !!opts?.includeHlod
      const recSet = new Set((opts?.recommendedCells ?? []).map((x) => x.toLowerCase()))
      const seen = new Set<string>()
      let detailCells: WorldStreamingCellInfo[] = []
      if (focus) {
        const allInRange = selectStreamingCells(ov.cells, focus, { hlod: false, rangeScale: this.rangeScale })
        const frustumFiltered = opts?.cameraFrustums?.length
          ? selectStreamingCells(ov.cells, focus, { hlod: false, rangeScale: this.rangeScale, frustums: opts.cameraFrustums })
          : allInRange
        detailCells = [
          ...ov.cells.filter((c) => !c.isHlod && c.state === 'readable' && c.packagePath && recSet.has(c.packagePath.toLowerCase())),
          ...frustumFiltered,
        ]
          .filter((c) => !seen.has(c.packagePath!) && !!seen.add(c.packagePath!))
          .slice(0, opts?.maxInitialDetailCells ?? 800)
        this.lastCellSelection = {
          inRange: allInRange.length,
          inFrustum: frustumFiltered.length,
          picked: detailCells.length,
          frustumCount: opts?.cameraFrustums?.length ?? 0,
        }
      } else {
        this.lastCellSelection = null
      }
      this.plannedCells = detailCells.length
      this.emitStats()

      // 1. Stream all pages of the root map
      try { await this.streamAllPages(mapPath, this.base.clone(), false, ac.signal) }
      catch (error) {
        // The root map failing must not leave the cells and sublevels unloaded.
        if (!ac.signal.aborted && !this.disposed && this.warnings.length < 200) this.warnings.push(`Root map failed: ${error instanceof Error ? error.message : String(error)}`)
      }
      if (ac.signal.aborted || this.disposed) return

      // Sublevels (a dungeon's environment levels, level instances) come before the cells: for maps like the factory
      // dungeons they are the scene, and they used to load last, one at a time, after every cell.
      await this.streamSublevels(ov, ac, focus, opts?.maxSublevels)
      if (ac.signal.aborted || this.disposed) return

      // 2. Stream nearby World Partition _Generated_ cells first so Open World cities appear promptly
      if (focus) {
        await this.streamCellBatch(detailCells, false, ac.signal)

        if (opts?.includeHlod) {
          const hlodCells = selectStreamingCells(ov.cells, focus, { hlod: true, rangeScale: this.rangeScale }).slice(0, 200)
          await this.streamCellBatch(hlodCells, true, ac.signal)
        }
      }

    } finally {
      if (!ac.signal.aborted) {
        this.loading = false
        this.emitStats()
      }
    }
  }

  /**
   * Streams the map's StreamingLevels and LevelInstances at their transforms, three at a time. A level whose name starts
   * with the map's own name goes first; the others follow instead of being dropped (the factory dungeon's environment
   * levels do not share its name). A level that fails is reported in the warnings.
   */
  private skipSublevels: Promise<ReadonlySet<string>> | null = null
  private base = new THREE.Matrix4()
  /** Sublevels left out by `skipSublevels`, and keys asked for before the skip set was known. */
  private skippedSubs: WorldOverview['streamingLevels'] = []
  private requiredLevels = new Set<string>()
  private requiring = 0
  /** An open world's level instances beyond the loading range; `streamAround` loads them as the view gets near. */
  private farSubs: WorldOverview['streamingLevels'] = []

  /** Level instances load within the main grid's range, like the cells around them. */
  private sublevelRange() {
    const main = this.overview?.grids.find((g) => /^MainGrid$/i.test(g.name))?.loadingRangeMeters
    return (main && main > 0 ? main : DEFAULT_LOADING_RANGE) * this.rangeScale
  }

  /** Loads any skipped sublevel among these `levelKey`s (the cutscene turned out to use it). */
  async requireLevels(keys: Iterable<string>) {
    for (const key of keys) this.requiredLevels.add(key)
    const required = (s: { packagePath?: string | null }) => this.requiredLevels.has(levelKey(s.packagePath!))
    const wanted = [...this.skippedSubs.filter(required), ...this.farSubs.filter(required)]
    this.skippedSubs = this.skippedSubs.filter((s) => !required(s))
    this.farSubs = this.farSubs.filter((s) => !required(s))
    await this.loadLateSublevels(wanted)
  }

  private async loadLateSublevels(wanted: WorldOverview['streamingLevels']) {
    const ac = this.activeAbort
    if (!wanted.length || !ac) return
    this.plannedSublevels += wanted.length
    // Counts as loading: the page hides actors of unloaded levels and looks again only when loading ends.
    this.requiring++
    this.emitStats()
    try {
      for (const sub of wanted) {
        if (ac.signal.aborted || this.disposed) return
        try { await this.streamAllPages(sub.packagePath!, this.base.clone().multiply(makeTransformMatrix(sub.position, sub.rotation, sub.scale)), false, ac.signal) }
        catch (error) {
          if (!ac.signal.aborted && this.warnings.length < 200) this.warnings.push(`Sublevel failed: ${error instanceof Error ? error.message : String(error)}`)
        }
        this.streamedSublevels++
        this.emitStats()
      }
    } finally {
      // After a reset the count already restarted.
      if (!ac.signal.aborted) {
        this.requiring--
        this.emitStats()
      }
    }
  }

  private async streamSublevels(ov: WorldOverview, ac: AbortController, focus: THREE.Vector3 | null, maxSublevels = 48) {
    const mapBase = (ov.mapName || '').replace(/_(P|Persistent|Main)$/i, '').toLowerCase()
    const subs = ov.streamingLevels.filter((s) => s.state === 'readable' && s.packagePath && isPresentationSublevel(s.packagePath))
    const name = (s: { packagePath?: string | null }) => (s.packagePath ?? '').split('/').pop()?.replace(/\.umap$/i, '').toLowerCase() ?? ''
    const own = (s: { packagePath?: string | null }) => (mapBase && name(s).startsWith(mapBase) ? 0 : 1)
    // An open world (it has a cell list) holds separate areas as sublevels: only the ones named after the map belong to it,
    // the rest is other places and would load the whole world. A map without cells (a dungeon) keeps every sublevel.
    const ownOnly = ov.cells.length > 0 && subs.some((s) => own(s) === 0)
    const foreign = (await this.skipSublevels?.catch(() => null)) ?? new Set<string>()
    if (ac.signal.aborted || this.disposed) return
    // A level instance in data layers that all start off is kept back like another world's level: a cutscene can still ask for it.
    const held = (s: PlacedSublevel) => !loadEverything() && (foreign.has(levelKey(s.packagePath!)) || s.dataLayerActive === false)
    const skip = (s: PlacedSublevel) => held(s) && !this.requiredLevels.has(levelKey(s.packagePath!))
    this.skippedSubs = subs.filter(skip)
    const required = (s: PlacedSublevel) => held(s) && this.requiredLevels.has(levelKey(s.packagePath!))
    const wanted = subs.filter((s) => !skip(s) && (!ownOnly || own(s) === 0 || required(s)))
    // An open world's level instances are places inside it (building interiors): only those near the view load.
    const range = this.sublevelRange()
    const far = (s: PlacedSublevel) => !loadEverything() && !!focus && !this.requiredLevels.has(levelKey(s.packagePath!)) && sublevelDistanceXZ(s, focus) > range
    this.farSubs = wanted.filter(far)
    const ordered = wanted.filter((s) => !far(s)).map((s, i) => ({ s, i })).sort((a, b) => own(a.s) - own(b.s) || a.i - b.i).map((x) => x.s).slice(0, maxSublevels)
    this.plannedSublevels = ordered.length
    this.emitStats()
    const kept = subs.length - this.skippedSubs.length - this.farSubs.length
    if (kept > ordered.length && !ownOnly && this.warnings.length < 200) this.warnings.push(`Sublevels: ${kept - ordered.length} of ${kept} not loaded (limit ${maxSublevels})`)
    let next = 0
    const worker = async () => {
      while (next < ordered.length && !ac.signal.aborted && !this.disposed) {
        const sub = ordered[next++]
        const parentMat = this.base.clone().multiply(makeTransformMatrix(sub.position, sub.rotation, sub.scale))
        try { await this.streamAllPages(sub.packagePath!, parentMat, false, ac.signal) }
        catch (error) {
          if (!ac.signal.aborted && !this.disposed && this.warnings.length < 200) this.warnings.push(`Sublevel ${name(sub)} failed: ${error instanceof Error ? error.message : String(error)}`)
        }
        this.streamedSublevels++
        this.emitStats()
      }
    }
    await Promise.all(Array.from({ length: Math.min(3, ordered.length) }, worker))
  }

  async streamAround(target: THREE.Vector3, maxAdditionalCells = 12, camera?: THREE.Camera) {
    if (this.disposed || this.streamingCellsBusy || !this.overview || !this.overview.cells.length) return
    const ac = this.activeAbort
    if (!ac || ac.signal.aborted) return

    let frustums: THREE.Frustum[] | undefined
    if (camera) {
      camera.updateMatrixWorld(true)
      this.cullInvMatrix.copy(camera.matrixWorld).invert()
      if ((camera as THREE.PerspectiveCamera).isPerspectiveCamera) {
        const pCam = camera as THREE.PerspectiveCamera
        this.streamCamScratch.fov = Math.min(130, Math.max(15, pCam.fov) * 1.15)
        this.streamCamScratch.aspect = pCam.aspect > 0 ? pCam.aspect : 16 / 9
        this.streamCamScratch.near = 0.1
        this.streamCamScratch.far = Math.max(pCam.far || 2000, 2000)
        this.streamCamScratch.updateProjectionMatrix()
        this.cullProjScreen.multiplyMatrices(this.streamCamScratch.projectionMatrix, this.cullInvMatrix)
      } else {
        this.cullProjScreen.multiplyMatrices(camera.projectionMatrix, this.cullInvMatrix)
      }
      frustums = [new THREE.Frustum().setFromProjectionMatrix(this.cullProjScreen)]
    }

    const candidates = selectStreamingCells(this.overview.cells, target, {
      hlod: false,
      rangeScale: this.rangeScale,
      skip: this.streamedCellPaths,
      frustums,
    }).slice(0, maxAdditionalCells)

    const hlodCandidates = this.includeHlod
      ? selectStreamingCells(this.overview.cells, target, { hlod: true, rangeScale: this.rangeScale, skip: this.streamedCellPaths }).slice(0, 40)
      : []

    this.refreshHlodRing(target)
    const range = this.sublevelRange()
    const near = this.farSubs.filter((s) => sublevelDistanceXZ(s, target) <= range)
    if (near.length) {
      this.farSubs = this.farSubs.filter((s) => !near.includes(s))
      void this.loadLateSublevels(near)
    }
    if (!candidates.length && !hlodCandidates.length) return
    this.streamingCellsBusy = true
    this.loading = true
    this.emitStats()
    try {
      await this.streamCellBatch(candidates, false, ac.signal)
      await this.streamCellBatch(hlodCandidates, true, ac.signal)
      this.refreshHlodRing(target)
    } finally {
      this.streamingCellsBusy = false
      this.loading = false
      this.emitStats()
    }
  }

  /**
   * Show each loaded HLOD cell only while the source is inside its ring, as the game swaps HLOD for detail. Detail
   * cells stay loaded here (the game unloads them), so one the source has left is marked and not drawn while the
   * HLOD layer is shown: its proxy would otherwise be drawn over it and the two surfaces flicker.
   */
  private refreshHlodRing(source: THREE.Vector3) {
    const ov = this.overview
    if (!ov) return
    const byPath = new Map<string, WorldStreamingCellInfo>()
    for (const c of ov.cells) if (c.packagePath) byPath.set(c.packagePath, c)
    for (const rec of this.nodeRecords.values()) {
      const cell = byPath.get(rec.sourceMapPath)
      if (!cell) continue
      if (!rec.isHlod) {
        const range = (cell.loadingRange && cell.loadingRange > 0 ? cell.loadingRange : DEFAULT_LOADING_RANGE) * this.rangeScale
        rec.object.userData.streamedOut = this.includeHlod && cellDistanceXZ(cell, source) > range
        continue
      }
      rec.object.visible = rec.object.userData.userHidden !== true && rec.object.userData.levelOff !== true && hlodCellActive(ov.cells, cell, source, this.rangeScale)
    }
  }

  private pickInitialFocus(ov: WorldOverview): THREE.Vector3 {
    if (ov.recommendedFocus && ov.recommendedFocus.length >= 3 && ov.recommendedFocus.every(Number.isFinite)) {
      return new THREE.Vector3(ov.recommendedFocus[0], ov.recommendedFocus[1], ov.recommendedFocus[2])
    }
    const nonHlod = ov.cells.filter((c) => !c.isHlod && c.state === 'readable')
    if (nonHlod.length > 0) {
      const sorted = [...nonHlod].sort((a, b) => {
        const da = a.center[0] * a.center[0] + a.center[2] * a.center[2]
        const db = b.center[0] * b.center[0] + b.center[2] * b.center[2]
        return da - db
      })
      const best = sorted[0]
      return new THREE.Vector3(best.center[0], best.center[1], best.center[2])
    }
    return new THREE.Vector3(
      (ov.boundsMin[0] + ov.boundsMax[0]) * 0.5,
      (ov.boundsMin[1] + ov.boundsMax[1]) * 0.5,
      (ov.boundsMin[2] + ov.boundsMax[2]) * 0.5,
    )
  }

  private async streamCellBatch(cells: WorldStreamingCellInfo[], isHlod: boolean, signal: AbortSignal) {
    const concurrency = 6
    let idx = 0
    const worker = async () => {
      while (idx < cells.length && !signal.aborted && !this.disposed) {
        const cell = cells[idx++]
        if (!cell.packagePath || this.streamedCellPaths.has(cell.packagePath)) continue
        this.streamedCellPaths.add(cell.packagePath)
        await this.streamAllPages(cell.packagePath, new THREE.Matrix4(), isHlod, signal).catch((error) => {
          // Forget a failed cell so the next pass around the camera tries it again.
          this.streamedCellPaths.delete(cell.packagePath!)
          // A cell that cannot load is shown in the warnings instead of leaving a silent hole in the map.
          if (signal.aborted || this.disposed) return
          if (this.warnings.length < 200) this.warnings.push(`Cell ${(cell.packagePath ?? "").split('/').pop()} failed: ${error instanceof Error ? error.message : String(error)}`)
        })
        this.emitStats()
      }
    }
    await Promise.all(Array.from({ length: Math.min(concurrency, cells.length) }, () => worker()))
  }

  private async streamAllPages(
    mapPath: string,
    parentMatrix: THREE.Matrix4,
    isHlod: boolean,
    signal: AbortSignal,
  ) {
    let offset = 0
    const limit = 500
    for (;;) {
      if (signal.aborted || this.disposed) return
      const pg = await get<WorldScenePage>('world/scene', { path: mapPath, offset, limit }, signal)
      if (signal.aborted || this.disposed) return
      this.loadedLevels.add(levelKey(mapPath))

      for (const a of pg.actors) this.actorSet.add(a.id)
      if (pg.warnings?.length) {
        for (const w of pg.warnings) if (!this.warnings.includes(w)) this.warnings.push(w)
      }

      const catalog = new Map<string, WorldMeshRef>()
      for (const m of pg.meshCatalog) catalog.set(m.meshId, m)

      await this.instantiateNodes(mapPath, pg.containerName ?? '', pg.renderables, catalog, parentMatrix, isHlod, signal, pg.actorDataLayers)
      if (!pg.hasMore) break
      offset += pg.limit
    }
  }

  private async instantiateNodes(
    sourceMapPath: string,
    containerName: string,
    nodes: WorldComponentNode[],
    catalog: Map<string, WorldMeshRef>,
    parentMatrix: THREE.Matrix4,
    isHlod: boolean,
    signal: AbortSignal,
    actorDataLayers?: Record<string, string[]> | null,
  ) {
    // Actors in data layers that start off (a Dawn or Rain actor inside a cell that also holds noon ones) are not drawn.
    const layered = actorDataLayers && this.layerOn.size > 0
    const newNodes = nodes.filter((n) => !this.nodeObjects.has(`${sourceMapPath}::${n.id}`) &&
      (!layered || dataLayersOn(actorDataLayers[n.actorId], this.layerOn)))
    if (!newNodes.length) return

    // Batch-resolve any OverrideMaterials not yet in cache
    const missingMats = new Set<string>()
    for (const n of newNodes) {
      for (const om of n.overrideMaterials ?? []) {
        if (om && !this.overrideInfoCache.has(om)) missingMats.add(om)
      }
    }
    if (missingMats.size > 0) {
      try {
        const resolved = await send<Record<string, MaterialInfo>>('POST', 'world/materials', { paths: [...missingMats] })
        for (const [k, v] of Object.entries(resolved)) this.overrideInfoCache.set(k, v)
      } catch { /* fallback gracefully to base mesh materials */ }
    }

    // Load unique meshes with bounded concurrency
    const uniqueMeshIds = [...new Set(newNodes.map((n) => n.meshId).filter((id): id is string => !!id))]
    const queue = [...uniqueMeshIds]
    const workers = Array.from({ length: Math.min(4, queue.length) }, async () => {
      while (queue.length && !signal.aborted && !this.disposed) {
        const meshId = queue.shift()!
        const ref = catalog.get(meshId)
        if (!ref) continue
        await this.getOrLoadMesh(ref, sourceMapPath)
      }
    })
    await Promise.all(workers)
    if (signal.aborted || this.disposed) return

    const dummy = new THREE.Object3D()
    for (const node of newNodes) {
      const nodeKey = `${sourceMapPath}::${node.id}`
      if (this.nodeObjects.has(nodeKey)) continue

      const ref = node.meshId ? catalog.get(node.meshId) ?? null : null
      const layer = classifyEnvironmentLayer(node, ref)
      // A stray HLOD proxy inside a detail cell stands in for meshes we stream for real: the game hides it, so do we.
      if (!isHlod && (HLOD_PROXY.test(ref?.objectPath ?? '') || HLOD_PROXY.test(node.componentName))) continue
      const targetGroup = isHlod ? this.hlodGroup : this.layers[layer]

      if (!ref || ref.state !== 'readable') {
        const wire = new THREE.LineSegments(new THREE.EdgesGeometry(this.fallbackBoxGeom), this.missingLineMat)
        const m = parentMatrix.clone().multiply(makeTransformMatrix(node.position, node.rotation, node.scale))
        wire.applyMatrix4(m)
        wire.name = node.componentName
        this.missingGroup.add(wire)
        this.nodeObjects.set(nodeKey, wire)
        this.nodeRecords.set(nodeKey, {
          node, meshRef: ref, layer, sourceMapPath, containerName, object: wire,
          vertexCount: 0, triangleCount: 0, isHlod,
        })
        this.loadedNodeCount++
        this.missingMeshCount++
        continue
      }

      const parsed = await this.getOrLoadMesh(ref, sourceMapPath)
      if (!parsed || signal.aborted || this.disposed) continue

      let mats = await this.resolveMaterialsForNode(parsed.materials, node.overrideMaterials)
      // Foliage LUT materials take their species from the placement's custom primitive data float 5.
      const species = node.customPrimitiveData?.[5]
      if (species != null && species >= 1 && mats.some((m) => m.userData.foliageLut)) {
        mats = mats.map((m) => foliageSpeciesVariant(m, species, this.speciesMaterials))
        this.speciesApplied++
      }
      const geom = parsed.geometries[0]
      let obj: THREE.Object3D
      let instanceData: StreamedNodeRecord['instanceData']

      if (node.instanceCount > 0 && node.instanceTransforms?.length) {
        const count = Math.floor(node.instanceTransforms.length / 10)
        const inst = new THREE.InstancedMesh(geom, mats.length === 1 ? mats[0] : mats, count)
        inst.name = node.componentName
        const t = node.instanceTransforms
        const matrices = new Float32Array(count * 16)
        const centers = new Float32Array(count * 3)
        const radii = new Float32Array(count)
        const baseRadius = Math.max(0.25, geom.boundingSphere?.radius ?? 1)
        const localCenter = geom.boundingSphere?.center ?? new THREE.Vector3()
        const tmpCenter = new THREE.Vector3()
        for (let i = 0; i < count; i++) {
          const o = i * 10
          dummy.position.set(t[o], t[o + 1], t[o + 2])
          dummy.quaternion.set(t[o + 3], t[o + 4], t[o + 5], t[o + 6])
          dummy.scale.set(t[o + 7], t[o + 8], t[o + 9])
          dummy.updateMatrix()
          if (!parentMatrix.equals(new THREE.Matrix4())) {
            dummy.matrix.premultiply(parentMatrix)
          }
          inst.setMatrixAt(i, dummy.matrix)
          matrices.set(dummy.matrix.elements, i * 16)
          tmpCenter.copy(localCenter).applyMatrix4(dummy.matrix)
          centers[i * 3] = tmpCenter.x
          centers[i * 3 + 1] = tmpCenter.y
          centers[i * 3 + 2] = tmpCenter.z
          radii[i] = baseRadius * dummy.matrix.getMaxScaleOnAxis()
        }
        inst.instanceMatrix.needsUpdate = true
        inst.computeBoundingSphere()
        obj = inst
        this.instancedCount += count
        instanceData = {
          total: count,
          matrices,
          centers,
          radii,
          geometries: parsed.geometries,
          lodSources: parsed.lodSources,
          screenSize: parsed.screenSize,
          minLod: parsed.minLod,
          baseRadius,
          lastLod: 0,
          lastCount: count,
          lastHash: 0,
        }
      } else {
        const material = mats.length === 1 ? mats[0] : mats
        const m = parentMatrix.clone().multiply(makeTransformMatrix(node.position, node.rotation, node.scale))
        if (parsed.geometries.length > 1) {
          const radius = Math.max(0.25, geom.boundingSphere?.radius ?? 1)
          let lod: THREE.LOD
          if (parsed.screenSize) {
            lod = new UnrealLod(parsed.screenSize, parsed.lodSources, parsed.minLod, radius)
            parsed.geometries.forEach((g) => lod.addLevel(new THREE.Mesh(g, material), 0))
          } else {
            // No ScreenSize read: the same idea in distance, radius × factor.
            lod = new THREE.LOD()
            const r = radius * maxAbsScale(node.scale)
            parsed.geometries.forEach((g, i) => lod.addLevel(new THREE.Mesh(g, material), i === 0 ? 0 : r * LOD_DISTANCE_FACTORS[i]))
          }
          lod.name = node.componentName
          lod.applyMatrix4(m)
          obj = lod
        } else {
          const mesh = new THREE.Mesh(geom, material)
          mesh.name = node.componentName
          mesh.applyMatrix4(m)
          obj = mesh
        }
      }

      targetGroup.add(obj)
      obj.updateMatrixWorld(true)
      let sphere: THREE.Sphere
      if ((obj as THREE.InstancedMesh).isInstancedMesh) {
        sphere = (obj as THREE.InstancedMesh).boundingSphere!.clone().applyMatrix4(obj.matrixWorld)
      } else {
        sphere = (geom.boundingSphere ?? new THREE.Sphere(new THREE.Vector3(), 1)).clone().applyMatrix4(obj.matrixWorld)
      }
      let occluder: OccluderEntry | undefined
      if (
        !isHlod
        && !instanceData
        && (layer === 'buildings' || layer === 'terrain' || layer === 'other')
        && sphere.radius >= 2
        && sphere.radius < 500
        && mats.every((m) => m.depthWrite && !m.transparent && m.alphaTest === 0 && m.blending === THREE.NormalBlending && m.side === THREE.FrontSide)
      ) {
        const occGeom = parsed.geometries[parsed.geometries.length - 1]
        const triCount = occGeom.index ? Math.floor(occGeom.index.count / 3) : Math.floor((occGeom.getAttribute('position')?.count ?? 0) / 3)
        if (triCount > 0 && triCount <= 2500) {
          occluder = { geometry: occGeom, matrixWorld: obj.matrixWorld, sphere }
        }
      }

      this.nodeObjects.set(nodeKey, obj)
      this.nodeRecords.set(nodeKey, {
        node, meshRef: ref, layer, sourceMapPath, containerName, object: obj,
        vertexCount: parsed.vertexCount, triangleCount: parsed.triangleCount, isHlod, sphere,
        occluder, instanceData,
      })
      this.applyOwned(this.nodeRecords.get(nodeKey)!)
      this.loadedNodeCount++
      this.renderableCount++
    }
    this.emitStats()
  }

  private async resolveMaterialsForNode(baseMats: THREE.Material[], overridePaths?: (string | null)[] | null): Promise<THREE.Material[]> {
    if (!overridePaths || !overridePaths.some(Boolean)) return baseMats
    const out = [...baseMats]
    for (let i = 0; i < overridePaths.length; i++) {
      const path = overridePaths[i]
      if (!path) continue
      const info = this.overrideInfoCache.get(path)
      if (!info) continue
      let p = this.overrideMatCache.get(path)
      if (!p) {
        p = buildMaterial(info, this.textures).then((m) => {
          this.extraMaterials.push(m)
          return m
        })
        this.overrideMatCache.set(path, p)
      }
      const mat = await p
      while (out.length <= i) out.push(baseMats[0] ?? mat)
      out[i] = mat
    }
    return out
  }

  private getOrLoadMesh(ref: WorldMeshRef, mapPath: string): Promise<ParsedWorldMesh | null> {
    const key = ref.embeddedExportIndex != null ? `${mapPath}#${ref.embeddedExportIndex}` : ref.meshId
    let p = this.meshCache.get(key)
    if (!p) {
      p = this.loadMesh(ref, mapPath).catch(() => null)
      this.meshCache.set(key, p)
    }
    return p
  }

  private async loadMesh(ref: WorldMeshRef, mapPath: string): Promise<ParsedWorldMesh | null> {
    if (ref.state !== 'readable') return null
    const buf = ref.embeddedExportIndex != null
      ? await getBinary(
          ref.objectPath?.startsWith('landscape:') ? 'world/landscape' : 'world/mesh',
          { umap: mapPath, exportIndex: ref.embeddedExportIndex },
        )
      : ref.filePath
        ? await getBinary('model', { path: ref.filePath })
        : null
    if (!buf || this.disposed) return null

    const container = new Container<ModelJson>(buf, 'DMDL')
    const { json } = container
    if (!json.lods[0]) return null

    // Keep up to MAX_LODS levels so far meshes draw their game LODs instead of LOD0.
    const geometries = json.lods.slice(0, MAX_LODS).map((lod) => {
      const n = lod.vertexCount
      const g = new THREE.BufferGeometry()
      // Views into the model's one buffer would keep all of it alive: position and index (needed on the CPU by occlusion
      // and picking) are copied, and the attributes only the GPU reads let go of their arrays once uploaded.
      const gpuOnly = (attribute: THREE.BufferAttribute) => attribute.onUpload(function (this: THREE.BufferAttribute) { (this as { array: unknown }).array = null })
      g.setAttribute('position', new THREE.BufferAttribute(container.array(lod.position, n * 3).slice(), 3))
      if (lod.normal) { const a = new THREE.BufferAttribute(container.array(lod.normal, n * 3), 3); gpuOnly(a); g.setAttribute('normal', a) }
      if (lod.uvs?.[0]) { const a = new THREE.BufferAttribute(container.array(lod.uvs[0], n * 2), 2); gpuOnly(a); g.setAttribute('uv', a) }
      if (lod.color) {
        // Bytes 0–255 read as 0–1 in the shader (TexArray materials recover the slice as round(a × 255)).
        const color = container.array(lod.color, n * 4)
        const a = new THREE.BufferAttribute(color, 4, color instanceof Uint8Array); gpuOnly(a); g.setAttribute('color', a)
      }
      g.setIndex(new THREE.BufferAttribute(container.array(lod.index).slice(), 1))
      if (!lod.normal) g.computeVertexNormals()
      for (const sec of lod.sections) {
        g.addGroup(sec.first, sec.count, Math.max(0, Math.min(sec.material, Math.max(0, json.materials.length - 1))))
      }
      g.computeBoundingBox()
      g.computeBoundingSphere()
      return g
    })
    const geom = geometries[0]
    const idxArr = geom.index!.array
    const n = json.lods[0].vertexCount

    const mats = await Promise.all(json.materials.map((m) => buildMaterial(m, this.textures)))
    return {
      geometries,
      lodSources: json.lods.slice(0, MAX_LODS).map((l, i) => l.source ?? i),
      screenSize: json.screenSize?.some((v) => v > 0) ? json.screenSize : null,
      minLod: json.minLod ?? 0,
      materials: mats.length ? mats : [new THREE.MeshStandardMaterial({ color: 0x9ca3af, roughness: 0.75 })],
      bounds: geom.boundingBox ?? new THREE.Box3(new THREE.Vector3(-0.5, -0.5, -0.5), new THREE.Vector3(0.5, 0.5, 0.5)),
      vertexCount: n,
      triangleCount: Math.floor(idxArr.length / 3),
    }
  }

  resetScene() {
    this.skippedSubs = []
    this.farSubs = []
    this.requiredLevels = new Set()
    this.requiring = 0
    this.activeAbort?.abort()
    this.activeAbort = null
    for (const k of Object.keys(this.layers) as WorldLayerKey[]) this.layers[k].clear()
    this.hlodGroup.clear()
    this.missingGroup.clear()
    this.nodeObjects.clear()
    this.nodeRecords.clear()
    this.byActor.clear()
    this.byLevel.clear()
    this.levelsOff.clear()
    this.drivenHidden.clear()
    this.drivenKeys = new Set()
    this.cellGroups.clear()
    this.streamedCellPaths.clear()
    this.actorSet.clear()
    this.overview = null
    this.streamedSublevels = 0
    this.plannedSublevels = 0
    this.plannedCells = 0
    this.loadedNodeCount = 0
    this.renderableCount = 0
    this.instancedCount = 0
    this.missingMeshCount = 0
    this.warnings = []
    this.loading = false
    this.streamingCellsBusy = false
    this.lastCellSelection = null
  }

  dispose() {
    this.disposed = true
    this.resetScene()
    for (const p of this.meshCache.values()) {
      p.then((parsed) => {
        parsed?.geometries.forEach((g) => g.dispose())
        parsed?.materials.forEach((m) => m.dispose())
      })
    }
    this.meshCache.clear()
    this.overrideMatCache.clear()
    this.extraMaterials.forEach((m) => m.dispose())
    this.speciesMaterials.forEach((m) => m.dispose())
    this.speciesMaterials.clear()
    this.extraMaterials.length = 0
    this.fallbackBoxGeom.dispose()
    this.missingLineMat.dispose()
  }
}

/**
 * Streaming levels in cooked Silver Palace maps carry no visibility flags (the game loads them from
 * script), so pick by role: skip level-design blockout (/LD/, _Gameplay, OB_ tests), proxies,
 * audio-only and GI-probe levels, which render as untextured grey slabs or nothing visible.
 */
export function isPresentationSublevel(packagePath: string): boolean {
  const p = packagePath.split(String.fromCharCode(92)).join('/')
  const name = (p.split('/').pop() ?? '').replace(/\.umap$/i, '')
  if (/\/LD\//i.test(p)) return false
  return !/(_Gameplay\d*|_Proxy\d*|_Sound\d*|_ProbeGI|_OB_)/i.test(name)
}

import * as THREE from 'three'
import { get, getBinary, send, type WorldComponentNode, type WorldMeshRef, type WorldOverview, type WorldScenePage, type WorldStreamingCellInfo } from '@/lib/api'
import { Container, type MaterialInfo, type ModelJson } from './binary'
import { buildMaterial } from './material'
import { TextureStore } from './textures'

export type WorldLayerKey = 'terrain' | 'buildings' | 'props' | 'vegetation' | 'other'

export type ParsedWorldMesh = {
  geometries: THREE.BufferGeometry[]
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
  readonly cellGroups = new Map<string, THREE.Group>()

  private readonly textures: TextureStore
  private readonly meshCache = new Map<string, Promise<ParsedWorldMesh | null>>()
  private readonly overrideMatCache = new Map<string, Promise<THREE.Material>>()
  private readonly overrideInfoCache = new Map<string, MaterialInfo>()
  private readonly extraMaterials: THREE.Material[] = []
  private readonly fallbackBoxGeom = new THREE.BoxGeometry(0.8, 0.8, 0.8)
  private readonly missingLineMat = new THREE.LineBasicMaterial({ color: 0xf59e0b, transparent: true, opacity: 0.45 })

  private disposed = false
  private activeAbort: AbortController | null = null
  private overview: WorldOverview | null = null
  private streamedCellPaths = new Set<string>()
  private streamedSublevels = 0
  private actorSet = new Set<string>()
  private loadedNodeCount = 0
  private renderableCount = 0
  private instancedCount = 0
  private missingMeshCount = 0
  private warnings: string[] = []
  private loading = false
  private streamingCellsBusy = false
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
    const denom = Math.max(1, totalCells + totalSub + 1)
    const done = (this.overview ? 1 : 0) + this.streamedCellPaths.size + this.streamedSublevels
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
      loading: this.loading,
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

  updateCulling(cameraPos: THREE.Vector3, maxDistanceMeters = 1400) {
    const maxSq = maxDistanceMeters * maxDistanceMeters
    for (const [, rec] of this.nodeRecords) {
      if (rec.layer === 'terrain' || rec.isHlod) continue
      const p = rec.node.position
      const dx = p[0] - cameraPos.x
      const dy = p[1] - cameraPos.y
      const dz = p[2] - cameraPos.z
      rec.object.visible = rec.object.userData.userHidden !== true && (dx * dx + dy * dy + dz * dz) <= maxSq
    }
  }

  async loadMap(
    mapPath: string,
    opts?: {
      stageCenter?: [number, number, number] | null
      recommendedCells?: string[] | null
      maxInitialDetailCells?: number
      maxSublevels?: number
      includeHlod?: boolean
    },
  ) {
    this.resetScene()
    const ac = new AbortController()
    this.activeAbort = ac
    this.loading = true
    this.emitStats()

    try {
      const ov = await get<WorldOverview>('world/overview', { path: mapPath }, ac.signal)
      if (ac.signal.aborted || this.disposed) return
      this.overview = ov
      this.emitStats()

      // 1. Stream all pages of the root map
      await this.streamAllPages(mapPath, new THREE.Matrix4(), false, ac.signal)
      if (ac.signal.aborted || this.disposed) return

      // 2. Stream nearby World Partition _Generated_ cells first so Open World cities appear promptly
      if (ov.cells.length > 0) {
        const focus = opts?.stageCenter
          ? new THREE.Vector3(opts.stageCenter[0], opts.stageCenter[1], opts.stageCenter[2])
          : this.pickInitialFocus(ov)

        const recSet = new Set((opts?.recommendedCells ?? []).map((x) => x.toLowerCase()))
        const detailCells = ov.cells
          .filter((c) => !c.isHlod && c.state === 'readable' && c.packagePath)
          .sort((a, b) => {
            const aRec = recSet.has(a.packagePath!.toLowerCase()) ? 0 : 1
            const bRec = recSet.has(b.packagePath!.toLowerCase()) ? 0 : 1
            if (aRec !== bRec) return aRec - bRec
            return distSq(a.center, focus) - distSq(b.center, focus)
          })
          .slice(0, opts?.maxInitialDetailCells ?? 36)

        await this.streamCellBatch(detailCells, false, ac.signal)

        if (opts?.includeHlod) {
          const hlodCells = ov.cells
            .filter((c) => c.isHlod && c.state === 'readable' && c.packagePath)
            .sort((a, b) => distSq(a.center, focus) - distSq(b.center, focus))
            .slice(0, 12)
          await this.streamCellBatch(hlodCells, true, ac.signal)
        }
      }

      // 3. Stream StreamingLevels & LevelInstances at their respective transforms
      const readableSubs = ov.streamingLevels.filter((s) => s.state === 'readable' && s.packagePath).slice(0, opts?.maxSublevels ?? 48)
      for (const sub of readableSubs) {
        if (ac.signal.aborted || this.disposed) return
        const parentMat = makeTransformMatrix(sub.position, sub.rotation, sub.scale)
        await this.streamAllPages(sub.packagePath!, parentMat, false, ac.signal).catch(() => {})
        this.streamedSublevels++
        this.emitStats()
      }
    } finally {
      if (!ac.signal.aborted) {
        this.loading = false
        this.emitStats()
      }
    }
  }

  async streamAround(target: THREE.Vector3, maxAdditionalCells = 12) {
    if (this.disposed || this.streamingCellsBusy || !this.overview || !this.overview.cells.length) return
    const ac = this.activeAbort
    if (!ac || ac.signal.aborted) return

    const candidates = this.overview.cells
      .filter((c) => !c.isHlod && c.state === 'readable' && c.packagePath && !this.streamedCellPaths.has(c.packagePath))
      .sort((a, b) => distSq(a.center, target) - distSq(b.center, target))
      .slice(0, maxAdditionalCells)
      .filter((c) => distSq(c.center, target) < 650 * 650)

    if (!candidates.length) return
    this.streamingCellsBusy = true
    this.loading = true
    this.emitStats()
    try {
      await this.streamCellBatch(candidates, false, ac.signal)
    } finally {
      this.streamingCellsBusy = false
      this.loading = false
      this.emitStats()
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
    const concurrency = 3
    let idx = 0
    const worker = async () => {
      while (idx < cells.length && !signal.aborted && !this.disposed) {
        const cell = cells[idx++]
        if (!cell.packagePath || this.streamedCellPaths.has(cell.packagePath)) continue
        this.streamedCellPaths.add(cell.packagePath)
        await this.streamAllPages(cell.packagePath, new THREE.Matrix4(), isHlod, signal).catch(() => {})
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

      for (const a of pg.actors) this.actorSet.add(a.id)
      if (pg.warnings?.length) {
        for (const w of pg.warnings) if (!this.warnings.includes(w)) this.warnings.push(w)
      }

      const catalog = new Map<string, WorldMeshRef>()
      for (const m of pg.meshCatalog) catalog.set(m.meshId, m)

      await this.instantiateNodes(mapPath, pg.containerName ?? '', pg.renderables, catalog, parentMatrix, isHlod, signal)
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
  ) {
    const newNodes = nodes.filter((n) => !this.nodeObjects.has(`${sourceMapPath}::${n.id}`))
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

      const mats = await this.resolveMaterialsForNode(parsed.materials, node.overrideMaterials)
      const geom = parsed.geometries[0]
      let obj: THREE.Object3D

      if (node.instanceCount > 0 && node.instanceTransforms?.length) {
        const count = Math.floor(node.instanceTransforms.length / 10)
        const inst = new THREE.InstancedMesh(geom, mats.length === 1 ? mats[0] : mats, count)
        inst.name = node.componentName
        const t = node.instanceTransforms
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
        }
        inst.instanceMatrix.needsUpdate = true
        inst.computeBoundingSphere()
        obj = inst
        this.instancedCount += count
      } else {
        const mesh = new THREE.Mesh(geom, mats.length === 1 ? mats[0] : mats)
        mesh.name = node.componentName
        const m = parentMatrix.clone().multiply(makeTransformMatrix(node.position, node.rotation, node.scale))
        mesh.applyMatrix4(m)
        obj = mesh
      }

      targetGroup.add(obj)
      this.nodeObjects.set(nodeKey, obj)
      this.nodeRecords.set(nodeKey, {
        node, meshRef: ref, layer, sourceMapPath, containerName, object: obj,
        vertexCount: parsed.vertexCount, triangleCount: parsed.triangleCount, isHlod,
      })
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
    const lod = json.lods[0]
    if (!lod) return null

    const n = lod.vertexCount
    const geom = new THREE.BufferGeometry()
    geom.setAttribute('position', new THREE.BufferAttribute(container.array(lod.position, n * 3), 3))
    if (lod.normal) geom.setAttribute('normal', new THREE.BufferAttribute(container.array(lod.normal, n * 3), 3))
    if (lod.uvs?.[0]) geom.setAttribute('uv', new THREE.BufferAttribute(container.array(lod.uvs[0], n * 2), 2))
    if (lod.color) geom.setAttribute('color', new THREE.BufferAttribute(container.array(lod.color, n * 4), 4))
    const idxArr = container.array(lod.index)
    geom.setIndex(new THREE.BufferAttribute(idxArr, 1))
    if (!lod.normal) geom.computeVertexNormals()

    for (const s of lod.sections) {
      geom.addGroup(s.first, s.count, Math.max(0, Math.min(s.material, Math.max(0, json.materials.length - 1))))
    }
    geom.computeBoundingBox()

    const mats = await Promise.all(json.materials.map((m) => buildMaterial(m, this.textures)))
    return {
      geometries: [geom],
      materials: mats.length ? mats : [new THREE.MeshStandardMaterial({ color: 0x9ca3af, roughness: 0.75 })],
      bounds: geom.boundingBox ?? new THREE.Box3(new THREE.Vector3(-0.5, -0.5, -0.5), new THREE.Vector3(0.5, 0.5, 0.5)),
      vertexCount: n,
      triangleCount: Math.floor(idxArr.length / 3),
    }
  }

  resetScene() {
    this.activeAbort?.abort()
    this.activeAbort = null
    for (const k of Object.keys(this.layers) as WorldLayerKey[]) this.layers[k].clear()
    this.hlodGroup.clear()
    this.missingGroup.clear()
    this.nodeObjects.clear()
    this.nodeRecords.clear()
    this.cellGroups.clear()
    this.streamedCellPaths.clear()
    this.actorSet.clear()
    this.overview = null
    this.streamedSublevels = 0
    this.loadedNodeCount = 0
    this.renderableCount = 0
    this.instancedCount = 0
    this.missingMeshCount = 0
    this.warnings = []
    this.loading = false
    this.streamingCellsBusy = false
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
    this.extraMaterials.length = 0
    this.fallbackBoxGeom.dispose()
    this.missingLineMat.dispose()
  }
}

function distSq(a: [number, number, number], b: THREE.Vector3) {
  const dx = a[0] - b.x
  const dy = a[1] - b.y
  const dz = a[2] - b.z
  return dx * dx + dy * dy + dz * dz
}

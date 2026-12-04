import { useCallback, useEffect, useMemo, useRef, useState } from 'react'
import * as THREE from 'three'
import { Globe, Search, Box, Layers, Eye, EyeOff, PlusCircle, AlertTriangle, Crosshair, ExternalLink } from 'lucide-react'
import type { PageProps } from '@/App'
import { get, getBinary, type UnsupportedLibraryResponse, type WorldActorSummary, type WorldComponentNode, type WorldMeshRef, type WorldScenePage } from '@/lib/api'
import { go, useDebounced, useLoad } from '@/lib/hooks'
import { useLang } from '@/lib/lang'
import { bytes, num } from '@/lib/util'
import { Container, type ModelJson } from '@/viewer/binary'
import { buildMaterial } from '@/viewer/material'
import { cameraKey, typing } from '@/viewer/navigator'
import { TextureStore } from '@/viewer/textures'
import { Viewport, type Lighting } from '@/viewer/viewport'
import { Spinner } from '@/ui'
import { CameraBar } from './models/CameraBar'

type ParsedWorldMesh = {
  geometries: THREE.BufferGeometry[]
  materials: THREE.Material[]
  bounds: THREE.Box3
}

async function loadWorldMesh(
  meshRef: WorldMeshRef,
  mapPath: string,
  textures: TextureStore,
): Promise<ParsedWorldMesh | null> {
  if (meshRef.state !== 'readable') return null
  const buf = meshRef.embeddedExportIndex != null
    ? await getBinary('world/mesh', { umap: mapPath, exportIndex: meshRef.embeddedExportIndex })
    : meshRef.filePath
      ? await getBinary('model', { path: meshRef.filePath })
      : null
  if (!buf) return null

  const container = new Container<ModelJson>(buf, 'DMDL')
  const { json } = container
  const lod = json.lods[0]
  if (!lod) return null

  const n = lod.vertexCount
  const baseGeom = new THREE.BufferGeometry()
  baseGeom.setAttribute('position', new THREE.BufferAttribute(container.array(lod.position, n * 3), 3))
  if (lod.normal) baseGeom.setAttribute('normal', new THREE.BufferAttribute(container.array(lod.normal, n * 3), 3))
  if (lod.uvs?.[0]) baseGeom.setAttribute('uv', new THREE.BufferAttribute(container.array(lod.uvs[0], n * 2), 2))
  if (lod.color) baseGeom.setAttribute('color', new THREE.BufferAttribute(container.array(lod.color, n * 4), 4))
  baseGeom.setIndex(new THREE.BufferAttribute(container.array(lod.index), 1))
  if (!lod.normal) baseGeom.computeVertexNormals()

  for (const s of lod.sections) {
    baseGeom.addGroup(s.first, s.count, Math.max(0, Math.min(s.material, json.materials.length - 1)))
  }
  baseGeom.computeBoundingBox()

  const mats = await Promise.all(
    json.materials.map((m) => buildMaterial(m, textures)),
  )
  return {
    geometries: [baseGeom],
    materials: mats.length ? mats : [new THREE.MeshStandardMaterial({ color: 0x9ca3af, roughness: 0.75 })],
    bounds: baseGeom.boundingBox ?? new THREE.Box3(new THREE.Vector3(-0.5, -0.5, -0.5), new THREE.Vector3(0.5, 0.5, 0.5)),
  }
}

export default function World({ params }: PageProps) {
  const { t } = useLang()
  const initialPath = params.get('path') || ''
  const [selectedMapPath, setSelectedMapPath] = useState(initialPath)
  const [mapFilter, setMapFilter] = useState('')
  const debouncedMapFilter = useDebounced(mapFilter, 250)
  const [hideGenerated, setHideGenerated] = useState(true)

  useEffect(() => {
    const p = params.get('path') || ''
    if (p && p !== selectedMapPath) setSelectedMapPath(p)
  }, [params])

  const mapsQuery = useLoad(
    (signal) => get<UnsupportedLibraryResponse>('library/unsupported', {
      format: 'umap',
      q: debouncedMapFilter,
      limit: 80,
    }, signal),
    [debouncedMapFilter],
  )

  const filteredMaps = useMemo(() => {
    const items = mapsQuery.data?.items ?? []
    if (!hideGenerated) return items
    const nonGen = items.filter((m) => !m.sourcePath.includes('/_Generated_/'))
    return nonGen.length ? nonGen : items
  }, [mapsQuery.data, hideGenerated])

  useEffect(() => {
    if (!selectedMapPath && filteredMaps.length) {
      setSelectedMapPath(filteredMaps[0].sourcePath)
    }
  }, [filteredMaps, selectedMapPath])

  // Paged World Scene state
  const [pages, setPages] = useState<WorldScenePage[]>([])
  const [sceneLoading, setSceneLoading] = useState(false)
  const [sceneError, setSceneError] = useState<string | null>(null)
  const [treeSearch, setTreeSearch] = useState('')
  const [selectedCompId, setSelectedCompId] = useState<string>('')
  const [lighting, setLighting] = useState<Lighting>('studio')
  const [showMissingBounds, setShowMissingBounds] = useState(true)
  const [gridVisible, setGridVisible] = useState(true)
  const [loadedMeshCount, setLoadedMeshCount] = useState(0)
  const [activeVp, setActiveVp] = useState<Viewport | null>(null)

  const latestMeta = pages[pages.length - 1] ?? null
  const allActors = useMemo(() => {
    const map = new Map<string, WorldActorSummary>()
    for (const pg of pages) {
      for (const a of pg.actors) {
        if (!map.has(a.id)) map.set(a.id, a)
      }
    }
    return [...map.values()]
  }, [pages])

  const allRenderables = useMemo(() => pages.flatMap((p) => p.renderables), [pages])
  const meshCatalogById = useMemo(() => {
    const map = new Map<string, WorldMeshRef>()
    for (const pg of pages) for (const m of pg.meshCatalog) map.set(m.meshId, m)
    return map
  }, [pages])

  // Load first page whenever map changes
  useEffect(() => {
    if (!selectedMapPath) return
    const ac = new AbortController()
    setPages([])
    setSelectedCompId('')
    setSceneLoading(true)
    setSceneError(null)
    get<WorldScenePage>('world/scene', { path: selectedMapPath, offset: 0, limit: 250 }, ac.signal)
      .then((pg) => {
        if (!ac.signal.aborted) setPages([pg])
      })
      .catch((err) => {
        if (!ac.signal.aborted) setSceneError(err instanceof Error ? err.message : String(err))
      })
      .finally(() => {
        if (!ac.signal.aborted) setSceneLoading(false)
      })
    return () => ac.abort()
  }, [selectedMapPath])

  const loadMoreRenderables = useCallback(() => {
    if (!selectedMapPath || !latestMeta?.hasMore || sceneLoading) return
    const nextOffset = latestMeta.offset + latestMeta.limit
    setSceneLoading(true)
    get<WorldScenePage>('world/scene', { path: selectedMapPath, offset: nextOffset, limit: 250 })
      .then((pg) => setPages((prev) => [...prev, pg]))
      .catch((err) => setSceneError(err instanceof Error ? err.message : String(err)))
      .finally(() => setSceneLoading(false))
  }, [selectedMapPath, latestMeta, sceneLoading])

  // Three.js Viewport lifecycle
  const hostRef = useRef<HTMLDivElement>(null)
  const vpRef = useRef<Viewport | null>(null)
  const texturesRef = useRef<TextureStore | null>(null)
  const worldRootRef = useRef<THREE.Group | null>(null)
  const meshCacheRef = useRef<Map<string, Promise<ParsedWorldMesh | null>>>(new Map())
  const nodeObjectRef = useRef<Map<string, THREE.Object3D>>(new Map())
  const missingGroupRef = useRef<THREE.Group | null>(null)

  useEffect(() => {
    const host = hostRef.current
    if (!host) return
    const vp = new Viewport(host)
    vp.setLighting(lighting)
    vp.setGrid(gridVisible)
    vp.setRange(0.2, 5000)

    const root = new THREE.Group()
    const missingGroup = new THREE.Group()
    missingGroup.visible = showMissingBounds
    root.add(missingGroup)
    vp.scene.add(root)

    vpRef.current = vp
    setActiveVp(vp)
    texturesRef.current = new TextureStore(vp.renderer, 512)
    worldRootRef.current = root
    missingGroupRef.current = missingGroup
    meshCacheRef.current = new Map()
    nodeObjectRef.current = new Map()

    return () => {
      for (const promise of meshCacheRef.current.values()) {
        promise.then((parsed) => {
          parsed?.geometries.forEach((g) => g.dispose())
          parsed?.materials.forEach((m) => m.dispose())
        })
      }
      meshCacheRef.current.clear()
      nodeObjectRef.current.clear()
      texturesRef.current?.dispose()
      texturesRef.current = null
      vp.dispose()
      vpRef.current = null
      setActiveVp(null)
      worldRootRef.current = null
    }
  }, [selectedMapPath])

  useEffect(() => { vpRef.current?.setLighting(lighting) }, [lighting])
  useEffect(() => { vpRef.current?.setGrid(gridVisible) }, [gridVisible])
  useEffect(() => {
    if (missingGroupRef.current) missingGroupRef.current.visible = showMissingBounds
  }, [showMissingBounds])

  // Keyboard shortcuts shared across DEDUCER viewports
  useEffect(() => {
    const onKey = (e: KeyboardEvent) => {
      const vp = vpRef.current
      if (!vp || typing(e)) return
      cameraKey(
        e,
        vp.nav,
        () => {
          const obj = selectedCompId ? nodeObjectRef.current.get(selectedCompId) : worldRootRef.current
          if (obj) vp.frame(new THREE.Box3().setFromObject(obj))
        },
        () => {},
      )
    }
    addEventListener('keydown', onKey)
    return () => removeEventListener('keydown', onKey)
  }, [selectedCompId])

  // Lazy-stream meshes and instantiate components as pages arrive
  useEffect(() => {
    const vp = vpRef.current
    const root = worldRootRef.current
    const missingGroup = missingGroupRef.current
    const textures = texturesRef.current
    if (!vp || !root || !missingGroup || !textures || !pages.length) return

    let cancelled = false
    const ac = new AbortController()
    const newNodes = allRenderables.filter((n) => !nodeObjectRef.current.has(n.id))
    if (!newNodes.length) return

    const fallbackBoxGeom = new THREE.BoxGeometry(0.8, 0.8, 0.8)
    const missingLineMat = new THREE.LineBasicMaterial({ color: 0xf59e0b, transparent: true, opacity: 0.45 })

    async function materialize() {
      let addedCount = 0
      const batchSize = 8
      for (let i = 0; i < newNodes.length; i += batchSize) {
        if (cancelled || ac.signal.aborted) break
        const chunk = newNodes.slice(i, i + batchSize)
        await Promise.all(
          chunk.map(async (node) => {
            const mRef = node.meshId ? meshCatalogById.get(node.meshId) : undefined
            let parsed: ParsedWorldMesh | null = null
            if (mRef && mRef.state === 'readable') {
              let p = meshCacheRef.current.get(mRef.meshId)
              if (!p) {
                p = loadWorldMesh(mRef, selectedMapPath, textures!).catch(() => null)
                meshCacheRef.current.set(mRef.meshId, p)
              }
              parsed = await p
            }
            if (cancelled || ac.signal.aborted) return

            if (parsed && parsed.geometries.length) {
              const geom = parsed.geometries[0]
              const mats = parsed.materials
              if (node.instanceCount > 0 && node.instanceTransforms?.length) {
                const count = Math.floor(node.instanceTransforms.length / 10)
                const im = new THREE.InstancedMesh(geom, mats, count)
                const m = new THREE.Matrix4()
                const p = new THREE.Vector3()
                const q = new THREE.Quaternion()
                const s = new THREE.Vector3()
                for (let k = 0; k < count; k++) {
                  const o = k * 10
                  p.set(node.instanceTransforms[o], node.instanceTransforms[o + 1], node.instanceTransforms[o + 2])
                  q.set(node.instanceTransforms[o + 3], node.instanceTransforms[o + 4], node.instanceTransforms[o + 5], node.instanceTransforms[o + 6]).normalize()
                  s.set(node.instanceTransforms[o + 7], node.instanceTransforms[o + 8], node.instanceTransforms[o + 9])
                  m.compose(p, q, s)
                  im.setMatrixAt(k, m)
                }
                im.instanceMatrix.needsUpdate = true
                root!.add(im)
                nodeObjectRef.current.set(node.id, im)
              } else {
                const mesh = new THREE.Mesh(geom, mats)
                mesh.position.set(...node.position)
                mesh.quaternion.set(...node.rotation)
                mesh.scale.set(...node.scale)
                root!.add(mesh)
                nodeObjectRef.current.set(node.id, mesh)
              }
              addedCount++
            } else {
              // Unresolved / locked / non-mesh marker only shown when missing markers enabled
              const marker = new THREE.LineSegments(new THREE.EdgesGeometry(fallbackBoxGeom), missingLineMat)
              marker.position.set(...node.position)
              marker.quaternion.set(...node.rotation)
              marker.scale.set(...node.scale)
              missingGroup!.add(marker)
              nodeObjectRef.current.set(node.id, marker)
            }
          }),
        )
        if (!cancelled) {
          setLoadedMeshCount(nodeObjectRef.current.size)
          if (i === 0 && pages.length === 1) {
            const box = new THREE.Box3().setFromObject(root!)
            if (!box.isEmpty()) vp!.frame(box)
          }
        }
      }
      void addedCount
    }

    materialize()
    return () => {
      cancelled = true
      ac.abort()
    }
  }, [allRenderables, meshCatalogById, selectedMapPath, pages.length])

  const filteredRenderables = useMemo(() => {
    const q = treeSearch.trim().toLowerCase()
    if (!q) return allRenderables
    return allRenderables.filter((r) =>
      r.actorName.toLowerCase().includes(q) ||
      r.componentName.toLowerCase().includes(q) ||
      (r.meshId?.toLowerCase().includes(q) ?? false))
  }, [allRenderables, treeSearch])

  const selectedNode: WorldComponentNode | null = useMemo(
    () => allRenderables.find((r) => r.id === selectedCompId) ?? null,
    [allRenderables, selectedCompId],
  )
  const selectedMeshRef = selectedNode?.meshId ? meshCatalogById.get(selectedNode.meshId) : undefined

  const focusNode = (node: WorldComponentNode) => {
    setSelectedCompId(node.id)
    const obj = nodeObjectRef.current.get(node.id)
    const vp = vpRef.current
    if (obj && vp) {
      const box = new THREE.Box3().setFromObject(obj)
      if (!box.isEmpty()) vp.frame(box)
    }
  }

  return (
    <div className="flex h-full overflow-hidden">
      {/* Left: Map picker & Scene Hierarchy */}
      <aside className="flex w-80 shrink-0 flex-col border-r border-white/[.06] bg-panel/60">
        <div className="border-b border-white/[.06] p-3 space-y-2">
          <div className="flex items-center justify-between">
            <div className="flex items-center gap-1.5 font-semibold text-white">
              <Globe className="size-4 text-sky-400" />
              {t('ตัวสำรวจฉาก 3D (.umap)', 'World Scene Viewer')}
            </div>
            <label className="flex items-center gap-1 text-[11px] text-neutral-400 cursor-pointer">
              <input type="checkbox" checked={hideGenerated} onChange={(e) => setHideGenerated(e.target.checked)} />
              {t('ซ่อน Generated', 'Hide _Generated_')}
            </label>
          </div>
          <div className="relative">
            <Search className="pointer-events-none absolute left-2 top-2 size-3.5 text-neutral-500" />
            <input
              type="text"
              value={mapFilter}
              onChange={(e) => setMapFilter(e.target.value)}
              placeholder={t('ค้นหา .umap ...', 'Search .umap levels...')}
              className="w-full rounded-lg border border-white/[.08] bg-black/40 pl-7 pr-2 py-1 text-xs text-white outline-none"
            />
          </div>
          <select
            value={selectedMapPath}
            onChange={(e) => setSelectedMapPath(e.target.value)}
            className="w-full rounded-lg border border-white/[.08] bg-black/50 px-2 py-1.5 text-xs text-neutral-200"
          >
            {selectedMapPath && !filteredMaps.some((m) => m.sourcePath === selectedMapPath) && (
              <option value={selectedMapPath}>{selectedMapPath.split('/').pop()}</option>
            )}
            {filteredMaps.map((m) => (
              <option key={m.sourcePath} value={m.sourcePath}>
                {m.sourcePath.replace('SilverPalace/Content/', '')} ({bytes(m.sizeBytes)})
              </option>
            ))}
          </select>
        </div>

        {/* Hierarchy Search & List */}
        <div className="border-b border-white/[.06] p-2.5 space-y-1.5">
          <div className="flex items-center justify-between text-[11px] text-neutral-400">
            <span>{t('โครงสร้าง Scene', 'Scene Hierarchy')} ({num(allActors.length)} actors)</span>
            <span>{num(allRenderables.length)} / {num(latestMeta?.totalRenderables ?? 0)}</span>
          </div>
          <div className="relative">
            <Search className="pointer-events-none absolute left-2 top-1.5 size-3.5 text-neutral-500" />
            <input
              type="text"
              value={treeSearch}
              onChange={(e) => setTreeSearch(e.target.value)}
              placeholder={t('กรอง Actor / Component / Mesh...', 'Filter actors or meshes...')}
              className="w-full rounded border border-white/[.08] bg-black/30 pl-7 pr-2 py-1 text-xs text-white outline-none"
            />
          </div>
        </div>

        <div className="flex-1 overflow-y-auto p-1.5 space-y-0.5 text-xs">
          {filteredRenderables.map((r) => {
            const active = r.id === selectedCompId
            const meshSt = r.meshId ? meshCatalogById.get(r.meshId)?.state : undefined
            return (
              <button
                key={r.id}
                type="button"
                onClick={() => focusNode(r)}
                className={`w-full flex items-center justify-between gap-2 rounded-lg px-2 py-1.5 text-left ${
                  active ? 'bg-sky-500/20 text-white border border-sky-400/40' : 'text-neutral-300 hover:bg-white/[.05]'
                }`}
              >
                <div className="min-w-0">
                  <div className="font-medium truncate">{r.actorName}</div>
                  <div className="truncate text-[10px] text-neutral-500">
                    {r.componentName} · {r.instanceCount > 0 ? `${r.instanceCount}× ISM` : r.componentClass}
                  </div>
                </div>
                <span className={`shrink-0 size-2 rounded-full ${
                  meshSt === 'readable' ? 'bg-emerald-400' : meshSt === 'locked' ? 'bg-rose-400' : 'bg-amber-400/60'
                }`} />
              </button>
            )
          })}

          {latestMeta?.hasMore && (
            <button
              type="button"
              onClick={loadMoreRenderables}
              disabled={sceneLoading}
              className="w-full mt-2 flex items-center justify-center gap-1.5 rounded-lg border border-sky-400/30 bg-sky-500/10 py-1.5 text-xs text-sky-200 hover:bg-sky-500/20"
            >
              <PlusCircle className="size-3.5" />
              {sceneLoading ? t('กำลังโหลด...', 'Loading...') : t('โหลด Component เพิ่ม (+250)', 'Load Next 250 Components')}
            </button>
          )}
        </div>
      </aside>

      {/* Center: Fullscreen Three.js World Viewport */}
      <div className="relative flex-1 min-w-0 flex flex-col bg-neutral-950">
        <div className="flex flex-wrap items-center justify-between gap-2 border-b border-white/[.08] bg-neutral-900/90 px-3 py-1.5 text-[11px] text-neutral-200">
          <div className="flex items-center gap-2">
            {sceneLoading && <Spinner />}
            {latestMeta && (
              <>
                <span>{loadedMeshCount} / {num(latestMeta.totalRenderables)} nodes</span>
                <span>·</span>
                <span>{num(latestMeta.totalInstances)} ISM instances</span>
                {latestMeta.missingMeshRefs > 0 && (
                  <span className="rounded bg-amber-500/20 px-1.5 py-0.5 text-amber-200" title={t('จำนวน Mesh ที่ล็อก/ไม่พบในไฟล์ที่เปิดอยู่', 'Mesh references missing or encrypted')}>
                    {latestMeta.missingMeshRefs} missing mesh
                  </span>
                )}
              </>
            )}
          </div>
          <div className="flex items-center gap-1.5">
            <button
              type="button"
              onClick={() => setShowMissingBounds((x) => !x)}
              className="flex items-center gap-1 rounded px-1.5 py-0.5 hover:bg-white/[.1]"
              title={t('แสดงกรอบของ Node ที่ไม่มี Mesh', 'Toggle wireframe boxes for missing/locked meshes')}
            >
              {showMissingBounds ? <Eye className="size-3.5 text-amber-300" /> : <EyeOff className="size-3.5 text-neutral-500" />}
              {t('กรอบไม่ครบ', 'Bounds')}
            </button>
            <button
              type="button"
              onClick={() => setGridVisible((x) => !x)}
              className={`rounded px-1.5 py-0.5 ${gridVisible ? 'text-sky-300' : 'text-neutral-500'}`}
            >
              Grid
            </button>
            <select
              value={lighting}
              onChange={(e) => setLighting(e.target.value as Lighting)}
              className="rounded bg-neutral-950 border border-white/[.1] px-1.5 py-0.5 text-[11px] text-neutral-200"
            >
              <option value="studio">Studio</option>
              <option value="outdoor">Outdoor</option>
              <option value="soft">Soft</option>
              <option value="rim">Rim</option>
            </select>
          </div>
        </div>

        <div className="relative flex-1 min-h-0">
          {activeVp && (
            <CameraBar
              nav={activeVp.nav}
              lock="none"
              options={[]}
              onLock={() => {}}
              onFocus={() => {
                const obj = selectedCompId ? nodeObjectRef.current.get(selectedCompId) : worldRootRef.current
                if (obj && vpRef.current) vpRef.current.frame(new THREE.Box3().setFromObject(obj))
              }}
            />
          )}

          {sceneError && (
            <div className="absolute bottom-3 left-3 right-3 z-20 flex items-center gap-2 rounded-lg border border-rose-500/40 bg-rose-950/85 px-3 py-2 text-xs text-rose-100">
              <AlertTriangle className="size-4 shrink-0 text-rose-400" />
              {sceneError}
            </div>
          )}

          {latestMeta?.hasFastGeoContainer && (
            <div className="absolute bottom-3 left-3 z-10 rounded-lg border border-sky-500/30 bg-black/75 px-2.5 py-1 text-[11px] text-sky-200">
              SPFastGeoContainer present · rendering mounted StaticMesh &amp; InstancedStaticMesh exports
            </div>
          )}

          <div ref={hostRef} className="w-full h-full" />
        </div>
      </div>

      {/* Right: Actor & Component Inspector */}
      <aside className="w-80 shrink-0 border-l border-white/[.06] bg-panel/60 p-3 overflow-y-auto space-y-3 text-xs">
        <div className="flex items-center gap-1.5 font-semibold text-white">
          <Layers className="size-4 text-sky-400" />
          {t('รายละเอียด Actor', 'Actor Inspector')}
        </div>

        {selectedNode ? (
          <div className="space-y-3">
            <div className="rounded-lg border border-white/[.08] bg-white/[.02] p-2.5 space-y-1">
              <div className="font-semibold text-white break-words">{selectedNode.actorName}</div>
              <div className="text-[11px] text-sky-300">{selectedNode.actorClass}</div>
              <div className="text-[11px] text-neutral-400">{selectedNode.componentName} ({selectedNode.componentClass})</div>
            </div>

            <div className="space-y-1.5">
              <div className="font-medium text-neutral-300">{t('World Transform (เมตร)', 'World Transform (m)')}</div>
              <div className="rounded bg-black/40 p-2 font-mono text-[11px] space-y-1">
                <div>Pos: {selectedNode.position.map((v) => v.toFixed(3)).join(', ')}</div>
                <div>Rot(q): {selectedNode.rotation.map((v) => v.toFixed(3)).join(', ')}</div>
                <div>Scale: {selectedNode.scale.map((v) => v.toFixed(3)).join(', ')}</div>
              </div>
              <button
                type="button"
                onClick={() => focusNode(selectedNode)}
                className="w-full flex items-center justify-center gap-1 rounded border border-white/[.1] bg-white/[.04] py-1 hover:bg-white/[.08]"
              >
                <Crosshair className="size-3.5" />
                {t('โฟกัสกล้อง (F)', 'Focus Camera (F)')}
              </button>
            </div>

            <div className="space-y-1">
              <div className="font-medium text-neutral-300">{t('StaticMesh ที่อ้างอิง', 'StaticMesh Reference')}</div>
              {selectedMeshRef ? (
                <div className="rounded-lg border border-white/[.08] bg-white/[.02] p-2 space-y-1.5">
                  <div className="flex items-center justify-between gap-2">
                    <span className="flex items-center gap-1 font-medium text-neutral-200 truncate">
                      <Box className="size-3.5 shrink-0" />
                      {selectedMeshRef.meshId.split('/').pop()}
                    </span>
                    <span className={`rounded px-1.5 py-0.5 text-[10px] ${
                      selectedMeshRef.state === 'readable'
                        ? 'bg-emerald-500/20 text-emerald-200'
                        : 'bg-rose-500/20 text-rose-200'
                    }`}>
                      {selectedMeshRef.state}
                    </span>
                  </div>
                  <div className="font-mono text-[10px] text-neutral-400 break-all">{selectedMeshRef.filePath ?? selectedMeshRef.objectPath}</div>
                  {selectedMeshRef.filePath && (
                    <button
                      type="button"
                      onClick={() => go('library', { inspect: selectedMeshRef.filePath! })}
                      className="flex items-center gap-1 text-sky-300 hover:underline"
                    >
                      <ExternalLink className="size-3" />
                      {t('เปิด StaticMesh ใน Asset Inspector', 'Inspect StaticMesh')}
                    </button>
                  )}
                </div>
              ) : (
                <div className="text-neutral-500">{t('Component นี้ไม่ได้อ้างอิง StaticMesh', 'No StaticMesh bound.')}</div>
              )}
            </div>

            {selectedNode.instanceCount > 0 && (
              <div className="rounded bg-white/[.03] px-2.5 py-2">
                {t('จำนวน Instanced Instances:', 'Instanced Copies:')} <strong>{num(selectedNode.instanceCount)}</strong>
                {selectedNode.truncatedInstances > 0 && (
                  <div className="text-[11px] text-amber-300">
                    ({t(`แสดงผล ${num(selectedNode.instanceCount - selectedNode.truncatedInstances)} ชิ้นแรกเพื่อความลื่นไหล`, `Capped at first ${num(selectedNode.instanceCount - selectedNode.truncatedInstances)} for WebGL performance`)})
                  </div>
                )}
              </div>
            )}

            {selectedNode.overrideMaterials?.length ? (
              <div className="space-y-1">
                <div className="font-medium text-neutral-300">{t('Override Materials', 'Override Materials')}</div>
                {selectedNode.overrideMaterials.map((m, idx) => (
                  <div key={idx} className="flex items-center justify-between gap-2 rounded bg-white/[.03] px-2 py-1 font-mono text-[11px]">
                    <span className="truncate text-neutral-300">[{idx}] {m ?? 'null'}</span>
                    {m && (
                      <button
                        type="button"
                        onClick={() => go('library', { inspect: m })}
                        className="shrink-0 text-sky-300 hover:underline"
                      >
                        {t('ดู', 'Inspect')}
                      </button>
                    )}
                  </div>
                ))}
              </div>
            ) : null}
          </div>
        ) : (
          <div className="text-neutral-400 space-y-2">
            <p>{t('เลือก Actor หรือ Component จากรายการทางซ้ายเพื่อดูพิกัด 3D, StaticMesh และ Material overrides', 'Select an Actor/Component from the left hierarchy to inspect transform, mesh & materials.')}</p>
            {latestMeta && (
              <div className="rounded-lg border border-white/[.06] bg-white/[.02] p-2.5 space-y-1 font-mono text-[11px] text-neutral-400">
                <div>Map: {latestMeta.mapName}</div>
                <div>Size: {bytes(latestMeta.fileBytes)}</div>
                <div>Exports: {num(latestMeta.totalExports)}</div>
                <div>Actors: {num(latestMeta.totalActors)}</div>
                <div>Renderables: {num(latestMeta.totalRenderables)}</div>
              </div>
            )}
          </div>
        )}
      </aside>
    </div>
  )
}

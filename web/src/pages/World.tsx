import { useCallback, useEffect, useMemo, useRef, useState } from 'react'
import * as THREE from 'three'
import {
  AlertTriangle, Box, ChevronDown, ChevronRight, Compass, Crosshair, ExternalLink,
  Eye, EyeOff, Globe, Grid3X3, Layers, Maximize2, Minimize2, Search,
} from 'lucide-react'
import type { PageProps } from '@/App'
import { get, send, type WorldMapListResponse } from '@/lib/api'
import { go, useDebounced, useLoad } from '@/lib/hooks'
import { useLang } from '@/lib/lang'
import { bytes, errorText, num } from '@/lib/util'
import { Spinner } from '@/ui'
import { cameraKey, typing } from '@/viewer/navigator'
import { TextureStore } from '@/viewer/textures'
import { Viewport } from '@/viewer/viewport'
import { WorldSceneStreamer, type StreamedNodeRecord, type WorldLayerKey, type WorldStreamStats } from '@/viewer/world'

const LAYER_LABELS: Record<WorldLayerKey, [string, string]> = {
  terrain: ['ภูมิประเทศ / ถนน', 'Terrain & Roads'],
  buildings: ['อาคาร / โครงสร้าง', 'Buildings & Architecture'],
  vegetation: ['ต้นไม้ / พืชพรรณ', 'Trees & Vegetation'],
  props: ['พร็อพสิ่งแวดล้อม', 'Environment Props'],
  other: ['วัตถุอื่น ๆ', 'Other Actors'],
}

export default function World({ params }: PageProps) {
  const { t } = useLang()
  const initialPath = params.get('path') || ''
  const [selectedMapPath, setSelectedMapPath] = useState(initialPath)
  const [ueBusy, setUeBusy] = useState(false)
  const [ueMsg, setUeMsg] = useState<{ text: string; error?: boolean } | null>(null)
  const [mapFilter, setMapFilter] = useState('')
  const [mapCategory, setMapCategory] = useState('')
  const [includeGenerated, setIncludeGenerated] = useState(false)
  const debouncedMapFilter = useDebounced(mapFilter, 220)

  const [explorerTab, setExplorerTab] = useState<'maps' | 'hierarchy'>('maps')
  const [treeSearch, setTreeSearch] = useState('')
  const [expandedLayers, setExpandedLayers] = useState<Record<string, boolean>>({
    buildings: true, terrain: true, props: true, vegetation: false, other: false,
  })
  const [layerVis, setLayerVis] = useState<Record<WorldLayerKey, boolean>>({
    terrain: true, buildings: true, props: true, vegetation: true, other: true,
  })
  const [showHlod, setShowHlod] = useState(true)
  const [showMissingBounds, setShowMissingBounds] = useState(false)
  const [hiddenNodeKeys, setHiddenNodeKeys] = useState<Set<string>>(new Set())

  const [renderMode, setRenderMode] = useState<'lit' | 'unlit' | 'wireframe'>('lit')
  const [projMode, setProjMode] = useState<'perspective' | 'ortho'>('perspective')
  const [gridVisible, setGridVisible] = useState(true)
  const [axesVisible, setAxesVisible] = useState(true)
  const [autoStream, setAutoStream] = useState(true)
  const [fullscreen, setFullscreen] = useState(false)

  const [selectedNodeKey, setSelectedNodeKey] = useState('')
  const [stats, setStats] = useState<WorldStreamStats | null>(null)
  const [sceneError, setSceneError] = useState<string | null>(null)
  const [nodeVersion, setNodeVersion] = useState(0)

  useEffect(() => {
    const p = params.get('path') || ''
    if (p && p !== selectedMapPath) setSelectedMapPath(p)
  }, [params])

  const mapsQuery = useLoad(
    (signal) => get<WorldMapListResponse>('world/maps', {
      q: debouncedMapFilter,
      category: mapCategory,
      includeGenerated: includeGenerated ? '1' : '0',
      limit: 150,
    }, signal),
    [debouncedMapFilter, mapCategory, includeGenerated],
  )

  useEffect(() => {
    if (!selectedMapPath && mapsQuery.data?.items.length) {
      const ow = mapsQuery.data.items.find((m) => m.path.endsWith('/SP_OW_Main.umap'))
      setSelectedMapPath((ow ?? mapsQuery.data.items[0]).path)
    }
  }, [mapsQuery.data, selectedMapPath])

  const hostRef = useRef<HTMLDivElement>(null)
  const vpRef = useRef<Viewport | null>(null)
  const texturesRef = useRef<TextureStore | null>(null)
  const streamerRef = useRef<WorldSceneStreamer | null>(null)
  const axesRef = useRef<THREE.AxesHelper | null>(null)
  const selHelperRef = useRef<THREE.BoxHelper | null>(null)
  const orthoCamRef = useRef<THREE.OrthographicCamera | null>(null)
  const framedOnceRef = useRef(false)
  const lastStreamTargetRef = useRef(new THREE.Vector3())

  // Initialize Viewport once per mount
  useEffect(() => {
    const host = hostRef.current
    if (!host) return
    const vp = new Viewport(host)
    vp.setLighting('outdoor')
    vp.renderer.setClearColor(0x1b2230, 1)
    vp.setGrid(true)
    vp.setRange(0.2, 6000)

    const axes = new THREE.AxesHelper(4)
    axes.position.set(0, 0.02, 0)
    vp.scene.add(axes)
    axesRef.current = axes

    const textures = new TextureStore(vp.renderer, 512)
    const streamer = new WorldSceneStreamer(textures, (nextStats) => {
      setStats(nextStats)
      setNodeVersion((v) => v + 1)
    })
    vp.scene.add(streamer.root)
    ;(window as unknown as { deducerWorld?: unknown }).deducerWorld = { vp, streamer } // for the selftest scripts

    let cullAccum = 0
    const lastCullPos = new THREE.Vector3()
    const lastCullDir = new THREE.Vector3(0, 0, -1)
    const curDir = new THREE.Vector3()
    const lastStreamDir = new THREE.Vector3(0, 0, -1)
    vp.onFrame = (delta) => {
      cullAccum += delta
      vp.camera.getWorldDirection(curDir)
      if (
        cullAccum >= 0.4
        || vp.camera.position.distanceToSquared(lastCullPos) > 0.25
        || curDir.dot(lastCullDir) < 0.9994
      ) {
        cullAccum = 0
        lastCullPos.copy(vp.camera.position)
        lastCullDir.copy(curDir)
        streamer.updateCulling(vp.camera.position, 1600, undefined, vp.camera, vp.renderer.shadowMap.enabled)
        if (
          autoStream
          && (vp.orbit.target.distanceToSquared(lastStreamTargetRef.current) > 80 * 80 || curDir.dot(lastStreamDir) < 0.82)
        ) {
          lastStreamTargetRef.current.copy(vp.orbit.target)
          lastStreamDir.copy(curDir)
          void streamer.streamAround(vp.orbit.target, 80, vp.camera)
        }
      }
      if (selHelperRef.current && selHelperRef.current.visible) {
        selHelperRef.current.update()
      }
    }

    vpRef.current = vp
    texturesRef.current = textures
    streamerRef.current = streamer

    return () => {
      if (selHelperRef.current) {
        vp.scene.remove(selHelperRef.current)
        selHelperRef.current.dispose()
        selHelperRef.current = null
      }
      vp.scene.remove(streamer.root)
      streamer.dispose()
      textures.dispose()
      vp.dispose()
      vpRef.current = null
      texturesRef.current = null
      streamerRef.current = null
    }
  }, [])

  // Load selected map into streamer
  useEffect(() => {
    const streamer = streamerRef.current
    if (!streamer || !selectedMapPath) return
    setSelectedNodeKey('')
    setHiddenNodeKeys(new Set())
    setSceneError(null)
    framedOnceRef.current = false
    if (selHelperRef.current) selHelperRef.current.visible = false

    streamer.loadMap(selectedMapPath, {
      maxInitialDetailCells: 800,
      maxSublevels: 40,
      includeHlod: true, // load the far ring always; the toggle only hides it
    }).catch((err) => {
      // A map replaced by another one (or by a second effect run) aborts its load: that is not an error to show.
      if ((err as { name?: string } | null)?.name === 'AbortError') return
      setSceneError(err instanceof Error ? err.message : String(err))
    })
  }, [selectedMapPath])

  // Frame initial loaded world geometry once WP cells or sublevels have populated the focus cluster
  useEffect(() => {
    const vp = vpRef.current
    const streamer = streamerRef.current
    if (!vp || !streamer || framedOnceRef.current || !stats || stats.renderables === 0) return
    const isWp = (stats.overview?.cells.length ?? 0) > 0
    if (isWp && stats.streamedCells < 6 && stats.loading) return

    const focus = stats.overview?.recommendedFocus
      ? new THREE.Vector3(stats.overview.recommendedFocus[0], stats.overview.recommendedFocus[1], stats.overview.recommendedFocus[2])
      : null

    if (isWp && focus) {
      // Open World: look down on the streets around the focus like a player camera would, instead of fitting a
      // box that km-long vista meshes (cliffs, sky ribbons) blow up. Cell centres sit at Y=0, so take the
      // ground height from the buildings/terrain actually streamed near the focus.
      const heights: number[] = []
      for (const rec of streamer.nodeRecords.values()) {
        if (!rec.meshRef || rec.isHlod || (rec.layer !== 'terrain' && rec.layer !== 'buildings')) continue
        const p = rec.node.position
        if (Math.hypot(p[0] - focus.x, p[2] - focus.z) < 150) heights.push(p[1])
      }
      if (heights.length < 20 && stats.loading) return
      heights.sort((x, y) => x - y)
      const ground = heights.length ? heights[Math.floor(heights.length * 0.25)] : focus.y
      const target = new THREE.Vector3(focus.x, ground, focus.z)
      framedOnceRef.current = true
      vp.setRange(0.5, 8000)
      vp.camera.position.copy(target).add(new THREE.Vector3(28, 34, 44)) // ~65 m away: street scale, not a map overview
      vp.orbit.target.copy(target)
      vp.orbit.update()
      vp.nav.setHome()
      lastStreamTargetRef.current.copy(target)
      streamer.updateCulling(vp.camera.position, 2400, undefined, vp.camera, vp.renderer.shadowMap.enabled)
      return
    }

    const box = new THREE.Box3()
    const tmpBox = new THREE.Box3()
    const tmpCenter = new THREE.Vector3()
    for (const [, rec] of streamer.nodeRecords) {
      if (!rec.meshRef) continue
      rec.object.visible = true
      tmpBox.setFromObject(rec.object)
      if (tmpBox.isEmpty()) continue
      tmpBox.getCenter(tmpCenter)
      // Ignore extreme outlier skyboxes/splines (> 1200 m from focus or > 1500 m wide) when computing initial framing
      const sizeLen = tmpBox.getSize(new THREE.Vector3()).length()
      if (sizeLen > 1200) continue
      if (focus && tmpCenter.distanceTo(focus) > 900) continue
      box.union(tmpBox)
    }
    if (box.isEmpty()) {
      for (const [, rec] of streamer.nodeRecords) {
        if (rec.meshRef) box.expandByObject(rec.object)
      }
    }
    if (!box.isEmpty()) {
      framedOnceRef.current = true
      vp.frame(box)
      lastStreamTargetRef.current.copy(vp.orbit.target)
      streamer.updateCulling(vp.camera.position, 2400, undefined, vp.camera, vp.renderer.shadowMap.enabled)
    }
  }, [stats?.renderables, stats?.streamedCells, stats?.loading])

  // Sync render modes, projection, and helpers
  useEffect(() => {
    const vp = vpRef.current
    const streamer = streamerRef.current
    if (!vp || !streamer) return
    vp.setLighting(renderMode === 'unlit' ? 'flat' : 'outdoor')
    streamer.setWireframe(renderMode === 'wireframe')
  }, [renderMode])

  useEffect(() => { vpRef.current?.setGrid(gridVisible) }, [gridVisible])
  useEffect(() => { if (axesRef.current) axesRef.current.visible = axesVisible }, [axesVisible])
  useEffect(() => { streamerRef.current?.setHlodVisible(showHlod) }, [showHlod])
  useEffect(() => { streamerRef.current?.setMissingVisible(showMissingBounds) }, [showMissingBounds])
  useEffect(() => {
    const s = streamerRef.current
    if (!s) return
    for (const k of Object.keys(layerVis) as WorldLayerKey[]) s.setLayerVisible(k, layerVis[k])
  }, [layerVis])

  useEffect(() => {
    const vp = vpRef.current
    const host = hostRef.current
    if (!vp || !host) return
    if (projMode === 'perspective') {
      vp.activeCamera = null
      return
    }
    const aspect = (host.clientWidth || 1) / (host.clientHeight || 1)
    const dist = vp.camera.position.distanceTo(vp.orbit.target)
    const halfH = Math.max(5, dist * Math.tan(THREE.MathUtils.degToRad(vp.camera.fov * 0.5)))
    const ortho = orthoCamRef.current ?? new THREE.OrthographicCamera(-halfH * aspect, halfH * aspect, halfH, -halfH, -5000, 10000)
    ortho.left = -halfH * aspect
    ortho.right = halfH * aspect
    ortho.top = halfH
    ortho.bottom = -halfH
    ortho.position.copy(vp.camera.position)
    ortho.quaternion.copy(vp.camera.quaternion)
    ortho.updateProjectionMatrix()
    orthoCamRef.current = ortho
    vp.activeCamera = ortho as unknown as THREE.PerspectiveCamera
  }, [projMode])

  // Selection highlight
  useEffect(() => {
    const vp = vpRef.current
    const streamer = streamerRef.current
    if (!vp || !streamer) return
    const rec = selectedNodeKey ? streamer.nodeRecords.get(selectedNodeKey) : null
    if (!rec) {
      if (selHelperRef.current) selHelperRef.current.visible = false
      return
    }
    if (!selHelperRef.current) {
      selHelperRef.current = new THREE.BoxHelper(rec.object, 0x38bdf8)
      vp.scene.add(selHelperRef.current)
    } else {
      selHelperRef.current.setFromObject(rec.object)
      selHelperRef.current.visible = true
    }
  }, [selectedNodeKey, nodeVersion])

  const frameAll = useCallback(() => {
    const vp = vpRef.current
    const streamer = streamerRef.current
    if (!vp || !streamer) return
    const box = new THREE.Box3().setFromObject(streamer.root)
    if (!box.isEmpty()) vp.frame(box)
  }, [])

  const frameSelected = useCallback((key = selectedNodeKey) => {
    const vp = vpRef.current
    const streamer = streamerRef.current
    if (!vp || !streamer || !key) return
    const rec = streamer.nodeRecords.get(key)
    if (!rec) return
    const box = new THREE.Box3().setFromObject(rec.object)
    if (!box.isEmpty()) vp.frame(box)
  }, [selectedNodeKey])

  useEffect(() => {
    const onKey = (e: KeyboardEvent) => {
      const vp = vpRef.current
      if (!vp || typing(e)) return
      cameraKey(e, vp.nav, () => (selectedNodeKey ? frameSelected(selectedNodeKey) : frameAll()), () => {})
    }
    addEventListener('keydown', onKey)
    return () => removeEventListener('keydown', onKey)
  }, [selectedNodeKey, frameAll, frameSelected])

  const allNodeEntries = useMemo(() => {
    const streamer = streamerRef.current
    if (!streamer) return [] as [string, StreamedNodeRecord][]
    const q = treeSearch.trim().toLowerCase()
    const out: [string, StreamedNodeRecord][] = []
    for (const [k, rec] of streamer.nodeRecords) {
      if (!q || rec.node.componentName.toLowerCase().includes(q) || rec.node.actorName.toLowerCase().includes(q) || (rec.meshRef?.objectPath ?? '').toLowerCase().includes(q)) {
        out.push([k, rec])
      }
      if (out.length >= 600) break
    }
    return out
  }, [nodeVersion, treeSearch])

  const groupedByLayer = useMemo(() => {
    const groups: Record<WorldLayerKey, [string, StreamedNodeRecord][]> = {
      terrain: [], buildings: [], vegetation: [], props: [], other: [],
    }
    for (const entry of allNodeEntries) groups[entry[1].layer].push(entry)
    return groups
  }, [allNodeEntries])

  const selectedRecord = selectedNodeKey ? streamerRef.current?.nodeRecords.get(selectedNodeKey) ?? null : null

  const toggleNodeVis = (key: string) => {
    const rec = streamerRef.current?.nodeRecords.get(key)
    if (!rec) return
    const nextHidden = !hiddenNodeKeys.has(key)
    rec.object.userData.userHidden = nextHidden
    rec.object.visible = !nextHidden
    setHiddenNodeKeys((prev) => {
      const copy = new Set(prev)
      if (nextHidden) copy.add(key)
      else copy.delete(key)
      return copy
    })
  }

  return (
    <div className="flex h-full min-h-0 flex-col bg-neutral-950 text-xs">
      {/* Main 3-Pane Workspace */}
      <div className="flex min-h-0 flex-1 overflow-hidden">
        {/* LEFT — Scene Explorer */}
        {!fullscreen && (
          <aside className="flex w-76 shrink-0 flex-col border-r border-white/[.08] bg-neutral-900/55">
            <div className="flex items-center justify-between border-b border-white/[.08] px-3 py-2">
              <div className="flex items-center gap-1.5 font-semibold text-neutral-100">
                <Globe className="size-4 text-sky-400" />
                <span>{t('Scene Explorer', 'Scene Explorer')}</span>
              </div>
              <div className="flex rounded bg-neutral-800/80 p-0.5 text-[11px]">
                <button
                  type="button"
                  onClick={() => setExplorerTab('maps')}
                  className={`rounded px-2 py-0.5 ${explorerTab === 'maps' ? 'bg-sky-500/25 text-sky-200' : 'text-neutral-400 hover:text-neutral-200'}`}
                >
                  {t('แผนที่', 'Maps')}
                </button>
                <button
                  type="button"
                  onClick={() => setExplorerTab('hierarchy')}
                  className={`rounded px-2 py-0.5 ${explorerTab === 'hierarchy' ? 'bg-sky-500/25 text-sky-200' : 'text-neutral-400 hover:text-neutral-200'}`}
                >
                  {t('โครงสร้างฉาก', 'Hierarchy')}
                </button>
              </div>
            </div>

            {explorerTab === 'maps' ? (
              <div className="flex min-h-0 flex-1 flex-col">
                <div className="space-y-1.5 border-b border-white/[.06] p-2">
                  <div className="flex items-center gap-1.5 rounded border border-white/[.1] bg-black/40 px-2 py-1">
                    <Search className="size-3.5 text-neutral-400" />
                    <input
                      value={mapFilter}
                      onChange={(e) => setMapFilter(e.target.value)}
                      placeholder={t('ค้นหาแผนที่ (.umap)...', 'Search maps (.umap)...')}
                      className="w-full bg-transparent text-xs outline-none placeholder:text-neutral-500"
                    />
                  </div>
                  <div className="flex items-center gap-1.5">
                    <select
                      value={mapCategory}
                      onChange={(e) => setMapCategory(e.target.value)}
                      className="min-w-0 flex-1 rounded border border-white/[.1] bg-neutral-900 px-2 py-1 text-[11px] text-neutral-200 outline-none"
                    >
                      <option value="">{t('ทุกหมวดหมู่', 'All Categories')} ({num(mapsQuery.data?.totalAllMaps ?? 0)})</option>
                      {(mapsQuery.data?.categories ?? []).map((c) => (
                        <option key={c.name} value={c.name}>{c.name} ({num(c.count)})</option>
                      ))}
                    </select>
                    <label className="flex shrink-0 items-center gap-1 text-[10px] text-neutral-400">
                      <input type="checkbox" checked={includeGenerated} onChange={(e) => setIncludeGenerated(e.target.checked)} />
                      {t('เซลล์ย่อย', 'Cells')}
                    </label>
                  </div>
                </div>
                <div className="min-h-0 flex-1 overflow-y-auto divide-y divide-white/[.04]">
                  {mapsQuery.loading ? (
                    <div className="flex items-center justify-center py-8"><Spinner /></div>
                  ) : (mapsQuery.data?.items ?? []).map((m) => {
                    const active = m.path === selectedMapPath
                    return (
                      <button
                        key={m.path}
                        type="button"
                        onClick={() => setSelectedMapPath(m.path)}
                        className={`flex w-full flex-col items-start px-3 py-1.5 text-left hover:bg-white/[.05] ${active ? 'bg-sky-500/15 text-sky-200' : 'text-neutral-300'}`}
                      >
                        <div className="flex w-full items-center justify-between gap-1">
                          <span className="truncate font-medium">{m.name}</span>
                          <span className="shrink-0 rounded bg-white/[.06] px-1.5 py-0.5 text-[9px] text-neutral-400">{m.category}</span>
                        </div>
                        <div className="flex w-full items-center justify-between text-[10px] text-neutral-500">
                          <span className="truncate">{m.path}</span>
                          <span className="ml-1 shrink-0 font-mono">
                            {m.generatedCellCount > 0 ? `${num(m.generatedCellCount)} cells · ` : ''}{bytes(m.sizeBytes)}
                          </span>
                        </div>
                      </button>
                    )
                  })}
                </div>
              </div>
            ) : (
              <div className="flex min-h-0 flex-1 flex-col">
                <div className="space-y-1.5 border-b border-white/[.06] p-2">
                  <div className="flex items-center gap-1.5 rounded border border-white/[.1] bg-black/40 px-2 py-1">
                    <Search className="size-3.5 text-neutral-400" />
                    <input
                      value={treeSearch}
                      onChange={(e) => setTreeSearch(e.target.value)}
                      placeholder={t('กรอง Actor / Mesh...', 'Filter actors / meshes...')}
                      className="w-full bg-transparent text-xs outline-none placeholder:text-neutral-500"
                    />
                  </div>
                  <div className="flex flex-wrap gap-2 text-[10px] text-neutral-300">
                    <label className="flex items-center gap-1">
                      <input type="checkbox" checked={showHlod} onChange={(e) => setShowHlod(e.target.checked)} />
                      HLOD
                    </label>
                    <label className="flex items-center gap-1">
                      <input type="checkbox" checked={showMissingBounds} onChange={(e) => setShowMissingBounds(e.target.checked)} />
                      {t('ขอบเขตที่ขาด', 'Missing Bounds')}
                    </label>
                  </div>
                </div>
                <div className="min-h-0 flex-1 overflow-y-auto p-1.5 space-y-1">
                  {(Object.keys(LAYER_LABELS) as WorldLayerKey[]).map((lk) => {
                    const list = groupedByLayer[lk]
                    const open = !!expandedLayers[lk]
                    return (
                      <div key={lk} className="rounded border border-white/[.05] bg-black/25">
                        <div className="flex items-center gap-1 px-2 py-1">
                          <button
                            type="button"
                            onClick={() => setExpandedLayers((p) => ({ ...p, [lk]: !p[lk] }))}
                            className="text-neutral-400 hover:text-white"
                          >
                            {open ? <ChevronDown className="size-3.5" /> : <ChevronRight className="size-3.5" />}
                          </button>
                          <span className="flex-1 truncate font-medium text-neutral-200">{t(LAYER_LABELS[lk][0], LAYER_LABELS[lk][1])}</span>
                          <span className="font-mono text-[10px] text-neutral-500">{num(list.length)}</span>
                          <button
                            type="button"
                            onClick={() => setLayerVis((p) => ({ ...p, [lk]: !p[lk] }))}
                            className="text-neutral-400 hover:text-white"
                            title={t('ซ่อน/แสดงเลเยอร์', 'Toggle layer visibility')}
                          >
                            {layerVis[lk] ? <Eye className="size-3.5" /> : <EyeOff className="size-3.5 text-neutral-600" />}
                          </button>
                        </div>
                        {open && list.length > 0 && (
                          <div className="max-h-48 overflow-y-auto border-t border-white/[.04] divide-y divide-white/[.03]">
                            {list.map(([key, rec]) => {
                              const selected = key === selectedNodeKey
                              const hidden = hiddenNodeKeys.has(key)
                              return (
                                <div
                                  key={key}
                                  className={`flex items-center gap-1 px-2 py-1 ${selected ? 'bg-sky-500/20 text-sky-200' : 'text-neutral-300 hover:bg-white/[.04]'}`}
                                >
                                  <button
                                    type="button"
                                    onClick={() => setSelectedNodeKey(key)}
                                    onDoubleClick={() => { setSelectedNodeKey(key); frameSelected(key) }}
                                    className="min-w-0 flex-1 truncate text-left"
                                    title={`${rec.node.actorName} · ${rec.node.componentName}`}
                                  >
                                    <div className="truncate text-[11px]">{rec.node.componentName}</div>
                                    <div className="truncate text-[9px] text-neutral-500">{rec.node.actorName}{rec.node.instanceCount > 0 ? ` · ${rec.node.instanceCount}x` : ''}</div>
                                  </button>
                                  <button type="button" onClick={() => toggleNodeVis(key)} className="text-neutral-400 hover:text-white">
                                    {hidden ? <EyeOff className="size-3 text-neutral-600" /> : <Eye className="size-3" />}
                                  </button>
                                </div>
                              )
                            })}
                          </div>
                        )}
                      </div>
                    )
                  })}
                </div>
              </div>
            )}
          </aside>
        )}

        {/* CENTER — 3D Viewport */}
        <main className="relative flex min-w-0 flex-1 flex-col bg-black">
          <div className="flex flex-wrap items-center justify-between gap-2 border-b border-white/[.08] bg-neutral-900/75 px-3 py-1.5">
            <div className="flex min-w-0 items-center gap-2">
              <Layers className="size-4 shrink-0 text-sky-400" />
              <span className="truncate font-semibold text-neutral-100">{stats?.overview?.mapName || selectedMapPath || 'World Scene'}</span>
              {stats?.overview?.category && <span className="rounded bg-white/[.07] px-1.5 py-0.5 text-[10px] text-neutral-300">{stats.overview.category}</span>}
              {stats?.overview?.hasWorldPartition && <span className="rounded bg-sky-500/15 px-1.5 py-0.5 text-[10px] text-sky-300">World Partition</span>}
              {stats?.overview?.hasFastGeoContainer && <span className="rounded bg-emerald-500/15 px-1.5 py-0.5 text-[10px] text-emerald-300">SPFastGeo</span>}
            </div>

            <div className="flex flex-wrap items-center gap-1">
              {(['lit', 'unlit', 'wireframe'] as const).map((m) => (
                <button
                  key={m}
                  type="button"
                  onClick={() => setRenderMode(m)}
                  className={`rounded px-2 py-0.5 text-[11px] capitalize ${renderMode === m ? 'bg-white text-neutral-950 font-medium' : 'text-neutral-300 hover:bg-white/[.08]'}`}
                >
                  {m}
                </button>
              ))}
              <span className="mx-1 h-4 w-px bg-white/[.1]" />
              <button
                type="button"
                onClick={() => setProjMode((p) => (p === 'perspective' ? 'ortho' : 'perspective'))}
                className="rounded border border-white/[.1] px-2 py-0.5 text-[11px] text-neutral-200 hover:bg-white/[.08]"
              >
                {projMode === 'perspective' ? 'Persp' : 'Ortho'}
              </button>
              <button
                type="button"
                onClick={() => setGridVisible((g) => !g)}
                className={`rounded p-1 ${gridVisible ? 'bg-white/[.12] text-white' : 'text-neutral-400 hover:bg-white/[.06]'}`}
                title="Grid"
              >
                <Grid3X3 className="size-3.5" />
              </button>
              <button
                type="button"
                onClick={() => setAxesVisible((a) => !a)}
                className={`rounded p-1 ${axesVisible ? 'bg-white/[.12] text-white' : 'text-neutral-400 hover:bg-white/[.06]'}`}
                title="Axes"
              >
                <Compass className="size-3.5" />
              </button>
              <button
                type="button"
                onClick={frameAll}
                className="flex items-center gap-1 rounded border border-white/[.1] px-2 py-0.5 text-[11px] text-neutral-200 hover:bg-white/[.08]"
              >
                <Crosshair className="size-3" /> {t('จัดเฟรมทั้งหมด', 'Frame All')}
              </button>
              {selectedMapPath && (
                <button
                  type="button"
                  disabled={ueBusy}
                  onClick={async () => {
                    if (ueBusy) return
                    setUeBusy(true)
                    setUeMsg({ text: t('กำลังส่งแมพไปยัง UE 5.4...', 'Building UE 5.4 scene...') })
                    try {
                      const res = await send<{ success: boolean; summary?: string; error?: string }>('POST', 'engine/native-render', { assetPath: selectedMapPath, kind: 'world', backendId: 'unreal-native', ringCount: 3, halfExtentMeters: 128, requireLiveRender: true, openInEditor: true })
                      setUeMsg(res.success ? { text: res.summary ?? 'UE 5.4 OK' } : { text: res.error ?? 'UE 5.4 Failed', error: true })
                    } catch (err) {
                      setUeMsg({ text: errorText(err), error: true })
                    } finally {
                      setUeBusy(false)
                    }
                  }}
                  className="flex items-center gap-1 rounded border border-emerald-500/40 bg-emerald-500/15 px-2 py-0.5 text-[11px] text-emerald-200 hover:bg-emerald-500/25 disabled:opacity-50"
                  title={t('ส่งแมพหลาย cell ไปเปิดใน Unreal Engine 5.4 จริง', 'Export multi-cell map and open in Unreal Engine 5.4')}
                >
                  <Layers className="size-3" /> {ueBusy ? t('กำลังทำงาน...', 'Working...') : t('เปิดใน UE 5.4 (ทดลอง)', 'Open in UE 5.4 (Experimental)')}
                </button>
              )}
              {ueMsg && (
                <span className={`max-w-64 truncate text-[11px] ${ueMsg.error ? 'text-rose-300' : 'text-emerald-300'}`} title={ueMsg.text}>
                  {ueMsg.text}
                </span>
              )}
              {selectedNodeKey && (
                <button
                  type="button"
                  onClick={() => frameSelected(selectedNodeKey)}
                  className="rounded border border-sky-400/40 bg-sky-500/15 px-2 py-0.5 text-[11px] text-sky-200 hover:bg-sky-500/25"
                >
                  {t('โฟกัสที่เลือก', 'Frame Selected')}
                </button>
              )}
              <button
                type="button"
                onClick={() => setAutoStream((s) => !s)}
                className={`rounded border px-2 py-0.5 text-[11px] ${autoStream ? 'border-emerald-400/40 bg-emerald-500/15 text-emerald-200' : 'border-white/[.1] text-neutral-400'}`}
              >
                {autoStream ? 'Auto-Stream ON' : 'Auto-Stream OFF'}
              </button>
              <button
                type="button"
                onClick={() => setFullscreen((f) => !f)}
                className="rounded border border-white/[.1] p-1 text-neutral-200 hover:bg-white/[.08]"
                title={fullscreen ? 'Exit Fullscreen' : 'Fullscreen'}
              >
                {fullscreen ? <Minimize2 className="size-3.5" /> : <Maximize2 className="size-3.5" />}
              </button>
            </div>
          </div>

          <div ref={hostRef} className="relative min-h-0 flex-1" />

          {sceneError && (
            <div className="absolute left-3 top-12 z-20 flex items-center gap-2 rounded border border-rose-500/40 bg-rose-950/90 px-3 py-1.5 text-rose-200">
              <AlertTriangle className="size-4 shrink-0" />
              <span>{sceneError}</span>
            </div>
          )}

          <div className="pointer-events-none absolute bottom-3 left-3 rounded bg-black/65 px-2.5 py-1 text-[10px] text-neutral-300 backdrop-blur-sm">
            Orbit: LMB · Pan: MMB/RMB · Fly: RMB + WASD/QE (Shift = Fast) · F: Frame
          </div>
        </main>

        {/* RIGHT — Details Inspector */}
        {!fullscreen && (
          <aside className="flex w-76 shrink-0 flex-col border-l border-white/[.08] bg-neutral-900/55">
            <div className="flex items-center gap-1.5 border-b border-white/[.08] px-3 py-2 font-semibold text-neutral-100">
              <Box className="size-4 text-sky-400" />
              <span>{t('Details Inspector', 'Details Inspector')}</span>
            </div>
            <div className="min-h-0 flex-1 overflow-y-auto p-3 space-y-3 text-[11px]">
              {selectedRecord ? (
                <>
                  <div>
                    <div className="font-semibold text-white">{selectedRecord.node.componentName}</div>
                    <div className="text-neutral-400">{selectedRecord.node.actorName} ({selectedRecord.node.componentClass})</div>
                    {selectedRecord.node.sourceTag && (
                      <span className="mt-1 inline-block rounded bg-white/[.08] px-1.5 py-0.5 text-[10px] text-sky-300">
                        {selectedRecord.node.sourceTag}
                      </span>
                    )}
                  </div>

                  <div className="space-y-1 rounded border border-white/[.06] bg-black/35 p-2">
                    <div className="font-medium text-neutral-300">Transform (World / Three.js m)</div>
                    <div className="font-mono text-[10px] text-neutral-400">
                      Loc: {selectedRecord.node.position.map((v) => v.toFixed(2)).join(', ')}
                    </div>
                    <div className="font-mono text-[10px] text-neutral-400">
                      Rot: {selectedRecord.node.rotation.map((v) => v.toFixed(3)).join(', ')}
                    </div>
                    <div className="font-mono text-[10px] text-neutral-400">
                      Scl: {selectedRecord.node.scale.map((v) => v.toFixed(2)).join(', ')}
                    </div>
                  </div>

                  <div className="space-y-1 rounded border border-white/[.06] bg-black/35 p-2">
                    <div className="font-medium text-neutral-300">Geometry & Provenance</div>
                    <div className="text-neutral-400">Vertices: {num(selectedRecord.vertexCount)} · Triangles: {num(selectedRecord.triangleCount)}</div>
                    {selectedRecord.node.instanceCount > 0 && (
                      <div className="text-emerald-300">Instances: {num(selectedRecord.node.instanceCount)}</div>
                    )}
                    <div className="break-all font-mono text-[10px] text-neutral-400">
                      Source Map: {selectedRecord.sourceMapPath}
                    </div>
                    {selectedRecord.meshRef?.containerName && (
                      <div className="break-all font-mono text-[10px] text-neutral-400">
                        Container: {selectedRecord.meshRef.containerName}
                      </div>
                    )}
                    {selectedRecord.meshRef?.filePath && (
                      <button
                        type="button"
                        onClick={() => go('files', { path: selectedRecord.meshRef!.filePath! })}
                        className="mt-1 inline-flex items-center gap-1 text-sky-300 hover:underline"
                      >
                        <ExternalLink className="size-3" /> {selectedRecord.meshRef.filePath}
                      </button>
                    )}
                    {selectedRecord.meshRef && selectedRecord.meshRef.state !== 'readable' && (
                      <div className="mt-1 rounded bg-amber-500/15 px-2 py-1 text-amber-300">
                        Missing Dependency: {selectedRecord.meshRef.state} ({selectedRecord.meshRef.objectPath})
                      </div>
                    )}
                  </div>

                  {selectedRecord.node.overrideMaterials?.some(Boolean) && (
                    <div className="space-y-1 rounded border border-white/[.06] bg-black/35 p-2">
                      <div className="font-medium text-neutral-300">Override Materials</div>
                      {selectedRecord.node.overrideMaterials.map((om, idx) => om && (
                        <button
                          key={idx}
                          type="button"
                          onClick={() => go('files', { path: om })}
                          className="block w-full truncate text-left font-mono text-[10px] text-sky-300 hover:underline"
                        >
                          [{idx}] {om}
                        </button>
                      ))}
                    </div>
                  )}
                </>
              ) : (
                <div className="space-y-2">
                  <div className="text-neutral-400">{t('เลือก Node จาก Hierarchy เพื่อดูรายละเอียด Transform, Mesh และ Container', 'Select a component from Scene Hierarchy to inspect transform, mesh, and container provenance.')}</div>
                  {stats?.overview && (
                    <div className="space-y-1 rounded border border-white/[.06] bg-black/35 p-2 font-mono text-[10px] text-neutral-400">
                      <div className="font-sans font-medium text-neutral-200">World Overview</div>
                      <div>Container: {stats.overview.containerName || '—'}</div>
                      <div>Exports: {num(stats.overview.totalExports)}</div>
                      <div>WP Cells: {num(stats.overview.cells.length)}</div>
                      <div>Sublevels: {num(stats.overview.streamingLevels.length)}</div>
                      <div>Bounds Min: {stats.overview.boundsMin.map((v) => v.toFixed(1)).join(', ')}</div>
                      <div>Bounds Max: {stats.overview.boundsMax.map((v) => v.toFixed(1)).join(', ')}</div>
                    </div>
                  )}
                  {(stats?.warnings?.length ?? 0) > 0 && (
                    <div className="space-y-1 rounded border border-amber-500/30 bg-amber-500/10 p-2 text-[10px] text-amber-200">
                      <div className="font-medium">Warnings</div>
                      {stats!.warnings.map((w, i) => <div key={i}>{w}</div>)}
                    </div>
                  )}
                </div>
              )}
            </div>
          </aside>
        )}
      </div>

      {/* BOTTOM — Scene Status Bar */}
      <footer className="flex flex-wrap items-center justify-between gap-3 border-t border-white/[.08] bg-neutral-900/90 px-3 py-1 text-[11px] text-neutral-300">
        <div className="flex flex-wrap items-center gap-4 font-mono">
          <span>Actors: <strong className="text-white">{num(stats?.totalActors ?? 0)}</strong></span>
          <span>Loaded Nodes: <strong className="text-white">{num(stats?.loadedNodes ?? 0)}</strong></span>
          <span>Renderables: <strong className="text-white">{num(stats?.renderables ?? 0)}</strong></span>
          <span>Instanced: <strong className="text-emerald-300">{num(stats?.instancedCount ?? 0)}</strong></span>
          <span>Cells: <strong className="text-sky-300">{num(stats?.streamedCells ?? 0)}/{num(stats?.totalCells ?? 0)}</strong></span>
          <span>Sublevels: <strong className="text-sky-300">{num(stats?.streamedSublevels ?? 0)}/{num(stats?.totalSublevels ?? 0)}</strong></span>
          <span>Missing: <strong className={(stats?.missingMeshCount ?? 0) > 0 ? 'text-amber-300' : 'text-neutral-400'}>{num(stats?.missingMeshCount ?? 0)}</strong></span>
        </div>
        <div className="flex items-center gap-2">
          {stats?.loading && <Spinner />}
          <span className="font-mono text-[10px] text-neutral-400">
            {stats?.loading ? `Streaming ${Math.round((stats.progress ?? 0) * 100)}%` : 'Ready'}
          </span>
        </div>
      </footer>
    </div>
  )
}

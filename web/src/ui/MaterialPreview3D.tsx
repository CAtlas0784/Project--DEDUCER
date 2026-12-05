import { useEffect, useRef, useState } from 'react'
import * as THREE from 'three'
import { Expand, Minimize2, Box as BoxIcon, Circle, Square, Torus, Cuboid, AlertTriangle, ExternalLink, Search } from 'lucide-react'
import { get, getBinary, type MaterialPbrJson, type MaterialPreviewData, type ModelItem, type Page } from '@/lib/api'
import { useLoad } from '@/lib/hooks'
import { useLang } from '@/lib/lang'
import { Container, type ModelJson } from '@/viewer/binary'
import { buildMaterial, tickAnimatedMaterials } from '@/viewer/material'
import { TextureStore } from '@/viewer/textures'
import { Viewport, type Lighting } from '@/viewer/viewport'
import { Spinner } from '.'

type TargetShape = 'sphere' | 'cube' | 'plane' | 'torus' | 'model'

function buildStaticOrRigGroup(buf: ArrayBuffer, mat: THREE.Material): THREE.Group {
  const file = new Container<ModelJson>(buf, 'DMDL')
  const { json } = file
  const lod = json.lods[0]
  const group = new THREE.Group()
  if (!lod) return group

  const n = lod.vertexCount
  const geom = new THREE.BufferGeometry()
  geom.setAttribute('position', new THREE.BufferAttribute(file.array(lod.position, n * 3), 3))
  if (lod.normal) geom.setAttribute('normal', new THREE.BufferAttribute(file.array(lod.normal, n * 3), 3))
  if (lod.uvs?.[0]) geom.setAttribute('uv', new THREE.BufferAttribute(file.array(lod.uvs[0], n * 2), 2))
  if (lod.color) geom.setAttribute('color', new THREE.BufferAttribute(file.array(lod.color, n * 4), 4))
  geom.setIndex(new THREE.BufferAttribute(file.array(lod.index), 1))
  if (!lod.normal) geom.computeVertexNormals()
  const mesh = new THREE.Mesh(geom, mat)
  group.add(mesh)
  return group
}

export function MaterialPreview3D({ path, onInspectAsset }: { path: string; onInspectAsset?: (p: string) => void }) {
  const { t } = useLang()
  const preview = useLoad((signal) => get<MaterialPreviewData>('material/preview', { path }, signal), [path])
  const [expanded, setExpanded] = useState(false)
  const [shape, setShape] = useState<TargetShape>('sphere')
  const [lighting, setLighting] = useState<Lighting>('studio')
  const [modelQuery, setModelQuery] = useState('')
  const [selectedModelPath, setSelectedModelPath] = useState<string>('')
  const [activeTab, setActiveTab] = useState<'textures' | 'params' | 'switches'>('textures')
  const [targetError, setTargetError] = useState<string | null>(null)
  const [loadingTarget, setLoadingTarget] = useState(false)

  const models = useLoad(
    (signal) => get<Page<ModelItem>>('models', { q: modelQuery, limit: 40 }, signal),
    [modelQuery],
  )

  useEffect(() => {
    if (!selectedModelPath && models.data?.items?.length) {
      setSelectedModelPath(models.data.items[0].path)
    }
  }, [models.data, selectedModelPath])

  const hostRef = useRef<HTMLDivElement>(null)
  const [matReady, setMatReady] = useState(0)
  const stateRef = useRef<{
    viewport: Viewport
    textures: TextureStore
    root: THREE.Group
    mat: THREE.Material | null
  } | null>(null)

  useEffect(() => {
    const host = hostRef.current
    if (!host || !preview.data) return
    let disposed = false

    const viewport = new Viewport(host)
    viewport.setLighting(lighting)
    let elapsed = 0
    viewport.onFrame = (delta) => {
      elapsed += delta
      tickAnimatedMaterials(elapsed)
    }
    const textures = new TextureStore(viewport.renderer, 1024)
    const root = new THREE.Group()
    viewport.scene.add(root)
    const st = { viewport, textures, root, mat: null as THREE.Material | null }
    stateRef.current = st

    const matInfo: MaterialPbrJson = preview.data.pbr
    buildMaterial(matInfo as Parameters<typeof buildMaterial>[0], textures).then((mat) => {
      if (disposed) {
        mat.dispose()
        return
      }
      st.mat = mat
      setMatReady((v) => v + 1)
    })

    return () => {
      disposed = true
      root.traverse((obj) => {
        if (obj instanceof THREE.Mesh) obj.geometry.dispose()
      })
      st.mat?.dispose()
      textures.dispose()
      viewport.dispose()
      stateRef.current = null
    }
  }, [preview.data, expanded])

  useEffect(() => {
    const st = stateRef.current
    if (!st) return
    st.viewport.setLighting(lighting)
  }, [lighting])

  useEffect(() => {
    const st = stateRef.current
    if (!st || !st.mat || !preview.data) return
    const ac = new AbortController()

    for (const c of [...st.root.children]) {
      st.root.remove(c)
      c.traverse((obj) => {
        if (obj instanceof THREE.Mesh) obj.geometry.dispose()
      })
    }
    setTargetError(null)

    if (shape === 'model') {
      if (!selectedModelPath) return
      setLoadingTarget(true)
      getBinary('model', { path: selectedModelPath }, ac.signal)
        .then((buf) => {
          if (ac.signal.aborted || stateRef.current !== st || !st.mat) return
          const group = buildStaticOrRigGroup(buf, st.mat)
          st.root.add(group)
          const box = new THREE.Box3().setFromObject(st.root)
          st.viewport.frame(box)
        })
        .catch((err) => {
          if (!ac.signal.aborted) setTargetError(err instanceof Error ? err.message : String(err))
        })
        .finally(() => {
          if (!ac.signal.aborted) setLoadingTarget(false)
        })
      return () => ac.abort()
    }

    let geom: THREE.BufferGeometry
    if (shape === 'cube') geom = new THREE.BoxGeometry(1.15, 1.15, 1.15, 4, 4, 4)
    else if (shape === 'plane') geom = new THREE.PlaneGeometry(1.5, 1.5, 4, 4)
    else if (shape === 'torus') geom = new THREE.TorusKnotGeometry(0.48, 0.16, 128, 32)
    else geom = new THREE.SphereGeometry(0.75, 64, 48)

    const mesh = new THREE.Mesh(geom, st.mat)
    mesh.position.set(0, 0.85, 0)
    st.root.add(mesh)
    st.viewport.frame(new THREE.Box3().setFromObject(st.root))

    return () => ac.abort()
  }, [shape, selectedModelPath, preview.data, expanded, matReady])

  if (preview.loading) return <div className="flex items-center gap-2 py-6 text-neutral-400"><Spinner />{t('กำลังโหลดตัวแสดงตัวอย่าง Material 3D...', 'Loading 3D Material preview...')}</div>
  if (preview.error || !preview.data) {
    return (
      <div className="rounded-lg border border-amber-500/30 bg-amber-950/30 px-3 py-2 text-xs text-amber-200">
        {preview.error || t('ไม่สามารถสร้างตัวอย่าง Material 3D ได้', 'Unable to build 3D Material preview.')}
      </div>
    )
  }

  const data = preview.data

  const viewportPanel = (
    <div className={expanded
      ? 'fixed inset-0 z-50 flex flex-col bg-neutral-950 p-4'
      : 'flex flex-col rounded-xl border border-white/[.08] bg-black/40 overflow-hidden'}>
      <div className="flex flex-wrap items-center justify-between gap-2 border-b border-white/[.08] bg-neutral-900/80 px-3 py-2 text-xs">
        <div className="flex flex-wrap items-center gap-1">
          {(
            [
              ['sphere', Circle, t('ทรงกลม', 'Sphere')],
              ['cube', BoxIcon, t('กล่อง', 'Cube')],
              ['plane', Square, t('แผ่นเรียบ', 'Plane')],
              ['torus', Torus, t('เกลียว', 'Torus')],
              ['model', Cuboid, t('โมเดลจากเกม', 'Game Model')],
            ] as const
          ).map(([id, Icon, label]) => (
            <button
              key={id}
              type="button"
              onClick={() => setShape(id)}
              className={`flex items-center gap-1 rounded px-2 py-1 ${shape === id ? 'bg-sky-500/20 text-sky-200 border border-sky-400/40' : 'text-neutral-300 hover:bg-white/[.06]'}`}
            >
              <Icon className="size-3.5" />
              {label}
            </button>
          ))}
        </div>

        <div className="flex items-center gap-1.5">
          {(['studio', 'soft', 'outdoor', 'rim'] as Lighting[]).map((l) => (
            <button
              key={l}
              type="button"
              onClick={() => setLighting(l)}
              className={`rounded px-2 py-0.5 text-[11px] capitalize ${lighting === l ? 'bg-white text-neutral-950 font-medium' : 'text-neutral-400 hover:bg-white/[.06]'}`}
            >
              {l}
            </button>
          ))}
          <button
            type="button"
            onClick={() => setExpanded((x) => !x)}
            title={expanded ? t('ย่อขนาด', 'Minimize') : t('ขยายเต็มจอ', 'Expand 3D')}
            className="ml-1 flex items-center gap-1 rounded border border-white/[.12] px-2 py-1 text-neutral-200 hover:bg-white/[.08]"
          >
            {expanded ? <Minimize2 className="size-3.5" /> : <Expand className="size-3.5" />}
            {expanded ? t('ปิดเต็มจอ', 'Exit') : t('ขยาย 3D', 'Expand')}
          </button>
        </div>
      </div>

      {shape === 'model' && (
        <div className="flex flex-wrap items-center gap-2 border-b border-white/[.06] bg-neutral-900/50 px-3 py-1.5 text-xs">
          <div className="relative flex-1 min-w-[160px]">
            <Search className="pointer-events-none absolute left-2 top-1.5 size-3.5 text-neutral-500" />
            <input
              type="text"
              value={modelQuery}
              onChange={(e) => setModelQuery(e.target.value)}
              placeholder={t('ค้นหาโมเดลเกม (StaticMesh / SkeletalMesh)...', 'Search game model target...')}
              className="w-full rounded bg-black/50 pl-7 pr-2 py-1 text-xs text-white outline-none border border-white/[.08]"
            />
          </div>
          <select
            value={selectedModelPath}
            onChange={(e) => setSelectedModelPath(e.target.value)}
            className="max-w-xs rounded bg-black/60 px-2 py-1 text-xs text-neutral-200 border border-white/[.1]"
          >
            {(models.data?.items ?? []).map((m) => (
              <option key={m.path} value={m.path}>{m.name} ({m.kind})</option>
            ))}
          </select>
          {loadingTarget && <Spinner />}
          {targetError && <span className="text-rose-300">{targetError}</span>}
        </div>
      )}

      <div ref={hostRef} className={`w-full relative ${expanded ? 'flex-1 min-h-0' : 'h-72'}`} />
    </div>
  )

  return (
    <div className="space-y-3">
      {viewportPanel}

      <div className="flex flex-wrap items-center gap-1.5 text-xs">
        <span className="rounded bg-white/[.06] px-2 py-0.5 text-neutral-300">Blend: <strong>{data.blendMode}</strong></span>
        <span className="rounded bg-white/[.06] px-2 py-0.5 text-neutral-300">Shading: <strong>{data.shadingModel}</strong></span>
        {data.twoSided && <span className="rounded bg-emerald-500/15 border border-emerald-400/30 px-2 py-0.5 text-emerald-200">TwoSided</span>}
        {data.parentFilePath && onInspectAsset && (
          <button
            type="button"
            onClick={() => onInspectAsset(data.parentFilePath!)}
            className="flex items-center gap-1 rounded bg-sky-500/15 border border-sky-400/30 px-2 py-0.5 text-sky-200 hover:bg-sky-500/25"
          >
            <ExternalLink className="size-3" />
            Parent: {data.parentFilePath.split('/').pop()}
          </button>
        )}
      </div>

      {data.mappedChannels.length > 0 && (
        <div className="flex flex-wrap items-center gap-1.5 text-[11px]">
          <span className="text-neutral-500">{t('ช่อง PBR ที่จำลองจริง:', 'Mapped PBR:')}</span>
          {data.mappedChannels.map((c) => (
            <span key={c} className="rounded-full bg-emerald-500/15 border border-emerald-400/25 px-2 py-0.5 text-emerald-200">{c}</span>
          ))}
        </div>
      )}

      {data.classifications && data.classifications.length > 0 && (
        <div className="rounded-lg border border-white/[.08] bg-black/30 p-2 text-[11px] space-y-1.5">
          <div className="font-medium text-neutral-300">
            {t('การจำแนกคุณสมบัติ Material / Shader', 'Shader Property Classification')}
          </div>
          <div className="flex flex-wrap gap-1.5">
            {data.classifications.map((c, i) => {
              const cls = c.status === 'Supported'
                ? 'border-emerald-400/30 bg-emerald-500/15 text-emerald-200'
                : c.status === 'Approximated'
                  ? 'border-sky-400/30 bg-sky-500/15 text-sky-200'
                  : c.status === 'MissingDependency'
                    ? 'border-amber-400/30 bg-amber-500/15 text-amber-200'
                    : 'border-red-400/30 bg-red-500/15 text-red-200'
              return (
                <span key={`${c.property}-${i}`} title={c.note} className={`rounded border px-2 py-0.5 text-[10px] ${cls}`}>
                  {c.property}: <strong>{c.status}</strong>
                </span>
              )
            })}
          </div>
        </div>
      )}

      {data.unsupportedProperties.length > 0 && (
        <div className="rounded-lg border border-amber-500/30 bg-amber-950/25 px-3 py-2 text-xs text-amber-200 space-y-1">
          <div className="flex items-center gap-1.5 font-medium text-amber-100">
            <AlertTriangle className="size-3.5 text-amber-400 shrink-0" />
            {t('คุณสมบัติ Shader ที่ระบบพรีวิว PBR 3D ไม่สามารถจำลองได้ครบ:', 'Shader properties not reproduced by Three.js PBR preview:')}
          </div>
          <ul className="list-disc pl-5 space-y-0.5 text-[11px] text-amber-200/90">
            {data.unsupportedProperties.map((u, i) => <li key={i}>{u}</li>)}
          </ul>
        </div>
      )}

      <div className="space-y-2">
        <div className="flex gap-1 border-b border-white/[.08] text-xs">
          <button type="button" onClick={() => setActiveTab('textures')}
            className={`px-3 py-1.5 ${activeTab === 'textures' ? 'border-b-2 border-sky-400 text-white font-medium' : 'text-neutral-400 hover:text-white'}`}>
            Textures ({data.textures.length})
          </button>
          <button type="button" onClick={() => setActiveTab('params')}
            className={`px-3 py-1.5 ${activeTab === 'params' ? 'border-b-2 border-sky-400 text-white font-medium' : 'text-neutral-400 hover:text-white'}`}>
            Scalars &amp; Vectors ({data.scalars.length + data.vectors.length})
          </button>
          <button type="button" onClick={() => setActiveTab('switches')}
            className={`px-3 py-1.5 ${activeTab === 'switches' ? 'border-b-2 border-sky-400 text-white font-medium' : 'text-neutral-400 hover:text-white'}`}>
            Switches ({data.staticSwitches.length})
          </button>
        </div>

        {activeTab === 'textures' && (
          <div className="grid grid-cols-1 sm:grid-cols-2 gap-2 max-h-60 overflow-y-auto pr-1">
            {data.textures.map((tx) => (
              <div key={tx.name} className="flex items-center gap-2 rounded-lg border border-white/[.06] bg-white/[.02] p-2 text-xs">
                {tx.filePath ? (
                  <img src={`api/texture.png?path=${encodeURIComponent(tx.filePath)}&maxSize=64`} alt={tx.name}
                    className="size-10 shrink-0 rounded bg-black/50 object-contain" loading="lazy" />
                ) : (
                  <div className="size-10 shrink-0 rounded bg-white/[.04] flex items-center justify-center text-[10px] text-neutral-500">N/A</div>
                )}
                <div className="min-w-0 flex-1">
                  <div className="flex items-center gap-1.5">
                    <span className="font-medium text-neutral-200 truncate">{tx.name}</span>
                    {tx.mappedChannel && (
                      <span className="rounded bg-emerald-500/20 px-1.5 py-0.5 text-[10px] text-emerald-200">{tx.mappedChannel}</span>
                    )}
                  </div>
                  <div className="truncate text-[11px] text-neutral-500" title={tx.objectPath ?? ''}>
                    {tx.filePath ?? tx.objectPath ?? 'None'} ({tx.definedIn})
                  </div>
                </div>
                {tx.filePath && onInspectAsset && (
                  <button type="button" onClick={() => onInspectAsset(tx.filePath!)}
                    className="rounded px-1.5 py-1 text-[11px] text-sky-300 hover:bg-sky-500/15">
                    {t('ดู', 'View')}
                  </button>
                )}
              </div>
            ))}
          </div>
        )}

        {activeTab === 'params' && (
          <div className="space-y-1 max-h-60 overflow-y-auto text-xs pr-1">
            {data.vectors.map((v) => (
              <div key={`v-${v.name}`} className="flex items-center justify-between rounded bg-white/[.03] px-2.5 py-1">
                <div className="flex items-center gap-2 min-w-0">
                  <span className="size-3.5 rounded-sm border border-white/20 shrink-0" style={{ backgroundColor: v.hex }} />
                  <span className="font-mono text-neutral-200 truncate">{v.name}</span>
                  <span className="text-[10px] text-neutral-500">({v.definedIn})</span>
                </div>
                <span className="font-mono text-[11px] text-neutral-400">#{v.hex}</span>
              </div>
            ))}
            {data.scalars.map((s) => (
              <div key={`s-${s.name}`} className="flex items-center justify-between rounded bg-white/[.03] px-2.5 py-1">
                <div className="flex items-center gap-2 min-w-0">
                  <span className="font-mono text-neutral-200 truncate">{s.name}</span>
                  <span className="text-[10px] text-neutral-500">({s.definedIn})</span>
                </div>
                <span className="font-mono text-sky-300">{s.value.toFixed(4)}</span>
              </div>
            ))}
          </div>
        )}

        {activeTab === 'switches' && (
          <div className="space-y-1 max-h-60 overflow-y-auto text-xs pr-1">
            {data.staticSwitches.length === 0 ? (
              <div className="text-neutral-500 py-2">{t('ไม่มี Static Switch overrides', 'No static switch parameters recorded.')}</div>
            ) : (
              data.staticSwitches.map((sw) => (
                <div key={sw.name} className="flex items-center justify-between rounded bg-white/[.03] px-2.5 py-1">
                  <span className="font-mono text-neutral-200">{sw.name}</span>
                  <span className={`rounded px-1.5 py-0.5 text-[11px] ${sw.value ? 'bg-emerald-500/20 text-emerald-200' : 'bg-white/[.06] text-neutral-400'}`}>
                    {sw.value ? 'true' : 'false'}
                  </span>
                </div>
              ))
            )}
          </div>
        )}
      </div>
    </div>
  )
}

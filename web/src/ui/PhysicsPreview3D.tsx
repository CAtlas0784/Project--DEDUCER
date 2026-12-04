import { useEffect, useRef, useState } from 'react'
import * as THREE from 'three'
import { Expand, Minimize2, Layers, ShieldAlert } from 'lucide-react'
import { get, getBinary, type PhysicsPreviewData } from '@/lib/api'
import { useLoad } from '@/lib/hooks'
import { useLang } from '@/lib/lang'
import { Container, type ModelJson } from '@/viewer/binary'
import { Viewport } from '@/viewer/viewport'
import { Spinner } from '.'

function buildOverlayMesh(buf: ArrayBuffer): THREE.Group {
  const file = new Container<ModelJson>(buf, 'DMDL')
  const { json } = file
  const lod = json.lods[0]
  const group = new THREE.Group()
  if (!lod) return group
  const n = lod.vertexCount
  const geom = new THREE.BufferGeometry()
  geom.setAttribute('position', new THREE.BufferAttribute(file.array(lod.position, n * 3), 3))
  if (lod.normal) geom.setAttribute('normal', new THREE.BufferAttribute(file.array(lod.normal, n * 3), 3))
  geom.setIndex(new THREE.BufferAttribute(file.array(lod.index), 1))
  if (!lod.normal) geom.computeVertexNormals()
  const mat = new THREE.MeshStandardMaterial({
    color: 0x94a3b8,
    roughness: 0.75,
    transparent: true,
    opacity: 0.32,
    depthWrite: false,
  })
  group.add(new THREE.Mesh(geom, mat))
  return group
}

export function PhysicsPreview3D({ path }: { path: string }) {
  const { t } = useLang()
  const preview = useLoad((signal) => get<PhysicsPreviewData>('physics/preview', { path }, signal), [path])
  const [expanded, setExpanded] = useState(false)
  const [showOverlayMesh, setShowOverlayMesh] = useState(false)
  const [selectedBone, setSelectedBone] = useState<string>('')
  const hostRef = useRef<HTMLDivElement>(null)
  const overlayRef = useRef<THREE.Group | null>(null)
  const viewportRef = useRef<Viewport | null>(null)
  const bodyGroupsRef = useRef<Map<string, THREE.Group>>(new Map())

  useEffect(() => {
    const host = hostRef.current
    const data = preview.data
    if (!host || !data) return

    const viewport = new Viewport(host)
    viewport.setLighting('studio')
    viewportRef.current = viewport

    const root = new THREE.Group()
    const bodyGroups = new Map<string, THREE.Group>()

    for (const body of data.bodies) {
      const bGroup = new THREE.Group()
      bGroup.position.set(...body.boneWorldPos)
      bGroup.quaternion.set(...body.boneWorldQuat)

      for (const sh of body.shapes) {
        let geom: THREE.BufferGeometry
        if (sh.kind === 'sphere') {
          geom = new THREE.SphereGeometry(sh.dimensions[0] ?? 0.05, 18, 12)
        } else if (sh.kind === 'box') {
          geom = new THREE.BoxGeometry(sh.dimensions[0] ?? 0.1, sh.dimensions[1] ?? 0.1, sh.dimensions[2] ?? 0.1)
        } else if (sh.kind === 'capsule') {
          geom = new THREE.CapsuleGeometry(sh.dimensions[0] ?? 0.05, sh.dimensions[1] ?? 0.1, 8, 16)
        } else {
          geom = new THREE.BoxGeometry(sh.dimensions[0] ?? 0.1, sh.dimensions[1] ?? 0.1, sh.dimensions[2] ?? 0.1)
        }

        const isSel = selectedBone ? body.boneName === selectedBone : false
        const color = sh.kind === 'convex' ? 0xf59e0b : isSel ? 0xf97316 : 0x38bdf8

        const solid = new THREE.Mesh(
          geom,
          new THREE.MeshBasicMaterial({
            color,
            transparent: true,
            opacity: isSel ? 0.38 : 0.18,
            depthWrite: false,
          }),
        )
        const wire = new THREE.LineSegments(
          new THREE.EdgesGeometry(geom),
          new THREE.LineBasicMaterial({ color, transparent: true, opacity: isSel ? 0.95 : 0.65 }),
        )
        const holder = new THREE.Group()
        holder.position.set(...sh.center)
        holder.quaternion.set(...sh.rotation)
        holder.add(solid, wire)
        bGroup.add(holder)
      }

      root.add(bGroup)
      bodyGroups.set(body.boneName, bGroup)
    }

    // Constraint joint links
    const posByBone = new Map(data.bodies.map((b) => [b.boneName, new THREE.Vector3(...b.boneWorldPos)]))
    const constraintVerts: number[] = []
    for (const c of data.constraints) {
      const a = posByBone.get(c.bone1)
      const b = posByBone.get(c.bone2)
      if (a && b) {
        constraintVerts.push(a.x, a.y, a.z, b.x, b.y, b.z)
      }
    }
    if (constraintVerts.length > 0) {
      const lineGeom = new THREE.BufferGeometry()
      lineGeom.setAttribute('position', new THREE.Float32BufferAttribute(constraintVerts, 3))
      root.add(new THREE.LineSegments(lineGeom, new THREE.LineBasicMaterial({ color: 0x34d399, transparent: true, opacity: 0.7 })))
    }

    viewport.scene.add(root)
    bodyGroupsRef.current = bodyGroups
    viewport.frame(new THREE.Box3().setFromObject(root))

    return () => {
      root.traverse((obj) => {
        if (obj instanceof THREE.Mesh || obj instanceof THREE.LineSegments) {
          obj.geometry.dispose()
          if (Array.isArray(obj.material)) obj.material.forEach((m) => m.dispose())
          else obj.material.dispose()
        }
      })
      overlayRef.current?.traverse((obj) => {
        if (obj instanceof THREE.Mesh) {
          obj.geometry.dispose()
          if (obj.material instanceof THREE.Material) obj.material.dispose()
        }
      })
      overlayRef.current = null
      viewport.dispose()
      viewportRef.current = null
    }
  }, [preview.data, expanded])

  // Update highlight color on selectedBone change without rebuilding scene
  useEffect(() => {
    for (const [bone, group] of bodyGroupsRef.current.entries()) {
      const isSel = selectedBone === bone
      group.traverse((obj) => {
        if (obj instanceof THREE.Mesh && obj.material instanceof THREE.MeshBasicMaterial) {
          obj.material.color.setHex(isSel ? 0xf97316 : 0x38bdf8)
          obj.material.opacity = isSel ? 0.42 : 0.18
        } else if (obj instanceof THREE.LineSegments && obj.material instanceof THREE.LineBasicMaterial) {
          obj.material.color.setHex(isSel ? 0xf97316 : 0x38bdf8)
          obj.material.opacity = isSel ? 1.0 : 0.65
        }
      })
    }
  }, [selectedBone])

  // Optional real SkeletalMesh reference overlay
  useEffect(() => {
    const vp = viewportRef.current
    const data = preview.data
    if (!vp || !data) return
    if (overlayRef.current) {
      overlayRef.current.removeFromParent()
      overlayRef.current.traverse((obj) => {
        if (obj instanceof THREE.Mesh) {
          obj.geometry.dispose()
          if (obj.material instanceof THREE.Material) obj.material.dispose()
        }
      })
      overlayRef.current = null
    }
    if (!showOverlayMesh || data.compatibleModels.length === 0) return

    const ac = new AbortController()
    const targetMesh = data.compatibleModels[0]
    getBinary('model', { path: targetMesh.path }, ac.signal)
      .then((buf) => {
        if (ac.signal.aborted || viewportRef.current !== vp) return
        const group = buildOverlayMesh(buf)
        vp.scene.add(group)
        overlayRef.current = group
      })
      .catch(() => {})
    return () => {
      ac.abort()
    }
  }, [showOverlayMesh, preview.data, expanded])

  if (preview.loading) return <div className="flex items-center gap-2 py-6 text-neutral-400"><Spinner />{t('กำลังโหลด Collision 3D...', 'Loading 3D PhysicsAsset...')}</div>
  if (preview.error || !preview.data) {
    return (
      <div className="rounded-lg border border-amber-500/30 bg-amber-950/30 px-3 py-2 text-xs text-amber-200">
        {preview.error || t('ไม่สามารถโหลด PhysicsAsset ได้', 'Unable to load PhysicsAsset 3D view.')}
      </div>
    )
  }

  const data = preview.data

  const viewportBox = (
    <div className={expanded
      ? 'fixed inset-0 z-50 flex flex-col bg-neutral-950 p-4'
      : 'flex flex-col rounded-xl border border-white/[.08] bg-black/40 overflow-hidden'}>
      <div className="flex flex-wrap items-center justify-between gap-2 border-b border-white/[.08] bg-neutral-900/80 px-3 py-2 text-xs">
        <div className="flex items-center gap-2 text-neutral-300">
          <span>{data.bodies.length} bodies</span>
          <span>·</span>
          <span>{data.totalShapes} shapes</span>
          <span>·</span>
          <span>{data.constraints.length} constraints</span>
        </div>
        <div className="flex items-center gap-2">
          {data.compatibleModels.length > 0 && (
            <button
              type="button"
              onClick={() => setShowOverlayMesh((x) => !x)}
              className={`flex items-center gap-1 rounded px-2 py-1 border ${showOverlayMesh ? 'border-emerald-400/40 bg-emerald-500/20 text-emerald-200' : 'border-white/[.1] text-neutral-300 hover:bg-white/[.06]'}`}
            >
              <Layers className="size-3.5" />
              {t('ซ้อนทับโมเดล', 'Mesh Overlay')}
            </button>
          )}
          <button
            type="button"
            onClick={() => setExpanded((x) => !x)}
            className="flex items-center gap-1 rounded border border-white/[.12] px-2 py-1 text-neutral-200 hover:bg-white/[.08]"
          >
            {expanded ? <Minimize2 className="size-3.5" /> : <Expand className="size-3.5" />}
            {expanded ? t('ปิดเต็มจอ', 'Exit') : t('ขยาย 3D', 'Expand')}
          </button>
        </div>
      </div>
      <div ref={hostRef} className={`w-full ${expanded ? 'flex-1 min-h-0' : 'h-72'}`} />
    </div>
  )

  return (
    <div className="space-y-3">
      {viewportBox}

      {data.bodies.some((b) => b.boneIndex < 0) && (
        <div className="flex items-center gap-2 rounded-lg border border-amber-500/30 bg-amber-950/20 px-3 py-1.5 text-[11px] text-amber-200">
          <ShieldAlert className="size-3.5 text-amber-400 shrink-0" />
          {t('บาง Body ยังหา Skeleton ตรงกันไม่เจอ รูปทรงถูกแสดงที่พิกัดตั้งต้นในกระดูกนั้น', 'Some bodies lack a resolved Skeleton pose; shapes are shown at their bone-local origin.')}
        </div>
      )}

      <div className="max-h-56 overflow-y-auto space-y-1 pr-1 text-xs">
        {data.bodies.map((b) => (
          <button
            key={b.boneName}
            type="button"
            onClick={() => setSelectedBone((prev) => prev === b.boneName ? '' : b.boneName)}
            className={`w-full flex items-center justify-between rounded-lg border px-2.5 py-1.5 text-left ${selectedBone === b.boneName ? 'border-amber-400/50 bg-amber-500/15 text-white' : 'border-white/[.06] bg-white/[.02] text-neutral-300 hover:bg-white/[.05]'}`}
          >
            <div className="min-w-0">
              <div className="font-mono truncate">{b.boneName}</div>
              <div className="text-[11px] text-neutral-500">
                {b.shapes.map((s) => `${s.kind}(${s.dimensions.map((d) => `${(d * 100).toFixed(1)}cm`).join('×')})`).join(', ')}
              </div>
            </div>
            <div className="shrink-0 text-right text-[11px] text-neutral-400">
              {b.physMaterial && <div>{b.physMaterial}</div>}
              <div>{b.shapes.length} shape(s)</div>
            </div>
          </button>
        ))}
      </div>
    </div>
  )
}

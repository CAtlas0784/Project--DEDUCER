import * as THREE from 'three'
import { get, getBinary, type NiagaraVfxRendererData, type NiagaraVfxSystemData } from '@/lib/api'
import { Container, type ModelJson } from './binary'
import type { Character } from './character'
import { buildMaterial } from './material'
import type { TextureStore } from './textures'

type EmitterInstance = {
  data: NiagaraVfxRendererData
  kind: 'sprite' | 'mesh' | 'ribbon' | 'light'
  mesh?: THREE.InstancedMesh
  ribbonMesh?: THREE.Mesh
  light?: THREE.PointLight
  geometry: THREE.BufferGeometry
  material: THREE.Material
  count: number
  seeds: Float32Array
  trailPositions?: THREE.Vector3[]
}

const dummy = new THREE.Object3D()
const tmpQuat = new THREE.Quaternion()
const tmpColor = new THREE.Color()

/** Deterministic Three.js renderer for NiagaraSpriteRenderer, NiagaraMeshRenderer, NiagaraRibbonRenderer, and Light. */
export class NiagaraVfxGroup {
  readonly group = new THREE.Group()
  readonly data: NiagaraVfxSystemData
  readonly emitters: EmitterInstance[] = []
  attachSocket: string | null = null
  isCharacterEffect = false

  private disposed = false
  private readonly ownMaterials: THREE.Material[] = []
  private readonly ownGeometries: THREE.BufferGeometry[] = []
  private lastRibbonTime = -1

  private constructor(data: NiagaraVfxSystemData, attachSocket: string | null) {
    this.data = data
    this.attachSocket = attachSocket
    this.group.name = `vfx:${data.name}`
  }

  static async load(
    path: string,
    textures: TextureStore,
    signal?: AbortSignal,
    attachSocket: string | null = null,
  ): Promise<NiagaraVfxGroup | null> {
    const data = await get<NiagaraVfxSystemData>('vfx', { path }, signal)
    if (!data || signal?.aborted) return null
    const vfx = new NiagaraVfxGroup(data, attachSocket)
    await vfx.build(textures, signal)
    return vfx
  }

  private async build(textures: TextureStore, signal?: AbortSignal) {
    for (const r of this.data.renderers) {
      if (this.disposed || signal?.aborted) return

      if (r.rendererKind === 'light') {
        const lt = new THREE.PointLight(
          new THREE.Color(r.color[0] ?? 1, r.color[1] ?? 0.6, r.color[2] ?? 0.2),
          2.0,
          6.0,
        )
        const dummyGeom = new THREE.BufferGeometry()
        const dummyMat = new THREE.MeshBasicMaterial()
        this.ownGeometries.push(dummyGeom)
        this.ownMaterials.push(dummyMat)
        this.group.add(lt)
        this.emitters.push({ data: r, kind: 'light', light: lt, geometry: dummyGeom, material: dummyMat, count: 1, seeds: new Float32Array([0]) })
        continue
      }

      const mat = r.material
        ? await buildMaterial(r.material, textures)
        : new THREE.MeshBasicMaterial({
            color: new THREE.Color(r.color[0] ?? 1, r.color[1] ?? 0.6, r.color[2] ?? 0.25),
            transparent: true,
            opacity: 0.72,
            blending: THREE.AdditiveBlending,
            depthWrite: false,
            side: THREE.DoubleSide,
          })
      if (r.rendererKind === 'sprite' && (!r.material || (!r.material.opacity && !r.material.baseColor))) {
        // Apply soft radial falloff on unmasked sprite billboards so particles never appear as solid rectangles.
        mat.transparent = true
        mat.depthWrite = false
        mat.blending = THREE.AdditiveBlending
        if ('onBeforeCompile' in mat) {
          mat.onBeforeCompile = (shader) => {
            shader.fragmentShader = shader.fragmentShader.replace(
              '#include <dithering_fragment>',
              `#ifdef USE_UV
                float d = length(vUv - vec2(0.5)) * 2.0;
                gl_FragColor.a *= smoothstep(1.0, 0.1, d);
                if (gl_FragColor.a < 0.01) discard;
              #endif
              #include <dithering_fragment>`,
            )
          }
          mat.customProgramCacheKey = () => 'deducer-vfx-radial-sprite'
        }
      }
      this.ownMaterials.push(mat)

      if (r.rendererKind === 'mesh' && r.meshFilePath) {
        const geom = await this.loadStaticMeshGeometry(r.meshFilePath, signal)
        if (!geom || this.disposed) continue
        this.ownGeometries.push(geom)
        const count = Math.min(36, Math.max(4, Math.round(r.spawnRate)))
        const inst = new THREE.InstancedMesh(geom, mat, count)
        inst.frustumCulled = false
        this.group.add(inst)
        this.emitters.push({
          data: r,
          kind: 'mesh',
          mesh: inst,
          geometry: geom,
          material: mat,
          count,
          seeds: makeSeeds(count),
        })
      } else if (r.rendererKind === 'ribbon') {
        const segs = 24
        const geom = new THREE.PlaneGeometry(1, 1, segs - 1, 1)
        this.ownGeometries.push(geom)
        const mesh = new THREE.Mesh(geom, mat)
        mesh.frustumCulled = false
        this.group.add(mesh)
        const trailPositions = Array.from({ length: segs }, () => new THREE.Vector3())
        this.emitters.push({
          data: r,
          kind: 'ribbon',
          ribbonMesh: mesh,
          geometry: geom,
          material: mat,
          count: segs,
          seeds: new Float32Array([0]),
          trailPositions,
        })
      } else {
        // Sprite billboard (also fallback when mesh ref is missing)
        const geom = new THREE.PlaneGeometry(1, 1)
        this.ownGeometries.push(geom)
        const count = Math.min(48, Math.max(6, Math.round(r.spawnRate)))
        const inst = new THREE.InstancedMesh(geom, mat, count)
        inst.frustumCulled = false
        this.group.add(inst)
        this.emitters.push({
          data: r,
          kind: 'sprite',
          mesh: inst,
          geometry: geom,
          material: mat,
          count,
          seeds: makeSeeds(count),
        })
      }
    }
    this.setTime(0)
  }

  private async loadStaticMeshGeometry(path: string, signal?: AbortSignal): Promise<THREE.BufferGeometry | null> {
    try {
      const buf = await getBinary('model', { path }, signal)
      const container = new Container<ModelJson>(buf, 'DMDL')
      const lod = container.json.lods[0]
      if (!lod) return null
      const n = lod.vertexCount
      const geom = new THREE.BufferGeometry()
      geom.setAttribute('position', new THREE.BufferAttribute(container.array(lod.position, n * 3), 3))
      if (lod.normal) geom.setAttribute('normal', new THREE.BufferAttribute(container.array(lod.normal, n * 3), 3))
      if (lod.uvs?.[0]) geom.setAttribute('uv', new THREE.BufferAttribute(container.array(lod.uvs[0], n * 2), 2))
      geom.setIndex(new THREE.BufferAttribute(container.array(lod.index), 1))
      if (!lod.normal) geom.computeVertexNormals()
      return geom
    } catch {
      return null
    }
  }

  syncAttachment(character: Character | null) {
    if (!character || !this.attachSocket) return
    const idx = character.boneIndex(this.attachSocket)
    if (idx < 0) return
    const bone = character.bones[idx].node
    bone.updateWorldMatrix(true, false)
    this.group.position.setFromMatrixPosition(bone.matrixWorld)
    bone.getWorldQuaternion(this.group.quaternion)
  }

  setTime(timeSec: number, camera?: THREE.Camera) {
    if (this.disposed) return
    const t = Math.max(0, timeSec)
    if (camera) camera.getWorldQuaternion(tmpQuat)
    else tmpQuat.identity()

    for (const em of this.emitters) {
      const life = Math.max(0.25, (em.data.lifetimeMin + em.data.lifetimeMax) * 0.5)
      if (em.kind === 'light' && em.light) {
        const flicker = 0.85 + 0.15 * Math.sin(t * 14.0)
        em.light.intensity = 2.0 * flicker
        continue
      }

      if (em.kind === 'ribbon' && em.ribbonMesh && em.trailPositions) {
        const segs = em.trailPositions.length
        const posAttr = em.geometry.getAttribute('position') as THREE.BufferAttribute
        const width = Math.max(0.04, em.data.initialSize[0] * 0.45)
        if (Math.abs(t - this.lastRibbonTime) > 1e-4) {
          this.lastRibbonTime = t
          for (let i = 0; i < segs; i++) {
            const age = (i / (segs - 1)) * life
            const st = Math.max(0, t - age)
            em.trailPositions[i].set(
              Math.sin(st * 3.1) * 0.14 * (i / segs),
              age * (em.data.velocity[1] || 0.65),
              Math.cos(st * 2.7) * 0.14 * (i / segs),
            )
          }
        }
        for (let i = 0; i < segs; i++) {
          const p = em.trailPositions[i]
          const w = width * (1 - i / (segs - 1))
          posAttr.setXYZ(i, p.x - w * 0.5, p.y, p.z)
          posAttr.setXYZ(segs + i, p.x + w * 0.5, p.y, p.z)
        }
        posAttr.needsUpdate = true
        em.geometry.computeVertexNormals()
        continue
      }

      if (!em.mesh) continue
      const baseSize = Math.max(0.05, em.data.initialSize[0] || 0.3)
      const vx = em.data.velocity[0] ?? 0
      const vy = em.data.velocity[1] || 0.7
      const vz = em.data.velocity[2] ?? 0

      for (let i = 0; i < em.count; i++) {
        const s0 = em.seeds[i * 4]
        const s1 = em.seeds[i * 4 + 1]
        const s2 = em.seeds[i * 4 + 2]
        const s3 = em.seeds[i * 4 + 3]

        const u = ((t / life) + s0) % 1
        const fade = Math.sin(u * Math.PI)
        const spread = 0.28
        const px = (s1 - 0.5) * spread + vx * u * life + Math.sin(t * 2.5 + s3 * 6.28) * 0.06
        const py = u * vy * life + (s2 - 0.5) * 0.1
        const pz = (s3 - 0.5) * spread + vz * u * life + Math.cos(t * 2.1 + s1 * 6.28) * 0.06

        dummy.position.set(px, py, pz)
        if (em.kind === 'sprite') {
          dummy.quaternion.copy(tmpQuat)
          dummy.rotateZ((s2 - 0.5) * 3.14 + u * 1.2)
        } else {
          dummy.rotation.set(u * 3 + s1 * 6, u * 2 + s2 * 6, s3 * 6)
        }
        const sc = baseSize * (0.4 + 0.8 * fade)
        dummy.scale.setScalar(sc)
        dummy.updateMatrix()
        em.mesh.setMatrixAt(i, dummy.matrix)

        tmpColor.setRGB(
          (em.data.color[0] ?? 1) * (0.5 + 0.5 * fade),
          (em.data.color[1] ?? 0.6) * (0.5 + 0.5 * fade),
          (em.data.color[2] ?? 0.25) * (0.5 + 0.5 * fade),
        )
        em.mesh.setColorAt(i, tmpColor)
      }
      em.mesh.instanceMatrix.needsUpdate = true
      if (em.mesh.instanceColor) em.mesh.instanceColor.needsUpdate = true
    }
  }

  dispose() {
    this.disposed = true
    this.group.clear()
    this.ownGeometries.forEach((g) => g.dispose())
    this.ownMaterials.forEach((m) => m.dispose())
    this.ownGeometries.length = 0
    this.ownMaterials.length = 0
  }
}

function makeSeeds(count: number): Float32Array {
  const arr = new Float32Array(count * 4)
  let x = 1337
  for (let i = 0; i < arr.length; i++) {
    x = (x * 1664525 + 1013904223) >>> 0
    arr[i] = x / 4294967296
  }
  return arr
}

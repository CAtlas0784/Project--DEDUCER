import * as THREE from 'three'
import { get, getBinary, type NiagaraVfxRendererData, type NiagaraVfxSystemData } from '@/lib/api'
import { EffectLight } from './vfxLights'
import type { EmitterRuntimeDiagnostics } from '@/ui/VfxDebugPanel'
import { Container, type ModelJson } from './binary'
import type { Character } from './character'
import { buildParticleMaterial } from './material'
import type { TextureStore } from './textures'
import type { VmProgram } from './niagaraVm'
import { gpuSamples, gpuShaderSamples, MAX_PARTICLES, toParticleSamples, VmSystemSim } from './niagaraVmHost'
import type { GpuModule } from './gpuShader'

const gpuModuleCache = new Map<string, Promise<GpuModule | null>>()

function loadGpuModule(hash: string): Promise<GpuModule | null> {
  let pending = gpuModuleCache.get(hash)
  if (!pending) {
    const url = new URL(`api/vfx/gpu-shader?hash=${encodeURIComponent(hash)}`, document.baseURI).href
    pending = import(/* @vite-ignore */ url).then((m) => m as GpuModule).catch(() => null)
    gpuModuleCache.set(hash, pending)
  }
  return pending
}
import { createEmitterSimCache, evaluateEmitterAtTime, MAX_PARTICLES_PER_EMITTER, sampleCurveLut, type EmitterSimCache } from './vfxSim'

type EmitterInstance = {
  index: number
  data: NiagaraVfxRendererData
  kind: 'sprite' | 'mesh' | 'ribbon' | 'light'
  mesh?: THREE.InstancedMesh
  ribbonMesh?: THREE.Mesh
  light?: EffectLight
  geometry: THREE.BufferGeometry
  material: THREE.Material
  capacity: number
  colorAttr?: THREE.InstancedBufferAttribute
  subImageAttr?: THREE.InstancedBufferAttribute
  dynAttr?: THREE.InstancedBufferAttribute
  ribbonColorAttr?: THREE.BufferAttribute
  simCache: EmitterSimCache
  hasRealTexture: boolean
  usedRadialFallback: boolean
  usedMissingMaterialFallback: boolean
  lastDiag: EmitterRuntimeDiagnostics
}

const dummy = new THREE.Object3D()
const tmpCamQuat = new THREE.Quaternion()
const tmpCamPos = new THREE.Vector3()
const tmpWorldPos = new THREE.Vector3()
const tmpToCam = new THREE.Vector3()
const tmpUp = new THREE.Vector3()
const tmpRight = new THREE.Vector3()
const tmpFwd = new THREE.Vector3()
const tmpBasis = new THREE.Matrix4()
const tmpVel = new THREE.Vector3()

/** Deterministic Three.js renderer for NiagaraSprite, NiagaraMesh, NiagaraRibbon, and NiagaraLight emitters. */
export class NiagaraVfxGroup {
  readonly group = new THREE.Group()
  readonly data: NiagaraVfxSystemData
  readonly emitters: EmitterInstance[] = []
  attachSocket: string | null = null
  isCharacterEffect = false

  /** Off: every emitter uses the closed-form approximation (for before/after comparisons). */
  static useVm = true
  /** The system's own time at the last setTime, for diagnostics. */
  lastTime = 0
  /** Runs the cooked VectorVM scripts, when the system has them. */
  vm: VmSystemSim | null = null
  private vmEmitters = new Set<string>()
  readonly boundingRadiusMeters: number

  private disposed = false
  private readonly ownMaterials: THREE.Material[] = []
  private readonly ownGeometries: THREE.BufferGeometry[] = []

  private constructor(data: NiagaraVfxSystemData, attachSocket: string | null) {
    this.data = data
    this.attachSocket = attachSocket
    this.group.name = `vfx:${data.name}`
    let maxR = 6
    for (const r of data.renderers) {
      const sz = r.initialSize ? Math.hypot(r.initialSize[0] ?? 0, r.initialSize[1] ?? 0, r.initialSize[2] ?? 0) : 0
      const vel = r.velocity ? Math.hypot(r.velocity[0] ?? 0, r.velocity[1] ?? 0, r.velocity[2] ?? 0) : 0
      const lightR = r.lightSettings?.radiusMeters ?? 0
      const life = Math.min(4, Math.max(0.5, r.lifetimeMax ?? r.lifetimeMin ?? 1))
      const est = Math.max(sz, lightR, vel * life)
      if (Number.isFinite(est) && est > maxR) maxR = est
    }
    this.boundingRadiusMeters = Math.min(40, Math.max(6, maxR))
  }

  static async load(
    path: string,
    textures: TextureStore,
    signal?: AbortSignal,
    attachSocket: string | null = null,
  ): Promise<NiagaraVfxGroup | null> {
    const [data, program] = await Promise.all([
      get<NiagaraVfxSystemData>('vfx', { path }, signal),
      get<VmProgram>('vfx/vm', { path }, signal).catch(() => null),
    ])
    if (!data || signal?.aborted) return null
    const vfx = new NiagaraVfxGroup(data, attachSocket)
    if (program) {
      try {
        const gpuModules = new Map<string, GpuModule>()
        const hashes = [...new Set(
          program.emitters
            .filter((e) => e.simTarget !== 'CPUSim' && e.gpuShader?.hash && !e.gpuShader.dataInterfaces.some((d) => d.kind === 'unsupported'))
            .map((e) => e.gpuShader!.hash),
        )]
        // `window.deducerNoGpuShaders` (a debugging switch) keeps the hand-written kernels, to compare them with the translated shaders.
        if (hashes.length > 0 && typeof document !== 'undefined' && !(window as { deducerNoGpuShaders?: boolean }).deducerNoGpuShaders) {
          const loaded = await Promise.all(hashes.map(async (h) => [h, await loadGpuModule(h)] as const))
          for (const [h, mod] of loaded) if (mod) gpuModules.set(h, mod)
        }
        const sim = new VmSystemSim(program, undefined, gpuModules)
        if (sim.runnable) {
          for (const field of sim.fieldPaths) {
            const half = new Uint16Array(await getBinary('vfx/field', { path: field }, signal))
            const values = new Float32Array((half.length / 4) * 3)
            for (let i = 0, o = 0; i < half.length; i += 4) for (let k = 0; k < 3; k++) values[o++] = THREE.DataUtils.fromHalfFloat(half[i + k])
            sim.fields.set(field, values)
          }
          vfx.vm = sim
          for (const e of program.emitters) if (e.simTarget === 'CPUSim' && e.spawn && e.update) vfx.vmEmitters.add(e.name)
          for (const name of sim.gpuParticles().keys()) vfx.vmEmitters.add(name)
          for (const name of sim.gpuShaderData().keys()) vfx.vmEmitters.add(name)
        }
      } catch (error) {
        console.warn('VectorVM: cannot run', path, error)
      }
    }
    await vfx.build(textures, signal)
    return vfx
  }

  private async build(textures: TextureStore, signal?: AbortSignal) {
    for (let idx = 0; idx < this.data.renderers.length; idx++) {
      const r = this.data.renderers[idx]
      if (this.disposed || signal?.aborted) return

      const simCache = createEmitterSimCache()

      if (r.rendererKind === 'light') {
        const c = r.color ?? [1, 0.7, 0.35, 1]
        const radius = r.lightSettings?.radiusMeters ?? 6.0
        const lt = new EffectLight(new THREE.Color(c[0] ?? 1, c[1] ?? 0.7, c[2] ?? 0.35), 2.0, radius)
        const dummyGeom = new THREE.BufferGeometry()
        const dummyMat = new THREE.MeshBasicMaterial()
        this.ownGeometries.push(dummyGeom)
        this.ownMaterials.push(dummyMat)
        this.group.add(lt)
        this.emitters.push({
          index: idx,
          data: r,
          kind: 'light',
          light: lt,
          geometry: dummyGeom,
          material: dummyMat,
          capacity: 1,
          simCache,
          hasRealTexture: false,
          usedRadialFallback: false,
          usedMissingMaterialFallback: false,
          lastDiag: {
            emitterName: r.emitterName,
            rendererName: r.name,
            kind: 'light',
            activeParticles: 1,
            poolCapacity: 1,
            cappedAtLimit: false,
            hasRealTexture: false,
            usedRadialFallback: false,
            usedMissingMaterialFallback: false,
            usedSpawnFallback: false,
            usedVelocityFallback: false,
            usedColorFallback: r.color == null,
            simulationMode: 'light',
          },
        })
        continue
      }

      // Screen-space blur/refraction (MI_SceneBlur): it bends what is behind it and has no colour of its own, so a
      // plain sprite of it is a white blob the game never shows. Not drawn until distortion is rendered.
      if (/\/(ScreenBlur|SceneBlur)\//i.test(r.material?.parentPath ?? '') && !r.material?.baseColor) {
        console.info('VFX: screen-blur renderer not drawn', this.data.assetPath, r.emitterName)
        continue
      }

      const kind: 'sprite' | 'mesh' | 'ribbon' =
        r.rendererKind === 'mesh' && r.meshFilePath
          ? 'mesh'
          : r.rendererKind === 'ribbon'
            ? 'ribbon'
            : 'sprite'

      const built = await buildParticleMaterial(
        r.material,
        {
          rendererKind: kind,
          instanced: kind !== 'ribbon',
          subImageSize: r.subImageSize ?? [1, 1],
          subImageBlend: r.subUv?.subImageBlend ?? false,
          defaultColor: r.color ?? undefined,
        },
        textures,
      )
      const mat = built.material
      this.ownMaterials.push(mat)

      const initEval = evaluateEmitterAtTime(idx, r, 0, simCache)
      const viaVm = this.vmEmitters.has(r.emitterName)
      // A GPU emitter draws all it simulates: cutting it off would keep only the oldest, farthest ones.
      const gpu = this.vm?.gpuParticles().has(r.emitterName) || this.vm?.gpuShaderData().has(r.emitterName)
      const capacity = gpu ? MAX_PARTICLES : viaVm ? MAX_PARTICLES_PER_EMITTER : Math.min(MAX_PARTICLES_PER_EMITTER, Math.max(1, initEval.poolCapacity))

      if (kind === 'mesh' && r.meshFilePath) {
        const geom = await this.loadStaticMeshGeometry(r.meshFilePath, signal)
        if (!geom || this.disposed) continue
        this.ownGeometries.push(geom)
        const colorAttr = new THREE.InstancedBufferAttribute(new Float32Array(capacity * 4), 4)
        const subImageAttr = new THREE.InstancedBufferAttribute(new Float32Array(capacity), 1)
        geom.setAttribute('aParticleColor', colorAttr)
        geom.setAttribute('aSubImage', subImageAttr)
        const dynAttr = new THREE.InstancedBufferAttribute(new Float32Array(capacity * 4), 4)
        geom.setAttribute('aDynamicParam', dynAttr)
        const inst = new THREE.InstancedMesh(geom, mat, capacity)
        inst.count = 0
        inst.frustumCulled = false
        this.group.add(inst)
        this.emitters.push({
          index: idx,
          data: r,
          kind: 'mesh',
          mesh: inst,
          geometry: geom,
          material: mat,
          capacity,
          colorAttr,
          subImageAttr,
          dynAttr,
          simCache,
          hasRealTexture: built.hasRealTexture,
          usedRadialFallback: built.usedRadialFallback,
          usedMissingMaterialFallback: built.usedMissingMaterialFallback,
          lastDiag: {
            emitterName: r.emitterName,
            rendererName: r.name,
            kind: 'mesh',
            activeParticles: 0,
            poolCapacity: capacity,
            cappedAtLimit: initEval.cappedAtLimit,
            hasRealTexture: built.hasRealTexture,
            usedRadialFallback: built.usedRadialFallback,
            usedMissingMaterialFallback: built.usedMissingMaterialFallback,
            usedSpawnFallback: initEval.usedSpawnFallback,
            usedVelocityFallback: initEval.usedVelocityFallback,
            usedColorFallback: initEval.usedColorFallback,
            simulationMode: initEval.simulationMode,
          },
        })
      } else if (kind === 'ribbon') {
        const segs = 32
        const geom = new THREE.PlaneGeometry(1, 1, segs - 1, 1)
        const ribbonColorAttr = new THREE.BufferAttribute(new Float32Array(segs * 2 * 4).fill(1), 4)
        geom.setAttribute('color', ribbonColorAttr)
        this.ownGeometries.push(geom)
        const mesh = new THREE.Mesh(geom, mat)
        mesh.frustumCulled = false
        this.group.add(mesh)
        this.emitters.push({
          index: idx,
          data: r,
          kind: 'ribbon',
          ribbonMesh: mesh,
          geometry: geom,
          material: mat,
          capacity: segs,
          ribbonColorAttr,
          simCache,
          hasRealTexture: built.hasRealTexture,
          usedRadialFallback: built.usedRadialFallback,
          usedMissingMaterialFallback: built.usedMissingMaterialFallback,
          lastDiag: {
            emitterName: r.emitterName,
            rendererName: r.name,
            kind: 'ribbon',
            activeParticles: segs,
            poolCapacity: segs,
            cappedAtLimit: false,
            hasRealTexture: built.hasRealTexture,
            usedRadialFallback: built.usedRadialFallback,
            usedMissingMaterialFallback: built.usedMissingMaterialFallback,
            usedSpawnFallback: initEval.usedSpawnFallback,
            usedVelocityFallback: initEval.usedVelocityFallback,
            usedColorFallback: initEval.usedColorFallback,
            simulationMode: 'ribbon',
          },
        })
      } else {
        const geom = new THREE.PlaneGeometry(1, 1)
        this.ownGeometries.push(geom)
        const colorAttr = new THREE.InstancedBufferAttribute(new Float32Array(capacity * 4), 4)
        const subImageAttr = new THREE.InstancedBufferAttribute(new Float32Array(capacity), 1)
        geom.setAttribute('aParticleColor', colorAttr)
        geom.setAttribute('aSubImage', subImageAttr)
        const dynAttr = new THREE.InstancedBufferAttribute(new Float32Array(capacity * 4), 4)
        geom.setAttribute('aDynamicParam', dynAttr)
        const inst = new THREE.InstancedMesh(geom, mat, capacity)
        inst.count = 0
        inst.frustumCulled = false
        this.group.add(inst)
        this.emitters.push({
          index: idx,
          data: r,
          kind: 'sprite',
          mesh: inst,
          geometry: geom,
          material: mat,
          capacity,
          colorAttr,
          subImageAttr,
          dynAttr,
          simCache,
          hasRealTexture: built.hasRealTexture,
          usedRadialFallback: built.usedRadialFallback,
          usedMissingMaterialFallback: built.usedMissingMaterialFallback,
          lastDiag: {
            emitterName: r.emitterName,
            rendererName: r.name,
            kind: 'sprite',
            activeParticles: 0,
            poolCapacity: capacity,
            cappedAtLimit: initEval.cappedAtLimit,
            hasRealTexture: built.hasRealTexture,
            usedRadialFallback: built.usedRadialFallback,
            usedMissingMaterialFallback: built.usedMissingMaterialFallback,
            usedSpawnFallback: initEval.usedSpawnFallback,
            usedVelocityFallback: initEval.usedVelocityFallback,
            usedColorFallback: initEval.usedColorFallback,
            simulationMode: initEval.simulationMode,
          },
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

  getDiagnostics(): EmitterRuntimeDiagnostics[] {
    return this.emitters.map((e) => e.lastDiag)
  }

  setTime(timeSec: number, camera?: THREE.Camera, catchUpBudgetMs?: number) {
    if (this.disposed) return
    const t = Math.max(0, timeSec)
    this.lastTime = t
    if (camera) {
      camera.getWorldQuaternion(tmpCamQuat)
      camera.getWorldPosition(tmpCamPos)
    } else {
      tmpCamQuat.identity()
      tmpCamPos.set(0, 1.5, 4)
    }
    this.group.updateMatrixWorld(true)

    let vmSets: ReturnType<VmSystemSim['evaluate']> | null = null
    if (this.vm && NiagaraVfxGroup.useVm) {
      // The component's axes in Unreal terms (three.js swaps Y and Z).
      const m = this.group.matrixWorld.elements
      const axis = (c: number): [number, number, number] => {
        const l = Math.hypot(m[c], m[c + 1], m[c + 2]) || 1
        return [m[c] / l, m[c + 2] / l, m[c + 1] / l]
      }
      this.vm.owner = { x: axis(0), y: axis(8), z: axis(4), at: [m[12] * 100, m[14] * 100, m[13] * 100] }
      try { vmSets = this.vm.evaluate(t, catchUpBudgetMs) } catch (error) { console.warn('VectorVM: stopped', this.data.assetPath, error); this.vm = null }
    }
    const gpu = vmSets ? this.vm?.gpuParticles() : undefined
    const gpuSh = vmSets ? this.vm?.gpuShaderData() : undefined
    for (const em of this.emitters) {
      const shData = gpuSh?.get(em.data.emitterName)
      const kernel = gpu?.get(em.data.emitterName)
      const vmParticles = shData ? gpuShaderSamples(shData.shader, shData.particles)
        : kernel ? gpuSamples(kernel)
        : vmSets && this.vmEmitters.has(em.data.emitterName) ? toParticleSamples(vmSets.get(em.data.emitterName) ?? null) : null
      const sim = vmParticles
        ? {
            particles: vmParticles.slice(0, em.capacity), activeCount: Math.min(vmParticles.length, em.capacity), poolCapacity: em.capacity,
            cappedAtLimit: vmParticles.length > em.capacity, simulationMode: 'vectorvm' as const,
            usedSpawnFallback: false, usedVelocityFallback: false, usedColorFallback: false,
          }
        : evaluateEmitterAtTime(em.index, em.data, t, em.simCache)

      if (em.kind === 'light' && em.light) {
        const p = sim.particles[0]
        if (!p) {
          em.light.intensity = 0
          em.lastDiag = { ...em.lastDiag, activeParticles: 0 }
        } else {
          em.light.position.set(p.px, p.py, p.pz)
          em.light.color.setRGB(p.r, p.g, p.b)
          em.light.intensity = Math.max(0, p.a * 2.5)
          const radCurve = em.data.lightSettings?.radiusCurveMeters
          if (radCurve) {
            const tmp = [em.data.lightSettings?.radiusMeters ?? 6.0]
            sampleCurveLut(radCurve, p.normalizedAge, tmp)
            em.light.distance = Math.max(0.2, tmp[0])
          }
          em.lastDiag = { ...em.lastDiag, activeParticles: 1, usedColorFallback: sim.usedColorFallback }
        }
        continue
      }

      if (em.kind === 'ribbon' && em.ribbonMesh && em.ribbonColorAttr) {
        const segs = em.capacity
        const posAttr = em.geometry.getAttribute('position') as THREE.BufferAttribute
        const uvAttr = em.geometry.getAttribute('uv') as THREE.BufferAttribute
        const width = Math.max(0.02, em.data.ribbon?.ribbonWidthMeters ?? em.data.initialSize?.[0] ?? 0.2)
        const tilingM = em.data.ribbon?.tilingLengthMeters ?? 1.0
        const colorCurve = em.data.curves?.find((c) => c.bindingHint === 'ScaleColor')
        const baseC = em.data.color ?? [1, 1, 1, 1]
        const life = Math.max(0.2, ((em.data.lifetimeMin ?? 0.8) + (em.data.lifetimeMax ?? 0.8)) * 0.5)
        const vx = em.data.velocity?.[0] ?? 0
        const vy = em.data.velocity?.[1] ?? 0
        const vz = em.data.velocity?.[2] ?? 0
        const hasVel = Math.hypot(vx, vy, vz) > 1e-3

        // Build ordered trail points from active particles if >= 2, else along deterministic emitter trajectory
        const pts: { x: number; y: number; z: number; u: number }[] = []
        if (sim.particles.length >= 2) {
          const sorted = [...sim.particles].sort((a, b) => a.age - b.age)
          for (let i = 0; i < segs; i++) {
            const f = (i / (segs - 1)) * (sorted.length - 1)
            const i0 = Math.floor(f), i1 = Math.min(sorted.length - 1, i0 + 1)
            const frac = f - i0
            const p0 = sorted[i0], p1 = sorted[i1]
            pts.push({
              x: p0.px + (p1.px - p0.px) * frac,
              y: p0.py + (p1.py - p0.py) * frac,
              z: p0.pz + (p1.pz - p0.pz) * frac,
              u: i / (segs - 1),
            })
          }
        } else {
          for (let i = 0; i < segs; i++) {
            const u = i / (segs - 1)
            const age = u * life
            pts.push({
              x: hasVel ? vx * age : (u - 0.5) * 0.8,
              y: hasVel ? vy * age : 0.2,
              z: hasVel ? vz * age : 0,
              u,
            })
          }
        }

        const colTmp = [1, 1, 1, 1]
        let accumDist = 0
        for (let i = 0; i < segs; i++) {
          const p = pts[i]
          if (i > 0) {
            const prev = pts[i - 1]
            accumDist += Math.hypot(p.x - prev.x, p.y - prev.y, p.z - prev.z)
          }
          const next = pts[Math.min(segs - 1, i + 1)]
          const prev = pts[Math.max(0, i - 1)]
          tmpUp.set(next.x - prev.x, next.y - prev.y, next.z - prev.z)
          if (tmpUp.lengthSq() < 1e-6) tmpUp.set(0, 1, 0)
          else tmpUp.normalize()

          tmpWorldPos.set(p.x, p.y, p.z).applyMatrix4(this.group.matrixWorld)
          tmpToCam.subVectors(tmpCamPos, tmpWorldPos).normalize()
          tmpRight.crossVectors(tmpUp, tmpToCam)
          if (tmpRight.lengthSq() < 1e-6) tmpRight.set(1, 0, 0)
          else tmpRight.normalize()

          const w = width * 0.5 * (1 - p.u * 0.35)
          posAttr.setXYZ(i, p.x - tmpRight.x * w, p.y - tmpRight.y * w, p.z - tmpRight.z * w)
          posAttr.setXYZ(segs + i, p.x + tmpRight.x * w, p.y + tmpRight.y * w, p.z + tmpRight.z * w)

          const uvX = tilingM > 1e-4 ? accumDist / tilingM : p.u
          uvAttr.setXY(i, uvX, 0)
          uvAttr.setXY(segs + i, uvX, 1)

          if (colorCurve) sampleCurveLut(colorCurve, p.u, colTmp)
          else { colTmp[0] = 1; colTmp[1] = 1; colTmp[2] = 1; colTmp[3] = 1 - p.u }
          const cr = (baseC[0] ?? 1) * colTmp[0]
          const cg = (baseC[1] ?? 1) * colTmp[1]
          const cb = (baseC[2] ?? 1) * colTmp[2]
          const ca = (baseC[3] ?? 1) * colTmp[3] * (1 - p.u)
          em.ribbonColorAttr.setXYZW(i, cr, cg, cb, ca)
          em.ribbonColorAttr.setXYZW(segs + i, cr, cg, cb, ca)
        }
        posAttr.needsUpdate = true
        uvAttr.needsUpdate = true
        em.ribbonColorAttr.needsUpdate = true
        em.geometry.computeVertexNormals()
        em.lastDiag = {
          ...em.lastDiag,
          activeParticles: segs,
          usedSpawnFallback: sim.usedSpawnFallback,
          usedVelocityFallback: sim.usedVelocityFallback,
          usedColorFallback: sim.usedColorFallback,
        }
        continue
      }

      if (!em.mesh) continue
      const activeCount = Math.min(em.capacity, sim.activeCount)
      em.mesh.count = activeCount
      em.mesh.visible = activeCount > 0

      const align = em.data.alignment.toLowerCase()
      const facing = em.data.facingMode.toLowerCase()
      const camOffset = em.data.cameraOffsetMeters ?? 0

      for (let i = 0; i < activeCount; i++) {
        const p = sim.particles[i]
        dummy.position.set(p.px, p.py, p.pz)

        if (camOffset !== 0) {
          tmpWorldPos.copy(dummy.position).applyMatrix4(this.group.matrixWorld)
          tmpToCam.subVectors(tmpCamPos, tmpWorldPos).normalize()
          dummy.position.addScaledVector(tmpToCam, camOffset)
        }

        if (em.kind === 'sprite') {
          if (align.includes('velocity') && Math.hypot(p.vx, p.vy, p.vz) > 1e-4) {
            tmpUp.set(p.vx, p.vy, p.vz).normalize()
            tmpWorldPos.copy(dummy.position).applyMatrix4(this.group.matrixWorld)
            tmpToCam.subVectors(tmpCamPos, tmpWorldPos).normalize()
            tmpRight.crossVectors(tmpUp, tmpToCam)
            if (tmpRight.lengthSq() < 1e-6) tmpRight.set(1, 0, 0)
            else tmpRight.normalize()
            tmpFwd.crossVectors(tmpRight, tmpUp).normalize()
            tmpBasis.makeBasis(tmpRight, tmpUp, tmpFwd)
            dummy.quaternion.setFromRotationMatrix(tmpBasis)
          } else if (facing.includes('custom') && (p.facing ?? em.data.customFacingVector)) {
            // Unreal: the facing vector is the sprite plane's normal; a custom alignment only turns the sprite
            // within that plane (its up). A ground decal faces up and lies flat whatever the alignment says.
            const cfv = p.facing ?? em.data.customFacingVector!
            tmpFwd.set(cfv[0], cfv[1], cfv[2]).normalize()
            const cav = align.includes('custom') ? (p.align ?? em.data.customAlignmentVector) : null
            if (cav) tmpUp.set(cav[0], cav[1], cav[2])
            else tmpUp.set(0, 1, 0)
            tmpRight.crossVectors(tmpUp, tmpFwd)
            if (tmpRight.lengthSq() < 1e-6) tmpRight.set(1, 0, 0).cross(tmpFwd)
            if (tmpRight.lengthSq() < 1e-6) tmpRight.set(0, 0, 1)
            tmpRight.normalize()
            tmpUp.crossVectors(tmpFwd, tmpRight).normalize()
            tmpBasis.makeBasis(tmpRight, tmpUp, tmpFwd)
            dummy.quaternion.setFromRotationMatrix(tmpBasis)
          } else if (align.includes('custom') && (p.align ?? em.data.customAlignmentVector)) {
            const cav = p.align ?? em.data.customAlignmentVector!
            tmpUp.set(cav[0], cav[1], cav[2]).normalize()
            tmpWorldPos.copy(dummy.position).applyMatrix4(this.group.matrixWorld)
            tmpToCam.subVectors(tmpCamPos, tmpWorldPos).normalize()
            tmpRight.crossVectors(tmpUp, tmpToCam)
            if (tmpRight.lengthSq() < 1e-6) tmpRight.set(1, 0, 0)
            else tmpRight.normalize()
            tmpFwd.crossVectors(tmpRight, tmpUp).normalize()
            tmpBasis.makeBasis(tmpRight, tmpUp, tmpFwd)
            dummy.quaternion.setFromRotationMatrix(tmpBasis)
          } else {
            dummy.quaternion.copy(tmpCamQuat)
          }
          if (p.rotDeg !== 0) dummy.rotateZ(THREE.MathUtils.degToRad(p.rotDeg))
          dummy.scale.set(p.sx, p.sy, 1)
        } else {
          const mFace = (em.data.meshSettings?.meshFacingMode ?? facing).toLowerCase()
          if (mFace.includes('velocity') && tmpVel.set(p.vx, p.vy, p.vz).lengthSq() > 1e-6) {
            tmpVel.normalize()
            dummy.quaternion.setFromUnitVectors(tmpUp.set(0, 1, 0), tmpVel)
          } else if (mFace.includes('cameraplane') || mFace.includes('cameraposition')) {
            dummy.quaternion.copy(tmpCamQuat)
          } else {
            dummy.rotation.set(
              THREE.MathUtils.degToRad(p.rxDeg),
              THREE.MathUtils.degToRad(p.ryDeg),
              THREE.MathUtils.degToRad(p.rzDeg),
            )
          }
          dummy.scale.set(p.sx, p.sy, p.sz)
        }

        dummy.updateMatrix()
        em.mesh.setMatrixAt(i, dummy.matrix)
        if (em.colorAttr) em.colorAttr.setXYZW(i, p.r, p.g, p.b, p.a)
        if (em.subImageAttr) em.subImageAttr.setX(i, p.subImage)
        if (em.dynAttr) em.dynAttr.setXYZW(i, p.d0, p.d1, p.d2, p.d3)
      }

      em.mesh.instanceMatrix.needsUpdate = true
      if (em.colorAttr) em.colorAttr.needsUpdate = true
      if (em.subImageAttr) em.subImageAttr.needsUpdate = true
      if (em.dynAttr) em.dynAttr.needsUpdate = true

      em.lastDiag = {
        ...em.lastDiag,
        activeParticles: activeCount,
        cappedAtLimit: sim.cappedAtLimit,
        usedSpawnFallback: sim.usedSpawnFallback,
        usedVelocityFallback: sim.usedVelocityFallback,
        usedColorFallback: sim.usedColorFallback,
        simulationMode: sim.simulationMode,
      }
    }
    let anyActive = false
    for (const em of this.emitters) {
      if (em.kind === 'light') { if (em.light && em.light.intensity > 0) { anyActive = true; break } }
      else if (em.kind === 'ribbon') { if (em.ribbonMesh?.visible) { anyActive = true; break } }
      else if (em.mesh?.visible && em.mesh.count > 0) { anyActive = true; break }
    }
    this.group.userData.hasActiveParticles = anyActive
  }

  dispose() {
    for (const em of this.emitters) em.light?.dispose()
    this.disposed = true
    this.group.clear()
    this.ownGeometries.forEach((g) => g.dispose())
    this.ownMaterials.forEach((m) => m.dispose())
    this.ownGeometries.length = 0
    this.ownMaterials.length = 0
  }
}

// Lets self-tests switch the VectorVM path off and on for before/after captures.
if (typeof window !== 'undefined') (window as unknown as { deducerVfx?: typeof NiagaraVfxGroup }).deducerVfx = NiagaraVfxGroup

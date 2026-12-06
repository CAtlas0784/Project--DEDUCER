import type { NiagaraVfxCurveData, NiagaraVfxRendererData } from '@/lib/api'

export const MAX_PARTICLES_PER_EMITTER = 2000

export type ParticleSample = {
  spawnIndex: number
  age: number
  lifetime: number
  normalizedAge: number
  px: number
  py: number
  pz: number
  vx: number
  vy: number
  vz: number
  sx: number
  sy: number
  sz: number
  r: number
  g: number
  b: number
  a: number
  subImage: number
  rotDeg: number
  rxDeg: number
  ryDeg: number
  rzDeg: number
  /** Niagara DynamicMaterialParameters Parameter0 X/Y/Z/W at this age (0 when not authored). */
  d0: number
  d1: number
  d2: number
  d3: number
  /** Per-particle sprite alignment / facing (three.js space), when the emitter writes them (VectorVM). */
  align?: [number, number, number]
  facing?: [number, number, number]
}

export type EmitterSimResult = {
  particles: ParticleSample[]
  activeCount: number
  poolCapacity: number
  cappedAtLimit: boolean
  simulationMode: 'closed-form' | 'hybrid-checkpoint' | 'vectorvm'
  usedSpawnFallback: boolean
  usedVelocityFallback: boolean
  usedColorFallback: boolean
}

type CheckpointParticle = {
  spawnIndex: number
  spawnTime: number
  lifetime: number
  px: number
  py: number
  pz: number
  vx: number
  vy: number
  vz: number
}

type Checkpoint = {
  step: number
  time: number
  nextSpawnIdx: number
  particles: CheckpointParticle[]
}

export type EmitterSimCache = {
  checkpoints: Map<number, Checkpoint>
}

export function createEmitterSimCache(): EmitterSimCache {
  return { checkpoints: new Map() }
}

/** Deterministic splitmix32 hash returning [0, 1). */
export function hashSeed(emitterIndex: number, spawnIndex: number, salt: number): number {
  let z = (Math.imul(emitterIndex + 1, 0x9e3779b1) ^ Math.imul(spawnIndex + 1, 0x85ebca77) ^ Math.imul(salt + 1, 0xc2b2ae3d)) >>> 0
  z = (z + 0x9e3779b9) >>> 0
  z = Math.imul(z ^ (z >>> 16), 0x85ebca6b) >>> 0
  z = Math.imul(z ^ (z >>> 13), 0xc2b2ae35) >>> 0
  z = (z ^ (z >>> 16)) >>> 0
  return z / 4294967296
}

/** Linearly samples a ShaderLUT curve over normalized age [0, 1] (preserving HDR values). */
export function sampleCurveLut(curve: NiagaraVfxCurveData, normalizedAge: number, out: number[]): void {
  const ch = Math.max(1, curve.channelCount | 0)
  const count = Math.floor(curve.samples.length / ch)
  if (count <= 0) return
  if (count === 1) {
    for (let c = 0; c < ch; c++) out[c] = curve.samples[c] ?? 0
    return
  }
  const minT = curve.minTime ?? 0
  const maxT = curve.maxTime > minT ? curve.maxTime : 1
  const u = Math.min(1, Math.max(0, (normalizedAge - minT) / Math.max(1e-5, maxT - minT)))
  const f = u * (count - 1)
  const i0 = Math.min(count - 1, Math.floor(f))
  const i1 = Math.min(count - 1, i0 + 1)
  const frac = f - i0
  const b0 = i0 * ch
  const b1 = i1 * ch
  for (let c = 0; c < ch; c++) {
    const v0 = curve.samples[b0 + c] ?? 0
    const v1 = curve.samples[b1 + c] ?? v0
    out[c] = v0 + (v1 - v0) * frac
  }
}

function findCurve(data: NiagaraVfxRendererData, hint: string): NiagaraVfxCurveData | undefined {
  return data.curves?.find((c) => c.bindingHint?.toLowerCase() === hint.toLowerCase())
}

function resolveSpawnPlan(data: NiagaraVfxRendererData) {
  const lifeMin = data.lifetimeMin ?? 1.0
  const lifeMax = Math.max(lifeMin, data.lifetimeMax ?? lifeMin)

  type SpawnEventSource = { type: 'Burst' | 'Rate'; spawnTime: number; burstCount: number; rate: number }
  const sources: SpawnEventSource[] = []
  let usedSpawnFallback = false

  if (data.spawnInfos && data.spawnInfos.length > 0) {
    let anyConcrete = false
    for (const si of data.spawnInfos) {
      if (si.type === 'Burst' && si.burstCountMax != null && si.burstCountMax > 0) {
        anyConcrete = true
        sources.push({ type: 'Burst', spawnTime: si.spawnTime, burstCount: Math.round(((si.burstCountMin ?? si.burstCountMax) + si.burstCountMax) * 0.5), rate: 0 })
      } else if (si.type === 'Rate' && si.rateMax != null && si.rateMax > 0) {
        anyConcrete = true
        sources.push({ type: 'Rate', spawnTime: si.spawnTime, burstCount: 0, rate: ((si.rateMin ?? si.rateMax) + si.rateMax) * 0.5 })
      }
    }
    if (!anyConcrete) {
      usedSpawnFallback = true
      const hasBurstOnly = data.spawnInfos.some((s) => s.type === 'Burst') && !data.spawnInfos.some((s) => s.type === 'Rate')
      const noMotion = data.velocity == null && data.velocitySpec == null && data.shapeLocation == null
      const fallbackBurst = data.rendererKind === 'mesh' || noMotion ? 1 : 12
      sources.push(hasBurstOnly || noMotion ? { type: 'Burst', spawnTime: 0, burstCount: fallbackBurst, rate: 0 } : { type: 'Rate', spawnTime: 0, burstCount: 0, rate: 12 })
    }
  } else if (data.spawnRate != null && data.spawnRate > 0) {
    sources.push({ type: 'Rate', spawnTime: 0, burstCount: 0, rate: data.spawnRate })
  } else if (data.burstCount != null && data.burstCount > 0) {
    sources.push({ type: 'Burst', spawnTime: 0, burstCount: data.burstCount, rate: 0 })
  } else {
    usedSpawnFallback = true
    const noMotion = data.velocity == null && data.velocitySpec == null && data.shapeLocation == null
    if (data.rendererKind === 'mesh' || noMotion) sources.push({ type: 'Burst', spawnTime: 0, burstCount: 1, rate: 0 })
    else sources.push({ type: 'Rate', spawnTime: 0, burstCount: 0, rate: 12 })
  }

  const loopBehavior = data.loopBehavior ?? (data.isLooping === false ? 'Once' : 'Infinite')
  const loopDelay = Math.max(0, data.loopDelay ?? 0)
  const loopDuration = Math.max(0.05, data.loopDuration && data.loopDuration > 0 ? data.loopDuration : lifeMax)
  const maxLoops = loopBehavior === 'Once' ? 1 : loopBehavior === 'Multiple' ? Math.max(1, data.loopCount ?? 1) : Number.POSITIVE_INFINITY

  let estPeak = 0
  for (const s of sources) {
    estPeak += s.type === 'Burst' ? s.burstCount : Math.ceil(s.rate * lifeMax) + 1
  }
  const poolCapacity = Math.min(MAX_PARTICLES_PER_EMITTER, Math.max(1, estPeak))
  return { lifeMin, lifeMax, sources, loopBehavior, loopDelay, loopDuration, maxLoops, poolCapacity, usedSpawnFallback }
}

function sampleInitialPosition(emitterIndex: number, spawnIndex: number, data: NiagaraVfxRendererData): [number, number, number] {
  const sl = data.shapeLocation
  if (!sl) return [0, 0, 0]
  const u0 = hashSeed(emitterIndex, spawnIndex, 10)
  const u1 = hashSeed(emitterIndex, spawnIndex, 11)
  const u2 = hashSeed(emitterIndex, spawnIndex, 12)
  let x = 0, y = 0, z = 0

  switch (sl.shape) {
    case 'Box': {
      const bx = sl.boxSize?.[0] ?? 1, by = sl.boxSize?.[1] ?? 1, bz = sl.boxSize?.[2] ?? 1
      x = (u0 - 0.5) * bx; y = (u1 - 0.5) * by; z = (u2 - 0.5) * bz
      break
    }
    case 'Plane': {
      const px = sl.planeSize?.[0] ?? 1, pz = sl.planeSize?.[1] ?? 1
      x = (u0 - 0.5) * px; z = (u1 - 0.5) * pz
      break
    }
    case 'Cylinder': {
      const rad = sl.cylinderRadius ?? 0.5
      const h = sl.cylinderHeight ?? 1
      const ang = u0 * Math.PI * 2
      const r = sl.surfaceOnly ? rad : rad * Math.sqrt(u1)
      x = Math.cos(ang) * r
      z = Math.sin(ang) * r
      y = (u2 - 0.5) * h
      break
    }
    case 'Ring': {
      const rad = sl.ringRadius ?? 0.5
      const cov = Math.min(1, Math.max(0.01, sl.discCoverage ?? 1))
      const ang = u0 * Math.PI * 2 * cov
      const r = rad * (0.9 + 0.1 * u1)
      x = Math.cos(ang) * r
      z = Math.sin(ang) * r
      break
    }
    case 'Torus': {
      const R = sl.torusLargeRadius ?? 0.6
      const r = sl.torusHandleRadius ?? 0.15
      const theta = u0 * Math.PI * 2
      const phi = u1 * Math.PI * 2
      x = (R + r * Math.cos(phi)) * Math.cos(theta)
      z = (R + r * Math.cos(phi)) * Math.sin(theta)
      y = r * Math.sin(phi)
      break
    }
    default: {
      // Sphere
      const rad = sl.sphereRadius ?? 0.25
      const theta = u0 * Math.PI * 2
      const cosPhi = 2 * u1 - 1
      const sinPhi = Math.sqrt(Math.max(0, 1 - cosPhi * cosPhi))
      const r = rad * Math.cbrt(u2)
      x = r * sinPhi * Math.cos(theta)
      y = r * cosPhi
      z = r * sinPhi * Math.sin(theta)
      break
    }
  }

  if (sl.scale) {
    x *= sl.scale[0] ?? 1; y *= sl.scale[1] ?? 1; z *= sl.scale[2] ?? 1
  }
  if (sl.offset) {
    x += sl.offset[0] ?? 0; y += sl.offset[1] ?? 0; z += sl.offset[2] ?? 0
  }
  return [x, y, z]
}

function sampleInitialVelocity(
  emitterIndex: number,
  spawnIndex: number,
  p0: [number, number, number],
  data: NiagaraVfxRendererData,
): { vel: [number, number, number]; usedFallback: boolean } {
  const vs = data.velocitySpec
  const u0 = hashSeed(emitterIndex, spawnIndex, 20)
  const u1 = hashSeed(emitterIndex, spawnIndex, 21)
  const u2 = hashSeed(emitterIndex, spawnIndex, 22)

  if (vs) {
    if (vs.mode === 'InCone') {
      const sMin = vs.coneSpeedMin ?? 1, sMax = vs.coneSpeedMax ?? sMin
      const spd = sMin + (sMax - sMin) * u0
      const halfRad = ((vs.coneAngleDeg ?? 30) * 0.5 * Math.PI) / 180
      const cosA = Math.cos(halfRad)
      const cosTheta = cosA + (1 - cosA) * u1
      const sinTheta = Math.sqrt(Math.max(0, 1 - cosTheta * cosTheta))
      const phi = u2 * Math.PI * 2
      return { vel: [spd * sinTheta * Math.cos(phi), spd * cosTheta, spd * sinTheta * Math.sin(phi)], usedFallback: false }
    }
    if (vs.mode === 'FromPoint') {
      const sMin = vs.pointSpeedMin ?? 1, sMax = vs.pointSpeedMax ?? sMin
      const spd = sMin + (sMax - sMin) * u0
      const ox = vs.pointOrigin?.[0] ?? 0, oy = vs.pointOrigin?.[1] ?? 0, oz = vs.pointOrigin?.[2] ?? 0
      let dx = p0[0] - ox, dy = p0[1] - oy, dz = p0[2] - oz
      const len = Math.hypot(dx, dy, dz)
      if (len > 1e-4) { dx /= len; dy /= len; dz /= len }
      else {
        const theta = u1 * Math.PI * 2
        const cosPhi = 2 * u2 - 1
        const sinPhi = Math.sqrt(Math.max(0, 1 - cosPhi * cosPhi))
        dx = sinPhi * Math.cos(theta); dy = cosPhi; dz = sinPhi * Math.sin(theta)
      }
      return { vel: [dx * spd, dy * spd, dz * spd], usedFallback: false }
    }
    if (vs.linearMin || vs.linearMax) {
      const mn = vs.linearMin ?? vs.linearMax ?? [0, 0, 0]
      const mx = vs.linearMax ?? vs.linearMin ?? [0, 0, 0]
      return {
        vel: [
          mn[0] + (mx[0] - mn[0]) * u0,
          mn[1] + (mx[1] - mn[1]) * u1,
          mn[2] + (mx[2] - mn[2]) * u2,
        ],
        usedFallback: false,
      }
    }
  }

  if (data.velocity) {
    return { vel: [data.velocity[0] ?? 0, data.velocity[1] ?? 0, data.velocity[2] ?? 0], usedFallback: false }
  }
  return { vel: [0, 0, 0], usedFallback: true }
}

function curlNoiseVec(x: number, y: number, z: number, freq: number): [number, number, number] {
  const fx = x * freq, fy = y * freq, fz = z * freq
  const nx = Math.sin(fy * 1.7 + fz * 1.3) - Math.cos(fz * 1.9 - fx * 0.7)
  const ny = Math.sin(fz * 1.5 + fx * 1.1) - Math.cos(fx * 1.6 - fy * 0.9)
  const nz = Math.sin(fx * 1.8 + fy * 1.2) - Math.cos(fy * 1.4 - fz * 1.1)
  return [nx, ny, nz]
}

export function evaluateEmitterAtTime(
  emitterIndex: number,
  data: NiagaraVfxRendererData,
  timeSec: number,
  cache?: EmitterSimCache,
): EmitterSimResult {
  const t = Math.max(0, timeSec)
  const plan = resolveSpawnPlan(data)

  // Check if CurlNoiseForce has explicit non-zero strength (Stateless module inputs)
  const curlMod = data.modules?.find((m) => m.name === 'CurlNoiseForce' && m.inputs && typeof m.inputs['noiseStrength'] === 'number')
  const curlStrength = curlMod ? Number(curlMod.inputs!['noiseStrength']) || 0 : 0
  const curlFreq = curlMod ? Number(curlMod.inputs!['noiseFrequency']) || 1 : 1
  const useHybrid = curlStrength > 1e-4

  const colorCurve = findCurve(data, 'ScaleColor')
  const alphaCurve = findCurve(data, 'ScaleAlpha')
  const spriteSizeCurve = findCurve(data, 'ScaleSpriteSize')
  const meshSizeCurve = findCurve(data, 'ScaleMeshSize')
  const subUvCurve = data.subUv?.frameIndexCurve ?? findCurve(data, 'SubUVAnimation')
  const dynCurves = (['X', 'Y', 'Z', 'W'] as const).map((c) => findCurve(data, `DynamicParam0.${c}`))

  const baseColor = data.color ?? [1, 1, 1, 1]
  const usedColorFallback = data.color == null && !colorCurve
  const baseSize = data.initialSize ?? [0.25, 0.25, 0.25]

  const gx = (data.gravity?.[0] ?? 0) + (data.acceleration?.[0] ?? 0)
  const gy = (data.gravity?.[1] ?? 0) + (data.acceleration?.[1] ?? 0)
  const gz = (data.gravity?.[2] ?? 0) + (data.acceleration?.[2] ?? 0)
  const drag = Math.max(0, data.drag ?? 0)

  // Closed-form only needs spawns still alive at t. Hybrid mode re-collects from its checkpoint below.
  let events = collectSpawnEvents(plan, Math.max(0, t - plan.lifeMax), t)

  let usedVelocityFallback = false
  const samples: ParticleSample[] = []
  const cTmp = [1, 1, 1, 1]
  const aTmp = [1]
  const sTmp = [1, 1, 1]
  const fTmp = [0]

  if (useHybrid && cache) {
    // Fixed-step 60Hz deterministic simulation with 0.5s checkpoints
    const dt = 1 / 60
    const targetStep = Math.round(t / dt)
    const cpIntervalSteps = 30 // 0.5s
    const cpKey = Math.floor(targetStep / cpIntervalSteps) * cpIntervalSteps
    let cp = cache.checkpoints.get(cpKey)
    if (!cp) {
      // Find nearest earlier checkpoint or start from 0
      let bestStep = 0
      for (const k of cache.checkpoints.keys()) {
        if (k <= targetStep && k > bestStep) bestStep = k
      }
      cp = cache.checkpoints.get(bestStep) ?? { step: 0, time: 0, nextSpawnIdx: 0, particles: [] }
    }
    // Stepping from cp must see every spawn after cp.time, not only those alive at t;
    // otherwise checkpoints written on the way are missing particles and a later scrub-back loses them.
    events = collectSpawnEvents(plan, cp.time, t).sort((a, b) => a.spawnTime - b.spawnTime || a.spawnIndex - b.spawnIndex)
    let evPtr = 0

    let state = cp.particles.map((p) => ({ ...p }))
    let curStep = cp.step
    while (curStep < targetStep) {
      curStep++
      const stepT = curStep * dt
      // Spawn events falling in ((curStep-1)*dt, curStep*dt]
      const prevT = (curStep - 1) * dt
      while (evPtr < events.length && events[evPtr].spawnTime <= prevT) evPtr++
      for (; evPtr < events.length && events[evPtr].spawnTime <= stepT; evPtr++) {
        const ev = events[evPtr]
        if (state.length < MAX_PARTICLES_PER_EMITTER) {
          const lRand = hashSeed(emitterIndex, ev.spawnIndex, 1)
          const life = plan.lifeMin + (plan.lifeMax - plan.lifeMin) * lRand
          const p0 = sampleInitialPosition(emitterIndex, ev.spawnIndex, data)
          const v0 = sampleInitialVelocity(emitterIndex, ev.spawnIndex, p0, data)
          if (v0.usedFallback) usedVelocityFallback = true
          state.push({ spawnIndex: ev.spawnIndex, spawnTime: ev.spawnTime, lifetime: life, px: p0[0], py: p0[1], pz: p0[2], vx: v0.vel[0], vy: v0.vel[1], vz: v0.vel[2] })
        }
      }
      // Step physics
      const alive: CheckpointParticle[] = []
      for (const p of state) {
        const age = stepT - p.spawnTime
        if (age > p.lifetime) continue
        const [cx, cy, cz] = curlNoiseVec(p.px, p.py, p.pz, curlFreq)
        p.vx += (gx + cx * curlStrength) * dt
        p.vy += (gy + cy * curlStrength) * dt
        p.vz += (gz + cz * curlStrength) * dt
        if (drag > 1e-4) {
          const damp = Math.exp(-drag * dt)
          p.vx *= damp; p.vy *= damp; p.vz *= damp
        }
        p.px += p.vx * dt; p.py += p.vy * dt; p.pz += p.vz * dt
        alive.push(p)
      }
      state = alive
      if (curStep % cpIntervalSteps === 0 && !cache.checkpoints.has(curStep)) {
        cache.checkpoints.set(curStep, { step: curStep, time: stepT, nextSpawnIdx: 0, particles: state.map((p) => ({ ...p })) })
      }
    }

    for (const p of state) {
      const age = Math.max(0, t - p.spawnTime)
      if (age > p.lifetime) continue
      const u = Math.min(1, Math.max(0, age / Math.max(1e-4, p.lifetime)))
      samples.push(finalizeSample(emitterIndex, p.spawnIndex, age, p.lifetime, u, p.px, p.py, p.pz, p.vx, p.vy, p.vz, data, baseColor, baseSize, colorCurve, alphaCurve, spriteSizeCurve, meshSizeCurve, subUvCurve, cTmp, aTmp, sTmp, fTmp, dynCurves))
    }
  } else {
    // Analytical closed-form O(1) evaluation
    for (let i = 0; i < events.length; i++) {
      if (samples.length >= MAX_PARTICLES_PER_EMITTER) break
      const ev = events[i]
      const age = t - ev.spawnTime
      const lRand = hashSeed(emitterIndex, ev.spawnIndex, 1)
      const life = Math.max(0.02, plan.lifeMin + (plan.lifeMax - plan.lifeMin) * lRand)
      if (age < 0 || age > life) continue

      const p0 = sampleInitialPosition(emitterIndex, ev.spawnIndex, data)
      const v0 = sampleInitialVelocity(emitterIndex, ev.spawnIndex, p0, data)
      if (v0.usedFallback) usedVelocityFallback = true

      let px: number, py: number, pz: number, vx: number, vy: number, vz: number
      if (drag > 1e-4) {
        const expD = Math.exp(-drag * age)
        const invK = 1 / drag
        const oneMinus = (1 - expD) * invK
        const axK = gx * invK, ayK = gy * invK, azK = gz * invK
        px = p0[0] + (v0.vel[0] - axK) * oneMinus + axK * age
        py = p0[1] + (v0.vel[1] - ayK) * oneMinus + ayK * age
        pz = p0[2] + (v0.vel[2] - azK) * oneMinus + azK * age
        vx = v0.vel[0] * expD + axK * (1 - expD)
        vy = v0.vel[1] * expD + ayK * (1 - expD)
        vz = v0.vel[2] * expD + azK * (1 - expD)
      } else {
        const halfT2 = 0.5 * age * age
        px = p0[0] + v0.vel[0] * age + gx * halfT2
        py = p0[1] + v0.vel[1] * age + gy * halfT2
        pz = p0[2] + v0.vel[2] * age + gz * halfT2
        vx = v0.vel[0] + gx * age
        vy = v0.vel[1] + gy * age
        vz = v0.vel[2] + gz * age
      }

      const u = Math.min(1, Math.max(0, age / life))
      samples.push(finalizeSample(emitterIndex, ev.spawnIndex, age, life, u, px, py, pz, vx, vy, vz, data, baseColor, baseSize, colorCurve, alphaCurve, spriteSizeCurve, meshSizeCurve, subUvCurve, cTmp, aTmp, sTmp, fTmp, dynCurves))
    }
  }

  return {
    particles: samples,
    activeCount: samples.length,
    poolCapacity: Math.max(plan.poolCapacity, samples.length),
    cappedAtLimit: events.length > MAX_PARTICLES_PER_EMITTER,
    simulationMode: useHybrid ? 'hybrid-checkpoint' : 'closed-form',
    usedSpawnFallback: plan.usedSpawnFallback,
    usedVelocityFallback,
    usedColorFallback,
  }
}

type SpawnPlan = ReturnType<typeof resolveSpawnPlan>

/**
 * Spawn events with spawnTime in [windowMin, t]. spawnIndex is a pure function of
 * (loop, source, k) so a particle keeps the same seed whatever time is queried.
 */
function collectSpawnEvents(plan: SpawnPlan, windowMin: number, t: number): { spawnIndex: number; spawnTime: number }[] {
  const events: { spawnIndex: number; spawnTime: number }[] = []
  const period = plan.loopDelay + plan.loopDuration
  const lastLoop = Math.floor(t / period)
  const maxLoopIdx = Number.isFinite(plan.maxLoops) ? Math.min(plan.maxLoops - 1, lastLoop) : lastLoop
  const minLoopIdx = Math.max(0, Math.floor(windowMin / period) - 1)

  // Fixed per-source slot counts per loop -> stable index bases.
  const slotCounts = plan.sources.map((s) =>
    s.type === 'Burst' ? s.burstCount : Math.floor(Math.max(0, plan.loopDuration - s.spawnTime) * s.rate + 1e-6) + 1,
  )
  const perLoop = Math.max(1, slotCounts.reduce((a, b) => a + b, 0))

  for (let loopIdx = minLoopIdx; loopIdx <= maxLoopIdx; loopIdx++) {
    const loopStart = loopIdx * period + plan.loopDelay
    if (loopStart > t) break
    let base = loopIdx * perLoop
    for (let si = 0; si < plan.sources.length; si++) {
      const s = plan.sources[si]
      if (s.type === 'Burst') {
        const st = loopStart + s.spawnTime
        if (st >= windowMin && st <= t) {
          for (let b = 0; b < s.burstCount; b++) events.push({ spawnIndex: base + b, spawnTime: st })
        }
      } else {
        const interval = 1 / Math.max(0.01, s.rate)
        const first = loopStart + s.spawnTime
        const kMax = Math.min(slotCounts[si] - 1, Math.floor((t - first) / interval))
        const kMin = Math.max(0, Math.ceil((windowMin - first) / interval))
        for (let k = kMin; k <= kMax; k++) events.push({ spawnIndex: base + k, spawnTime: first + k * interval })
      }
      base += slotCounts[si]
    }
  }
  return events
}

function finalizeSample(
  emitterIndex: number,
  spawnIndex: number,
  age: number,
  lifetime: number,
  u: number,
  px: number,
  py: number,
  pz: number,
  vx: number,
  vy: number,
  vz: number,
  data: NiagaraVfxRendererData,
  baseColor: number[],
  baseSize: number[],
  colorCurve: NiagaraVfxCurveData | undefined,
  alphaCurve: NiagaraVfxCurveData | undefined,
  spriteSizeCurve: NiagaraVfxCurveData | undefined,
  meshSizeCurve: NiagaraVfxCurveData | undefined,
  subUvCurve: NiagaraVfxCurveData | undefined,
  cTmp: number[],
  aTmp: number[],
  sTmp: number[],
  fTmp: number[],
  dynCurves: (NiagaraVfxCurveData | undefined)[],
): ParticleSample {
  let r = baseColor[0] ?? 1, g = baseColor[1] ?? 1, b = baseColor[2] ?? 1, a = baseColor[3] ?? 1
  if (colorCurve) {
    sampleCurveLut(colorCurve, u, cTmp)
    r *= cTmp[0] ?? 1; g *= cTmp[1] ?? 1; b *= cTmp[2] ?? 1; a *= cTmp[3] ?? 1
  }
  if (alphaCurve) {
    sampleCurveLut(alphaCurve, u, aTmp)
    a *= aTmp[0] ?? 1
  }

  let sx = baseSize[0] ?? 0.25, sy = baseSize[1] ?? sx, sz = baseSize[2] ?? sx
  if (data.rendererKind === 'mesh' && meshSizeCurve) {
    sampleCurveLut(meshSizeCurve, u, sTmp)
    sx *= sTmp[0] ?? 1; sy *= sTmp[1] ?? 1; sz *= sTmp[2] ?? 1
  } else if (spriteSizeCurve) {
    sampleCurveLut(spriteSizeCurve, u, sTmp)
    sx *= sTmp[0] ?? 1; sy *= sTmp[1] ?? sTmp[0] ?? 1
  }

  const totalFrames = Math.max(1, (data.subImageSize[0] || 1) * (data.subImageSize[1] || 1))
  let subImage = 0
  if (totalFrames > 1) {
    if (subUvCurve) {
      sampleCurveLut(subUvCurve, u, fTmp)
      subImage = Math.max(0, Math.min(totalFrames - 0.001, fTmp[0] * totalFrames))
    } else if (data.subUv?.animationMode?.toLowerCase().includes('random')) {
      subImage = Math.floor(hashSeed(emitterIndex, spawnIndex, 40) * totalFrames)
    } else {
      const rate = data.subUv?.playRate ?? 1
      const start = data.subUv?.startFrame ?? 0
      subImage = (start + u * totalFrames * rate) % totalFrames
    }
  }

  const rotDeg = (data.spriteRotationDeg ?? 0) + (data.spriteRotationRateDegPerSec ?? 0) * age
  const rxDeg = (data.meshSettings?.meshRotationEulerDeg?.[0] ?? 0) + (data.meshSettings?.rotationRateDegPerSec?.[0] ?? 0) * age
  const ryDeg = (data.meshSettings?.meshRotationEulerDeg?.[1] ?? 0) + (data.meshSettings?.rotationRateDegPerSec?.[1] ?? 0) * age
  const rzDeg = (data.meshSettings?.meshRotationEulerDeg?.[2] ?? 0) + (data.meshSettings?.rotationRateDegPerSec?.[2] ?? 0) * age

  const dyn = [0, 0, 0, 0]
  for (let c = 0; c < 4; c++) {
    const cv = dynCurves[c]
    if (cv) { sampleCurveLut(cv, u, fTmp); dyn[c] = fTmp[0] }
  }

  return { spawnIndex, age, lifetime, normalizedAge: u, px, py, pz, vx, vy, vz, sx, sy, sz, r, g, b, a, subImage, rotDeg, rxDeg, ryDeg, rzDeg, d0: dyn[0], d1: dyn[1], d2: dyn[2], d3: dyn[3] }
}

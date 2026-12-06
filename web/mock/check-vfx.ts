import assert from 'node:assert/strict'
import type { NiagaraVfxRendererData } from '../src/lib/api.ts'
import { createEmitterSimCache, evaluateEmitterAtTime, sampleCurveLut } from '../src/viewer/vfxSim.ts'

// 1. Closed-form one-shot emitter: deterministic forward/backward scrubbing & clean completion after lifetime
const oneShotEmitter: NiagaraVfxRendererData = {
  rendererKind: 'mesh',
  rawType: 'NiagaraMeshRendererProperties',
  name: 'Mesh0',
  emitterName: 'Empty005',
  subImageSize: [1, 1],
  alignment: 'Unaligned',
  facingMode: 'CameraPosition',
  spawnRate: 0,
  burstCount: 1,
  lifetimeMin: 0.6,
  lifetimeMax: 0.6,
  initialSize: [2.4, 0.05, 2.4],
  velocity: [0, 0, 0],
  color: [0.03, 0.03, 0.03, 1.0],
  isLooping: false,
  simulationStatus: 'moduleResolved',
  warnings: [],
  loopBehavior: 'Once',
  loopDuration: 0.6,
  spawnInfos: [{ type: 'Burst', spawnTime: 0, burstCountMin: 1, burstCountMax: 1, spawnProbability: 1 }],
  gravity: [0, -9.8, 0],
  drag: 1.2,
  curves: [
    {
      name: 'ScaleColor',
      kind: 'color',
      channelCount: 4,
      minTime: 0,
      maxTime: 1,
      samples: [2.0, 0.5, 0.1, 0.0, 1.5, 0.4, 0.1, 1.0, 1.0, 0.2, 0.05, 0.0],
      bindingHint: 'ScaleColor',
    },
  ],
}

const a0 = evaluateEmitterAtTime(0, oneShotEmitter, 0.3)
assert.equal(a0.activeCount, 1)
assert.equal(a0.simulationMode, 'closed-form')
// HDR color must not be darkened by sin(u*PI) or clamped to 1.0
assert.ok(a0.particles[0].a > 0.8)

// Scrub forward to 2.0s (one-shot finished -> 0 active particles)
const afterEnd = evaluateEmitterAtTime(0, oneShotEmitter, 2.0)
assert.equal(afterEnd.activeCount, 0)

// Scrub backward to 0.3s -> bit-identical result
const a1 = evaluateEmitterAtTime(0, oneShotEmitter, 0.3)
assert.deepEqual(a1.particles, a0.particles)

// 2. Hybrid checkpoint mode (CurlNoiseForce): deterministic forward/backward scrub
const curlEmitter: NiagaraVfxRendererData = {
  rendererKind: 'sprite',
  rawType: 'NiagaraSpriteRendererProperties',
  name: 'Sprite0',
  emitterName: 'Spark',
  subImageSize: [4, 4],
  alignment: 'VelocityAligned',
  facingMode: 'FaceCamera',
  spawnRate: 20,
  burstCount: 0,
  lifetimeMin: 0.8,
  lifetimeMax: 1.2,
  initialSize: [0.2, 0.2, 1],
  velocity: [1, 2, 0],
  color: [2.5, 1.2, 0.4, 1],
  isLooping: true,
  simulationStatus: 'moduleResolved',
  warnings: [],
  loopBehavior: 'Infinite',
  loopDuration: 1.0,
  modules: [{ name: 'CurlNoiseForce', stage: 'stateless', status: 'supported', source: 'statelessModule', inputs: { noiseStrength: 3.5, noiseFrequency: 1.5 } }],
}

const cache = createEmitterSimCache()
const cForward = evaluateEmitterAtTime(1, curlEmitter, 0.75, cache)
assert.equal(cForward.simulationMode, 'hybrid-checkpoint')
assert.ok(cForward.activeCount > 0)

// Scrub further to 1.8s, then back to 0.75s
evaluateEmitterAtTime(1, curlEmitter, 1.8, cache)
const cBack = evaluateEmitterAtTime(1, curlEmitter, 0.75, cache)
assert.deepEqual(cBack.particles, cForward.particles)

// 2b. Jump far ahead first (fresh cache), then scrub back to a time with no prior checkpoint.
// Must match a fresh evaluation: checkpoints written during the far jump must hold every live particle.
const jumpCache = createEmitterSimCache()
evaluateEmitterAtTime(1, curlEmitter, 4.0, jumpCache)
const jumpBack = evaluateEmitterAtTime(1, curlEmitter, 2.6, jumpCache)
const fresh26 = evaluateEmitterAtTime(1, curlEmitter, 2.6, createEmitterSimCache())
assert.equal(jumpBack.activeCount, fresh26.activeCount, 'scrub-back after far jump lost particles')
assert.deepEqual(jumpBack.particles, fresh26.particles)

// 2c. Spawn indices (seeds) must not depend on query time: a particle alive at both t0 and t1 keeps its seed-derived traits.
const multiSource: NiagaraVfxRendererData = {
  ...curlEmitter,
  modules: [],
  loopDuration: 2.0,
  spawnInfos: [
    { type: 'Rate', spawnTime: 0, rateMin: 10, rateMax: 10 },
    { type: 'Burst', spawnTime: 0.5, burstCountMin: 5, burstCountMax: 5 },
  ] as NiagaraVfxRendererData['spawnInfos'],
}
const ms0 = evaluateEmitterAtTime(2, multiSource, 0.7)
const ms1 = evaluateEmitterAtTime(2, multiSource, 0.75)
const idx0 = new Set(ms0.particles.map((p) => p.spawnIndex))
const shared = ms1.particles.filter((p) => idx0.has(p.spawnIndex))
assert.ok(shared.length >= 5, 'burst particles should keep the same spawnIndex as time advances')

// 3. HDR Curve LUT interpolation check
const hdrOut = [0, 0, 0, 0]
sampleCurveLut(oneShotEmitter.curves![0], 0.0, hdrOut)
assert.equal(hdrOut[0], 2.0)

console.log('check-vfx.ts: all Niagara simulation determinism & HDR curve checks passed!')

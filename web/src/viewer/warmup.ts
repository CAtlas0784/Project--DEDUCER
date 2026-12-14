import * as THREE from 'three'

export interface WarmUpProgress { done: number; total: number }

const sleep = (ms: number) => new Promise((r) => setTimeout(r, ms))

/** Where the last warm-up spent its time (ms), for diagnostics. */
export const warmUpStats = { moments: 0, visit: 0, settle: 0, compile: 0, draw: 0, show: 0, programs: 0, slowest: [] as { at: number; compile: number; draw: number; programs: number }[] }

/**
 * Prepares a timeline before it plays, the way a game compiles shaders before a level: every shot is shown once
 * off screen, so models, effects and textures it loads lazily arrive, their shader programs compile and their
 * textures reach the GPU. Without it Cut014 compiled 25 programs and uploaded 200 textures while playing, with
 * frames of up to 5 s.
 *
 * `show(time)` puts the scene in its state at `time` (story levels, evaluate, lights) and returns the camera;
 * `target(camera)` is what the scene is drawn into with it. The caller stops its render loop meanwhile.
 */
export async function warmUp(renderer: THREE.WebGLRenderer, scene: THREE.Scene, times: number[],
  show: (time: number) => THREE.Camera, target: (camera: THREE.Camera) => THREE.WebGLRenderTarget | null,
  draw: () => void, onProgress: (p: WarmUpProgress) => void, signal: AbortSignal) {
  const total = times.length * 3
  let done = 0
  const step = () => onProgress({ done: ++done, total })
  const stats = warmUpStats
  Object.assign(stats, { moments: times.length, visit: 0, settle: 0, compile: 0, draw: 0, show: 0, programs: 0, slowest: [] })
  let mark = performance.now()
  const spent = () => { const now = performance.now(), ms = now - mark; mark = now; return Math.round(ms) }

  // 1. Visit every shot so whatever it loads lazily starts loading.
  for (const t of times) {
    if (signal.aborted) return
    show(t)
    await sleep(20)
    step()
  }
  stats.visit = spent()
  // 2. Wait until loading settles: programs and textures stop changing for a while.
  const until = performance.now() + 25000
  let last = '', stableSince = performance.now()
  while (performance.now() < until && !signal.aborted) {
    const now = `${renderer.info.memory.textures}|${renderer.info.memory.geometries}`
    if (now !== last) { last = now; stableSince = performance.now() }
    else if (performance.now() - stableSince > 1500) break
    await sleep(250)
  }
  stats.settle = spent()
  // 3. Hand every program to the driver before waiting for any, so it compiles them side by side. Hidden objects are
  //    included (they appear later in the shot). Only what has not been handed over yet goes: compiling the whole
  //    scene at every moment walked thousands of meshes 65 times and took minutes on an open-world map.
  const compiling: Promise<unknown>[] = []
  const handed = new Set<string>()
  for (const t of times) {
    if (signal.aborted) return
    spent()
    const camera = show(t)
    stats.show += spent()
    const lights = lightSignature(scene)
    const fresh: THREE.Object3D[] = []
    scene.traverse((o) => {
      const m = o as THREE.Mesh
      if (!(m.isMesh || (o as THREE.Points).isPoints || (o as THREE.Line).isLine || (o as THREE.Sprite).isSprite) || !m.material) return
      const g = m.geometry
      const shape = `${(m as THREE.InstancedMesh).isInstancedMesh ? 'i' : ''}${(m as THREE.InstancedMesh).instanceColor ? 'c' : ''}${(m as THREE.SkinnedMesh).isSkinnedMesh ? 's' : ''}|${g ? Object.keys(g.attributes).join() + '/' + Object.keys(g.morphAttributes).join() : ''}|${m.receiveShadow ? 1 : 0}|${o.type}`
      let added = false
      for (const material of Array.isArray(m.material) ? m.material : [m.material]) {
        const key = `${material.uuid}.${material.version}|${shape}|${lights}`
        if (handed.has(key)) continue
        handed.add(key)
        added = true
      }
      if (added) fresh.push(o)
    })
    if (fresh.length) {
      // compile() only walks the object it is given with traverse/traverseVisible; lights come from the target scene.
      const batch = { traverse: (visit: (o: THREE.Object3D) => void) => fresh.forEach(visit), traverseVisible: () => {} }
      renderer.setRenderTarget(target(camera))
      try { compiling.push(renderer.compileAsync(batch as unknown as THREE.Object3D, camera, scene)) }
      finally { renderer.setRenderTarget(null) }
    }
    step()
    await sleep(0)
  }
  await Promise.all(compiling)
  stats.compile = spent()
  stats.programs = renderer.info.programs?.length ?? 0
  // 4. Draw each shot once through the real render path, so its textures and geometry reach the GPU.
  for (const t of times) {
    if (signal.aborted) return
    spent()
    show(t)
    draw()
    const drawn = spent()
    stats.draw += drawn
    stats.slowest = [...stats.slowest, { at: +t.toFixed(2), compile: 0, draw: drawn, programs: (renderer.info.programs?.length ?? 0) - stats.programs }].sort((a, b) => b.draw - a.draw).slice(0, 8)
    stats.programs = renderer.info.programs?.length ?? 0
    step()
    await sleep(0)
  }
}

/** What of the visible lights is part of a shader program: how many of each kind, with and without shadows. */
function lightSignature(scene: THREE.Scene) {
  const count = new Map<string, number>()
  scene.traverseVisible((o) => {
    const l = o as THREE.Light
    if (!l.isLight) return
    const kind = `${l.type}${l.castShadow ? '+s' : ''}${(l as THREE.SpotLight).map ? '+m' : ''}`
    count.set(kind, (count.get(kind) ?? 0) + 1)
  })
  return `${[...count].sort().join()}|${scene.fog ? 'f' : ''}|${scene.environment ? scene.environment.uuid : ''}`
}

/** Moments worth visiting: just inside each shot and camera cut of the root sequence, closer ones merged. */
export function warmUpTimes(sections: { start: number; end: number }[], start: number, end: number): number[] {
  const times = sections.flatMap((s) => [s.start + 0.05, (s.start + s.end) / 2])
    .filter((t) => t >= start && t < end).sort((a, b) => a - b)
  const out: number[] = []
  for (const t of times) if (!out.length || t - out[out.length - 1] > 0.4) out.push(t)
  return out.length ? out : [start]
}

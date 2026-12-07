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
  const total = times.length * 2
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
  // 3. Hand every program to the driver before waiting for any, so it compiles them side by side. Each shot is
  //    compiled with everything it could show (hidden objects too: they appear later in the shot), for the
  //    target and light counts that playing uses.
  const compiling: Promise<unknown>[] = []
  for (const t of times) {
    if (signal.aborted) return
    spent()
    const camera = show(t)
    stats.show += spent()
    // Showing hidden objects must not show lights with them: the light counts are part of each program.
    const lit = new Set<THREE.Object3D>()
    scene.traverseVisible((o) => { if ((o as THREE.Light).isLight) lit.add(o) })
    const hidden: THREE.Object3D[] = [], unlit: THREE.Object3D[] = []
    scene.traverse((o) => {
      if ((o as THREE.Light).isLight) { if (o.visible && !lit.has(o)) { unlit.push(o); o.visible = false } }
      else if (!o.visible) { hidden.push(o); o.visible = true }
    })
    renderer.setRenderTarget(target(camera))
    try { compiling.push(renderer.compileAsync(scene, camera)) }
    finally {
      renderer.setRenderTarget(null)
      for (const o of hidden) o.visible = false
      for (const o of unlit) o.visible = true
    }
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

/** Moments worth visiting: just inside each shot and camera cut of the root sequence, closer ones merged. */
export function warmUpTimes(sections: { start: number; end: number }[], start: number, end: number): number[] {
  const times = sections.flatMap((s) => [s.start + 0.05, (s.start + s.end) / 2])
    .filter((t) => t >= start && t < end).sort((a, b) => a - b)
  const out: number[] = []
  for (const t of times) if (!out.length || t - out[out.length - 1] > 0.4) out.push(t)
  return out.length ? out : [start]
}

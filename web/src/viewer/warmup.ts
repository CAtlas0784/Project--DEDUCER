import * as THREE from 'three'

export interface WarmUpProgress { done: number; total: number }

const sleep = (ms: number) => new Promise((r) => setTimeout(r, ms))

/**
 * Prepares a timeline before it plays, the way a game compiles shaders before a level: every shot is shown once
 * off screen, so models, effects and textures it loads lazily arrive, their shader programs compile and their
 * textures reach the GPU. Without it Cut014 compiled 25 programs and uploaded 200 textures while playing, with
 * frames of up to 5 s.
 *
 * `show(time)` puts the scene in its state at `time` (story levels, evaluate, lights) and returns the camera.
 */
export async function warmUp(renderer: THREE.WebGLRenderer, scene: THREE.Scene, times: number[],
  show: (time: number) => THREE.Camera, draw: () => void, onProgress: (p: WarmUpProgress) => void, signal: AbortSignal) {
  const total = times.length * 2
  let done = 0
  const step = () => onProgress({ done: ++done, total })

  // 1. Visit every shot so whatever it loads lazily starts loading.
  for (const t of times) {
    if (signal.aborted) return
    show(t)
    await sleep(20)
    step()
  }
  // 2. Wait until loading settles: programs and textures stop changing for a while.
  const until = performance.now() + 25000
  let last = '', stableSince = performance.now()
  while (performance.now() < until && !signal.aborted) {
    const now = `${renderer.info.memory.textures}|${renderer.info.memory.geometries}`
    if (now !== last) { last = now; stableSince = performance.now() }
    else if (performance.now() - stableSince > 1500) break
    await sleep(250)
  }
  // 3. Compile everything each shot could show (hidden objects too: they appear later in the shot), then draw
  //    the shot once through the real render path, so programs match what playing uses (a program's key holds
  //    the light counts and the output target) and textures upload. The caller hides the canvas meanwhile.
  for (const t of times) {
    if (signal.aborted) return
    const camera = show(t)
    const hidden: THREE.Object3D[] = []
    scene.traverse((o) => { if (!o.visible && !(o as THREE.Light).isLight) { hidden.push(o); o.visible = true } })
    try { await renderer.compileAsync(scene, camera) }
    finally { for (const o of hidden) o.visible = false }
    show(t)
    draw()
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

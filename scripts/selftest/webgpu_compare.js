// WebGPU spike (0.8.4): frame time, draw calls and a screenshot of two cuts under WebGL and then WebGPU (docs/WEBGPU_PORT_PLAN.md).
//   Deducer.exe --selftest OUT --script scripts/selftest/webgpu_compare.js     (take the machine lock first)
// Logs "WGPU_RESULT {json}" per renderer and shot. The WebGPU leg sets localStorage.deducerRenderer before the Timeline page is mounted.
const SHOTS = [
  { name: 'cut020h_12s', seq: 'Chapter000_Act001_Sec001_Cut020_H_MAINSEQ', t: 12 },
  { name: 'ch001cut011h', seq: 'Chapter001_Act001_Sec001_Cut011_H_MAINSEQ', t: 9.7 },
]
await until(async () => { try { const r = await api('sequences', { q: 'Cut020_H_MAINSEQ', limit: 2 }); return (r.items ?? r).length > 0 } catch { return false } }, 1800000)
await cdp('Emulation.setDeviceMetricsOverride', { width: 1280, height: 720, deviceScaleFactor: 1, mobile: false })
const busy = () => /Preparing shaders/.test(document.body.innerText) || window.deducer.warming || window.deducer.world?.loading || (window.deducer.world && window.deducer.lightsReady === false)
const quiet = async (ms, cap = 300000) => { let since = performance.now(); const limit = performance.now() + cap; while (performance.now() - since < ms) { await sleep(500); if (busy()) since = performance.now(); if (performance.now() > limit) return 'timeout' } return 'ok' }
const median = (a) => { const s = [...a].sort((x, y) => x - y); return s[s.length >> 1] }
for (const mode of ['webgl', 'webgpu']) {
  localStorage.setItem('deducerRenderer', mode)
  let prepared = null
  if (mode === 'webgpu') { try { prepared = await window.deducerPrepareRenderer() } catch (e) { prepared = 'ERR ' + e } }
  log('WGPU_MODE ' + mode + ' prepared=' + prepared)
  await page('models').catch(() => {}); await sleep(1500)
  let last = null
  for (const s of SHOTS) {
    const res = { mode, name: s.name }
    try {
      const found = await api('sequences', { q: s.seq, limit: 20 })
      const item = (found.items ?? found).find((x) => x.name === s.seq) ?? (found.items ?? found)[0]
      await page('timeline', { path: item.path }).catch(() => {})
      await until(() => window.deducer?.player?.root?.sequence?.path === item.path, 600000)
      await until(() => window.deducer?.world && !window.deducer.world.loading, 900000).catch(() => {})
      res.quiet = await quiet(10000)
      const D = window.deducer, c = D.clock, v = D.viewport
      res.gpu = Boolean(v.gpu); res.rendererClass = v.renderer.constructor.name
      c.playing = false; c.gameCamera = true; c.time = s.t
      await sleep(2500); await quiet(6000); c.time = s.t; await sleep(1000); D.apply(s.t); await sleep(400); D.apply(s.t); await sleep(1500)
      // rAF deltas (vsync-capped) and the CPU time of one renderNow(); draw calls from renderer.info after a frame.
      const raf = []; await new Promise((ok) => { let p = performance.now(), n = 0; const f = (t) => { raf.push(t - p); p = t; if (++n < 120) requestAnimationFrame(f); else ok() }; requestAnimationFrame(f) })
      const cpu = []; for (let i = 0; i < 120; i++) { const a = performance.now(); v.renderNow(); cpu.push(performance.now() - a); if (i % 10 === 9) await sleep(0) }
      // autoReset off: WebGL's composer resets the counters at every pass, so one frame must be counted across all of them.
      const rinfo = v.renderer.info; rinfo.autoReset = false; rinfo.reset(); v.renderNow(); const info = rinfo.render; res.passes = null
      res.rafMedian = +median(raf).toFixed(2); res.cpuRenderMedian = +median(cpu).toFixed(2)
      res.drawCalls = info.drawCalls ?? info.calls; res.triangles = info.triangles; rinfo.autoReset = true
      res.hiddenShaderMeshes = v.hidden ?? 0
      res.textures = v.renderer.info.memory?.textures; res.geometries = v.renderer.info.memory?.geometries
      await shot(mode + '_' + s.name)
      res.status = 'ok'
    } catch (e) { res.status = 'error'; res.error = String(e && e.message || e) }
    log('WGPU_RESULT ' + JSON.stringify(res))
  }
}
localStorage.removeItem('deducerRenderer')
await cdp('Emulation.clearDeviceMetricsOverride', {})

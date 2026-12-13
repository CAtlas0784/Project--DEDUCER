// Culling on against culling off on one cutscene: screenshots at fixed times, frame times while playing, memory.
// Run: Deducer.exe --selftest <dir> --script scripts/selftest/culling_regression.js
await until(async () => { try { const r = await api('sequences', { q: 'Cut020_H_MAINSEQ', limit: 5 }); return (r.items ?? r).length > 0 } catch { return false } }, 600000)
const found = await api('sequences', { q: 'Chapter000_Act001_Sec001_Cut020_H_MAINSEQ', limit: 5 })
const path = (found.items ?? found)[0].path
await page('timeline', { path }).catch(() => {})
await until(() => window.deducer?.player?.root?.sequence?.path === path, 400000)
await until(() => !window.deducer.warming && window.deducer.world && !window.deducer.world.loading, 600000)
// The shader warm-up can start after the streamer reports done: wait until its notice has been gone for 10 s.
const loadedAt = performance.now()
for (let quiet = 0; quiet < 10;) { await sleep(1000); quiet = /Preparing shaders/.test(document.body.innerText) || window.deducer.warming ? 0 : quiet + 1 }
log({ warmAfterLoadSeconds: Math.round((performance.now() - loadedAt) / 1000) - 10, warmUp: window.deducer.warmUpStats })
const D = window.deducer, c = D.clock, w = D.world
const rect = document.querySelector('canvas').getBoundingClientRect()
log({ canvas: [rect.left, rect.top, rect.width, rect.height], win: innerWidth, stats: { nodes: w.getStats().loadedNodes, renderables: w.getStats().renderables } })
const shipped = w.updateCulling.bind(w)
const modes = { on: null, off: (pos) => shipped(pos, 1e9, 0) }
for (const [mode, override] of Object.entries(modes)) {
  if (override) w.updateCulling = override
  for (const t of [12, 28, 51]) {
    c.playing = false; c.time = t; await sleep(2500)
    await shot(mode + t)
    const i = []
    let last = performance.now()
    c.playing = true
    const end = last + 6000
    await new Promise((done) => { const tick = (now) => { i.push(now - last); last = now; if (now < end) requestAnimationFrame(tick); else done() }; requestAnimationFrame(tick) })
    c.playing = false
    i.sort((a, b) => a - b)
    log({ mode, t, frames: i.length, median: +i[i.length >> 1].toFixed(1), p95: +i[Math.floor(i.length * 0.95)].toFixed(1), cull: window.deducerCull })
  }
}
try { log({ memory: await api('system/memory') }) } catch (e) { log('memory: ' + e) }
log('done')

// Q16 check: the cull after a seek must not depend on the shot visited before. Run with
//   Deducer.exe --selftest OUT --script scripts/selftest/stale_cull.js   (take the machine lock first)
// For each case it counts what the player drew at time T (a) right after loading the sequence, (b) after first
// visiting another time, and logs STALE_CULL lines. Equal counts = pass.
const CASES = [
  { name: 'Cut020_H', seq: 'Chapter000_Act001_Sec001_Cut020_H_MAINSEQ', visit: 12, t: 19.9 },
  { name: 'Cut014', seq: 'Chapter000_Act001_Sec001_Cut014_H_MAINSEQ', visit: 26, t: 0 },
]
const OTHER = 'Chapter001_Act001_Sec001_Cut011_H_MAINSEQ'
await until(async () => { try { const r = await api('sequences', { q: 'Cut020_H_MAINSEQ', limit: 2 }); return (r.items ?? r).length > 0 } catch { return false } }, 1800000)
await cdp('Emulation.setDeviceMetricsOverride', { width: 1280, height: 720, deviceScaleFactor: 1, mobile: false })
const busy = () => /Preparing shaders/.test(document.body.innerText) || window.deducer.warming || window.deducer.world?.loading
const quiet = async (ms) => { let since = performance.now(); const limit = performance.now() + 900000; while (performance.now() - since < ms) { await sleep(500); if (busy()) since = performance.now(); if (performance.now() > limit) throw new Error('loading too long') } }
const open = async (seq) => {
  const found = await api('sequences', { q: seq, limit: 20 })
  const item = (found.items ?? found).find((x) => x.name === seq) ?? (found.items ?? found)[0]
  await page('timeline', { path: item.path }).catch(() => {})
  await until(() => window.deducer?.player?.root?.sequence?.path === item.path, 600000)
  await until(() => window.deducer?.world && !window.deducer.world.loading, 900000).catch(() => {})
  await quiet(10000)
}
const goto = async (t, frac) => {
  const D = window.deducer, c = D.clock
  c.playing = false; c.gameCamera = true
  const seq = D.player.root.sequence
  c.time = t
  await sleep(3000); await quiet(4000)
  return D.player
}
const count = (p) => {
  // Every object of the scene whose own name says ReactionKettle; "visible" = it and all its parents are visible.
  let kettleMeshes = 0, kettleVisible = 0
  window.deducer.viewport.scene.traverse((o) => { if (/ReactionKettle/i.test(o.name || '')) { kettleMeshes++; let v = true; for (let q = o; q; q = q.parent) if (!q.visible) { v = false; break } if (v) kettleVisible++ } })
  const q = p.cullStats
  return { charsDrawn: q.charsDrawn, charsCulled: q.charsCulled, geoDrawn: q.geoDrawn, geoCulled: q.geoCulled, kettleMeshes, kettleVisible }
}
const out = []
// mode 'old' = the single pass (SequencePlayer.recullOnJump = false), 'new' = the fix. oracle = counts after applying the
// time twice by hand (what the golden runner does): the true answer for this time.
for (const mode of ['old', 'new']) for (const k of CASES) {
  const r = { name: k.name, mode }
  await open(OTHER); await open(k.seq)
  window.deducer.player.constructor.recullOnJump = mode === 'new'
  r.fresh = count(await goto(k.t))
  { const D = window.deducer; D.apply(k.t); D.apply(k.t); await sleep(500); r.oracleFresh = count(D.player) }
  await open(OTHER); await open(k.seq)
  window.deducer.player.constructor.recullOnJump = mode === 'new'
  await goto(k.visit)
  r.afterVisit = count(await goto(k.t))
  { const D = window.deducer; D.apply(k.t); D.apply(k.t); await sleep(500); r.oracleVisit = count(D.player) }
  const J = JSON.stringify
  r.freshEqVisit = J(r.fresh) === J(r.afterVisit)
  r.freshIsOracle = J(r.fresh) === J(r.oracleFresh) && J(r.afterVisit) === J(r.oracleVisit)
  log('STALE_CULL ' + J(r)); out.push(r)
}
window.deducer.player.constructor.recullOnJump = true
await cdp('Emulation.clearDeviceMetricsOverride', {})
log('STALE_CULL_DONE')

// Q19 check: map actors a shot hides (lamps) must be hidden in a cutscene opened after another one on the same map.
//   Deducer.exe --selftest OUT --script scripts/selftest/lamps.js   (machine lock first)
// Opens Cut014 (fresh), Cut020_H, Cut014 again; at t=0 of each Cut014 it logs, for the map records the sequence hides
// (`level|actor` in player.mapActorShown = false or possessedNow) and for all lamp/kettle ones, how many are visible,
// and saves the canvas as LAMPS_PNG.
const S14 = 'Chapter000_Act001_Sec001_Cut014_H_MAINSEQ', S20 = 'Chapter000_Act001_Sec001_Cut020_H_MAINSEQ'
await until(async () => { try { const r = await api('sequences', { q: 'Cut020_H_MAINSEQ', limit: 2 }); return (r.items ?? r).length > 0 } catch { return false } }, 1800000)
await cdp('Emulation.setDeviceMetricsOverride', { width: 1280, height: 720, deviceScaleFactor: 1, mobile: false })
const busy = () => /Preparing shaders/.test(document.body.innerText) || window.deducer.warming || window.deducer.world?.loading || (window.deducer.world && window.deducer.lightsReady === false)
const quiet = async (ms) => { let since = performance.now(); const limit = performance.now() + 900000; while (performance.now() - since < ms) { await sleep(500); if (busy()) since = performance.now(); if (performance.now() > limit) throw new Error('loading too long') } }
const open = async (seq, t) => {
  const found = await api('sequences', { q: seq, limit: 20 })
  const item = (found.items ?? found).find((x) => x.name === seq) ?? (found.items ?? found)[0]
  await page('timeline', { path: item.path }).catch(() => {})
  await until(() => window.deducer?.player?.root?.sequence?.path === item.path, 600000)
  if (seq === S14) { const D0 = window.deducer; D0.clock.playing = false; D0.clock.time = t; for (let i = 0; i < 12; i++) { await sleep(700); log('LAMPS trans ' + i + ' ' + JSON.stringify((({ hideRecs, hideVisible, lamp, lampVisible, byActor }) => ({ hideRecs, hideVisible, lamp, lampVisible, byActor }))(list())) + ' warming=' + D0.warming + ' world.loading=' + D0.world?.loading) } }
  await until(() => window.deducer?.world && !window.deducer.world.loading, 900000).catch(() => {})
  await quiet(10000)
  const D = window.deducer, c = D.clock
  c.playing = false; c.gameCamera = true; c.time = t; await sleep(3000); await quiet(4000); c.time = t; D.apply(t); await sleep(500)
}
const eff = (o) => { for (let q = o; q; q = q.parent) if (!q.visible) return false; return true }
const list = () => {
  const D = window.deducer, w = D.world, p = D.player
  const hide = [...p.possessedNow, ...[...p.mapActorShown].filter(([, v]) => !v).map(([k]) => k)]
  let hideRecs = 0, hideVisible = 0; const shownNames = []
  for (const k of hide) for (const r of w.byActor.get(k) ?? []) { hideRecs++; if (eff(r.object)) { hideVisible++; if (shownNames.length < 8) shownNames.push(k) } }
  let lamp = 0, lampVisible = 0
  for (const [k, rs] of w.byActor) if (/kettle|lamp/i.test(k)) for (const r of rs) { lamp++; if (eff(r.object)) lampVisible++ }
  return { hideKeys: hide.length, hideRecs, hideVisible, shownNames, byActor: w.byActor.size, nodeRecords: w.nodeRecords.size, drivenHidden: w.drivenHidden.size, lamp, lampVisible, warmRuns: D.warmRuns.length }
}
const shot = async (name) => {
  const cv = document.querySelector('canvas'), rr = cv.getBoundingClientRect()
  const r = await cdp('Page.captureScreenshot', { format: 'png', clip: { x: Math.round(rr.left), y: Math.round(rr.top), width: Math.round(rr.width), height: Math.round(rr.height), scale: 1 }, captureBeyondViewport: false })
  send('log', 'LAMPS_PNG ' + name + ' ' + r.data)
}
await open(S14, 0); log('LAMPS fresh ' + JSON.stringify(list())); await shot('fresh')
await open(S20, 12)
await open(S14, 0); log('LAMPS second ' + JSON.stringify(list())); await shot('second')
await sleep(10000); window.deducer.apply(0); await sleep(500); log('LAMPS second_late ' + JSON.stringify(list()))
await cdp('Emulation.clearDeviceMetricsOverride', {})
log('LAMPS_DONE')

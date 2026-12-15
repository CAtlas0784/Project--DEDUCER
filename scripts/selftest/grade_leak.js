// Q17 check: a cutscene must not show the grade of the cutscene opened before it. Run with
//   Deducer.exe --selftest OUT --script scripts/selftest/grade_leak.js   (take the machine lock first)
// Alternates Cut020_H at 75 s and ch001cut011h at 9.7 s; for the second it logs the look (grade, fog, post, exposure) at
// three moments: as soon as the player is ready, after the golden runner's wait, and 20 s later. GRADE_LEAK lines.
const A = { seq: 'Chapter000_Act001_Sec001_Cut020_H_MAINSEQ', t: 75 }
const B = { seq: 'Chapter001_Act001_Sec001_Cut011_H_MAINSEQ', t: 9.7 }
const ROUNDS = 5
await until(async () => { try { const r = await api('sequences', { q: 'Cut020_H_MAINSEQ', limit: 2 }); return (r.items ?? r).length > 0 } catch { return false } }, 1800000)
await cdp('Emulation.setDeviceMetricsOverride', { width: 1280, height: 720, deviceScaleFactor: 1, mobile: false })
const busy = () => /Preparing shaders/.test(document.body.innerText) || window.deducer.warming || window.deducer.world?.loading
const quiet = async (ms) => { let since = performance.now(); const limit = performance.now() + 900000; while (performance.now() - since < ms) { await sleep(500); if (busy()) since = performance.now(); if (performance.now() > limit) throw new Error('loading too long') } }
const look = () => { const D = window.deducer, L = D.lights; return JSON.stringify({ gradeLevels: [...new Set((L?.grades ?? []).map((g) => g.level.split('/').pop()))].join(','), lightLevels: [...new Set((L?.lights ?? []).map((g) => g.level.split('/').pop()))].slice(0, 3).join(','), rigExp: L?.exposure ?? null, lightsReady: window.deducer.lightsReady ?? null, wt: L?.gradeNow?.WhiteTemp ?? null, sat: L?.gradeNow?.ColorSaturation ?? null, grade: L?.gradeNow ? JSON.stringify(L.gradeNow).slice(0, 110) : null, fogH: L?.fogNow?.height ?? null, exp: +(D.viewport.renderer.toneMappingExposure ?? 0).toFixed(4) }) }
const open = async (s, early) => {
  const found = await api('sequences', { q: s.seq, limit: 20 })
  const item = (found.items ?? found).find((x) => x.name === s.seq) ?? (found.items ?? found)[0]
  await page('timeline', { path: item.path }).catch(() => {})
  await until(() => window.deducer?.player?.root?.sequence?.path === item.path, 600000)
  const D = window.deducer, c = D.clock
  c.playing = false; c.gameCamera = true
  c.time = s.t; D.apply(s.t)
  if (early) early.push(look())
  await until(() => window.deducer?.world && !window.deducer.world.loading, 900000).catch(() => {})
  await quiet(10000)
  c.time = s.t; await sleep(2500); await quiet(6000); c.time = s.t; await sleep(1500); D.apply(s.t); await sleep(400); D.apply(s.t); await sleep(400)
}
for (let i = 1; i <= ROUNDS; i++) {
  await open(A)
  const l0 = [], r = { round: i, prev: look() }
  await open(B, l0)
  r.ready = l0[0]; r.golden = look()
  await sleep(20000); window.deducer.apply(B.t); await sleep(500); r.late = look()
  log('GRADE_LEAK ' + JSON.stringify(r))
}
await cdp('Emulation.clearDeviceMetricsOverride', {})
log('GRADE_LEAK_DONE')

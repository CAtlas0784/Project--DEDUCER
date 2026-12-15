// Golden-image check (0.8.3). Do not run this file directly: run  node scripts/selftest/golden.mjs check|record
// Record and check always run ALL shots in this order in one app start: a shot depends on what was loaded before it (ch001cut011h_24s2 differed 5.1 mean when recorded alone after a 4-shot run).
// which takes the machine lock, prepends `const GOLDEN = {...}` (mode, shot filter, thresholds, baselines as base64 PNG)
// to this file and starts   Deducer.exe --selftest <out> --script <that file>.
//
// What it does, per shot: opens the cutscene, waits until the map stops streaming and the shader warm-up notice has
// been gone for 10 s, pauses the clock, sets the time, waits until two captures 600 ms apart agree, then captures the
// canvas rectangle (CDP Page.captureScreenshot with a clip, window forced to 1280x720 at device scale 1), scales it down to
// at most 640 px wide (the canvas is about 484 px wide in the 1280x720 window, so it is kept as it is) and compares it with docs/proof/golden/<name>.png: mean absolute difference over RGB (0-255) and the
// percentage of pixels whose largest channel difference is over PIXEL_OVER. A shot fails over MEAN_GATE or PCT_GATE.
// Output in selftest.log: "GOLDEN_PNG <name> <base64>" for every capture and one "GOLDEN_RESULT <json>" at the end.
const G = typeof GOLDEN === 'undefined' ? { mode: 'record', only: null, baselines: {} } : GOLDEN
const W = 640, PIXEL_OVER = 24
const MEAN_GATE = G.meanGate ?? 3, PCT_GATE = G.pctGate ?? 3
// frac: a time as a fraction of the sequence length, for cuts whose length was not measured when this list was written.
const SHOTS = [
  { name: 'cut020h_12s', seq: 'Chapter000_Act001_Sec001_Cut020_H_MAINSEQ', t: 12, note: 'Dun_Airship_P' },
  { name: 'cut020h_19s9', seq: 'Chapter000_Act001_Sec001_Cut020_H_MAINSEQ', t: 19.9 },
  { name: 'cut020h_40s', seq: 'Chapter000_Act001_Sec001_Cut020_H_MAINSEQ', t: 40, note: 'orange squares of the watch list' },
  { name: 'cut020h_75s', seq: 'Chapter000_Act001_Sec001_Cut020_H_MAINSEQ', t: 75 },
  { name: 'ch001cut011h_9s7', seq: 'Chapter001_Act001_Sec001_Cut011_H_MAINSEQ', t: 9.7, note: 'SP_OW_Main' },
  { name: 'ch001cut011h_24s2', seq: 'Chapter001_Act001_Sec001_Cut011_H_MAINSEQ', t: 24.2 },
  { name: 'airship_cut014h', seq: 'Chapter000_Act001_Sec001_Cut014_H_MAINSEQ', frac: 0.4, note: 'Dun_Airship_P, other cut' },
  { name: 'charcreate_cut002', seq: 'Chapter000_Act001_Sec001_Cut002_MAINSEQ', frac: 0.4, note: 'CharatorCreation_Role map; stands in for the Mind Palace shot' },
  // The only Mind Palace sequence, Sq_Abyss_ToBatte (map Dun_MindPalace_Abyss_Env). It opens since 0.8.4.1.
  { name: 'mindpalace_abyss', seq: 'Sq_Abyss_ToBatte', frac: 0.5, note: 'Dun_MindPalace_Abyss_Env' },
  { name: 'openworld_ch001cut012h', seq: 'Chapter001_Act001_Sec001_Cut012_H_MAINSEQ', frac: 0.4, note: 'SP_OW_Main' },
  { name: 'battle_paraffin_qte', seq: 'BattleRepeatShow_Paraffin_QTE_H_MAINSEQ', frac: 0.4, note: 'battle show' },
].filter((s) => (G.only ? G.only.includes(s.name) : !s.optIn))

const b64 = (bytes) => { let s = ''; for (let i = 0; i < bytes.length; i += 0x8000) s += String.fromCharCode.apply(null, bytes.subarray(i, i + 0x8000)); return btoa(s) }
const fromB64 = (s) => Uint8Array.from(atob(s), (c) => c.charCodeAt(0))
const pixels = async (png) => {
  const bmp = await createImageBitmap(new Blob([png], { type: 'image/png' }))
  const w = Math.min(W, bmp.width), h = Math.round((bmp.height * w) / bmp.width), cv = new OffscreenCanvas(w, h), cx = cv.getContext('2d', { willReadFrequently: true })
  cx.imageSmoothingEnabled = true; cx.imageSmoothingQuality = 'high'; cx.drawImage(bmp, 0, 0, w, h)
  return { w, h, data: cx.getImageData(0, 0, w, h).data, canvas: cv }
}
const diff = (a, b) => {
  if (a.w !== b.w || a.h !== b.h) return { size: `${a.w}x${a.h} vs ${b.w}x${b.h}`, mean: 255, pct: 100 }
  let sum = 0, over = 0; const n = a.w * a.h
  for (let i = 0; i < n * 4; i += 4) {
    const dr = Math.abs(a.data[i] - b.data[i]), dg = Math.abs(a.data[i + 1] - b.data[i + 1]), db = Math.abs(a.data[i + 2] - b.data[i + 2])
    sum += dr + dg + db; if (Math.max(dr, dg, db) > PIXEL_OVER) over++
  }
  return { mean: +(sum / (3 * n)).toFixed(3), pct: +((100 * over) / n).toFixed(3) }
}
const grab = async (rect) => {
  const r = await cdp('Page.captureScreenshot', { format: 'png', clip: { x: rect.x, y: rect.y, width: rect.w, height: rect.h, scale: 1 }, captureBeyondViewport: false })
  if (!r || !r.data) throw new Error('capture failed ' + JSON.stringify(r).slice(0, 200))
  return fromB64(r.data)
}

await until(async () => { try { const r = await api('sequences', { q: 'Cut020_H_MAINSEQ', limit: 2 }); return (r.items ?? r).length > 0 } catch { return false } }, 1800000)
await cdp('Emulation.setDeviceMetricsOverride', { width: 1280, height: 720, deviceScaleFactor: 1, mobile: false })
await sleep(1500)

// Nothing is loading and no shader warm-up notice has been on screen for `ms`. The warm-up can start long after the
// streamer says done (an open-world cut showed "Preparing shaders 33%" in its first baseline), so this runs again before each capture.
// lightsReady (0.8.4.5): the map's lights, grade volumes and exposure are read after the first streaming pass; a capture before that shows the previous cutscene's look (Q17).
const busy = () => /Preparing shaders/.test(document.body.innerText) || window.deducer.warming || window.deducer.world?.loading || (window.deducer.world && window.deducer.lightsReady === false)
const quiet = async (ms) => { let since = performance.now(); const limit = performance.now() + 900000; while (performance.now() - since < ms) { await sleep(500); if (busy()) since = performance.now(); if (performance.now() > limit) throw new Error('still loading after 15 min') } }
const results = []
let lastSeq = null
for (const s of SHOTS) {
  const res = { name: s.name, seq: s.seq }
  try {
    const found = await api('sequences', { q: s.seq, limit: 20 })
    const item = (found.items ?? found).find((x) => x.name === s.seq.replace(/\.uasset$/, '')) ?? (found.items ?? found)[0]
    if (!item) throw new Error('sequence not found')
    if (lastSeq !== item.path) {
      await page('timeline', { path: item.path }).catch(() => {})
      await until(() => window.deducer?.player?.root?.sequence?.path === item.path, 600000)
      await until(() => window.deducer?.world && !window.deducer.world.loading, 900000).catch(() => {})
      await quiet(10000)
      lastSeq = item.path
    }
    const D = window.deducer, c = D.clock
    c.playing = false; c.gameCamera = true
    const seq = D.player.root.sequence
    const len = seq.end - seq.start
    const t = s.t ?? +(seq.start + len * s.frac).toFixed(2)
    c.time = t; res.t = t; res.length = len
    await sleep(2500)
    await quiet(6000)
    c.time = t; await sleep(1500)
    // Q13/Q14: SequencePlayer.evaluate culls characters (and geometry) with the pose of the game camera from the PREVIOUS
    // evaluation, and evaluate only runs when the time changes. A seek therefore culled with the camera of the last shot
    // (cut020h_19s9 lost a character at the frame edge after cut020h_12s). Evaluating the same time twice uses the camera
    // of this time, so a shot no longer depends on the one before it.
    D.apply(t); await sleep(400); D.apply(t); await sleep(400)
    const cv = document.querySelector('canvas'), rr = cv.getBoundingClientRect()
    const rect = { x: Math.round(rr.left), y: Math.round(rr.top), w: Math.round(rr.width), h: Math.round(rr.height) }
    res.rect = rect
    // Settled: two captures 600 ms apart agree (particles that never rest keep the last pair).
    let prev = await pixels(await grab(rect)), settle = null
    for (let i = 0, guard = 0; i < 8 && guard++ < 40; i++) {
      await sleep(600); const wasBusy = busy(); const cur = await pixels(await grab(rect)); settle = diff(prev, cur); prev = cur
      if (wasBusy) { await quiet(6000); i = -1; continue }
      if (settle.mean < 0.05) break
    }
    res.settle = settle
    // Look-state of the frame, to tell a lighting difference between two runs from a streaming one.
    { const L = D.lights, fe = [...document.querySelectorAll('div')].filter((e) => e.style && e.style.opacity && e.style.backgroundColor).map((e) => e.style.opacity + ' ' + e.style.backgroundColor).slice(0, 2)
      res.look = { exposure: +(D.viewport.renderer.toneMappingExposure ?? 0).toFixed(4), rigExposure: L?.exposureNow ?? null, post: L?.postNow ? JSON.stringify(L.postNow).slice(0, 160) : null, grade: L?.gradeNow ? JSON.stringify(L.gradeNow).slice(0, 160) : null, fog: L?.fogNow ? JSON.stringify(L.fogNow).slice(0, 120) : null, fade: fe } }
    const png = await grab(rect), cur = await pixels(png)
    if (busy()) throw new Error('loading notice during capture')
    const out = new Uint8Array(await (await cur.canvas.convertToBlob({ type: 'image/png' })).arrayBuffer())
    send('log', 'GOLDEN_PNG ' + s.name + ' ' + b64(out))
    res.bytes = out.length
    if (G.mode === 'check') {
      const base = G.baselines[s.name]
      if (!base) { res.status = 'no-baseline' } else {
        const d = diff(cur, await pixels(fromB64(base))); Object.assign(res, d)
        res.status = d.mean > MEAN_GATE || d.pct > PCT_GATE ? 'FAIL' : 'pass'
      }
    } else res.status = 'recorded'
  } catch (e) { res.status = 'error'; res.error = String(e && e.message || e) }
  log('GOLDEN_SHOT ' + JSON.stringify(res))
  results.push(res)
}
await cdp('Emulation.clearDeviceMetricsOverride', {})
log('GOLDEN_RESULT ' + JSON.stringify({ mode: G.mode, gate: { MEAN_GATE, PCT_GATE, PIXEL_OVER }, results }))

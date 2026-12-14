// How much of a cutscene's set the loading rules leave out: the same cuts opened normally and with
// window.deducerLoadEverything = true (the cells of off data layers, far and other-world level instances).
// Run twice, once per mode: set MODE below. Output: one line per cut with node and renderable counts.
const MODE = 'normal' // 'normal' | 'everything'
const N = 14
await until(async () => { try { const r = await api('sequences', { q: 'MAINSEQ', limit: 5 }); return (r.items ?? r).length > 0 } catch { return false } }, 1800000)
let all = []
for (let off = 0; off < 3000; off += 500) { const r = await api('sequences', { q: 'MAINSEQ', limit: 500, offset: off }); const it = r.items ?? r; if (!it.length) break; all.push(...it.map(x => x.path)); if (it.length < 500) break }
all = [...new Set(all)].filter(p => !/BattleRepeat|MemoirBar|CaseInspect|Entrance|PhaseTran|Paraffin|Purified|Cemetery/.test(p))
const step = Math.max(1, Math.floor(all.length / N)), sample = all.filter((_, i) => i % step === 0).slice(0, N)
window.deducerLoadEverything = MODE === 'everything'
for (const path of sample) {
  const name = path.split('/').slice(-4, -1).join('/').slice(-48)
  const t0 = performance.now()
  await page('timeline', { path }).catch(() => {})
  try {
    await until(() => window.deducer?.player?.root?.sequence?.path === path, 400000)
    await until(() => window.deducer?.world && !window.deducer.world.loading && window.deducer.world.getStats().loadedNodes > 0, 600000)
    await sleep(6000); await until(() => !window.deducer.world.loading, 300000)
    const st = window.deducer.world.getStats()
    log({ mode: MODE, name, secs: Math.round((performance.now() - t0) / 1000), nodes: st.loadedNodes, rend: st.renderables, cells: st.streamedCells, sub: st.streamedSublevels })
  } catch (e) { log({ mode: MODE, name, error: String(e).slice(0, 60) }) }
}
log('done')

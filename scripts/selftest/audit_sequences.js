const open = async (cut) => {
  await until(async () => { try { const r = await api("sequences", { q: cut + "_MAINSEQ", limit: 10 }); return (r.items ?? r).length > 0 } catch { return false } }, 600000)
  const s = (await api('sequences', { q: cut + '_MAINSEQ', limit: 10 })).items.find((s) => /Chapter000/.test(s.path))
  try { await page('timeline', { path: s.path }) } catch (e) { log('page still loading') }
  await until(() => window.deducer?.player?.root?.sequence?.path === s.path, 400000)
  await until(() => window.deducer.world && !window.deducer.world.loading, 400000)
  { let calm = 0; const end = performance.now() + 420000; while (calm < 8 && performance.now() < end) { await sleep(1000); calm = window.deducer.warming ? 0 : calm + 1 } }
  return s
}

await until(async () => { try { const r = await api('sequences', { q: 'MAINSEQ', limit: 5 }); return (r.items ?? r).length > 0 } catch { return false } }, 600000)
let all = []
for (let off = 0; off < 6000; off += 500) { const r = await api('sequences', { q: 'MAINSEQ', limit: 500, offset: off }); const it = r.items ?? r; if (!it.length) break; all.push(...it.map(x => x.path)); if (it.length < 500) break }
all = [...new Set(all)]
const N = 20, step = Math.max(1, Math.floor(all.length / N))
const sample = all.filter((_, i) => i % step === 0).slice(0, N)
log({ mainSeqs: all.length, sampled: sample.length })
const issue = {}
const note = (k, cut) => { const e = issue[k] ?? (issue[k] = { n: 0, cuts: new Set() }); e.n++; e.cuts.add(cut) }
let seqCount = 0
const t0 = performance.now()
for (const cut of sample) {
  const cn = cut.split('/').slice(-3, -1).join('/').replace(/MainSEQ.*/, '') + cut.split('/').pop().slice(0, 40)
  try { const e = await api('sequence/environment', { path: cut }); note('env.' + (e.status ?? '?'), cn); if (e.status === 'none') note('env.none source=' + (e.source ?? '?'), cn) } catch (e) { note('env.ERROR ' + String(e).slice(0, 40), cn) }
  const seen = new Set()
  const visit = async (path, depth) => {
    if (seen.has(path) || depth > 3 || seen.size > 40) return; seen.add(path); seqCount++
    let info; try { info = await api('sequence', { path }) } catch (e) { note('sequence.load.ERROR ' + String(e).slice(0, 50), cn); return }
    const byId = new Map((info.bindings ?? []).map(b => [b.id, b]))
    for (const b of info.bindings ?? []) {
      if (b.missing && b.kind !== 'camera') note('binding.missing kind=' + b.kind, cn)
      if (b.kind === 'actor' && !b.model && !b.missing && !b.parent) note('binding.actor.nomodel.noparent', cn)
      if (b.kind === 'geocache' && !b.model) note('geocache.nomodel', cn)
      if (b.kind === 'vfx' && !b.model) note('vfx.nomodel', cn)
    }
    for (const t of info.tracks ?? []) {
      if (t.type === 'other') note('track.unsupported ' + t.rawType, cn)
    }
    const kids = (info.tracks ?? []).filter(t => t.type === 'shot').flatMap(t => (t.sections ?? []).map(x => x.sequence).filter(Boolean))
    for (let i = 0; i < kids.length; i += 4) await Promise.all(kids.slice(i, i + 4).map(k => visit(k, depth + 1)))
    for (const m of info.missing ?? []) note('sequence.missing ' + (m.reason ?? m.kind ?? 'file'), cn)
  }
  await visit(cut, 0)
  log('cut ' + cn + ' seqs=' + seen.size)
}
const rows = Object.entries(issue).map(([k, v]) => ({ k, n: v.n, cuts: v.cuts.size, eg: [...v.cuts][0] })).sort((a, b) => b.cuts - a.cuts || b.n - a.n)
log({ seqs: seqCount, seconds: Math.round((performance.now() - t0) / 1000), top: rows.slice(0, 45).map(r => r.cuts + ' cuts | ' + r.n + ' | ' + r.k + ' | e.g. ' + r.eg) })
log('done')

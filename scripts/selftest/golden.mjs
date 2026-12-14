// Golden-image runner (0.8.3).   node scripts/selftest/golden.mjs record|check [--only name,name] [--out DIR] [--mean 3] [--pct 3]
//   record: captures the shots of golden.js and writes docs/proof/golden/<name>.png (640 px wide crops of the canvas).
//   check : captures them again, compares with the baselines (mean abs RGB diff and % pixels over 24), prints a table,
//           exit code 0 = all pass, 1 = a shot failed or errored, 2 = the app did not produce a result.
// Takes the machine-wide lock (mkdir %TEMP%\deducer-app-lock; waits up to 20 min) because only one app may run.
// Needs a Release build (dotnet build src/Deducer.App -c Release) and web/dist built. Current captures go to --out/current.
import { spawnSync } from 'node:child_process'
import fs from 'node:fs'
import os from 'node:os'
import path from 'node:path'
import { fileURLToPath } from 'node:url'

const root = path.resolve(path.dirname(fileURLToPath(import.meta.url)), '..', '..')
const args = process.argv.slice(2), mode = args[0]
const opt = (n, d) => { const i = args.indexOf(n); return i >= 0 ? args[i + 1] : d }
if (!['record', 'check'].includes(mode)) { console.error('usage: golden.mjs record|check [--only a,b] [--out DIR] [--mean N] [--pct N]'); process.exit(2) }
const goldenDir = path.join(root, 'docs', 'proof', 'golden')
const out = path.resolve(opt('--out', path.join(os.tmpdir(), 'deducer-golden')))
const only = opt('--only', null)?.split(',') ?? null
const exe = path.join(root, 'src/Deducer.App/bin/Release/net10.0-windows/Deducer.exe')
if (!fs.existsSync(exe)) { console.error('build first: dotnet build src/Deducer.App -c Release'); process.exit(2) }

const baselines = {}
if (mode === 'check') for (const f of fs.existsSync(goldenDir) ? fs.readdirSync(goldenDir) : []) if (f.endsWith('.png')) baselines[f.slice(0, -4)] = fs.readFileSync(path.join(goldenDir, f)).toString('base64')
fs.rmSync(out, { recursive: true, force: true }); fs.mkdirSync(out, { recursive: true })
const cur = path.join(out, 'current'); fs.mkdirSync(cur, { recursive: true })
// Shots in golden.js order; the ones marked optIn run only with --only.
const all = fs.readFileSync(path.join(root, 'scripts/selftest/golden.js'), 'utf8').split('\n').map((l) => l.match(/^\s*\{ name: '([^']+)'/) && { name: l.match(/name: '([^']+)'/)[1], optIn: /optIn: true/.test(l) }).filter(Boolean)
let todo = only ?? all.filter((s) => !s.optIn).map((s) => s.name)
const done = new Map() // name -> shot result
const lock = path.join(os.tmpdir(), 'deducer-app-lock')

function runOnce(names, attempt) {
  const cfg = { mode, only: names, baselines, ...(opt('--mean') && { meanGate: +opt('--mean') }), ...(opt('--pct') && { pctGate: +opt('--pct') }) }
  const dir = path.join(out, 'run' + attempt); fs.mkdirSync(dir, { recursive: true })
  const script = path.join(dir, 'golden.run.js')
  fs.writeFileSync(script, `const GOLDEN = ${JSON.stringify(cfg)};\n` + fs.readFileSync(path.join(root, 'scripts/selftest/golden.js'), 'utf8'))
  for (let waited = 0; ; waited += 20) {
    try { fs.mkdirSync(lock); break } catch { if (waited >= 1200) { console.error('lock busy for 20 min'); process.exit(2) } Atomics.wait(new Int32Array(new SharedArrayBuffer(4)), 0, 0, 20000) }
  }
  try { spawnSync(exe, ['--selftest', dir, '--script', script], { stdio: 'inherit', timeout: 40 * 60 * 1000 }) } finally { fs.rmSync(lock, { recursive: true, force: true }) }
  const log = fs.existsSync(path.join(dir, 'selftest.log')) ? fs.readFileSync(path.join(dir, 'selftest.log'), 'utf8') : ''
  for (const m of log.matchAll(/GOLDEN_PNG (\S+) (\S+)/g)) fs.writeFileSync(path.join(cur, m[1] + '.png'), Buffer.from(m[2], 'base64'))
  // Every finished shot is logged on its own, so a crash of the window (WebView2 BrowserProcessExited) keeps what was done.
  for (const m of log.matchAll(/GOLDEN_SHOT (.*)/g)) { const r = JSON.parse(m[1]); if (r.status !== 'error') done.set(r.name, r); else if (!done.has(r.name)) done.set(r.name, r) }
}
for (let attempt = 1; attempt <= 3 && todo.length; attempt++) {
  runOnce(todo, attempt)
  todo = todo.filter((n) => !done.has(n) || done.get(n).status === 'error' && attempt < 3)
}
const result = { mode, results: [...done.values()], gate: { MEAN_GATE: cfg0('meanGate', 3), PCT_GATE: cfg0('pctGate', 3) } }
function cfg0(k, d) { return opt(k === 'meanGate' ? '--mean' : '--pct') ? +opt(k === 'meanGate' ? '--mean' : '--pct') : d }
for (const n of (only ?? all.filter((s) => !s.optIn).map((s) => s.name))) if (!done.has(n)) result.results.push({ name: n, status: 'missing', error: 'app ended before this shot' })
if (mode === 'record') {
  fs.mkdirSync(goldenDir, { recursive: true })
  for (const r of result.results) if (r.status === 'recorded') fs.copyFileSync(path.join(cur, r.name + '.png'), path.join(goldenDir, r.name + '.png'))
}
let bad = 0
for (const r of result.results) {
  console.log(`${r.status.padEnd(9)} ${r.name.padEnd(26)} t=${r.t} mean=${r.mean ?? '-'} pct=${r.pct ?? '-'} settle=${r.settle?.mean ?? '-'} ${r.error ?? ''}`)
  if (!['pass', 'recorded'].includes(r.status)) bad++
}
fs.writeFileSync(path.join(out, 'result.json'), JSON.stringify(result, null, 1))
console.log(`${bad ? 'FAILED' : 'OK'} (${mode}, gate mean>${result.gate.MEAN_GATE} or pct>${result.gate.PCT_GATE}); out: ${out}`)
process.exit(bad ? 1 : 0)

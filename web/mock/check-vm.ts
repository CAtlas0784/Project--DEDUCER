// Runs a cooked Niagara system's VectorVM scripts offline: npx tsx mock/check-vm.ts [fixture.json]
import { readFileSync } from 'node:fs'
import { VmSystemSim } from '../src/viewer/niagaraVmHost'
import type { VmProgram } from '../src/viewer/niagaraVm'

const file = process.argv[2] ?? 'mock/vm/shot009a_002.json'
const program = JSON.parse(readFileSync(file, 'utf8')) as VmProgram
const sim = new VmSystemSim(program)
for (const t of [0, 0.05, 0.25, 0.5, 1, 2, 4]) {
  const sets = sim.evaluate(t)
  for (const [name, ds] of sets) {
    const n = ds?.count ?? 0
    const row = (k: string) => (n ? ds!.read(k, 0)?.map((v) => +v.toFixed(3)) : null)
    console.log(`t=${t} ${name}: ${n} particles`, n ? { pos: row('Position'), color: row('Color'), size: row('SpriteSize'), sub: row('SubImageIndex'), age: row('Age'), life: row('Lifetime'), rot: row('SpriteRotation'), id: row('UniqueID') } : '')
  }
}
const sys = sim.evaluate(0.5)
console.log('unknown params:', [...sim.unknownParams])
console.log('unsupported DI:', [...sim.unsupported])
// Seeking back must equal playing forward.
const a = sim.evaluate(1.0)
const fwd = [...a.values()].map((d) => d && d.read('Position', 0))
sim.evaluate(3); const b = sim.evaluate(1.0)
const back = [...b.values()].map((d) => d && d.read('Position', 0))
console.log('scrub stable:', JSON.stringify(fwd) === JSON.stringify(back))
void sys

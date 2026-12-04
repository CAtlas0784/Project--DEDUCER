import { useMemo, useState } from 'react'
import { Terminal, ShieldCheck, Search, Code2 } from 'lucide-react'
import { useLang } from '@/lib/lang'
import type { LuaBytecodeInfo, LuaPrototypeInfo } from '@/lib/api'

export function LuaDisassemblyViewer({ lua }: { lua: LuaBytecodeInfo }) {
  const { t } = useLang()
  const [protoId, setProtoId] = useState<number>(lua.prototypes[0]?.id ?? 0)
  const [subTab, setSubTab] = useState<'disasm' | 'constants' | 'upvals'>('disasm')
  const [instFilter, setInstFilter] = useState('')

  const proto: LuaPrototypeInfo | undefined = useMemo(
    () => lua.prototypes.find((p) => p.id === protoId) ?? lua.prototypes[0],
    [lua.prototypes, protoId],
  )

  const filteredInsts = useMemo(() => {
    if (!proto) return []
    const q = instFilter.trim().toLowerCase()
    if (!q) return proto.instructions
    return proto.instructions.filter((ins) =>
      ins.opName.toLowerCase().includes(q) ||
      ins.operands.toLowerCase().includes(q) ||
      (ins.comment?.toLowerCase().includes(q) ?? false))
  }, [proto, instFilter])

  return (
    <div className="space-y-3">
      <div className="rounded-lg border border-sky-500/30 bg-sky-950/25 px-3 py-2 text-xs space-y-1">
        <div className="flex items-center gap-1.5 font-medium text-sky-200">
          <ShieldCheck className="size-4 text-sky-400 shrink-0" />
          {t('ตัวถอดคำสั่ง Lua 5.4 Bytecode แบบอ่านอย่างเดียว (ไม่มีการ Execute หรือ Decompile เป็นซอร์สโค้ด)',
            'Read-only Lua 5.4 Bytecode Disassembler (never executes bytecode; original source code is not recoverable)')}
        </div>
        <div className="flex flex-wrap gap-1.5 text-[11px] text-neutral-300 pt-1">
          <span className="rounded bg-white/[.06] px-2 py-0.5">{lua.versionLabel}</span>
          <span className="rounded bg-white/[.06] px-2 py-0.5">Format {lua.formatByte}</span>
          <span className="rounded bg-white/[.06] px-2 py-0.5">Op {lua.instructionSize * 8}-bit</span>
          <span className="rounded bg-white/[.06] px-2 py-0.5">Int {lua.luaIntSize}B / Num {lua.luaNumSize}B</span>
          <span className="rounded bg-emerald-500/15 text-emerald-200 px-2 py-0.5">{lua.totalPrototypes} protos</span>
          <span className="rounded bg-sky-500/15 text-sky-200 px-2 py-0.5">{lua.totalInstructions} instructions</span>
          <span className="rounded bg-white/[.06] px-2 py-0.5">{lua.totalConstants} constants</span>
        </div>
      </div>

      {lua.error && (
        <div className="rounded-lg border border-rose-500/40 bg-rose-950/30 px-3 py-2 text-xs text-rose-200">
          {lua.error}
        </div>
      )}

      {proto && (
        <div className="grid grid-cols-1 lg:grid-cols-[240px_1fr] gap-3">
          {/* Prototype Tree */}
          <div className="rounded-xl border border-white/[.08] bg-black/30 flex flex-col max-h-[420px]">
            <div className="border-b border-white/[.08] px-3 py-2 text-[11px] font-semibold text-neutral-300 flex items-center gap-1.5">
              <Code2 className="size-3.5 text-sky-400" />
              {t('โครงสร้างฟังก์ชัน (Prototypes)', 'Prototype Tree')} ({lua.prototypes.length})
            </div>
            <div className="flex-1 overflow-y-auto p-1.5 space-y-0.5 text-xs">
              {lua.prototypes.map((p) => (
                <button
                  key={p.id}
                  type="button"
                  onClick={() => setProtoId(p.id)}
                  style={{ paddingLeft: `${8 + Math.min(p.depth, 6) * 12}px` }}
                  className={`w-full flex items-center justify-between gap-2 rounded-lg pr-2 py-1.5 text-left ${
                    p.id === proto.id ? 'bg-sky-500/20 text-white border border-sky-400/40' : 'text-neutral-300 hover:bg-white/[.05]'
                  }`}
                >
                  <div className="min-w-0">
                    <div className="font-mono text-[11px] truncate">
                      #{p.id} {p.depth === 0 ? 'main' : `fn_L${p.lineDefined}`} ({p.numParams}p{p.isVarArg ? ',...' : ''})
                    </div>
                    <div className="text-[10px] text-neutral-500 truncate">
                      L{p.lineDefined}–{p.lastLineDefined} · {p.instructionCount} ops · {p.constantCount} k
                    </div>
                  </div>
                </button>
              ))}
            </div>
          </div>

          {/* Selected Prototype Disassembly & Tables */}
          <div className="rounded-xl border border-white/[.08] bg-black/30 flex flex-col max-h-[420px]">
            <div className="flex flex-wrap items-center justify-between gap-2 border-b border-white/[.08] px-3 py-2 text-xs">
              <div className="flex items-center gap-2 font-mono text-neutral-200">
                <Terminal className="size-3.5 text-sky-400" />
                proto #{proto.id} · stack {proto.maxStackSize} · lines {proto.lineDefined}–{proto.lastLineDefined}
                {proto.source && <span className="text-neutral-500 truncate max-w-[180px]">{proto.source}</span>}
              </div>
              <div className="flex items-center gap-1">
                <button type="button" onClick={() => setSubTab('disasm')}
                  className={`rounded px-2 py-1 text-[11px] ${subTab === 'disasm' ? 'bg-white text-neutral-950 font-medium' : 'text-neutral-400 hover:text-white'}`}>
                  Instructions ({proto.instructionCount})
                </button>
                <button type="button" onClick={() => setSubTab('constants')}
                  className={`rounded px-2 py-1 text-[11px] ${subTab === 'constants' ? 'bg-white text-neutral-950 font-medium' : 'text-neutral-400 hover:text-white'}`}>
                  Constants ({proto.constantCount})
                </button>
                <button type="button" onClick={() => setSubTab('upvals')}
                  className={`rounded px-2 py-1 text-[11px] ${subTab === 'upvals' ? 'bg-white text-neutral-950 font-medium' : 'text-neutral-400 hover:text-white'}`}>
                  Upvals/Locals ({proto.upvalueCount + proto.locals.length})
                </button>
              </div>
            </div>

            {subTab === 'disasm' && (
              <>
                <div className="border-b border-white/[.06] px-3 py-1.5 flex items-center gap-2">
                  <div className="relative flex-1">
                    <Search className="pointer-events-none absolute left-2 top-1.5 size-3.5 text-neutral-500" />
                    <input
                      type="text"
                      value={instFilter}
                      onChange={(e) => setInstFilter(e.target.value)}
                      placeholder={t('กรอง Opcode, Register หรือ Constant...', 'Filter opcode, operands, constants...')}
                      className="w-full rounded bg-black/40 pl-7 pr-2 py-1 text-xs text-white outline-none border border-white/[.08]"
                    />
                  </div>
                  {proto.instructionsTruncated && (
                    <span className="text-[11px] text-amber-300 shrink-0">
                      {t(`แสดง ${proto.instructions.length} จาก ${proto.instructionCount} คำสั่ง`, `Showing ${proto.instructions.length} of ${proto.instructionCount} instructions`)}
                    </span>
                  )}
                </div>
                <div className="flex-1 overflow-y-auto font-mono text-[11px]">
                  <table className="w-full border-collapse">
                    <thead className="sticky top-0 bg-neutral-900/95 text-neutral-400 border-b border-white/[.08]">
                      <tr>
                        <th className="px-2 py-1 text-left w-14">PC</th>
                        <th className="px-2 py-1 text-left w-14">Line</th>
                        <th className="px-2 py-1 text-left w-28">Opcode</th>
                        <th className="px-2 py-1 text-left">Operands</th>
                        <th className="px-2 py-1 text-left text-neutral-500">Resolved</th>
                      </tr>
                    </thead>
                    <tbody className="divide-y divide-white/[.04]">
                      {filteredInsts.map((ins) => (
                        <tr key={ins.pc} className="hover:bg-white/[.03]">
                          <td className="px-2 py-1 text-neutral-500">{ins.pc}</td>
                          <td className="px-2 py-1 text-neutral-400">{ins.line ?? '—'}</td>
                          <td className="px-2 py-1 text-sky-300 font-semibold">{ins.opName}</td>
                          <td className="px-2 py-1 text-neutral-200">{ins.operands}</td>
                          <td className="px-2 py-1 text-amber-200/80 truncate max-w-[260px]" title={ins.comment ?? ''}>{ins.comment ?? ''}</td>
                        </tr>
                      ))}
                    </tbody>
                  </table>
                </div>
              </>
            )}

            {subTab === 'constants' && (
              <div className="flex-1 overflow-y-auto p-2 space-y-1 font-mono text-[11px]">
                {proto.constants.map((k) => (
                  <div key={k.index} className="flex items-start justify-between gap-2 rounded bg-white/[.03] px-2.5 py-1">
                    <span className="text-neutral-500 shrink-0">[{k.index}]</span>
                    <span className="rounded bg-white/[.06] px-1.5 text-[10px] text-sky-300 shrink-0">{k.kind}</span>
                    <span className="text-neutral-200 break-all flex-1 text-right">{k.value}</span>
                  </div>
                ))}
              </div>
            )}

            {subTab === 'upvals' && (
              <div className="flex-1 overflow-y-auto p-2 space-y-3 text-xs">
                <div>
                  <div className="text-[11px] font-semibold text-neutral-400 mb-1">Upvalues ({proto.upvalues.length})</div>
                  <div className="space-y-1 font-mono text-[11px]">
                    {proto.upvalues.map((u) => (
                      <div key={u.index} className="flex justify-between rounded bg-white/[.03] px-2.5 py-1">
                        <span className="text-neutral-200">[{u.index}] {u.name || '(stripped)'}</span>
                        <span className="text-neutral-400">inStack={String(u.inStack)} slot={u.slotIndex} kind={u.kind}</span>
                      </div>
                    ))}
                  </div>
                </div>
                <div>
                  <div className="text-[11px] font-semibold text-neutral-400 mb-1">Locals ({proto.locals.length})</div>
                  <div className="space-y-1 font-mono text-[11px]">
                    {proto.locals.map((l) => (
                      <div key={l.index} className="flex justify-between rounded bg-white/[.03] px-2.5 py-1">
                        <span className="text-neutral-200">R{l.index} {l.name}</span>
                        <span className="text-neutral-400">PC {l.startPc}–{l.endPc}</span>
                      </div>
                    ))}
                  </div>
                </div>
              </div>
            )}
          </div>
        </div>
      )}
    </div>
  )
}

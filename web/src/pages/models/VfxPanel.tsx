import { useEffect, useState } from 'react'
import { Flame, Plus, Search, Trash2 } from 'lucide-react'
import { useLang } from '@/lib/lang'
import { baseName } from '@/lib/util'
import { Badge, Button, Check, Select } from '@/ui'
import { VfxDebugPanel } from '@/ui/VfxDebugPanel'
import type { Studio } from '@/viewer/studio'

export function VfxPanel({ studio }: { studio: Studio }) {
  const { t } = useLang()
  const [query, setQuery] = useState('')
  const [selectedSocket, setSelectedSocket] = useState('')

  useEffect(() => {
    if (studio.vfxCatalog.length === 0) void studio.loadVfxCatalog('')
  }, [studio])

  const sockets = studio.socketNames()
  const attached = studio.diagnostics?.attachedVfx ?? []
  const activeSet = new Set(studio.vfxEntries.map((e) => e.path))

  return (
    <div className="flex min-h-0 flex-1 flex-col gap-2 overflow-y-auto text-xs">
      <div className="flex items-center justify-between rounded-lg border border-white/[.08] bg-black/30 px-2.5 py-2">
        <div className="flex items-center gap-1.5 font-medium text-neutral-200">
          <Flame className="size-3.5 text-amber-400" />
          <span>{t('เอฟเฟกต์ Niagara VFX', 'Niagara VFX Systems')}</span>
        </div>
        <Check
          checked={studio.vfxVisible}
          onChange={(v) => studio.setAllVfxVisible(v)}
          label={t('แสดงทั้งหมด', 'Show VFX')}
        />
      </div>

      {attached.length > 0 && (
        <div className="space-y-1.5 rounded-lg border border-white/[.08] bg-black/25 p-2">
          <div className="text-[11px] font-medium text-neutral-300">
            {t('VFX ที่ผูกกับตัวละคร', 'Character VFX Associations')} ({attached.length})
          </div>
          {attached.map((v) => {
            const isLoaded = activeSet.has(v.path)
            return (
              <div key={v.path} className="flex items-center justify-between gap-2 rounded bg-white/[.03] px-2 py-1">
                <div className="min-w-0 flex-1">
                  <div className="truncate font-mono text-[11px] text-neutral-200" title={v.path}>
                    {v.name || baseName(v.path)}
                  </div>
                  <div className="flex flex-wrap gap-1 text-[10px] text-neutral-500">
                    <span>{v.source}</span>
                    {v.attachSocket && <Badge tone="green">{v.attachSocket}</Badge>}
                  </div>
                </div>
                {isLoaded ? (
                  <Button variant="ghost" className="px-1.5 py-0.5 text-[11px]" onClick={() => studio.removeVfx(v.path)} aria-label="Remove VFX">
                    <Trash2 className="size-3.5 text-red-400" />
                  </Button>
                ) : (
                  <Button className="px-2 py-0.5 text-[11px]" onClick={() => void studio.addVfx(v.path, v.attachSocket ?? null)}>
                    <Plus className="size-3" /> {t('โหลด', 'Attach')}
                  </Button>
                )}
              </div>
            )
          })}
        </div>
      )}

      {studio.vfxEntries.length > 0 && (
        <div className="space-y-2">
          <div className="text-[11px] font-medium text-neutral-300">
            {t('ตัวเลือกการแนบ Socket & ดีบัก', 'Active VFX & Socket Binding')}
          </div>
          {studio.vfxEntries.map((e) => (
            <div key={e.path} className="flex items-center gap-1.5 rounded border border-white/[.08] bg-black/25 px-2 py-1.5">
              <span className="min-w-0 flex-1 truncate font-mono text-[11px] text-neutral-200">{e.name}</span>
              <Select
                value={e.socket ?? ''}
                onChange={(ev) => studio.setVfxSocket(e.path, ev.target.value || null)}
                className="w-32 text-[11px]"
              >
                <option value="">{t('จุดเริ่มต้น (Root)', 'Origin (Root)')}</option>
                {sockets.map((s) => (
                  <option key={s} value={s}>{s}</option>
                ))}
              </Select>
              <Button variant="ghost" className="px-1.5 py-0.5 text-[11px]" onClick={() => studio.removeVfx(e.path)} aria-label="Remove VFX">
                <Trash2 className="size-3.5 text-neutral-400 hover:text-red-400" />
              </Button>
            </div>
          ))}

          <VfxDebugPanel
            activeSockets={sockets}
            systems={studio.vfxEntries.map((e) => ({
              data: e.vfx.data,
              attachSocket: e.socket,
              visible: e.visible,
              onToggle: (v) => studio.setVfxVisible(e.path, v),
              runtimeStats: e.vfx.getDiagnostics(),
            }))}
          />
        </div>
      )}

      <div className="space-y-1.5 rounded-lg border border-white/[.08] bg-black/25 p-2">
        <div className="text-[11px] font-medium text-neutral-300">
          {t('ค้นหา Niagara Catalog (NS_*)', 'Attach from Niagara Catalog')}
        </div>
        <div className="flex gap-1.5">
          <div className="relative flex-1">
            <Search className="pointer-events-none absolute left-2 top-1/2 size-3.5 -translate-y-1/2 text-neutral-500" />
            <input
              value={query}
              onChange={(e) => {
                const v = e.target.value
                setQuery(v)
                void studio.loadVfxCatalog(v)
              }}
              placeholder={t('ค้นหาชื่อ VFX เช่น Fire, Hair, Dash...', 'Search NS_... (e.g. Munin, Fire, Shot)')}
              className="w-full rounded border border-white/[.1] bg-black/40 py-1 pl-7 pr-2 text-[11px] text-white outline-none focus:border-sky-400"
            />
          </div>
          {sockets.length > 0 && (
            <Select value={selectedSocket} onChange={(e) => setSelectedSocket(e.target.value)} className="w-28 text-[11px]">
              <option value="">Root</option>
              {sockets.map((s) => <option key={s} value={s}>{s}</option>)}
            </Select>
          )}
        </div>
        <div className="max-h-44 space-y-1 overflow-y-auto pr-1">
          {studio.vfxCatalog.map((item) => {
            const loaded = activeSet.has(item.path)
            return (
              <div key={item.path} className="flex items-center justify-between gap-2 rounded bg-white/[.02] px-2 py-1 hover:bg-white/[.05]">
                <span className="min-w-0 flex-1 truncate font-mono text-[10px] text-neutral-300" title={item.path}>
                  {item.name}
                </span>
                <Button
                  className="px-2 py-0.5 text-[11px]"
                  variant={loaded ? 'ghost' : 'normal'}
                  disabled={loaded}
                  onClick={() => void studio.addVfx(item.path, selectedSocket || null)}
                >
                  {loaded ? t('โหลดแล้ว', 'Loaded') : t('เพิ่ม', 'Add')}
                </Button>
              </div>
            )
          })}
        </div>
      </div>
    </div>
  )
}

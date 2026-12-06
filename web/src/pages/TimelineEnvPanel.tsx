import { useEffect, useState } from 'react'
import { Flame, Globe, Search } from 'lucide-react'
import { get, type NiagaraVfxSystemData, type SequenceEnvironmentInfo, type WorldMapItem, type WorldMapListResponse } from '@/lib/api'
import { useLang } from '@/lib/lang'
import { baseName, num } from '@/lib/util'
import { Badge, Check, Select } from '@/ui'
import { VfxDebugPanel, type EmitterRuntimeDiagnostics } from '@/ui/VfxDebugPanel'
import type { WorldStreamStats } from '@/viewer/world'

export type TimelineEnvLayers = {
  terrain: boolean
  buildings: boolean
  props: boolean
  vegetation: boolean
  other: boolean
  atmosphere: boolean
}

export type TimelineVfxFilter = {
  show: boolean
  character: boolean
  environment: boolean
  particles: boolean
}

export function TimelineEnvPanel({
  envInfo,
  showEnv,
  onToggleEnv,
  manualMapPath,
  onManualMap,
  layers,
  onLayerChange,
  envStats,
  vfxFilter,
  onVfxFilter,
  vfxSystems,
}: {
  envInfo: SequenceEnvironmentInfo | null
  showEnv: boolean
  onToggleEnv: (v: boolean) => void
  manualMapPath: string
  onManualMap: (path: string) => void
  layers: TimelineEnvLayers
  onLayerChange: (next: TimelineEnvLayers) => void
  envStats: WorldStreamStats | null
  vfxFilter: TimelineVfxFilter
  onVfxFilter: (next: TimelineVfxFilter) => void
  vfxSystems: { data: NiagaraVfxSystemData; attachSocket?: string | null; visible: boolean; isCharacter: boolean; runtimeStats?: EmitterRuntimeDiagnostics[] }[]
}) {
  const { t } = useLang()
  const [mapQuery, setMapQuery] = useState('')
  const [mapCatalog, setMapCatalog] = useState<WorldMapItem[]>([])
  const [showPicker, setShowPicker] = useState(false)

  useEffect(() => {
    if (!showPicker) return
    const ac = new AbortController()
    get<WorldMapListResponse>('world/maps', { q: mapQuery, limit: 40 }, ac.signal)
      .then((res) => setMapCatalog(res.items ?? []))
      .catch(() => {})
    return () => ac.abort()
  }, [showPicker, mapQuery])

  const effectiveMap = manualMapPath || envInfo?.primaryMapPath || ''
  const statusTone = envInfo?.resolutionStatus === 'auto' ? 'green' : envInfo?.resolutionStatus === 'partial' ? 'amber' : 'plain'

  return (
    <div className="space-y-2 border-b border-white/[.08] pb-2.5 text-[11px]">
      <div className="flex items-center justify-between">
        <div className="flex items-center gap-1.5 font-semibold text-neutral-200">
          <Globe className="size-3.5 text-sky-400" />
          <span>{t('ฉากสภาพแวดล้อมจริง', 'Game Environment')}</span>
        </div>
        <Check checked={showEnv} onChange={onToggleEnv} label={showEnv ? t('เปิด', 'On') : t('ปิด', 'Off')} />
      </div>

      {envInfo && (
        <div className="space-y-1 rounded-lg bg-well p-2">
          <div className="flex flex-wrap items-center gap-1">
            <Badge tone={statusTone}>{envInfo.resolutionStatus.toUpperCase()}</Badge>
            <Badge>{envInfo.method}</Badge>
            {envInfo.selectedCells.length > 0 && <Badge tone="blue">{envInfo.selectedCells.length} Cells</Badge>}
          </div>
          <div className="truncate font-mono text-[10px] text-neutral-300" title={effectiveMap || 'None'}>
            {effectiveMap ? baseName(effectiveMap) : t('ไม่พบแมปอัตโนมัติ', 'No automatic map match')}
          </div>
          {envInfo.candidateMaps.length > 1 && (
            <Select
              value={effectiveMap}
              onChange={(e) => onManualMap(e.target.value)}
              className="w-full text-[10px]"
              aria-label="Candidate environment map"
            >
              {envInfo.candidateMaps.map((c) => (
                <option key={c.mapPath} value={c.mapPath}>{c.name} ({c.source})</option>
              ))}
            </Select>
          )}
          <button
            type="button"
            onClick={() => setShowPicker((v) => !v)}
            className="text-[10px] text-sky-300 hover:underline"
          >
            {showPicker ? t('ซ่อนตัวเลือกแมปอื่น', 'Hide Manual Map Override') : t('เลือกแมปอื่นด้วยตนเอง (Override)', 'Manual Map Override...')}
          </button>

          {showPicker && (
            <div className="space-y-1 pt-1">
              <div className="relative">
                <Search className="pointer-events-none absolute left-2 top-1/2 size-3 -translate-y-1/2 text-neutral-500" />
                <input
                  value={mapQuery}
                  onChange={(e) => setMapQuery(e.target.value)}
                  placeholder={t('ค้นหาแมป .umap...', 'Search maps (.umap)...')}
                  className="w-full rounded border border-white/[.1] bg-black/40 py-1 pl-6 pr-2 text-[10px] text-white outline-none focus:border-sky-400"
                />
              </div>
              <div className="max-h-28 space-y-0.5 overflow-y-auto">
                {mapCatalog.map((m) => (
                  <button
                    key={m.path}
                    type="button"
                    onClick={() => { onManualMap(m.path); if (!showEnv) onToggleEnv(true); setShowPicker(false) }}
                    className={`flex w-full items-center justify-between rounded px-1.5 py-0.5 text-left font-mono text-[10px] hover:bg-white/[.08] ${m.path === effectiveMap ? 'bg-sky-500/20 text-sky-200' : 'text-neutral-300'}`}
                  >
                    <span className="truncate">{m.name}</span>
                    <span className="ml-1 shrink-0 text-[9px] text-neutral-500">{m.category}</span>
                  </button>
                ))}
              </div>
            </div>
          )}
        </div>
      )}

      {showEnv && (
        <div className="space-y-1.5 rounded-lg bg-well p-2">
          <div className="grid grid-cols-2 gap-x-2 gap-y-1 text-[10px]">
            <Check checked={layers.terrain} onChange={(v) => onLayerChange({ ...layers, terrain: v })} label={t('ภูมิประเทศ', 'Terrain')} />
            <Check checked={layers.buildings} onChange={(v) => onLayerChange({ ...layers, buildings: v })} label={t('สิ่งก่อสร้าง', 'Buildings')} />
            <Check checked={layers.props} onChange={(v) => onLayerChange({ ...layers, props: v })} label={t('พร็อพ', 'Props')} />
            <Check checked={layers.vegetation} onChange={(v) => onLayerChange({ ...layers, vegetation: v })} label={t('ต้นไม้/พืช', 'Vegetation')} />
            <Check checked={layers.other} onChange={(v) => onLayerChange({ ...layers, other: v })} label={t('อื่น ๆ', 'Other Actors')} />
            <Check checked={layers.atmosphere} onChange={(v) => onLayerChange({ ...layers, atmosphere: v })} label={t('แสง/บรรยากาศ', 'Atmosphere')} />
          </div>
          {envStats && (
            <div className="flex flex-wrap gap-1.5 text-[10px] text-neutral-400">
              <span>Nodes: {num(envStats.loadedNodes)}</span>
              <span>Renderables: {num(envStats.renderables)}</span>
              {envStats.loading && <span className="text-sky-300">{Math.round(envStats.progress * 100)}%</span>}
            </div>
          )}
        </div>
      )}

      <div className="space-y-1.5 rounded-lg bg-well p-2">
        <div className="flex items-center justify-between">
          <div className="flex items-center gap-1.5 font-semibold text-neutral-200">
            <Flame className="size-3.5 text-amber-400" />
            <span>Niagara VFX ({vfxSystems.length})</span>
          </div>
          <Check
            checked={vfxFilter.show}
            onChange={(v) => onVfxFilter({ ...vfxFilter, show: v })}
            label={vfxFilter.show ? t('แสดง', 'Show') : t('ซ่อน', 'Hide')}
          />
        </div>
        {vfxSystems.length > 0 && (
          <>
            <div className="grid grid-cols-2 gap-x-2 gap-y-1 text-[10px]">
              <Check checked={vfxFilter.character} onChange={(v) => onVfxFilter({ ...vfxFilter, character: v })} label={t('เอฟเฟกต์ตัวละคร', 'Character FX')} />
              <Check checked={vfxFilter.environment} onChange={(v) => onVfxFilter({ ...vfxFilter, environment: v })} label={t('เอฟเฟกต์ฉาก', 'Env FX')} />
              <Check checked={vfxFilter.particles} onChange={(v) => onVfxFilter({ ...vfxFilter, particles: v })} label={t('พาร์ติเคิล', 'Particles')} />
            </div>
            <details className="pt-0.5">
              <summary className="cursor-pointer text-[10px] text-sky-300 hover:underline">
                {t('ดูรายละเอียด VFX Debug', 'Inspect Sequence VFX Details')}
              </summary>
              <div className="mt-1.5 max-h-48 overflow-y-auto">
                <VfxDebugPanel systems={vfxSystems} />
              </div>
            </details>
          </>
        )}
      </div>
    </div>
  )
}

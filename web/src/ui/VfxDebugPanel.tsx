import { useState } from 'react'
import { AlertTriangle, BarChart3, ChevronDown, ChevronRight, Flame, Layers } from 'lucide-react'
import { get, type NiagaraVfxCoverageReport, type NiagaraVfxCurveData, type NiagaraVfxSystemData } from '@/lib/api'
import { useLang } from '@/lib/lang'
import { baseName } from '@/lib/util'
import { Badge, Button } from '@/ui'

export type EmitterRuntimeDiagnostics = {
  emitterName: string
  rendererName: string
  kind: string
  activeParticles: number
  poolCapacity: number
  cappedAtLimit: boolean
  hasRealTexture: boolean
  usedRadialFallback: boolean
  usedMissingMaterialFallback: boolean
  usedSpawnFallback: boolean
  usedVelocityFallback: boolean
  usedColorFallback: boolean
  simulationMode: 'closed-form' | 'hybrid-checkpoint' | 'vectorvm' | 'ribbon' | 'light'
}

export type VfxDebugSystemEntry = {
  data: NiagaraVfxSystemData
  attachSocket?: string | null
  visible?: boolean
  onToggle?: (v: boolean) => void
  runtimeStats?: EmitterRuntimeDiagnostics[]
}

function colorCurveGradient(curve: NiagaraVfxCurveData): string | null {
  if (curve.kind !== 'color' || curve.samples.length < 8) return null
  const count = Math.floor(curve.samples.length / 4)
  const stops: string[] = []
  const maxStops = Math.min(count, 10)
  for (let i = 0; i < maxStops; i++) {
    const idx = Math.round((i / Math.max(1, maxStops - 1)) * (count - 1)) * 4
    const r = Math.min(255, Math.max(0, Math.round((curve.samples[idx] ?? 1) * 255)))
    const g = Math.min(255, Math.max(0, Math.round((curve.samples[idx + 1] ?? 1) * 255)))
    const b = Math.min(255, Math.max(0, Math.round((curve.samples[idx + 2] ?? 1) * 255)))
    const a = Math.min(1, Math.max(0.05, curve.samples[idx + 3] ?? 1))
    const pct = Math.round((i / Math.max(1, maxStops - 1)) * 100)
    stops.push(`rgba(${r},${g},${b},${a.toFixed(2)}) ${pct}%`)
  }
  return `linear-gradient(to right, ${stops.join(', ')})`
}

export function VfxDebugPanel({
  systems,
  activeSockets,
}: {
  systems: VfxDebugSystemEntry[]
  activeSockets?: string[]
}) {
  const { t } = useLang()
  const [coverage, setCoverage] = useState<NiagaraVfxCoverageReport | null>(null)
  const [covLoading, setCovLoading] = useState(false)
  const [covOpen, setCovOpen] = useState(false)

  const loadCoverage = async () => {
    if (coverage) {
      setCovOpen((o) => !o)
      return
    }
    setCovLoading(true)
    setCovOpen(true)
    try {
      const res = await get<NiagaraVfxCoverageReport>('vfx/coverage', { sample: 200 })
      setCoverage(res)
    } catch {
      setCovOpen(false)
    } finally {
      setCovLoading(false)
    }
  }

  return (
    <div className="space-y-2 text-[11px]">
      {!systems.length ? (
        <div className="rounded-lg border border-white/[.08] bg-black/30 p-3 text-[11px] text-neutral-400">
          {t('ไม่มี Niagara VFX ที่โหลดอยู่ในฉากนี้', 'No Niagara VFX systems currently active.')}
        </div>
      ) : (
        systems.map(({ data, attachSocket, visible = true, onToggle, runtimeStats }) => (
          <div key={data.assetPath} className="space-y-2 rounded-lg border border-white/[.08] bg-black/35 p-2.5">
            <div className="flex items-center justify-between gap-2">
              <div className="flex min-w-0 items-center gap-1.5 font-semibold text-white">
                <Flame className="size-3.5 shrink-0 text-amber-400" />
                <span className="truncate" title={data.assetPath}>{data.name}</span>
              </div>
              <div className="flex items-center gap-1.5">
                <Badge tone="blue">{data.kind}</Badge>
                {onToggle && (
                  <label className="flex items-center gap-1 text-[10px] text-neutral-300">
                    <input type="checkbox" checked={visible} onChange={(e) => onToggle(e.target.checked)} />
                    {t('แสดง', 'Show')}
                  </label>
                )}
              </div>
            </div>

            <div className="break-all font-mono text-[10px] text-neutral-500">{data.assetPath}</div>
            <div className="flex flex-wrap gap-1.5 text-[10px]">
              <Badge>{data.emitters.length} Emitters</Badge>
              <Badge>{data.renderers.length} Renderers</Badge>
              {data.systemLoopBehavior && (
                <Badge tone={data.systemLoopBehavior === 'Once' ? 'blue' : 'plain'}>
                  Sys: {data.systemLoopBehavior}{data.systemLoopDuration ? ` (${data.systemLoopDuration.toFixed(2)}s)` : ''}
                </Badge>
              )}
              {data.userParameters && data.userParameters.length > 0 && (
                <Badge tone="plain">UserParams: {data.userParameters.length}</Badge>
              )}
              {attachSocket && <Badge tone="green">Socket: {attachSocket}</Badge>}
              {!attachSocket && activeSockets && activeSockets.length > 0 && (
                <Badge tone="plain">Origin (root)</Badge>
              )}
            </div>

            {data.missingDependencies.length > 0 && (
              <div className="rounded border border-amber-500/30 bg-amber-500/10 p-1.5 text-[10px] text-amber-200">
                <div className="flex items-center gap-1 font-medium">
                  <AlertTriangle className="size-3" /> Missing Dependencies ({data.missingDependencies.length})
                </div>
                {data.missingDependencies.map((d, i) => <div key={i} className="break-all font-mono">{d}</div>)}
              </div>
            )}

            <div className="space-y-1.5">
              {data.renderers.map((r, i) => {
                const rt = runtimeStats?.[i]
                const statusTone = r.simulationStatus === 'moduleResolved'
                  ? 'green'
                  : r.simulationStatus === 'partial'
                    ? 'blue'
                    : 'amber'
                const hasFallbacks = Boolean(
                  rt && (rt.usedRadialFallback || rt.usedMissingMaterialFallback || rt.usedSpawnFallback || rt.usedVelocityFallback || rt.usedColorFallback || rt.cappedAtLimit),
                )
                return (
                  <div key={i} className="space-y-1.5 rounded border border-white/[.06] bg-neutral-900/70 p-2">
                    <div className="flex flex-wrap items-center justify-between gap-1.5">
                      <span className="flex items-center gap-1 font-medium text-neutral-200">
                        <Layers className="size-3 text-sky-400" />
                        {r.emitterName} · {r.name}
                      </span>
                      <div className="flex flex-wrap gap-1">
                        {r.simTarget && <Badge tone="plain">{r.simTarget}</Badge>}
                        {r.localSpace !== null && r.localSpace !== undefined && (
                          <Badge tone="plain">{r.localSpace ? 'Local' : 'World'}</Badge>
                        )}
                        <Badge tone={statusTone}>
                          {r.rendererKind} · {r.simulationStatus}
                        </Badge>
                      </div>
                    </div>

                    <div className="grid grid-cols-2 gap-x-2 gap-y-0.5 font-mono text-[10px] text-neutral-400">
                      <div>SubUV: {r.subImageSize[0]}×{r.subImageSize[1]}{r.subUv?.animationMode ? ` (${r.subUv.animationMode})` : ''}</div>
                      <div>Blend: {r.material?.blend ?? 'none'}</div>
                      <div>
                        Loop: {r.loopBehavior ?? (r.isLooping === false ? 'Once' : r.isLooping === true ? 'Loop' : 'null (baked)')}
                        {r.loopDuration ? ` (${r.loopDuration.toFixed(2)}s)` : ''}
                      </div>
                      <div>
                        Spawn: {r.spawnRate != null ? `${r.spawnRate.toFixed(1)}/s` : r.burstCount != null ? `Burst ${r.burstCount}` : 'null (baked)'}
                        {r.burstCount != null && r.spawnRate != null && r.burstCount > 0 ? ` + B:${r.burstCount}` : ''}
                      </div>
                      <div>
                        Life: {r.lifetimeMin != null && r.lifetimeMax != null ? `${r.lifetimeMin.toFixed(2)}–${r.lifetimeMax.toFixed(2)}s` : 'null (baked)'}
                      </div>
                      <div>
                        Size: {r.initialSize ? `${r.initialSize.map((v) => v.toFixed(2)).join('×')}m` : 'null (baked)'}
                      </div>
                      <div>Align: {r.alignment}</div>
                      <div>Facing: {r.facingMode}</div>
                    </div>

                    {rt && (
                      <div className="flex flex-wrap items-center gap-1 font-mono text-[10px] text-neutral-300">
                        <Badge tone="plain">Active: {rt.activeParticles}/{rt.poolCapacity}</Badge>
                        <Badge tone="plain">Sim: {rt.simulationMode}</Badge>
                        {hasFallbacks && (
                          <span className="flex flex-wrap gap-1">
                            {rt.usedRadialFallback && <Badge tone="amber">Fallback: Radial</Badge>}
                            {rt.usedMissingMaterialFallback && <Badge tone="red">Fallback: MissingMat</Badge>}
                            {rt.usedSpawnFallback && <Badge tone="amber">Fallback: Spawn</Badge>}
                            {rt.usedVelocityFallback && <Badge tone="amber">Fallback: ZeroVel</Badge>}
                            {rt.usedColorFallback && <Badge tone="amber">Fallback: Color</Badge>}
                            {rt.cappedAtLimit && <Badge tone="amber">Pool Capped (2000)</Badge>}
                          </span>
                        )}
                      </div>
                    )}

                    {r.materialFilePath && (
                      <div className="truncate font-mono text-[10px] text-sky-300" title={r.materialFilePath}>
                        Material: {baseName(r.materialFilePath)}
                        {r.material?.parentPath ? ` (Parent: ${baseName(r.material.parentPath)})` : ''}
                      </div>
                    )}
                    {r.meshFilePath && (
                      <div className="truncate font-mono text-[10px] text-emerald-300" title={r.meshFilePath}>
                        Mesh: {baseName(r.meshFilePath)}
                      </div>
                    )}
                    {r.material?.baseColor && (
                      <div className="truncate font-mono text-[10px] text-neutral-400">
                        BaseTex: {baseName(r.material.baseColor)}
                        {r.material.opacity && r.material.opacity !== r.material.baseColor ? ` · Opacity: ${baseName(r.material.opacity)}` : ''}
                        {r.material.emissiveMask ? ` · EmissiveMask: ${baseName(r.material.emissiveMask)}` : ''}
                      </div>
                    )}

                    {r.curves && r.curves.length > 0 && (
                      <div className="space-y-1 pt-0.5">
                        <div className="text-[10px] font-medium text-neutral-300">Curves ({r.curves.length})</div>
                        {r.curves.slice(0, 4).map((c, ci) => {
                          const grad = colorCurveGradient(c)
                          return (
                            <div key={ci} className="space-y-0.5">
                              <div className="flex items-center justify-between font-mono text-[9px] text-neutral-400">
                                <span className="truncate">{c.bindingHint || c.name}</span>
                                <span>{c.kind} ({Math.floor(c.samples.length / c.channelCount)} pts)</span>
                              </div>
                              {grad && <div className="h-2 w-full rounded border border-white/10" style={{ background: grad }} />}
                            </div>
                          )
                        })}
                      </div>
                    )}

                    {r.modules && r.modules.length > 0 && (
                      <div className="flex flex-wrap gap-1 pt-0.5">
                        {r.modules.map((m, mi) => (
                          <Badge
                            key={mi}
                            tone={m.status === 'supported' ? 'green' : m.status === 'approximated' ? 'amber' : 'red'}
                            title={`${m.stage} (${m.source})`}
                          >
                            {m.name}
                          </Badge>
                        ))}
                      </div>
                    )}

                    {r.features && (r.features.unavailable.length > 0 || r.features.unsupported.length > 0) && (
                      <div className="font-mono text-[9px] text-neutral-400">
                        {r.features.unavailable.length > 0 && <div>Unavailable: {r.features.unavailable.join(', ')}</div>}
                        {r.features.unsupported.length > 0 && <div className="text-rose-300/90">Unsupported: {r.features.unsupported.join(', ')}</div>}
                      </div>
                    )}

                    {r.warnings.length > 0 && (
                      <div className="text-[10px] text-amber-300/90">{r.warnings.join(' · ')}</div>
                    )}
                  </div>
                )
              })}
            </div>
          </div>
        ))
      )}

      <div className="rounded-lg border border-white/[.08] bg-black/30 p-2">
        <div className="flex items-center justify-between gap-2">
          <Button variant="ghost" className="px-1.5 py-0.5 text-[10px]" onClick={() => void loadCoverage()} loading={covLoading}>
            {covOpen ? <ChevronDown className="size-3" /> : <ChevronRight className="size-3" />}
            <BarChart3 className="size-3 text-sky-400" />
            <span>{t('สถิติ Extraction Coverage ทั้ง Catalog', 'Catalog Extraction Coverage')}</span>
          </Button>
          {coverage && <Badge tone="blue">{coverage.sampledSystems}/{coverage.totalCatalogSystems}</Badge>}
        </div>
        {covOpen && coverage && (
          <div className="mt-2 space-y-1.5 font-mono text-[10px] text-neutral-300">
            <div className="grid grid-cols-2 gap-1 text-neutral-400">
              <div>Emitters: {coverage.totalEmitters}</div>
              <div>Failed: {coverage.failedSystems}</div>
              <div>CPU: {coverage.cpuEmitters}</div>
              <div>GPU: {coverage.gpuEmitters}</div>
              <div>Stateless: {coverage.statelessEmitters}</div>
              <div>Renderers: {coverage.totalRenderers}</div>
              <div>Resolved: {coverage.moduleResolvedRenderers}</div>
              <div>Partial: {coverage.partialRenderers}</div>
              <div>Sprites w/Tex: {coverage.spritesWithRealTexture}</div>
              <div>Radial Fallback: {coverage.spritesNeedingRadialFallback}</div>
              <div>Meshes w/Mat: {coverage.meshesWithMaterial}</div>
              <div>Meshes NoMat: {coverage.meshesMissingMaterial}</div>
            </div>
            {coverage.topModules.length > 0 && (
              <div>
                <div className="mb-1 text-[9px] text-neutral-400">Top Modules:</div>
                <div className="flex flex-wrap gap-1">
                  {coverage.topModules.slice(0, 12).map((m) => (
                    <Badge key={m.name} tone="plain">{m.name}: {m.count}</Badge>
                  ))}
                </div>
              </div>
            )}
          </div>
        )}
      </div>
    </div>
  )
}

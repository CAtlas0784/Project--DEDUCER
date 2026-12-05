import { AlertTriangle, Flame, Layers } from 'lucide-react'
import type { NiagaraVfxSystemData } from '@/lib/api'
import { useLang } from '@/lib/lang'
import { baseName } from '@/lib/util'
import { Badge } from '@/ui'

export function VfxDebugPanel({
  systems,
  activeSockets,
}: {
  systems: { data: NiagaraVfxSystemData; attachSocket?: string | null; visible?: boolean; onToggle?: (v: boolean) => void }[]
  activeSockets?: string[]
}) {
  const { t } = useLang()

  if (!systems.length) {
    return (
      <div className="rounded-lg border border-white/[.08] bg-black/30 p-3 text-[11px] text-neutral-400">
        {t('ไม่มี Niagara VFX ที่โหลดอยู่ในฉากนี้', 'No Niagara VFX systems currently active.')}
      </div>
    )
  }

  return (
    <div className="space-y-2 text-[11px]">
      {systems.map(({ data, attachSocket, visible = true, onToggle }) => (
        <div key={data.assetPath} className="rounded-lg border border-white/[.08] bg-black/35 p-2.5 space-y-2">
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
            {data.renderers.map((r, i) => (
              <div key={i} className="rounded border border-white/[.06] bg-neutral-900/70 p-2 space-y-1">
                <div className="flex items-center justify-between gap-2">
                  <span className="flex items-center gap-1 font-medium text-neutral-200">
                    <Layers className="size-3 text-sky-400" />
                    {r.emitterName} · {r.name}
                  </span>
                  <Badge tone={r.simulationStatus === 'parameterResolved' ? 'green' : 'amber'}>
                    {r.rendererKind} · {r.simulationStatus}
                  </Badge>
                </div>
                <div className="grid grid-cols-2 gap-x-2 gap-y-0.5 font-mono text-[10px] text-neutral-400">
                  <div>Type: {r.rawType}</div>
                  <div>SubUV: {r.subImageSize[0]}×{r.subImageSize[1]}</div>
                  <div>Blend: {r.material?.blend ?? 'none'}</div>
                  <div>Profile: {r.material?.shaderProfile ?? 'default'}</div>
                  <div>SpawnRate: {r.spawnRate.toFixed(1)}/s</div>
                  <div>Lifetime: {r.lifetimeMin.toFixed(2)}–{r.lifetimeMax.toFixed(2)}s</div>
                </div>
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
                    {r.material.emissiveMask ? ` · EmissiveMask: ${baseName(r.material.emissiveMask)}` : ''}
                  </div>
                )}
                {r.warnings.length > 0 && (
                  <div className="text-[10px] text-amber-300/90">{r.warnings.join(' · ')}</div>
                )}
              </div>
            ))}
          </div>
        </div>
      ))}
    </div>
  )
}

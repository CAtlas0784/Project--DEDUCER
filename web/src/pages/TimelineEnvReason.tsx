import type { SequenceEnvironmentInfo } from '@/lib/api'
import { useLang } from '@/lib/lang'
import { baseName } from '@/lib/util'
import { Badge } from '@/ui'

/** Why this map was chosen for the cutscene, and the way back from a map chosen by hand. */
export function TimelineEnvReason({ envInfo, manualMapPath, onAuto }: { envInfo: SequenceEnvironmentInfo | null; manualMapPath: string; onAuto: () => void }) {
  const { t } = useLang()
  if (!envInfo) return null
  const provenance = envInfo.provenance ?? []
  if (!envInfo.method && !provenance.length && !manualMapPath) return null
  return (
    <div className="space-y-0.5 rounded-lg bg-well p-2 text-[10px] text-neutral-400">
      {manualMapPath && (
        <div className="flex items-center justify-between gap-1 text-[11px]">
          <span className="truncate text-amber-300" title={manualMapPath}>{t('เลือกเอง', 'Manual')}: {baseName(manualMapPath)}</span>
          <button type="button" onClick={onAuto} className="shrink-0 text-sky-300 hover:underline">{t('กลับเป็นอัตโนมัติ', 'Back to Auto')}</button>
        </div>
      )}
      <div className="font-semibold text-neutral-300">
        {t('เหตุผลที่เลือกแมปอัตโนมัติ', 'Why Auto chose its map')}: {envInfo.method}{envInfo.confidence ? ` (${envInfo.confidence})` : ''}
      </div>
      {provenance.slice(0, 3).map((line, i) => <div key={i} className="line-clamp-2 break-all" title={line}>{line}</div>)}
      {provenance.length > 3 && <div title={provenance.slice(3).join('\n')}>+{provenance.length - 3}</div>}
    </div>
  )
}

/** The actors the sequence names that the map does not hold, as one entry with a count. */
export function ActorsNotInMap({ items }: { items: { path: string; detail?: string | null }[] }) {
  const { t } = useLang()
  if (!items.length) return null
  return (
    <details className="mb-1 rounded-lg bg-well p-2">
      <summary className="cursor-pointer"><Badge tone="blue">{t('ไม่มี actor ใน map', 'Actor not in map')} × {items.length}</Badge></summary>
      {items.map((m) => <div key={m.path} className="mt-1 break-all text-neutral-300" title={m.detail || m.path}>{baseName(m.path)}</div>)}
    </details>
  )
}

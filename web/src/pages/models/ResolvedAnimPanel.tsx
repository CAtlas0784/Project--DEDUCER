import { useEffect, useMemo, useRef, useState } from 'react'
import { Play, Pause, SkipForward, Bone, AlertCircle, Box } from 'lucide-react'
import { useLang } from '@/lib/lang'
import type { AnimResolveResult, BlendSpaceSampleInfo, MontageSegmentInfo } from '@/lib/api'

export function ResolvedAnimPanel({
  resolved,
  selectedTarget,
  onSelectTarget,
  onPlaySequence,
  currentClipPath,
  playbackPaused,
}: {
  resolved: AnimResolveResult
  selectedTarget: string
  onSelectTarget: (targetPath: string) => void
  onPlaySequence: (animFilePath: string, rate?: number) => void
  currentClipPath?: string
  playbackPaused?: boolean
}) {
  const { t } = useLang()

  // BlendSpace 1D / 2D state
  const isBlendSpace = resolved.exportType === 'BlendSpace' || resolved.exportType === 'BlendSpace1D' || resolved.exportType === 'AimOffsetBlendSpace'
  const isMontage = resolved.exportType === 'AnimMontage'

  const xMin = resolved.axisX?.min ?? 0
  const xMax = resolved.axisX?.max ?? 100
  const yMin = resolved.axisY?.min ?? 0
  const yMax = resolved.axisY?.max ?? 100
  const hasY = !!resolved.axisY || (resolved.blendSamples?.some((s) => Math.abs(s.y) > 1e-4) ?? false)

  const [bx, setBx] = useState<number>(() => (resolved.blendSamples?.[0]?.x ?? (xMin + xMax) * 0.5))
  const [by, setBy] = useState<number>(() => (resolved.blendSamples?.[0]?.y ?? (yMin + yMax) * 0.5))
  const padRef = useRef<HTMLDivElement>(null)

  // Montage auto-advance state
  const playableSegments = useMemo(
    () => (resolved.montageSegments ?? []).filter((s) => s.loadable && s.animFilePath),
    [resolved.montageSegments],
  )
  const [activeSegIdx, setActiveSegIdx] = useState(0)
  const [autoSequence, setAutoSequence] = useState(false)

  // Nearest BlendSpace sample calculation
  const nearestSample = useMemo((): { sample: BlendSpaceSampleInfo; dist: number } | null => {
    const samples = (resolved.blendSamples ?? []).filter((s) => s.loadable && s.animFilePath)
    if (!samples.length) return null
    const xSpan = Math.max(1e-4, Math.abs(xMax - xMin))
    const ySpan = Math.max(1e-4, Math.abs(yMax - yMin))
    let best = samples[0]
    let bestD = Infinity
    for (const s of samples) {
      const dx = (s.x - bx) / xSpan
      const dy = hasY ? (s.y - by) / ySpan : 0
      const d = Math.hypot(dx, dy)
      if (d < bestD) {
        bestD = d
        best = s
      }
    }
    return { sample: best, dist: bestD }
  }, [resolved.blendSamples, bx, by, xMin, xMax, yMin, yMax, hasY])

  // Trigger BlendSpace nearest animation when parameter moves
  useEffect(() => {
    if (!isBlendSpace || !nearestSample?.sample.animFilePath) return
    if (nearestSample.sample.animFilePath !== currentClipPath) {
      onPlaySequence(nearestSample.sample.animFilePath, nearestSample.sample.rateScale)
    }
  }, [isBlendSpace, nearestSample?.sample.animFilePath, currentClipPath, onPlaySequence])

  // Auto-advance Montage segments timer
  useEffect(() => {
    if (!isMontage || !autoSequence || playbackPaused || playableSegments.length <= 1) return
    const cur = playableSegments[activeSegIdx % playableSegments.length]
    const rawDur = Math.max(0.15, (cur.animEndTime - cur.animStartTime) / Math.max(0.1, Math.abs(cur.playRate))) * Math.max(1, cur.loopingCount)
    const timer = setTimeout(() => {
      const nextIdx = (activeSegIdx + 1) % playableSegments.length
      setActiveSegIdx(nextIdx)
      const next = playableSegments[nextIdx]
      if (next.animFilePath) onPlaySequence(next.animFilePath, next.playRate)
    }, rawDur * 1000)
    return () => clearTimeout(timer)
  }, [isMontage, autoSequence, playbackPaused, activeSegIdx, playableSegments, onPlaySequence])

  const handlePadPointer = (e: React.PointerEvent<HTMLDivElement>) => {
    const el = padRef.current
    if (!el || !(e.buttons & 1 || e.type === 'pointerdown')) return
    const rect = el.getBoundingClientRect()
    const nx = Math.max(0, Math.min(1, (e.clientX - rect.left) / rect.width))
    const ny = Math.max(0, Math.min(1, 1 - (e.clientY - rect.top) / rect.height))
    setBx(xMin + nx * (xMax - xMin))
    if (hasY) setBy(yMin + ny * (yMax - yMin))
  }

  const playSegment = (seg: MontageSegmentInfo, idx: number) => {
    setActiveSegIdx(idx)
    if (seg.animFilePath) onPlaySequence(seg.animFilePath, seg.playRate)
  }

  return (
    <div className="space-y-3 border-b border-white/[.08] pb-3">
      <div className="rounded-lg border border-sky-500/25 bg-sky-950/20 p-2.5 space-y-2 text-xs">
        <div className="flex items-center justify-between gap-2">
          <div className="min-w-0">
            <div className="text-[10px] uppercase tracking-wider text-sky-300 font-semibold">{resolved.exportType}</div>
            <div className="font-medium text-white truncate" title={resolved.assetPath}>{resolved.assetName}</div>
          </div>
          {resolved.duration > 0 && (
            <span className="shrink-0 rounded bg-white/[.06] px-1.5 py-0.5 font-mono text-[11px] text-neutral-300">
              {resolved.duration.toFixed(2)}s
            </span>
          )}
        </div>

        <div className="space-y-1">
          <div className="text-[11px] text-neutral-400">{t('โมเดลเป้าหมายที่แสดงผล:', 'Target Preview Rig:')}</div>
          <div className="flex flex-col gap-1">
            {resolved.compatibleModels.slice(0, 8).map((m) => (
              <button
                key={m.path}
                type="button"
                onClick={() => onSelectTarget(m.path)}
                className={`flex items-center gap-1.5 rounded px-2 py-1 text-left text-[11px] border ${
                  selectedTarget === m.path
                    ? 'border-emerald-400/50 bg-emerald-500/15 text-emerald-100'
                    : 'border-white/[.06] bg-white/[.02] text-neutral-300 hover:bg-white/[.06]'
                }`}
              >
                <Box className="size-3 shrink-0" />
                <span className="truncate">{m.name}</span>
              </button>
            ))}
            {resolved.canUseSkeletonRigFallback && resolved.skeletonFilePath && (
              <button
                type="button"
                onClick={() => onSelectTarget(`skelrig:${resolved.skeletonFilePath}`)}
                className={`flex items-center gap-1.5 rounded px-2 py-1 text-left text-[11px] border ${
                  selectedTarget.startsWith('skelrig:')
                    ? 'border-sky-400/50 bg-sky-500/20 text-sky-100'
                    : 'border-white/[.06] bg-white/[.02] text-neutral-300 hover:bg-white/[.06]'
                }`}
              >
                <Bone className="size-3 shrink-0" />
                <span className="truncate">
                  {t('Skeleton-only Rig (กระดูกจริง)', 'Skeleton-only Rig')} ({resolved.skeletonBones?.length ?? 0} bones)
                </span>
              </button>
            )}
            {resolved.compatibleModels.length === 0 && !resolved.canUseSkeletonRigFallback && (
              <div className="flex items-center gap-1.5 text-amber-300 text-[11px]">
                <AlertCircle className="size-3.5 shrink-0" />
                {t('ไม่พบ SkeletalMesh หรือ USkeleton ที่เชื่อมต่อในคลัง', 'No compatible SkeletalMesh or Skeleton found in VFS.')}
              </div>
            )}
          </div>
        </div>
      </div>

      {isMontage && (
        <div className="space-y-2">
          <div className="text-[11px] font-semibold text-neutral-300">{`${t('ลำดับ Montage', 'Montage Tracks')} (${playableSegments.length})`}</div>
          <div className="space-y-2 text-xs">
            {playableSegments.length > 1 && (
              <button
                type="button"
                onClick={() => setAutoSequence((x) => !x)}
                className={`w-full flex items-center justify-center gap-1.5 rounded px-2 py-1.5 border ${
                  autoSequence ? 'border-emerald-400/40 bg-emerald-500/20 text-emerald-200' : 'border-white/[.1] text-neutral-300 hover:bg-white/[.06]'
                }`}
              >
                {autoSequence ? <Pause className="size-3.5" /> : <Play className="size-3.5" />}
                {autoSequence ? t('กำลังเล่นเรียง Segment อัตโนมัติ', 'Auto-Sequencing Segments') : t('เล่นต่อเนื่องทุก Segment', 'Play Montage Sequence')}
              </button>
            )}

            {(resolved.montageSections?.length ?? 0) > 0 && (
              <div className="space-y-1">
                <div className="text-[11px] text-neutral-400">{t('Sections:', 'Sections:')}</div>
                <div className="flex flex-wrap gap-1">
                  {resolved.montageSections!.map((sec, i) => (
                    <button
                      key={`${sec.name}-${i}`}
                      type="button"
                      disabled={!sec.linkedAnimFilePath}
                      onClick={() => sec.linkedAnimFilePath && onPlaySequence(sec.linkedAnimFilePath)}
                      className="rounded border border-white/[.1] bg-white/[.04] px-2 py-0.5 text-[11px] text-neutral-200 hover:bg-white/[.1] disabled:opacity-40"
                    >
                      {sec.name} ({sec.segmentBeginTime.toFixed(2)}s)
                    </button>
                  ))}
                </div>
              </div>
            )}

            <div className="space-y-1 max-h-48 overflow-y-auto pr-1">
              {(resolved.montageSegments ?? []).map((seg, i) => (
                <button
                  key={`${seg.slotName}-${i}`}
                  type="button"
                  disabled={!seg.loadable}
                  onClick={() => playSegment(seg, i)}
                  className={`w-full flex items-center justify-between gap-2 rounded border px-2 py-1.5 text-left text-[11px] ${
                    seg.animFilePath === currentClipPath
                      ? 'border-sky-400/50 bg-sky-500/15 text-white'
                      : 'border-white/[.06] bg-white/[.02] text-neutral-300 hover:bg-white/[.06]'
                  } disabled:opacity-40`}
                >
                  <div className="min-w-0">
                    <div className="font-medium truncate">{seg.animName ?? '(Missing Anim)'}</div>
                    <div className="text-[10px] text-neutral-500">
                      {seg.slotName} · {seg.startPos.toFixed(2)}s · ×{seg.playRate.toFixed(2)}
                    </div>
                  </div>
                  <SkipForward className="size-3 shrink-0 text-neutral-400" />
                </button>
              ))}
            </div>
          </div>
        </div>
      )}

      {isBlendSpace && (
        <div className="space-y-2.5">
          <div className="text-[11px] font-semibold text-neutral-300">{`${t('ควบคุม BlendSpace', 'BlendSpace Grid')} (${resolved.blendSamples?.length ?? 0})`}</div>
          <div className="space-y-2.5 text-xs">
            <div className="space-y-1">
              <div className="flex justify-between text-[11px] text-neutral-300">
                <span>{resolved.axisX?.displayName ?? 'X'}: <strong>{bx.toFixed(1)}</strong></span>
                {hasY && <span>{resolved.axisY?.displayName ?? 'Y'}: <strong>{by.toFixed(1)}</strong></span>}
              </div>

              {hasY ? (
                <div
                  ref={padRef}
                  onPointerDown={handlePadPointer}
                  onPointerMove={handlePadPointer}
                  className="relative h-36 w-full rounded-lg border border-white/[.12] bg-neutral-900/90 cursor-crosshair select-none touch-none overflow-hidden"
                >
                  {(resolved.blendSamples ?? []).map((s, idx) => {
                    const px = ((s.x - xMin) / Math.max(1e-4, xMax - xMin)) * 100
                    const py = (1 - (s.y - yMin) / Math.max(1e-4, yMax - yMin)) * 100
                    const active = s.animFilePath === nearestSample?.sample.animFilePath
                    return (
                      <div
                        key={idx}
                        title={`${s.animName ?? 'Missing'} (${s.x}, ${s.y})`}
                        style={{ left: `${Math.max(4, Math.min(96, px))}%`, top: `${Math.max(6, Math.min(94, py))}%` }}
                        className={`absolute -translate-x-1/2 -translate-y-1/2 size-2.5 rounded-full border ${
                          active ? 'bg-amber-400 border-white scale-125' : s.loadable ? 'bg-sky-400/70 border-sky-200/70' : 'bg-rose-500/50 border-rose-300'
                        }`}
                      />
                    )
                  })}
                  <div
                    style={{
                      left: `${((bx - xMin) / Math.max(1e-4, xMax - xMin)) * 100}%`,
                      top: `${(1 - (by - yMin) / Math.max(1e-4, yMax - yMin)) * 100}%`,
                    }}
                    className="pointer-events-none absolute -translate-x-1/2 -translate-y-1/2 size-4 rounded-full border-2 border-emerald-400 bg-emerald-400/20"
                  />
                </div>
              ) : (
                <input
                  type="range"
                  min={xMin}
                  max={xMax > xMin ? xMax : xMin + 1}
                  step={(xMax - xMin) / 100 || 1}
                  value={bx}
                  onChange={(e) => setBx(Number(e.target.value))}
                  className="w-full accent-sky-400"
                />
              )}
            </div>

            {nearestSample && (
              <div className="rounded bg-white/[.04] px-2 py-1 text-[11px] text-neutral-300">
                {t('คลิปที่ทำงาน:', 'Active sample:')} <span className="text-sky-200 font-medium">{nearestSample.sample.animName}</span>
                {nearestSample.sample.isAdditive && <span className="ml-1.5 rounded bg-amber-500/20 px-1 text-[10px] text-amber-200">Additive</span>}
              </div>
            )}

            <div className="space-y-1 max-h-36 overflow-y-auto pr-1">
              {(resolved.blendSamples ?? []).map((s, i) => (
                <button
                  key={i}
                  type="button"
                  disabled={!s.loadable}
                  onClick={() => {
                    setBx(s.x)
                    if (hasY) setBy(s.y)
                    if (s.animFilePath) onPlaySequence(s.animFilePath, s.rateScale)
                  }}
                  className={`w-full flex items-center justify-between gap-2 rounded border px-2 py-1 text-left text-[11px] ${
                    s.animFilePath === currentClipPath
                      ? 'border-sky-400/50 bg-sky-500/15 text-white'
                      : 'border-white/[.06] bg-white/[.02] text-neutral-300 hover:bg-white/[.06]'
                  } disabled:opacity-40`}
                >
                  <span className="truncate">{s.animName ?? '(Missing Anim)'}</span>
                  <span className="shrink-0 font-mono text-[10px] text-neutral-400">
                    ({s.x.toFixed(0)}{hasY ? `, ${s.y.toFixed(0)}` : ''})
                  </span>
                </button>
              ))}
            </div>
          </div>
        </div>
      )}
    </div>
  )
}

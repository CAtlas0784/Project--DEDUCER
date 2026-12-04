import { useState, type ReactNode } from 'react'
import { RotateCcw } from 'lucide-react'
import { useLang } from '@/lib/lang'
import { cn } from '@/lib/util'
import { Button } from '@/ui'

type Props = {
  label: string; title?: string; value: number; min: number; max: number; step: number; neutral: number; digits?: number
  /** The slider moves in powers of ten, so half and double are equally far from the middle. */
  log?: boolean
  /** The box accepts values beyond the slider. */
  limit?: [number, number]
  onChange: (value: number) => void; onDone: () => void
}

/** Slider, exact number and a reset button for one value. */
export function Slider({ label, title, value, min, max, step, neutral, digits = 1, log, limit = [min, max], onChange, onDone }: Props) {
  const { t } = useLang()
  const [draft, setDraft] = useState<string | null>(null)
  const to = log ? Math.log10 : (v: number) => v, from = log ? (v: number) => 10 ** v : (v: number) => v
  const changed = Math.abs(value - neutral) > 1e-3
  const clamp = (v: number) => Math.min(limit[1], Math.max(limit[0], v))
  const finish = () => {
    const v = draft?.trim() ? Number(draft) : NaN
    setDraft(null)
    if (Number.isFinite(v) && draft !== value.toFixed(digits)) onChange(clamp(v))
    onDone()
  }
  const back = () => { onChange(neutral); onDone() }
  return (
    <div className="flex h-6 items-center gap-1.5" title={title}>
      <span className={cn('min-w-0 flex-1 truncate', changed ? 'text-emerald-300' : 'text-neutral-400')}>{label}</span>
      <input type="range" className="w-26 shrink-0" aria-label={label} min={to(min)} max={to(max)} step={log ? 0.005 : step}
        value={to(Math.min(max, Math.max(min, value)))} onDoubleClick={back}
        onChange={(e) => onChange(+from(+e.target.value).toFixed(3))} onPointerUp={onDone} onKeyUp={onDone} onBlur={onDone} />
      <input type="text" inputMode="decimal" aria-label={`${label} =`} value={draft ?? value.toFixed(digits)}
        className="w-13 shrink-0 rounded bg-white/[.06] px-1 text-right font-mono text-[11px] text-white outline-none focus:ring-1 focus:ring-white/30"
        onFocus={(e) => { setDraft(value.toFixed(digits)); e.target.select() }} onChange={(e) => setDraft(e.target.value)} onBlur={finish}
        onKeyDown={(e) => {
          if (e.key === 'Enter') e.currentTarget.blur()
          else if (e.key === 'ArrowUp' || e.key === 'ArrowDown') {
            e.preventDefault()
            const next = clamp(value + (e.key === 'ArrowUp' ? 1 : -1) * step * (e.shiftKey ? 10 : 1))
            setDraft(next.toFixed(digits))
            onChange(next)
          }
        }} />
      <Button variant="ghost" className="!size-5" title={t('คืนค่านี้', 'Reset this value')} disabled={!changed} icon={<RotateCcw />} onClick={back} />
    </div>
  )
}

export const percent = { min: 10, max: 1000, step: 1, neutral: 100, log: true, limit: [0.1, 10000] as [number, number] }

export function Section({ title, onReset, open = true, children }: { title: string; onReset?: () => void; open?: boolean; children: ReactNode }) {
  const { t } = useLang()
  return (
    <details open={open} className="mb-1.5">
      <summary className="cursor-pointer py-1 font-semibold text-neutral-300">
        {title}
        {onReset && <button type="button" className="float-right font-normal text-neutral-500 hover:text-white" onClick={(e) => { e.preventDefault(); onReset() }}>{t('คืนค่า', 'Reset')}</button>}
      </summary>
      {children}
    </details>
  )
}

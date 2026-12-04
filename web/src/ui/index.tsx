import { Component, useEffect, useRef, useState, type ButtonHTMLAttributes, type InputHTMLAttributes, type ReactNode, type SelectHTMLAttributes } from 'react'
import { useVirtualizer } from '@tanstack/react-virtual'
import { Loader2, Search, X } from 'lucide-react'
import { cn, errorText, num } from '@/lib/util'
import type { Paged } from '@/lib/hooks'
import type { Patch } from '@/lib/api'

const buttonStyles = {
  primary: 'bg-white text-neutral-950 hover:bg-neutral-200 font-semibold',
  normal: 'bg-white/[.06] text-neutral-200 hover:bg-white/[.12]',
  ghost: 'text-neutral-400 hover:bg-white/[.07] hover:text-white',
  danger: 'bg-rose-500/15 text-rose-300 hover:bg-rose-500/25',
}

export function Button({ variant = 'normal', active, icon, loading, className, children, ...props }: ButtonHTMLAttributes<HTMLButtonElement> & {
  variant?: keyof typeof buttonStyles; active?: boolean; icon?: ReactNode; loading?: boolean
}) {
  return (
    <button type="button" aria-pressed={active} aria-label={children ? undefined : props.title} {...props} disabled={props.disabled || loading}
      className={cn('inline-flex h-7 shrink-0 items-center justify-center gap-1.5 rounded-lg whitespace-nowrap transition-colors outline-none focus-visible:ring-1 focus-visible:ring-white/50 disabled:opacity-35 [&_svg]:size-3.5',
        children ? 'px-2.5' : 'w-7', active ? 'bg-white text-neutral-950' : buttonStyles[variant], className)}>
      {loading ? <Loader2 className="animate-spin" /> : icon}{children}
    </button>
  )
}

const inputClass = 'min-w-0 rounded-lg bg-white/[.05] text-white placeholder-neutral-500 outline-none focus:bg-white/[.08] focus:ring-1 focus:ring-white/20'

export const Input = ({ className, ...props }: InputHTMLAttributes<HTMLInputElement>) => <input {...props} className={cn(inputClass, 'h-8 w-full px-2.5', className)} />

export const Select = ({ className, ...props }: SelectHTMLAttributes<HTMLSelectElement>) => <select {...props} className={cn(inputClass, 'h-7 px-1.5', className)} />

export function SearchBox({ value, onChange, placeholder }: { value: string; onChange: (value: string) => void; placeholder: string }) {
  return (
    <div className="relative w-full min-w-0">
      <Search className="absolute top-2 left-2.5 size-4 text-neutral-500" />
      <Input value={value} aria-label={placeholder} placeholder={placeholder} onChange={(e) => onChange(e.target.value)} className="pr-7 !pl-8" />
      {value && <button type="button" aria-label="clear" className="absolute top-2 right-2 text-neutral-500 hover:text-white" onClick={() => onChange('')}><X className="size-4" /></button>}
    </div>
  )
}

export const Check = ({ label, checked, onChange }: { label: ReactNode; checked: boolean; onChange: (value: boolean) => void }) => (
  <label className="flex cursor-pointer items-center gap-2 text-neutral-300"><input type="checkbox" checked={checked} onChange={(e) => onChange(e.target.checked)} />{label}</label>
)

export function Tabs<T extends string>({ value, onChange, items }: { value: T; onChange: (value: T) => void; items: [T, string][] }) {
  return (
    <div role="tablist" className="flex shrink-0 gap-0.5 rounded-lg bg-well p-0.5">
      {items.map(([id, label]) => (
        <button key={id} type="button" role="tab" aria-selected={id === value} onClick={() => onChange(id)}
          className={cn('flex-1 rounded-md px-2 py-1 whitespace-nowrap', id === value ? 'bg-white/[.12] text-white' : 'text-neutral-400 hover:text-white')}>{label}</button>
      ))}
    </div>
  )
}

const tones = {
  plain: 'bg-white/[.07] text-neutral-400', green: 'bg-emerald-500/15 text-emerald-300', amber: 'bg-amber-500/15 text-amber-300',
  red: 'bg-rose-500/15 text-rose-300', blue: 'bg-sky-500/15 text-sky-300',
}
export const Badge = ({ children, tone = 'plain', title }: { children: ReactNode; tone?: keyof typeof tones; title?: string }) => (
  <span title={title} className={cn('shrink-0 rounded px-1.5 py-px font-mono text-[10px]', tones[tone])}>{children}</span>
)

export const PatchBadges = ({ patches }: { patches: Patch[] }) => (
  <span className="flex shrink-0 gap-1">{patches.map((p) => (
    <Badge key={`${p.patch}-${p.package}`} tone={p.patch ? 'blue' : 'plain'} title={p.package}>{p.patch ? p.version : 'base'}</Badge>
  ))}</span>
)

export const Note = ({ children, error }: { children: ReactNode; error?: boolean }) => (
  <div className={cn('flex h-full min-h-16 w-full items-center justify-center p-4 text-center break-words', error ? 'text-rose-300' : 'text-neutral-500')}>{children}</div>
)

export const Spinner = () => <Note><Loader2 className="size-5 animate-spin" /></Note>

/** Give it a key, so that moving to another page clears the error. */
export class ErrorBoundary extends Component<{ children: ReactNode }, { error?: unknown }> {
  state: { error?: unknown } = {}
  static getDerivedStateFromError(error: unknown) { return { error } }
  render() { return this.state.error ? <Note error>{errorText(this.state.error)}</Note> : this.props.children }
}

export const Panel = ({ className, children }: { className?: string; children: ReactNode }) => (
  <section className={cn('flex min-h-0 min-w-0 flex-col gap-2 rounded-xl bg-card p-2.5', className)}>{children}</section>
)

export function VirtualList({ count, rowHeight = 30, render, onVisible, scrollTo }: {
  count: number; rowHeight?: number; render: (index: number) => ReactNode; onVisible?: (index: number) => void; scrollTo?: number
}) {
  const parent = useRef<HTMLDivElement>(null)
  const virtual = useVirtualizer({ count, getScrollElement: () => parent.current, estimateSize: () => rowHeight, overscan: 12 })
  const items = virtual.getVirtualItems()
  const first = items[0]?.index, last = items.at(-1)?.index
  useEffect(() => {
    if (first === undefined || last === undefined) return
    onVisible?.(first)
    onVisible?.(last)
  })
  useEffect(() => { if (scrollTo !== undefined && scrollTo >= 0) virtual.scrollToIndex(scrollTo, { align: 'auto' }) }, [scrollTo])
  return (
    <div ref={parent} className="min-h-0 flex-1 overflow-auto">
      <div className="relative w-full" style={{ height: virtual.getTotalSize() }}>
        {items.map((item) => (
          <div key={item.key} className="absolute inset-x-0" style={{ height: rowHeight, transform: `translateY(${item.start}px)` }}>{render(item.index)}</div>
        ))}
      </div>
    </div>
  )
}

export function PagedList<T>({ data, render, rowHeight, empty }: { data: Paged<T>; render: (item: T) => ReactNode; rowHeight?: number; empty: string }) {
  if (data.error) return <Note error>{data.error}</Note>
  if (data.loading) return <Spinner />
  if (!data.total) return <Note>{empty}</Note>
  return <VirtualList count={data.total} rowHeight={rowHeight} onVisible={data.need} render={(i) => {
    const item = data.row(i)
    return item ? render(item) : <div className="px-2 py-1.5 text-neutral-700">…</div>
  }} />
}

export const ListRow = ({ active, className, ...props }: ButtonHTMLAttributes<HTMLButtonElement> & { active?: boolean }) => (
  <button type="button" {...props} className={cn('flex h-full w-full items-center gap-2 rounded-lg px-2 text-left outline-none focus-visible:ring-1 focus-visible:ring-white/40', active ? 'bg-white/[.12] text-white' : 'text-neutral-300 hover:bg-white/[.05]', className)} />
)

export type Column<T> = { key: string; label: string; width: number; title?: string; render: (item: T) => ReactNode }

export function Grid<T>({ columns, data, onSelect, selected, isSelected }: { columns: Column<T>[]; data: Paged<T>; onSelect?: (index: number) => void; selected?: number; isSelected?: (item: T) => boolean }) {
  const parent = useRef<HTMLDivElement>(null)
  const rows = useVirtualizer({ count: data.total, getScrollElement: () => parent.current, estimateSize: () => 28, overscan: 10 })
  const cols = useVirtualizer({ count: columns.length, horizontal: true, getScrollElement: () => parent.current, estimateSize: (i) => columns[i].width, overscan: 2 })
  useEffect(() => { cols.measure() }, [columns])
  const visible = rows.getVirtualItems(), visibleCols = cols.getVirtualItems()
  const first = visible[0]?.index, last = visible.at(-1)?.index
  useEffect(() => {
    if (first !== undefined) data.need(first)
    if (last !== undefined) data.need(last)
  })
  if (data.error) return <Note error>{data.error}</Note>
  return (
    <div ref={parent} role="grid" aria-rowcount={data.total} className="min-h-0 flex-1 overflow-auto rounded-lg bg-well">
      <div className="relative" style={{ width: cols.getTotalSize(), minWidth: '100%', height: rows.getTotalSize() + 30 }}>
        <div className="sticky top-0 z-10 h-[30px] bg-[#1f1f23]">
          {visibleCols.filter((c) => columns[c.index]).map((c) => (
            <div key={c.key} role="columnheader" title={columns[c.index].title} className="absolute truncate px-2 py-1.5 font-semibold text-neutral-400" style={{ left: c.start, width: c.size }}>{columns[c.index].label}</div>
          ))}
        </div>
        {visible.map((r) => {
          const item = data.row(r.index)
          return (
            <div key={r.key} role="row" onClick={() => onSelect?.(r.index)} style={{ transform: `translateY(${r.start}px)` }}
              className={cn('absolute inset-x-0 h-7 hover:bg-white/[.04]', (selected === r.index || (item && isSelected?.(item))) && 'bg-white/[.1]', onSelect && 'cursor-pointer')}>
              {item ? visibleCols.filter((c) => columns[c.index]).map((c) => (
                <div key={c.key} role="gridcell" className="absolute truncate px-2 py-1.5 text-neutral-200" style={{ left: c.start, width: c.size }}>{columns[c.index].render(item)}</div>
              )) : <span className="p-2 text-neutral-700">…</span>}
            </div>
          )
        })}
      </div>
    </div>
  )
}

export const Count = ({ value }: { value: number }) => <span className="shrink-0 font-mono text-[11px] text-neutral-500">{num(value)}</span>

export function Page({ title, actions, children }: { title: string; actions?: ReactNode; children: ReactNode }) {
  return (
    <div className="flex h-full min-h-0 flex-col gap-2.5 p-3">
      <header className="flex min-h-8 items-center gap-2"><h1 className="mr-auto text-sm font-semibold">{title}</h1>{actions}</header>
      <div className="flex min-h-0 flex-1 gap-2.5">{children}</div>
    </div>
  )
}

type ToastAction = { label: string; run: () => void }
type ToastItem = { id: number; text: string; error: boolean; action?: ToastAction }
let pushToast: (item: ToastItem) => void = () => {}
let toastId = 0
export const toast = (text: string, error = false, action?: ToastAction) => pushToast({ id: ++toastId, text, error, action })

export function Toasts() {
  const [items, set] = useState<ToastItem[]>([])
  useEffect(() => {
    pushToast = (item) => {
      set((list) => [...list, item])
      // A message with a button stays longer, so there is time to press it.
      setTimeout(() => set((list) => list.filter((x) => x.id !== item.id)), item.action ? 9000 : 4500)
    }
  }, [])
  return (
    <div role="status" className="pointer-events-none fixed right-4 bottom-4 z-50 flex max-w-md flex-col gap-2">
      {items.map((item) => (
        <div key={item.id} className={cn('flex items-center gap-3 rounded-xl px-3 py-2 break-words shadow-lg', item.error ? 'bg-rose-950 text-rose-200' : 'bg-neutral-700 text-white')}>
          <span className="min-w-0 flex-1">{item.text}</span>
          {item.action && <button type="button" className="pointer-events-auto shrink-0 rounded-lg bg-white px-2 py-1 text-xs font-semibold text-neutral-950 hover:bg-neutral-200" onClick={item.action.run}>{item.action.label}</button>}
        </div>
      ))}
    </div>
  )
}

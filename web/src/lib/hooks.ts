import { useCallback, useEffect, useRef, useState } from 'react'
import { errorText, isAbort } from './util'

export function useDebounced<T>(value: T, delay = 250) {
  const [result, set] = useState(value)
  useEffect(() => {
    const timer = setTimeout(() => set(value), delay)
    return () => clearTimeout(timer)
  }, [value, delay])
  return result
}

export function useLoad<T>(load: ((signal: AbortSignal) => Promise<T>) | null, deps: unknown[]) {
  const [state, set] = useState<{ data?: T; error?: string; loading: boolean }>({ loading: !!load })
  const [version, bump] = useState(0)
  const prevDepsRef = useRef<unknown[] | null>(null)
  const retries = useRef(0)
  useEffect(() => {
    const depsChanged = !prevDepsRef.current ||
      prevDepsRef.current.length !== deps.length ||
      deps.some((d, i) => !Object.is(d, prevDepsRef.current![i]))
    prevDepsRef.current = deps
    if (!load) { set({ loading: false }); return }
    const abort = new AbortController()
    let retry: ReturnType<typeof setTimeout> | undefined
    set((prev) => depsChanged ? { loading: true } : { data: prev.data, error: prev.error, loading: true })
    load(abort.signal).then(
      (data) => { if (!abort.signal.aborted) { retries.current = 0; set({ data, loading: false }) } },
      (error) => {
        if (abort.signal.aborted) return
        // 503 = the backend is still starting (pipeline not ready). A page opened that early used to stay empty for good.
        if ((error as { status?: number })?.status === 503 && retries.current++ < 120) {
          retry = setTimeout(() => bump((n) => n + 1), 1500)
          return
        }
        set((prev) => ({ data: depsChanged ? undefined : prev.data, error: errorText(error), loading: false }))
      },
    )
    return () => { abort.abort(); clearTimeout(retry) }
  }, [...deps, version])
  return { ...state, reload: useCallback(() => bump((n) => n + 1), []) }
}

export type Paged<T> = { total: number; loading: boolean; error: string; row: (i: number) => T | undefined; need: (i: number) => void }

export const listPaged = <T,>(list: T[]): Paged<T> => ({ total: list.length, loading: false, error: '', row: (i) => list[i], need: () => {} })

/** Rows fetched page by page as they scroll into view. */
export function usePaged<T>(load: (offset: number, limit: number, signal: AbortSignal) => Promise<{ total: number; items: T[] }>, deps: unknown[], size = 200, keepPrevious = false): Paged<T> {
  const [, render] = useState(0)
  const fresh = () => ({ total: 0, rows: new Map<number, T>(), asked: new Set<number>(), abort: new AbortController(), loading: true, error: '' })
  const state = useRef(fresh())

  const fetchPage = (page: number) => {
    const s = state.current
    if (s.asked.has(page)) return
    s.asked.add(page)
    load(page * size, size, s.abort.signal).then(
      ({ total, items }) => {
        if (page === 0 && keepPrevious && s === state.current) {
          s.rows = new Map()
          s.asked = new Set([0])
        }
        s.total = total
        items.forEach((item, i) => s.rows.set(page * size + i, item))
      },
      (error) => { if (!isAbort(error)) s.error = errorText(error) },
    ).then(() => {
      s.loading = false
      if (s === state.current) render((n) => n + 1)
    })
  }
  useEffect(() => {
    const prev = state.current
    prev.abort.abort()
    if (keepPrevious && (!prev.loading || prev.rows.size > 0)) {
      state.current = { total: prev.total, rows: prev.rows, asked: new Set<number>(), abort: new AbortController(), loading: false, error: '' }
    } else {
      state.current = fresh()
      render((n) => n + 1)
    }
    const { abort } = state.current
    fetchPage(0)
    return () => abort.abort()
  }, deps)

  const s = state.current
  return { total: s.total, loading: s.loading, error: s.error, row: (i) => s.rows.get(i), need: (i) => fetchPage(Math.floor(i / size)) }
}

/** Page parameters live in the hash: #/models?path=... */
export function useRoute() {
  const [hash, set] = useState(location.hash)
  useEffect(() => {
    const listen = () => set(location.hash)
    addEventListener('hashchange', listen)
    return () => removeEventListener('hashchange', listen)
  }, [])
  const [page, query] = hash.replace(/^#\/?/, '').split('?')
  return { page: page || 'home', params: new URLSearchParams(query) }
}

export function go(page: string, params: Record<string, string> = {}) {
  const query = new URLSearchParams(params).toString()
  location.hash = `#/${page}${query ? `?${query}` : ''}`
}

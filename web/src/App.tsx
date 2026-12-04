import { lazy, Suspense, type ComponentType } from 'react'
import { AudioLines, Box, CircleDot, Clapperboard, Files, Film, GitCompare, Lock, Network, Settings, Table } from 'lucide-react'
import { get, type Status } from './lib/api'
import { go, useLoad, useRoute } from './lib/hooks'
import { useLang } from './lib/lang'
import { cn, num } from './lib/util'
import { ErrorBoundary, Spinner } from './ui'
import { Setup } from './pages/Setup'

export type PageProps = { params: URLSearchParams }
type Entry = { id: string; th: string; en: string; icon: ComponentType<{ className?: string }>; page: ComponentType<PageProps> }

const pages: { th: string; en: string; items: Entry[] }[] = [
  {
    th: 'ข้อมูล', en: 'Data', items: [
      { id: 'files', th: 'ไฟล์', en: 'Files', icon: Files, page: lazy(() => import('./pages/Files')) },
      { id: 'locked', th: 'ไฟล์ที่ล็อก', en: 'Locked packs', icon: Lock, page: lazy(() => import('./pages/Locked')) },
      { id: 'tables', th: 'ตารางและข้อความ', en: 'Tables & text', icon: Table, page: lazy(() => import('./pages/Tables')) },
      { id: 'patches', th: 'เทียบแพตช์', en: 'Patch diff', icon: GitCompare, page: lazy(() => import('./pages/Patches')) },
      { id: 'protocol', th: 'โปรโตคอล', en: 'Protocol', icon: Network, page: lazy(() => import('./pages/Protocol')) },
    ],
  },
  {
    th: 'ภาพ', en: 'Visual', items: [
      { id: 'models', th: 'โมเดล', en: 'Models', icon: Box, page: lazy(() => import('./pages/Models')) },
      { id: 'timeline', th: 'ไทม์ไลน์', en: 'Timeline', icon: Clapperboard, page: lazy(() => import('./pages/Timeline')) },
      { id: 'videos', th: 'วิดีโอ', en: 'Videos', icon: Film, page: lazy(() => import('./pages/Videos')) },
      { id: 'audio', th: 'เสียง', en: 'Sound', icon: AudioLines, page: lazy(() => import('./pages/Audio')) },
    ],
  },
  { th: 'แอป', en: 'App', items: [{ id: 'settings', th: 'ตั้งค่า', en: 'Settings', icon: Settings, page: lazy(() => import('./pages/Settings')) }] },
]
const all = pages.flatMap((s) => s.items)

export function App() {
  const { page, params } = useRoute()
  const { language, t } = useLang()
  const status = useLoad((signal) => get<Status>('status', {}, signal), [])
  const current = all.find((p) => p.id === page) ?? all[0]
  const ok = status.data?.ready && !status.data.error
  const problem = status.error ?? status.data?.error
  // Nothing set up yet is not a fault: show the setup screen, not an error.
  const setup = !!status.data?.setup
  return (
    <div className="flex h-full">
      <nav className="flex w-44 shrink-0 flex-col border-r border-white/[.04] bg-chrome select-none">
        <div className="flex items-center gap-2 px-4 pt-4 pb-2 font-semibold tracking-wide"><img src="icon.svg" alt="" className="size-5" />DEDUCER</div>
        <div className="flex flex-1 flex-col gap-3 overflow-y-auto p-2">
          {pages.map((section) => (
            <div key={section.en} className="flex flex-col gap-0.5">
              <span className="px-2.5 pb-0.5 text-[10px] font-semibold text-neutral-500">{section[language]}</span>
              {section.items.map(({ id, icon: Icon, ...labels }) => (
                <button key={id} type="button" aria-current={id === current.id ? 'page' : undefined} onClick={() => go(id)}
                  className={cn('flex h-8 items-center gap-2.5 rounded-xl px-2.5 text-left font-medium', id === current.id ? 'bg-white text-neutral-950' : 'text-neutral-400 hover:bg-white/[.05] hover:text-white')}>
                  <Icon className="size-4 shrink-0" />{labels[language]}
                </button>
              ))}
            </div>
          ))}
        </div>
        <button type="button" onClick={status.reload} title={problem ?? status.data?.gameDir} className="flex items-center gap-2 border-t border-white/[.04] px-4 py-3 text-left text-[11px] text-neutral-400">
          <CircleDot className={cn('size-2.5 shrink-0', setup ? 'text-amber-400' : problem ? 'text-rose-400' : ok ? 'text-emerald-400' : 'animate-pulse text-amber-400')} />
          <span className="truncate">{setup ? t('รอตั้งค่า', 'Needs setup') : problem ? t('มีปัญหา', 'Problem') : ok ? `${status.data!.version} · ${num(status.data!.counts.files)} ${t('ไฟล์', 'files')}` : t('กำลังโหลด', 'Loading')}</span>
        </button>
      </nav>
      <main className="min-w-0 flex-1 bg-canvas">
        {setup ? <Setup reason={problem ?? ''} done={() => location.reload()} /> : <>
          {problem && <div className="bg-rose-950/60 px-3 py-2 break-words text-rose-200">{problem}</div>}
          <ErrorBoundary key={current.id}><Suspense fallback={<Spinner />}><current.page params={params} /></Suspense></ErrorBoundary>
        </>}
      </main>
    </div>
  )
}

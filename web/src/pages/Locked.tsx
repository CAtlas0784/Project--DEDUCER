import { useMemo, useState } from 'react'
import { get, type Locked as LockedData, type LockedPack } from '@/lib/api'
import { listPaged, useDebounced, useLoad } from '@/lib/hooks'
import { useLang } from '@/lib/lang'
import { bytes, num } from '@/lib/util'
import { Badge, Grid, ListRow, Note, Page, Panel, SearchBox, Spinner, Tabs, VirtualList, type Column } from '@/ui'

export default function Locked() {
  const { t } = useLang()
  const [text, setText] = useState('')
  const [tab, setTab] = useState<'packs' | 'names'>('packs')
  const q = useDebounced(text)
  const { data, error, loading } = useLoad((signal) => get<LockedData>('locked', { q }, signal), [q])
  const columns = useMemo<Column<LockedPack>[]>(() => [
    { key: 'name', label: t('ชื่อ', 'Name'), width: 380, render: (p) => p.name },
    { key: 'category', label: t('หมวด', 'Category'), width: 130, render: (p) => <Badge>{p.category}</Badge> },
    { key: 'size', label: t('ขนาด', 'Size'), width: 90, render: (p) => bytes(p.bytes) },
    { key: 'packages', label: t('จำนวนไฟล์', 'Packages'), width: 110, render: (p) => (p.packages ? num(p.packages) : '–') },
    { key: 'package', label: t('แพ็กเกจ', 'Package'), width: 240, render: (p) => p.package },
  ], [t])
  const total = data?.packs.reduce((sum, p) => sum + p.bytes, 0) ?? 0
  const names = data?.knownNames
  return (
    <Page title={t('ไฟล์ที่ล็อก', 'Locked packs')} actions={data && <span className="text-neutral-400">{num(data.packs.length)} {t('แพ็ก', 'packs')} · {bytes(total)}</span>}>
      <Panel className="flex-1">
        <p className="text-neutral-400">{t('แพ็กเหล่านี้มีคีย์ของตัวเอง แอปจึงเปิดไม่ได้', 'Each of these packs has its own key, so this app cannot open them')}</p>
        <div className="flex gap-2">
          <SearchBox value={text} onChange={setText} placeholder={t('ค้นหา', 'Search')} />
          {names && <Tabs value={tab} onChange={setTab} items={[['packs', t('แพ็ก', 'Packs')], ['names', `${t('ชื่อที่รู้', 'Known names')} ${num(names.total)}`]]} />}
        </div>
        {error ? <Note error>{error}</Note> : loading || !data ? <Spinner />
          : tab === 'names' && names ? <VirtualList count={names.items.length} render={(i) => <ListRow title={names.items[i].name}><Badge>{names.items[i].pack}</Badge><span className="truncate">{names.items[i].name}</span></ListRow>} />
            : data.packs.length ? <Grid columns={columns} data={listPaged(data.packs)} /> : <Note>{t('ไม่พบ', 'Nothing found')}</Note>}
      </Panel>
    </Page>
  )
}

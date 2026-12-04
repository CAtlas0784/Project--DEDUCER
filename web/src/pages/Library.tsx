import { useMemo, useState } from 'react'
import { CheckCircle2, ExternalLink, FolderOpen, RotateCcw, ShieldAlert } from 'lucide-react'
import { get, send, type ExtractedAssetRecord, type ExtractedLibraryResponse, type FailedExtractionItem, type Page as Paging } from '@/lib/api'
import { go, listPaged, useDebounced, useLoad, usePaged } from '@/lib/hooks'
import { useLang } from '@/lib/lang'
import { baseName, bytes, errorText, num } from '@/lib/util'
import { Badge, Button, Count, Grid, Note, Page, Panel, SearchBox, Select, Spinner, Tabs, toast, type Column } from '@/ui'

export default function Library() {
  const { t } = useLang()
  const [tab, setTab] = useState<'extracted' | 'failed'>('extracted')
  const [text, setText] = useState('')
  const [category, setCategory] = useState('')
  const [status, setStatus] = useState('')
  const [selected, setSelected] = useState<ExtractedAssetRecord | null>(null)
  const q = useDebounced(text)

  const extracted = usePaged<ExtractedAssetRecord>(
    (offset, limit, signal) => get<ExtractedLibraryResponse>('library/extracted', { q, category, status, offset, limit }, signal),
    [q, category, status],
  )
  const meta = useLoad((signal) => get<ExtractedLibraryResponse>('library/extracted', { limit: 1 }, signal), [q, category, status])
  const failed = useLoad((signal) => get<Paging<FailedExtractionItem>>('library/failed', { limit: 500 }, signal), [tab])

  const columns = useMemo<Column<ExtractedAssetRecord>[]>(() => [
    { key: 'name', label: t('ไฟล์', 'File'), width: 240, render: (e) => <span title={e.outputPath}>{baseName(e.outputPath)}</span> },
    { key: 'category', label: t('หมวด', 'Category'), width: 95, render: (e) => <Badge>{e.category}</Badge> },
    { key: 'format', label: t('รูปแบบ', 'Format'), width: 75, render: (e) => <Badge tone="blue">{e.format}</Badge> },
    {
      key: 'status', label: t('การตรวจสอบ', 'Verification'), width: 170, render: (e) => (
        <Badge tone={e.status === 'EXTRACTED_VERIFIED' ? 'green' : 'amber'}>
          {e.status === 'EXTRACTED_VERIFIED' ? t('ตรวจผ่านแล้ว', 'Verified') : t('ยังไม่มียืนยันรูปแบบ', 'Unverified')}
        </Badge>
      ),
    },
    { key: 'size', label: t('ขนาด', 'Size'), width: 85, render: (e) => bytes(e.sizeBytes) },
    { key: 'path', label: t('เส้นทางปลายทาง', 'Output path'), width: 380, render: (e) => <span className="text-neutral-500">{e.outputPath}</span> },
  ], [t])

  const failedColumns = useMemo<Column<FailedExtractionItem>[]>(() => [
    { key: 'source', label: t('ไฟล์ต้นทาง', 'Source path'), width: 360, render: (f) => f.sourcePath },
    { key: 'format', label: t('รูปแบบ', 'Format'), width: 80, render: (f) => <Badge>{f.format}</Badge> },
    { key: 'attempts', label: t('ครั้งที่ลอง', 'Attempts'), width: 80, render: (f) => num(f.attempts) },
    { key: 'error', label: t('สาเหตุ', 'Error'), width: 360, render: (f) => <span className="text-rose-300">{f.error}</span> },
  ], [t])

  const reveal = (path?: string) => {
    send('POST', 'reveal', { path }).catch((e) => toast(errorText(e), true))
  }

  const retryFailed = async () => {
    try {
      await send('POST', 'pipeline/retry')
      toast(t('เริ่มลองแตกไฟล์รายการที่พลาดใหม่แล้ว', 'Started retrying failed items'))
      go('home')
    } catch (e) { toast(errorText(e), true) }
  }

  const openViewer = (item: ExtractedAssetRecord) => {
    const p = item.sourcePath
    if (item.format === 'json' && p.endsWith('.data')) go('tables', { path: p })
    else if (item.format === 'glb') go('models', { path: p })
    else if (item.format === 'webm') go('videos', { path: p })
    else go('files', { q: baseName(p) })
  }

  return (
    <Page
      title={t('คลังไฟล์ที่แตกแล้ว', 'Extracted Library')}
      actions={
        <>
          {meta.data && (
            <div className="flex items-center gap-2 text-[11px] text-neutral-400">
              <Badge tone="green"><CheckCircle2 className="mr-1 inline size-3" />{num(meta.data.verifiedCount)} {t('ตรวจผ่าน', 'verified')}</Badge>
              {meta.data.unverifiedCount > 0 && <Badge tone="amber">{num(meta.data.unverifiedCount)} {t('ยังไม่มียืนยันรูปแบบ', 'unverified')}</Badge>}
              {meta.data.failedCount > 0 && <Badge tone="red"><ShieldAlert className="mr-1 inline size-3" />{num(meta.data.failedCount)} {t('พลาด', 'failed')}</Badge>}
            </div>
          )}
          <Tabs value={tab} onChange={setTab} items={[
            ['extracted', `${t('ไฟล์ที่แตกแล้ว', 'Extracted')} (${num(extracted.total)})`],
            ['failed', `${t('ผิดพลาด', 'Failed')} (${num(failed.data?.total ?? 0)})`],
          ]} />
          <Button icon={<FolderOpen />} onClick={() => reveal(meta.data?.outputFolder)}>
            {t('เปิดโฟลเดอร์', 'Open folder')}
          </Button>
        </>
      }
    >
      {tab === 'extracted' ? (
        <>
          <div className="flex min-w-0 flex-1 flex-col gap-2">
            <div className="flex flex-wrap items-center gap-2">
              <SearchBox value={text} onChange={setText} placeholder={t('ค้นหาไฟล์ที่แตกแล้ว (ไม่รวมไฟล์ที่ล็อก)', 'Search extracted files (excludes locked paths)')} />
              <Select className="!h-8" value={category} onChange={(e) => setCategory(e.target.value)} aria-label={t('หมวด', 'Category')}>
                <option value="">{t('ทุกหมวด', 'All categories')}</option>
                {['ArtRes', 'Audio', 'Video', 'Tables', 'Protocol', 'Other'].map((c) => <option key={c} value={c}>{c}</option>)}
              </Select>
              <Select className="!h-8" value={status} onChange={(e) => setStatus(e.target.value)} aria-label={t('สถานะ', 'Status')}>
                <option value="">{t('ทุกสถานะ', 'All verification')}</option>
                <option value="EXTRACTED_VERIFIED">{t('ตรวจผ่านแล้ว (Verified)', 'Verified')}</option>
                <option value="EXTRACTED_UNVERIFIED">{t('ยังไม่มียืนยัน (Unverified)', 'Unverified')}</option>
              </Select>
              <Count value={extracted.total} />
            </div>

            {extracted.loading ? <Spinner /> : !extracted.total && !extracted.error ? (
              <Panel className="flex-1 items-center justify-center">
                <Note>{t('ยังไม่มีไฟล์ที่แตกแล้วในหน้านี้ — กด "แตกไฟล์ที่รองรับทั้งหมด" จากหน้าหลัก หรือส่งออกจากหน้าไฟล์', 'No extracted files yet — run extraction from Home or export files from Files')}</Note>
                <Button variant="primary" onClick={() => go('home')}>{t('ไปหน้าหลัก', 'Go to Home')}</Button>
              </Panel>
            ) : (
              <Grid columns={columns} data={extracted} onSelect={(i) => setSelected(extracted.row(i) ?? null)} isSelected={(r) => r.outputPath === selected?.outputPath} />
            )}
          </div>

          {selected && (
            <Panel className="w-88 shrink-0 !gap-3">
              <div className="font-semibold break-all">{baseName(selected.outputPath)}</div>
              <div className="flex flex-wrap gap-1.5">
                <Badge tone={selected.status === 'EXTRACTED_VERIFIED' ? 'green' : 'amber'}>{selected.status}</Badge>
                <Badge tone="blue">{selected.format}</Badge>
                <Badge>{bytes(selected.sizeBytes)}</Badge>
              </div>
              <div className="text-[11px] text-neutral-300">{selected.verificationReason}</div>
              <div className="flex flex-col gap-1 rounded-lg bg-well p-2 text-[11px]">
                <span className="text-neutral-500">{t('ไฟล์ต้นทางในเกม', 'Source path')}</span>
                <span className="font-mono break-all text-neutral-300">{selected.sourcePath}</span>
                <span className="mt-1 text-neutral-500">{t('ตำแหน่งไฟล์ปลายทาง', 'Output path')}</span>
                <span className="font-mono break-all text-neutral-300">{selected.fullOutputPath}</span>
                <span className="mt-1 text-neutral-500">SHA-256</span>
                <span className="font-mono break-all text-[10px] text-neutral-400">{selected.sha256}</span>
              </div>
              <div className="flex flex-wrap gap-2">
                <Button variant="primary" icon={<FolderOpen />} onClick={() => reveal(selected.fullOutputPath)}>
                  {t('เปิดที่เก็บไฟล์', 'Show in Explorer')}
                </Button>
                <Button icon={<ExternalLink />} onClick={() => openViewer(selected)}>
                  {t('เปิดดูในแอป', 'Open in viewer')}
                </Button>
              </div>
            </Panel>
          )}
        </>
      ) : (
        <Panel className="flex-1">
          <div className="flex items-center justify-between">
            <span className="text-neutral-400">{t('รายการที่แตกไฟล์ไม่สำเร็จ (ส่วนอื่นยังคงทำงานต่อ)', 'Items that failed extraction (other items continued normally)')}</span>
            {(failed.data?.total ?? 0) > 0 && (
              <Button variant="primary" icon={<RotateCcw />} onClick={() => void retryFailed()}>
                {t('ลองใหม่รายการที่พลาด', 'Retry failed')}
              </Button>
            )}
          </div>
          {failed.error ? <Note error>{failed.error}</Note> : !failed.data ? <Spinner />
            : failed.data.items.length === 0 ? <Note>{t('ไม่มีรายการที่ล้มเหลว', 'No failed extractions')}</Note>
              : <Grid columns={failedColumns} data={listPaged(failed.data.items)} />}
        </Panel>
      )}
    </Page>
  )
}

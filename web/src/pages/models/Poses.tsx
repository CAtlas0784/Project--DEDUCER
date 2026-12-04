import { useState } from 'react'
import { Save, Trash2 } from 'lucide-react'
import { asList, get, send, type Page, type PoseData, type PoseInfo } from '@/lib/api'
import { useLoad } from '@/lib/hooks'
import { useLang } from '@/lib/lang'
import { errorText } from '@/lib/util'
import { Button, Input, ListRow, Note, Spinner, toast } from '@/ui'
import type { Studio } from '@/viewer/studio'

export function PosePanel({ studio }: { studio: Studio }) {
  const { t } = useLang()
  const [name, setName] = useState('')
  const model = studio.path
  const list = useLoad((signal) => get<PoseInfo[] | Page<PoseInfo>>('poses', { model }, signal), [model])
  const poses = list.data ? asList(list.data) : []
  const run = async (job: () => Promise<unknown>, done: string) => {
    try { await job(); toast(done) } catch (error) { toast(errorText(error), true) }
  }
  const save = () => run(async () => {
    await send('PUT', 'poses', studio.character!.edits.data(), { model, name: name.trim() })
    list.reload()
  }, t('บันทึกแล้ว', 'Saved'))
  const load = (pose: string) => run(async () => {
    const data = await get<PoseData>('poses', { model, name: pose })
    setName(pose)
    studio.edit((c) => { c.edits.restore(data); c.edits.commit() })
  }, t('โหลดแล้ว', 'Loaded'))
  const remove = (pose: string) => {
    if (!confirm(t(`ลบท่า "${pose}" ถาวรหรือไม่`, `Delete pose "${pose}" for good?`))) return
    void run(async () => { await send('DELETE', 'poses', undefined, { model, name: pose }); list.reload() }, t('ลบแล้ว', 'Deleted'))
  }
  return (
    <>
      <form className="flex gap-1.5" onSubmit={(e) => { e.preventDefault(); if (name.trim()) void save() }}>
        <Input value={name} maxLength={80} aria-label={t('ชื่อท่า', 'Pose name')} placeholder={t('ชื่อท่า', 'Pose name')} onChange={(e) => setName(e.target.value)} />
        <Button type="submit" className="!h-8" variant="primary" disabled={!name.trim()} icon={<Save />}>{t('บันทึก', 'Save')}</Button>
      </form>
      <div className="min-h-0 flex-1 overflow-y-auto">
        {list.loading ? <Spinner /> : list.error ? <Note error>{list.error}</Note> : !poses.length ? <Note>{t('ยังไม่มีท่าที่บันทึก', 'No saved poses')}</Note>
          : poses.map((p) => (
            <div key={p.name} className="flex h-8 items-center">
              <ListRow onClick={() => void load(p.name)}><span className="truncate">{p.name}</span></ListRow>
              <Button variant="ghost" title={t('ลบ', 'Delete')} icon={<Trash2 />} onClick={() => remove(p.name)} />
            </div>
          ))}
      </div>
    </>
  )
}

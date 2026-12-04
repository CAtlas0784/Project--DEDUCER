import { useRef, useState } from 'react'
import { ClipboardCopy, ClipboardPaste, EyeOff, Minus, Plus, RotateCcw } from 'lucide-react'
import { Euler, MathUtils, Quaternion } from 'three'
import { useLang } from '@/lib/lang'
import { Button, Check } from '@/ui'
import { clampScale, minScale, newOffset, type EditKind, type Offset } from '@/viewer/pose'
import type { Studio } from '@/viewer/studio'
import { percent, Section, Slider } from './controls'

const axes = ['x', 'y', 'z'] as const
const every: EditKind[] = ['t', 'r', 's']
const assign = (to: Offset, from: Offset) => {
  to.t.copy(from.t)
  to.r.copy(from.r)
  to.s.copy(from.s)
  to.l.copy(from.l)
  to.len = from.len
  return to
}

export function BoneEditor({ studio }: { studio: Studio }) {
  const { t } = useLang()
  const [split, setSplit] = useState(false)
  const [copied, setCopied] = useState<Offset | null>(null)
  // Angles are kept as typed: reading them back from a quaternion would make the sliders jump near 90 degrees.
  const angles = useRef({ r: new Quaternion(), degrees: [0, 0, 0] })
  const character = studio.character!, i = studio.selected, bone = character.bones[i], both = studio.symmetric
  const commit = () => studio.edit((c) => c.edits.commit())
  const change = (fn: (o: Offset) => void, done = false) => studio.edit((c) => { c.adjust([i], fn, both); if (done) c.edits.commit() })
  const reset = (kinds: EditKind[], indices = [i]) => studio.edit((c) => c.reset(indices, kinds, both))
  const o = (bone && character.edits.offsets.get(bone.name)) || newOffset()
  const only = studio.scaleOnly, pick = (x: Offset) => (only ? x.l : x.s), size = pick(o)
  // The slider shows the mean; moving it keeps the proportions between the axes.
  const mean = Math.cbrt(size.x * size.y * size.z)

  if (Math.abs(angles.current.r.dot(o.r)) < 1 - 1e-9) {
    const e = new Euler().setFromQuaternion(o.r)
    angles.current = { r: o.r.clone(), degrees: [e.x, e.y, e.z].map((v) => +MathUtils.radToDeg(v).toFixed(2)) }
  }
  const { degrees } = angles.current
  const turn = (k: number, v: number) => {
    const next = degrees.map((d, n) => (n === k ? v : d)), [x, y, z] = next.map(MathUtils.degToRad)
    const r = new Quaternion().setFromEuler(new Euler(x, y, z))
    angles.current = { r: r.clone(), degrees: next }
    change((offset) => { offset.r.copy(r) })
  }
  const mark = (k: number) => axes[k].toUpperCase() + (bone.axis === k ? t(' (ตามยาว)', ' (along)') : '')
  const scaleBy = (f: number) => change((x) => { for (const a of axes) pick(x)[a] = clampScale(pick(x)[a] * f) }, true)

  return (
    <>
      <div className="mb-1 flex items-center gap-1">
        <span className="min-w-0 flex-1 truncate font-semibold text-white">{bone ? bone.name : t('คลิกกระดูกบนโมเดลหรือในรายการ', 'Click a bone on the model or in the list')}</span>
        {bone && <Button variant="ghost" title={t('คัดลอกค่า', 'Copy values')} icon={<ClipboardCopy />} onClick={() => setCopied(assign(newOffset(), o))} />}
        {bone && <Button variant="ghost" title={t('วางค่า', 'Paste values')} disabled={!copied} icon={<ClipboardPaste />} onClick={() => change((x) => { assign(x, copied!) }, true)} />}
      </div>
      <Check label={t('ทำทั้งซ้ายและขวาพร้อมกัน', 'Edit left and right together')} checked={both} onChange={(symmetric) => studio.setOption({ symmetric })} />
      {bone && <>
        <Section title={t('ขนาด', 'Size')} onReset={() => reset(['s'])}>
          <div className="mb-1 grid grid-cols-2 gap-1">
            <Button active={!only} title={t('ชิ้นลูกใหญ่ตามด้วย เช่น ขยายมือแล้วนิ้วใหญ่ตาม', 'Children grow too, so a bigger hand gets bigger fingers')} onClick={() => studio.setOption({ scaleOnly: false })}>{t('รวมชิ้นลูก', 'With children')}</Button>
            <Button active={only} title={t('เฉพาะชิ้นนี้ ชิ้นลูกไม่เปลี่ยน', 'This bone only; its children keep their size')} onClick={() => studio.setOption({ scaleOnly: true })}>{t('เฉพาะชิ้นนี้', 'This bone only')}</Button>
          </div>
          <Slider label={t('ขนาด %', 'Size %')} value={mean * 100} {...percent} onChange={(v) => change((x) => { for (const a of axes) pick(x)[a] = v === 100 ? 1 : clampScale((pick(x)[a] * v) / 100 / mean) })} onDone={commit} />
          <Check label={t('ปรับแต่ละแกนแยกกัน', 'Set each axis on its own')} checked={split} onChange={setSplit} />
          {split && axes.map((a, k) => <Slider key={a} label={mark(k)} value={size[a] * 100} {...percent} onChange={(v) => change((x) => { pick(x)[a] = clampScale(v / 100) })} onDone={commit} />)}
          <Slider label={t('หนา %', 'Thickness %')} title={t('อ้วนหรือผอมรอบกระดูกนี้ ความยาวเท่าเดิม', 'Fatter or thinner around this bone; same length')}
            value={Math.sqrt(axes.reduce((p, a, k) => (k === bone.axis ? p : p * o.l[a]), 1)) * 100} {...percent}
            onChange={(v) => change((x) => axes.forEach((a, k) => { if (k !== bone.axis) x.l[a] = clampScale(v / 100) }))} onDone={commit} />
          <Slider label={t('ยาว %', 'Length %')} title={t('ยืดหรือหด แล้วชิ้นลูกเลื่อนตาม', 'Stretch; the children move along')} value={o.len * 100} {...percent} onChange={(v) => change((x) => { x.len = clampScale(v / 100) })} onDone={commit} />
          <div className="mt-1 grid grid-cols-5 gap-1">
            <Button className="w-full" icon={<Minus />} title="−10%" onClick={() => scaleBy(1 / 1.1)} />
            <Button className="w-full" icon={<Plus />} title="+10%" onClick={() => scaleBy(1.1)} />
            <Button className="!px-0" onClick={() => scaleBy(0.5)}>½×</Button>
            <Button className="!px-0" onClick={() => scaleBy(2)}>2×</Button>
            <Button className="w-full" icon={<EyeOff />} title={t('ย่อจนมองไม่เห็น', 'Shrink out of sight')} onClick={() => change((x) => { pick(x).setScalar(minScale) }, true)} />
          </div>
        </Section>
        <Section title={t('หมุน (องศา)', 'Rotation (degrees)')} onReset={() => reset(['r'])} open={false}>
          {axes.map((a, k) => <Slider key={a} label={mark(k)} value={degrees[k]} min={-180} max={180} step={1} neutral={0} onChange={(v) => turn(k, v)} onDone={commit} />)}
        </Section>
        <Section title={t('ย้าย (ซม.)', 'Move (cm)')} onReset={() => reset(['t'])} open={false}>
          {axes.map((a) => <Slider key={a} label={a.toUpperCase()} value={o.t[a] * 100} min={-50} max={50} step={0.1} neutral={0} digits={2} limit={[-10000, 10000]} onChange={(v) => change((x) => { x.t[a] = v / 100 })} onDone={commit} />)}
        </Section>
      </>}
      <Section title={t('รีเซ็ต', 'Reset')}>
        <div className="grid grid-cols-2 gap-1">
          <Button disabled={!bone} icon={<RotateCcw />} onClick={() => reset(every)}>{t('กระดูกนี้', 'This bone')}</Button>
          <Button disabled={!bone} icon={<RotateCcw />} onClick={() => reset(every, character.branch(i))}>{t('รวมชิ้นลูก', 'And children')}</Button>
          <Button icon={<RotateCcw />} onClick={() => studio.edit((c) => c.resetEvery(['s']))}>{t('ทุกขนาด', 'All sizes')}</Button>
          <Button icon={<RotateCcw />} onClick={() => studio.edit((c) => c.resetEvery(['r']))}>{t('ทุกการหมุน', 'All rotations')}</Button>
          <Button icon={<RotateCcw />} onClick={() => studio.edit((c) => c.resetEvery(['t']))}>{t('ทุกการย้าย', 'All moves')}</Button>
          <Button icon={<RotateCcw />} onClick={() => studio.edit((c) => c.resetEvery(every))}>{t('กระดูกทั้งหมด', 'All bones')}</Button>
          <Button className="col-span-2" variant="danger" icon={<RotateCcw />} onClick={() => studio.edit((c) => c.resetAll())}>{t('ทุกอย่าง รวมหน้า', 'Everything and the face')}</Button>
        </div>
      </Section>
      <Section title={t('คัดลอกข้าง', 'Mirror')} open={false}>
        <div className="grid grid-cols-2 gap-1">
          <Button onClick={() => studio.edit((c) => c.mirror('left'))}>{t('ซ้าย → ขวา', 'Left → right')}</Button>
          <Button onClick={() => studio.edit((c) => c.mirror('right'))}>{t('ขวา → ซ้าย', 'Right → left')}</Button>
          <Button className="col-span-2" onClick={() => studio.edit((c) => c.mirror('swap'))}>{t('สลับซ้ายขวา', 'Swap sides')}</Button>
        </div>
      </Section>
    </>
  )
}

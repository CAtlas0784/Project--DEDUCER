import { useMemo } from 'react'
import { RotateCcw } from 'lucide-react'
import { useLang } from '@/lib/lang'
import { Button, Note } from '@/ui'
import { clampScale, isLeft, newOffset, type Offset } from '@/viewer/pose'
import { CROTCH } from '@/viewer/character'
import type { Studio } from '@/viewer/studio'
import { percent, Section, Slider } from './controls'

type Kind = 'size' | 'thick' | 'length'
/** Parts found by the usual Unreal bone names. `size` takes the children along; the others change a limb in place. */
const areas: [string, string, string, RegExp, Kind[]][] = [
  ['head', 'หัว', 'Head', /^head$/i, ['size']],
  ['hair', 'ผม', 'Hair', /^(dyn_)?hair(_root|_main)?$/i, ['size']],
  ['eyes', 'ลูกตา', 'Eyes', /^eye(_?ball)?_[lr]$/i, ['size']],
  ['jaw', 'กราม', 'Jaw', /^jaw(_01)?$/i, ['size']],
  ['neck', 'คอ', 'Neck', /^neck/i, ['thick', 'length']],
  ['chest', 'หน้าอก', 'Chest', /^(chest_1|breast(_01)?)_[lr]$/i, ['size']],
  ['torso', 'ลำตัว', 'Torso', /^spine_\d+$/i, ['thick', 'length']],
  ['hips', 'สะโพก', 'Hips', /^pelvis$/i, ['thick']],
  // Two layouts: skin on 01 (Cynthia, Lisa) or on 02 (Munin, Ashley); size takes 02 along either way.
  ['butt', 'ก้น', 'Butt', /^dyn_body_thigh01_bck_[lr]$/i, ['size']],
  ['upperarm', 'ต้นแขน', 'Upper arms', /^upperarm/i, ['thick', 'length']],
  ['lowerarm', 'ปลายแขน', 'Forearms', /^lowerarm/i, ['thick', 'length']],
  ['hand', 'มือ', 'Hands', /^hand_[lr]$/i, ['size']],
  ['fingers', 'นิ้วมือ', 'Fingers', /^(thumb|index|middle|ring|pinky)_01_[lr]$/i, ['size']],
  ['thigh', 'ต้นขา', 'Thighs', /^thigh/i, ['thick', 'length']],
  ['calf', 'น่อง', 'Calves', /^calf/i, ['thick', 'length']],
  ['foot', 'เท้า', 'Feet', /^foot_[lr]$/i, ['size']],
  ['skirt', 'กระโปรง', 'Skirt', /^skirt_main$/i, ['size']],
]
const axes = ['x', 'y', 'z'] as const
const isRight = (name: string) => /(^|_)(r|right)(_|$)/i.test(name)

const read = (o: Offset, kind: Kind, axis: number) =>
  kind === 'length' ? o.len : kind === 'size' ? Math.cbrt(o.s.x * o.s.y * o.s.z) : Math.sqrt(axes.reduce((p, a, k) => (k === axis ? p : p * o.l[a]), 1))

function write(o: Offset, kind: Kind, axis: number, value: number) {
  if (kind === 'length') o.len = value
  else if (kind === 'size') o.s.setScalar(value)
  else axes.forEach((a, k) => { if (k !== axis) o.l[a] = value })
}

export function ShapePanel({ studio }: { studio: Studio }) {
  const { t, language } = useLang()
  const character = studio.character!, { bones, edits } = character
  const found = useMemo(() => areas.map(([id, th, en, test, kinds]) => {
    // A bone that moves no skin, or whose children move none, would give a slider that does nothing.
    const skinned = character.skinnedBones()
    const indices = bones.flatMap((b, i) => (test.test(b.name) && !/_end$/i.test(b.name) && character.branch(i).some((j) => skinned.has(j)) ? [i] : []))
    return { id, th, en, kinds, indices, left: indices.filter((i) => isLeft(bones[i].name)), right: indices.filter((i) => isRight(bones[i].name)) }
  }).filter((a) => a.indices.length), [bones, character])
  const commit = () => studio.edit((c) => c.edits.commit())
  const words: Record<Kind, string> = { size: t('ขนาด %', 'Size %'), thick: t('หนา %', 'Thickness %'), length: t('ยาว %', 'Length %') }
  const slider = (indices: number[], kind: Kind, side = '') => {
    const first = bones[indices[0]]
    return (
      <Slider key={kind + side} label={words[kind] + side} value={read(edits.offsets.get(first.name) ?? newOffset(), kind, first.axis) * 100} {...percent}
        onChange={(v) => studio.edit((c) => c.adjust(indices, (o, b) => write(o, kind, b.axis, clampScale(v / 100))))} onDone={commit} />
    )
  }
  return (
    <>
      <div className="min-h-0 flex-1 overflow-y-auto pr-1">
        <Section title={t('ทั้งตัว', 'Whole model')}>
          <Slider label={t('ขนาด %', 'Size %')} value={edits.size * 100} {...percent} onChange={(v) => studio.edit((c) => { c.edits.size = clampScale(v / 100) })} onDone={commit} />
        </Section>
        {found.map(({ id, th, en, kinds, indices, left, right }) => (
          <Section key={id} title={language === 'en' ? en : th} onReset={() => studio.edit((c) => c.reset(indices, ['s']))}>
            {kinds.map((k) => slider(indices, k))}
            {left.length > 0 && right.length > 0 && (
              <details className="pl-2">
                <summary className="cursor-pointer text-neutral-500">{t('แยกซ้ายขวา', 'Left and right apart')}</summary>
                {kinds.map((k) => slider(left, k, t(' ซ้าย', ' left')))}
                {kinds.map((k) => slider(right, k, t(' ขวา', ' right')))}
              </details>
            )}
          </Section>
        ))}
        {character.hasCrotch && (
          <Section title={t('เป้า', 'Crotch')} onReset={() => studio.edit((c) => { c.edits.morphs.delete(CROTCH); c.edits.commit() })}>
            <Slider label={t('ขนาด %', 'Size %')} title={t('ไม่มีกระดูกตรงนี้ แอปจึงขยายผิวรอบเป้าด้านหน้าแทน', 'No bone here: the app swells the skin at the front of the crotch instead')}
              value={(1 + (edits.morphs.get(CROTCH) ?? 0)) * 100} {...percent} min={0} max={300} log={false}
              onChange={(v) => studio.edit((c) => { const x = v / 100 - 1; if (Math.abs(x) < 1e-3) c.edits.morphs.delete(CROTCH); else c.edits.morphs.set(CROTCH, x) })} onDone={commit} />
          </Section>
        )}
        {!found.length && <Note>{t('ไม่พบส่วนของร่างกาย ใช้แท็บกระดูกแทน', 'No body parts found; use the Bones tab')}</Note>}
      </div>
      <Button icon={<RotateCcw />} onClick={() => studio.edit((c) => c.resetEvery(['s']))}>{t('คืนขนาดทั้งหมด', 'Reset all sizes')}</Button>
    </>
  )
}

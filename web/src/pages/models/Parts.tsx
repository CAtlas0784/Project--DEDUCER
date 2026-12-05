import { AlertTriangle, Layers, Trash2 } from 'lucide-react'
import type { PartRole } from '@/lib/api'
import { useLang } from '@/lib/lang'
import { baseName, num } from '@/lib/util'
import { Badge, Button, Check, Select } from '@/ui'
import type { Studio } from '@/viewer/studio'

export function PartsPanel({ studio }: { studio: Studio }) {
  const { t } = useLang()
  const roles: Record<PartRole, string> = { body: t('ตัว', 'Body'), face: t('หน้า', 'Face'), hair: t('ผม', 'Hair'), hat: t('หมวก', 'Hat'), other: t('อื่น ๆ', 'Other') }
  const { parts } = studio.character!
  const diag = studio.diagnostics

  return (
    <div className="flex min-h-0 flex-1 flex-col gap-2 overflow-y-auto">
      {diag && (
        <div className="rounded-lg border border-white/[.08] bg-black/30 p-2 text-[11px] space-y-1.5">
          <div className="flex items-center gap-1.5 font-semibold text-neutral-200">
            <Layers className="size-3.5 text-sky-400" />
            <span>{t('สถิติองค์ประกอบตัวละคร', 'Component Diagnostics')}</span>
          </div>
          <div className="flex flex-wrap gap-1">
            <Badge tone="blue">{t('คาดหวัง', 'Expected')}: {num(diag.expectedCount)}</Badge>
            <Badge tone="green">{t('โหลดแล้ว', 'Loaded')}: {num(diag.loadedCount)}</Badge>
            <Badge tone={diag.missingCount > 0 ? 'amber' : 'plain'}>{t('ขาดหาย', 'Missing')}: {num(diag.missingCount)}</Badge>
            <Badge>{t('แสดงเริ่มต้น', 'Default Active')}: {num(diag.renderedByDefaultCount)}</Badge>
            {diag.helperMeshesExcluded.length > 0 && (
              <Badge title={diag.helperMeshesExcluded.join('\n')}>{t('กรอง Helper', 'Helpers Excluded')}: {num(diag.helperMeshesExcluded.length)}</Badge>
            )}
          </div>
          {diag.skeletonPath && (
            <div className="truncate font-mono text-[10px] text-neutral-400" title={diag.skeletonPath}>
              Skeleton: {diag.skeletonPath}
            </div>
          )}
          {diag.blueprintsInspected.length > 0 && (
            <div className="truncate font-mono text-[10px] text-neutral-400" title={diag.blueprintsInspected.join('\n')}>
              Blueprints: {diag.blueprintsInspected.map((b) => baseName(b)).join(', ')}
            </div>
          )}
          {diag.warnings.length > 0 && (
            <div className="rounded bg-amber-500/10 px-2 py-1 text-[10px] text-amber-200">
              {diag.warnings.map((w, i) => <div key={i}>{w}</div>)}
            </div>
          )}
        </div>
      )}

      {parts.map((p) => {
        const compDiag = diag?.components.find((c) => c.path.toLowerCase() === p.path.toLowerCase())
        return (
          <div key={p.path} className="rounded-lg bg-well p-2" title={p.path}>
            <div className="flex items-center gap-2">
              <Check label={<span className="break-all">{p.name}</span>} checked={p.visible} onChange={(visible) => studio.setPart(p, { visible })} />
              <span className="ml-auto flex items-center gap-1">
                {compDiag?.source && compDiag.source !== 'folder' && <Badge tone="blue">{compDiag.source}</Badge>}
                <Badge>{roles[p.role] ?? p.role}</Badge>
              </span>
              {parts.length > 1 && <Button variant="ghost" title={t('เอาชิ้นนี้ออก', 'Remove this part')} icon={<Trash2 />} onClick={() => void studio.removePart(p.path)} />}
            </div>
            <div className="mt-1 flex flex-wrap items-center gap-2 text-[11px] text-neutral-500">
              <Select aria-label="LOD" value={p.lod} onChange={(e) => studio.setPart(p, { lod: +e.target.value })}>
                {p.lods.map((_, i) => <option key={i} value={i}>LOD {i}</option>)}
              </Select>
              <span>{num(p.lods[p.lod]?.triangles ?? 0)} {t('สามเหลี่ยม', 'triangles')}</span>
              {compDiag && (
                <span className="font-mono text-[10px] text-neutral-400">
                  Bones {compDiag.matchedBoneCount}/{compDiag.boneCount}
                </span>
              )}
            </div>
            {compDiag && compDiag.warnings.length > 0 && (
              <div className="mt-1 flex items-center gap-1 text-[10px] text-amber-300">
                <AlertTriangle className="size-3 shrink-0" />
                <span>{compDiag.warnings.join(' · ')}</span>
              </div>
            )}
            {p.slots.length > 0 && (
              <details open={p.slots.length > 1} className="mt-1">
                <summary className="cursor-pointer text-neutral-500">
                  {t('วัสดุและชิ้นย่อย', 'Material Slots')} ({p.slots.length})
                </summary>
                {p.slots.map((s) => {
                  const slotDiag = compDiag?.materialSlots.find((ms) => ms.slotIndex === s.index)
                  return (
                    <div
                      key={s.index}
                      className="py-0.5 hover:bg-white/[.06]"
                      onPointerEnter={() => studio.character?.highlight(p, s.index)}
                      onPointerLeave={() => studio.character?.highlight(null)}
                    >
                      <Check label={<span className="break-all text-[11px]">{s.name}</span>} checked={s.visible} onChange={(v) => studio.setSlot(p, s.index, v)} />
                      {slotDiag && (
                        <div className="ml-5 flex flex-wrap gap-1.5 text-[10px] text-neutral-500">
                          <span className="font-mono">{slotDiag.blendMode}</span>
                          <span>· {slotDiag.shaderProfile}</span>
                          {slotDiag.alphaTexture && <span className="text-emerald-400">· Alpha: {baseName(slotDiag.alphaTexture)}</span>}
                          {slotDiag.missingTextures.length > 0 && <span className="text-amber-300">· Missing Tex: {slotDiag.missingTextures.length}</span>}
                        </div>
                      )}
                    </div>
                  )
                })}
              </details>
            )}
          </div>
        )
      })}

      {diag && diag.components.filter((c) => c.state !== 'readable').length > 0 && (
        <div className="rounded-lg border border-amber-500/30 bg-amber-500/10 p-2 text-[11px] text-amber-200">
          <div className="font-semibold">{t('องค์ประกอบที่เข้าถึงไม่ได้', 'Missing / Locked Components')}</div>
          {diag.components.filter((c) => c.state !== 'readable').map((c) => (
            <div key={c.path} className="mt-1 break-all text-[10px]">
              [{c.state}] {c.name} ({c.role}) — {c.warnings.join(', ')}
            </div>
          ))}
        </div>
      )}

      {studio.props.length > 0 && <div className="mt-1 font-semibold text-neutral-300">{t('อาวุธและของถือ', 'Weapons and items')}</div>}
      {studio.props.map((p) => (
        <div key={p.path} className="rounded-lg bg-well p-2" title={p.path}>
          <Check label={<span className="break-all">{p.name}</span>} checked={p.visible} onChange={(visible) => studio.setProp(p, { visible })} />
          {p.error ? <div className="mt-1 text-[11px] text-rose-300">{p.error}</div> : (
            <div className="mt-1 flex items-center gap-2 text-[11px] text-neutral-500">
              {t('ติดที่', 'On')}
              <Select aria-label={t('ติดที่กระดูก', 'Socket bone')} value={p.socket} onChange={(e) => studio.setProp(p, { socket: e.target.value })}>
                {[...new Set([p.socket, ...studio.socketNames()])].filter(Boolean).map((s) => <option key={s} value={s}>{s}</option>)}
                <option value="">{t('ที่ตัว (ไม่มีกระดูกติด)', 'Body origin')}</option>
              </Select>
              {p.clip ? <Badge tone="green" title={p.clip.name}>{t('เล่นท่าของมัน (วางตามตัว)', 'Own clip (placed by the body)')}</Badge> : p.clips.length > 0 && <Badge title={p.clips.map((c) => c.name).join('\n')}>{p.clips.length} {t('ท่า', 'clips')}</Badge>}
            </div>
          )}
        </div>
      ))}
      <p className="text-neutral-500">{t('กด + ในรายการโมเดลเพื่อเพิ่มชิ้น', 'Press + in the model list to add a part')}</p>
      {studio.problems.length > 0 && (
        <div className="rounded-lg bg-amber-500/10 p-2 text-amber-200">
          <div className="font-semibold">{t('โหลดไม่ได้', 'Could not load')} ({studio.problems.length})</div>
          {studio.problems.map((p) => <div key={p.path} title={p.path} className="mt-1 break-words text-[11px]">{baseName(p.path)}: {p.error}</div>)}
        </div>
      )}
    </div>
  )
}

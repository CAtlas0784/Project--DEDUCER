import { useEffect, useId, useMemo, useState } from 'react'
import { MaterialPreview3D } from './MaterialPreview3D'
import { PhysicsPreview3D } from './PhysicsPreview3D'
import { LuaDisassemblyViewer } from './LuaDisassemblyViewer'
import { BgidDataViewer, IcuResourceViewer, LocMetaViewer, NiagaraViewer, TextureArrayViewer, WwiseHircSection } from './Round4InspectViewers'
import { VfxDebugPanel } from './VfxDebugPanel'
import { Download, ExternalLink, FileCode2, Layers, Link2, Music, SlidersHorizontal } from 'lucide-react'
import {
  get,
  type AssetInspectResponse,
  type CurveChannelData,
  type NiagaraVfxSystemData,
  type Patch,
  url,
} from '@/lib/api'
import { go, useLoad } from '@/lib/hooks'
import { useLang } from '@/lib/lang'
import { baseName, bytes, num } from '@/lib/util'
import { Badge, Button, Note, Panel, PatchBadges, Spinner } from '@/ui'

type AssetExporter = { busy: boolean; run: (paths: string[], kind: string, anim?: string) => Promise<void> }

type Props = {
  path: string
  patches?: Patch[]
  exporter?: AssetExporter
  onNavigateAsset?: (nextPath: string) => void
  className?: string
}

export default function AssetInspectorPanel({ path, patches, exporter, onNavigateAsset, className }: Props) {
  const { t } = useLang()
  const [badTexPath, setBadTexPath] = useState('')
  const [fontTestText, setFontTestText] = useState('The quick brown fox jumps 012345 · ทดสอบภาษาไทย กขคง · 銀の宮殿')
  const inspect = useLoad(
    (signal) => get<AssetInspectResponse>('asset/inspect', { path, maxChars: 65000 }, signal),
    [path],
  )

  const data = inspect.data
  const vfxDetail = useLoad(
    (signal) => (data?.previewKind === 'niagara' ? get<NiagaraVfxSystemData>('vfx', { path }, signal) : Promise.resolve(null)),
    [path, data?.previewKind],
  )
  const name = baseName(path)
  const prov = data?.provenance

  const isAnimPlayable = data?.primaryClass === 'AnimSequence' ||
    data?.primaryClass === 'AnimMontage' ||
    data?.primaryClass === 'BlendSpace' ||
    data?.primaryClass === 'BlendSpace1D' ||
    data?.primaryClass === 'AimOffsetBlendSpace' ||
    data?.primaryClass === 'Skeleton'

  const navigateTarget: { page: string; params: Record<string, string>; label: string } | null = data?.modelPreviewPath
    ? { page: 'models', params: { path: data.modelPreviewPath }, label: t('เปิดโมเดล 3D', 'Open in 3D Viewer') }
    : isAnimPlayable
      ? { page: 'models', params: { anim: path }, label: t('เปิดใน Animation Player 3D', 'Open in 3D Animation Player') }
      : (data?.primaryClass === 'World' || data?.ext === 'umap')
        ? { page: 'world', params: { path }, label: t('เปิดฉาก 3D World Scene', 'Open 3D World Scene') }
        : data?.ext === 'data'
          ? { page: 'tables', params: { path }, label: t('เปิดใน Tables', 'Open in Tables') }
          : data?.ext === 'proto'
            ? { page: 'protocol', params: { path }, label: t('เปิดใน Protocol', 'Open in Protocol') }
            : data?.ext === 'wem'
              ? { page: 'audio', params: { path }, label: t('เปิดใน Audio', 'Open in Audio') }
              : data?.ext === 'usm'
                ? { page: 'videos', params: { path }, label: t('เปิดใน Videos', 'Open in Videos') }
                : data?.primaryClass === 'LevelSequence'
                  ? { page: 'timeline', params: { path }, label: t('เปิดใน Timeline', 'Open in Timeline') }
                  : null

  return (
    <Panel className={`w-96 shrink-0 !gap-2.5 overflow-y-auto ${className ?? ''}`}>
      <div className="flex flex-col gap-1">
        <div className="flex items-start justify-between gap-2">
          <span className="font-semibold break-all text-white" title={path}>{name}</span>
          {data && <Badge>{bytes(data.sizeBytes)}</Badge>}
        </div>
        {patches && patches.length > 0 && <PatchBadges patches={patches} />}
        {data && (
          <div className="flex flex-wrap gap-1.5">
            <Badge tone="blue">{data.primaryClass}</Badge>
            <Badge tone={data.previewKind === 'hexBinary' ? 'amber' : 'green'}>{data.previewKind}</Badge>
            {data.previewCapability && <Badge tone="blue">{data.previewCapability}</Badge>}
            <Badge>{data.ext}</Badge>
            {data.patchCount > 1 && <Badge tone="plain">{data.patchCount} patches</Badge>}
          </div>
        )}
      </div>

      {prov && (
        <div className="flex flex-col gap-0.5 rounded-lg bg-well px-2.5 py-1.5 text-[11px] text-neutral-300">
          <div className="flex flex-wrap items-center gap-1.5">
            {prov.containerName && <Badge>{prov.containerName}</Badge>}
            <Badge tone={prov.keyStatus === 'KEY_VALIDATED' ? 'green' : prov.keyStatus === 'NOT_REQUIRED' ? 'plain' : 'amber'}>
              {prov.keyStatus}
            </Badge>
            <Badge tone={prov.extractionStatus === 'EXTRACTED_VERIFIED' ? 'green' : 'plain'}>
              {prov.extractionStatus}
            </Badge>
          </div>
          <div className="truncate font-mono text-[10px] text-neutral-400" title={`${prov.keyGuid ?? ''} · ${prov.keySource}`}>
            {prov.keyOrigin} · {prov.keySource}{prov.keyGuid ? ` · ${prov.keyGuid}` : ''}
          </div>
        </div>
      )}

      {(exporter || navigateTarget) && (
        <div className="flex flex-wrap gap-1.5">
          {exporter && (
            <Button loading={exporter.busy} icon={<Download />} onClick={() => void exporter.run([path], 'raw')}>
              {t('ส่งออก', 'Export')}
            </Button>
          )}
          {exporter && data?.ext === 'data' && (
            <Button onClick={() => void exporter.run([path], 'json')}>JSON</Button>
          )}
          {exporter && data?.texturePreviewPath && (
            <Button onClick={() => void exporter.run([data.texturePreviewPath!], 'png')}>PNG</Button>
          )}
          {navigateTarget && (
            <Button variant="primary" icon={<ExternalLink />} onClick={() => go(navigateTarget.page, navigateTarget.params)}>
              {navigateTarget.label}
            </Button>
          )}
        </div>
      )}

      {inspect.loading && (
        <div className="flex items-center gap-2 py-6 text-neutral-400">
          <Spinner />
          <span className="text-xs">{t('กำลังวิเคราะห์ข้อมูล on-demand…', 'Inspecting asset on demand…')}</span>
        </div>
      )}

      {inspect.error && <Note error>{inspect.error}</Note>}

      {data && !inspect.loading && (
        <div className="flex flex-col gap-2.5">
          {data.note && (
            <div className="rounded-lg border border-amber-500/20 bg-amber-500/10 px-2.5 py-1.5 text-[11px] text-amber-200">
              {data.note}
            </div>
          )}
          {data.syntaxError && (
            <div className="rounded-lg border border-rose-500/30 bg-rose-500/10 px-2.5 py-1.5 font-mono text-[10px] text-rose-200">
              JSON Syntax Error: {data.syntaxError}
            </div>
          )}

          {/* Linked parent .uasset for .ubulk / .uptnl sidecars */}
          {data.parentPackage && (
            <div className="flex flex-col gap-1 rounded-lg bg-well p-2 text-[11px]">
              <div className="flex items-center justify-between gap-2">
                <span className="flex items-center gap-1 font-medium text-neutral-300">
                  <Link2 className="size-3.5 text-sky-300" />
                  {t('แพ็กเกจหลัก (Parent)', 'Parent Package')}
                </span>
                <Badge tone={data.parentPackage.mounted ? 'green' : 'amber'}>
                  {data.parentPackage.mounted ? t('Mount แล้ว', 'Mounted') : t('ไม่ได้ Mount / ล็อก', 'Not Mounted')}
                </Badge>
              </div>
              <span className="font-mono text-[10px] break-all text-neutral-400">{data.parentPackage.path}</span>
              {data.parentPackage.mounted && onNavigateAsset && (
                <Button icon={<ExternalLink />} onClick={() => onNavigateAsset(data.parentPackage!.path)}>
                  {t('เปิดดูไฟล์แม่ (.uasset)', 'Inspect parent .uasset')}
                </Button>
              )}
            </div>
          )}

          {/* Direct or Bulk-linked Texture PNG Preview */}
          {data.texturePreviewPath && data.previewKind !== 'textureArray' && badTexPath !== data.texturePreviewPath && (
            <div className="flex h-52 items-center justify-center rounded-lg bg-well bg-[repeating-conic-gradient(#222_0_25%,#181818_0_50%)] bg-size-[16px_16px] p-2">
              <img
                src={url('texture.png', { path: data.texturePreviewPath, maxSize: 1024 })}
                alt={name}
                className="max-h-full max-w-full object-contain"
                onError={() => setBadTexPath(data.texturePreviewPath!)}
              />
            </div>
          )}

          {/* Direct PNG / SVG / WebP Image */}
          {data.previewKind === 'image' && badTexPath !== path && (
            <div className="flex h-52 items-center justify-center rounded-lg bg-well bg-[repeating-conic-gradient(#222_0_25%,#181818_0_50%)] bg-size-[16px_16px] p-2">
              <img
                src={url('raw', { path })}
                alt={name}
                className="max-h-full max-w-full object-contain"
                onError={() => setBadTexPath(path)}
              />
            </div>
          )}

          {/* Direct .wem Audio */}
          {data.previewKind === 'audio' && (
            <div className="flex flex-col gap-1.5 rounded-lg bg-well p-2.5">
              <div className="text-[11px] font-medium text-neutral-300">{t('เล่นไฟล์เสียง Wwise (.wem)', 'Wwise Audio Playback')}</div>
              <audio controls preload="none" className="w-full" src={url('audio/wav', { path })} />
            </div>
          )}

          {/* Font Live Specimen */}
          {data.fontResourcePath && (
            <FontSpecimenPreview
              fontResourcePath={data.fontResourcePath}
              sourceFilename={data.referencedSourceFilename}
              sampleText={fontTestText}
              onSampleChange={setFontTestText}
            />
          )}

          {/* CurveVector / CurveFloat / CurveLinearColor Plotter */}
          {data.curveChannels && data.curveChannels.length > 0 && (
            <CurveSvgPlot channels={data.curveChannels} primaryClass={data.primaryClass} />
          )}

          {/* Material / MaterialInstance Viewer */}
          {data.material && (
            <>
              <MaterialPreview3D path={data.path} onInspectAsset={onNavigateAsset} />
              <MaterialInspectorBlock material={data.material} onNavigateAsset={onNavigateAsset} />
            </>
          )}

          {/* Animation / Montage / BlendSpace Viewer */}
          {data.animation && (
            <AnimationInspectorBlock animation={data.animation} primaryClass={data.primaryClass} onNavigateAsset={onNavigateAsset} />
          )}

          {/* PhysicsAsset Viewer */}
          {data.physics && (
            <>
              <PhysicsPreview3D path={data.path} />
              <div className="flex flex-col gap-2 rounded-lg bg-well p-2.5 text-[11px]">
                <div className="font-semibold text-neutral-200">{t('โครงสร้างฟิสิกส์ (PhysicsAsset)', 'Physics Setup Summary')}</div>
                <div className="grid grid-cols-3 gap-1.5 font-mono text-[10px]">
                  <div className="rounded bg-card p-1.5"><span className="text-neutral-500">Bodies:</span> {num(data.physics.bodyCount)}</div>
                  <div className="rounded bg-card p-1.5"><span className="text-neutral-500">Constraints:</span> {num(data.physics.constraintCount)}</div>
                  <div className="rounded bg-card p-1.5"><span className="text-neutral-500">Spheres:</span> {num(data.physics.sphereCount)}</div>
                  <div className="rounded bg-card p-1.5"><span className="text-neutral-500">Boxes:</span> {num(data.physics.boxCount)}</div>
                  <div className="rounded bg-card p-1.5"><span className="text-neutral-500">Capsules:</span> {num(data.physics.capsuleCount)}</div>
                  <div className="rounded bg-card p-1.5"><span className="text-neutral-500">Convex:</span> {num(data.physics.convexCount)}</div>
                </div>
                {data.physics.bones.length > 0 && (
                  <div className="flex max-h-28 flex-wrap gap-1 overflow-auto pt-1">
                    {data.physics.bones.map((b) => <Badge key={b}>{b}</Badge>)}
                  </div>
                )}
              </div>
            </>
          )}

          {/* Skeleton Viewer */}
          {data.skeleton && (
            <div className="flex flex-col gap-2 rounded-lg bg-well p-2.5 text-[11px]">
              <div className="flex items-center justify-between font-semibold text-neutral-200">
                <span>{t('โครงกระดูก (Skeleton)', 'Skeleton Hierarchy')}</span>
                <span className="font-mono text-[10px] text-neutral-400">
                  {num(data.skeleton.boneCount)} bones · {num(data.skeleton.socketCount)} sockets
                </span>
              </div>
              {data.skeleton.sockets.length > 0 && (
                <div className="flex flex-wrap gap-1">
                  {data.skeleton.sockets.map((s) => <Badge key={s} tone="blue">socket:{s}</Badge>)}
                </div>
              )}
              <div className="max-h-36 overflow-auto rounded bg-card p-2 font-mono text-[10px] text-neutral-300">
                {data.skeleton.bones.map((b, idx) => (
                  <div key={`${idx}-${b}`} className="truncate">{idx.toString().padStart(3, '0')}: {b}</div>
                ))}
                {data.skeleton.boneCount > data.skeleton.bones.length && (
                  <div className="text-neutral-500">... (+{num(data.skeleton.boneCount - data.skeleton.bones.length)} more)</div>
                )}
              </div>
            </div>
          )}

          {/* AkAudioEvent Media & Bank Links */}
          {data.audioRefs && (
            <div className="flex flex-col gap-1.5 rounded-lg bg-well p-2.5 text-[11px]">
              <div className="flex items-center justify-between font-semibold text-neutral-200">
                <span className="flex items-center gap-1"><Music className="size-3.5 text-sky-300" /> Wwise Audio Event</span>
                <Badge>{num(data.audioRefs.length)} refs</Badge>
              </div>
              {data.audioRefs.length === 0 ? (
                <span className="text-neutral-500">{t('ไม่พบไฟล์สื่อที่ผูกไว้', 'No packaged media entries referenced')}</span>
              ) : (
                <div className="flex max-h-64 flex-col gap-2 overflow-auto">
                  {data.audioRefs.map((ref, idx) => (
                    <div key={`${ref.language}-${ref.mediaId}-${idx}`} className="flex flex-col gap-1 rounded bg-card p-2">
                      <div className="flex items-center justify-between gap-1.5">
                        <Badge tone="blue">{ref.language}</Badge>
                        <span className="font-mono text-[10px] text-neutral-400">ID {ref.mediaId}</span>
                        <Badge tone={ref.readable ? 'green' : 'amber'}>{ref.readable ? 'Readable' : 'Locked/Missing'}</Badge>
                      </div>
                      <span className="truncate font-mono text-[10px] text-neutral-300" title={ref.filePath ?? ref.relativePath}>
                        {baseName(ref.relativePath || String(ref.mediaId))}
                      </span>
                      {ref.readable && ref.filePath && (
                        <audio controls preload="none" className="h-8 w-full" src={url('audio/wav', { path: ref.filePath })} />
                      )}
                      {ref.soundBankPath && onNavigateAsset && (
                        <Button onClick={() => onNavigateAsset(ref.soundBankPath!)}>
                          {t('ดู SoundBank (.bnk)', 'Inspect .bnk')}: {baseName(ref.soundBankPath)}
                        </Button>
                      )}
                    </div>
                  ))}
                </div>
              )}
            </div>
          )}

          {/* Wwise SoundBank (.bnk) Inspector */}
          {data.bankInfo && (
            <div className="flex flex-col gap-2 rounded-lg bg-well p-2.5 text-[11px]">
              <div className="font-semibold text-neutral-200">Wwise SoundBank (.bnk)</div>
              <div className="grid grid-cols-2 gap-1.5 font-mono text-[10px]">
                <div className="rounded bg-card p-1.5">BankID: {data.bankInfo.bankId ?? '–'}</div>
                <div className="rounded bg-card p-1.5">Generator: v{data.bankInfo.bankGeneratorVersion ?? '–'}</div>
                <div className="rounded bg-card p-1.5">HIRC Objects: {num(data.bankInfo.hircObjectCount)}</div>
                <div className="rounded bg-card p-1.5">Embedded .wem: {num(data.bankInfo.embeddedWems.length)}</div>
              </div>
              <div className="flex flex-wrap gap-1">
                {data.bankInfo.chunks.map((c, idx) => (
                  <Badge key={`${c.tag}-${idx}`}>{c.tag} ({bytes(c.size)})</Badge>
                ))}
              </div>
              {data.bankInfo.embeddedWems.length > 0 && (
                <div className="flex max-h-48 flex-col gap-1.5 overflow-auto">
                  {data.bankInfo.embeddedWems.slice(0, 40).map((w) => (
                    <div key={w.wemId} className="flex flex-col gap-1 rounded bg-card p-1.5 text-[10px]">
                      <div className="flex items-center justify-between font-mono">
                        <span>WEM #{w.wemId}</span>
                        <span className="text-neutral-400">{bytes(w.sizeBytes)}</span>
                      </div>
                      {w.streamable && (
                        <audio controls preload="none" className="h-8 w-full" src={url('audio/bank-wem', { path, wemId: w.wemId })} />
                      )}
                    </div>
                  ))}
                </div>
              )}
            </div>
          )}

          {/* World (.umap) Level Summary */}
          {data.world && (
            <div className="flex flex-col gap-2 rounded-lg bg-well p-2.5 text-[11px]">
              <div className="flex items-center justify-between font-semibold text-neutral-200">
                <span className="flex items-center gap-1"><Layers className="size-3.5 text-emerald-300" /> Level / World (.umap)</span>
                <Badge tone="green">{num(data.world.totalExports)} exports</Badge>
              </div>
              {data.world.sublevels.length > 0 && (
                <div className="flex flex-col gap-0.5 rounded bg-card p-2 font-mono text-[10px]">
                  <span className="text-neutral-500">Sublevels ({data.world.sublevels.length})</span>
                  {data.world.sublevels.map((sl) => <div key={sl} className="truncate text-sky-300">{sl}</div>)}
                </div>
              )}
              <div className="flex flex-col gap-1">
                <span className="text-[10px] text-neutral-400">Top Export Classes</span>
                <div className="flex flex-wrap gap-1">
                  {data.world.classHistogram.map((c) => (
                    <Badge key={c.className}>{c.className}: {num(c.count)}</Badge>
                  ))}
                </div>
              </div>
              {data.world.actors.length > 0 && (
                <div className="max-h-36 overflow-auto rounded bg-card p-2 font-mono text-[10px] text-neutral-300">
                  {data.world.actors.map((a) => (
                    <div key={`${a.index}-${a.name}`} className="truncate">[{a.index}] {a.type} — {a.name}</div>
                  ))}
                </div>
              )}
            </div>
          )}

          {/* Text / Malformed JSON preview */}
          {data.textPreview !== undefined && data.textPreview !== null && (
            <pre className="max-h-72 overflow-auto rounded-lg bg-well p-2 font-mono text-[10px] leading-relaxed whitespace-pre-wrap text-neutral-200">
              {data.textPreview}
            </pre>
          )}

          {/* Honest Raw Hex Inspection (.luac, orphaned .ubulk, raw binaries) */}
          {data.previewKind === 'luaDisassembly' && data.luaBytecode && <LuaDisassemblyViewer lua={data.luaBytecode} />}
          {data.previewKind === 'textureArray' && data.textureArray && <TextureArrayViewer path={path} info={data.textureArray} />}
          {data.previewKind === 'niagara' && data.niagara && (
            <div className="space-y-3">
              {vfxDetail.data && <VfxDebugPanel systems={[{ data: vfxDetail.data }]} />}
              <NiagaraViewer info={data.niagara} onInspectAsset={onNavigateAsset} />
            </div>
          )}
          {data.bankInfo && <WwiseHircSection bank={data.bankInfo} />}
          {data.previewKind === 'icuResource' && data.icuInfo && <IcuResourceViewer info={data.icuInfo} />}
          {data.previewKind === 'locMeta' && data.locMeta && <LocMetaViewer info={data.locMeta} />}
          {data.previewKind === 'bgidData' && data.bgidData && <BgidDataViewer info={data.bgidData} />}

          {data.hexDump && data.previewKind === 'hexBinary' && (
            <pre className="max-h-72 overflow-auto rounded-lg bg-well p-2 font-mono text-[10px] leading-4 text-neutral-300">
              {data.hexDump}
            </pre>
          )}

          {/* Export Hierarchy & Bounded JSON Property View */}
          {data.exports && data.exports.length > 0 && (
            <details open={data.previewKind === 'json'} className="rounded-lg bg-well p-2 text-[11px]">
              <summary className="flex cursor-pointer items-center justify-between font-medium text-neutral-300">
                <span className="flex items-center gap-1.5">
                  <FileCode2 className="size-3.5 text-neutral-400" />
                  UObject Exports & Properties ({num(data.exports.length)}{data.truncated ? ' · truncated' : ''})
                </span>
              </summary>
              <div className="mt-2 flex flex-col gap-2">
                <div className="flex max-h-24 flex-wrap gap-1 overflow-auto">
                  {data.exports.slice(0, 40).map((e) => (
                    <Badge key={`${e.index}-${e.name}`}>{e.index}: {e.type}</Badge>
                  ))}
                </div>
                {data.jsonText && (
                  <pre className="max-h-64 overflow-auto rounded bg-card p-2 font-mono text-[10px] leading-4 text-neutral-200">
                    {data.jsonText}
                  </pre>
                )}
              </div>
            </details>
          )}
        </div>
      )}
    </Panel>
  )
}

function CurveSvgPlot({ channels, primaryClass }: { channels: CurveChannelData[]; primaryClass: string }) {
  const { minT, maxT, minV, maxV } = useMemo(() => {
    let mt = Number.POSITIVE_INFINITY, xt = Number.NEGATIVE_INFINITY
    let mv = Number.POSITIVE_INFINITY, xv = Number.NEGATIVE_INFINITY
    for (const ch of channels) {
      for (const k of ch.keys) {
        if (k.time < mt) mt = k.time
        if (k.time > xt) xt = k.time
        if (k.value < mv) mv = k.value
        if (k.value > xv) xv = k.value
      }
    }
    if (!Number.isFinite(mt)) return { minT: 0, maxT: 1, minV: 0, maxV: 1 }
    return {
      minT: mt,
      maxT: xt > mt ? xt : mt + 1,
      minV: mv,
      maxV: xv > mv ? xv : mv + 1,
    }
  }, [channels])

  const spanT = maxT - minT
  const spanV = maxV - minV
  const W = 340, H = 120, PAD = 8

  const gradientCss = useMemo(() => {
    if (primaryClass !== 'CurveLinearColor' || channels.length < 3) return null
    const sampleAt = (ch: CurveChannelData, tVal: number) => {
      if (ch.keys.length === 0) return 0
      if (tVal <= ch.keys[0].time) return ch.keys[0].value
      if (tVal >= ch.keys[ch.keys.length - 1].time) return ch.keys[ch.keys.length - 1].value
      for (let i = 0; i < ch.keys.length - 1; i++) {
        const a = ch.keys[i], b = ch.keys[i + 1]
        if (tVal >= a.time && tVal <= b.time) {
          const frac = (tVal - a.time) / Math.max(b.time - a.time, 1e-6)
          return a.value + (b.value - a.value) * frac
        }
      }
      return 0
    }
    const toByte = (lin: number) => {
      const c = Math.max(0, Math.min(1, lin))
      const s = c <= 0.0031308 ? c * 12.92 : 1.055 * (c ** (1 / 2.4)) - 0.055
      return Math.round(Math.max(0, Math.min(1, s)) * 255)
    }
    const stops: string[] = []
    for (let i = 0; i <= 12; i++) {
      const pct = (i / 12) * 100
      const tVal = minT + (spanT * i) / 12
      const r = toByte(sampleAt(channels[0], tVal))
      const g = toByte(sampleAt(channels[1], tVal))
      const b = toByte(sampleAt(channels[2], tVal))
      const a = channels[3] ? Math.max(0, Math.min(1, sampleAt(channels[3], tVal))) : 1
      stops.push(`rgba(${r}, ${g}, ${b}, ${a.toFixed(2)}) ${pct.toFixed(0)}%`)
    }
    return `linear-gradient(to right, ${stops.join(', ')})`
  }, [channels, primaryClass, minT, spanT])

  const zeroY = minV <= 0 && maxV >= 0 ? PAD + (1 - (0 - minV) / spanV) * (H - PAD * 2) : null

  return (
    <div className="flex flex-col gap-1.5 rounded-lg bg-well p-2.5">
      <div className="flex items-center justify-between text-[11px]">
        <span className="flex items-center gap-1 font-semibold text-neutral-200">
          <SlidersHorizontal className="size-3.5 text-sky-300" /> {primaryClass}
        </span>
        <span className="font-mono text-[10px] text-neutral-400">
          t:[{minT.toFixed(2)}, {maxT.toFixed(2)}] · v:[{minV.toFixed(2)}, {maxV.toFixed(2)}]
        </span>
      </div>
      {gradientCss && (
        <div className="h-5 w-full rounded border border-white/10" style={{ background: gradientCss }} title="Linear color gradient ramp" />
      )}
      <svg viewBox={`0 0 ${W} ${H}`} className="w-full rounded bg-card">
        {zeroY !== null && <line x1={PAD} y1={zeroY} x2={W - PAD} y2={zeroY} stroke="rgba(255,255,255,0.14)" strokeDasharray="3 3" />}
        {channels.map((ch) => {
          const pts = ch.keys.map((k) => {
            const x = PAD + ((k.time - minT) / spanT) * (W - PAD * 2)
            const y = PAD + (1 - (k.value - minV) / spanV) * (H - PAD * 2)
            return `${x.toFixed(1)},${y.toFixed(1)}`
          }).join(' ')
          return <polyline key={ch.name} fill="none" stroke={ch.color} strokeWidth={1.7} points={pts} />
        })}
      </svg>
      <div className="flex flex-wrap gap-2 text-[10px] text-neutral-300">
        {channels.map((ch) => (
          <span key={ch.name} className="flex items-center gap-1 font-mono">
            <span className="inline-block size-2 rounded-full" style={{ backgroundColor: ch.color }} />
            {ch.name} ({ch.keys.length} keys)
          </span>
        ))}
      </div>
    </div>
  )
}

function MaterialInspectorBlock({
  material,
  onNavigateAsset,
}: {
  material: NonNullable<AssetInspectResponse['material']>
  onNavigateAsset?: (path: string) => void
}) {
  const { t } = useLang()
  const [badPaths, setBadPaths] = useState<Set<string>>(() => new Set())
  return (
    <div className="flex flex-col gap-2 rounded-lg bg-well p-2.5 text-[11px]">
      <div className="flex flex-wrap items-center justify-between gap-1.5">
        <span className="font-semibold text-neutral-200">{t('พารามิเตอร์ Material', 'Material Parameters')}</span>
        <div className="flex gap-1">
          <Badge tone="blue">{material.blendMode.replace('BLEND_', '')}</Badge>
          {material.twoSided && <Badge tone="amber">TwoSided</Badge>}
        </div>
      </div>

      {material.parentFilePath && (
        <div className="flex items-center justify-between gap-2 rounded bg-card px-2 py-1 text-[10px]">
          <span className="truncate font-mono text-neutral-400" title={material.parentFilePath}>Parent: {baseName(material.parentFilePath)}</span>
          {onNavigateAsset && (
            <Button onClick={() => onNavigateAsset(material.parentFilePath!)}>{t('ดูแม่', 'Open Parent')}</Button>
          )}
        </div>
      )}

      {material.vectors.length > 0 && (
        <div className="flex flex-col gap-1">
          <span className="text-[10px] text-neutral-400">Colors / Vectors ({material.vectors.length})</span>
          <div className="flex max-h-32 flex-col gap-1 overflow-auto">
            {material.vectors.map((v) => (
              <div key={v.name} className="flex items-center justify-between gap-2 rounded bg-card px-2 py-1 font-mono text-[10px]">
                <div className="flex min-w-0 items-center gap-1.5">
                  <span className="size-3.5 shrink-0 rounded border border-white/20" style={{ backgroundColor: v.hex }} />
                  <span className="truncate text-neutral-200" title={v.name}>{v.name}</span>
                </div>
                <span className="shrink-0 text-neutral-400">{v.hex} (α={v.a.toFixed(2)})</span>
              </div>
            ))}
          </div>
        </div>
      )}

      {material.textures.length > 0 && (
        <div className="flex flex-col gap-1">
          <span className="text-[10px] text-neutral-400">Textures ({material.textures.length})</span>
          <div className="grid max-h-56 grid-cols-2 gap-1.5 overflow-auto">
            {material.textures.map((tex) => (
              <button
                key={`${tex.parameterName}-${tex.objectPath}`}
                type="button"
                disabled={!tex.filePath || !onNavigateAsset}
                onClick={() => tex.filePath && onNavigateAsset?.(tex.filePath)}
                className="flex flex-col gap-1 rounded bg-card p-1.5 text-left transition-colors hover:bg-white/[.08] disabled:cursor-default"
              >
                {tex.previewable && tex.filePath && !badPaths.has(tex.filePath) ? (
                  <div className="flex h-16 w-full items-center justify-center rounded bg-well">
                    <img
                      src={url('texture.png', { path: tex.filePath, maxSize: 160 })}
                      alt={tex.parameterName}
                      className="max-h-full max-w-full object-contain"
                      onError={() => setBadPaths((prev) => new Set(prev).add(tex.filePath!))}
                    />
                  </div>
                ) : (
                  <div className="flex h-16 w-full items-center justify-center rounded bg-well text-[10px] text-neutral-500">
                    {tex.filePath ? baseName(tex.filePath) : 'External'}
                  </div>
                )}
                <span className="truncate font-mono text-[10px] text-sky-300" title={tex.parameterName}>{tex.parameterName}</span>
                <span className="truncate font-mono text-[9px] text-neutral-400" title={tex.filePath ?? tex.objectPath}>
                  {baseName(tex.filePath ?? tex.objectPath)}
                </span>
              </button>
            ))}
          </div>
        </div>
      )}

      {material.scalars.length > 0 && (
        <div className="flex flex-col gap-1">
          <span className="text-[10px] text-neutral-400">Scalars ({material.scalars.length})</span>
          <div className="grid max-h-28 grid-cols-2 gap-1 overflow-auto font-mono text-[10px]">
            {material.scalars.map((s) => (
              <div key={s.name} className="flex items-center justify-between gap-1 rounded bg-card px-1.5 py-0.5">
                <span className="truncate text-neutral-300" title={s.name}>{s.name}</span>
                <span className="text-sky-300">{s.value.toFixed(3)}</span>
              </div>
            ))}
          </div>
        </div>
      )}
    </div>
  )
}

function AnimationInspectorBlock({
  animation,
  primaryClass,
  onNavigateAsset,
}: {
  animation: NonNullable<AssetInspectResponse['animation']>
  primaryClass: string
  onNavigateAsset?: (path: string) => void
}) {
  const { t } = useLang()
  const isBlendSpace = primaryClass.includes('BlendSpace')
  const samplePoints = animation.segments.filter((s) => s.sampleX !== undefined && s.sampleX !== null)

  return (
    <div className="flex flex-col gap-2 rounded-lg bg-well p-2.5 text-[11px]">
      <div className="font-semibold text-neutral-200">{primaryClass}</div>
      <div className="grid grid-cols-2 gap-1.5 font-mono text-[10px]">
        {animation.duration !== undefined && animation.duration !== null && (
          <div className="rounded bg-card p-1.5">Duration: {animation.duration.toFixed(3)}s</div>
        )}
        {animation.frames !== undefined && animation.frames !== null && (
          <div className="rounded bg-card p-1.5">Frames: {num(animation.frames)} ({animation.fps ?? 30} fps)</div>
        )}
        {animation.boneCount !== undefined && animation.boneCount !== null && (
          <div className="rounded bg-card p-1.5">Tracks: {num(animation.boneCount)} bones</div>
        )}
        {animation.curveCount !== undefined && animation.curveCount !== null && (
          <div className="rounded bg-card p-1.5">Curves: {num(animation.curveCount)} ({animation.additive ?? 'none'})</div>
        )}
      </div>

      {isBlendSpace && samplePoints.length > 0 && (
        <BlendSpacePlot animation={animation} />
      )}

      {animation.segments.length > 0 && (
        <div className="flex flex-col gap-1">
          <span className="text-[10px] text-neutral-400">
            {isBlendSpace ? t('ตัวอย่าง Animation ที่เชื่อมอยู่', 'Sample Animations') : t('แทร็ก Animation ที่เชื่อมอยู่', 'Linked Animation Segments')} ({animation.segments.length})
          </span>
          <div className="flex max-h-44 flex-col gap-1 overflow-auto">
            {animation.segments.map((seg, i) => (
              <div key={i} className="flex items-center justify-between gap-1.5 rounded bg-card px-2 py-1 text-[10px]">
                <div className="flex min-w-0 flex-col">
                  <span className="truncate font-mono text-neutral-200">
                    {seg.animFilePath ? baseName(seg.animFilePath) : baseName(seg.animObjectPath ?? seg.slotOrGroup)}
                  </span>
                  <span className="text-neutral-500">
                    {seg.sampleX !== undefined && seg.sampleX !== null
                      ? `(${seg.sampleX.toFixed(1)}, ${(seg.sampleY ?? 0).toFixed(1)})`
                      : `${seg.slotOrGroup}${seg.sectionName ? ` · ${seg.sectionName}` : ''} · ${seg.startTime.toFixed(2)}s+${seg.length.toFixed(2)}s`}
                  </span>
                </div>
                {seg.animFilePath && onNavigateAsset && (
                  <Button onClick={() => onNavigateAsset(seg.animFilePath!)}>{t('ดู', 'Inspect')}</Button>
                )}
              </div>
            ))}
          </div>
        </div>
      )}
    </div>
  )
}

function BlendSpacePlot({ animation }: { animation: NonNullable<AssetInspectResponse['animation']> }) {
  const minX = animation.blendXMin ?? -1, maxX = animation.blendXMax ?? 1
  const minY = animation.blendYMin ?? -1, maxY = animation.blendYMax ?? 1
  const spanX = Math.max(maxX - minX, 1e-6)
  const spanY = Math.max(maxY - minY, 1e-6)
  return (
    <svg viewBox="0 0 260 95" className="w-full rounded bg-card">
      <line x1="12" y1="47" x2="248" y2="47" stroke="rgba(255,255,255,0.1)" />
      <line x1="130" y1="8" x2="130" y2="87" stroke="rgba(255,255,255,0.1)" />
      {animation.segments.map((s, idx) => {
        const x = 14 + (((s.sampleX ?? 0) - minX) / spanX) * 232
        const y = 85 - (((s.sampleY ?? 0) - minY) / spanY) * 75
        return (
          <circle key={idx} cx={x} cy={y} r={3.5} fill="#38bdf8">
            <title>{`${baseName(s.animFilePath ?? s.animObjectPath ?? '')} (${s.sampleX ?? 0}, ${s.sampleY ?? 0})`}</title>
          </circle>
        )
      })}
    </svg>
  )
}

function FontSpecimenPreview({
  fontResourcePath,
  sourceFilename,
  sampleText,
  onSampleChange,
}: {
  fontResourcePath: string
  sourceFilename?: string | null
  sampleText: string
  onSampleChange: (v: string) => void
}) {
  const { t } = useLang()
  const rawId = useId().replace(/[^a-zA-Z0-9]/g, '')
  const familyName = `DeducerPreviewFont_${rawId}`
  const [loaded, setLoaded] = useState(false)
  const [err, setErr] = useState('')

  useEffect(() => {
    let active = true
    let face: FontFace | null = null
    setLoaded(false)
    setErr('')
    try {
      face = new FontFace(familyName, `url("${url('font', { path: fontResourcePath })}")`)
      face.load().then((loadedFace) => {
        if (!active) return
        document.fonts.add(loadedFace)
        setLoaded(true)
      }).catch((e) => {
        if (active) setErr(e instanceof Error ? e.message : String(e))
      })
    } catch (e) {
      if (active) setErr(e instanceof Error ? e.message : String(e))
    }
    return () => {
      active = false
      if (face) document.fonts.delete(face)
    }
  }, [fontResourcePath, familyName])

  return (
    <div className="flex flex-col gap-2 rounded-lg bg-well p-2.5 text-[11px]">
      <div className="flex items-center justify-between">
        <span className="font-semibold text-neutral-200">{t('ตัวอย่างฟอนต์สด (Font Specimen)', 'Live Font Specimen')}</span>
        <Badge tone={err ? 'red' : loaded ? 'green' : 'blue'}>
          {err ? 'Failed' : loaded ? 'SFNT Loaded' : 'Loading…'}
        </Badge>
      </div>
      {sourceFilename && (
        <span className="truncate font-mono text-[10px] text-neutral-400" title={sourceFilename}>{sourceFilename}</span>
      )}
      {err ? <Note error>{err}</Note> : (
        <>
          <input
            value={sampleText}
            onChange={(e) => onSampleChange(e.target.value)}
            aria-label={t('ข้อความทดสอบฟอนต์', 'Font preview sample text')}
            className="rounded bg-card px-2 py-1 text-[11px] text-white outline-none focus:ring-1 focus:ring-white/25"
          />
          <div className="flex flex-col gap-1.5 rounded bg-card p-2.5 text-white" style={{ fontFamily: loaded ? `"${familyName}", sans-serif` : 'sans-serif' }}>
            <div className="text-lg leading-snug">{sampleText}</div>
            <div className="text-sm text-neutral-200">{sampleText}</div>
            <div className="text-xs text-neutral-400">ABCDEFGHIJKLMNOPQRSTUVWXYZ 0123456789 !@#$%</div>
          </div>
        </>
      )}
    </div>
  )
}

import { useState } from 'react'
import { ChevronLeft, ChevronRight, Sparkles, Languages, FileCode2, Volume2, ExternalLink } from 'lucide-react'
import { useLang } from '@/lib/lang'
import type {
  AssetNiagaraInfo,
  BgidDataInfo,
  IcuResourceInfo,
  LocMetaInfo,
  TextureArrayInfo,
  WwiseBankInfo,
} from '@/lib/api'

export function TextureArrayViewer({ path, info }: { path: string; info: TextureArrayInfo }) {
  const { t } = useLang()
  const [slice, setSlice] = useState(0)
  const maxSlice = Math.max(0, info.sliceCount - 1)

  return (
    <div className="space-y-2.5">
      <div className="flex flex-wrap items-center justify-between gap-2 rounded-lg border border-white/[.08] bg-white/[.02] px-3 py-2 text-xs">
        <div className="flex flex-wrap items-center gap-2 text-neutral-300">
          <span>{info.width}×{info.height}</span>
          <span>·</span>
          <span>{info.sliceCount} slices</span>
          <span>·</span>
          <span className="font-mono text-sky-300">{info.pixelFormat}</span>
          <span>·</span>
          <span>{info.mipCount} mips</span>
        </div>
        <div className="flex items-center gap-1.5">
          <button
            type="button"
            disabled={slice <= 0}
            onClick={() => setSlice((s) => Math.max(0, s - 1))}
            className="rounded border border-white/[.1] p-1 text-neutral-200 hover:bg-white/[.08] disabled:opacity-40"
          >
            <ChevronLeft className="size-3.5" />
          </button>
          <span className="font-mono text-xs px-1">
            {t('ชั้น', 'Slice')} {slice} / {maxSlice}
          </span>
          <button
            type="button"
            disabled={slice >= maxSlice}
            onClick={() => setSlice((s) => Math.min(maxSlice, s + 1))}
            className="rounded border border-white/[.1] p-1 text-neutral-200 hover:bg-white/[.08] disabled:opacity-40"
          >
            <ChevronRight className="size-3.5" />
          </button>
        </div>
      </div>

      {maxSlice > 0 && (
        <input
          type="range"
          min={0}
          max={maxSlice}
          value={slice}
          onChange={(e) => setSlice(Number(e.target.value))}
          className="w-full accent-sky-400"
        />
      )}

      <div className="flex items-center justify-center rounded-xl border border-white/[.08] bg-black/50 p-3 min-h-[200px]">
        <img
          src={`api/texture.png?path=${encodeURIComponent(path)}&slice=${slice}&maxSize=1024`}
          alt={`${path} slice ${slice}`}
          className="max-h-80 max-w-full object-contain rounded"
        />
      </div>
    </div>
  )
}

export function NiagaraViewer({
  info,
  onInspectAsset,
}: {
  info: AssetNiagaraInfo
  onInspectAsset?: (path: string) => void
}) {
  const { t } = useLang()
  return (
    <div className="space-y-3 text-xs">
      <div className="flex flex-wrap items-center gap-2">
        <span className="flex items-center gap-1 rounded bg-sky-500/15 border border-sky-400/30 px-2 py-0.5 text-sky-200">
          <Sparkles className="size-3.5" />
          {info.kind}
        </span>
        <span className="rounded bg-white/[.06] px-2 py-0.5 text-neutral-300">{info.emitters.length} emitters</span>
        <span className="rounded bg-white/[.06] px-2 py-0.5 text-neutral-300">{info.renderers.length} renderers</span>
        <span className="rounded bg-white/[.06] px-2 py-0.5 text-neutral-300">{info.scriptCount} scripts</span>
        <span className="rounded bg-white/[.06] px-2 py-0.5 text-neutral-300">{info.dataInterfaceCount} data interfaces</span>
      </div>

      {info.emitters.length > 0 && (
        <div className="space-y-1">
          <div className="text-[11px] text-neutral-400">{t('Emitters:', 'Emitters:')}</div>
          <div className="flex flex-wrap gap-1">
            {info.emitters.map((em) => (
              <span key={em} className="rounded border border-white/[.08] bg-white/[.03] px-2 py-0.5 font-mono text-neutral-200">{em}</span>
            ))}
          </div>
        </div>
      )}

      {info.renderers.length > 0 && (
        <div className="space-y-1.5">
          <div className="text-[11px] text-neutral-400">{t('Renderers และการเชื่อม Material / Mesh:', 'Renderers & Material/Mesh Bindings:')}</div>
          {info.renderers.map((r, i) => (
            <div key={i} className="rounded-lg border border-white/[.08] bg-white/[.02] p-2.5 space-y-1">
              <div className="flex items-center justify-between gap-2">
                <span className="font-semibold text-white">{r.name}</span>
                <span className="rounded bg-white/[.06] px-1.5 py-0.5 font-mono text-[10px] text-sky-300">{r.rendererType}</span>
              </div>
              {r.materialObjectPath && (
                <div className="flex items-center justify-between gap-2 text-[11px]">
                  <span className="truncate text-neutral-400">Mat: <span className="font-mono text-neutral-200">{r.materialObjectPath}</span></span>
                  {r.materialFilePath && onInspectAsset && (
                    <button type="button" onClick={() => onInspectAsset(r.materialFilePath!)}
                      className="flex items-center gap-1 shrink-0 text-sky-300 hover:underline">
                      <ExternalLink className="size-3" />{t('ดู 3D Material', 'Material 3D')}
                    </button>
                  )}
                </div>
              )}
              {r.meshObjectPath && (
                <div className="flex items-center justify-between gap-2 text-[11px]">
                  <span className="truncate text-neutral-400">Mesh: <span className="font-mono text-neutral-200">{r.meshObjectPath}</span></span>
                  {r.meshFilePath && onInspectAsset && (
                    <button type="button" onClick={() => onInspectAsset(r.meshFilePath!)}
                      className="flex items-center gap-1 shrink-0 text-sky-300 hover:underline">
                      <ExternalLink className="size-3" />{t('ดู StaticMesh', 'Mesh')}
                    </button>
                  )}
                </div>
              )}
            </div>
          ))}
        </div>
      )}
    </div>
  )
}

export function WwiseHircSection({ bank }: { bank: WwiseBankInfo }) {
  const { t } = useLang()
  if (!bank.hircTypeCounts?.length && !bank.hircObjects?.length) return null
  return (
    <div className="space-y-2 text-xs">
      <div className="flex items-center gap-1.5 font-medium text-neutral-200">
        <Volume2 className="size-3.5 text-sky-400" />
        {t('HIRC Hierarchy Breakdown:', 'HIRC Hierarchy Breakdown:')}
      </div>
      {bank.hircTypeCounts && (
        <div className="flex flex-wrap gap-1.5">
          {bank.hircTypeCounts.map((c) => (
            <span key={c.typeName} className="rounded bg-white/[.06] border border-white/[.08] px-2 py-0.5 text-[11px] text-neutral-200">
              {c.typeName}: <strong>{c.count}</strong>
            </span>
          ))}
        </div>
      )}
      {bank.hircObjects && bank.hircObjects.length > 0 && (
        <div className="max-h-40 overflow-y-auto rounded border border-white/[.06] bg-black/30 font-mono text-[11px] divide-y divide-white/[.04]">
          {bank.hircObjects.slice(0, 60).map((o, i) => (
            <div key={i} className="flex items-center justify-between px-2.5 py-1">
              <span className="text-sky-300">{o.typeName}</span>
              <span className="text-neutral-300">ID {o.objectId} · {o.sizeBytes} B</span>
            </div>
          ))}
        </div>
      )}
    </div>
  )
}

export function IcuResourceViewer({ info }: { info: IcuResourceInfo }) {
  return (
    <div className="rounded-lg border border-white/[.08] bg-white/[.02] p-3 space-y-1.5 text-xs">
      <div className="flex items-center gap-1.5 font-medium text-sky-200">
        <Languages className="size-3.5 text-sky-400" />
        ICU Binary Data ({info.dataFormat})
      </div>
      <div className="grid grid-cols-2 gap-1.5 text-[11px] font-mono text-neutral-300">
        <div>Valid Magic: {String(info.validMagic)}</div>
        <div>Endian: {info.isBigEndian ? 'Big-Endian' : 'Little-Endian'}</div>
        <div>Format Ver: {info.formatVersion}</div>
        <div>Data Ver: {info.dataVersion}</div>
        <div>Header Bytes: {info.headerSize}</div>
        <div>Payload Bytes: {info.payloadBytes.toLocaleString()}</div>
      </div>
      {info.copyrightNotice && (
        <div className="text-[11px] text-neutral-400 break-words pt-1">{info.copyrightNotice}</div>
      )}
    </div>
  )
}

export function LocMetaViewer({ info }: { info: LocMetaInfo }) {
  return (
    <div className="rounded-lg border border-white/[.08] bg-white/[.02] p-3 space-y-2 text-xs">
      <div className="flex items-center gap-1.5 font-medium text-sky-200">
        <Languages className="size-3.5 text-sky-400" />
        Unreal Localization Metadata (.locmeta v{info.version})
      </div>
      <div className="text-[11px] text-neutral-300 space-y-0.5 font-mono">
        <div>Native Culture: <span className="text-white">{info.nativeCulture}</span></div>
        <div>Native LocRes: <span className="text-white">{info.nativeLocRes}</span></div>
      </div>
      {info.compiledCultures.length > 0 && (
        <div className="flex flex-wrap gap-1 pt-1">
          {info.compiledCultures.map((c) => (
            <span key={c} className="rounded bg-white/[.06] px-2 py-0.5 font-mono text-[11px] text-neutral-200">{c}</span>
          ))}
        </div>
      )}
    </div>
  )
}

export function BgidDataViewer({ info }: { info: BgidDataInfo }) {
  return (
    <div className="rounded-lg border border-white/[.08] bg-white/[.02] p-3 space-y-2 text-xs">
      <div className="flex items-center gap-1.5 font-medium text-sky-200">
        <FileCode2 className="size-3.5 text-sky-400" />
        BGID Data Store (v{info.version})
      </div>
      <div className="text-[11px] font-mono text-neutral-300">
        Compressed: {info.compressedBytes.toLocaleString()} B → Inflated: {info.uncompressedBytes.toLocaleString()} B ({info.extractedStrings.length} strings)
      </div>
      <div className="max-h-48 overflow-y-auto rounded bg-black/40 p-2 font-mono text-[11px] text-neutral-200 space-y-0.5">
        {info.extractedStrings.map((s, i) => <div key={i} className="truncate">{s}</div>)}
      </div>
    </div>
  )
}

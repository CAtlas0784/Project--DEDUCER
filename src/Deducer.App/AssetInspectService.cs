using System.Text;
using System.Text.Json;
using Deducer.Core.Archives;
using Deducer.Core.Audio;
using Deducer.Core.Diagnostics;
using Deducer.Core.Pipeline;
using Deducer.Core.Scripts;
using Deducer.Media;

namespace Deducer.App;

internal sealed record AssetParentPackageRef(
    string Path,
    bool Mounted,
    AssetProvenanceSnapshot? Provenance);

internal sealed record AssetInspectResponse(
    string Path,
    string Ext,
    long SizeBytes,
    int PatchCount,
    AssetProvenanceSnapshot? Provenance,
    string PrimaryClass,
    string PreviewKind,
    IReadOnlyList<AssetExportSummary>? Exports = null,
    IReadOnlyList<CurveChannelData>? CurveChannels = null,
    AssetMaterialInfo? Material = null,
    AssetAnimationLink? Animation = null,
    AssetPhysicsInfo? Physics = null,
    AssetSkeletonInfo? Skeleton = null,
    IReadOnlyList<AssetAudioMediaRef>? AudioRefs = null,
    AssetWorldInfo? World = null,
    WwiseBankInfo? BankInfo = null,
    AssetParentPackageRef? ParentPackage = null,
    string? TexturePreviewPath = null,
    string? ModelPreviewPath = null,
    string? FontResourcePath = null,
    string? ReferencedSourceFilename = null,
    string? JsonText = null,
    string? TextPreview = null,
    string? HexDump = null,
    string? SyntaxError = null,
    int TotalChars = 0,
    bool Truncated = false,
    string? Note = null,
    string? PreviewCapability = null,
    LuaBytecodeInfo? LuaBytecode = null,
    IcuResourceInfo? IcuInfo = null,
    LocMetaInfo? LocMeta = null,
    BgidDataInfo? BgidData = null,
    TextureArrayInfo? TextureArray = null,
    AssetNiagaraInfo? Niagara = null);

internal sealed class AssetInspectService(PipelineOrchestrator orchestrator)
{
    private const int MaxCacheEntries = 64;
    private const int HexPreviewBytes = 4096;
    private const long MaxBulkHexReadBytes = 32L * 1024 * 1024;

    private readonly object _cacheGate = new();
    private readonly Dictionary<(string Path, int MaxChars), AssetInspectResponse> _cache = new();
    private readonly Queue<(string Path, int MaxChars)> _order = new();
    private GameLibrary? _cachedLibrary;

    public AssetInspectResponse Inspect(GameServices services, string rawPath, int maxChars = 65_000)
    {
        var path = rawPath.Replace('\\', '/').Trim();
        var clampedMax = Math.Clamp(maxChars, 1_000, 250_000);

        if (!services.Library.Files.TryGetValue(path, out var entry))
            throw new FileNotFoundException($"Mounted asset not found: {rawPath}");

        var key = (entry.Path.ToLowerInvariant(), clampedMax);
        lock (_cacheGate)
        {
            if (!ReferenceEquals(_cachedLibrary, services.Library))
            {
                _cache.Clear();
                _order.Clear();
                _cachedLibrary = services.Library;
            }
            else if (_cache.TryGetValue(key, out var cached))
            {
                return cached;
            }
        }

        var built = BuildResponse(services, entry, clampedMax);

        lock (_cacheGate)
        {
            if (ReferenceEquals(_cachedLibrary, services.Library) && !_cache.ContainsKey(key))
            {
                if (_cache.Count >= MaxCacheEntries && _order.TryDequeue(out var oldest))
                    _cache.Remove(oldest);
                _cache[key] = built;
                _order.Enqueue(key);
            }
        }

        return built;
    }

    public static (bool Valid, string MimeType) ValidateFontHeader(ReadOnlySpan<byte> bytes)
    {
        var (valid, _, mime) = FontHeaderValidator.Validate(bytes);
        return (valid, mime);
    }

    public static string FormatHexDump(ReadOnlySpan<byte> bytes, int maxBytes = HexPreviewBytes)
    {
        var count = Math.Min(bytes.Length, maxBytes);
        if (count == 0) return "(empty 0 bytes)";
        var sb = new StringBuilder(count * 4);
        for (var off = 0; off < count; off += 16)
        {
            var rowLen = Math.Min(16, count - off);
            sb.Append($"{off:X8}: ");
            for (var i = 0; i < 16; i++)
            {
                if (i < rowLen) sb.Append($"{bytes[off + i]:X2} ");
                else sb.Append("   ");
                if (i == 7) sb.Append(' ');
            }
            sb.Append(" |");
            for (var i = 0; i < rowLen; i++)
            {
                var b = bytes[off + i];
                sb.Append(b is >= 32 and <= 126 ? (char)b : '.');
            }
            sb.AppendLine("|");
        }
        if (bytes.Length > count)
            sb.Append($"... [{count:N0} of {bytes.Length:N0} bytes shown]");
        return sb.ToString();
    }

    private AssetInspectResponse BuildResponse(GameServices services, GameFileEntry entry, int maxChars)
    {
        var ext = entry.Ext.ToLowerInvariant();
        var size = entry.Latest.Info.Size;
        var patchCount = entry.Copies.Count;
        var provenance = orchestrator.DiagnoseAssetFull(entry.Path);

        if (ext is "uasset" or "umap")
        {
            var payload = services.Media.InspectAsset(entry.Path, maxChars);
            return new AssetInspectResponse(
                Path: entry.Path,
                Ext: ext,
                SizeBytes: size,
                PatchCount: patchCount,
                Provenance: provenance,
                PrimaryClass: payload.PrimaryClass,
                PreviewKind: payload.PreviewKind,
                Exports: payload.Exports,
                CurveChannels: payload.CurveChannels,
                Material: payload.Material,
                Animation: payload.Animation,
                Physics: payload.Physics,
                Skeleton: payload.Skeleton,
                AudioRefs: payload.AudioRefs,
                World: payload.World,
                TexturePreviewPath: payload.TexturePreviewPath,
                ModelPreviewPath: payload.ModelPreviewPath,
                FontResourcePath: payload.FontResourcePath,
                ReferencedSourceFilename: payload.ReferencedSourceFilename,
                JsonText: payload.JsonText,
                TotalChars: payload.TotalJsonChars,
                Truncated: payload.Truncated,
                Note: payload.Note,
                PreviewCapability: AssetCatalogClassifier.CapabilityForUObjectClass(payload.PrimaryClass),
                TextureArray: payload.TextureArray,
                Niagara: payload.Niagara);
        }

        if (ext is "ubulk" or "uptnl")
            return InspectBulkSidecar(services, entry, ext, size, patchCount, provenance, maxChars);

        if (ext == "bnk")
        {
            var raw = services.Library.GetCopy(entry.Path).Read();
            var bankInfo = WwiseBankReader.Parse(raw);
            return new AssetInspectResponse(
                Path: entry.Path,
                Ext: ext,
                SizeBytes: size,
                PatchCount: patchCount,
                Provenance: provenance,
                PrimaryClass: "WwiseSoundBank",
                PreviewKind: "wwiseBank",
                BankInfo: bankInfo,
                HexDump: FormatHexDump(raw, 512),
                Note: bankInfo.Warning,
                PreviewCapability: AssetCatalogClassifier.CapInteractiveAudio);
        }

        if (ext is "ufont" or "ttf" or "otf")
        {
            var raw = services.Library.GetCopy(entry.Path).Read();
            var (validFont, _) = ValidateFontHeader(raw);
            if (validFont)
            {
                return new AssetInspectResponse(
                    Path: entry.Path,
                    Ext: ext,
                    SizeBytes: size,
                    PatchCount: patchCount,
                    Provenance: provenance,
                    PrimaryClass: "FontResource",
                    PreviewKind: "font",
                    FontResourcePath: entry.Path);
            }

            return new AssetInspectResponse(
                Path: entry.Path,
                Ext: ext,
                SizeBytes: size,
                PatchCount: patchCount,
                Provenance: provenance,
                PrimaryClass: $"RawBinary (.{ext})",
                PreviewKind: "hexBinary",
                HexDump: FormatHexDump(raw),
                Note: "Font extension lacks valid TTF/OTF SFNT signature; displaying bounded hex inspection.");
        }

        if (ext == "wem")
        {
            return new AssetInspectResponse(
                Path: entry.Path,
                Ext: ext,
                SizeBytes: size,
                PatchCount: patchCount,
                Provenance: provenance,
                PrimaryClass: "WwiseAudioMedia",
                PreviewKind: "audio");
        }

        if (ext == "usm")
        {
            return new AssetInspectResponse(
                Path: entry.Path,
                Ext: ext,
                SizeBytes: size,
                PatchCount: patchCount,
                Provenance: provenance,
                PrimaryClass: "CriWareVideo",
                PreviewKind: "video");
        }

        if (ext is "png" or "svg" or "jpg" or "jpeg" or "webp")
        {
            return new AssetInspectResponse(
                Path: entry.Path,
                Ext: ext,
                SizeBytes: size,
                PatchCount: patchCount,
                Provenance: provenance,
                PrimaryClass: $"Image (.{ext})",
                PreviewKind: "image");
        }

        if (ext is "json" or "txt" or "ini" or "cfg" or "xml" or "csv" or "lua" or "md" or "tps" or "pem" or "uplugin" or "upluginmanifest" or "uproject" or "proto")
        {
            var raw = services.Library.GetCopy(entry.Path).Read();
            var decoded = Encoding.UTF8.GetString(raw);
            string? syntaxError = null;
            if (ext == "json")
            {
                try { using var _ = JsonDocument.Parse(decoded); }
                catch (JsonException jex) { syntaxError = jex.Message; }
            }
            var truncated = decoded.Length > maxChars;
            var snippet = truncated ? decoded[..maxChars] + "\n... [truncated]" : decoded;
            return new AssetInspectResponse(
                Path: entry.Path,
                Ext: ext,
                SizeBytes: size,
                PatchCount: patchCount,
                Provenance: provenance,
                PrimaryClass: syntaxError != null ? "MalformedJson" : ext.ToUpperInvariant(),
                PreviewKind: "text",
                TextPreview: snippet,
                SyntaxError: syntaxError,
                TotalChars: decoded.Length,
                Truncated: truncated,
                Note: syntaxError != null ? "Original game JSON contains a syntax error and cannot be parsed cleanly (kept marked Failed)." : null);
        }

        var binaryBytes = size <= MaxBulkHexReadBytes ? services.Library.GetCopy(entry.Path).Read() : [];
        if (ext == "luac")
        {
            var lua = binaryBytes.Length > 0 ? LuaBytecodeReader.Parse(binaryBytes, maxInstructionsReturned: 2500) : null;
            var isLua54 = lua is { IsValidLuaBytecode: true, IsSupportedLua54: true };
            return new AssetInspectResponse(
                Path: entry.Path,
                Ext: ext,
                SizeBytes: size,
                PatchCount: patchCount,
                Provenance: provenance,
                PrimaryClass: "LuaBytecode",
                PreviewKind: isLua54 ? "luaDisassembly" : "hexBinary",
                HexDump: size <= MaxBulkHexReadBytes ? FormatHexDump(binaryBytes, 1024) : null,
                Note: lua?.Error ?? "Read-only Lua 5.4 bytecode disassembly (prototype tree, instructions, constants, upvalues, locals). Original Lua source code cannot be decompiled.",
                PreviewCapability: AssetCatalogClassifier.CapDisassembly,
                LuaBytecode: lua);
        }

        if (ext is "res" or "brk" or "icu" or "nrm" or "cfu")
        {
            var icu = binaryBytes.Length > 0 ? IcuResourceReader.Parse(binaryBytes) : null;
            return new AssetInspectResponse(
                Path: entry.Path,
                Ext: ext,
                SizeBytes: size,
                PatchCount: patchCount,
                Provenance: provenance,
                PrimaryClass: "ICUResource",
                PreviewKind: icu is { ValidMagic: true } ? "icuResource" : "hexBinary",
                HexDump: size <= MaxBulkHexReadBytes ? FormatHexDump(binaryBytes, 512) : null,
                Note: icu?.Warning,
                PreviewCapability: AssetCatalogClassifier.CapStructuredMetadata,
                IcuInfo: icu);
        }

        if (ext == "locmeta")
        {
            var loc = binaryBytes.Length > 0 ? LocMetaReader.Parse(binaryBytes) : null;
            return new AssetInspectResponse(
                Path: entry.Path,
                Ext: ext,
                SizeBytes: size,
                PatchCount: patchCount,
                Provenance: provenance,
                PrimaryClass: "LocMeta",
                PreviewKind: loc is { ValidMagic: true } ? "locMeta" : "hexBinary",
                HexDump: size <= MaxBulkHexReadBytes ? FormatHexDump(binaryBytes, 512) : null,
                Note: loc?.Warning,
                PreviewCapability: AssetCatalogClassifier.CapStructuredMetadata,
                LocMeta: loc);
        }

        if (ext == "bgiddata")
        {
            var bg = binaryBytes.Length > 0 ? BgidDataReader.Parse(binaryBytes) : null;
            return new AssetInspectResponse(
                Path: entry.Path,
                Ext: ext,
                SizeBytes: size,
                PatchCount: patchCount,
                Provenance: provenance,
                PrimaryClass: "BgidData",
                PreviewKind: bg is { ValidMagic: true } ? "bgidData" : "hexBinary",
                HexDump: size <= MaxBulkHexReadBytes ? FormatHexDump(binaryBytes, 512) : null,
                Note: bg?.Warning,
                PreviewCapability: AssetCatalogClassifier.CapStructuredMetadata,
                BgidData: bg);
        }

        if (ext == "bin")
        {
            var vox = binaryBytes.Length > 0 ? UeVoxelVisibilityReader.Parse(binaryBytes) : null;
            if (vox is { ValidMagic: true })
            {
                return new AssetInspectResponse(
                    Path: entry.Path,
                    Ext: ext,
                    SizeBytes: size,
                    PatchCount: patchCount,
                    Provenance: provenance,
                    PrimaryClass: "UeVoxelVisibility",
                    PreviewKind: "json",
                    JsonText: JsonSerializer.Serialize(vox, new JsonSerializerOptions(JsonSerializerDefaults.Web) { WriteIndented = true }),
                    PreviewCapability: AssetCatalogClassifier.CapStructuredMetadata);
            }
            if (entry.Path.Contains("GlobalShaderCache", StringComparison.OrdinalIgnoreCase) && binaryBytes.Length > 0)
            {
                var gsc = UeShaderArchiveReader.ParseGlobalShaderCache(binaryBytes);
                if (gsc.ValidMagic)
                {
                    return new AssetInspectResponse(
                        Path: entry.Path,
                        Ext: ext,
                        SizeBytes: size,
                        PatchCount: patchCount,
                        Provenance: provenance,
                        PrimaryClass: "GlobalShaderCache",
                        PreviewKind: "json",
                        JsonText: JsonSerializer.Serialize(gsc, new JsonSerializerOptions(JsonSerializerDefaults.Web) { WriteIndented = true }),
                        PreviewCapability: AssetCatalogClassifier.CapStructuredMetadata);
                }
            }
        }

        if (ext == "ushaderbytecode" && binaryBytes.Length > 0)
        {
            var sa = UeShaderArchiveReader.ParseShaderArchive(binaryBytes);
            if (sa.ValidMagic)
            {
                return new AssetInspectResponse(
                    Path: entry.Path,
                    Ext: ext,
                    SizeBytes: size,
                    PatchCount: patchCount,
                    Provenance: provenance,
                    PrimaryClass: "ShaderArchive",
                    PreviewKind: "json",
                    JsonText: JsonSerializer.Serialize(sa, new JsonSerializerOptions(JsonSerializerDefaults.Web) { WriteIndented = true }),
                    PreviewCapability: AssetCatalogClassifier.CapStructuredMetadata);
            }
        }

        if (ext == "upipelinecache" && binaryBytes.Length > 0)
        {
            var pso = UePipelineCacheReader.Parse(binaryBytes);
            if (pso.ValidMagic)
            {
                return new AssetInspectResponse(
                    Path: entry.Path,
                    Ext: ext,
                    SizeBytes: size,
                    PatchCount: patchCount,
                    Provenance: provenance,
                    PrimaryClass: "PipelineStateCache",
                    PreviewKind: "json",
                    JsonText: JsonSerializer.Serialize(pso, new JsonSerializerOptions(JsonSerializerDefaults.Web) { WriteIndented = true }),
                    PreviewCapability: AssetCatalogClassifier.CapStructuredMetadata);
            }
        }

        if (ext == "tmp" && binaryBytes.Length > 0)
        {
            var tmpPkg = UePackageHeaderReader.Parse(binaryBytes);
            if (tmpPkg.ValidMagic)
            {
                return new AssetInspectResponse(
                    Path: entry.Path,
                    Ext: ext,
                    SizeBytes: size,
                    PatchCount: patchCount,
                    Provenance: provenance,
                    PrimaryClass: "UePackageTmp",
                    PreviewKind: "json",
                    JsonText: JsonSerializer.Serialize(tmpPkg, new JsonSerializerOptions(JsonSerializerDefaults.Web) { WriteIndented = true }),
                    PreviewCapability: AssetCatalogClassifier.CapStructuredMetadata);
            }
        }

        var cls = AssetCatalogClassifier.Classify(entry.Path, "Other", ext, "");
        return new AssetInspectResponse(
            Path: entry.Path,
            Ext: ext,
            SizeBytes: size,
            PatchCount: patchCount,
            Provenance: provenance,
            PrimaryClass: cls.PrimaryClass,
            PreviewKind: "hexBinary",
            HexDump: size <= MaxBulkHexReadBytes ? FormatHexDump(binaryBytes) : null,
            Note: "Raw binary container/sidecar without a dedicated parser — showing bounded hex inspection.",
            PreviewCapability: cls.PreviewCapability);
    }

    private AssetInspectResponse InspectBulkSidecar(
        GameServices services,
        GameFileEntry entry,
        string ext,
        long size,
        int patchCount,
        AssetProvenanceSnapshot provenance,
        int maxChars)
    {
        var parentCandidates = AssetCatalogClassifier.TryParentPackagePaths(entry.Path);
        var parentPath = parentCandidates.FirstOrDefault(p => services.Library.Files.ContainsKey(p)) ?? parentCandidates.FirstOrDefault();
        string? hexDump = null;
        if (size <= MaxBulkHexReadBytes)
        {
            var raw = services.Library.GetCopy(entry.Path).Read();
            hexDump = FormatHexDump(raw, 1024);
        }

        if (parentPath != null && services.Library.Files.TryGetValue(parentPath, out var parentEntry))
        {
            var parentProv = orchestrator.DiagnoseAssetFull(parentEntry.Path);
            var parentPayload = services.Media.InspectAsset(parentEntry.Path, maxChars);
            var kind = parentPayload.TexturePreviewPath != null ? "bulkTexture"
                : parentPayload.ModelPreviewPath != null ? "bulkModel"
                : "bulkParent";
            return new AssetInspectResponse(
                Path: entry.Path,
                Ext: ext,
                SizeBytes: size,
                PatchCount: patchCount,
                Provenance: provenance,
                PrimaryClass: $"BulkStreamBuffer -> {parentPayload.PrimaryClass}",
                PreviewKind: kind,
                Exports: parentPayload.Exports,
                Material: parentPayload.Material,
                Animation: parentPayload.Animation,
                ParentPackage: new AssetParentPackageRef(parentEntry.Path, Mounted: true, Provenance: parentProv),
                TexturePreviewPath: parentPayload.TexturePreviewPath,
                ModelPreviewPath: parentPayload.ModelPreviewPath,
                JsonText: parentPayload.JsonText,
                HexDump: hexDump,
                TotalChars: parentPayload.TotalJsonChars,
                Truncated: parentPayload.Truncated,
                Note: $"Streaming mip/LOD buffer linked to mounted parent {Path.GetFileName(parentEntry.Path)} ({parentPayload.PrimaryClass}).");
        }

        var missingParentProv = parentPath != null ? orchestrator.DiagnoseAssetFull(parentPath) : null;
        return new AssetInspectResponse(
            Path: entry.Path,
            Ext: ext,
            SizeBytes: size,
            PatchCount: patchCount,
            Provenance: provenance,
            PrimaryClass: "BulkStreamBuffer",
            PreviewKind: "hexBinary",
            ParentPackage: parentPath != null ? new AssetParentPackageRef(parentPath, Mounted: false, Provenance: missingParentProv) : null,
            HexDump: hexDump,
            Note: parentPath != null
                ? $"Streaming bulk payload whose parent package ({parentPath}) is {(missingParentProv?.ExtractionStatus.ToString() ?? "not mounted")}."
                : "Standalone streaming bulk payload without a linked .uasset header.");
    }
}

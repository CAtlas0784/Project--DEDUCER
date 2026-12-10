using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;
using Deducer.Core.Archives;
using Deducer.Core.Audio;
using Deducer.Core.Config;
using Deducer.Core.Diagnostics;
using Deducer.Core.Protocol;
using Deducer.Core.Scripts;
using Deducer.Core.Security;
using Deducer.Core.Tables;
using Deducer.Core.Video;

namespace Deducer.Core.Pipeline;

public sealed record MediaUassetConversion(
    bool Supported,
    string Category,
    string Format,
    string RelativeSuffix,
    byte[]? Bytes,
    string? Reason = null);

public sealed record ExtractionOutcome(
    bool Success,
    ExtractedAssetRecord? Record,
    UnsupportedExtractionItem? Unsupported,
    FailedExtractionItem? Failure,
    bool IsDiskFull,
    LinkedSidecarItem? Sidecar = null);

public interface IMediaConverterBridge
{
    bool IsTextureAsset(string path);
    bool IsModelAsset(string path);
    byte[] ConvertTexturePng(string path);
    byte[] ConvertModelGlb(string path);
    MediaUassetConversion? ConvertUasset(string path) => null;
    MediaUassetConversion? ConvertUmap(string path) => null;
}

public sealed class ExtractionService
{
    public const int CurrentExtractorVersion = 2;
    private const int MaxAttempts = 3;
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web)
    {
        WriteIndented = true,
        Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
    };
    private static readonly JsonSerializerOptions CompactJson = new(JsonSerializerDefaults.Web)
    {
        WriteIndented = false,
        Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
    };

    public static string ExtractedRoot(string outputDir, string gameDir, string build)
    {
        if (!string.IsNullOrEmpty(gameDir))
            PathGuard.RequireOutside(outputDir, gameDir, "output_dir");
        var safeBuild = string.IsNullOrWhiteSpace(build) ? "unassociated" : SanitizeSegment(build);
        return PathGuard.Resolve(outputDir, $"Library/SilverPalace/{safeBuild}/Extracted");
    }

    public static string RelativeCategoryFolder(string gamePath)
    {
        if (gamePath.Contains("/ArtRes/", StringComparison.OrdinalIgnoreCase) ||
            gamePath.EndsWith(".uasset", StringComparison.OrdinalIgnoreCase) && gamePath.Contains("/CharRes/", StringComparison.OrdinalIgnoreCase))
            return "ArtRes";
        if (gamePath.Contains("/Audio/", StringComparison.OrdinalIgnoreCase) ||
            gamePath.EndsWith(".wem", StringComparison.OrdinalIgnoreCase))
            return "Audio";
        if (gamePath.Contains("/Movies", StringComparison.OrdinalIgnoreCase) ||
            gamePath.EndsWith(".usm", StringComparison.OrdinalIgnoreCase))
            return "Video";
        if (gamePath.EndsWith(".data", StringComparison.OrdinalIgnoreCase))
            return "Tables";
        if (gamePath.EndsWith(".proto", StringComparison.OrdinalIgnoreCase))
            return "Protocol";
        return "Other";
    }

    public static string FingerprintOf(GameFileEntry entry) =>
        $"{entry.Latest.Patch}|{entry.Latest.Info.Size}|{entry.Latest.Info.Archive}";

    public static string SourceContainerStemOf(GameFileEntry entry) =>
        !string.IsNullOrWhiteSpace(entry.Latest.Info.ArchivePath)
            ? Path.ChangeExtension(entry.Latest.Info.ArchivePath, null)
            : Path.GetFileNameWithoutExtension(entry.Latest.Info.Archive);

    public IReadOnlyList<GameFileEntry> PlanEntries(GameLibrary library, ExtractScope scope)
    {
        if (scope == ExtractScope.Core)
        {
            return library.Sorted
                .Where(f => f.Ext is "data" or "proto")
                .ToArray();
        }
        return library.Sorted.ToArray();
    }

    public ExtractionOutcome ExtractAndVerifyOne(
        GameFileEntry entry,
        string extractedRoot,
        string gameDir,
        GameLibrary library,
        TableService tables,
        ProtocolService protocol,
        VideoService videos,
        WemDecoder? wemDecoder,
        IMediaConverterBridge? media,
        IReadOnlyList<ArchiveKey> secrets,
        int previousAttempts = 0)
    {
        var fp = FingerprintOf(entry);
        var folderCategory = RelativeCategoryFolder(entry.Path);
        var sourceContainer = SourceContainerStemOf(entry);
        var attempt = previousAttempts + 1;

        try
        {
            if (entry.Ext is "ubulk" or "uptnl")
            {
                foreach (var parentCandidate in AssetCatalogClassifier.TryParentPackagePaths(entry.Path))
                {
                    if (library.Files.TryGetValue(parentCandidate, out var parentEntry))
                    {
                        var sidecar = new LinkedSidecarItem(
                            SourcePath: entry.Path,
                            ParentPackagePath: parentEntry.Path,
                            ParentKind: parentEntry.Ext.ToLowerInvariant(),
                            SizeBytes: entry.Latest.Info.Size,
                            SourceFingerprint: fp,
                            RecordedAt: DateTimeOffset.UtcNow,
                            SourceContainerPath: sourceContainer);
                        return new ExtractionOutcome(Success: true, Record: null, Unsupported: null, Failure: null, IsDiskFull: false, Sidecar: sidecar);
                    }
                }
            }

            var prod = ProduceOutput(entry, folderCategory, library, tables, videos, wemDecoder, media);
            if (!prod.Supported)
            {
                return new ExtractionOutcome(
                    Success: false,
                    Record: null,
                    Unsupported: new UnsupportedExtractionItem(
                        SourcePath: entry.Path,
                        Category: prod.Category,
                        Format: prod.Format,
                        SizeBytes: entry.Latest.Info.Size,
                        SourceFingerprint: fp,
                        Reason: SecretRedactor.Redact(prod.Reason ?? "Unsupported binary/asset format", secrets),
                        RecordedAt: DateTimeOffset.UtcNow,
                        SourceContainerPath: sourceContainer),
                    Failure: null,
                    IsDiskFull: false);
            }

            var verify = OutputVerifier.WriteAndVerifyAtomic(extractedRoot, gameDir, prod.RelPath!, prod.Bytes!, prod.Format, prod.ExpectedRawSize);
            if (!verify.Success)
            {
                return new ExtractionOutcome(
                    Success: false,
                    Record: null,
                    Unsupported: null,
                    Failure: new FailedExtractionItem(
                        entry.Path, prod.Format, SecretRedactor.Redact(verify.Error ?? verify.Reason, secrets), attempt, DateTimeOffset.UtcNow, sourceContainer),
                    IsDiskFull: verify.IsDiskFull);
            }

            var fullOut = PathGuard.Resolve(extractedRoot, prod.RelPath!);
            var record = new ExtractedAssetRecord(
                SourcePath: entry.Path,
                OutputPath: prod.RelPath!.Replace('\\', '/'),
                FullOutputPath: fullOut,
                Category: prod.Category,
                Format: prod.Format,
                SizeBytes: verify.SizeBytes,
                Sha256: verify.Sha256,
                SourceFingerprint: fp,
                Status: verify.Status,
                VerificationReason: verify.Reason,
                ExtractedAt: DateTimeOffset.UtcNow,
                Attempts: attempt,
                SourceContainerPath: sourceContainer);
            return new ExtractionOutcome(Success: true, Record: record, Unsupported: null, Failure: null, IsDiskFull: false);
        }
        catch (IOException ioEx) when (OutputVerifier.IsDiskFull(ioEx))
        {
            return new ExtractionOutcome(
                Success: false,
                Record: null,
                Unsupported: null,
                Failure: new FailedExtractionItem(
                    entry.Path, entry.Ext, SecretRedactor.Redact($"{ioEx.GetType().Name}: {ioEx.Message}", secrets), attempt, DateTimeOffset.UtcNow, sourceContainer),
                IsDiskFull: true);
        }
        catch (Exception e)
        {
            return new ExtractionOutcome(
                Success: false,
                Record: null,
                Unsupported: null,
                Failure: new FailedExtractionItem(
                    entry.Path, entry.Ext, SecretRedactor.Redact($"{e.GetType().Name}: {e.Message}", secrets), attempt, DateTimeOffset.UtcNow, sourceContainer),
                IsDiskFull: false);
        }
    }

    public ExtractedAssetRecord? ExtractProtocolCommandsIndex(
        string extractedRoot,
        string gameDir,
        ProtocolService protocol)
    {
        if (protocol.AllCommands.Count == 0) return null;
        var bytes = JsonSerializer.SerializeToUtf8Bytes(protocol.AllCommands, Json);
        const string rel = "Protocol/cmd_id.json";
        var verify = OutputVerifier.WriteAndVerifyAtomic(extractedRoot, gameDir, rel, bytes, "json");
        if (!verify.Success) return null;
        return new ExtractedAssetRecord(
            SourcePath: "Protocol/cmd_id.json",
            OutputPath: rel,
            FullOutputPath: PathGuard.Resolve(extractedRoot, rel),
            Category: "Protocol",
            Format: "json",
            SizeBytes: verify.SizeBytes,
            Sha256: verify.Sha256,
            SourceFingerprint: $"cmds:{protocol.AllCommands.Count}",
            Status: verify.Status,
            VerificationReason: verify.Reason,
            ExtractedAt: DateTimeOffset.UtcNow,
            Attempts: 1);
    }

    public static bool CanRetry(FailedExtractionItem item) => item.Attempts < MaxAttempts;

    private readonly record struct ProducedAsset(
        bool Supported,
        string Category,
        string? RelPath,
        string Format,
        byte[]? Bytes,
        long? ExpectedRawSize,
        string? Reason = null);

    private static ProducedAsset ProduceOutput(
        GameFileEntry entry,
        string folderCategory,
        GameLibrary library,
        TableService tables,
        VideoService videos,
        WemDecoder? wemDecoder,
        IMediaConverterBridge? media)
    {
        var cleanRel = entry.Path.TrimStart('/');
        switch (entry.Ext)
        {
            case "data":
                var decoded = tables.Load(entry.Path);
                return new ProducedAsset(true, "Tables", $"{folderCategory}/{cleanRel}.json", "json", JsonSerializer.SerializeToUtf8Bytes(decoded, Json), null);

            case "proto":
                return new ProducedAsset(true, "Protocol", $"{folderCategory}/{cleanRel}", "proto", library.Read(entry.Path), null);

            case "locres":
            {
                var rawLoc = library.Read(entry.Path);
                using var ar = new CUE4Parse.UE4.Readers.FByteArchive(entry.Path, rawLoc, library.Provider.Versions);
                var loc = new CUE4Parse.UE4.Localization.FTextLocalizationResource(ar);
                var plain = loc.Entries
                    .GroupBy(ns => ns.Key.Str ?? "", StringComparer.Ordinal)
                    .ToDictionary(
                        ns => ns.Key,
                        ns => ns.SelectMany(x => x.Value)
                            .GroupBy(e => e.Key.Str ?? "", StringComparer.Ordinal)
                            .ToDictionary(e => e.Key, e => e.First().Value.LocalizedString));
                return new ProducedAsset(true, "Localization", $"{folderCategory}/{cleanRel}.json", "json", JsonSerializer.SerializeToUtf8Bytes(plain, Json), null);
            }

            case "json" or "uplugin" or "upluginmanifest" or "uproject":
            {
                var jsonBytes = library.Read(entry.Path);
                if (jsonBytes.Length == 0)
                    return new ProducedAsset(false, "Text", null, entry.Ext, null, null, "Empty 0-byte JSON/manifest file");
                return new ProducedAsset(true, "Tables", $"{folderCategory}/{cleanRel}", "json", jsonBytes, null);
            }

            case "png":
                return new ProducedAsset(true, "Textures", $"{folderCategory}/{cleanRel}", "png", library.Read(entry.Path), null);

            case "svg":
                return new ProducedAsset(true, "Textures", $"{folderCategory}/{cleanRel}", "svg", library.Read(entry.Path), null);

            case "usm":
                try
                {
                    return new ProducedAsset(true, "Video", $"{folderCategory}/{cleanRel}.webm", "webm", videos.Webm(entry.Path), null);
                }
                catch (VideoEncryptedException)
                {
                    return new ProducedAsset(false, "Video", null, "usm", null, null, "Encrypted Criware USM video stream (no playback key)");
                }

            case "wem":
                if (wemDecoder is { Available: true })
                {
                    var wav = wemDecoder.DecodeUncached(() => library.Read(entry.Path));
                    return new ProducedAsset(true, "Audio", $"{folderCategory}/{cleanRel}.wav", "wav", wav, null);
                }
                return new ProducedAsset(false, "Audio", null, "wem", null, null, "Audio decoder (vgmstream-cli.exe) not configured");

            case "uasset":
                if (media == null)
                    return new ProducedAsset(false, "EngineAsset", null, "uasset", null, null, "Media converter bridge unavailable");
                try
                {
                    var converted = media.ConvertUasset(entry.Path);
                    if (converted != null)
                    {
                        if (converted.Supported && converted.Bytes != null)
                        {
                            return new ProducedAsset(true, converted.Category, $"{folderCategory}/{cleanRel}{converted.RelativeSuffix}",
                                converted.Format, converted.Bytes, null);
                        }
                        return new ProducedAsset(false, converted.Category, null, converted.Format, null, null,
                            converted.Reason ?? "Unsupported Unreal asset class");
                    }

                    if (media.IsTextureAsset(entry.Path))
                        return new ProducedAsset(true, "Textures", $"{folderCategory}/{cleanRel}.png", "png", media.ConvertTexturePng(entry.Path), null);
                    if (media.IsModelAsset(entry.Path))
                        return new ProducedAsset(true, "Models", $"{folderCategory}/{cleanRel}.glb", "glb", media.ConvertModelGlb(entry.Path), null);
                    return new ProducedAsset(false, "EngineAsset", null, "uasset", null, null, "Unsupported Unreal asset class");
                }
                catch (InvalidDataException ex)
                {
                    return new ProducedAsset(false, "EngineAsset", null, "uasset", null, null, ex.Message);
                }

            case "umap":
                if (media == null)
                    return new ProducedAsset(false, "Worlds", null, "umap", null, null, "Media converter bridge unavailable");
                try
                {
                    var convertedMap = media.ConvertUmap(entry.Path);
                    if (convertedMap is { Supported: true, Bytes: not null })
                    {
                        return new ProducedAsset(true, convertedMap.Category, $"{folderCategory}/{cleanRel}{convertedMap.RelativeSuffix}",
                            convertedMap.Format, convertedMap.Bytes, null);
                    }
                    return new ProducedAsset(false, "Worlds", null, "umap", null, null,
                        convertedMap?.Reason ?? "Unreal world/level map package (structural world export unsupported)");
                }
                catch (InvalidDataException ex)
                {
                    return new ProducedAsset(false, "Worlds", null, "umap", null, null, ex.Message);
                }

            case "bnk":
            {
                var bnkRaw = library.Read(entry.Path);
                var bnkInfo = WwiseBankReader.Parse(bnkRaw);
                if (bnkInfo.Chunks.Count > 0)
                    return new ProducedAsset(true, "Audio", $"{folderCategory}/{cleanRel}.json", "json", JsonSerializer.SerializeToUtf8Bytes(bnkInfo, CompactJson), null);
                return new ProducedAsset(false, "Audio", null, "bnk", null, null, bnkInfo.Warning ?? "Wwise soundbank container (no valid RIFF chunks)");
            }

            case "luac":
            {
                var luaRaw = library.Read(entry.Path);
                var luaInfo = LuaBytecodeReader.Parse(luaRaw, maxInstructionsReturned: 10_000);
                if (luaInfo is { IsValidLuaBytecode: true, IsSupportedLua54: true, Error: null })
                    return new ProducedAsset(true, "Scripts", $"{folderCategory}/{cleanRel}.json", "json", JsonSerializer.SerializeToUtf8Bytes(luaInfo, CompactJson), null);
                return new ProducedAsset(false, "Scripts", null, "luac", null, null, luaInfo.Error ?? $"Compiled {luaInfo.VersionLabel} bytecode (decompilation unsupported)");
            }

            case "ufont" or "ttf" or "otf":
            {
                var fontRaw = library.Read(entry.Path);
                var (validFont, fontFmt, _) = FontHeaderValidator.Validate(fontRaw);
                if (validFont)
                {
                    var outRel = entry.Ext == "ufont" ? $"{folderCategory}/{cleanRel}.{fontFmt}" : $"{folderCategory}/{cleanRel}";
                    return new ProducedAsset(true, "Fonts", outRel, fontFmt, fontRaw, null);
                }
                return new ProducedAsset(false, "Fonts", null, entry.Ext, null, null, "Font file lacks valid TTF/OTF SFNT header");
            }

            case "res" or "brk" or "icu" or "nrm" or "cfu":
            {
                var icuRaw = library.Read(entry.Path);
                var icuInfo = IcuResourceReader.Parse(icuRaw);
                if (icuInfo.ValidMagic)
                    return new ProducedAsset(true, "Localization", $"{folderCategory}/{cleanRel}.json", "json", JsonSerializer.SerializeToUtf8Bytes(icuInfo, CompactJson), null);
                return new ProducedAsset(false, "Binary", null, entry.Ext, null, null, icuInfo.Warning ?? "Invalid ICU resource header");
            }

            case "locmeta":
            {
                var locMetaRaw = library.Read(entry.Path);
                var locMeta = LocMetaReader.Parse(locMetaRaw);
                if (locMeta.ValidMagic)
                    return new ProducedAsset(true, "Localization", $"{folderCategory}/{cleanRel}.json", "json", JsonSerializer.SerializeToUtf8Bytes(locMeta, CompactJson), null);
                return new ProducedAsset(false, "Localization", null, "locmeta", null, null, locMeta.Warning ?? "Invalid FLocMeta header");
            }

            case "bgiddata":
            {
                var bgRaw = library.Read(entry.Path);
                var bgInfo = BgidDataReader.Parse(bgRaw);
                if (bgInfo.ValidMagic)
                    return new ProducedAsset(true, "Tables", $"{folderCategory}/{cleanRel}.json", "json", JsonSerializer.SerializeToUtf8Bytes(bgInfo, CompactJson), null);
                return new ProducedAsset(false, "Tables", null, "bgiddata", null, null, bgInfo.Warning ?? "Invalid BGIDSUB header");
            }

            case "bin":
            {
                var binRaw = library.Read(entry.Path);
                var vox = UeVoxelVisibilityReader.Parse(binRaw);
                if (vox.ValidMagic)
                    return new ProducedAsset(true, "Worlds", $"{folderCategory}/{cleanRel}.json", "json", JsonSerializer.SerializeToUtf8Bytes(vox, CompactJson), null);
                if (entry.Path.Contains("GlobalShaderCache", StringComparison.OrdinalIgnoreCase))
                {
                    var gsc = UeShaderArchiveReader.ParseGlobalShaderCache(binRaw);
                    if (gsc.ValidMagic)
                        return new ProducedAsset(true, "Shaders", $"{folderCategory}/{cleanRel}.json", "json", JsonSerializer.SerializeToUtf8Bytes(gsc, CompactJson), null);
                }
                return new ProducedAsset(false, "Binary", null, "bin", null, null, "Unsupported raw binary format (.bin)");
            }

            case "ushaderbytecode":
            {
                var saRaw = library.Read(entry.Path);
                var saInfo = UeShaderArchiveReader.ParseShaderArchive(saRaw);
                if (saInfo.ValidMagic)
                    return new ProducedAsset(true, "Shaders", $"{folderCategory}/{cleanRel}.json", "json", JsonSerializer.SerializeToUtf8Bytes(saInfo, CompactJson), null);
                return new ProducedAsset(false, "Shaders", null, "ushaderbytecode", null, null, saInfo.Warning ?? "Compiled shader pipeline cache binary (unsupported)");
            }

            case "upipelinecache":
            {
                var psoRaw = library.Read(entry.Path);
                var psoInfo = UePipelineCacheReader.Parse(psoRaw);
                if (psoInfo.ValidMagic)
                    return new ProducedAsset(true, "Shaders", $"{folderCategory}/{cleanRel}.json", "json", JsonSerializer.SerializeToUtf8Bytes(psoInfo, CompactJson), null);
                return new ProducedAsset(false, "Shaders", null, "upipelinecache", null, null, psoInfo.Warning ?? "Compiled shader pipeline cache binary (unsupported)");
            }

            case "tmp":
            {
                var tmpRaw = library.Read(entry.Path);
                var tmpInfo = UePackageHeaderReader.Parse(tmpRaw);
                if (tmpInfo.ValidMagic)
                    return new ProducedAsset(true, "EngineAsset", $"{folderCategory}/{cleanRel}.json", "json", JsonSerializer.SerializeToUtf8Bytes(tmpInfo, CompactJson), null);
                return new ProducedAsset(false, "Binary", null, "tmp", null, null, tmpInfo.Warning ?? "Unsupported raw binary format (.tmp)");
            }

            case "txt" or "ini" or "cfg" or "csv" or "md" or "xml" or "tps" or "pem" or "lua":
            {
                var txtBytes = library.Read(entry.Path);
                return new ProducedAsset(true, "Text", $"{folderCategory}/{cleanRel}", "text", txtBytes, txtBytes.Length);
            }

            default:
                return new ProducedAsset(false, UnsupportedCategoryFor(entry.Ext), null,
                    string.IsNullOrEmpty(entry.Ext) ? "(none)" : entry.Ext,
                    null, null, UnsupportedReasonFor(entry.Ext));
        }
    }

    private static string UnsupportedCategoryFor(string ext) => ext switch
    {
        "ubulk" or "umap" => "EngineAsset",
        "bnk" => "Audio",
        "luac" => "Scripts",
        "locmeta" => "Localization",
        "ushaderbytecode" or "upipelinecache" => "Shaders",
        "ttf" or "ufont" => "Fonts",
        _ => "Binary",
    };

    private static string UnsupportedReasonFor(string ext) => ext switch
    {
        "ubulk" => "Bulk mip/mesh streaming buffer (decoded through parent .uasset)",
        "umap" => "Unreal world/level map package (structural world export unsupported)",
        "bnk" => "Wwise soundbank container (audio streams decoded from .wem files)",
        "luac" => "Compiled Lua bytecode (decompilation unsupported)",
        "ushaderbytecode" or "upipelinecache" => "Compiled shader pipeline cache binary (unsupported)",
        "locmeta" => "Localization metadata manifest (strings extracted from .locres)",
        _ => $"Unsupported raw binary format (.{(string.IsNullOrEmpty(ext) ? "none" : ext)})",
    };

    private static string SanitizeSegment(string s) =>
        string.Concat(s.Select(c => Path.GetInvalidFileNameChars().Contains(c) || c is '/' or '\\' ? '_' : c));
}

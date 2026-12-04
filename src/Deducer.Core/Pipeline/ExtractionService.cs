using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;
using Deducer.Core.Archives;
using Deducer.Core.Audio;
using Deducer.Core.Config;
using Deducer.Core.Protocol;
using Deducer.Core.Security;
using Deducer.Core.Tables;
using Deducer.Core.Video;

namespace Deducer.Core.Pipeline;

public interface IMediaConverterBridge
{
    bool IsTextureAsset(string path);
    bool IsModelAsset(string path);
    byte[] ConvertTexturePng(string path);
    byte[] ConvertModelGlb(string path);
}

public sealed class ExtractionService
{
    private const int MaxAttempts = 3;
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web)
    {
        WriteIndented = true,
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

    public (bool Success, ExtractedAssetRecord? Record, FailedExtractionItem? Failure) ExtractAndVerifyOne(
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
        var category = RelativeCategoryFolder(entry.Path);
        var attempt = previousAttempts + 1;

        try
        {
            var (relOut, format, bytes, expectedRawSize) = ProduceOutput(
                entry, fp, category, library, tables, videos, wemDecoder, media);

            var verify = OutputVerifier.WriteAndVerifyAtomic(extractedRoot, gameDir, relOut, bytes, format, expectedRawSize);
            if (!verify.Success)
            {
                return (false, null, new FailedExtractionItem(
                    entry.Path, format, SecretRedactor.Redact(verify.Error ?? verify.Reason, secrets), attempt, DateTimeOffset.UtcNow));
            }

            var fullOut = PathGuard.Resolve(extractedRoot, relOut);
            var record = new ExtractedAssetRecord(
                SourcePath: entry.Path,
                OutputPath: relOut,
                FullOutputPath: fullOut,
                Category: category,
                Format: format,
                SizeBytes: verify.SizeBytes,
                Sha256: verify.Sha256,
                SourceFingerprint: fp,
                Status: verify.Status,
                VerificationReason: verify.Reason,
                ExtractedAt: DateTimeOffset.UtcNow,
                Attempts: attempt);
            return (true, record, null);
        }
        catch (Exception e)
        {
            return (false, null, new FailedExtractionItem(
                entry.Path, entry.Ext, SecretRedactor.Redact($"{e.GetType().Name}: {e.Message}", secrets), attempt, DateTimeOffset.UtcNow));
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

    private static (string RelPath, string Format, byte[] Bytes, long? ExpectedRawSize) ProduceOutput(
        GameFileEntry entry,
        string fp,
        string category,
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
                return ($"{category}/{cleanRel}.json", "json", JsonSerializer.SerializeToUtf8Bytes(decoded, Json), null);

            case "proto":
                return ($"{category}/{cleanRel}", "proto", library.Read(entry.Path), null);

            case "usm":
                try
                {
                    return ($"{category}/{cleanRel}.webm", "webm", videos.Webm(entry.Path), null);
                }
                catch (VideoEncryptedException)
                {
                    var rawUsm = library.Read(entry.Path);
                    return ($"{category}/{cleanRel}", "raw", rawUsm, entry.Latest.Info.Size);
                }

            case "wem":
                if (wemDecoder is { Available: true })
                {
                    var wav = wemDecoder.Wav($"{entry.Path}|{fp}", () => library.Read(entry.Path));
                    return ($"{category}/{cleanRel}.wav", "wav", wav, null);
                }
                return ($"{category}/{cleanRel}", "raw", library.Read(entry.Path), entry.Latest.Info.Size);

            case "uasset":
                if (media != null && media.IsTextureAsset(entry.Path))
                {
                    try { return ($"{category}/{cleanRel}.png", "png", media.ConvertTexturePng(entry.Path), null); }
                    catch (Exception) { }
                }
                if (media != null && media.IsModelAsset(entry.Path))
                {
                    try { return ($"{category}/{cleanRel}.glb", "glb", media.ConvertModelGlb(entry.Path), null); }
                    catch (Exception) { }
                }
                var rawUasset = library.Read(entry.Path);
                return ($"{category}/{cleanRel}", "raw", rawUasset, entry.Latest.Info.Size);

            case "txt" or "ini" or "cfg" or "json" or "xml" or "csv" or "lua" or "md":
                return ($"{category}/{cleanRel}", "text", library.Read(entry.Path), entry.Latest.Info.Size);

            default:
                var raw = library.Read(entry.Path);
                return ($"{category}/{cleanRel}", "raw", raw, entry.Latest.Info.Size);
        }
    }

    private static string SanitizeSegment(string s) =>
        string.Concat(s.Select(c => Path.GetInvalidFileNameChars().Contains(c) || c is '/' or '\\' ? '_' : c));
}

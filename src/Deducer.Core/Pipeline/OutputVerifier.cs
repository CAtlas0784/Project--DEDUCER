using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Deducer.Core.Archives;
using Deducer.Core.Config;

namespace Deducer.Core.Pipeline;

public sealed record VerifiedWriteResult(
    bool Success,
    AssetAvailabilityStatus Status,
    string Reason,
    long SizeBytes,
    string Sha256,
    string? Error = null,
    bool IsDiskFull = false);

/// <summary>Atomic output writer and verifier. Never writes inside the game directory and never marks unverified output as verified.</summary>
public static class OutputVerifier
{
    private const int HrDiskFull = unchecked((int)0x80070070);
    private const int HrHandleDiskFull = unchecked((int)0x80070027);
    private static readonly UTF8Encoding StrictUtf8 = new(false, true);

    public static bool IsDiskFull(IOException ex) => ex.HResult is HrDiskFull or HrHandleDiskFull;

    public static VerifiedWriteResult WriteAndVerifyAtomic(
        string extractedRoot,
        string gameDir,
        string relativeTarget,
        byte[] content,
        string format,
        long? expectedRawSize = null)
    {
        if (!string.IsNullOrEmpty(gameDir))
            PathGuard.RequireOutside(extractedRoot, gameDir, "extracted_dir");

        var fullTarget = PathGuard.Resolve(extractedRoot, relativeTarget);
        if (!PathGuard.IsInside(fullTarget, extractedRoot))
            return new VerifiedWriteResult(false, AssetAvailabilityStatus.ERROR, "Output path escaped extracted root", 0, "", "Path traversal blocked");

        Directory.CreateDirectory(Path.GetDirectoryName(fullTarget)!);
        var temp = $"{fullTarget}.{Guid.NewGuid():N}.tmp";
        try
        {
            File.WriteAllBytes(temp, content);
            var verify = VerifyFile(temp, format, expectedRawSize);
            if (!verify.Success)
            {
                TryDelete(temp);
                return verify;
            }
            File.Move(temp, fullTarget, true);
            return verify;
        }
        catch (IOException e) when (IsDiskFull(e))
        {
            TryDelete(temp);
            return new VerifiedWriteResult(false, AssetAvailabilityStatus.ERROR, "Insufficient disk space while writing verified output", 0, "", e.Message, IsDiskFull: true);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            TryDelete(temp);
            return new VerifiedWriteResult(false, AssetAvailabilityStatus.ERROR, "Failed to write verified output", 0, "", e.Message);
        }
    }

    public static VerifiedWriteResult VerifyExisting(string extractedRoot, string fullPath, string format, long? expectedRawSize = null)
    {
        if (!PathGuard.IsInside(fullPath, extractedRoot))
            return new VerifiedWriteResult(false, AssetAvailabilityStatus.ERROR, "Path outside extracted directory", 0, "", "Path traversal blocked");
        return VerifyFile(fullPath, format, expectedRawSize);
    }

    public static VerifiedWriteResult VerifyFile(string filePath, string format, long? expectedRawSize = null)
    {
        if (!File.Exists(filePath))
            return new VerifiedWriteResult(false, AssetAvailabilityStatus.FILE_MISSING, "Output file does not exist", 0, "", "File not found");

        var info = new FileInfo(filePath);
        if (info.Length <= 0)
        {
            if (expectedRawSize == 0 && (format.Equals("text", StringComparison.OrdinalIgnoreCase) || format.Equals("proto", StringComparison.OrdinalIgnoreCase)))
            {
                var emptySha = Convert.ToHexStringLower(SHA256.HashData(ReadOnlySpan<byte>.Empty));
                return new VerifiedWriteResult(true, AssetAvailabilityStatus.EXTRACTED_VERIFIED,
                    "Output exists and matches original 0-byte empty text file", 0, emptySha);
            }
            return new VerifiedWriteResult(false, AssetAvailabilityStatus.CORRUPTED, "Output file is empty (0 bytes)", 0, "", "Empty output");
        }

        byte[] bytes;
        try { bytes = File.ReadAllBytes(filePath); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            return new VerifiedWriteResult(false, AssetAvailabilityStatus.ERROR, "Cannot read extracted file back", 0, "", e.Message);
        }

        var sha = Convert.ToHexStringLower(SHA256.HashData(bytes));
        var fmt = format.ToLowerInvariant();
        try
        {
            switch (fmt)
            {
                case "json":
                    var jsonMem = bytes.Length >= 3 && bytes[0] == 0xEF && bytes[1] == 0xBB && bytes[2] == 0xBF
                        ? bytes.AsMemory(3)
                        : bytes.AsMemory();
                    using (var _ = JsonDocument.Parse(jsonMem, new JsonDocumentOptions { CommentHandling = JsonCommentHandling.Skip, AllowTrailingCommas = true })) { }
                    return new VerifiedWriteResult(true, AssetAvailabilityStatus.EXTRACTED_VERIFIED,
                        "Output exists, non-empty, and parsed cleanly as JSON", bytes.Length, sha);

                case "png":
                    if (bytes.Length < 8 || bytes[0] != 0x89 || bytes[1] != 0x50 || bytes[2] != 0x4E || bytes[3] != 0x47 ||
                        bytes[4] != 0x0D || bytes[5] != 0x0A || bytes[6] != 0x1A || bytes[7] != 0x0A)
                        return new VerifiedWriteResult(false, AssetAvailabilityStatus.CORRUPTED, "PNG signature check failed", bytes.Length, sha, "Invalid PNG header");
                    return new VerifiedWriteResult(true, AssetAvailabilityStatus.EXTRACTED_VERIFIED,
                        "Output exists, non-empty, and passed PNG signature read-back", bytes.Length, sha);

                case "glb":
                    if (bytes.Length < 12 || bytes[0] != (byte)'g' || bytes[1] != (byte)'l' || bytes[2] != (byte)'T' || bytes[3] != (byte)'F')
                        return new VerifiedWriteResult(false, AssetAvailabilityStatus.CORRUPTED, "glTF binary magic header missing", bytes.Length, sha, "Invalid GLB header");
                    var declaredLen = BitConverter.ToUInt32(bytes, 8);
                    if (declaredLen != bytes.Length)
                        return new VerifiedWriteResult(false, AssetAvailabilityStatus.CORRUPTED, $"GLB declared length ({declaredLen}) differs from file size ({bytes.Length})", bytes.Length, sha, "GLB size mismatch");
                    return new VerifiedWriteResult(true, AssetAvailabilityStatus.EXTRACTED_VERIFIED,
                        "Output exists, non-empty, and passed glTF binary header check", bytes.Length, sha);

                case "webm":
                    if (bytes.Length < 4 || bytes[0] != 0x1A || bytes[1] != 0x45 || bytes[2] != 0xDF || bytes[3] != 0xA3)
                        return new VerifiedWriteResult(false, AssetAvailabilityStatus.CORRUPTED, "WebM EBML signature check failed", bytes.Length, sha, "Invalid WebM header");
                    return new VerifiedWriteResult(true, AssetAvailabilityStatus.EXTRACTED_VERIFIED,
                        "Output exists, non-empty, and passed WebM EBML header check", bytes.Length, sha);

                case "wav":
                    if (bytes.Length < 12 || bytes[0] != (byte)'R' || bytes[1] != (byte)'I' || bytes[2] != (byte)'F' || bytes[3] != (byte)'F' ||
                        bytes[8] != (byte)'W' || bytes[9] != (byte)'A' || bytes[10] != (byte)'V' || bytes[11] != (byte)'E')
                        return new VerifiedWriteResult(false, AssetAvailabilityStatus.CORRUPTED, "WAV RIFF/WAVE header check failed", bytes.Length, sha, "Invalid WAV header");
                    return new VerifiedWriteResult(true, AssetAvailabilityStatus.EXTRACTED_VERIFIED,
                        "Output exists, non-empty, and passed WAV RIFF header check", bytes.Length, sha);

                case "svg":
                    var svg = StrictUtf8.GetString(bytes);
                    if (!svg.Contains("<svg", StringComparison.OrdinalIgnoreCase))
                        return new VerifiedWriteResult(false, AssetAvailabilityStatus.CORRUPTED, "SVG root element missing", bytes.Length, sha, "Invalid SVG content");
                    return new VerifiedWriteResult(true, AssetAvailabilityStatus.EXTRACTED_VERIFIED,
                        "Output exists, non-empty, and passed SVG UTF-8 verification", bytes.Length, sha);

                case "proto" or "text":
                    StrictUtf8.GetString(bytes);
                    return new VerifiedWriteResult(true, AssetAvailabilityStatus.EXTRACTED_VERIFIED,
                        "Output exists, non-empty, and passed UTF-8 read-back check", bytes.Length, sha);

                case "ttf" or "otf":
                {
                    var (validFont, _, _) = Deducer.Core.Diagnostics.FontHeaderValidator.Validate(bytes);
                    if (!validFont)
                        return new VerifiedWriteResult(false, AssetAvailabilityStatus.CORRUPTED, "SFNT font signature check failed", bytes.Length, sha, "Invalid font header");
                    return new VerifiedWriteResult(true, AssetAvailabilityStatus.EXTRACTED_VERIFIED,
                        "Output exists, non-empty, and passed SFNT font header check", bytes.Length, sha);
                }

                default:
                    if (expectedRawSize.HasValue && expectedRawSize.Value > 0 && bytes.Length != expectedRawSize.Value)
                    {
                        return new VerifiedWriteResult(false, AssetAvailabilityStatus.CORRUPTED,
                            $"Raw output byte count ({bytes.Length}) does not match archive entry size ({expectedRawSize.Value})", bytes.Length, sha, "Raw size mismatch");
                    }
                    if (expectedRawSize.HasValue && expectedRawSize.Value > 0)
                    {
                        return new VerifiedWriteResult(true, AssetAvailabilityStatus.EXTRACTED_UNVERIFIED,
                            "Output exists and matches container byte count; no format-specific read-back parser for raw binary", bytes.Length, sha);
                    }
                    return new VerifiedWriteResult(true, AssetAvailabilityStatus.EXTRACTED_UNVERIFIED,
                        "Output exists and is non-empty; no format-specific read-back verification available", bytes.Length, sha);
            }
        }
        catch (Exception e) when (e is JsonException or DecoderFallbackException)
        {
            return new VerifiedWriteResult(false, AssetAvailabilityStatus.CORRUPTED, $"Format read-back verification failed: {e.Message}", bytes.Length, sha, e.Message);
        }
    }

    private static void TryDelete(string file)
    {
        try { if (File.Exists(file)) File.Delete(file); } catch (IOException) { }
    }
}

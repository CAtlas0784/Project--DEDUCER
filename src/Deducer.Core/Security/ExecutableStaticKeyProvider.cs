using System.Buffers;
using System.Collections.Concurrent;
using System.Reflection.PortableExecutable;
using System.Security.Cryptography;
using System.Text;
using Deducer.Core.Archives;
using Deducer.Core.Config;

namespace Deducer.Core.Security;

/// <summary>
/// Clean-room read-only PE header, entropy, and x86-64 MOV-imm32 candidate scanner.
/// Collects all unique candidate sequences with full provenance without using entropy as validation proof.
/// </summary>
public sealed class ExecutableStaticKeyProvider(string gameDir) : IKeyProvider
{
    private sealed record PatternSpec(string Id, byte?[] Signature, int[] DwordOffsets);

    private static readonly PatternSpec[] Patterns =
    [
        ParsePattern("MOV_C7_D7_GAP4_D7", "C7 ? ? ? ? ? ? C7 ? ? ? ? ? ? C7 ? ? ? ? ? ? C7 ? ? ? ? ? ? ? ? ? ? C7 ? ? ? ? ? ? C7 ? ? ? ? ? ? C7 ? ? ? ? ? ? C7 ? ? ? ? ? ?", [3, 10, 17, 24, 35, 42, 49, 56]),
        ParsePattern("MOV_C7_D6_D7x7",    "C7 ? ? ? ? ? C7 ? ? ? ? ? ? C7 ? ? ? ? ? ? C7 ? ? ? ? ? ? C7 ? ? ? ? ? ? C7 ? ? ? ? ? ? C7 ? ? ? ? ? ? C7 ? ? ? ? ? ?",          [2, 9, 16, 23, 30, 37, 44, 51]),
        ParsePattern("MOV_C7_2_REX_6",    "C7 ? ? ? ? ? ? C7 ? ? ? ? ? ? 48 ? ? ? C7 ? ? ? ? ? ? C7 ? ? ? ? ? ? C7 ? ? ? ? ? ? C7 ? ? ? ? ? ? C7 ? ? ? ? ? ? C7 ? ? ? ? ? ?", [3, 10, 21, 28, 35, 42, 49, 56]),
        ParsePattern("MOV_C7_REV_RET",    "C7 ? ? ? ? ? ? C7 ? ? ? ? ? ? C7 ? ? ? ? ? ? C7 ? ? ? ? ? ? C7 ? ? ? ? ? ? C7 ? ? ? ? ? ? C7 ? ? ? ? ? ? C7 ? ? ? ? ? C3",        [51, 45, 38, 31, 24, 17, 10, 3]),
    ];

    private sealed record CachedBinaryResult(
        string CacheKey,
        PeBinaryInspection Inspection,
        IReadOnlyList<KeyCandidate> Candidates);

    private static readonly ConcurrentDictionary<string, CachedBinaryResult> Cache = new(StringComparer.OrdinalIgnoreCase);

    public string ProviderId => "pe-static-eval";
    public string DisplayName => "Executable Static Analysis (Read-Only PE)";
    public KeyProviderKind Kind => KeyProviderKind.ExecutableStaticAnalysis;
    public string AuthorizationScope => "Read-only PE section & pattern scan of installed game binaries";

    private IReadOnlyList<string> LocateTargetBinaries()
    {
        if (string.IsNullOrWhiteSpace(gameDir) || !Directory.Exists(gameDir))
            return [];

        var list = new List<string>();
        var rootExe = Directory.EnumerateFiles(gameDir, "*Client.exe", SearchOption.TopDirectoryOnly)
            .OrderBy(p => p, StringComparer.OrdinalIgnoreCase)
            .FirstOrDefault();
        if (rootExe != null) list.Add(rootExe);

        var win64Dir = Path.Combine(gameDir, "SilverPalace", "Binaries", "Win64");
        if (Directory.Exists(win64Dir))
        {
            foreach (var file in Directory.EnumerateFiles(win64Dir, "SilverPalace*Shipping*", SearchOption.TopDirectoryOnly)
                .Where(f => f.EndsWith(".exe", StringComparison.OrdinalIgnoreCase) || f.EndsWith(".dll", StringComparison.OrdinalIgnoreCase))
                .OrderBy(f => f, StringComparer.OrdinalIgnoreCase))
            {
                list.Add(file);
            }
        }
        else
        {
            // Fallback for generic/test UE binary layouts
            var binariesDir = Path.Combine(gameDir, "Binaries", "Win64");
            if (Directory.Exists(binariesDir))
            {
                list.AddRange(Directory.EnumerateFiles(binariesDir, "*-Shipping*", SearchOption.TopDirectoryOnly)
                    .Where(f => f.EndsWith(".exe", StringComparison.OrdinalIgnoreCase) || f.EndsWith(".dll", StringComparison.OrdinalIgnoreCase))
                    .OrderBy(f => f, StringComparer.OrdinalIgnoreCase));
            }
        }

        return list.Distinct(StringComparer.OrdinalIgnoreCase).ToArray();
    }

    public string ComputeFingerprint()
    {
        var files = LocateTargetBinaries();
        if (files.Count == 0) return "none";
        var sb = new StringBuilder();
        foreach (var path in files)
        {
            try
            {
                var fi = new FileInfo(path);
                sb.Append(fi.Name).Append(':').Append(fi.Length).Append(':').Append(fi.LastWriteTimeUtc.Ticks).Append(';');
            }
            catch (IOException) { }
        }
        return KeyProviderRegistry.HashText(sb.ToString());
    }

    public Task<KeyProviderDiscoveryOutput> DiscoverAsync(CancellationToken ct = default)
    {
        var binaries = LocateTargetBinaries();
        if (binaries.Count == 0)
        {
            return Task.FromResult(new KeyProviderDiscoveryOutput([], [], new KeyProviderReport(
                ProviderId, DisplayName, Kind, AuthorizationScope, KeyProviderRunStatus.NOT_CONFIGURED,
                "none", 0, 0, "No game executable binaries found for static PE inspection.", DateTimeOffset.UtcNow,
                KeyOriginKind.EXECUTABLE_STATIC_ANALYSIS)));
        }

        return Task.FromResult(AnalyzeBinaries(binaries, ComputeFingerprint(), ct));
    }

    public static KeyProviderDiscoveryOutput AnalyzeBinaries(
        IEnumerable<string> binaryPaths,
        string sourceFingerprint = "",
        CancellationToken ct = default)
    {
        var allCandidates = new List<KeyCandidate>();
        var seenCandidateFingerprints = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var inspections = new List<PeBinaryInspection>();
        var issues = new List<KeyDiscoveryIssue>();

        foreach (var path in binaryPaths)
        {
            ct.ThrowIfCancellationRequested();
            if (!File.Exists(path)) continue;

            try
            {
                var fi = new FileInfo(path);
                var cacheKey = $"{Path.GetFullPath(path)}|{fi.Length}|{fi.LastWriteTimeUtc.Ticks}";
                CachedBinaryResult result;
                if (Cache.TryGetValue(cacheKey, out var cached))
                {
                    result = cached;
                }
                else
                {
                    result = InspectAndScanSingleBinary(path, cacheKey, ct);
                    Cache[cacheKey] = result;
                }

                inspections.Add(result.Inspection);
                foreach (var c in result.Candidates)
                {
                    if (seenCandidateFingerprints.Add(c.KeyFingerprint))
                        allCandidates.Add(c);
                }
            }
            catch (OperationCanceledException) { throw; }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or BadImageFormatException)
            {
                issues.Add(new KeyDiscoveryIssue("ExecutableStaticAnalysis", KeyStatus.KEY_SOURCE_UNAVAILABLE,
                    SecretRedactor.Redact($"Could not inspect {Path.GetFileName(path)}: {ex.Message}")));
            }
        }

        var packedCount = inspections.Count(i => i.IsPackedOrProtected);
        var fp = string.IsNullOrWhiteSpace(sourceFingerprint)
            ? KeyProviderRegistry.HashText(string.Join(";", inspections.Select(i => $"{i.FileName}:{i.ExecutableFingerprint}")))
            : sourceFingerprint;

        var msg = inspections.Count == 0
            ? "No readable PE binaries inspected."
            : packedCount > 0
                ? $"Inspected {inspections.Count} binary(s) ({packedCount} packed/VM-protected); {allCandidates.Count} static candidate(s) extracted for cryptographic validation."
                : $"Inspected {inspections.Count} unpacked binary(s); {allCandidates.Count} static candidate(s) extracted for cryptographic validation.";

        return new KeyProviderDiscoveryOutput(
            allCandidates,
            issues,
            new KeyProviderReport(
                "pe-static-eval",
                "Executable Static Analysis (Read-Only PE)",
                KeyProviderKind.ExecutableStaticAnalysis,
                "Read-only PE section & pattern scan of installed game binaries",
                KeyProviderRunStatus.AVAILABLE,
                fp,
                allCandidates.Count,
                issues.Count,
                msg,
                DateTimeOffset.UtcNow,
                KeyOriginKind.EXECUTABLE_STATIC_ANALYSIS),
            inspections);
    }

    private static CachedBinaryResult InspectAndScanSingleBinary(string path, string cacheKey, CancellationToken ct)
    {
        var fileName = Path.GetFileName(path);
        var fi = new FileInfo(path);
        using var fs = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
        using var pe = new PEReader(fs, PEStreamOptions.LeaveOpen);

        var header = pe.PEHeaders.CoffHeader;
        var ts = header.TimeDateStamp != 0
            ? DateTimeOffset.FromUnixTimeSeconds(unchecked((uint)header.TimeDateStamp))
            : (DateTimeOffset?)null;
        var exeFp = KeyProviderRegistry.HashText($"{fileName}|{fi.Length}|{header.TimeDateStamp}|{header.NumberOfSections}");

        var protectedSections = new List<string>();
        double maxCodeEntropy = 0;
        var rawCandidates = new List<KeyCandidate>();
        var totalPatternHits = 0;

        foreach (var sec in pe.PEHeaders.SectionHeaders)
        {
            ct.ThrowIfCancellationRequested();
            if (sec.SizeOfRawData <= 0 || sec.PointerToRawData < 0) continue;

            var isCode = sec.SectionCharacteristics.HasFlag(SectionCharacteristics.ContainsCode) ||
                         sec.SectionCharacteristics.HasFlag(SectionCharacteristics.MemExecute);
            var entropy = ComputeSectionEntropySample(fs, sec.PointerToRawData, sec.SizeOfRawData);
            if (isCode && entropy > maxCodeEntropy)
                maxCodeEntropy = entropy;

            var vmSection = sec.Name.StartsWith(".tvm", StringComparison.OrdinalIgnoreCase) ||
                            sec.Name.StartsWith(".vmp", StringComparison.OrdinalIgnoreCase) ||
                            sec.Name.Equals(".std", StringComparison.OrdinalIgnoreCase);

            if ((isCode && entropy >= 7.75) || vmSection)
            {
                protectedSections.Add($"{sec.Name}({entropy:F2})");
            }

            // Scan unencrypted executable code sections with bounded chunked IO
            if (isCode && entropy < 7.75 && sec.SizeOfRawData <= 64 * 1024 * 1024)
            {
                var sectionBytes = ReadSectionBytes(fs, sec.PointerToRawData, sec.SizeOfRawData);
                foreach (var pat in Patterns)
                {
                    ct.ThrowIfCancellationRequested();
                    totalPatternHits += ScanBufferForPattern(
                        sectionBytes, sec.PointerToRawData, fileName, exeFp, pat, rawCandidates);
                }
            }
        }

        // Deduplicate by candidate SHA-256 fingerprint while preserving all distinct candidates
        var deduped = rawCandidates
            .GroupBy(c => c.KeyFingerprint, StringComparer.OrdinalIgnoreCase)
            .Select(g =>
            {
                var first = g.First();
                var count = g.Count();
                var detail = count > 1 ? $"{first.ProvenanceDetail} (+{count - 1} duplicate offset(s))" : first.ProvenanceDetail;
                return new KeyCandidate(
                    first.GuidHex,
                    first.SourceName,
                    first.Key,
                    first.AddedAt,
                    first.FromSecureStore,
                    first.ProvenanceSources,
                    first.PersistToStoreIfValidated,
                    KeyOriginKind.EXECUTABLE_STATIC_ANALYSIS,
                    detail);
            })
            .ToArray();

        var isPackedOrProtected = protectedSections.Count > 0 || maxCodeEntropy >= 7.75;
        var verdict = isPackedOrProtected
            ? $"Packed/VM-protected executable sections detected [{string.Join(", ", protectedSections.Take(4))}]; standard unencrypted UE key constants unavailable statically ({deduped.Length} raw pattern candidate(s) require cryptographic validation)."
            : $"Unpacked PE executable sections scanned; {deduped.Length} unique candidate(s) extracted from {totalPatternHits} pattern match(es).";

        var inspection = new PeBinaryInspection(
            FileName: fileName,
            FileSizeBytes: fi.Length,
            ExecutableFingerprint: exeFp,
            TimeStampUtc: ts,
            SectionCount: pe.PEHeaders.SectionHeaders.Length,
            PackedOrProtectedSections: protectedSections,
            MaxCodeEntropy: Math.Round(maxCodeEntropy, 3),
            PatternMatches: totalPatternHits,
            UniqueCandidatesCount: deduped.Length,
            IsPackedOrProtected: isPackedOrProtected,
            Verdict: verdict);

        return new CachedBinaryResult(cacheKey, inspection, deduped);
    }

    private static int ScanBufferForPattern(
        byte[] buf,
        int baseFileOffset,
        string fileName,
        string exeFp,
        PatternSpec pat,
        List<KeyCandidate> outList)
    {
        var sig = pat.Signature;
        if (sig.Length == 0 || buf.Length < sig.Length) return 0;
        var hits = 0;
        var firstByte = sig[0]!.Value;

        for (var i = 0; i <= buf.Length - sig.Length; i++)
        {
            if (buf[i] != firstByte) continue;
            var match = true;
            for (var j = 1; j < sig.Length; j++)
            {
                if (sig[j].HasValue && buf[i + j] != sig[j]!.Value)
                {
                    match = false;
                    break;
                }
            }
            if (!match) continue;
            hits++;

            var keyBytes = new byte[32];
            var validOffsets = true;
            for (var d = 0; d < 8; d++)
            {
                var off = i + pat.DwordOffsets[d];
                if (off + 4 > buf.Length) { validOffsets = false; break; }
                Buffer.BlockCopy(buf, off, keyBytes, d * 4, 4);
            }
            if (!validOffsets) continue;

            var hex = Convert.ToHexString(keyBytes);
            if (!ArchiveKey.TryParse(hex, out var key) || key == null) continue;
            var ent = ComputeHexEntropy(hex);
            var candHash = KeyProviderRegistry.HashText(hex);
            var fileOff = baseFileOffset + i;
            var detail = $"Exe={fileName}; ExeFP={exeFp}; Pattern={pat.Id}; Offset=0x{fileOff:X8}; Entropy={ent:F3}; CandidateHash={candHash}";
            outList.Add(new KeyCandidate(
                KeyGuidHelper.UnassignedGuidSentinel,
                $"Executable Static Analysis ({fileName})",
                key,
                DateTimeOffset.UtcNow,
                fromSecureStore: false,
                provenanceSources: [$"Executable Static Analysis ({fileName})"],
                persistToStoreIfValidated: false,
                origin: KeyOriginKind.EXECUTABLE_STATIC_ANALYSIS,
                provenanceDetail: detail));
        }

        return hits;
    }

    private static byte[] ReadSectionBytes(FileStream fs, int rawOffset, int rawSize)
    {
        var len = (int)Math.Min(rawSize, Math.Max(0, fs.Length - rawOffset));
        var buf = new byte[len];
        fs.Position = rawOffset;
        var total = 0;
        while (total < len)
        {
            var read = fs.Read(buf, total, len - total);
            if (read <= 0) break;
            total += read;
        }
        return total == len ? buf : buf[..total];
    }

    private static double ComputeSectionEntropySample(FileStream fs, int rawOffset, int rawSize)
    {
        // Sample up to 2 MB per section so 150 MB encrypted sections evaluate cleanly in milliseconds.
        var toRead = (int)Math.Min(Math.Min(rawSize, 2 * 1024 * 1024), Math.Max(0, fs.Length - rawOffset));
        if (toRead <= 0) return 0;
        var counts = new int[256];
        var buffer = ArrayPool<byte>.Shared.Rent(65536);
        try
        {
            fs.Position = rawOffset;
            var remaining = toRead;
            var actual = 0;
            while (remaining > 0)
            {
                var n = fs.Read(buffer, 0, Math.Min(buffer.Length, remaining));
                if (n <= 0) break;
                for (var i = 0; i < n; i++) counts[buffer[i]]++;
                remaining -= n;
                actual += n;
            }
            if (actual == 0) return 0;
            double entropy = 0;
            double total = actual;
            for (var i = 0; i < 256; i++)
            {
                if (counts[i] == 0) continue;
                var p = counts[i] / total;
                entropy -= p * Math.Log2(p);
            }
            return entropy;
        }
        finally
        {
            ArrayPool<byte>.Shared.Return(buffer);
        }
    }

    internal static double ComputeHexEntropy(string hex64)
    {
        if (string.IsNullOrEmpty(hex64)) return 0;
        Span<int> counts = stackalloc int[128];
        foreach (var ch in hex64)
        {
            if (ch < 128) counts[ch]++;
        }
        double entropy = 0;
        double len = hex64.Length;
        for (var i = 0; i < 128; i++)
        {
            if (counts[i] == 0) continue;
            var p = counts[i] / len;
            entropy -= p * Math.Log2(p);
        }
        return entropy;
    }

    private static PatternSpec ParsePattern(string id, string pattern, int[] offsets)
    {
        var sig = pattern.Split(' ', StringSplitOptions.RemoveEmptyEntries)
            .Select(t => t.Contains('?') ? (byte?)null : Convert.ToByte(t, 16))
            .ToArray();
        return new PatternSpec(id, sig, offsets);
    }
}

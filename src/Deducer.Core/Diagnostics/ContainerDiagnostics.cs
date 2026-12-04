using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;
using CUE4Parse.Encryption.Aes;
using CUE4Parse.FileProvider;
using CUE4Parse.UE4.IO;
using CUE4Parse.UE4.IO.Objects;
using CUE4Parse.UE4.Objects.Core.Misc;
using CUE4Parse.UE4.Versions;
using CUE4Parse.UE4.VirtualFileSystem;
using Deducer.Core.Archives;
using Deducer.Core.Config;
using Deducer.Core.Security;

namespace Deducer.Core.Diagnostics;

public sealed record ContainerRecord(
    string ContainerName,
    string? ContainerPath,
    string PackageFolder,
    string Category,
    ContainerFileType FileType,
    IReadOnlyList<string> CompanionFiles,
    long? FileSizeBytes,
    DateTimeOffset? LastModifiedUtc,
    string Fingerprint,
    string? KeyGuid,
    bool IsEncrypted,
    string KeySource,
    KeyStatus KeyStatus,
    ContainerIndexStatus IndexStatus,
    ContainerPayloadStatus PayloadStatus,
    ContainerExtractionStatus ExtractionStatus,
    int? PackageCount,
    int? FileCount,
    int KnownPathCount,
    int ExtractedCount,
    int VerifiedCount,
    string? SourceBuild,
    DateTimeOffset ScannedAt,
    IReadOnlyList<string> Evidence,
    string? Error);

public sealed record ContainerScanSummary(
    int TotalContainers,
    int ReadableContainers,
    int WaitingForKeyContainers,
    int LockedPakContainers,
    int LockedUtocContainers,
    int MissingFileContainers,
    int ErrorContainers,
    long TotalBytes,
    long ReadableBytes,
    long LockedBytes,
    int KnownIndexUniqueContainers,
    int KnownIndexTotalPaths,
    string? GameBuild,
    DateTimeOffset ScannedAt);

public sealed record ContainerScanResult(
    ContainerScanSummary Summary,
    IReadOnlyList<ContainerRecord> Containers,
    IReadOnlyList<KeyMappingSummary> KeyMappings,
    IReadOnlyDictionary<FGuid, ArchiveKey> ValidatedKeys,
    IReadOnlyList<KeyDiscoveryIssue> KeyIssues);

/// <summary>Scans real container files (.pak / .utoc / .ucas), reads Key GUID metadata, validates authorized keys, and tracks evidence without guessing.</summary>
public static class ContainerScanner
{
    public static ContainerScanResult Scan(
        string gameDir,
        IReadOnlyList<KeyCandidate> candidates,
        IReadOnlyList<KeyDiscoveryIssue> discoveryIssues,
        KnownAssetIndex? knownIndex = null,
        string? detectedBuild = null,
        CancellationToken ct = default)
    {
        var now = DateTimeOffset.UtcNow;
        var rootContentDir = Path.Combine(gameDir, "SilverPalace");
        var archiveRecords = new List<ContainerRecord>();
        var validatedKeys = new Dictionary<FGuid, ArchiveKey>();
        var guidToContainers = new Dictionary<string, HashSet<string>>(StringComparer.OrdinalIgnoreCase);
        var guidStatuses = new Dictionary<string, (KeyStatus Status, string Source, string Reason, DateTimeOffset? AddedAt, bool Removable)>(StringComparer.OrdinalIgnoreCase);
        var secretList = candidates.Select(c => c.Key).ToArray();

        if (!Directory.Exists(rootContentDir))
        {
            var emptySummary = new ContainerScanSummary(0, 0, 0, 0, 0, 0, 0, 0, 0, 0,
                knownIndex?.ContainerCounts.Count ?? 0, knownIndex?.Records.Count ?? 0, detectedBuild, now);
            return new ContainerScanResult(emptySummary, [], [], validatedKeys, discoveryIssues);
        }

        // Group candidates by normalized GUID hex (preserve precedence order from KeyDiscoveryService).
        var candidatesByGuid = candidates
            .GroupBy(c => c.GuidHex, StringComparer.OrdinalIgnoreCase)
            .ToDictionary(g => g.Key, g => g.ToList(), StringComparer.OrdinalIgnoreCase);

        // Initialize non-empty candidate summary defaults so unused keys still show in Key Mapping diagnostics.
        foreach (var (guid, list) in candidatesByGuid)
        {
            var top = list[0];
            guidStatuses[guid] = (KeyStatus.KEY_FOUND_UNVALIDATED, top.SourceName, "Candidate key discovered; not yet tested against a container.", top.AddedAt, top.FromSecureStore);
        }

        var seenStems = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var diskArchiveFiles = EnumerateArchiveStems(rootContentDir);

        using var probe = new DefaultFileProvider(rootContentDir, SearchOption.AllDirectories,
            new VersionContainer(EGame.GAME_UE5_4), StringComparer.OrdinalIgnoreCase);
        try
        {
            probe.Initialize();
        }
        catch (Exception e)
        {
            var errMsg = SecretRedactor.Redact(e.Message, secretList);
            var errSummary = new ContainerScanSummary(0, 0, 0, 0, 0, 0, 1, 0, 0, 0,
                knownIndex?.ContainerCounts.Count ?? 0, knownIndex?.Records.Count ?? 0, detectedBuild, now);
            return new ContainerScanResult(errSummary, [], [], validatedKeys,
                discoveryIssues.Append(new KeyDiscoveryIssue("VFS Probe", KeyStatus.KEY_SOURCE_UNAVAILABLE, errMsg)).ToArray());
        }

        // First collect all unloaded/registered readers BEFORE calling Mount() so we inspect every VFS reader uniformly.
        var allReaders = probe.UnloadedVfs.Concat(probe.MountedVfs).ToArray();
        var byStem = allReaders.GroupBy(v => Path.ChangeExtension(v.Path, null), StringComparer.OrdinalIgnoreCase);

        foreach (var group in byStem)
        {
            ct.ThrowIfCancellationRequested();
            var stemPath = group.Key;
            seenStems.Add(stemPath);
            var name = Path.GetFileName(stemPath);
            var packageFolder = Path.GetFileName(Path.GetDirectoryName(stemPath)) ?? "";
            var category = CopyRules.CategoryOf(packageFolder);
            var (companions, totalBytes, mtime) = InspectDiskFiles(stemPath);
            var fingerprint = $"{stemPath}|{totalBytes}|{mtime?.UtcTicks ?? 0}";
            var knownCount = knownIndex?.ContainerCounts.GetValueOrDefault(name) ?? 0;

            var readers = group.ToArray();
            var hasUtoc = readers.OfType<IoStoreReader>().Any() || companions.Any(f => f.EndsWith(".utoc", StringComparison.OrdinalIgnoreCase));
            var hasPak = readers.Any(r => r.Name.EndsWith(".pak", StringComparison.OrdinalIgnoreCase)) || companions.Any(f => f.EndsWith(".pak", StringComparison.OrdinalIgnoreCase));
            var fileType = hasUtoc ? ContainerFileType.UtocUcas : hasPak ? ContainerFileType.Pak : ContainerFileType.Unknown;

            // Some containers are fileless (e.g., global.utoc).
            var encryptedReaders = readers.Where(r => r.IsEncrypted).ToArray();
            var isEncrypted = encryptedReaders.Length > 0;
            var primaryGuid = encryptedReaders.FirstOrDefault()?.EncryptionKeyGuid ?? readers.FirstOrDefault()?.EncryptionKeyGuid ?? new FGuid();
            var guidHex = KeyGuidHelper.FromFGuid(primaryGuid);
            var formattedGuid = isEncrypted ? KeyGuidHelper.FormatReadable(guidHex) : null;

            if (isEncrypted)
            {
                if (!guidToContainers.TryGetValue(guidHex, out var set))
                    guidToContainers[guidHex] = set = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                set.Add(name);
            }

            var evidence = new List<string>();
            if (fileType == ContainerFileType.UtocUcas)
                evidence.Add("Detected .utoc/.ucas IoStore container");
            else if (fileType == ContainerFileType.Pak)
                evidence.Add("Detected .pak archive");

            int? packageCount = null;
            int? fileCount = null;
            var utocReaders = readers.OfType<IoStoreReader>().ToArray();
            if (utocReaders.Length > 0)
            {
                var chunkCount = utocReaders.Sum(r => r.TocResource.ChunkIds.Count(c => c.ChunkType == (byte)EIoChunkType5.ExportBundleData));
                packageCount = chunkCount;
                evidence.Add($"Unencrypted TOC chunk header lists {chunkCount} export bundle entries");
            }

            KeyStatus keyStatus;
            string keySource = isEncrypted ? "None" : "Not required";
            ContainerIndexStatus indexStatus;
            ContainerPayloadStatus payloadStatus;
            string? error = null;

            if (!isEncrypted)
            {
                keyStatus = KeyStatus.NOT_REQUIRED;
                if (utocReaders.Any(r => !r.HasDirectoryIndex))
                {
                    indexStatus = ContainerIndexStatus.PARTIAL_METADATA;
                    payloadStatus = ContainerPayloadStatus.READABLE;
                    evidence.Add("Unencrypted container without directory index (global metadata)");
                }
                else
                {
                    var mountedFiles = TryMountAndCount(readers, null, secretList, out var mountErr);
                    if (mountErr != null)
                    {
                        indexStatus = ContainerIndexStatus.ERROR;
                        payloadStatus = ContainerPayloadStatus.ERROR;
                        error = mountErr;
                        evidence.Add($"Unencrypted container failed mount: {mountErr}");
                    }
                    else
                    {
                        fileCount = mountedFiles;
                        indexStatus = ContainerIndexStatus.READABLE;
                        payloadStatus = ContainerPayloadStatus.READABLE;
                        evidence.Add($"Unencrypted container mounted ({mountedFiles} files)");
                    }
                }
            }
            else
            {
                // Encrypted container: test ONLY candidate keys matching this container's EncryptionKeyGuid.
                candidatesByGuid.TryGetValue(guidHex, out var matching);
                if (matching == null || matching.Count == 0)
                {
                    keyStatus = KeyStatus.KEY_MISSING;
                    indexStatus = utocReaders.Length > 0 ? ContainerIndexStatus.PARTIAL_METADATA : ContainerIndexStatus.LOCKED;
                    payloadStatus = ContainerPayloadStatus.LOCKED;
                    evidence.Add($"Encrypted with GUID {formattedGuid}; no authorized key available");
                    guidStatuses.TryAdd(guidHex, (KeyStatus.KEY_MISSING, "None", $"Required by {name} and sibling containers with this GUID.", null, false));
                }
                else
                {
                    KeyCandidate? validCandidate = null;
                    var sawExplicitFalse = false;
                    string? validationErr = null;

                    foreach (var cand in matching)
                    {
                        ct.ThrowIfCancellationRequested();
                        var (ok, err) = ValidateReaderKey(readers[0], cand.Key, secretList);
                        if (ok == true)
                        {
                            validCandidate = cand;
                            break;
                        }
                        if (ok == false) sawExplicitFalse = true;
                        if (err != null) validationErr = err;
                    }

                    if (validCandidate != null)
                    {
                        keyStatus = KeyStatus.KEY_VALIDATED;
                        keySource = validCandidate.SourceName;
                        validatedKeys.TryAdd(primaryGuid, validCandidate.Key);
                        guidStatuses[guidHex] = (KeyStatus.KEY_VALIDATED, validCandidate.SourceName, "Validated against container header via parser TestAesKey.", validCandidate.AddedAt, validCandidate.FromSecureStore);

                        var mountedFiles = TryMountAndCount(readers, validCandidate.Key, secretList, out var mountErr);
                        if (mountErr != null)
                        {
                            indexStatus = ContainerIndexStatus.ERROR;
                            payloadStatus = ContainerPayloadStatus.ERROR;
                            error = mountErr;
                            evidence.Add($"Key validated, but mount failed: {mountErr}");
                        }
                        else
                        {
                            fileCount = mountedFiles;
                            indexStatus = ContainerIndexStatus.READABLE;
                            payloadStatus = ContainerPayloadStatus.READABLE;
                            evidence.Add($"Authorized key validated ({keySource}); mounted {mountedFiles} files");
                        }
                    }
                    else if (sawExplicitFalse && validationErr == null)
                    {
                        keyStatus = KeyStatus.KEY_INVALID;
                        keySource = matching[0].SourceName;
                        indexStatus = utocReaders.Length > 0 ? ContainerIndexStatus.PARTIAL_METADATA : ContainerIndexStatus.LOCKED;
                        payloadStatus = ContainerPayloadStatus.LOCKED;
                        evidence.Add($"Candidate key from {keySource} failed parser TestAesKey verification");
                        guidStatuses[guidHex] = (KeyStatus.KEY_INVALID, keySource, "Parser TestAesKey returned false for container header.", matching[0].AddedAt, matching[0].FromSecureStore);
                    }
                    else
                    {
                        keyStatus = KeyStatus.KEY_VALIDATION_UNKNOWN;
                        keySource = matching[0].SourceName;
                        indexStatus = ContainerIndexStatus.UNKNOWN;
                        payloadStatus = ContainerPayloadStatus.LOCKED;
                        error = validationErr;
                        evidence.Add($"Key validation inconclusive ({validationErr ?? "format or read error"})");
                        guidStatuses[guidHex] = (KeyStatus.KEY_VALIDATION_UNKNOWN, keySource, validationErr ?? "Parser could not verify key.", matching[0].AddedAt, matching[0].FromSecureStore);
                    }
                }
            }

            if (knownCount > 0)
                evidence.Add($"{knownCount} known package paths matched in TSV index");

            var extractionStatus = payloadStatus == ContainerPayloadStatus.READABLE
                ? ContainerExtractionStatus.NOT_STARTED
                : ContainerExtractionStatus.BLOCKED;

            archiveRecords.Add(new ContainerRecord(
                ContainerName: name,
                ContainerPath: stemPath,
                PackageFolder: packageFolder,
                Category: category,
                FileType: fileType,
                CompanionFiles: companions,
                FileSizeBytes: totalBytes,
                LastModifiedUtc: mtime,
                Fingerprint: fingerprint,
                KeyGuid: formattedGuid,
                IsEncrypted: isEncrypted,
                KeySource: keySource,
                KeyStatus: keyStatus,
                IndexStatus: indexStatus,
                PayloadStatus: payloadStatus,
                ExtractionStatus: extractionStatus,
                PackageCount: packageCount,
                FileCount: fileCount,
                KnownPathCount: knownCount,
                ExtractedCount: 0,
                VerifiedCount: 0,
                SourceBuild: detectedBuild,
                ScannedAt: now,
                Evidence: evidence,
                Error: error));
        }

        // Check any raw .pak/.utoc files on disk that CUE4Parse failed to register at all (corrupt/unsupported).
        foreach (var diskStem in diskArchiveFiles)
        {
            ct.ThrowIfCancellationRequested();
            if (seenStems.Contains(diskStem)) continue;
            var name = Path.GetFileName(diskStem);
            var pkgFolder = Path.GetFileName(Path.GetDirectoryName(diskStem)) ?? "";
            var (companions, totalBytes, mtime) = InspectDiskFiles(diskStem);
            var fileType = companions.Any(f => f.EndsWith(".utoc", StringComparison.OrdinalIgnoreCase)) ? ContainerFileType.UtocUcas
                : companions.Any(f => f.EndsWith(".pak", StringComparison.OrdinalIgnoreCase)) ? ContainerFileType.Pak : ContainerFileType.Unknown;
            archiveRecords.Add(new ContainerRecord(
                ContainerName: name,
                ContainerPath: diskStem,
                PackageFolder: pkgFolder,
                Category: CopyRules.CategoryOf(pkgFolder),
                FileType: fileType,
                CompanionFiles: companions,
                FileSizeBytes: totalBytes,
                LastModifiedUtc: mtime,
                Fingerprint: $"{diskStem}|{totalBytes}|{mtime?.UtcTicks ?? 0}",
                KeyGuid: null,
                IsEncrypted: false,
                KeySource: "Unknown",
                KeyStatus: KeyStatus.KEY_VALIDATION_UNKNOWN,
                IndexStatus: ContainerIndexStatus.UNSUPPORTED_FORMAT,
                PayloadStatus: ContainerPayloadStatus.UNSUPPORTED_FORMAT,
                ExtractionStatus: ContainerExtractionStatus.BLOCKED,
                PackageCount: null,
                FileCount: null,
                KnownPathCount: knownIndex?.ContainerCounts.GetValueOrDefault(name) ?? 0,
                ExtractedCount: 0,
                VerifiedCount: 0,
                SourceBuild: detectedBuild,
                ScannedAt: now,
                Evidence: ["Archive file exists on disk, but VFS loader did not mount or classify it"],
                Error: "Unrecognized or damaged archive header"));
        }

        // Also check any container names referenced in KnownAssetIndex that are missing on disk!
        if (knownIndex != null)
        {
            var presentNames = archiveRecords.Select(c => c.ContainerName).ToHashSet(StringComparer.OrdinalIgnoreCase);
            foreach (var (knownContainer, count) in knownIndex.ContainerCounts)
            {
                if (presentNames.Contains(knownContainer)) continue;
                archiveRecords.Add(new ContainerRecord(
                    ContainerName: knownContainer,
                    ContainerPath: null,
                    PackageFolder: "",
                    Category: "Missing",
                    FileType: ContainerFileType.Unknown,
                    CompanionFiles: [],
                    FileSizeBytes: null,
                    LastModifiedUtc: null,
                    Fingerprint: $"missing:{knownContainer}",
                    KeyGuid: null,
                    IsEncrypted: false,
                    KeySource: "None",
                    KeyStatus: KeyStatus.KEY_MISSING,
                    IndexStatus: ContainerIndexStatus.FILE_MISSING,
                    PayloadStatus: ContainerPayloadStatus.FILE_MISSING,
                    ExtractionStatus: ContainerExtractionStatus.BLOCKED,
                    PackageCount: null,
                    FileCount: null,
                    KnownPathCount: count,
                    ExtractedCount: 0,
                    VerifiedCount: 0,
                    SourceBuild: knownIndex.Metadata.SourceBuild,
                    ScannedAt: now,
                    Evidence: [$"Referenced by {count} rows in {knownIndex.Metadata.SourceFilename}, but no matching container file exists under {gameDir}"],
                    Error: "Container file not found on disk"));
            }
        }

        var orderedContainers = archiveRecords
            .OrderByDescending(c => c.KnownPathCount)
            .ThenBy(c => c.PackageFolder, StringComparer.OrdinalIgnoreCase)
            .ThenBy(c => c.ContainerName, StringComparer.OrdinalIgnoreCase)
            .ToArray();

        var mappings = guidStatuses
            .Select(kv => new KeyMappingSummary(
                Guid: kv.Key,
                FormattedGuid: KeyGuidHelper.FormatReadable(kv.Key),
                SourceName: kv.Value.Source,
                Status: kv.Value.Status,
                StatusReason: kv.Value.Reason,
                ContainerNames: guidToContainers.GetValueOrDefault(kv.Key)?.Order(StringComparer.OrdinalIgnoreCase).ToArray() ?? [],
                AddedAt: kv.Value.AddedAt,
                Removable: kv.Value.Removable))
            .OrderByDescending(m => m.Status == KeyStatus.KEY_VALIDATED)
            .ThenByDescending(m => m.ContainerNames.Count)
            .ThenBy(m => m.Guid, StringComparer.Ordinal)
            .ToArray();

        var summary = new ContainerScanSummary(
            TotalContainers: orderedContainers.Length,
            ReadableContainers: orderedContainers.Count(c => c.PayloadStatus == ContainerPayloadStatus.READABLE),
            WaitingForKeyContainers: orderedContainers.Count(c => c.KeyStatus is KeyStatus.KEY_MISSING or KeyStatus.KEY_INVALID),
            LockedPakContainers: orderedContainers.Count(c => c.FileType == ContainerFileType.Pak && c.PayloadStatus == ContainerPayloadStatus.LOCKED),
            LockedUtocContainers: orderedContainers.Count(c => c.FileType == ContainerFileType.UtocUcas && c.PayloadStatus == ContainerPayloadStatus.LOCKED),
            MissingFileContainers: orderedContainers.Count(c => c.IndexStatus == ContainerIndexStatus.FILE_MISSING),
            ErrorContainers: orderedContainers.Count(c => c.IndexStatus is ContainerIndexStatus.ERROR or ContainerIndexStatus.CORRUPTED or ContainerIndexStatus.UNSUPPORTED_FORMAT),
            TotalBytes: orderedContainers.Sum(c => c.FileSizeBytes ?? 0),
            ReadableBytes: orderedContainers.Where(c => c.PayloadStatus == ContainerPayloadStatus.READABLE).Sum(c => c.FileSizeBytes ?? 0),
            LockedBytes: orderedContainers.Where(c => c.PayloadStatus == ContainerPayloadStatus.LOCKED).Sum(c => c.FileSizeBytes ?? 0),
            KnownIndexUniqueContainers: knownIndex?.ContainerCounts.Count ?? 0,
            KnownIndexTotalPaths: knownIndex?.Records.Count ?? 0,
            GameBuild: detectedBuild,
            ScannedAt: now);

        return new ContainerScanResult(summary, orderedContainers, mappings, validatedKeys, discoveryIssues);
    }

    private static (bool? Valid, string? Error) ValidateReaderKey(IAesVfsReader reader, ArchiveKey key, ArchiveKey[] secrets)
    {
        try
        {
            var ok = reader.TestAesKey(new FAesKey(key.Reveal()));
            return (ok, null);
        }
        catch (Exception e)
        {
            return (null, SecretRedactor.Redact($"{e.GetType().Name}: {e.Message}", secrets));
        }
    }

    private static int TryMountAndCount(IAesVfsReader[] readers, ArchiveKey? key, ArchiveKey[] secrets, out string? error)
    {
        error = null;
        try
        {
            var count = 0;
            var faes = key == null ? null : new FAesKey(key.Reveal());
            foreach (var r in readers)
            {
                if (r.IsEncrypted && faes != null) r.AesKey = faes;
                if (r.FileCount == 0 && r.Files.Count == 0)
                    r.Mount(StringComparer.OrdinalIgnoreCase);
                count += r.FileCount;
            }
            return count;
        }
        catch (Exception e)
        {
            error = SecretRedactor.Redact($"{e.GetType().Name}: {e.Message}", secrets);
            return 0;
        }
    }

    private static List<string> EnumerateArchiveStems(string rootDir)
    {
        var stems = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var file in Directory.EnumerateFiles(rootDir, "*.*", SearchOption.AllDirectories))
        {
            var ext = Path.GetExtension(file);
            if (ext.Equals(".pak", StringComparison.OrdinalIgnoreCase) || ext.Equals(".utoc", StringComparison.OrdinalIgnoreCase))
                stems.Add(Path.ChangeExtension(file, null));
        }
        return [.. stems];
    }

    private static (IReadOnlyList<string> Companions, long TotalBytes, DateTimeOffset? LastModified) InspectDiskFiles(string stemPath)
    {
        var dir = Path.GetDirectoryName(stemPath);
        var stem = Path.GetFileName(stemPath);
        if (dir == null || !Directory.Exists(dir)) return ([], 0, null);

        var companions = new List<string>();
        long total = 0;
        DateTime? latest = null;
        foreach (var file in Directory.EnumerateFiles(dir, stem + "*"))
        {
            var name = Path.GetFileName(file);
            if (!name.StartsWith(stem, StringComparison.OrdinalIgnoreCase)) continue;
            var suffix = name[stem.Length..];
            if (!IsCompanionSuffix(suffix)) continue;
            companions.Add(name);
            var info = new FileInfo(file);
            total += info.Length;
            if (latest == null || info.LastWriteTimeUtc > latest.Value) latest = info.LastWriteTimeUtc;
        }
        return (companions.Order(StringComparer.OrdinalIgnoreCase).ToArray(), total,
            latest.HasValue ? new DateTimeOffset(latest.Value, TimeSpan.Zero) : null);
    }

    private static bool IsCompanionSuffix(string suffix)
    {
        if (suffix.Length == 0) return false;
        var ext = Path.GetExtension(suffix).ToLowerInvariant();
        if (ext is not (".pak" or ".utoc" or ".ucas" or ".sig")) return false;
        var prefix = suffix[..^ext.Length];
        return prefix.Length == 0 || (prefix.StartsWith("_s", StringComparison.OrdinalIgnoreCase) && prefix[2..].All(char.IsDigit));
    }
}

public static class DiagnosticReportWriter
{
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web)
    {
        WriteIndented = true,
        Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
    };

    public static (string JsonPath, string MarkdownPath) WriteRedacted(
        string outputDir,
        string gameDir,
        string build,
        ContainerScanResult scan,
        KnownAssetIndex? knownIndex,
        IReadOnlyList<string> redactedLogs)
    {
        if (!string.IsNullOrEmpty(gameDir))
            PathGuard.RequireOutside(outputDir, gameDir, "output_dir");
        var safeBuild = string.IsNullOrWhiteSpace(build) ? "unassociated" : string.Concat(build.Select(c => Path.GetInvalidFileNameChars().Contains(c) ? '_' : c));
        var reportDir = PathGuard.Resolve(outputDir, $"Library/SilverPalace/{safeBuild}/Reports");
        Directory.CreateDirectory(reportDir);

        var jsonPath = Path.Combine(reportDir, "diagnostic_report.json");
        var mdPath = Path.Combine(reportDir, "diagnostic_report.md");

        var payload = new
        {
            generatedAt = DateTimeOffset.UtcNow,
            gameBuild = build,
            summary = scan.Summary,
            knownIndex = knownIndex?.Metadata,
            keyMappings = scan.KeyMappings,
            keyIssues = scan.KeyIssues,
            containers = scan.Containers,
            logs = redactedLogs.TakeLast(300).ToArray(),
        };

        WriteAtomic(jsonPath, SecretRedactor.Redact(JsonSerializer.Serialize(payload, Json)));

        var sb = new StringBuilder();
        sb.AppendLine($"# DEDUCER Diagnostic Report ({build})");
        sb.AppendLine();
        sb.AppendLine($"Generated: {DateTimeOffset.UtcNow:O}");
        sb.AppendLine();
        sb.AppendLine("## Container Summary");
        sb.AppendLine($"- Total containers scanned: {scan.Summary.TotalContainers}");
        sb.AppendLine($"- Readable containers: {scan.Summary.ReadableContainers}");
        sb.AppendLine($"- Waiting for authorized key: {scan.Summary.WaitingForKeyContainers} (.pak locked: {scan.Summary.LockedPakContainers}, .utoc/.ucas locked: {scan.Summary.LockedUtocContainers})");
        sb.AppendLine($"- Missing file containers: {scan.Summary.MissingFileContainers}");
        sb.AppendLine($"- Error/unsupported containers: {scan.Summary.ErrorContainers}");
        if (knownIndex != null)
        {
            sb.AppendLine();
            sb.AppendLine("## Known Asset Index");
            sb.AppendLine($"- Source: `{knownIndex.Metadata.SourceFilename}` (Build: `{knownIndex.Metadata.SourceBuild}`, Date: `{knownIndex.Metadata.ReportDate}`)");
            sb.AppendLine($"- Valid rows: {knownIndex.Metadata.ValidRows} / Unique containers in TSV: {knownIndex.Metadata.UniqueContainers} / Unique paths: {knownIndex.Metadata.UniquePackagePaths}");
            if (knownIndex.Metadata.VersionMismatch)
                sb.AppendLine($"- WARNING: {knownIndex.Metadata.MismatchWarning}");
        }
        sb.AppendLine();
        sb.AppendLine("## Key GUID Statuses (Secrets Redacted)");
        foreach (var k in scan.KeyMappings)
            sb.AppendLine($"- `{k.FormattedGuid}` — `{k.Status}` (Source: {k.SourceName}, Containers: {k.ContainerNames.Count})");
        sb.AppendLine();
        sb.AppendLine("## Recent Logs");
        foreach (var log in redactedLogs.TakeLast(50))
            sb.AppendLine($"- {SecretRedactor.Redact(log)}");

        WriteAtomic(mdPath, SecretRedactor.Redact(sb.ToString()));
        return (jsonPath, mdPath);
    }

    private static void WriteAtomic(string target, string text)
    {
        var tmp = $"{target}.{Guid.NewGuid():N}.tmp";
        try
        {
            File.WriteAllText(tmp, text, new UTF8Encoding(false));
            File.Move(tmp, target, true);
        }
        catch
        {
            try { if (File.Exists(tmp)) File.Delete(tmp); } catch (IOException) { }
            throw;
        }
    }
}

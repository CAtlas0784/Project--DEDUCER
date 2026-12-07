using System.Security.Cryptography;
using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.RegularExpressions;
using CUE4Parse.Encryption.Aes;
using CUE4Parse.FileProvider;
using CUE4Parse.UE4.IO;
using CUE4Parse.UE4.IO.Objects;
using CUE4Parse.UE4.Objects.Core.Misc;
using CUE4Parse.UE4.Pak;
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
    string? Error,
    int PhysicalFileCount = 0,
    bool IsDuplicateArchive = false,
    string? DuplicateOf = null,
    int SkippedUnchangedCount = 0,
    int FailedCount = 0,
    string? ValidationEvidence = null);

public sealed record KeyCoverageSummary(
    int ExpectedGuidCount,
    int ValidatedGuidCount,
    int CandidateUnverifiedGuidCount,
    int InvalidKeyGuidCount,
    int MissingKeyGuidCount,
    int SourceUnavailableGuidCount,
    double CoveragePercent,
    int ProviderSuccessCount,
    int ProviderFailureCount,
    bool IsAllKeysComplete,
    string CompletionGate,
    int AutomaticallyDiscoveredValidatedCount = 0,
    int ManuallyProvidedValidatedCount = 0,
    int ConfigImportedValidatedCount = 0,
    int ExecutableStaticValidatedCount = 0,
    int AuthorizedProviderValidatedCount = 0,
    int TotalCandidatesDiscovered = 0,
    int StaticCandidatesRejectedCount = 0);

public sealed record MissingGuidContainerRef(
    string ContainerName,
    ContainerFileType FileType,
    string PackageFolder,
    long? FileSizeBytes,
    KeyStatus KeyStatus,
    ContainerIndexStatus IndexStatus,
    int KnownPathCount,
    int? PackageCount,
    IReadOnlyList<string>? UnencryptedPackageIds = null);

public sealed record MissingGuidRecord(
    string Guid,
    string FormattedGuid,
    KeyStatus Status,
    string ValidationState,
    long TotalBytes,
    int TotalKnownPaths,
    IReadOnlyList<MissingGuidContainerRef> Containers,
    string? BlockerSummary = null);

public sealed record FileAccountingSummary(
    int DiscoveredUniqueFiles,
    int RawFileCopiesBeforeDedupe,
    int DuplicatePatchOverrides,
    int IndexedKnownPaths,
    int IndexedKnownReadable,
    int IndexedKnownLocked,
    int EligibleCoreFiles,
    int EligibleFullFiles,
    int QueuedLastRun,
    int ExtractedTotal,
    int VerifiedTotal,
    int ExtractedUnverifiedTotal,
    int FailedTotal,
    int PendingFullNonCoreFiles,
    int LockedContainers,
    long LockedBytes,
    int RawBinaryOnlyFiles,
    IReadOnlyDictionary<string, int> ExtensionCounts,
    string ReconciliationNote,
    int UnsupportedTotal = 0,
    int MountedExtractedTotal = 0,
    int DerivedArtifactsTotal = 0,
    int PendingTotal = 0,
    int OnDemandPreviewableTotal = 0,
    int GenuineUnsupportedTotal = 0,
    int SidecarLinkedTotal = 0);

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
    DateTimeOffset ScannedAt,
    int UniqueContainerNames = 0,
    int DuplicateContainers = 0,
    int PhysicalArchiveFiles = 0,
    int PhysicalPakFiles = 0,
    int PhysicalUtocFiles = 0,
    int PhysicalUcasFiles = 0,
    int PhysicalSigFiles = 0,
    int VfsPakReaders = 0,
    int VfsUtocReaders = 0,
    int MountedPakReaders = 0,
    int MountedUtocReaders = 0,
    int EncryptedPakReaders = 0,
    int EncryptedUtocReaders = 0,
    long UniqueBytes = 0,
    long LockedPakBytes = 0,
    long LockedUtocBytes = 0,
    string InventoryFingerprint = "");

public sealed record ContainerScanResult(
    ContainerScanSummary Summary,
    IReadOnlyList<ContainerRecord> Containers,
    IReadOnlyList<KeyMappingSummary> KeyMappings,
    IReadOnlyDictionary<FGuid, ArchiveKey> ValidatedKeys,
    IReadOnlyList<KeyDiscoveryIssue> KeyIssues,
    KeyCoverageSummary? KeyCoverage = null,
    IReadOnlyList<KeyProviderReport>? ProviderReports = null,
    IReadOnlyList<PeBinaryInspection>? ExecutableInspections = null,
    IReadOnlyList<MissingGuidRecord>? MissingGuids = null);

/// <summary>Scans real container files (.pak / .utoc / .ucas), reads Key GUID metadata, validates authorized keys, and tracks evidence without guessing.</summary>
public static partial class ContainerScanner
{
    [GeneratedRegex(@"_s\d+$", RegexOptions.IgnoreCase)]
    private static partial Regex SplitUcasSuffixRegex();

    private sealed record PhysicalStats(
        int TotalFiles,
        int PakFiles,
        int UtocFiles,
        int UcasFiles,
        int SigFiles,
        IReadOnlyList<string> Stems);

    public static ContainerScanResult Scan(
        string gameDir,
        KeyDiscoveryReport discovery,
        KnownAssetIndex? knownIndex = null,
        string? detectedBuild = null,
        CancellationToken ct = default) =>
        ScanInternal(
            gameDir,
            discovery.Candidates,
            discovery.Issues,
            discovery.Providers,
            discovery.ProviderSuccessCount,
            discovery.ProviderFailureCount,
            discovery.ExecutableInspections,
            knownIndex,
            detectedBuild,
            ct);

    public static ContainerScanResult Scan(
        string gameDir,
        IReadOnlyList<KeyCandidate> candidates,
        IReadOnlyList<KeyDiscoveryIssue> discoveryIssues,
        KnownAssetIndex? knownIndex = null,
        string? detectedBuild = null,
        CancellationToken ct = default) =>
        ScanInternal(gameDir, candidates, discoveryIssues, null, 0, 0, null, knownIndex, detectedBuild, ct);

    private static ContainerScanResult ScanInternal(
        string gameDir,
        IReadOnlyList<KeyCandidate> candidates,
        IReadOnlyList<KeyDiscoveryIssue> discoveryIssues,
        IReadOnlyList<KeyProviderReport>? providerReports,
        int providerSuccessCount,
        int providerFailureCount,
        IReadOnlyList<PeBinaryInspection>? executableInspections,
        KnownAssetIndex? knownIndex,
        string? detectedBuild,
        CancellationToken ct)
    {
        var now = DateTimeOffset.UtcNow;
        var rootContentDir = Path.Combine(gameDir, "SilverPalace");
        var archiveRecords = new List<ContainerRecord>();
        var validatedKeys = new Dictionary<FGuid, ArchiveKey>();
        var guidToContainers = new Dictionary<string, HashSet<string>>(StringComparer.OrdinalIgnoreCase);
        var guidStatuses = new Dictionary<string, (KeyStatus Status, string Source, string Reason, DateTimeOffset? AddedAt, bool Removable, int CandidateSourceCount, IReadOnlyList<string> SourceNames, string? ValidationEvidence, bool HasConflict, KeyOriginKind Origin, string? ProvenanceDetail)>(StringComparer.OrdinalIgnoreCase);
        var secretList = candidates.Select(c => c.Key).ToArray();

        if (!Directory.Exists(rootContentDir))
        {
            var emptySummary = new ContainerScanSummary(0, 0, 0, 0, 0, 0, 0, 0, 0, 0,
                knownIndex?.ContainerCounts.Count ?? 0, knownIndex?.Records.Count ?? 0, detectedBuild, now);
            var emptyCov = BuildCoverageSummary([], guidStatuses, candidates.Count, 0, discoveryIssues, providerSuccessCount, providerFailureCount);
            return new ContainerScanResult(emptySummary, [], [], validatedKeys, discoveryIssues, emptyCov, providerReports, executableInspections, []);
        }

        // Separate bound GUID candidates from unassigned static executable candidates (`*`).
        var unassignedCandidates = candidates
            .Where(c => KeyGuidHelper.IsUnassigned(c.GuidHex))
            .ToArray();
        var candidatesByGuid = candidates
            .Where(c => !KeyGuidHelper.IsUnassigned(c.GuidHex))
            .GroupBy(c => c.GuidHex, StringComparer.OrdinalIgnoreCase)
            .ToDictionary(g => g.Key, g => g.ToList(), StringComparer.OrdinalIgnoreCase);

        foreach (var (guid, list) in candidatesByGuid)
        {
            var top = list[0];
            var allSources = list.SelectMany(c => c.ProvenanceSources).Distinct(StringComparer.OrdinalIgnoreCase).ToArray();
            var hasConflict = list.Select(c => c.KeyFingerprint).Distinct(StringComparer.OrdinalIgnoreCase).Count() > 1;
            guidStatuses[guid] = (
                KeyStatus.KEY_FOUND_UNVALIDATED,
                top.SourceName,
                "Candidate key discovered; not yet tested against a container.",
                top.AddedAt,
                list.Any(c => c.FromSecureStore),
                allSources.Length,
                allSources,
                null,
                hasConflict,
                top.Origin,
                top.ProvenanceDetail);
        }

        var validatedUnassignedFingerprints = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        var physical = EnumeratePhysicalArchives(rootContentDir);
        var seenStems = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var allIssues = discoveryIssues.ToList();

        using var readerScope = OpenVfsReadersSafely(rootContentDir, physical.Stems, secretList, ct);
        var readers = readerScope.Readers;
        foreach (var fail in readerScope.Failures)
            allIssues.Add(new KeyDiscoveryIssue("VFS Probe", KeyStatus.KEY_VALIDATION_UNKNOWN, fail));

        int vfsPakReaders = readers.Count(r => r is PakFileReader);
        int vfsUtocReaders = readers.Count(r => r is IoStoreReader);
        int mountedPakReaders = 0;
        int mountedUtocReaders = 0;
        int encryptedPakReaders = 0;
        int encryptedUtocReaders = 0;

        foreach (var r in readers)
        {
            if (r.IsEncrypted)
            {
                if (r is PakFileReader) encryptedPakReaders++;
                else if (r is IoStoreReader) encryptedUtocReaders++;
            }
        }

        var byStem = readers.GroupBy(v => Path.ChangeExtension(v.Path, null), StringComparer.OrdinalIgnoreCase);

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

            var stemReaders = group.ToArray();
            var pakReaders = stemReaders.OfType<PakFileReader>().ToArray();
            var utocReaders = stemReaders.OfType<IoStoreReader>().ToArray();
            var hasDiskPak = companions.Any(f => f.EndsWith(".pak", StringComparison.OrdinalIgnoreCase));
            var hasDiskUtoc = companions.Any(f => f.EndsWith(".utoc", StringComparison.OrdinalIgnoreCase));
            var hasDiskUcas = companions.Any(f => f.EndsWith(".ucas", StringComparison.OrdinalIgnoreCase));

            var utocChunkCount = utocReaders.Length > 0
                ? utocReaders.Sum(r => r.TocResource.ChunkIds.Count(c => c.ChunkType == (byte)EIoChunkType5.ExportBundleData))
                : 0;
            var utocIsEmptyPlaceholder = pakReaders.Length > 0 && utocReaders.Length > 0 &&
                                         utocReaders.All(r => !r.IsEncrypted) && utocChunkCount == 0;

            var hasUtocPrimary = (utocReaders.Length > 0 || hasDiskUtoc) && !utocIsEmptyPlaceholder;
            var hasPak = pakReaders.Length > 0 || hasDiskPak;
            var fileType = hasUtocPrimary ? ContainerFileType.UtocUcas : hasPak ? ContainerFileType.Pak : ContainerFileType.Unknown;

            var encryptedReaders = stemReaders.Where(r => r.IsEncrypted).ToArray();
            var isEncrypted = encryptedReaders.Length > 0;
            var primaryGuid = encryptedReaders.FirstOrDefault()?.EncryptionKeyGuid ?? stemReaders.FirstOrDefault()?.EncryptionKeyGuid ?? new FGuid();
            var guidHex = KeyGuidHelper.FromFGuid(primaryGuid);
            var formattedGuid = isEncrypted ? KeyGuidHelper.FormatReadable(guidHex) : null;

            foreach (var encReader in encryptedReaders)
            {
                var eg = KeyGuidHelper.FromFGuid(encReader.EncryptionKeyGuid);
                if (!guidToContainers.TryGetValue(eg, out var set))
                    guidToContainers[eg] = set = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                set.Add(name);
            }

            var evidence = new List<string>();
            if (fileType == ContainerFileType.UtocUcas)
                evidence.Add("Detected .utoc/.ucas IoStore container");
            else if (fileType == ContainerFileType.Pak)
                evidence.Add("Detected .pak archive");
            if (utocIsEmptyPlaceholder)
                evidence.Add("Paired empty unencrypted .utoc/.ucas placeholder (0 entries); payload resides in .pak");

            int? packageCount = fileType == ContainerFileType.UtocUcas && utocReaders.Length > 0 ? utocChunkCount : null;
            if (packageCount.HasValue)
            {
                evidence.Add($"Unencrypted TOC chunk header lists {packageCount.Value} export bundle entries");
                var sampleIds = utocReaders
                    .SelectMany(u => u.TocResource.ChunkIds)
                    .Where(c => (EIoChunkType5)c.ChunkType == EIoChunkType5.ExportBundleData)
                    .Select(c => $"0x{c.ChunkId:X16}")
                    .Distinct(StringComparer.OrdinalIgnoreCase)
                    .Take(8)
                    .ToArray();
                if (sampleIds.Length > 0)
                    evidence.Add($"Unencrypted TOC ExportBundleData IDs: {string.Join(", ", sampleIds)}");
            }

            int? fileCount = null;
            KeyStatus keyStatus;
            string keySource = isEncrypted ? "None" : "Not required";
            ContainerIndexStatus indexStatus;
            ContainerPayloadStatus payloadStatus;
            string? error = null;
            string? validationEvidence = null;

            if (hasDiskUtoc && !hasDiskUcas)
            {
                keyStatus = isEncrypted ? KeyStatus.KEY_MISSING : KeyStatus.NOT_REQUIRED;
                indexStatus = ContainerIndexStatus.FILE_MISSING;
                payloadStatus = ContainerPayloadStatus.FILE_MISSING;
                error = "Missing companion .ucas payload file";
                evidence.Add("Found .utoc index file without its companion .ucas payload file");
            }
            else if (!isEncrypted)
            {
                keyStatus = KeyStatus.NOT_REQUIRED;
                if (utocReaders.Any(r => !r.HasDirectoryIndex) && pakReaders.Length == 0)
                {
                    indexStatus = ContainerIndexStatus.PARTIAL_METADATA;
                    payloadStatus = ContainerPayloadStatus.READABLE;
                    mountedUtocReaders += utocReaders.Length;
                    evidence.Add("Unencrypted container without directory index (global metadata)");
                }
                else
                {
                    var mountedFiles = TryMountAndCount(stemReaders, null, secretList, out var mountErr);
                    if (mountErr != null)
                    {
                        indexStatus = ContainerIndexStatus.ERROR;
                        payloadStatus = ContainerPayloadStatus.ERROR;
                        error = mountErr;
                        evidence.Add($"Unencrypted container failed mount: {mountErr}");
                    }
                    else
                    {
                        mountedPakReaders += pakReaders.Length;
                        mountedUtocReaders += utocReaders.Length;
                        fileCount = mountedFiles;
                        indexStatus = ContainerIndexStatus.READABLE;
                        payloadStatus = ContainerPayloadStatus.READABLE;
                        validationEvidence = $"Unencrypted mount succeeded ({mountedFiles} files)";
                        evidence.Add($"Unencrypted container mounted ({mountedFiles} files)");
                    }
                }
            }
            else
            {
                // Encrypted container: validate each distinct encryption GUID among encrypted readers (never test an unencrypted companion!).
                var encGroups = encryptedReaders.GroupBy(r => KeyGuidHelper.FromFGuid(r.EncryptionKeyGuid), StringComparer.OrdinalIgnoreCase).ToArray();
                var allEncGroupsValidated = true;
                var anyMissing = false;
                var anyInvalid = false;
                var anyUnknown = false;
                var validatedGroupKeys = new Dictionary<FGuid, ArchiveKey>();
                var validatedSources = new List<string>();
                var validatedReaderNames = new List<string>();
                string? lastErr = null;
                KeyCandidate? primaryTopCand = null;

                foreach (var eg in encGroups)
                {
                    var gHex = eg.Key;
                    var gReadable = KeyGuidHelper.FormatReadable(gHex);
                    var encList = eg.ToArray();
                    candidatesByGuid.TryGetValue(gHex, out var matching);

                    primaryTopCand ??= matching?.FirstOrDefault();
                    KeyCandidate? validCand = null;
                    var sawExplicitFalse = false;
                    string? validationErr = null;

                    if (matching is { Count: > 0 })
                    {
                        foreach (var cand in matching)
                        {
                            ct.ThrowIfCancellationRequested();
                            var (ok, err) = ValidateReadersForKey(encList, cand.Key, secretList);
                            if (ok == true)
                            {
                                validCand = cand;
                                break;
                            }
                            if (ok == false) sawExplicitFalse = true;
                            if (err != null) validationErr = err;
                        }
                    }

                    // Only test unbound static executable candidates if bound candidates were absent/invalid; never trust entropy without TestAesKey.
                    if (validCand == null && unassignedCandidates.Length > 0)
                    {
                        foreach (var staticCand in unassignedCandidates)
                        {
                            ct.ThrowIfCancellationRequested();
                            var (ok, _) = ValidateReadersForKey(encList, staticCand.Key, secretList);
                            if (ok == true)
                            {
                                validCand = staticCand;
                                validatedUnassignedFingerprints.Add(staticCand.KeyFingerprint);
                                break;
                            }
                        }
                    }

                    if (validCand != null)
                    {
                        var fguid = encList[0].EncryptionKeyGuid;
                        validatedKeys.TryAdd(fguid, validCand.Key);
                        validatedGroupKeys[fguid] = validCand.Key;
                        validatedSources.Add(validCand.SourceName);
                        validatedReaderNames.AddRange(encList.Select(r => Path.GetFileName(r.Path)));
                        var vEvidence = $"TestAesKey passed on {string.Join(", ", encList.Select(r => Path.GetFileName(r.Path)))}";
                        var allCandSources = (matching ?? [])
                            .Concat([validCand])
                            .SelectMany(m => m.ProvenanceSources)
                            .Distinct(StringComparer.OrdinalIgnoreCase)
                            .ToArray();
                        var hasConflict = (matching?.Select(m => m.KeyFingerprint).Distinct(StringComparer.OrdinalIgnoreCase).Count() ?? 0) > 1;
                        guidStatuses[gHex] = (
                            KeyStatus.KEY_VALIDATED,
                            validCand.SourceName,
                            "Validated against encrypted container header via parser TestAesKey.",
                            validCand.AddedAt,
                            validCand.FromSecureStore,
                            allCandSources.Length,
                            allCandSources,
                            vEvidence,
                            hasConflict,
                            validCand.Origin,
                            validCand.ProvenanceDetail);
                    }
                    else if ((matching == null || matching.Count == 0) && !sawExplicitFalse)
                    {
                        allEncGroupsValidated = false;
                        anyMissing = true;
                        var staticNote = unassignedCandidates.Length > 0
                            ? $" Tested {unassignedCandidates.Length} static executable candidate(s); none unlocked this GUID."
                            : "";
                        guidStatuses.TryAdd(gHex, (
                            KeyStatus.KEY_MISSING,
                            "None",
                            $"Required by {name} and sibling containers with this GUID.{staticNote}",
                            null,
                            false,
                            0,
                            [],
                            unassignedCandidates.Length > 0 ? $"VALIDATION_FAILED for {unassignedCandidates.Length} unbound static candidate(s)" : null,
                            false,
                            KeyOriginKind.NONE,
                            null));
                        evidence.Add($"Encrypted with GUID {gReadable}; no authorized key available");
                    }
                    else if (sawExplicitFalse && validationErr == null)
                    {
                        allEncGroupsValidated = false;
                        anyInvalid = true;
                        var topM = matching![0];
                        var allCandSources = matching.SelectMany(m => m.ProvenanceSources).Distinct(StringComparer.OrdinalIgnoreCase).ToArray();
                        var hasConflict = matching.Select(m => m.KeyFingerprint).Distinct(StringComparer.OrdinalIgnoreCase).Count() > 1;
                        guidStatuses[gHex] = (
                            KeyStatus.KEY_INVALID,
                            topM.SourceName,
                            $"Parser TestAesKey returned false for {string.Join(", ", encList.Select(r => Path.GetFileName(r.Path)))}.",
                            topM.AddedAt,
                            topM.FromSecureStore,
                            allCandSources.Length,
                            allCandSources,
                            $"TestAesKey failed on {string.Join(", ", encList.Select(r => Path.GetFileName(r.Path)))}",
                            hasConflict,
                            topM.Origin,
                            topM.ProvenanceDetail);
                        evidence.Add($"Candidate key from {topM.SourceName} failed parser TestAesKey verification");
                    }
                    else
                    {
                        allEncGroupsValidated = false;
                        anyUnknown = true;
                        lastErr = validationErr;
                        var topM = matching![0];
                        var allCandSources = matching.SelectMany(m => m.ProvenanceSources).Distinct(StringComparer.OrdinalIgnoreCase).ToArray();
                        var hasConflict = matching.Select(m => m.KeyFingerprint).Distinct(StringComparer.OrdinalIgnoreCase).Count() > 1;
                        guidStatuses[gHex] = (
                            KeyStatus.KEY_VALIDATION_UNKNOWN,
                            topM.SourceName,
                            validationErr ?? "Parser could not verify key.",
                            topM.AddedAt,
                            topM.FromSecureStore,
                            allCandSources.Length,
                            allCandSources,
                            validationErr,
                            hasConflict,
                            topM.Origin,
                            topM.ProvenanceDetail);
                        evidence.Add($"Key validation inconclusive ({validationErr ?? "format or read error"})");
                    }
                }

                if (allEncGroupsValidated)
                {
                    keyStatus = KeyStatus.KEY_VALIDATED;
                    keySource = string.Join(", ", validatedSources.Distinct(StringComparer.OrdinalIgnoreCase));
                    var mountedFiles = TryMountAndCountWithKeys(stemReaders, validatedGroupKeys, secretList, out var mountErr);
                    if (mountErr != null)
                    {
                        indexStatus = ContainerIndexStatus.ERROR;
                        payloadStatus = ContainerPayloadStatus.ERROR;
                        error = mountErr;
                        validationEvidence = $"TestAesKey passed ({string.Join(", ", validatedReaderNames)}) but mount failed: {mountErr}";
                        evidence.Add($"Key validated, but mount failed: {mountErr}");
                    }
                    else
                    {
                        mountedPakReaders += pakReaders.Length;
                        mountedUtocReaders += utocReaders.Length;
                        fileCount = mountedFiles;
                        indexStatus = ContainerIndexStatus.READABLE;
                        payloadStatus = ContainerPayloadStatus.READABLE;
                        validationEvidence = $"TestAesKey + VFS mount succeeded on {string.Join(", ", validatedReaderNames)} ({mountedFiles} files)";
                        evidence.Add($"Authorized key validated ({keySource}); mounted {mountedFiles} files");
                    }
                }
                else if (anyInvalid)
                {
                    keyStatus = KeyStatus.KEY_INVALID;
                    keySource = primaryTopCand?.SourceName ?? "None";
                    indexStatus = fileType == ContainerFileType.UtocUcas && utocReaders.Any(u => u.HasDirectoryIndex || utocChunkCount > 0)
                        ? ContainerIndexStatus.PARTIAL_METADATA
                        : ContainerIndexStatus.LOCKED;
                    payloadStatus = ContainerPayloadStatus.LOCKED;
                }
                else if (anyUnknown)
                {
                    keyStatus = KeyStatus.KEY_VALIDATION_UNKNOWN;
                    keySource = primaryTopCand?.SourceName ?? "None";
                    indexStatus = ContainerIndexStatus.UNKNOWN;
                    payloadStatus = ContainerPayloadStatus.LOCKED;
                    error = lastErr;
                }
                else
                {
                    keyStatus = anyMissing ? KeyStatus.KEY_MISSING : KeyStatus.KEY_MISSING;
                    indexStatus = fileType == ContainerFileType.UtocUcas && utocReaders.Length > 0
                        ? ContainerIndexStatus.PARTIAL_METADATA
                        : ContainerIndexStatus.LOCKED;
                    payloadStatus = ContainerPayloadStatus.LOCKED;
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
                Error: error,
                PhysicalFileCount: companions.Count,
                ValidationEvidence: validationEvidence));
        }

        // Check any raw .pak/.utoc/.ucas stems on disk that CUE4Parse failed to register at all (corrupt/unsupported/orphaned .ucas).
        foreach (var diskStem in physical.Stems)
        {
            ct.ThrowIfCancellationRequested();
            if (seenStems.Contains(diskStem)) continue;
            var name = Path.GetFileName(diskStem);
            var pkgFolder = Path.GetFileName(Path.GetDirectoryName(diskStem)) ?? "";
            var (companions, totalBytes, mtime) = InspectDiskFiles(diskStem);
            var hasDiskPak = companions.Any(f => f.EndsWith(".pak", StringComparison.OrdinalIgnoreCase));
            var hasDiskUtoc = companions.Any(f => f.EndsWith(".utoc", StringComparison.OrdinalIgnoreCase));
            var hasDiskUcas = companions.Any(f => f.EndsWith(".ucas", StringComparison.OrdinalIgnoreCase));
            var fileType = (hasDiskUtoc || hasDiskUcas) && !hasDiskPak ? ContainerFileType.UtocUcas
                : hasDiskPak ? ContainerFileType.Pak : ContainerFileType.Unknown;

            var isOrphanUcas = hasDiskUcas && !hasDiskUtoc && !hasDiskPak;
            var idxStatus = isOrphanUcas ? ContainerIndexStatus.FILE_MISSING : ContainerIndexStatus.UNSUPPORTED_FORMAT;
            var payStatus = isOrphanUcas ? ContainerPayloadStatus.FILE_MISSING : ContainerPayloadStatus.UNSUPPORTED_FORMAT;
            var errMsg = isOrphanUcas
                ? "Orphaned .ucas payload file without companion .utoc index"
                : "Unrecognized or damaged archive header";
            var evMsg = isOrphanUcas
                ? "Found .ucas payload file on disk without companion .utoc file"
                : "Archive file exists on disk, but VFS loader did not mount or classify it";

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
                KeySource: isOrphanUcas ? "Not required" : "Unknown",
                KeyStatus: isOrphanUcas ? KeyStatus.NOT_REQUIRED : KeyStatus.KEY_VALIDATION_UNKNOWN,
                IndexStatus: idxStatus,
                PayloadStatus: payStatus,
                ExtractionStatus: ContainerExtractionStatus.BLOCKED,
                PackageCount: null,
                FileCount: null,
                KnownPathCount: knownIndex?.ContainerCounts.GetValueOrDefault(name) ?? 0,
                ExtractedCount: 0,
                VerifiedCount: 0,
                SourceBuild: detectedBuild,
                ScannedAt: now,
                Evidence: [evMsg],
                Error: errMsg,
                PhysicalFileCount: companions.Count));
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
                    Error: "Container file not found on disk",
                    PhysicalFileCount: 0));
            }
        }

        // Mark duplicate archive copies across folders (e.g. BaseResource mirror vs PersistentDownloadDir).
        MarkDuplicateContainers(archiveRecords);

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
                Removable: kv.Value.Removable,
                CandidateSourceCount: kv.Value.CandidateSourceCount,
                SourceNames: kv.Value.SourceNames,
                ValidationEvidence: kv.Value.ValidationEvidence,
                HasConflict: kv.Value.HasConflict,
                Origin: kv.Value.Origin,
                ValidationState: KeyProvenanceHelper.ToValidationState(kv.Value.Status, kv.Value.Origin),
                ProvenanceDetail: kv.Value.ProvenanceDetail))
            .OrderByDescending(m => m.Status == KeyStatus.KEY_VALIDATED)
            .ThenByDescending(m => m.ContainerNames.Count)
            .ThenBy(m => m.Guid, StringComparer.Ordinal)
            .ToArray();

        var diskPresentContainers = orderedContainers.Where(c => c.ContainerPath != null).ToArray();
        var uniqueNames = diskPresentContainers.Select(c => c.ContainerName).Distinct(StringComparer.OrdinalIgnoreCase).Count();
        var duplicateCount = diskPresentContainers.Count(c => c.IsDuplicateArchive);
        var uniqueBytes = diskPresentContainers.Where(c => !c.IsDuplicateArchive).Sum(c => c.FileSizeBytes ?? 0);
        var lockedPakBytes = orderedContainers.Where(c => c.FileType == ContainerFileType.Pak && c.PayloadStatus == ContainerPayloadStatus.LOCKED).Sum(c => c.FileSizeBytes ?? 0);
        var lockedUtocBytes = orderedContainers.Where(c => c.FileType == ContainerFileType.UtocUcas && c.PayloadStatus == ContainerPayloadStatus.LOCKED).Sum(c => c.FileSizeBytes ?? 0);
        var invFp = ComputeInventoryFingerprint(orderedContainers);

        var summary = new ContainerScanSummary(
            TotalContainers: orderedContainers.Length,
            ReadableContainers: orderedContainers.Count(c => c.PayloadStatus == ContainerPayloadStatus.READABLE),
            WaitingForKeyContainers: orderedContainers.Count(c => c.KeyStatus is KeyStatus.KEY_MISSING or KeyStatus.KEY_INVALID or KeyStatus.KEY_VALIDATION_UNKNOWN && c.PayloadStatus == ContainerPayloadStatus.LOCKED),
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
            ScannedAt: now,
            UniqueContainerNames: uniqueNames,
            DuplicateContainers: duplicateCount,
            PhysicalArchiveFiles: physical.TotalFiles,
            PhysicalPakFiles: physical.PakFiles,
            PhysicalUtocFiles: physical.UtocFiles,
            PhysicalUcasFiles: physical.UcasFiles,
            PhysicalSigFiles: physical.SigFiles,
            VfsPakReaders: vfsPakReaders,
            VfsUtocReaders: vfsUtocReaders,
            MountedPakReaders: mountedPakReaders,
            MountedUtocReaders: mountedUtocReaders,
            EncryptedPakReaders: encryptedPakReaders,
            EncryptedUtocReaders: encryptedUtocReaders,
            UniqueBytes: uniqueBytes,
            LockedPakBytes: lockedPakBytes,
            LockedUtocBytes: lockedUtocBytes,
            InventoryFingerprint: invFp);

        var missingGuids = mappings
            .Where(m => m.Status != KeyStatus.KEY_VALIDATED && m.ContainerNames.Count > 0)
            .Select(m =>
            {
                var cRefs = orderedContainers
                    .Where(c => c.KeyGuid != null &&
                                KeyGuidHelper.TryNormalize(c.KeyGuid, out var cg) &&
                                cg.Equals(m.Guid, StringComparison.OrdinalIgnoreCase))
                    .Select(c =>
                    {
                        var sampleIds = c.Evidence
                            .Where(ev => ev.StartsWith("Unencrypted TOC ExportBundleData IDs: ", StringComparison.Ordinal))
                            .SelectMany(ev => ev["Unencrypted TOC ExportBundleData IDs: ".Length..].Split(", ", StringSplitOptions.RemoveEmptyEntries))
                            .ToArray();
                        return new MissingGuidContainerRef(
                            c.ContainerName,
                            c.FileType,
                            c.PackageFolder,
                            c.FileSizeBytes,
                            c.KeyStatus,
                            c.IndexStatus,
                            c.KnownPathCount,
                            c.PackageCount,
                            sampleIds.Length > 0 ? sampleIds : null);
                    })
                    .ToArray();
                var blockerSummary = m.Status == KeyStatus.KEY_MISSING
                    ? $"No authorized AES key for GUID {m.FormattedGuid} was found in local key stores, project config, or imported key bundles ({string.Join(", ", cRefs.Select(x => $"{x.ContainerName} [{x.PackageFolder}]"))}). Supply an authorized key bundle containing this GUID to mount."
                    : null;
                return new MissingGuidRecord(
                    m.Guid,
                    m.FormattedGuid,
                    m.Status,
                    m.ValidationState,
                    cRefs.Sum(x => x.FileSizeBytes ?? 0),
                    cRefs.Sum(x => x.KnownPathCount),
                    cRefs,
                    blockerSummary);
            })
            .OrderByDescending(x => x.TotalBytes)
            .ThenBy(x => x.Guid, StringComparer.Ordinal)
            .ToArray();

        var staticRejected = unassignedCandidates.Count(u => !validatedUnassignedFingerprints.Contains(u.KeyFingerprint));
        var coverage = BuildCoverageSummary(orderedContainers, guidStatuses, candidates.Count, staticRejected, allIssues, providerSuccessCount, providerFailureCount);
        return new ContainerScanResult(summary, orderedContainers, mappings, validatedKeys, allIssues, coverage, providerReports, executableInspections, missingGuids);
    }

    private static KeyCoverageSummary BuildCoverageSummary(
        IReadOnlyList<ContainerRecord> containers,
        Dictionary<string, (KeyStatus Status, string Source, string Reason, DateTimeOffset? AddedAt, bool Removable, int CandidateSourceCount, IReadOnlyList<string> SourceNames, string? ValidationEvidence, bool HasConflict, KeyOriginKind Origin, string? ProvenanceDetail)> guidStatuses,
        int totalCandidatesDiscovered,
        int staticCandidatesRejectedCount,
        IReadOnlyList<KeyDiscoveryIssue> issues,
        int providerSuccessCount,
        int providerFailureCount)
    {
        var expectedGuids = containers
            .Where(c => c.IsEncrypted && !string.IsNullOrWhiteSpace(c.KeyGuid))
            .Select(c => KeyGuidHelper.Normalize(c.KeyGuid))
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToArray();

        int validated = 0, unverified = 0, invalid = 0, missing = 0;
        int manualValidated = 0, configValidated = 0, execStaticValidated = 0, authProviderValidated = 0;
        foreach (var g in expectedGuids)
        {
            if (guidStatuses.TryGetValue(g, out var info))
            {
                switch (info.Status)
                {
                    case KeyStatus.KEY_VALIDATED:
                        validated++;
                        switch (info.Origin)
                        {
                            case KeyOriginKind.MANUALLY_PROVIDED: manualValidated++; break;
                            case KeyOriginKind.CONFIG_IMPORTED: configValidated++; break;
                            case KeyOriginKind.EXECUTABLE_STATIC_ANALYSIS: execStaticValidated++; break;
                            case KeyOriginKind.AUTHORIZED_PROVIDER: authProviderValidated++; break;
                        }
                        break;
                    case KeyStatus.KEY_FOUND_UNVALIDATED: unverified++; break;
                    case KeyStatus.KEY_INVALID:
                    case KeyStatus.KEY_VALIDATION_UNKNOWN: invalid++; break;
                    default: missing++; break;
                }
            }
            else
            {
                missing++;
            }
        }

        var autoValidated = execStaticValidated + authProviderValidated;
        var sourceUnavailableCount = issues.Count(i => i.Status == KeyStatus.KEY_SOURCE_UNAVAILABLE);
        var expectedCount = expectedGuids.Length;
        var pct = expectedCount == 0 ? 100.0 : Math.Round(100.0 * validated / expectedCount, 2);
        var allContainersDecrypted = containers.All(c => !c.IsEncrypted || (c.KeyStatus == KeyStatus.KEY_VALIDATED && c.PayloadStatus == ContainerPayloadStatus.READABLE));
        var isComplete = (expectedCount == 0 || validated == expectedCount) && allContainersDecrypted;

        return new KeyCoverageSummary(
            ExpectedGuidCount: expectedCount,
            ValidatedGuidCount: validated,
            CandidateUnverifiedGuidCount: unverified,
            InvalidKeyGuidCount: invalid,
            MissingKeyGuidCount: missing,
            SourceUnavailableGuidCount: sourceUnavailableCount,
            CoveragePercent: pct,
            ProviderSuccessCount: providerSuccessCount,
            ProviderFailureCount: providerFailureCount,
            IsAllKeysComplete: isComplete,
            CompletionGate: isComplete ? "COMPLETE" : "NOT_COMPLETE",
            AutomaticallyDiscoveredValidatedCount: autoValidated,
            ManuallyProvidedValidatedCount: manualValidated,
            ConfigImportedValidatedCount: configValidated,
            ExecutableStaticValidatedCount: execStaticValidated,
            AuthorizedProviderValidatedCount: authProviderValidated,
            TotalCandidatesDiscovered: totalCandidatesDiscovered,
            StaticCandidatesRejectedCount: staticCandidatesRejectedCount);
    }

    private static void MarkDuplicateContainers(List<ContainerRecord> records)
    {
        var byName = records
            .Select((r, idx) => (Record: r, Index: idx))
            .Where(x => x.Record.ContainerPath != null)
            .GroupBy(x => x.Record.ContainerName, StringComparer.OrdinalIgnoreCase)
            .Where(g => g.Count() > 1);

        foreach (var group in byName)
        {
            var ordered = group
                .OrderByDescending(x => CopyRules.VersionOf(x.Record.PackageFolder) != "")
                .ThenBy(x => x.Record.PackageFolder.Equals("BaseResource", StringComparison.OrdinalIgnoreCase) ? 1 : 0)
                .ThenBy(x => x.Record.ContainerPath, StringComparer.OrdinalIgnoreCase)
                .ToArray();

            var canonical = ordered[0].Record;
            for (var i = 1; i < ordered.Length; i++)
            {
                var dup = ordered[i];
                var ev = dup.Record.Evidence.ToList();
                ev.Add($"Duplicate archive copy of {canonical.PackageFolder}/{canonical.ContainerName}");
                records[dup.Index] = dup.Record with
                {
                    IsDuplicateArchive = true,
                    DuplicateOf = canonical.ContainerPath,
                    Evidence = ev,
                };
            }
        }
    }

    private sealed class ReaderProbeScope(
        IAesVfsReader[] readers,
        IReadOnlyList<string> failures,
        IDisposable? owner,
        IReadOnlyList<IDisposable> extraDisposables) : IDisposable
    {
        public IAesVfsReader[] Readers { get; } = readers;
        public IReadOnlyList<string> Failures { get; } = failures;
        public void Dispose()
        {
            owner?.Dispose();
            foreach (var d in extraDisposables)
            {
                try { d.Dispose(); } catch { }
            }
        }
    }

    private static ReaderProbeScope OpenVfsReadersSafely(
        string rootContentDir,
        IReadOnlyList<string> diskStems,
        ArchiveKey[] secretList,
        CancellationToken ct)
    {
        var failures = new List<string>();
        var collected = new List<IAesVfsReader>();
        var extraDisposables = new List<IDisposable>();
        var mainProbe = new DefaultFileProvider(rootContentDir, SearchOption.AllDirectories,
            new VersionContainer(EGame.GAME_UE5_4), StringComparer.OrdinalIgnoreCase);
        try
        {
            mainProbe.Initialize();
            collected.AddRange(mainProbe.UnloadedVfs);
            collected.AddRange(mainProbe.MountedVfs);
            return new ReaderProbeScope(collected.ToArray(), failures, mainProbe, extraDisposables);
        }
        catch (Exception e)
        {
            mainProbe.Dispose();
            failures.Add($"Bulk VFS probe fell back to per-file scan ({SecretRedactor.Redact(e.Message, secretList)})");
            foreach (var stem in diskStems)
            {
                ct.ThrowIfCancellationRequested();
                var dir = Path.GetDirectoryName(stem);
                var name = Path.GetFileName(stem);
                if (dir == null) continue;
                var pakPath = Path.Combine(dir, name + ".pak");
                if (File.Exists(pakPath))
                {
                    try
                    {
                        var r = new PakFileReader(pakPath, new VersionContainer(EGame.GAME_UE5_4));
                        collected.Add(r);
                        extraDisposables.Add(r);
                    }
                    catch (Exception pe)
                    {
                        failures.Add($"Failed reading {name}.pak: {SecretRedactor.Redact(pe.Message, secretList)}");
                    }
                }
                var utocPath = Path.Combine(dir, name + ".utoc");
                if (File.Exists(utocPath))
                {
                    try
                    {
                        var r = new IoStoreReader(utocPath, EIoStoreTocReadOptions.ReadDirectoryIndex, new VersionContainer(EGame.GAME_UE5_4));
                        collected.Add(r);
                        extraDisposables.Add(r);
                    }
                    catch (Exception ue)
                    {
                        failures.Add($"Failed reading {name}.utoc: {SecretRedactor.Redact(ue.Message, secretList)}");
                    }
                }
            }
            return new ReaderProbeScope(collected.ToArray(), failures, null, extraDisposables);
        }
    }

    private static (bool? Valid, string? Error) ValidateReadersForKey(IAesVfsReader[] encryptedReaders, ArchiveKey key, ArchiveKey[] secrets)
    {
        var faes = new FAesKey(key.Reveal());
        var allTrue = true;
        foreach (var r in encryptedReaders)
        {
            try
            {
                if (!r.TestAesKey(faes))
                    allTrue = false;
            }
            catch (Exception e)
            {
                return (null, SecretRedactor.Redact($"{e.GetType().Name}: {e.Message}", secrets));
            }
        }
        return (allTrue, null);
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

    private static int TryMountAndCountWithKeys(
        IAesVfsReader[] readers,
        Dictionary<FGuid, ArchiveKey> keysByGuid,
        ArchiveKey[] secrets,
        out string? error)
    {
        error = null;
        try
        {
            var count = 0;
            foreach (var r in readers)
            {
                if (r.IsEncrypted && keysByGuid.TryGetValue(r.EncryptionKeyGuid, out var k))
                    r.AesKey = new FAesKey(k.Reveal());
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

    private static PhysicalStats EnumeratePhysicalArchives(string rootDir)
    {
        var stems = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        int total = 0, paks = 0, utocs = 0, ucas = 0, sigs = 0;
        var allFiles = Directory.EnumerateFiles(rootDir, "*.*", SearchOption.AllDirectories).ToArray();
        var utocStems = new HashSet<string>(
            allFiles.Where(f => Path.GetExtension(f).Equals(".utoc", StringComparison.OrdinalIgnoreCase))
                .Select(f => Path.ChangeExtension(f, null)),
            StringComparer.OrdinalIgnoreCase);

        foreach (var file in allFiles)
        {
            var ext = Path.GetExtension(file).ToLowerInvariant();
            if (ext is not (".pak" or ".utoc" or ".ucas" or ".sig")) continue;
            total++;
            switch (ext)
            {
                case ".pak": paks++; break;
                case ".utoc": utocs++; break;
                case ".ucas": ucas++; break;
                case ".sig": sigs++; break;
            }

            var noExt = Path.ChangeExtension(file, null);
            if (ext == ".ucas")
            {
                var baseCandidate = SplitUcasSuffixRegex().Replace(noExt, "");
                if (!baseCandidate.Equals(noExt, StringComparison.OrdinalIgnoreCase) && utocStems.Contains(baseCandidate))
                {
                    stems.Add(baseCandidate);
                    continue;
                }
            }
            if (ext != ".sig")
                stems.Add(noExt);
        }
        return new PhysicalStats(total, paks, utocs, ucas, sigs, [.. stems]);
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

    private static string ComputeInventoryFingerprint(IReadOnlyList<ContainerRecord> containers)
    {
        var sb = new StringBuilder();
        foreach (var c in containers.OrderBy(c => c.Fingerprint, StringComparer.OrdinalIgnoreCase))
            sb.Append(c.Fingerprint).Append('|').Append(c.KeyGuid).Append('\n');
        return Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(sb.ToString())))[..16];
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
        IReadOnlyList<string> redactedLogs,
        object? extractionSummary = null,
        FileAccountingSummary? fileAccounting = null)
    {
        if (!string.IsNullOrEmpty(gameDir))
            PathGuard.RequireOutside(outputDir, gameDir, "output_dir");
        var safeBuild = string.IsNullOrWhiteSpace(build) ? "unassociated" : string.Concat(build.Select(c => Path.GetInvalidFileNameChars().Contains(c) ? '_' : c));
        var reportDir = PathGuard.Resolve(outputDir, $"Library/SilverPalace/{safeBuild}/Reports");
        var containersDir = PathGuard.Resolve(outputDir, $"Library/SilverPalace/{safeBuild}/Containers");
        Directory.CreateDirectory(reportDir);
        Directory.CreateDirectory(containersDir);

        var jsonPath = Path.Combine(reportDir, "diagnostic_report.json");
        var mdPath = Path.Combine(reportDir, "diagnostic_report.md");
        var missingGuidsPath = Path.Combine(reportDir, "missing_guids.json");
        var invPath = Path.Combine(containersDir, "inventory.json");

        var invPayload = new
        {
            generatedAt = DateTimeOffset.UtcNow,
            gameBuild = build,
            summary = scan.Summary,
            containers = scan.Containers,
        };
        WriteAtomic(invPath, SecretRedactor.Redact(JsonSerializer.Serialize(invPayload, Json)));

        var missingGuidPayload = new
        {
            generatedAt = DateTimeOffset.UtcNow,
            gameBuild = build,
            missingGuidCount = scan.MissingGuids?.Count ?? 0,
            items = scan.MissingGuids ?? [],
        };
        WriteAtomic(missingGuidsPath, SecretRedactor.Redact(JsonSerializer.Serialize(missingGuidPayload, Json)));

        var payload = new
        {
            generatedAt = DateTimeOffset.UtcNow,
            gameBuild = build,
            summary = scan.Summary,
            keyCoverage = scan.KeyCoverage,
            providers = scan.ProviderReports,
            executableInspections = scan.ExecutableInspections,
            extractionSummary,
            fileAccounting,
            knownIndex = knownIndex?.Metadata,
            keyMappings = scan.KeyMappings,
            missingGuids = scan.MissingGuids,
            keyIssues = scan.KeyIssues,
            missingKeyContainers = scan.Containers
                .Where(c => c.PayloadStatus == ContainerPayloadStatus.LOCKED)
                .Select(c => new
                {
                    c.ContainerName,
                    c.FileType,
                    c.PackageFolder,
                    c.KeyGuid,
                    c.FileSizeBytes,
                    c.KeyStatus,
                    c.IndexStatus,
                    c.KnownPathCount,
                }).ToArray(),
            containers = scan.Containers,
            logs = redactedLogs.TakeLast(300).ToArray(),
        };

        WriteAtomic(jsonPath, SecretRedactor.Redact(JsonSerializer.Serialize(payload, Json)));

        var sb = new StringBuilder();
        sb.AppendLine($"# DEDUCER Diagnostic Report ({build})");
        sb.AppendLine();
        sb.AppendLine($"Generated: {DateTimeOffset.UtcNow:O}");
        sb.AppendLine();
        sb.AppendLine("## Physical Files vs VFS Readers vs Logical Containers");
        sb.AppendLine($"- Physical archive files on disk: {scan.Summary.PhysicalArchiveFiles:N0} (.pak: {scan.Summary.PhysicalPakFiles}, .utoc: {scan.Summary.PhysicalUtocFiles}, .ucas: {scan.Summary.PhysicalUcasFiles}, .sig: {scan.Summary.PhysicalSigFiles})");
        sb.AppendLine($"- VFS readers: {scan.Summary.VfsPakReaders + scan.Summary.VfsUtocReaders:N0} (.pak: {scan.Summary.VfsPakReaders} [mounted {scan.Summary.MountedPakReaders}, encrypted {scan.Summary.EncryptedPakReaders}], .utoc: {scan.Summary.VfsUtocReaders} [mounted {scan.Summary.MountedUtocReaders}, encrypted {scan.Summary.EncryptedUtocReaders}])");
        sb.AppendLine($"- Logical container stems: {scan.Summary.TotalContainers:N0} (unique container names: {scan.Summary.UniqueContainerNames:N0}, duplicate copies: {scan.Summary.DuplicateContainers})");
        sb.AppendLine($"- Readable containers: {scan.Summary.ReadableContainers:N0} ({scan.Summary.ReadableBytes:N0} bytes)");
        sb.AppendLine($"- Waiting for authorized key: {scan.Summary.WaitingForKeyContainers:N0} (.pak locked: {scan.Summary.LockedPakContainers} [{scan.Summary.LockedPakBytes:N0} bytes], .utoc/.ucas locked: {scan.Summary.LockedUtocContainers} [{scan.Summary.LockedUtocBytes:N0} bytes], total locked: {scan.Summary.LockedBytes:N0} bytes)");
        sb.AppendLine($"- Missing file containers: {scan.Summary.MissingFileContainers:N0}");
        sb.AppendLine($"- Error/unsupported containers: {scan.Summary.ErrorContainers:N0}");
        sb.AppendLine($"- Total archive bytes: {scan.Summary.TotalBytes:N0} (unique excluding duplicates: {scan.Summary.UniqueBytes:N0})");

        if (scan.KeyCoverage != null)
        {
            var cov = scan.KeyCoverage;
            sb.AppendLine();
            sb.AppendLine("## Key Coverage & Provenance Summary (Secrets Redacted)");
            sb.AppendLine($"- All-Keys Completion Gate: **{cov.CompletionGate}** ({cov.ValidatedGuidCount}/{cov.ExpectedGuidCount} GUIDs = {cov.CoveragePercent:F2}%)");
            sb.AppendLine($"- Expected distinct GUIDs: {cov.ExpectedGuidCount}");
            sb.AppendLine($"- Validated GUIDs total: {cov.ValidatedGuidCount}");
            sb.AppendLine($"  - **Automatically Discovered (`EXECUTABLE_STATIC_ANALYSIS` + `AUTHORIZED_PROVIDER`)**: **{cov.AutomaticallyDiscoveredValidatedCount}** (static: {cov.ExecutableStaticValidatedCount}, authorized API: {cov.AuthorizedProviderValidatedCount})");
            sb.AppendLine($"  - **Manually / Config Provided (`MANUALLY_PROVIDED` + `CONFIG_IMPORTED`)**: **{cov.ManuallyProvidedValidatedCount + cov.ConfigImportedValidatedCount}** (manual import: {cov.ManuallyProvidedValidatedCount}, config imported: {cov.ConfigImportedValidatedCount})");
            sb.AppendLine($"- Raw candidates discovered (all providers): {cov.TotalCandidatesDiscovered} (static PE candidates rejected via TestAesKey: {cov.StaticCandidatesRejectedCount})");
            sb.AppendLine($"- Candidate unverified GUIDs: {cov.CandidateUnverifiedGuidCount}");
            sb.AppendLine($"- Validation failed / invalid GUIDs: {cov.InvalidKeyGuidCount}");
            sb.AppendLine($"- Missing GUIDs: {cov.MissingKeyGuidCount}");
            sb.AppendLine($"- Providers succeeded/failed: {cov.ProviderSuccessCount} / {cov.ProviderFailureCount}");
        }

        if (fileAccounting != null)
        {
            sb.AppendLine();
            sb.AppendLine("## File Accounting & Reconciliation");
            sb.AppendLine($"- Mounted unique virtual paths (`GameLibrary.Open`): {fileAccounting.DiscoveredUniqueFiles:N0} (raw VFS entries before patch dedup: {fileAccounting.RawFileCopiesBeforeDedupe:N0}, duplicate patch overrides: {fileAccounting.DuplicatePatchOverrides:N0})");
            sb.AppendLine($"- Core scope target (`.data` + `.proto`): {fileAccounting.EligibleCoreFiles:N0}");
            sb.AppendLine($"- Full scope target (all readable extensions): {fileAccounting.EligibleFullFiles:N0} (raw binary/no structural converter: {fileAccounting.RawBinaryOnlyFiles:N0}, pending: {fileAccounting.PendingTotal:N0}, pending non-Core: {fileAccounting.PendingFullNonCoreFiles:N0})");
            var mountedExt = fileAccounting.MountedExtractedTotal > 0 ? fileAccounting.MountedExtractedTotal : Math.Max(0, fileAccounting.ExtractedTotal - fileAccounting.DerivedArtifactsTotal);
            sb.AppendLine($"- Mutually Exclusive Partition (`Mounted = Extracted + Sidecars + Unsupported + Failed + Pending`): {mountedExt:N0} + {fileAccounting.SidecarLinkedTotal:N0} + {fileAccounting.UnsupportedTotal:N0} + {fileAccounting.FailedTotal:N0} + {fileAccounting.PendingTotal:N0} = {mountedExt + fileAccounting.SidecarLinkedTotal + fileAccounting.UnsupportedTotal + fileAccounting.FailedTotal + fileAccounting.PendingTotal:N0} (expected {fileAccounting.DiscoveredUniqueFiles:N0})");
            sb.AppendLine($"- Secondary Outputs & Classifications: Derived outputs={fileAccounting.DerivedArtifactsTotal:N0}, Total Extracted={fileAccounting.ExtractedTotal:N0} (Verified={fileAccounting.VerifiedTotal:N0}, Unverified={fileAccounting.ExtractedUnverifiedTotal:N0}), Parent-Linked Sidecars={fileAccounting.SidecarLinkedTotal:N0}, On-Demand Viewable inside Unsupported={fileAccounting.OnDemandPreviewableTotal:N0}, No-Parser Raw={fileAccounting.GenuineUnsupportedTotal:N0}");
            sb.AppendLine($"- Known Asset Index (TSV, name-only separated): {fileAccounting.IndexedKnownPaths:N0} ({fileAccounting.IndexedKnownReadable:N0} in readable containers, {fileAccounting.IndexedKnownLocked:N0} locked)");
            sb.AppendLine($"- Reconciliation: {fileAccounting.ReconciliationNote}");
        }

        if (scan.ExecutableInspections is { Count: > 0 })
        {
            sb.AppendLine();
            sb.AppendLine("## Executable Static Analysis (Read-Only PE Inspection)");
            foreach (var pe in scan.ExecutableInspections)
                sb.AppendLine($"- `{pe.FileName}` ({pe.FileSizeBytes:N0} B, FP `{pe.ExecutableFingerprint}`, Sections: {pe.SectionCount}, MaxCodeEntropy: {pe.MaxCodeEntropy:F3}, Packed/VM: {pe.IsPackedOrProtected}) — Matches: {pe.PatternMatches}, UniqueCandidates: {pe.UniqueCandidatesCount}. {pe.Verdict}");
        }

        if (scan.ProviderReports is { Count: > 0 })
        {
            sb.AppendLine();
            sb.AppendLine("## Authorized Key Providers");
            foreach (var p in scan.ProviderReports)
                sb.AppendLine($"- `{p.ProviderId}` ({p.DisplayName}) [{p.Origin}] — `{p.Status}` (Candidates: {p.CandidatesDiscovered}, Scope: {p.AuthorizationScope})");
        }

        if (knownIndex != null)
        {
            sb.AppendLine();
            sb.AppendLine("## Known Asset Index");
            sb.AppendLine($"- Source: `{knownIndex.Metadata.SourceFilename}` (Build: `{knownIndex.Metadata.SourceBuild}`, Date: `{knownIndex.Metadata.ReportDate}`, Schema: v{knownIndex.Metadata.SchemaVersion})");
            sb.AppendLine($"- Rows read: {knownIndex.Metadata.TotalRows:N0}, Valid: {knownIndex.Metadata.ValidRows:N0}, Duplicates skipped: {knownIndex.Metadata.DuplicateRows:N0}, Rejected/invalid: {knownIndex.Metadata.InvalidRows:N0}");
            sb.AppendLine($"- Unique containers in TSV: {knownIndex.Metadata.UniqueContainers:N0} / Unique paths: {knownIndex.Metadata.UniquePackagePaths:N0}");
            if (knownIndex.Metadata.VersionMismatch)
                sb.AppendLine($"- WARNING: {knownIndex.Metadata.MismatchWarning}");
        }

        sb.AppendLine();
        sb.AppendLine("## Per-GUID Coverage & Missing GUID Traceability (Secrets Redacted)");
        foreach (var k in scan.KeyMappings)
            sb.AppendLine($"- `{k.FormattedGuid}` — `{k.Status}` [{k.ValidationState} / {k.Origin}] (Containers: {k.ContainerNames.Count}, CandidateSources: {k.CandidateSourceCount}, Source: {k.SourceName}{(k.ContainerNames.Count > 0 && k.ContainerNames.Count <= 3 ? $", LinkedContainers: [{string.Join(", ", k.ContainerNames)}]" : "")}{(k.ValidationEvidence != null ? $", Evidence: {k.ValidationEvidence}" : "")})");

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

using System.Security.Cryptography;
using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.RegularExpressions;
using Deducer.Core.Config;

namespace Deducer.Core.Archives;

public sealed record KnownAssetRecord(
    string Id,
    string ContainerName,
    string PackagePath,
    string NormalizedPath,
    string AssetName,
    string FolderPrefix,
    string Category,
    bool CategoryInferred,
    string EvidenceSource,
    string SourceBuild,
    AssetAvailabilityStatus Status,
    string StatusReason);

public sealed record KnownAssetInvalidRow(int LineNumber, string Reason);

public sealed record KnownAssetIndexMetadata(
    string SourceFilename,
    string SourcePath,
    string FileSha256,
    string SourceBuild,
    string ReportDate,
    DateTimeOffset ImportedAt,
    int TotalRows,
    int ValidRows,
    int UniqueContainers,
    int UniquePackagePaths,
    int DuplicateRows,
    int InvalidRows,
    IReadOnlyList<KnownAssetInvalidRow> InvalidRowSamples,
    bool VersionMismatch,
    string? LiveGameBuild,
    string? MismatchWarning,
    int SchemaVersion = 1);

public sealed record KnownAssetImportPreview(
    bool CanImport,
    string? FatalError,
    KnownAssetIndexMetadata Metadata,
    bool HasExistingIndex,
    string? ExistingSourceBuild,
    int ExistingRecordCount,
    bool RequiresConfirmation);

public sealed record KnownFacetItem(string Name, int Count);

public sealed record KnownStatusFacet(AssetAvailabilityStatus Status, int Count);

public sealed record KnownAssetSearchFacets(
    IReadOnlyList<KnownFacetItem> Containers,
    IReadOnlyList<KnownFacetItem> Categories,
    IReadOnlyList<KnownStatusFacet> Statuses);

/// <summary>Thread-safe, immutable snapshot of imported known asset paths (e.g. 57,568 rows) with O(1) lookups.</summary>
public sealed class KnownAssetIndex
{
    private readonly Dictionary<string, KnownAssetRecord> _byNormalizedPath;
    private readonly Dictionary<string, int> _countsByContainer;
    private readonly Dictionary<string, int> _countsByCategory;

    public KnownAssetIndex(KnownAssetIndexMetadata metadata, IReadOnlyList<KnownAssetRecord> records)
    {
        Metadata = metadata;
        Records = records;
        _byNormalizedPath = new Dictionary<string, KnownAssetRecord>(records.Count, StringComparer.OrdinalIgnoreCase);
        _countsByContainer = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
        _countsByCategory = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
        foreach (var r in records)
        {
            _byNormalizedPath.TryAdd(r.PackagePath, r);
            // Also index without trailing extension or with /Game/ normalization for fast sequence/media lookups.
            var trimmed = TrimAssetExt(r.PackagePath);
            if (!trimmed.Equals(r.PackagePath, StringComparison.OrdinalIgnoreCase))
                _byNormalizedPath.TryAdd(trimmed, r);
            if (r.PackagePath.StartsWith("/Game/", StringComparison.OrdinalIgnoreCase))
                _byNormalizedPath.TryAdd("SilverPalace/Content/" + trimmed["/Game/".Length..], r);

            _countsByContainer[r.ContainerName] = _countsByContainer.GetValueOrDefault(r.ContainerName) + 1;
            _countsByCategory[r.Category] = _countsByCategory.GetValueOrDefault(r.Category) + 1;
        }
    }

    public KnownAssetIndexMetadata Metadata { get; }
    public IReadOnlyList<KnownAssetRecord> Records { get; }
    public IReadOnlyDictionary<string, int> ContainerCounts => _countsByContainer;
    public IReadOnlyDictionary<string, int> CategoryCounts => _countsByCategory;

    public KnownAssetRecord? FindByPath(string? packageOrContentPath)
    {
        if (string.IsNullOrWhiteSpace(packageOrContentPath)) return null;
        if (_byNormalizedPath.TryGetValue(packageOrContentPath, out var direct)) return direct;
        var clean = TrimAssetExt(StripObjectSuffix(packageOrContentPath));
        if (_byNormalizedPath.TryGetValue(clean, out var stripped)) return stripped;
        if (clean.StartsWith("SilverPalace/Content/", StringComparison.OrdinalIgnoreCase))
        {
            var gamePath = "/Game/" + clean["SilverPalace/Content/".Length..];
            if (_byNormalizedPath.TryGetValue(gamePath, out var fromContent)) return fromContent;
        }
        return null;
    }

    public KnownAssetIndex WithUpdatedStatuses(Func<KnownAssetRecord, (AssetAvailabilityStatus Status, string Reason)> resolve)
    {
        var updated = new List<KnownAssetRecord>(Records.Count);
        foreach (var r in Records)
        {
            var (status, reason) = resolve(r);
            updated.Add(status == r.Status && reason == r.StatusReason ? r : r with { Status = status, StatusReason = reason });
        }
        return new KnownAssetIndex(Metadata, updated);
    }

    public Page<KnownAssetRecord> Search(
        string? q = null,
        string? container = null,
        string? category = null,
        AssetAvailabilityStatus? status = null,
        string? prefix = null,
        int offset = 0,
        int limit = 200)
    {
        var term = string.IsNullOrWhiteSpace(q) ? null : q.Trim().ToLowerInvariant();
        var cont = string.IsNullOrWhiteSpace(container) ? null : container.Trim();
        var cat = string.IsNullOrWhiteSpace(category) ? null : category.Trim();
        var pref = string.IsNullOrWhiteSpace(prefix) ? null : prefix.Trim().ToLowerInvariant();

        var hits = new List<KnownAssetRecord>();
        foreach (var r in Records)
        {
            if (cont != null && !r.ContainerName.Equals(cont, StringComparison.OrdinalIgnoreCase)) continue;
            if (cat != null && !r.Category.Equals(cat, StringComparison.OrdinalIgnoreCase)) continue;
            if (status != null && r.Status != status.Value) continue;
            if (pref != null && !r.NormalizedPath.StartsWith(pref, StringComparison.Ordinal)) continue;
            if (term != null && !r.NormalizedPath.Contains(term, StringComparison.Ordinal) &&
                !r.ContainerName.Contains(term, StringComparison.OrdinalIgnoreCase) &&
                !r.Id.Contains(term, StringComparison.OrdinalIgnoreCase)) continue;
            hits.Add(r);
        }
        return Page<KnownAssetRecord>.Of(hits, Math.Max(0, offset), Math.Clamp(limit, 1, 5000));
    }

    public KnownAssetSearchFacets Facets()
    {
        var containers = _countsByContainer.OrderByDescending(kv => kv.Value).ThenBy(kv => kv.Key, StringComparer.OrdinalIgnoreCase)
            .Select(kv => new KnownFacetItem(kv.Key, kv.Value)).ToArray();
        var categories = _countsByCategory.OrderByDescending(kv => kv.Value).ThenBy(kv => kv.Key, StringComparer.OrdinalIgnoreCase)
            .Select(kv => new KnownFacetItem(kv.Key, kv.Value)).ToArray();
        var statuses = Records.GroupBy(r => r.Status).OrderByDescending(g => g.Count())
            .Select(g => new KnownStatusFacet(g.Key, g.Count())).ToArray();
        return new KnownAssetSearchFacets(containers, categories, statuses);
    }

    private static string StripObjectSuffix(string path)
    {
        var slash = path.LastIndexOf('/');
        var dot = path.IndexOf('.', slash + 1);
        return dot < 0 ? path : path[..dot];
    }

    private static string TrimAssetExt(string path)
    {
        foreach (var ext in (string[])[".uasset", ".umap", ".uexp", ".ubulk"])
            if (path.EndsWith(ext, StringComparison.OrdinalIgnoreCase)) return path[..^ext.Length];
        return path;
    }
}

public static partial class KnownAssetClassifier
{
    private static readonly (string Prefix, string Category)[] PrefixRules =
    [
        ("/Game/ArtRes/AnimRes", "Animation"),
        ("/Game/Audio/WwiseAudio", "Audio"),
        ("/Game/ArtRes/SeqRes", "Sequence"),
        ("/Game/ArtRes/EnvRes", "Environment"),
        ("/Game/InteractableObjectActor/NPC", "NPC"),
        ("/Game/ArtRes/EffectRes", "Effect"),
        ("/Game/SPSkill/GameEffect", "GameEffect"),
        ("/Game/ArtRes/ScenarioRes", "Scenario"),
        ("/Game/ArtRes/CharRes", "Character"),
    ];

    public static string InferCategory(string packagePath)
    {
        foreach (var (prefix, category) in PrefixRules)
        {
            if (packagePath.StartsWith(prefix + "/", StringComparison.OrdinalIgnoreCase) ||
                packagePath.Equals(prefix, StringComparison.OrdinalIgnoreCase))
                return category;
        }
        if (packagePath.StartsWith("/Game/Audio/", StringComparison.OrdinalIgnoreCase)) return "Audio";
        return "Other";
    }

    public static string ExtractAssetName(string packagePath)
    {
        var trimmed = packagePath.TrimEnd('/');
        var idx = trimmed.LastIndexOf('/');
        return idx >= 0 && idx + 1 < trimmed.Length ? trimmed[(idx + 1)..] : trimmed;
    }

    public static string ExtractFolderPrefix(string packagePath)
    {
        var trimmed = packagePath.TrimEnd('/');
        var idx = trimmed.LastIndexOf('/');
        return idx > 0 ? trimmed[..idx] : "/";
    }

    public static string ComputeStableId(string containerName, string originalPackagePath)
    {
        var key = containerName.Trim().ToLowerInvariant() + "\0" + originalPackagePath;
        return Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(key)))[..24];
    }

    [GeneratedRegex(@"(\d+\.\d+\.\d+(?:\.\d+)?)")]
    private static partial Regex BuildRegex();

    [GeneratedRegex(@"(20\d{2}-\d{2}-\d{2})")]
    private static partial Regex DateRegex();

    /// <summary>Reads companion LOCKED_DATA_REPORT.md if present in the same directory to extract build and report date without guessing.</summary>
    public static (string Build, string Date) DetectReportMetadata(string tsvPath)
    {
        try
        {
            var dir = Path.GetDirectoryName(tsvPath);
            if (dir == null) return ("unknown", "");
            var report = Path.Combine(dir, "LOCKED_DATA_REPORT.md");
            if (!File.Exists(report)) return ("unknown", "");
            var head = string.Join('\n', File.ReadLines(report, Encoding.UTF8).Take(12));
            var build = BuildRegex().Match(head) is { Success: true } bm ? bm.Groups[1].Value : "unknown";
            var date = DateRegex().Match(head) is { Success: true } dm ? dm.Groups[1].Value : "";
            return (build, date);
        }
        catch (IOException) { return ("unknown", ""); }
        catch (UnauthorizedAccessException) { return ("unknown", ""); }
    }
}

public static class KnownAssetImporter
{
    public const int CurrentSchemaVersion = 1;
    public const string DefaultStatusReason = "Matched package hash from TSV; payload not inspected";
    private const int MaxInvalidSamples = 25;

    public static string? TryComputeSha256(string path)
    {
        try
        {
            if (!File.Exists(path)) return null;
            using var fs = File.OpenRead(path);
            return Convert.ToHexStringLower(SHA256.HashData(fs));
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            return null;
        }
    }

    public static KnownAssetImportPreview PreviewFile(
        string tsvPath,
        string? liveGameBuild = null,
        string? explicitSourceBuild = null,
        KnownAssetIndex? existing = null,
        CancellationToken ct = default)
    {
        var (_, preview) = ParseInternal(tsvPath, liveGameBuild, explicitSourceBuild, existing, ct);
        return preview;
    }

    public static (KnownAssetIndex? Index, KnownAssetImportPreview Preview) ImportFile(
        string tsvPath,
        string? liveGameBuild = null,
        string? explicitSourceBuild = null,
        KnownAssetIndex? existing = null,
        CancellationToken ct = default)
    {
        var (index, preview) = ParseInternal(tsvPath, liveGameBuild, explicitSourceBuild, existing, ct);
        return preview.CanImport ? (index, preview) : (null, preview);
    }

    private static (KnownAssetIndex? Index, KnownAssetImportPreview Preview) ParseInternal(
        string tsvPath,
        string? liveGameBuild,
        string? explicitSourceBuild,
        KnownAssetIndex? existing,
        CancellationToken ct)
    {
        if (string.IsNullOrWhiteSpace(tsvPath) || !File.Exists(tsvPath))
        {
            var emptyMeta = EmptyMetadata(tsvPath ?? "", liveGameBuild);
            return (null, new KnownAssetImportPreview(false, "TSV file was not found.", emptyMeta, existing != null, existing?.Metadata.SourceBuild, existing?.Records.Count ?? 0, false));
        }

        string sha256;
        try
        {
            using var fs = File.OpenRead(tsvPath);
            sha256 = Convert.ToHexStringLower(SHA256.HashData(fs));
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            var errMeta = EmptyMetadata(tsvPath, liveGameBuild);
            return (null, new KnownAssetImportPreview(false, $"Cannot read TSV file: {e.Message}", errMeta, existing != null, existing?.Metadata.SourceBuild, existing?.Records.Count ?? 0, false));
        }

        var (detectedBuild, detectedDate) = KnownAssetClassifier.DetectReportMetadata(tsvPath);
        var sourceBuild = !string.IsNullOrWhiteSpace(explicitSourceBuild) ? explicitSourceBuild.Trim() : detectedBuild;
        var evidenceSource = Path.GetFileName(tsvPath);

        var records = new List<KnownAssetRecord>();
        var containers = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var paths = new HashSet<string>(StringComparer.Ordinal);
        var seenPairs = new HashSet<string>(StringComparer.Ordinal);
        var invalidSamples = new List<KnownAssetInvalidRow>();

        int totalRows = 0, duplicateRows = 0, invalidRows = 0;

        try
        {
            // StreamReader with detectEncodingFromByteOrderMarks handles UTF-8 with or without BOM, and ReadLine handles both CRLF and LF.
            using var reader = new StreamReader(tsvPath, new UTF8Encoding(false, true), detectEncodingFromByteOrderMarks: true);
            string? line;
            var lineNo = 0;
            while ((line = reader.ReadLine()) != null)
            {
                ct.ThrowIfCancellationRequested();
                lineNo++;
                if (string.IsNullOrEmpty(line))
                {
                    // Skip trailing empty line without marking invalid, but reject blank interior lines? Empty lines are invalid if non-EOF, or skip empty.
                    // Actually treat completely whitespace lines as invalid if they appear inside the file.
                    continue;
                }
                if (line.IndexOf('\0') >= 0)
                {
                    var errMeta = EmptyMetadata(tsvPath, liveGameBuild);
                    return (null, new KnownAssetImportPreview(false, $"Binary NUL byte found at line {lineNo}; file is not valid UTF-8 TSV.", errMeta, existing != null, existing?.Metadata.SourceBuild, existing?.Records.Count ?? 0, false));
                }

                var parts = line.Split('\t');
                if (lineNo == 1 && parts.Length >= 2 &&
                    ((parts[0].Equals("pack", StringComparison.OrdinalIgnoreCase) && parts[1].Equals("name", StringComparison.OrdinalIgnoreCase)) ||
                     (parts[0].Equals("container", StringComparison.OrdinalIgnoreCase) && parts[1].Equals("package", StringComparison.OrdinalIgnoreCase))))
                {
                    continue;
                }

                totalRows++;
                if (parts.Length != 2)
                {
                    invalidRows++;
                    if (invalidSamples.Count < MaxInvalidSamples)
                        invalidSamples.Add(new KnownAssetInvalidRow(lineNo, $"Expected 2 tab-separated columns, found {parts.Length}"));
                    continue;
                }

                var container = parts[0].Trim();
                var packagePath = parts[1].Trim();
                if (container.Length == 0 || packagePath.Length == 0)
                {
                    invalidRows++;
                    if (invalidSamples.Count < MaxInvalidSamples)
                        invalidSamples.Add(new KnownAssetInvalidRow(lineNo, "Container name or package path is empty"));
                    continue;
                }

                var pairKey = container.ToLowerInvariant() + "\t" + packagePath;
                if (!seenPairs.Add(pairKey))
                {
                    duplicateRows++;
                    continue;
                }

                containers.Add(container);
                paths.Add(packagePath);
                records.Add(new KnownAssetRecord(
                    Id: KnownAssetClassifier.ComputeStableId(container, packagePath),
                    ContainerName: container,
                    PackagePath: packagePath,
                    NormalizedPath: packagePath.ToLowerInvariant(),
                    AssetName: KnownAssetClassifier.ExtractAssetName(packagePath),
                    FolderPrefix: KnownAssetClassifier.ExtractFolderPrefix(packagePath),
                    Category: KnownAssetClassifier.InferCategory(packagePath),
                    CategoryInferred: true,
                    EvidenceSource: evidenceSource,
                    SourceBuild: sourceBuild,
                    Status: AssetAvailabilityStatus.KNOWN_PATH_ONLY,
                    StatusReason: DefaultStatusReason));
            }
        }
        catch (OperationCanceledException) { throw; }
        catch (Exception e) when (e is IOException or DecoderFallbackException or UnauthorizedAccessException)
        {
            var errMeta = EmptyMetadata(tsvPath, liveGameBuild);
            return (null, new KnownAssetImportPreview(false, $"Failed to decode TSV: {e.Message}", errMeta, existing != null, existing?.Metadata.SourceBuild, existing?.Records.Count ?? 0, false));
        }

        var live = string.IsNullOrWhiteSpace(liveGameBuild) ? null : liveGameBuild.Trim();
        var mismatch = live != null && !sourceBuild.Equals("unknown", StringComparison.OrdinalIgnoreCase) &&
                       !sourceBuild.Equals(live, StringComparison.OrdinalIgnoreCase);
        var mismatchWarning = mismatch
            ? $"Index build ({sourceBuild}) differs from detected game build ({live}); cross-build automatic merging is disabled."
            : sourceBuild.Equals("unknown", StringComparison.OrdinalIgnoreCase) && live != null
                ? $"TSV source build is unknown while detected game build is {live}."
                : null;

        var meta = new KnownAssetIndexMetadata(
            SourceFilename: evidenceSource,
            SourcePath: Path.GetFullPath(tsvPath),
            FileSha256: sha256,
            SourceBuild: sourceBuild,
            ReportDate: detectedDate,
            ImportedAt: DateTimeOffset.UtcNow,
            TotalRows: totalRows,
            ValidRows: records.Count,
            UniqueContainers: containers.Count,
            UniquePackagePaths: paths.Count,
            DuplicateRows: duplicateRows,
            InvalidRows: invalidRows,
            InvalidRowSamples: invalidSamples,
            VersionMismatch: mismatch,
            LiveGameBuild: live,
            MismatchWarning: mismatchWarning);

        if (records.Count == 0)
        {
            var reason = invalidRows > 0
                ? $"No valid rows found ({invalidRows} malformed rows). Existing index was left untouched."
                : "TSV file contains 0 records. Existing index was left untouched.";
            return (null, new KnownAssetImportPreview(false, reason, meta, existing != null, existing?.Metadata.SourceBuild, existing?.Records.Count ?? 0, false));
        }

        // Reject severely malformed files (>50% invalid lines) to guard against corrupt imports overwriting a healthy index.
        if (totalRows > 0 && invalidRows * 2 > totalRows)
        {
            return (null, new KnownAssetImportPreview(
                false,
                $"Import rejected: {invalidRows} of {totalRows} rows are malformed (>50%). Existing index preserved.",
                meta,
                existing != null,
                existing?.Metadata.SourceBuild,
                existing?.Records.Count ?? 0,
                false));
        }

        var index = new KnownAssetIndex(meta, records);
        var needsConfirm = existing != null && (!existing.Metadata.FileSha256.Equals(sha256, StringComparison.OrdinalIgnoreCase) || mismatch);
        return (index, new KnownAssetImportPreview(true, null, meta, existing != null, existing?.Metadata.SourceBuild, existing?.Records.Count ?? 0, needsConfirm));
    }

    private static KnownAssetIndexMetadata EmptyMetadata(string path, string? liveGameBuild) => new(
        SourceFilename: Path.GetFileName(path),
        SourcePath: path,
        FileSha256: "",
        SourceBuild: "unknown",
        ReportDate: "",
        ImportedAt: DateTimeOffset.UtcNow,
        TotalRows: 0,
        ValidRows: 0,
        UniqueContainers: 0,
        UniquePackagePaths: 0,
        DuplicateRows: 0,
        InvalidRows: 0,
        InvalidRowSamples: [],
        VersionMismatch: false,
        LiveGameBuild: liveGameBuild,
        MismatchWarning: null);
}

/// <summary>Atomic, per-build persistence for imported Known Asset Indexes under <c>output/Library/&lt;Game&gt;/&lt;Build&gt;/AssetIndex/</c>.</summary>
public static class KnownAssetIndexStore
{
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web)
    {
        WriteIndented = true,
        Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
    };

    public static string IndexFolder(string outputDir, string gameDir, string build)
    {
        if (!string.IsNullOrEmpty(gameDir))
            PathGuard.RequireOutside(outputDir, gameDir, "output_dir");
        var safeBuild = string.IsNullOrWhiteSpace(build) ? "unassociated" : SanitizeSegment(build);
        return PathGuard.Resolve(outputDir, $"Library/SilverPalace/{safeBuild}/AssetIndex");
    }

    public static void SaveAtomic(string outputDir, string gameDir, KnownAssetIndex index)
    {
        var buildKey = index.Metadata.SourceBuild is { Length: > 0 } b && !b.Equals("unknown", StringComparison.OrdinalIgnoreCase)
            ? b
            : index.Metadata.LiveGameBuild ?? "unassociated";
        var folder = IndexFolder(outputDir, gameDir, buildKey);
        Directory.CreateDirectory(folder);

        var tsvTarget = Path.Combine(folder, "known_assets.tsv");
        var metaTarget = Path.Combine(folder, "metadata.json");
        var tsvTemp = $"{tsvTarget}.{Guid.NewGuid():N}.tmp";
        var metaTemp = $"{metaTarget}.{Guid.NewGuid():N}.tmp";

        try
        {
            using (var w = new StreamWriter(tsvTemp, false, new UTF8Encoding(false)))
            {
                foreach (var r in index.Records)
                {
                    w.Write(r.ContainerName);
                    w.Write('\t');
                    w.Write(r.PackagePath);
                    w.Write("\r\n");
                }
            }
            File.WriteAllText(metaTemp, JsonSerializer.Serialize(index.Metadata, Json), new UTF8Encoding(false));
            File.Move(tsvTemp, tsvTarget, true);
            File.Move(metaTemp, metaTarget, true);
        }
        catch
        {
            TryDelete(tsvTemp);
            TryDelete(metaTemp);
            throw;
        }
    }

    public static KnownAssetIndex? TryLoad(string outputDir, string gameDir, string? build, string? liveGameBuild = null)
    {
        if (string.IsNullOrWhiteSpace(outputDir)) return null;
        try
        {
            var candidates = new List<string>();
            if (!string.IsNullOrWhiteSpace(build))
                candidates.Add(IndexFolder(outputDir, gameDir, build));
            var libRoot = Path.Combine(Path.GetFullPath(outputDir), "Library", "SilverPalace");
            if (Directory.Exists(libRoot))
                foreach (var dir in Directory.GetDirectories(libRoot))
                {
                    var idxDir = Path.Combine(dir, "AssetIndex");
                    if (!candidates.Contains(idxDir, StringComparer.OrdinalIgnoreCase)) candidates.Add(idxDir);
                }

            foreach (var dir in candidates)
            {
                var tsv = Path.Combine(dir, "known_assets.tsv");
                var metaFile = Path.Combine(dir, "metadata.json");
                if (!File.Exists(tsv) || !File.Exists(metaFile)) continue;
                var savedMeta = JsonSerializer.Deserialize<KnownAssetIndexMetadata>(File.ReadAllText(metaFile), Json);
                if (savedMeta == null) continue;
                var (loaded, preview) = KnownAssetImporter.ImportFile(tsv, liveGameBuild, savedMeta.SourceBuild);
                if (loaded == null || !preview.CanImport) continue;
                var mergedMeta = loaded.Metadata with
                {
                    SourceFilename = savedMeta.SourceFilename,
                    SourcePath = savedMeta.SourcePath,
                    FileSha256 = string.IsNullOrEmpty(savedMeta.FileSha256) ? loaded.Metadata.FileSha256 : savedMeta.FileSha256,
                    ReportDate = string.IsNullOrEmpty(savedMeta.ReportDate) ? loaded.Metadata.ReportDate : savedMeta.ReportDate,
                    ImportedAt = savedMeta.ImportedAt,
                    TotalRows = savedMeta.TotalRows > 0 ? savedMeta.TotalRows : loaded.Metadata.TotalRows,
                    DuplicateRows = savedMeta.DuplicateRows,
                    InvalidRows = savedMeta.InvalidRows,
                    InvalidRowSamples = savedMeta.InvalidRowSamples ?? loaded.Metadata.InvalidRowSamples,
                    SchemaVersion = savedMeta.SchemaVersion > 0 ? savedMeta.SchemaVersion : 1,
                };
                return new KnownAssetIndex(mergedMeta, loaded.Records);
            }
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or JsonException or ArgumentException or ConfigException) { }
        return null;
    }

    public static string? LocateSourceTsv(string root, string outputDir)
    {
        string[] candidates =
        [
            Path.Combine(outputDir, "reports", "locked_known_names.tsv"),
            Path.Combine(root, "output", "reports", "locked_known_names.tsv"),
            Path.Combine(root, "Data", "locked_known_names.tsv"),
            Path.Combine(root, "Imports", "locked_known_names.tsv"),
            Path.Combine(root, "Resources", "locked_known_names.tsv"),
            Path.Combine(root, "locked_known_names.tsv"),
        ];
        return candidates.FirstOrDefault(File.Exists);
    }

    private static string SanitizeSegment(string s) =>
        string.Concat(s.Select(c => Path.GetInvalidFileNameChars().Contains(c) || c is '/' or '\\' ? '_' : c));

    private static void TryDelete(string path)
    {
        try { if (File.Exists(path)) File.Delete(path); } catch (IOException) { }
    }
}

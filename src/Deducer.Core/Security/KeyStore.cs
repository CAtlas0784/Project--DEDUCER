using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.Json.Serialization;
using System.Text.RegularExpressions;
using CUE4Parse.UE4.Objects.Core.Misc;
using Deducer.Core.Archives;
using Deducer.Core.Config;

namespace Deducer.Core.Security;

public interface IKeyProtector
{
    byte[] Protect(byte[] plaintext);
    byte[] Unprotect(byte[] ciphertext);
}

/// <summary>Windows DPAPI protector using crypt32.dll without external NuGet dependencies.</summary>
public sealed class DpapiKeyProtector : IKeyProtector
{
    private const int CryptProtectUiForbidden = 0x1;
    private static readonly byte[] Entropy = Encoding.UTF8.GetBytes("DEDUCER.KeyStore.v1");

    [StructLayout(LayoutKind.Sequential)]
    private struct DataBlob
    {
        public int cbData;
        public IntPtr pbData;
    }

    [DllImport("crypt32.dll", SetLastError = true, CharSet = CharSet.Unicode)]
    private static extern bool CryptProtectData(
        ref DataBlob pDataIn,
        string? szDataDescr,
        ref DataBlob pOptionalEntropy,
        IntPtr pvReserved,
        IntPtr pPromptStruct,
        int dwFlags,
        out DataBlob pDataOut);

    [DllImport("crypt32.dll", SetLastError = true, CharSet = CharSet.Unicode)]
    private static extern bool CryptUnprotectData(
        ref DataBlob pDataIn,
        IntPtr ppszDataDescr,
        ref DataBlob pOptionalEntropy,
        IntPtr pvReserved,
        IntPtr pPromptStruct,
        int dwFlags,
        out DataBlob pDataOut);

    [DllImport("kernel32.dll")]
    private static extern IntPtr LocalFree(IntPtr hMem);

    public byte[] Protect(byte[] plaintext)
    {
        if (!OperatingSystem.IsWindows())
            throw new PlatformNotSupportedException("DPAPI key protection requires Windows.");
        return RunCrypt(plaintext, protect: true);
    }

    public byte[] Unprotect(byte[] ciphertext)
    {
        if (!OperatingSystem.IsWindows())
            throw new PlatformNotSupportedException("DPAPI key protection requires Windows.");
        return RunCrypt(ciphertext, protect: false);
    }

    private static byte[] RunCrypt(byte[] input, bool protect)
    {
        var inPtr = IntPtr.Zero;
        var entPtr = IntPtr.Zero;
        var outBlob = default(DataBlob);
        try
        {
            if (input.Length > 0)
            {
                inPtr = Marshal.AllocHGlobal(input.Length);
                Marshal.Copy(input, 0, inPtr, input.Length);
            }
            entPtr = Marshal.AllocHGlobal(Entropy.Length);
            Marshal.Copy(Entropy, 0, entPtr, Entropy.Length);

            var inBlob = new DataBlob { cbData = input.Length, pbData = inPtr };
            var entBlob = new DataBlob { cbData = Entropy.Length, pbData = entPtr };
            var ok = protect
                ? CryptProtectData(ref inBlob, "DEDUCER Key", ref entBlob, IntPtr.Zero, IntPtr.Zero, CryptProtectUiForbidden, out outBlob)
                : CryptUnprotectData(ref inBlob, IntPtr.Zero, ref entBlob, IntPtr.Zero, IntPtr.Zero, CryptProtectUiForbidden, out outBlob);
            if (!ok)
                throw new CryptographicException($"DPAPI operation failed with Win32 error {Marshal.GetLastWin32Error()}");

            var result = new byte[outBlob.cbData];
            if (outBlob.cbData > 0)
                Marshal.Copy(outBlob.pbData, result, 0, outBlob.cbData);
            return result;
        }
        finally
        {
            if (inPtr != IntPtr.Zero)
            {
                if (input.Length > 0) Marshal.Copy(new byte[input.Length], 0, inPtr, input.Length);
                Marshal.FreeHGlobal(inPtr);
            }
            if (entPtr != IntPtr.Zero) Marshal.FreeHGlobal(entPtr);
            if (outBlob.pbData != IntPtr.Zero) LocalFree(outBlob.pbData);
        }
    }
}

public sealed class PassThroughKeyProtector : IKeyProtector
{
    public byte[] Protect(byte[] plaintext) => plaintext.ToArray();
    public byte[] Unprotect(byte[] ciphertext) => ciphertext.ToArray();
}

public static partial class SecretRedactor
{
    [GeneratedRegex(@"(?:0x)?[0-9a-fA-F]{64}\b")]
    private static partial Regex Hex64Pattern();

    [GeneratedRegex(@"(?<![A-Za-z0-9+/=])[A-Za-z0-9+/]{43}=(?![A-Za-z0-9+/=])")]
    private static partial Regex Base64KeyPattern();

    [GeneratedRegex(@"(?i)\b(Bearer|Token)\s+[A-Za-z0-9\-._~+/]+=*")]
    private static partial Regex BearerTokenPattern();

    public static string Redact(string? text, IEnumerable<ArchiveKey>? secrets = null)
    {
        if (string.IsNullOrEmpty(text)) return "";
        var output = text;
        if (secrets != null)
        {
            foreach (var s in secrets)
            {
                var raw = s.Reveal()[2..];
                output = output.Replace("0x" + raw, "[REDACTED_KEY]", StringComparison.OrdinalIgnoreCase);
                output = output.Replace(raw, "[REDACTED_KEY]", StringComparison.OrdinalIgnoreCase);
                var b64 = Convert.ToBase64String(Convert.FromHexString(raw));
                output = output.Replace(b64, "[REDACTED_KEY]", StringComparison.Ordinal);
            }
        }
        output = Hex64Pattern().Replace(output, "[REDACTED_KEY]");
        output = Base64KeyPattern().Replace(output, "[REDACTED_KEY]");
        return BearerTokenPattern().Replace(output, "$1 [REDACTED_TOKEN]");
    }
}

public static class KeyGuidHelper
{
    public const string ZeroGuidHex = "00000000000000000000000000000000";
    /// <summary>Sentinel used by unbound static executable candidates prior to cryptographic GUID validation.</summary>
    public const string UnassignedGuidSentinel = "*";

    public static string Normalize(string? guidText) =>
        TryNormalize(guidText, out var normalized)
            ? normalized
            : throw new ConfigException("Key GUID must contain 32 hexadecimal characters");

    public static bool TryNormalize(string? guidText, out string normalized)
    {
        normalized = ZeroGuidHex;
        if (string.IsNullOrWhiteSpace(guidText)) return true;
        var trimmed = guidText.Trim();
        if (trimmed.StartsWith("0x", StringComparison.OrdinalIgnoreCase)) trimmed = trimmed[2..];
        var clean = new string(trimmed.Where(char.IsAsciiHexDigit).ToArray()).ToUpperInvariant();
        if (clean.Length != 32) return false;
        normalized = clean;
        return true;
    }

    public static FGuid ToFGuid(string normalizedGuidHex) =>
        normalizedGuidHex == ZeroGuidHex ? new FGuid() : new FGuid(normalizedGuidHex);

    public static string FromFGuid(FGuid guid) =>
        guid == new FGuid() ? ZeroGuidHex : guid.ToString().ToUpperInvariant();

    public static string FormatReadable(string normalizedGuidHex) =>
        normalizedGuidHex.Length == 32
            ? $"{normalizedGuidHex[..8]}-{normalizedGuidHex[8..16]}-{normalizedGuidHex[16..24]}-{normalizedGuidHex[24..32]}"
            : normalizedGuidHex;

    public static bool IsUnassigned(string? guidHex) =>
        string.Equals(guidHex, UnassignedGuidSentinel, StringComparison.OrdinalIgnoreCase);
}

[JsonConverter(typeof(JsonStringEnumConverter))]
public enum KeyOriginKind
{
    NONE,
    MANUALLY_PROVIDED,
    CONFIG_IMPORTED,
    AUTHORIZED_PROVIDER,
    EXECUTABLE_STATIC_ANALYSIS,
}

public static class KeyProvenanceHelper
{
    public static bool IsAutomaticOrigin(KeyOriginKind origin) =>
        origin is KeyOriginKind.EXECUTABLE_STATIC_ANALYSIS or KeyOriginKind.AUTHORIZED_PROVIDER;

    public static KeyOriginKind ClassifySource(string? sourceName, KeyOriginKind fallback = KeyOriginKind.CONFIG_IMPORTED)
    {
        if (string.IsNullOrWhiteSpace(sourceName)) return fallback;
        if (sourceName.Contains("User Import", StringComparison.OrdinalIgnoreCase) ||
            sourceName.Contains("Imported File", StringComparison.OrdinalIgnoreCase) ||
            sourceName.Contains("LocalSecureStore", StringComparison.OrdinalIgnoreCase))
            return KeyOriginKind.MANUALLY_PROVIDED;
        if (sourceName.Contains("Executable Static", StringComparison.OrdinalIgnoreCase) ||
            sourceName.Contains("pe-static", StringComparison.OrdinalIgnoreCase))
            return KeyOriginKind.EXECUTABLE_STATIC_ANALYSIS;
        if (sourceName.Contains("HTTP", StringComparison.OrdinalIgnoreCase) ||
            sourceName.Contains("OAuth", StringComparison.OrdinalIgnoreCase) ||
            sourceName.Contains("Provider:", StringComparison.OrdinalIgnoreCase))
            return KeyOriginKind.AUTHORIZED_PROVIDER;
        return fallback;
    }

    public static int OriginPrecedence(KeyOriginKind origin) => origin switch
    {
        KeyOriginKind.MANUALLY_PROVIDED => 4,
        KeyOriginKind.CONFIG_IMPORTED => 3,
        KeyOriginKind.AUTHORIZED_PROVIDER => 2,
        KeyOriginKind.EXECUTABLE_STATIC_ANALYSIS => 1,
        _ => 0,
    };

    public static string ToValidationState(KeyStatus status, KeyOriginKind origin) => status switch
    {
        KeyStatus.NOT_REQUIRED => "NOT_REQUIRED",
        KeyStatus.KEY_VALIDATED when origin == KeyOriginKind.MANUALLY_PROVIDED => "MANUALLY_PROVIDED",
        KeyStatus.KEY_VALIDATED when origin == KeyOriginKind.CONFIG_IMPORTED => "CONFIG_IMPORTED",
        KeyStatus.KEY_VALIDATED => "VALIDATED_KEY",
        KeyStatus.KEY_FOUND_UNVALIDATED => "UNVALIDATED_CANDIDATE",
        KeyStatus.KEY_INVALID or KeyStatus.KEY_VALIDATION_UNKNOWN => "VALIDATION_FAILED",
        KeyStatus.KEY_SOURCE_UNAVAILABLE => "SOURCE_UNAVAILABLE",
        _ => "KEY_MISSING",
    };
}

public sealed class KeyCandidate
{
    private readonly string[] _sources;

    internal KeyCandidate(
        string guidHex,
        string sourceName,
        ArchiveKey key,
        DateTimeOffset? addedAt = null,
        bool fromSecureStore = false,
        IEnumerable<string>? provenanceSources = null,
        bool persistToStoreIfValidated = false,
        KeyOriginKind? origin = null,
        string? provenanceDetail = null)
    {
        GuidHex = guidHex;
        SourceName = sourceName;
        Key = key;
        AddedAt = addedAt;
        FromSecureStore = fromSecureStore;
        PersistToStoreIfValidated = persistToStoreIfValidated;
        Origin = origin ?? KeyProvenanceHelper.ClassifySource(sourceName);
        ProvenanceDetail = provenanceDetail;
        KeyFingerprint = Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(key.Reveal().ToUpperInvariant())))[..16];
        _sources = (provenanceSources ?? [sourceName]).Where(s => !string.IsNullOrWhiteSpace(s)).Distinct(StringComparer.OrdinalIgnoreCase).ToArray();
        if (_sources.Length == 0) _sources = [sourceName];
    }

    public string GuidHex { get; }
    public string SourceName { get; }
    internal ArchiveKey Key { get; }
    /// <summary>Non-secret hash prefix for deduplicating identical keys and detecting conflicts.</summary>
    public string KeyFingerprint { get; }
    public IReadOnlyList<string> ProvenanceSources => _sources;
    public DateTimeOffset? AddedAt { get; }
    public bool FromSecureStore { get; }
    public bool PersistToStoreIfValidated { get; }
    public KeyOriginKind Origin { get; }
    public string? ProvenanceDetail { get; }
    public override string ToString() => $"{GuidHex} ({SourceName})";
}

/// <summary>Public UI/diagnostic projection for a Key GUID mapping. Never holds key material.</summary>
public sealed record KeyMappingSummary(
    string Guid,
    string FormattedGuid,
    string SourceName,
    KeyStatus Status,
    string? StatusReason,
    IReadOnlyList<string> ContainerNames,
    DateTimeOffset? AddedAt,
    bool Removable,
    int CandidateSourceCount = 0,
    IReadOnlyList<string>? SourceNames = null,
    string? ValidationEvidence = null,
    bool HasConflict = false,
    KeyOriginKind Origin = KeyOriginKind.NONE,
    string ValidationState = "KEY_MISSING",
    string? ProvenanceDetail = null);

public sealed record KeyDiscoveryIssue(string SourceName, KeyStatus Status, string Message);

public sealed record KeyImportResult(int ImportedCount, IReadOnlyList<string> ImportedGuids, IReadOnlyList<string> Errors);

public sealed record KeyImportPreviewItem(
    string Guid,
    string FormattedGuid,
    string SourceName,
    bool MatchesExpectedContainer,
    bool CurrentlyMissing,
    bool AlreadyValidated,
    bool HasConflict,
    int ContainerCount);

public sealed record KeyImportPreview(
    bool CanImport,
    int ParsedCount,
    int UniqueGuidsCount,
    int DuplicateInputCount,
    int ConflictCount,
    int MatchingExpectedGuidsCount,
    int MatchingMissingGuidsCount,
    int AlreadyValidatedGuidsCount,
    int UnmatchedGuidsCount,
    int CurrentExpectedGuidsCount,
    int CurrentValidatedGuidsCount,
    int ProjectedValidatedGuidsCount,
    int ProjectedMissingGuidsCount,
    double ProjectedCoveragePercent,
    IReadOnlyList<KeyImportPreviewItem> Items,
    IReadOnlyList<string> Errors);

public sealed record PeBinaryInspection(
    string FileName,
    long FileSizeBytes,
    string ExecutableFingerprint,
    DateTimeOffset? TimeStampUtc,
    int SectionCount,
    IReadOnlyList<string> PackedOrProtectedSections,
    double MaxCodeEntropy,
    int PatternMatches,
    int UniqueCandidatesCount,
    bool IsPackedOrProtected,
    string Verdict);

public sealed record KeyDiscoveryReport(
    IReadOnlyList<KeyCandidate> Candidates,
    IReadOnlyList<KeyDiscoveryIssue> Issues,
    IReadOnlyList<KeyProviderReport> Providers,
    string CombinedFingerprint,
    int ProviderSuccessCount,
    int ProviderFailureCount,
    IReadOnlyList<PeBinaryInspection>? ExecutableInspections = null);

/// <summary>Local encrypted storage for authorized per-GUID keys. Never writes plaintext keys to disk.</summary>
public sealed class SecureKeyStore
{
    private sealed record StoredFile(int Version, List<StoredEntry> Entries);
    private sealed record StoredEntry(string Guid, string ProtectedBase64, string SourceName, DateTimeOffset AddedAt, string? Origin = null);

    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web) { WriteIndented = true };
    private readonly string _file;
    private readonly IKeyProtector _protector;
    private readonly object _gate = new();

    public SecureKeyStore(string? storePath = null, IKeyProtector? protector = null)
    {
        _file = storePath ?? DefaultPath();
        _protector = protector ?? new DpapiKeyProtector();
    }

    public string StorePath => _file;

    public static string DefaultPath() =>
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Deducer", "keystore.dpapi");

    public IReadOnlyList<KeyCandidate> Load(List<KeyDiscoveryIssue>? issues = null)
    {
        lock (_gate)
        {
            if (!File.Exists(_file)) return [];
            try
            {
                var doc = JsonSerializer.Deserialize<StoredFile>(File.ReadAllText(_file, Encoding.UTF8), Json);
                if (doc?.Entries == null) return [];
                var list = new List<KeyCandidate>();
                foreach (var e in doc.Entries)
                {
                    if (!KeyGuidHelper.TryNormalize(e.Guid, out var guid)) continue;
                    try
                    {
                        var raw = Encoding.UTF8.GetString(_protector.Unprotect(Convert.FromBase64String(e.ProtectedBase64)));
                        if (ArchiveKey.TryParse(raw, out var key) && key != null)
                        {
                            var src = string.IsNullOrWhiteSpace(e.SourceName) ? "LocalSecureStore" : e.SourceName;
                            var parsedOrigin = Enum.TryParse<KeyOriginKind>(e.Origin, true, out var parsed)
                                ? parsed
                                : KeyProvenanceHelper.ClassifySource(src, KeyOriginKind.MANUALLY_PROVIDED);
                            list.Add(new KeyCandidate(guid, src, key, e.AddedAt, fromSecureStore: true, origin: parsedOrigin));
                        }
                    }
                    catch (Exception ex) when (ex is CryptographicException or FormatException or PlatformNotSupportedException)
                    {
                        issues?.Add(new KeyDiscoveryIssue("LocalSecureStore", KeyStatus.KEY_SOURCE_UNAVAILABLE, $"Could not unprotect stored key for GUID {guid}: {ex.Message}"));
                    }
                }
                return list;
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException or JsonException)
            {
                issues?.Add(new KeyDiscoveryIssue("LocalSecureStore", KeyStatus.KEY_SOURCE_UNAVAILABLE, $"Secure key store unreadable: {e.Message}"));
                return [];
            }
        }
    }

    public void AddOrUpdate(string guidHex, ArchiveKey key, string sourceName = "LocalSecureStore", KeyOriginKind origin = KeyOriginKind.MANUALLY_PROVIDED) =>
        AddOrUpdateRange([(guidHex, key, sourceName, origin)]);

    public void AddOrUpdateRange(IEnumerable<(string GuidHex, ArchiveKey Key, string SourceName, KeyOriginKind Origin)> items)
    {
        var now = DateTimeOffset.UtcNow;
        var prepared = items.Select(item =>
        {
            var norm = KeyGuidHelper.Normalize(item.GuidHex);
            var protectedBytes = _protector.Protect(Encoding.UTF8.GetBytes(item.Key.Reveal()));
            return (Norm: norm, Entry: new StoredEntry(norm, Convert.ToBase64String(protectedBytes), item.SourceName, now, item.Origin.ToString()));
        }).ToArray();
        if (prepared.Length == 0) return;
        lock (_gate)
        {
            var entries = ReadRawEntries();
            var replacing = new HashSet<string>(prepared.Select(p => p.Norm), StringComparer.OrdinalIgnoreCase);
            entries.RemoveAll(e => KeyGuidHelper.TryNormalize(e.Guid, out var g) && replacing.Contains(g));
            foreach (var (_, entry) in prepared)
                entries.Add(entry);
            WriteRawEntries(entries);
        }
    }

    public bool Remove(string guidHex)
    {
        var norm = KeyGuidHelper.Normalize(guidHex);
        lock (_gate)
        {
            var entries = ReadRawEntries();
            var removed = entries.RemoveAll(e => KeyGuidHelper.TryNormalize(e.Guid, out var g) && g == norm) > 0;
            if (removed) WriteRawEntries(entries);
            return removed;
        }
    }

    private List<StoredEntry> ReadRawEntries()
    {
        if (!File.Exists(_file)) return [];
        try { return JsonSerializer.Deserialize<StoredFile>(File.ReadAllText(_file, Encoding.UTF8), Json)?.Entries ?? []; }
        catch (Exception e) when (e is IOException or JsonException) { return []; }
    }

    private void WriteRawEntries(List<StoredEntry> entries)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(_file)!);
        var tmp = $"{_file}.{Guid.NewGuid():N}.tmp";
        try
        {
            File.WriteAllText(tmp, JsonSerializer.Serialize(new StoredFile(1, entries), Json), new UTF8Encoding(false));
            File.Move(tmp, _file, true);
        }
        catch
        {
            try { if (File.Exists(tmp)) File.Delete(tmp); } catch (IOException) { }
            throw;
        }
    }
}

/// <summary>Discovers authorized candidate keys from configured and local secure sources without guessing or brute-forcing.</summary>
public static partial class KeyDiscoveryService
{
    private static readonly JsonDocumentOptions Lenient = new() { CommentHandling = JsonCommentHandling.Skip, AllowTrailingCommas = true };

    public static (IReadOnlyList<KeyCandidate> Candidates, IReadOnlyList<KeyDiscoveryIssue> Issues) Discover(
        string root,
        DeducerSettings settings,
        SecureKeyStore store,
        Func<string, string?>? env = null)
    {
        var report = DiscoverAll(root, settings, store, env);
        return (report.Candidates, report.Issues);
    }

    public static KeyDiscoveryReport DiscoverAll(
        string root,
        DeducerSettings settings,
        SecureKeyStore store,
        Func<string, string?>? env = null,
        IEnumerable<IKeyProvider>? extraProviders = null,
        HttpMessageHandler? httpHandler = null) =>
        DiscoverAllAsync(root, settings, store, env, extraProviders, httpHandler).GetAwaiter().GetResult();

    public static async Task<KeyDiscoveryReport> DiscoverAllAsync(
        string root,
        DeducerSettings settings,
        SecureKeyStore store,
        Func<string, string?>? env = null,
        IEnumerable<IKeyProvider>? extraProviders = null,
        HttpMessageHandler? httpHandler = null,
        CancellationToken ct = default,
        Func<IKeyProvider, KeyProviderReport?>? cachedSkipSelector = null)
    {
        var providers = KeyProviderRegistry.BuildDefaultProviders(root, settings, store, env, httpHandler)
            .Concat(extraProviders ?? [])
            .ToArray();

        var rawCandidates = new List<KeyCandidate>();
        var issues = new List<KeyDiscoveryIssue>();
        var reports = new List<KeyProviderReport>(providers.Length);
        var inspections = new List<PeBinaryInspection>();
        var fpBuilder = new StringBuilder();

        foreach (var provider in providers)
        {
            ct.ThrowIfCancellationRequested();
            try
            {
                if (cachedSkipSelector?.Invoke(provider) is { } cachedReport)
                {
                    reports.Add(cachedReport);
                    fpBuilder.Append(provider.ProviderId).Append(':').Append(cachedReport.SourceFingerprint).Append(';');
                    continue;
                }
                var output = await provider.DiscoverAsync(ct);
                rawCandidates.AddRange(output.Candidates);
                issues.AddRange(output.Issues);
                reports.Add(output.Report);
                if (output.ExecutableInspections is { Count: > 0 })
                    inspections.AddRange(output.ExecutableInspections);
                fpBuilder.Append(provider.ProviderId).Append(':').Append(output.Report.SourceFingerprint).Append(';');
            }
            catch (OperationCanceledException) { throw; }
            catch (Exception e)
            {
                var msg = SecretRedactor.Redact($"{e.GetType().Name}: {e.Message}", rawCandidates.Select(c => c.Key));
                issues.Add(new KeyDiscoveryIssue(provider.DisplayName, KeyStatus.KEY_SOURCE_UNAVAILABLE, msg));
                reports.Add(new KeyProviderReport(
                    provider.ProviderId,
                    provider.DisplayName,
                    provider.Kind,
                    provider.AuthorizationScope,
                    KeyProviderRunStatus.ERROR,
                    provider.ComputeFingerprint(),
                    0,
                    1,
                    msg,
                    DateTimeOffset.UtcNow,
                    KeyProvenanceHelper.ClassifySource(provider.DisplayName)));
            }
        }

        var merged = MergeAndDetectConflicts(rawCandidates, issues);
        var combinedFp = Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(fpBuilder.ToString())));
        var successCount = reports.Count(r => r.Status == KeyProviderRunStatus.AVAILABLE);
        var failCount = reports.Count(r => r.Status is KeyProviderRunStatus.UNAVAILABLE or KeyProviderRunStatus.ERROR);
        return new KeyDiscoveryReport(merged, issues, reports, combinedFp, successCount, failCount, inspections);
    }

    public static KeyImportPreview PreviewImport(
        string? guidInput,
        string? keyText,
        string? filePath,
        IReadOnlyDictionary<string, IReadOnlyList<string>>? expectedGuidContainers = null,
        IReadOnlySet<string>? alreadyValidatedGuids = null)
    {
        var errors = new List<string>();
        var parsed = ParseInput(guidInput, keyText, filePath, errors);
        var redactedErrors = errors.Select(e => SecretRedactor.Redact(e)).ToArray();

        var uniquePairs = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var deduped = new List<KeyCandidate>();
        var duplicateCount = 0;
        foreach (var c in parsed)
        {
            if (uniquePairs.Add($"{c.GuidHex}|{c.KeyFingerprint}"))
                deduped.Add(c);
            else
                duplicateCount++;
        }

        var conflicts = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var grp in deduped.GroupBy(c => c.GuidHex, StringComparer.OrdinalIgnoreCase))
        {
            if (grp.Select(x => x.KeyFingerprint).Distinct().Count() > 1)
                conflicts.Add(grp.Key);
        }

        var expected = expectedGuidContainers ?? new Dictionary<string, IReadOnlyList<string>>(StringComparer.OrdinalIgnoreCase);
        var validated = alreadyValidatedGuids ?? new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var uniqueGuids = deduped.Select(c => c.GuidHex).Distinct(StringComparer.OrdinalIgnoreCase).ToArray();
        var matchingExpected = 0;
        var matchingMissing = 0;
        var alreadyValid = 0;
        var unmatched = 0;
        var items = new List<KeyImportPreviewItem>(uniqueGuids.Length);

        foreach (var guid in uniqueGuids)
        {
            var first = deduped.First(c => c.GuidHex.Equals(guid, StringComparison.OrdinalIgnoreCase));
            var inExpected = expected.TryGetValue(guid, out var containers);
            var isAlreadyValid = validated.Contains(guid);
            var isMissing = inExpected && !isAlreadyValid;
            if (inExpected) matchingExpected++;
            else unmatched++;
            if (isMissing) matchingMissing++;
            if (isAlreadyValid) alreadyValid++;

            items.Add(new KeyImportPreviewItem(
                Guid: guid,
                FormattedGuid: KeyGuidHelper.FormatReadable(guid),
                SourceName: first.SourceName,
                MatchesExpectedContainer: inExpected,
                CurrentlyMissing: isMissing,
                AlreadyValidated: isAlreadyValid,
                HasConflict: conflicts.Contains(guid),
                ContainerCount: containers?.Count ?? 0));
        }

        var expectedTotal = expected.Count;
        var currentValidated = validated.Count;
        var projectedValidated = Math.Min(expectedTotal, currentValidated + matchingMissing);
        var projectedMissing = Math.Max(0, expectedTotal - projectedValidated);
        var projectedPct = expectedTotal == 0 ? 100.0 : Math.Round(100.0 * projectedValidated / expectedTotal, 2);

        return new KeyImportPreview(
            CanImport: deduped.Count > 0,
            ParsedCount: parsed.Count,
            UniqueGuidsCount: uniqueGuids.Length,
            DuplicateInputCount: duplicateCount,
            ConflictCount: conflicts.Count,
            MatchingExpectedGuidsCount: matchingExpected,
            MatchingMissingGuidsCount: matchingMissing,
            AlreadyValidatedGuidsCount: alreadyValid,
            UnmatchedGuidsCount: unmatched,
            CurrentExpectedGuidsCount: expectedTotal,
            CurrentValidatedGuidsCount: currentValidated,
            ProjectedValidatedGuidsCount: projectedValidated,
            ProjectedMissingGuidsCount: projectedMissing,
            ProjectedCoveragePercent: projectedPct,
            Items: items,
            Errors: redactedErrors);
    }

    public static KeyImportResult ImportToStore(SecureKeyStore store, string? guidInput, string? keyText, string? filePath)
    {
        var imported = new List<string>();
        var errors = new List<string>();
        var parsed = ParseInput(guidInput, keyText, filePath, errors);
        var secrets = parsed.Select(c => c.Key).ToArray();
        var merged = MergeAndDetectConflicts(parsed, new List<KeyDiscoveryIssue>());
        var seenGuids = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        var batch = new List<(string GuidHex, ArchiveKey Key, string SourceName, KeyOriginKind Origin)>();
        foreach (var c in merged)
        {
            // Keep first candidate per GUID if input itself didn't conflict; warn if input conflicted.
            if (!seenGuids.Add(c.GuidHex))
            {
                errors.Add($"Conflicting keys supplied for GUID {KeyGuidHelper.FormatReadable(c.GuidHex)}; kept first candidate.");
                continue;
            }
            batch.Add((c.GuidHex, c.Key, c.SourceName, KeyOriginKind.MANUALLY_PROVIDED));
            imported.Add(c.GuidHex);
        }
        if (batch.Count > 0)
            store.AddOrUpdateRange(batch);

        var safeErrors = errors.Select(e => SecretRedactor.Redact(e, secrets)).ToArray();
        return new KeyImportResult(imported.Count, imported, safeErrors);
    }

    internal static IReadOnlyList<KeyCandidate> MergeAndDetectConflicts(IEnumerable<KeyCandidate> raw, List<KeyDiscoveryIssue> issues)
    {
        var merged = new List<KeyCandidate>();
        foreach (var byGuid in raw.GroupBy(c => c.GuidHex, StringComparer.OrdinalIgnoreCase))
        {
            var distinctByKey = new List<KeyCandidate>();
            foreach (var byFp in byGuid.GroupBy(c => c.KeyFingerprint, StringComparer.OrdinalIgnoreCase))
            {
                var ranked = byFp
                    .OrderByDescending(x => KeyProvenanceHelper.OriginPrecedence(x.Origin))
                    .ThenByDescending(x => x.FromSecureStore)
                    .ToArray();
                var primary = ranked[0];
                var allSources = ranked.SelectMany(x => x.ProvenanceSources).Distinct(StringComparer.OrdinalIgnoreCase).ToArray();
                var anySecure = ranked.Any(x => x.FromSecureStore);
                var earliestOrLatest = ranked.Select(x => x.AddedAt).FirstOrDefault(d => d != null);
                var anyPersist = ranked.Any(x => x.PersistToStoreIfValidated);
                var details = string.Join("; ", ranked.Select(x => x.ProvenanceDetail).Where(d => !string.IsNullOrWhiteSpace(d)).Distinct(StringComparer.Ordinal));
                distinctByKey.Add(new KeyCandidate(
                    primary.GuidHex,
                    primary.SourceName,
                    primary.Key,
                    earliestOrLatest,
                    anySecure,
                    allSources,
                    anyPersist,
                    primary.Origin,
                    string.IsNullOrEmpty(details) ? null : details));
            }
            if (!KeyGuidHelper.IsUnassigned(byGuid.Key) && distinctByKey.Count > 1)
            {
                var srcSummary = string.Join(", ", distinctByKey.SelectMany(d => d.ProvenanceSources).Distinct(StringComparer.OrdinalIgnoreCase));
                issues.Add(new KeyDiscoveryIssue(
                    KeyGuidHelper.FormatReadable(byGuid.Key),
                    KeyStatus.KEY_FOUND_UNVALIDATED,
                    $"Conflicting candidate keys ({distinctByKey.Count}) found for GUID {KeyGuidHelper.FormatReadable(byGuid.Key)} from [{srcSummary}]; validating candidates against container without guessing."));
            }
            merged.AddRange(distinctByKey.OrderByDescending(d => KeyProvenanceHelper.OriginPrecedence(d.Origin)));
        }
        return merged;
    }

    private static List<KeyCandidate> ParseInput(string? guidInput, string? keyText, string? filePath, List<string> errors)
    {
        if (!string.IsNullOrWhiteSpace(filePath))
        {
            if (!File.Exists(filePath))
            {
                errors.Add($"Key file not found: {filePath}");
                return [];
            }
            try
            {
                var content = File.ReadAllText(filePath, Encoding.UTF8);
                return ParseContent(guidInput, content, $"Imported File ({Path.GetFileName(filePath)})", errors);
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException)
            {
                errors.Add($"Could not read key file: {e.Message}");
                return [];
            }
        }

        if (string.IsNullOrWhiteSpace(keyText))
        {
            errors.Add("No key or key file was provided.");
            return [];
        }

        return ParseContent(guidInput, keyText, "User Import", errors);
    }

    internal static List<KeyCandidate> ParseContent(string? guidInput, string content, string sourceName, List<string> errors)
    {
        var result = new List<KeyCandidate>();
        var trimmed = content.Trim().TrimStart('\uFEFF');

        if (trimmed.StartsWith('{') || trimmed.StartsWith('['))
        {
            try
            {
                var node = JsonNode.Parse(trimmed, null, Lenient);
                if (node is JsonObject obj)
                {
                    ExtractJsonKeys(obj, sourceName, result, errors);
                    return result;
                }
                if (node is JsonArray arr)
                {
                    ExtractDynamicKeyArray(arr, sourceName, result, errors);
                    return result;
                }
                errors.Add("JSON root must be an object or array.");
                return result;
            }
            catch (JsonException)
            {
                errors.Add("Key input is not valid JSON.");
                return result;
            }
        }

        // Single 64-hex or 32-byte Base64 key with optional GUID parameter
        if (TryParseKeyMaterial(trimmed, out var singleKey) && singleKey != null)
        {
            if (!KeyGuidHelper.TryNormalize(guidInput, out var g))
            {
                errors.Add("GUID must be 32 hexadecimal digits.");
                return result;
            }
            result.Add(new KeyCandidate(g, sourceName, singleKey));
            return result;
        }

        // Line-based key list: <guid> <0xkey|base64> | <guid>=<key> | <guid>\t<key> | <guid>,<key>
        var lineNo = 0;
        foreach (var rawLine in trimmed.Split(['\r', '\n'], StringSplitOptions.RemoveEmptyEntries))
        {
            lineNo++;
            var line = rawLine.Trim();
            if (line.Length == 0 || line.StartsWith('#') || line.StartsWith("//")) continue;
            var parts = LineSplitRegex().Split(line, 2);
            if (lineNo == 1 && parts.Length == 2 &&
                parts[0].Trim().Trim('"').Equals("guid", StringComparison.OrdinalIgnoreCase) &&
                parts[1].Trim().Trim('"') is var h2 &&
                (h2.Equals("key", StringComparison.OrdinalIgnoreCase) || h2.Equals("aes_key", StringComparison.OrdinalIgnoreCase)))
            {
                continue;
            }
            if (parts.Length == 2 &&
                KeyGuidHelper.TryNormalize(parts[0].Trim().Trim('"'), out var g) &&
                TryParseKeyMaterial(parts[1].Trim().Trim('"'), out var k) && k != null)
            {
                result.Add(new KeyCandidate(g, sourceName, k));
            }
            else
            {
                errors.Add($"Line {lineNo} could not be parsed as <GUID> <64-hex/base64 key>.");
            }
        }
        return result;
    }

    internal static void ReadKeyFromFile(string path, string sourceName, List<KeyCandidate> outList, List<KeyDiscoveryIssue> issues)
    {
        if (!File.Exists(path))
        {
            issues.Add(new KeyDiscoveryIssue(sourceName, KeyStatus.KEY_SOURCE_UNAVAILABLE, $"Configured key_from file does not exist: {path}"));
            return;
        }
        try
        {
            var obj = JsonNode.Parse(File.ReadAllText(path, Encoding.UTF8), null, Lenient) as JsonObject;
            if (obj == null)
            {
                issues.Add(new KeyDiscoveryIssue(sourceName, KeyStatus.KEY_INVALID, "Configured key_from JSON root must be an object."));
                return;
            }
            var errors = new List<string>();
            ExtractJsonKeys(obj, sourceName, outList, errors);
            foreach (var err in errors)
                issues.Add(new KeyDiscoveryIssue(sourceName, KeyStatus.KEY_INVALID, SecretRedactor.Redact(err)));
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or JsonException)
        {
            issues.Add(new KeyDiscoveryIssue(sourceName, KeyStatus.KEY_SOURCE_UNAVAILABLE, $"Cannot read key_from file: {SecretRedactor.Redact(e.Message)}"));
        }
    }

    internal static void ReadKeyFile(string path, string sourceName, List<KeyCandidate> outList, List<KeyDiscoveryIssue> issues)
    {
        try
        {
            var errors = new List<string>();
            var parsed = ParseContent(null, File.ReadAllText(path, Encoding.UTF8), sourceName, errors);
            outList.AddRange(parsed);
            foreach (var err in errors)
                issues.Add(new KeyDiscoveryIssue(sourceName, KeyStatus.KEY_INVALID, SecretRedactor.Redact(err)));
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            issues.Add(new KeyDiscoveryIssue(sourceName, KeyStatus.KEY_SOURCE_UNAVAILABLE, $"Cannot read {path}: {SecretRedactor.Redact(e.Message)}"));
        }
    }

    private static readonly HashSet<string> KnownJsonWrapperKeys = new(StringComparer.OrdinalIgnoreCase)
    {
        "aes_keys",
        "aes_keys_by_guid",
        "decoder_path",
        "mainKey",
        "main_key",
        "dynamicKeys",
        "dynamic_keys",
        "keys",
        "data",
    };

    private static bool TryGetPropertyIgnoreCase(JsonObject obj, ReadOnlySpan<string> names, out JsonNode? value)
    {
        foreach (var candidateName in names)
        {
            foreach (var kv in obj)
            {
                if (string.Equals(kv.Key, candidateName, StringComparison.OrdinalIgnoreCase))
                {
                    value = kv.Value;
                    return true;
                }
            }
        }
        value = null;
        return false;
    }

    internal static void ExtractJsonKeys(JsonObject obj, string sourceName, List<KeyCandidate> outList, List<string> errors)
    {
        if (obj["aes_keys"] is JsonObject aesKeys && aesKeys["SilverPalace"] is JsonValue sp && sp.TryGetValue<string>(out var mainHex))
        {
            TryAddPrimaryKey(mainHex, "aes_keys.SilverPalace", sourceName, outList, errors);
        }
        if (TryGetPropertyIgnoreCase(obj, ["mainKey", "main_key"], out var mainNode) && mainNode is JsonValue mainVal && mainVal.TryGetValue<string>(out var fmodelMainHex))
        {
            TryAddPrimaryKey(fmodelMainHex, "mainKey", sourceName, outList, errors);
        }
        if (obj["aes_keys_by_guid"] is JsonObject byGuid)
        {
            foreach (var kv in byGuid)
                TryAddPair(kv.Key, kv.Value, sourceName, outList, errors);
        }
        if (TryGetPropertyIgnoreCase(obj, ["dynamicKeys", "dynamic_keys", "keys", "data"], out var dynNode))
        {
            if (dynNode is JsonArray dynArr)
                ExtractDynamicKeyArray(dynArr, sourceName, outList, errors);
            else if (dynNode is JsonObject dynMap)
            {
                foreach (var kv in dynMap)
                    TryAddPair(kv.Key, kv.Value, sourceName, outList, errors);
            }
            else if (dynNode != null)
                errors.Add("dynamicKeys must be an array or object.");
        }
        foreach (var kv in obj)
        {
            if (KnownJsonWrapperKeys.Contains(kv.Key)) continue;
            if (KeyGuidHelper.TryNormalize(kv.Key, out var g) && kv.Value is JsonValue val && val.TryGetValue<string>(out var hex))
            {
                if (TryParseKeyMaterial(hex, out var key) && key != null)
                    outList.Add(new KeyCandidate(g, sourceName, key));
                else if (!string.IsNullOrWhiteSpace(hex))
                    errors.Add($"Invalid 64-hex or 32-byte Base64 key for GUID {g}");
            }
        }
    }

    private static void TryAddPrimaryKey(string? mainHex, string fieldName, string sourceName, List<KeyCandidate> outList, List<string> errors)
    {
        if (string.IsNullOrWhiteSpace(mainHex)) return;
        if (TryParseKeyMaterial(mainHex, out var k) && k != null)
            outList.Add(new KeyCandidate(KeyGuidHelper.ZeroGuidHex, sourceName, k));
        else
            errors.Add($"Invalid 64-hex or 32-byte Base64 key for {fieldName}.");
    }

    private static void ExtractDynamicKeyArray(JsonArray arr, string sourceName, List<KeyCandidate> outList, List<string> errors)
    {
        for (var i = 0; i < arr.Count; i++)
        {
            if (arr[i] is not JsonObject entry)
            {
                errors.Add($"dynamicKeys[{i}] must be an object with guid and key.");
                continue;
            }
            if (!TryGetPropertyIgnoreCase(entry, ["guid", "keyGuid", "id"], out var guidNode) ||
                guidNode is not JsonValue gv || !gv.TryGetValue<string>(out var rawGuid) ||
                string.IsNullOrWhiteSpace(rawGuid))
            {
                errors.Add($"dynamicKeys[{i}] missing non-empty guid.");
                continue;
            }
            if (!TryGetPropertyIgnoreCase(entry, ["key", "aesKey", "keyHex"], out var keyNode) ||
                keyNode is not JsonValue kv || !kv.TryGetValue<string>(out _))
            {
                errors.Add($"dynamicKeys[{i}] missing key.");
                continue;
            }
            TryAddPair(rawGuid, keyNode, sourceName, outList, errors);
        }
    }

    private static void TryAddPair(string rawGuid, JsonNode? val, string sourceName, List<KeyCandidate> outList, List<string> errors)
    {
        if (val is not JsonValue v || !v.TryGetValue<string>(out var hex)) return;
        if (!KeyGuidHelper.TryNormalize(rawGuid, out var g)) { errors.Add($"Invalid GUID: {rawGuid}"); return; }
        if (!TryParseKeyMaterial(hex, out var key) || key == null) { errors.Add($"Invalid 64-hex or 32-byte Base64 key for GUID {g}"); return; }
        outList.Add(new KeyCandidate(g, sourceName, key));
    }

    /// <summary>Parses a 32-byte AES key expressed either as 64-hex (optional 0x prefix) or 44-char standard Base64.</summary>
    internal static bool TryParseKeyMaterial(string? text, out ArchiveKey? key)
    {
        if (ArchiveKey.TryParse(text, out key) && key != null)
            return true;
        key = null;
        if (string.IsNullOrWhiteSpace(text)) return false;
        var trimmed = text.Trim();
        if (trimmed.Length is >= 43 and <= 48 && !trimmed.Contains(' '))
        {
            Span<byte> buf = stackalloc byte[36];
            if (Convert.TryFromBase64String(trimmed, buf, out var written) && written == 32)
                return ArchiveKey.TryParse("0x" + Convert.ToHexString(buf[..32]), out key);
        }
        return false;
    }

    [GeneratedRegex(@"[\s,=:\t]+")]
    private static partial Regex LineSplitRegex();
}

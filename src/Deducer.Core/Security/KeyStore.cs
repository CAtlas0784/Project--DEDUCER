using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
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
            }
        }
        return Hex64Pattern().Replace(output, "[REDACTED_KEY]");
    }
}

public static class KeyGuidHelper
{
    public const string ZeroGuidHex = "00000000000000000000000000000000";

    public static string Normalize(string? guidText)
    {
        if (string.IsNullOrWhiteSpace(guidText)) return ZeroGuidHex;
        var clean = new string(guidText.Where(char.IsAsciiHexDigit).ToArray()).ToUpperInvariant();
        if (clean.Length != 32)
            throw new ConfigException("Key GUID must contain 32 hexadecimal characters");
        return clean;
    }

    public static bool TryNormalize(string? guidText, out string normalized)
    {
        normalized = ZeroGuidHex;
        if (string.IsNullOrWhiteSpace(guidText)) return true;
        var clean = new string(guidText.Where(char.IsAsciiHexDigit).ToArray()).ToUpperInvariant();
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
}

public sealed class KeyCandidate
{
    internal KeyCandidate(string guidHex, string sourceName, ArchiveKey key, DateTimeOffset? addedAt = null, bool fromSecureStore = false)
    {
        GuidHex = guidHex;
        SourceName = sourceName;
        Key = key;
        AddedAt = addedAt;
        FromSecureStore = fromSecureStore;
    }

    public string GuidHex { get; }
    public string SourceName { get; }
    internal ArchiveKey Key { get; }
    public DateTimeOffset? AddedAt { get; }
    public bool FromSecureStore { get; }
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
    bool Removable);

public sealed record KeyDiscoveryIssue(string SourceName, KeyStatus Status, string Message);

public sealed record KeyImportResult(int ImportedCount, IReadOnlyList<string> ImportedGuids, IReadOnlyList<string> Errors);

/// <summary>Local encrypted storage for authorized per-GUID keys. Never writes plaintext keys to disk.</summary>
public sealed class SecureKeyStore
{
    private sealed record StoredFile(int Version, List<StoredEntry> Entries);
    private sealed record StoredEntry(string Guid, string ProtectedBase64, string SourceName, DateTimeOffset AddedAt);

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
                            list.Add(new KeyCandidate(guid, string.IsNullOrWhiteSpace(e.SourceName) ? "LocalSecureStore" : e.SourceName, key, e.AddedAt, fromSecureStore: true));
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

    public void AddOrUpdate(string guidHex, ArchiveKey key, string sourceName = "LocalSecureStore")
    {
        var norm = KeyGuidHelper.Normalize(guidHex);
        var protectedBytes = _protector.Protect(Encoding.UTF8.GetBytes(key.Reveal()));
        var entry = new StoredEntry(norm, Convert.ToBase64String(protectedBytes), sourceName, DateTimeOffset.UtcNow);
        lock (_gate)
        {
            var entries = ReadRawEntries();
            entries.RemoveAll(e => KeyGuidHelper.TryNormalize(e.Guid, out var g) && g == norm);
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
        var candidates = new List<KeyCandidate>();
        var issues = new List<KeyDiscoveryIssue>();
        var readEnv = env ?? Environment.GetEnvironmentVariable;

        // 1. Environment variable (primary GUID zero)
        var envKey = readEnv("DEDUCER_AES_KEY");
        if (!string.IsNullOrWhiteSpace(envKey))
        {
            if (ArchiveKey.TryParse(envKey, out var k) && k != null)
                candidates.Add(new KeyCandidate(KeyGuidHelper.ZeroGuidHex, "Environment (DEDUCER_AES_KEY)", k));
            else
                issues.Add(new KeyDiscoveryIssue("Environment", KeyStatus.KEY_INVALID, "DEDUCER_AES_KEY is not a valid 64-hex AES key."));
        }

        // 2. config/settings.json aes_key (primary GUID zero)
        if (settings.KeyOrNull is { } cfgKey)
            candidates.Add(new KeyCandidate(KeyGuidHelper.ZeroGuidHex, "Settings (config/settings.json)", cfgKey));

        // 3. key_from JSON (primary + optional aes_keys_by_guid)
        if (!string.IsNullOrWhiteSpace(settings.KeyFromPath))
            ReadKeyFromFile(settings.KeyFromPath, "KeyFrom JSON", candidates, issues);

        // 4. Local DPAPI encrypted key store
        candidates.AddRange(store.Load(issues));

        // 5. Optional authorized key file in config/keys.json
        var localKeysFile = Path.Combine(Path.GetFullPath(root), "config", "keys.json");
        if (File.Exists(localKeysFile))
            ReadKeyFile(localKeysFile, "Authorized Key File (config/keys.json)", candidates, issues);

        return (candidates, issues);
    }

    public static KeyImportResult ImportToStore(SecureKeyStore store, string? guidInput, string? keyText, string? filePath)
    {
        var imported = new List<string>();
        var errors = new List<string>();

        if (!string.IsNullOrWhiteSpace(filePath))
        {
            if (!File.Exists(filePath))
                return new KeyImportResult(0, imported, [$"Key file not found: {filePath}"]);
            try
            {
                var content = File.ReadAllText(filePath, Encoding.UTF8);
                var parsed = ParseContent(guidInput, content, $"Imported File ({Path.GetFileName(filePath)})", errors);
                foreach (var c in parsed)
                {
                    store.AddOrUpdate(c.GuidHex, c.Key, c.SourceName);
                    imported.Add(c.GuidHex);
                }
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException)
            {
                errors.Add($"Could not read key file: {e.Message}");
            }
            return new KeyImportResult(imported.Count, imported, errors);
        }

        if (string.IsNullOrWhiteSpace(keyText))
            return new KeyImportResult(0, imported, ["No key or key file was provided."]);

        var list = ParseContent(guidInput, keyText, "User Import", errors);
        foreach (var c in list)
        {
            store.AddOrUpdate(c.GuidHex, c.Key, c.SourceName);
            imported.Add(c.GuidHex);
        }
        return new KeyImportResult(imported.Count, imported, errors);
    }

    private static List<KeyCandidate> ParseContent(string? guidInput, string content, string sourceName, List<string> errors)
    {
        var result = new List<KeyCandidate>();
        var trimmed = content.Trim();

        if (trimmed.StartsWith('{'))
        {
            try
            {
                var obj = JsonNode.Parse(trimmed, null, Lenient) as JsonObject;
                if (obj == null) { errors.Add("JSON root must be an object."); return result; }
                ExtractJsonKeys(obj, sourceName, result, errors);
                return result;
            }
            catch (JsonException)
            {
                errors.Add("Key input is not valid JSON.");
                return result;
            }
        }

        // Single hex key with optional GUID parameter
        if (ArchiveKey.TryParse(trimmed, out var singleKey) && singleKey != null)
        {
            if (!KeyGuidHelper.TryNormalize(guidInput, out var g))
            {
                errors.Add("GUID must be 32 hexadecimal digits.");
                return result;
            }
            result.Add(new KeyCandidate(g, sourceName, singleKey));
            return result;
        }

        // Line-based key list: <guid> <0xkey> | <guid>=<key> | <guid>\t<key>
        var lineNo = 0;
        foreach (var rawLine in trimmed.Split(['\r', '\n'], StringSplitOptions.RemoveEmptyEntries))
        {
            lineNo++;
            var line = rawLine.Trim();
            if (line.StartsWith('#') || line.StartsWith("//")) continue;
            var parts = LineSplitRegex().Split(line, 2);
            if (parts.Length == 2 && KeyGuidHelper.TryNormalize(parts[0], out var g) && ArchiveKey.TryParse(parts[1], out var k) && k != null)
                result.Add(new KeyCandidate(g, sourceName, k));
            else
                errors.Add($"Line {lineNo} could not be parsed as <GUID> <64-hex key>.");
        }
        return result;
    }

    private static void ReadKeyFromFile(string path, string sourceName, List<KeyCandidate> outList, List<KeyDiscoveryIssue> issues)
    {
        if (!File.Exists(path))
        {
            issues.Add(new KeyDiscoveryIssue(sourceName, KeyStatus.KEY_SOURCE_UNAVAILABLE, $"Configured key_from file does not exist: {path}"));
            return;
        }
        try
        {
            var obj = JsonNode.Parse(File.ReadAllText(path, Encoding.UTF8), null, Lenient) as JsonObject;
            if (obj == null) return;
            var dummyErrors = new List<string>();
            ExtractJsonKeys(obj, sourceName, outList, dummyErrors);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or JsonException)
        {
            issues.Add(new KeyDiscoveryIssue(sourceName, KeyStatus.KEY_SOURCE_UNAVAILABLE, $"Cannot read key_from file: {e.Message}"));
        }
    }

    private static void ReadKeyFile(string path, string sourceName, List<KeyCandidate> outList, List<KeyDiscoveryIssue> issues)
    {
        try
        {
            var errors = new List<string>();
            outList.AddRange(ParseContent(null, File.ReadAllText(path, Encoding.UTF8), sourceName, errors));
            if (errors.Count > 0)
                issues.Add(new KeyDiscoveryIssue(sourceName, KeyStatus.KEY_INVALID, errors[0]));
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            issues.Add(new KeyDiscoveryIssue(sourceName, KeyStatus.KEY_SOURCE_UNAVAILABLE, $"Cannot read {path}: {e.Message}"));
        }
    }

    private static void ExtractJsonKeys(JsonObject obj, string sourceName, List<KeyCandidate> outList, List<string> errors)
    {
        if (obj["aes_keys"] is JsonObject aesKeys && aesKeys["SilverPalace"] is JsonValue sp && sp.TryGetValue<string>(out var mainHex))
        {
            if (ArchiveKey.TryParse(mainHex, out var k) && k != null)
                outList.Add(new KeyCandidate(KeyGuidHelper.ZeroGuidHex, sourceName, k));
        }
        if (obj["aes_keys_by_guid"] is JsonObject byGuid)
        {
            foreach (var kv in byGuid)
                TryAddPair(kv.Key, kv.Value, sourceName, outList, errors);
        }
        foreach (var kv in obj)
        {
            if (kv.Key is "aes_keys" or "aes_keys_by_guid" or "decoder_path") continue;
            if (KeyGuidHelper.TryNormalize(kv.Key, out var g) && kv.Value is JsonValue val && val.TryGetValue<string>(out var hex) &&
                ArchiveKey.TryParse(hex, out var key) && key != null)
            {
                outList.Add(new KeyCandidate(g, sourceName, key));
            }
        }
    }

    private static void TryAddPair(string rawGuid, JsonNode? val, string sourceName, List<KeyCandidate> outList, List<string> errors)
    {
        if (val is not JsonValue v || !v.TryGetValue<string>(out var hex)) return;
        if (!KeyGuidHelper.TryNormalize(rawGuid, out var g)) { errors.Add($"Invalid GUID: {rawGuid}"); return; }
        if (!ArchiveKey.TryParse(hex, out var key) || key == null) { errors.Add($"Invalid 64-hex key for GUID {g}"); return; }
        outList.Add(new KeyCandidate(g, sourceName, key));
    }

    [GeneratedRegex(@"[\s,=:\t]+")]
    private static partial Regex LineSplitRegex();
}

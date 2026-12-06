using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using CUE4Parse.Encryption.Aes;
using CUE4Parse.UE4.IO;
using CUE4Parse.UE4.IO.Objects;
using CUE4Parse.UE4.Pak;
using CUE4Parse.UE4.Versions;
using Deducer.Core.Archives;
using Deducer.Core.Config;
using Deducer.Core.Diagnostics;
using Deducer.Core.Security;

namespace Deducer.App.Tests;

public partial class AesFinalKeyAuditTests
{
    private static string RepoRoot =>
        Path.GetFullPath(Path.Combine(AppContext.BaseDirectory, "..", "..", "..", "..", ".."));

    [GeneratedRegex(@"(?i)(?:0x)?([0-9a-f]{64})\b")]
    private static partial Regex Hex64Regex();

    [Fact]
    public void Audit_final_missing_aes_guid_using_only_authorized_sources()
    {
        var settingsPath = Path.Combine(RepoRoot, "config", "settings.json");
        if (!File.Exists(settingsPath)) return;

        var settings = DeducerSettings.Load(RepoRoot);
        if (string.IsNullOrEmpty(settings.GameDir) || !Directory.Exists(settings.GameDir)) return;

        const string missingGuidNoDash = "28907E434A58B6EC9317099A62B673EB";
        const string missingGuidDashed = "28907E43-4A58B6EC-9317099A-62B673EB";
        const string swappedGuidNoDash = "437E9028ECB6584A9A091793EB73B662";

        // 1. Verify GUID normalization & FGuid round-trip (rule out byte-order/serialization bugs)
        Assert.Equal(missingGuidNoDash, KeyGuidHelper.Normalize(missingGuidDashed));
        Assert.Equal(missingGuidNoDash, KeyGuidHelper.FromFGuid(KeyGuidHelper.ToFGuid(missingGuidNoDash)));

        var store = new SecureKeyStore();
        var disc = KeyDiscoveryService.DiscoverAll(RepoRoot, settings, store);
        var scan = ContainerScanner.Scan(settings.GameDir, disc);

        var missingContainer = scan.Containers.FirstOrDefault(c =>
            c.ContainerName.Equals("pakchunk51-Extra-WindowsClient_4_P", StringComparison.OrdinalIgnoreCase));
        Assert.NotNull(missingContainer);

        // 2. Verify pakkeys_received.json via public PreviewImport API (zero parse errors, 376 distinct GUIDs)
        var userProfile = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        var pakkeysPath = Path.Combine(userProfile, "Downloads", "pakkeys_received.json");
        int pakkeysParsedCount = 0;
        int pakkeysUniqueGuids = 0;
        int pakkeysErrors = 0;
        bool pakkeysHasTargetGuid = false;
        if (File.Exists(pakkeysPath))
        {
            var preview = KeyDiscoveryService.PreviewImport(null, null, pakkeysPath);
            pakkeysParsedCount = preview.ParsedCount;
            pakkeysUniqueGuids = preview.UniqueGuidsCount;
            pakkeysErrors = preview.Errors.Count;
            pakkeysHasTargetGuid = preview.Items.Any(i =>
                i.Guid.Equals(missingGuidNoDash, StringComparison.OrdinalIgnoreCase) ||
                i.Guid.Equals(swappedGuidNoDash, StringComparison.OrdinalIgnoreCase));
            Assert.Equal(0, pakkeysErrors);
            Assert.Equal(393, pakkeysParsedCount);
            Assert.Equal(376, pakkeysUniqueGuids);
        }

        // 3. Build deduplicated authorized 32-byte key pool (by SHA-256 fingerprint; never log raw keys)
        var uniqueKeys = new Dictionary<string, (byte[] Bytes, string SourceName, KeyOriginKind Origin)>(StringComparer.OrdinalIgnoreCase);
        var sourceInventory = new List<object>();

        void AddSourceKeys(string sourcePath, string category, KeyOriginKind origin, IEnumerable<(byte[] Bytes, string? GuidHint)> items)
        {
            int raw = 0;
            int addedUnique = 0;
            bool guidHit = false;
            foreach (var (bytes, guidHint) in items)
            {
                raw++;
                if (guidHint != null &&
                    (guidHint.Contains(missingGuidNoDash, StringComparison.OrdinalIgnoreCase) ||
                     guidHint.Contains(swappedGuidNoDash, StringComparison.OrdinalIgnoreCase)))
                {
                    guidHit = true;
                }
                var fp = FingerprintBytes(bytes);
                if (uniqueKeys.TryAdd(fp, (bytes, sourcePath, origin)))
                    addedUnique++;
            }
            sourceInventory.Add(new
            {
                source = sourcePath,
                category,
                exists = true,
                rawCandidates = raw,
                uniqueNewKeysContributed = addedUnique,
                targetGuidMentioned = guidHit,
            });
        }

        // 3a. Record DEDUCER built-in KeyDiscoveryService candidates (tested by ContainerScanner)
        sourceInventory.Add(new
        {
            source = "Deducer KeyDiscoveryService (6 built-in providers)",
            category = "BuiltInProviders",
            exists = true,
            rawCandidates = disc.Candidates.Count,
            uniqueNewKeysContributed = disc.Candidates.Select(c => c.KeyFingerprint).Distinct(StringComparer.OrdinalIgnoreCase).Count(),
            targetGuidMentioned = disc.Candidates.Any(c =>
                c.GuidHex.Equals(missingGuidNoDash, StringComparison.OrdinalIgnoreCase) ||
                c.GuidHex.Equals(swappedGuidNoDash, StringComparison.OrdinalIgnoreCase)),
        });

        // 3b. pakkeys_received.json (393 entries)
        if (File.Exists(pakkeysPath))
        {
            var list = new List<(byte[], string?)>();
            var node = JsonNode.Parse(File.ReadAllText(pakkeysPath, Encoding.UTF8)) as JsonObject;
            if (node?["keys"] is JsonArray arr)
            {
                foreach (var item in arr.OfType<JsonObject>())
                {
                    var guidStr = item["guid"]?.GetValue<string>();
                    var keyStr = item["key"]?.GetValue<string>();
                    if (TryDecode32Bytes(keyStr, out var bytes))
                        list.Add((bytes, guidStr));
                }
            }
            AddSourceKeys(pakkeysPath, "UserProvidedKeyBundle", KeyOriginKind.MANUALLY_PROVIDED, list);
        }

        // 3c. MusicDiffExtractor/config/settings.json
        var musicSettingsPath = Path.Combine(userProfile, "Desktop", "MusicDiffExtractor", "config", "settings.json");
        if (File.Exists(musicSettingsPath))
        {
            var list = new List<(byte[], string?)>();
            var node = JsonNode.Parse(File.ReadAllText(musicSettingsPath, Encoding.UTF8)) as JsonObject;
            if (node?["aes_keys"] is JsonObject aesObj)
            {
                foreach (var kv in aesObj)
                {
                    if (kv.Value is JsonValue v && v.TryGetValue<string>(out var raw) && TryDecode32Bytes(raw, out var bytes))
                        list.Add((bytes, null));
                }
            }
            AddSourceKeys(musicSettingsPath, "LocalToolConfig", KeyOriginKind.CONFIG_IMPORTED, list);
        }

        // 3d. SP PS/evidence/config_log_latest.txt
        var spPsLog = Path.Combine(userProfile, "Desktop", "SP PS", "evidence", "config_log_latest.txt");
        if (File.Exists(spPsLog))
        {
            var list = new List<(byte[], string?)>();
            var txt = File.ReadAllText(spPsLog, Encoding.UTF8);
            foreach (Match m in Hex64Regex().Matches(txt))
            {
                if (TryDecode32Bytes(m.Groups[1].Value, out var bytes))
                    list.Add((bytes, null));
            }
            AddSourceKeys(spPsLog, "LocalEvidenceLog", KeyOriginKind.CONFIG_IMPORTED, list);
        }

        // 3e. Tethys-main local user dumps (community_archive_keys.json & my_client_keys.json)
        foreach (var tethysName in new[] { "community_archive_keys.json", "my_client_keys.json" })
        {
            var tp = Path.Combine(userProfile, "Downloads", "Tethys-main", "tethys", "dump", tethysName);
            if (!File.Exists(tp)) continue;
            var list = new List<(byte[], string?)>();
            var node = JsonNode.Parse(File.ReadAllText(tp, Encoding.UTF8)) as JsonObject;
            if (node?["mainKey"]?.GetValue<string>() is { } mk && TryDecode32Bytes(mk, out var mBytes))
                list.Add((mBytes, KeyGuidHelper.ZeroGuidHex));
            if (node?["dynamicKeys"] is JsonArray dArr)
            {
                foreach (var item in dArr.OfType<JsonObject>())
                {
                    var g = item["guid"]?.GetValue<string>();
                    var kStr = item["key"]?.GetValue<string>();
                    if (TryDecode32Bytes(kStr, out var dBytes))
                        list.Add((dBytes, g));
                }
            }
            AddSourceKeys(tp, "LocalArchiveKeyDump", KeyOriginKind.CONFIG_IMPORTED, list);
        }

        // 4. Direct cryptographic TestAesKey against BOTH pakchunk51-Extra-WindowsClient_4_P.pak and .utoc
        var targetDir = Path.Combine(settings.GameDir, "SilverPalace", "Saved", "PersistentDownloadDir", "Paks", "Normal-1.0.63.5-001");
        var pakPath = Path.Combine(targetDir, "pakchunk51-Extra-WindowsClient_4_P.pak");
        var utocPath = Path.Combine(targetDir, "pakchunk51-Extra-WindowsClient_4_P.utoc");
        Assert.True(File.Exists(pakPath));
        Assert.True(File.Exists(utocPath));

        int pakPasses = 0;
        int utocPasses = 0;
        (byte[] Bytes, string SourceName, KeyOriginKind Origin)? matchedCandidate = null;
        int mountedFileCount = 0;
        bool mountSucceeded = false;

        using var pakReader = new PakFileReader(pakPath, new VersionContainer(EGame.GAME_UE5_4));
        using var ioReader = new IoStoreReader(utocPath, EIoStoreTocReadOptions.ReadDirectoryIndex, new VersionContainer(EGame.GAME_UE5_4));

        Assert.True(pakReader.IsEncrypted);
        Assert.True(ioReader.IsEncrypted);
        Assert.Equal(missingGuidNoDash, KeyGuidHelper.FromFGuid(pakReader.EncryptionKeyGuid));
        Assert.Equal(missingGuidNoDash, KeyGuidHelper.FromFGuid(ioReader.EncryptionKeyGuid));

        foreach (var (_, cand) in uniqueKeys)
        {
            var faes = new FAesKey(cand.Bytes);
            var pakOk = pakReader.TestAesKey(faes);
            var utocOk = ioReader.TestAesKey(faes);
            if (pakOk) pakPasses++;
            if (utocOk) utocPasses++;
            if (pakOk && utocOk && matchedCandidate == null)
                matchedCandidate = cand;
        }

        if (matchedCandidate is { } hit)
        {
            var faes = new FAesKey(hit.Bytes);
            ioReader.AesKey = faes;
            ioReader.Mount(StringComparer.OrdinalIgnoreCase);
            mountedFileCount = ioReader.Files.Count;
            mountSucceeded = mountedFileCount > 0;
            if (ArchiveKey.TryParse("0x" + Convert.ToHexString(hit.Bytes), out var ak) && ak != null)
            {
                if (File.Exists(store.StorePath))
                    File.Copy(store.StorePath, store.StorePath + ".bak", overwrite: true);
                store.AddOrUpdate(missingGuidNoDash, ak, hit.SourceName, hit.Origin);
                scan = ContainerScanner.Scan(settings.GameDir, KeyDiscoveryService.DiscoverAll(RepoRoot, settings, store));
                missingContainer = scan.Containers.First(c =>
                    c.ContainerName.Equals("pakchunk51-Extra-WindowsClient_4_P", StringComparison.OrdinalIgnoreCase));
            }
        }
        else
        {
            Assert.Equal(KeyStatus.KEY_MISSING, missingContainer.KeyStatus);
        }

        var validatedGuids = scan.KeyMappings.Count(m => m.Status == KeyStatus.KEY_VALIDATED);
        var missingGuids = scan.MissingGuids?.Count ?? 0;

        var auditReport = new
        {
            checkedAtUtc = DateTimeOffset.UtcNow,
            gameBuild = "1.0.63.6",
            missingGuid = missingGuidDashed,
            containerName = missingContainer.ContainerName,
            packageFolder = missingContainer.PackageFolder,
            fileSizeBytes = missingContainer.FileSizeBytes,
            companionFiles = missingContainer.CompanionFiles,
            binaryHeaderVerification = new
            {
                pakEncryptedIndex = pakReader.IsEncrypted,
                pakEncryptionGuid = KeyGuidHelper.FromFGuid(pakReader.EncryptionKeyGuid),
                utocEncrypted = ioReader.IsEncrypted,
                utocEncryptionGuid = KeyGuidHelper.FromFGuid(ioReader.EncryptionKeyGuid),
                utocContainerId = $"0x{ioReader.TocResource.Header.ContainerId.Id:X16}",
                utocChunkCount = ioReader.TocResource.ChunkIds.Length,
            },
            previousAuditAnalysis = new
            {
                priorReportedCandidates = 380,
                breakdown = "376 DPAPI keystore + 1 settings/key_from (ZeroGUID) + 3 executable PE static candidates",
                pakkeysBundleEntries = pakkeysParsedCount,
                pakkeysUniqueGuids,
                pakkeysParseErrors = pakkeysErrors,
                pakkeysHasTargetGuid,
            },
            providerReports = disc.Providers.Select(p => new
            {
                p.ProviderId,
                status = p.Status.ToString(),
                p.CandidatesDiscovered,
                p.IssuesCount,
                p.Message,
            }),
            deduplicatedSources = sourceInventory,
            cryptographicValidation = new
            {
                unique32ByteKeysTestedDirectly = uniqueKeys.Count,
                builtInScannerCandidatesEvaluated = disc.Candidates.Count,
                pakPasses,
                utocPasses,
                mountSucceeded,
                mountedFileCount,
            },
            keyStatus = missingContainer.KeyStatus.ToString(),
            indexStatus = missingContainer.IndexStatus.ToString(),
            payloadStatus = missingContainer.PayloadStatus.ToString(),
            packageCount = missingContainer.PackageCount,
            evidence = missingContainer.Evidence,
            totalContainers = scan.Summary.TotalContainers,
            readableContainers = scan.Summary.ReadableContainers,
            validatedGuids,
            missingGuids,
        };

        var outPath = Path.Combine(RepoRoot, "output", "reports", "aes_final_key_audit.json");
        Directory.CreateDirectory(Path.GetDirectoryName(outPath)!);
        File.WriteAllText(outPath, JsonSerializer.Serialize(auditReport, new JsonSerializerOptions { WriteIndented = true }));

        Assert.True(scan.Summary.ReadableContainers >= 414);
        Assert.True(validatedGuids >= 376);
    }

    private static string FingerprintBytes(byte[] bytes) =>
        Convert.ToHexStringLower(SHA256.HashData(bytes))[..16];

    private static bool TryDecode32Bytes(string? text, out byte[] bytes)
    {
        bytes = [];
        if (string.IsNullOrWhiteSpace(text)) return false;
        var trimmed = text.Trim();
        var hex = trimmed.StartsWith("0x", StringComparison.OrdinalIgnoreCase) ? trimmed[2..] : trimmed;
        if (hex.Length == 64 && hex.All(Uri.IsHexDigit))
        {
            bytes = Convert.FromHexString(hex);
            return true;
        }
        if (trimmed.Length is >= 43 and <= 48 && !trimmed.Contains(' '))
        {
            Span<byte> buf = stackalloc byte[36];
            if (Convert.TryFromBase64String(trimmed, buf, out var written) && written == 32)
            {
                bytes = buf[..32].ToArray();
                return true;
            }
        }
        return false;
    }
}

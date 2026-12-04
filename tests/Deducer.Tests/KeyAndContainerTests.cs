using System.Text;
using Deducer.Core.Archives;
using Deducer.Core.Config;
using Deducer.Core.Diagnostics;
using Deducer.Core.Security;

namespace Deducer.Tests;

public sealed class KeyAndContainerTests : IDisposable
{
    private const string Mount = "../../../SilverPalace/Content/";
    private readonly Sandbox _box = new();
    public void Dispose() => _box.Dispose();

    [Fact]
    public void SecureKeyStore_protects_and_redacts_secrets()
    {
        var secretHex = new string('e', 64);
        var key = ArchiveKey.Parse(secretHex);
        var guid = "11223344-55667788-99AABBCC-DDEEFF00";

        IKeyProtector protector = OperatingSystem.IsWindows() ? new DpapiKeyProtector() : new PassThroughKeyProtector();
        var storePath = Path.Combine(_box.Root, "keystore.dpapi");
        var store = new SecureKeyStore(storePath, protector);
        store.AddOrUpdate(guid, key, "UnitTest");

        // Plaintext secret must never be written to the keystore file on disk when DPAPI is active.
        if (OperatingSystem.IsWindows())
            Assert.DoesNotContain(secretHex, File.ReadAllText(storePath), StringComparison.OrdinalIgnoreCase);

        var loaded = store.Load();
        var item = Assert.Single(loaded);
        Assert.Equal("112233445566778899AABBCCDDEEFF00", item.GuidHex);
        Assert.Equal("0x" + secretHex, item.Key.Reveal());
        Assert.DoesNotContain(secretHex, item.ToString(), StringComparison.OrdinalIgnoreCase);

        // Redactor hides both explicit keys and arbitrary 64-hex sequences.
        var redacted = SecretRedactor.Redact($"Failed with key 0x{secretHex} and {new string('f', 64)}", [key]);
        Assert.DoesNotContain(secretHex, redacted, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain(new string('f', 64), redacted, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("[REDACTED_KEY]", redacted);

        Assert.True(store.Remove(guid));
        Assert.Empty(store.Load());
    }

    [Fact]
    public void ContainerScanner_identifies_missing_key_invalid_key_and_missing_disk_files()
    {
        FakePak.Write(Path.Combine(_box.Paks, "open.pak"), Mount, ("Cfg/a.ini", Encoding.UTF8.GetBytes("ok=1")));
        var lockedPakPath = Path.Combine(_box.Game, "SilverPalace", "Saved", "PersistentDownloadDir", "Paks", "Extra-1.0.0-001", "locked_pack.pak");
        FakePak.WriteLocked(lockedPakPath);

        // TSV names both the locked container on disk and a missing container not on disk.
        var tsv = Path.Combine(_box.Root, "names.tsv");
        File.WriteAllText(tsv,
            "locked_pack\t/Game/ArtRes/CharRes/Boss/AshleyBoss/SK_Boss\r\n" +
            "missing_pack\t/Game/ArtRes/CharRes/Hero/Munin/SK_Munin\r\n");
        var (index, _) = KnownAssetImporter.ImportFile(tsv, "1.0.0", "1.0.0");

        // Case 1: No key provided for the locked container's GUID (070707... from FakePak.WriteLocked)
        var scanNoKey = ContainerScanner.Scan(_box.Game, [], [], index, "1.0.0");
        var openRec = scanNoKey.Containers.Single(c => c.ContainerName == "open");
        Assert.Equal(KeyStatus.NOT_REQUIRED, openRec.KeyStatus);
        Assert.Equal(ContainerIndexStatus.READABLE, openRec.IndexStatus);
        Assert.Equal(ContainerPayloadStatus.READABLE, openRec.PayloadStatus);

        var lockedRec = scanNoKey.Containers.Single(c => c.ContainerName == "locked_pack");
        Assert.True(lockedRec.IsEncrypted);
        Assert.Equal(KeyStatus.KEY_MISSING, lockedRec.KeyStatus);
        Assert.Equal(ContainerIndexStatus.LOCKED, lockedRec.IndexStatus);
        Assert.Equal(ContainerPayloadStatus.LOCKED, lockedRec.PayloadStatus);
        Assert.Null(lockedRec.PackageCount); // Never guessed for encrypted .pak
        Assert.Equal(1, lockedRec.KnownPathCount);

        var missingRec = scanNoKey.Containers.Single(c => c.ContainerName == "missing_pack");
        Assert.Equal(ContainerIndexStatus.FILE_MISSING, missingRec.IndexStatus);
        Assert.Equal(ContainerPayloadStatus.FILE_MISSING, missingRec.PayloadStatus);

        // Case 2: Candidate key for GUID 070707... fails validation -> KEY_INVALID, never crashes, never leaks secret
        var wrongHex = new string('a', 64);
        var store = new SecureKeyStore(Path.Combine(_box.Root, "ks.dat"), new PassThroughKeyProtector());
        store.AddOrUpdate(new string('0', 0) + "07070707070707070707070707070707", ArchiveKey.Parse(wrongHex), "TestKey");
        var candidates = store.Load();

        var scanWrongKey = ContainerScanner.Scan(_box.Game, candidates, [], index, "1.0.0");
        var invalidRec = scanWrongKey.Containers.Single(c => c.ContainerName == "locked_pack");
        Assert.True(invalidRec.KeyStatus is KeyStatus.KEY_INVALID or KeyStatus.KEY_VALIDATION_UNKNOWN);
        Assert.Equal(ContainerPayloadStatus.LOCKED, invalidRec.PayloadStatus);
        Assert.Empty(scanWrongKey.ValidatedKeys);

        // Diagnostic report must never contain the secret key
        var (_, mdPath) = DiagnosticReportWriter.WriteRedacted(_box.Root, _box.Game, "1.0.0", scanWrongKey, index, [$"Used test key 0x{wrongHex}"]);
        var mdText = File.ReadAllText(mdPath);
        Assert.DoesNotContain(wrongHex, mdText, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void Valid_per_guid_key_validates_unlocks_and_mounts_encrypted_v7_pak()
    {
        var guid = new CUE4Parse.UE4.Objects.Core.Misc.FGuid(0x11223344u, 0x55667788u, 0x99AABBCu, 0xDDEEFF00u);
        var guidBytes = new byte[16];
        BitConverter.GetBytes(guid.A).CopyTo(guidBytes, 0);
        BitConverter.GetBytes(guid.B).CopyTo(guidBytes, 4);
        BitConverter.GetBytes(guid.C).CopyTo(guidBytes, 8);
        BitConverter.GetBytes(guid.D).CopyTo(guidBytes, 12);
        var keyHex = "0123456789ABCDEF0123456789ABCDEF0123456789ABCDEF0123456789ABCDEF";
        var keyBytes = Convert.FromHexString(keyHex);

        var encPak = Path.Combine(_box.Paks, "custom_guid.pak");
        FakePak.WriteEncryptedV7(encPak, Mount, guidBytes, keyBytes, ("Cfg/secret.ini", Encoding.UTF8.GetBytes("unlocked=true")));

        var store = new SecureKeyStore(Path.Combine(_box.Root, "ks_valid.dat"), new PassThroughKeyProtector());
        var importRes = KeyDiscoveryService.ImportToStore(store, KeyGuidHelper.FromFGuid(guid), keyHex, null);
        Assert.Equal(1, importRes.ImportedCount);

        var candidates = store.Load();
        var scan = ContainerScanner.Scan(_box.Game, candidates, [], null, "1.0.63.6");
        var rec = Assert.Single(scan.Containers);
        Assert.Equal(KeyStatus.KEY_VALIDATED, rec.KeyStatus);
        Assert.Equal(ContainerIndexStatus.READABLE, rec.IndexStatus);
        Assert.Equal(ContainerPayloadStatus.READABLE, rec.PayloadStatus);
        Assert.Single(scan.ValidatedKeys);

        using var lib = GameLibrary.Open(_box.Game, scan.ValidatedKeys);
        Assert.Equal("unlocked=true", Encoding.UTF8.GetString(lib.Read("SilverPalace/Content/Cfg/secret.ini")));
    }

    [Fact]
    public void KeyGuidHelper_and_KeyDiscoveryService_support_fmodel_tethys_json_schemas()
    {
        Assert.Equal("FD7094BE28624B16B149E289D218C026", KeyGuidHelper.Normalize("0xFD7094BE28624B16B149E289D218C026"));
        Assert.Equal("002D27394B83661064DD6D847EA89D01", KeyGuidHelper.Normalize("0x002D2739-4B836610-64DD6D84-7EA89D01"));
        Assert.False(KeyGuidHelper.TryNormalize("0x1234", out _));

        var mainHex = new string('1', 64);
        var dynKeyHex = "0123456789ABCDEF0123456789ABCDEF0123456789ABCDEF0123456789ABCDEF";
        var dynGuid = new CUE4Parse.UE4.Objects.Core.Misc.FGuid(0xA1B2C3D4u, 0x11223344u, 0x55667788u, 0x99AABBCCu);
        var guidBytes = new byte[16];
        BitConverter.GetBytes(dynGuid.A).CopyTo(guidBytes, 0);
        BitConverter.GetBytes(dynGuid.B).CopyTo(guidBytes, 4);
        BitConverter.GetBytes(dynGuid.C).CopyTo(guidBytes, 8);
        BitConverter.GetBytes(dynGuid.D).CopyTo(guidBytes, 12);

        FakePak.WriteEncryptedV7(
            Path.Combine(_box.Paks, "fmodel_schema.pak"),
            Mount,
            guidBytes,
            Convert.FromHexString(dynKeyHex),
            ("Cfg/fmodel.ini", Encoding.UTF8.GetBytes("schema=ok")));

        var cfgDir = Path.Combine(_box.Root, "config");
        Directory.CreateDirectory(cfgDir);
        File.WriteAllText(
            Path.Combine(cfgDir, "keys.json"),
            $$"""
            {
              "mainKey": "0x{{mainHex}}",
              "dynamicKeys": [
                {
                  "guid": "0x{{KeyGuidHelper.FromFGuid(dynGuid)}}",
                  "key": "0x{{dynKeyHex}}",
                  "name": "fmodel_schema.pak"
                }
              ]
            }
            """);

        var settings = DeducerSettings.LoadOptional(_box.Root, _ => null);
        var store = new SecureKeyStore(Path.Combine(_box.Root, "ks_fmodel.dat"), new PassThroughKeyProtector());
        var (candidates, issues) = KeyDiscoveryService.Discover(_box.Root, settings, store, _ => null);

        Assert.Empty(issues);
        Assert.Contains(candidates, c => c.GuidHex == KeyGuidHelper.ZeroGuidHex && c.Key.Reveal() == "0x" + mainHex);
        Assert.Contains(candidates, c => c.GuidHex == KeyGuidHelper.FromFGuid(dynGuid) && c.Key.Reveal() == "0x" + dynKeyHex);

        var scan = ContainerScanner.Scan(_box.Game, candidates, issues, null, "1.0.63.6");
        var rec = Assert.Single(scan.Containers);
        Assert.Equal(KeyStatus.KEY_VALIDATED, rec.KeyStatus);
        using var lib = GameLibrary.Open(_box.Game, scan.ValidatedKeys);
        Assert.Equal("schema=ok", Encoding.UTF8.GetString(lib.Read("SilverPalace/Content/Cfg/fmodel.ini")));
    }

    [Fact]
    public void KeyImport_supports_snake_case_and_array_schemas_and_rejects_malformed_entries_safely()
    {
        var store = new SecureKeyStore(Path.Combine(_box.Root, "ks_variants.dat"), new PassThroughKeyProtector());
        var keyA = "0x" + new string('2', 64);
        var keyB = new string('3', 64);

        var snakeRes = KeyDiscoveryService.ImportToStore(
            store,
            null,
            $$"""
            {
              "main_key": "",
              "dynamic_keys": [
                { "guid": "11112222-33334444-55556666-77778888", "key": "{{keyA}}" }
              ]
            }
            """,
            null);
        Assert.Equal(1, snakeRes.ImportedCount);
        Assert.Empty(snakeRes.Errors);
        Assert.Equal(["11112222333344445555666677778888"], snakeRes.ImportedGuids);

        var arrayRes = KeyDiscoveryService.ImportToStore(
            store,
            null,
            $$"""
            [
              { "guid": "0x9999AAAABBBBCCCCDDDDEEEEFFFF0000", "key": "{{keyB}}" }
            ]
            """,
            null);
        Assert.Equal(1, arrayRes.ImportedCount);
        Assert.Empty(arrayRes.Errors);

        var badKey = new string('9', 10);
        var badRes = KeyDiscoveryService.ImportToStore(
            store,
            null,
            $$"""
            {
              "dynamicKeys": [
                { "key": "{{keyA}}" },
                { "guid": "00112233445566778899AABBCCDDEEFF", "key": "{{badKey}}" }
              ]
            }
            """,
            null);
        Assert.Equal(0, badRes.ImportedCount);
        Assert.Equal(2, badRes.Errors.Count);
        Assert.All(badRes.Errors, err => Assert.DoesNotContain(badKey, err, StringComparison.OrdinalIgnoreCase));
        Assert.DoesNotContain(store.Load(), c => c.GuidHex == KeyGuidHelper.ZeroGuidHex);
    }

    [Fact]
    public void KeyDiscovery_merges_provenance_detects_conflicts_and_previews_batch_imports()
    {
        var guidA = new CUE4Parse.UE4.Objects.Core.Misc.FGuid(0x11112222u, 0x33334444u, 0x55556666u, 0x77778888u);
        var guidB = new CUE4Parse.UE4.Objects.Core.Misc.FGuid(0xAAAABBBBu, 0xCCCCDDDDu, 0xEEEEFFFFu, 0x00001111u);
        byte[] BytesOf(CUE4Parse.UE4.Objects.Core.Misc.FGuid g)
        {
            var b = new byte[16];
            BitConverter.GetBytes(g.A).CopyTo(b, 0);
            BitConverter.GetBytes(g.B).CopyTo(b, 4);
            BitConverter.GetBytes(g.C).CopyTo(b, 8);
            BitConverter.GetBytes(g.D).CopyTo(b, 12);
            return b;
        }
        var validKeyA = "1234567890ABCDEF1234567890ABCDEF1234567890ABCDEF1234567890ABCDEF";
        var wrongKeyA = new string('9', 64);
        var validKeyB = "FEDCBA0987654321FEDCBA0987654321FEDCBA0987654321FEDCBA0987654321";

        FakePak.WriteEncryptedV7(Path.Combine(_box.Paks, "packA.pak"), Mount, BytesOf(guidA), Convert.FromHexString(validKeyA), ("a.txt", Encoding.UTF8.GetBytes("okA")));
        FakePak.WriteEncryptedV7(Path.Combine(_box.Paks, "packB.pak"), Mount, BytesOf(guidB), Convert.FromHexString(validKeyB), ("b.txt", Encoding.UTF8.GetBytes("okB")));

        var cfgDir = Path.Combine(_box.Root, "config");
        Directory.CreateDirectory(Path.Combine(cfgDir, "keys"));

        // key_from contains validKeyA plus unrelated game_keys metadata (like MusicDiffExtractor)
        var keyFromPath = Path.Combine(_box.Root, "external_settings.json");
        File.WriteAllText(keyFromPath, $$"""
        {
          "game_keys": { "local:SilverPalace": "SilverPalace" },
          "aes_keys_by_guid": { "{{KeyGuidHelper.FromFGuid(guidA)}}": "0x{{wrongKeyA}}" }
        }
        """);
        _box.Configure(keyFrom: keyFromPath);

        // config/keys/bundle.txt supplies validKeyA (creating a conflict with key_from's wrongKeyA!) and a duplicate
        File.WriteAllText(Path.Combine(cfgDir, "keys", "bundle.csv"),
            $"guid,key\n{KeyGuidHelper.FromFGuid(guidA)},0x{validKeyA}\n{KeyGuidHelper.FromFGuid(guidA)},0x{validKeyA}\n");

        var settings = DeducerSettings.LoadOptional(_box.Root, _ => null);
        var store = new SecureKeyStore(Path.Combine(_box.Root, "ks_conflict.dat"), new PassThroughKeyProtector());
        var discovery = KeyDiscoveryService.DiscoverAll(_box.Root, settings, store, _ => null);

        Assert.Contains(discovery.Issues, i => i.Message.Contains("Conflicting candidate keys", StringComparison.OrdinalIgnoreCase));
        var scan = ContainerScanner.Scan(_box.Game, discovery, null, "1.0.63.6");
        Assert.Equal("NOT_COMPLETE", scan.KeyCoverage!.CompletionGate);
        Assert.Equal(2, scan.KeyCoverage.ExpectedGuidCount);
        Assert.Equal(1, scan.KeyCoverage.ValidatedGuidCount);
        Assert.Equal(1, scan.KeyCoverage.MissingKeyGuidCount);
        Assert.Equal(50.0, scan.KeyCoverage.CoveragePercent);

        // Preview batch import containing guidB + duplicate guidA before saving
        var expectedMap = scan.KeyMappings.ToDictionary(m => m.Guid, m => m.ContainerNames, StringComparer.OrdinalIgnoreCase);
        var validSet = scan.KeyMappings.Where(m => m.Status == KeyStatus.KEY_VALIDATED).Select(m => m.Guid).ToHashSet(StringComparer.OrdinalIgnoreCase);
        var preview = KeyDiscoveryService.PreviewImport(
            null,
            $"{KeyGuidHelper.FromFGuid(guidA)} 0x{validKeyA}\n{KeyGuidHelper.FromFGuid(guidB)} 0x{validKeyB}\n{KeyGuidHelper.FromFGuid(guidB)} 0x{validKeyB}\n",
            null,
            expectedMap,
            validSet);
        Assert.True(preview.CanImport);
        Assert.Equal(2, preview.UniqueGuidsCount);
        Assert.Equal(1, preview.DuplicateInputCount);
        Assert.Equal(1, preview.MatchingMissingGuidsCount);
        Assert.Equal(2, preview.ProjectedValidatedGuidsCount);
        Assert.Equal(100.0, preview.ProjectedCoveragePercent);
    }

    [Fact]
    public async Task ConfiguredHttpKeyProvider_handles_pagination_retries_oauth_and_unavailable_safely()
    {
        var guid = new CUE4Parse.UE4.Objects.Core.Misc.FGuid(0x22223333u, 0x44445555u, 0x66667777u, 0x88889999u);
        var keyHex = "ABCDEF0123456789ABCDEF0123456789ABCDEF0123456789ABCDEF0123456789";
        var calls = 0;

        var handler = new StubHttpHandler(req =>
        {
            calls++;
            if (req.RequestUri!.AbsolutePath.EndsWith("/token"))
            {
                return new HttpResponseMessage(System.Net.HttpStatusCode.OK)
                {
                    Content = new StringContent("""{"access_token":"tok-test-123"}"""),
                };
            }
            if (calls == 2)
                return new HttpResponseMessage(System.Net.HttpStatusCode.ServiceUnavailable);
            if (!req.RequestUri.Query.Contains("cursor=p2"))
            {
                return new HttpResponseMessage(System.Net.HttpStatusCode.OK)
                {
                    Content = new StringContent($$"""{"nextCursor":"p2","dynamicKeys":[]}"""),
                };
            }
            return new HttpResponseMessage(System.Net.HttpStatusCode.OK)
            {
                Content = new StringContent($$"""{"dynamicKeys":[{"guid":"{{KeyGuidHelper.FromFGuid(guid)}}","key":"0x{{keyHex}}"}]}"""),
            };
        });

        var cfgDir = Path.Combine(_box.Root, "config");
        Directory.CreateDirectory(cfgDir);
        File.WriteAllText(Path.Combine(cfgDir, "providers.json"), """
        [
          {
            "id": "test-auth-api",
            "name": "Authorized Test Key API",
            "endpoint": "https://keys.example.invalid/v1/keys",
            "enabled": true,
            "authType": "oauth2_client_credentials",
            "tokenEndpoint": "https://keys.example.invalid/oauth/token",
            "clientId": "deducer-client",
            "clientSecretEnvVar": "TEST_CLIENT_SECRET",
            "maxRetries": 2
          }
        ]
        """);

        var settings = DeducerSettings.LoadOptional(_box.Root, _ => null);
        var store = new SecureKeyStore(Path.Combine(_box.Root, "ks_http.dat"), new PassThroughKeyProtector());
        var report = await KeyDiscoveryService.DiscoverAllAsync(
            _box.Root,
            settings,
            store,
            name => name == "TEST_CLIENT_SECRET" ? "super-secret" : null,
            httpHandler: handler);

        Assert.Contains(report.Candidates, c => c.GuidHex == KeyGuidHelper.FromFGuid(guid) && c.Key.Reveal() == "0x" + keyHex && c.PersistToStoreIfValidated);
        Assert.Contains(report.Providers, p => p.ProviderId == "http:test-auth-api" && p.Status == KeyProviderRunStatus.AVAILABLE);

        // When secret is absent, provider reports UNAVAILABLE without crashing
        var failedReport = await KeyDiscoveryService.DiscoverAllAsync(_box.Root, settings, store, _ => null, httpHandler: handler);
        Assert.Contains(failedReport.Providers, p => p.ProviderId == "http:test-auth-api" && p.Status == KeyProviderRunStatus.UNAVAILABLE);
        Assert.Contains(failedReport.Issues, i => i.Status == KeyStatus.KEY_SOURCE_UNAVAILABLE);
    }

    [Fact]
    public void ContainerScanner_reconciles_physical_files_duplicates_orphan_ucas_and_corrupt_paks()
    {
        FakePak.Write(Path.Combine(_box.Paks, "open.pak"), Mount, ("Cfg/a.ini", Encoding.UTF8.GetBytes("ok=1")));
        // Duplicate copy of same container name in BaseResource vs PersistentDownloadDir
        FakePak.Write(Path.Combine(_box.Game, "SilverPalace", "Saved", "Paks", "BaseResource", "dup_pack_1_P.pak"), Mount, ("Cfg/b.ini", Encoding.UTF8.GetBytes("dup=1")));
        FakePak.Write(Path.Combine(_box.Game, "SilverPalace", "Saved", "PersistentDownloadDir", "Paks", "BaseSpecial-1.0.63.6-001", "dup_pack_1_P.pak"), Mount, ("Cfg/b.ini", Encoding.UTF8.GetBytes("dup=1")));

        // Orphaned .ucas without .utoc
        File.WriteAllBytes(Path.Combine(_box.Paks, "orphan_chunk.ucas"), [1, 2, 3, 4]);
        // Corrupt .pak alongside healthy .pak
        File.WriteAllBytes(Path.Combine(_box.Paks, "damaged.pak"), Encoding.UTF8.GetBytes("not-a-pak"));

        var scan = ContainerScanner.Scan(_box.Game, [], [], null, "1.0.63.6");
        Assert.Equal(5, scan.Summary.PhysicalArchiveFiles);
        Assert.Equal(4, scan.Summary.PhysicalPakFiles);
        Assert.Equal(1, scan.Summary.PhysicalUcasFiles);
        Assert.Equal(1, scan.Summary.DuplicateContainers);
        Assert.Equal(4, scan.Summary.UniqueContainerNames);
        Assert.Equal(5, scan.Summary.TotalContainers);
        Assert.Contains(scan.Containers, c => c.ContainerName == "dup_pack_1_P" && c.IsDuplicateArchive);
        Assert.Contains(scan.Containers, c => c.ContainerName == "orphan_chunk" && c.IndexStatus == ContainerIndexStatus.FILE_MISSING);
        Assert.Contains(scan.Containers, c => c.ContainerName == "damaged" && c.IndexStatus == ContainerIndexStatus.UNSUPPORTED_FORMAT);
        Assert.Contains(scan.Containers, c => c.ContainerName == "open" && c.PayloadStatus == ContainerPayloadStatus.READABLE);
    }

    [Fact]
    public async Task KeyDiscovery_strictly_separates_manual_config_and_automatic_origins_and_traces_missing_guids()
    {
        static byte[] GuidBytes(CUE4Parse.UE4.Objects.Core.Misc.FGuid g)
        {
            var b = new byte[16];
            BitConverter.GetBytes(g.A).CopyTo(b, 0);
            BitConverter.GetBytes(g.B).CopyTo(b, 4);
            BitConverter.GetBytes(g.C).CopyTo(b, 8);
            BitConverter.GetBytes(g.D).CopyTo(b, 12);
            return b;
        }

        var guidCfg = new CUE4Parse.UE4.Objects.Core.Misc.FGuid(0x10101010u, 0x20202020u, 0x30303030u, 0x40404040u);
        var guidManual = new CUE4Parse.UE4.Objects.Core.Misc.FGuid(0x50505050u, 0x60606060u, 0x70707070u, 0x80808080u);
        var guidMissing = new CUE4Parse.UE4.Objects.Core.Misc.FGuid(0x90909090u, 0xA0A0A0A0u, 0xB0B0B0B0u, 0xC0C0C0C0u);

        var keyCfg = "111122223333444455556666777788889999AAAABBBBCCCCDDDDEEEEFFFF0000";
        var keyManual = "FFEEDDCCBBAA99887766554433221100FFEEDDCCBBAA99887766554433221100";
        var keyMissing = "0F1E2D3C4B5A69788796A5B4C3D2E1F00F1E2D3C4B5A69788796A5B4C3D2E1F0";

        FakePak.WriteEncryptedV7(Path.Combine(_box.Paks, "pack_cfg.pak"), Mount, GuidBytes(guidCfg), Convert.FromHexString(keyCfg), ("Cfg/c.ini", Encoding.UTF8.GetBytes("c=1")));
        FakePak.WriteEncryptedV7(Path.Combine(_box.Paks, "pack_manual.pak"), Mount, GuidBytes(guidManual), Convert.FromHexString(keyManual), ("Cfg/m.ini", Encoding.UTF8.GetBytes("m=1")));
        FakePak.WriteEncryptedV7(Path.Combine(_box.Paks, "pack_missing.pak"), Mount, GuidBytes(guidMissing), Convert.FromHexString(keyMissing), ("Cfg/x.ini", Encoding.UTF8.GetBytes("x=1")));

        var keysDir = Path.Combine(_box.Root, "config", "keys");
        Directory.CreateDirectory(keysDir);
        File.WriteAllText(Path.Combine(keysDir, "bundle.json"), $$"""{"{{KeyGuidHelper.FromFGuid(guidCfg)}}":"0x{{keyCfg}}"}""");

        var store = new SecureKeyStore(Path.Combine(_box.Root, "ks_origin.dat"), new PassThroughKeyProtector());
        KeyDiscoveryService.ImportToStore(store, KeyGuidHelper.FromFGuid(guidManual), keyManual, null);

        Directory.CreateDirectory(Path.Combine(_box.Root, "config"));
        File.WriteAllText(Path.Combine(_box.Root, "config", "settings.json"), $$"""{"game_dir":"{{_box.Game.Replace("\\", "\\\\")}}"}""");
        var settings = DeducerSettings.LoadOptional(_box.Root, _ => null);
        var discovery = await KeyDiscoveryService.DiscoverAllAsync(_box.Root, settings, store, _ => null);
        var scan = ContainerScanner.Scan(_box.Game, discovery, null, "1.0.63.6");

        Assert.NotNull(scan.KeyCoverage);
        Assert.Equal(3, scan.KeyCoverage!.ExpectedGuidCount);
        Assert.Equal(2, scan.KeyCoverage.ValidatedGuidCount);
        Assert.Equal(1, scan.KeyCoverage.MissingKeyGuidCount);
        // Critical invariant: manually imported and config-imported keys NEVER count as automatic discovery.
        Assert.Equal(0, scan.KeyCoverage.AutomaticallyDiscoveredValidatedCount);
        Assert.Equal(1, scan.KeyCoverage.ManuallyProvidedValidatedCount);
        Assert.Equal(1, scan.KeyCoverage.ConfigImportedValidatedCount);
        Assert.Equal(0, scan.KeyCoverage.ExecutableStaticValidatedCount);
        Assert.Equal(0, scan.KeyCoverage.AuthorizedProviderValidatedCount);

        var cfgMap = scan.KeyMappings.Single(m => m.Guid == KeyGuidHelper.FromFGuid(guidCfg));
        Assert.Equal(KeyOriginKind.CONFIG_IMPORTED, cfgMap.Origin);
        Assert.Equal("CONFIG_IMPORTED", cfgMap.ValidationState);

        var manualMap = scan.KeyMappings.Single(m => m.Guid == KeyGuidHelper.FromFGuid(guidManual));
        Assert.Equal(KeyOriginKind.MANUALLY_PROVIDED, manualMap.Origin);
        Assert.Equal("MANUALLY_PROVIDED", manualMap.ValidationState);

        var miss = Assert.Single(scan.MissingGuids!);
        Assert.Equal(KeyGuidHelper.FromFGuid(guidMissing), miss.Guid);
        Assert.Contains(miss.Containers, c => c.ContainerName == "pack_missing");

        var (_, mdPath) = DiagnosticReportWriter.WriteRedacted(_box.Root, _box.Game, "1.0.63.6", scan, null, []);
        var missingJsonPath = Path.Combine(Path.GetDirectoryName(mdPath)!, "missing_guids.json");
        Assert.True(File.Exists(missingJsonPath));
        var missingJson = File.ReadAllText(missingJsonPath);
        Assert.Contains("pack_missing", missingJson);
        Assert.DoesNotContain(keyCfg, missingJson, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain(keyManual, missingJson, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public async Task ExecutableStaticKeyProvider_extracts_all_candidates_validates_cryptographically_and_preserves_manual_keys()
    {
        static byte[] GuidBytes(CUE4Parse.UE4.Objects.Core.Misc.FGuid g)
        {
            var b = new byte[16];
            BitConverter.GetBytes(g.A).CopyTo(b, 0);
            BitConverter.GetBytes(g.B).CopyTo(b, 4);
            BitConverter.GetBytes(g.C).CopyTo(b, 8);
            BitConverter.GetBytes(g.D).CopyTo(b, 12);
            return b;
        }

        static byte[] EncodeMovC7Pattern(byte[] key32)
        {
            // Matches Patterns[1] ("MOV_C7_D6_D7x7"): offsets [2, 9, 16, 23, 30, 37, 44, 51]
            var buf = new byte[55];
            buf[0] = 0xC7; buf[1] = 0x45;
            Buffer.BlockCopy(key32, 0, buf, 2, 4);
            for (var d = 1; d < 8; d++)
            {
                var c7 = 6 + (d - 1) * 7;
                buf[c7] = 0xC7; buf[c7 + 1] = 0x45; buf[c7 + 2] = (byte)(d * 4);
                Buffer.BlockCopy(key32, d * 4, buf, c7 + 3, 4);
            }
            return buf;
        }

        static void WriteSyntheticPe64(string filePath, string sectionName, byte[] codeBytes)
        {
            Directory.CreateDirectory(Path.GetDirectoryName(filePath)!);
            var alignedSize = ((Math.Max(codeBytes.Length, 1) + 0x1FF) / 0x200) * 0x200;
            var image = new byte[0x200 + alignedSize];
            image[0] = (byte)'M'; image[1] = (byte)'Z';
            BitConverter.GetBytes(0x80).CopyTo(image, 0x3C);
            Encoding.ASCII.GetBytes("PE\0\0").CopyTo(image, 0x80);
            BitConverter.GetBytes((ushort)0x8664).CopyTo(image, 0x84);
            BitConverter.GetBytes((ushort)1).CopyTo(image, 0x86);
            BitConverter.GetBytes(0x67000000u).CopyTo(image, 0x88);
            BitConverter.GetBytes((ushort)0xF0).CopyTo(image, 0x94);
            BitConverter.GetBytes((ushort)0x0022).CopyTo(image, 0x96);
            BitConverter.GetBytes((ushort)0x020B).CopyTo(image, 0x98);
            BitConverter.GetBytes(0x1000u).CopyTo(image, 0x98 + 0x20);
            BitConverter.GetBytes(0x200u).CopyTo(image, 0x98 + 0x24);
            BitConverter.GetBytes(0x10000u).CopyTo(image, 0x98 + 0x38);
            BitConverter.GetBytes(0x200u).CopyTo(image, 0x98 + 0x3C);
            BitConverter.GetBytes(16u).CopyTo(image, 0x98 + 0x6C);

            var secNameBytes = new byte[8];
            Encoding.ASCII.GetBytes(sectionName, secNameBytes.AsSpan(0, Math.Min(8, sectionName.Length)));
            Buffer.BlockCopy(secNameBytes, 0, image, 0x188, 8);
            BitConverter.GetBytes((uint)alignedSize).CopyTo(image, 0x188 + 8);
            BitConverter.GetBytes(0x1000u).CopyTo(image, 0x188 + 12);
            BitConverter.GetBytes((uint)alignedSize).CopyTo(image, 0x188 + 16);
            BitConverter.GetBytes(0x200u).CopyTo(image, 0x188 + 20);
            BitConverter.GetBytes(0x60000020u).CopyTo(image, 0x188 + 36);

            Buffer.BlockCopy(codeBytes, 0, image, 0x200, codeBytes.Length);
            File.WriteAllBytes(filePath, image);
        }

        var guidStatic = new CUE4Parse.UE4.Objects.Core.Misc.FGuid(0xAABBCCDDu, 0x11223344u, 0x55667788u, 0x99001122u);
        var guidUnmatched = new CUE4Parse.UE4.Objects.Core.Misc.FGuid(0xDDDDDDDDu, 0xEEEEEEEEu, 0x11111111u, 0x22222222u);
        var guidManual = new CUE4Parse.UE4.Objects.Core.Misc.FGuid(0x33333333u, 0x44444444u, 0x55555555u, 0x66666666u);

        var staticKeyHex = "0123456789ABCDEF0FEDCBA987654321112233445566778899AABBCCDDEEFF00";
        var decoyKeyHex = "F1E2D3C4B5A69788796A5B4C3D2E1F0F0E1D2C3B4A5968778695A4B3C2D1E0F0";
        var unmatchedHex = "AAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAA";
        var manualKeyHex = "BBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBB";

        FakePak.WriteEncryptedV7(Path.Combine(_box.Paks, "pack_static.pak"), Mount, GuidBytes(guidStatic), Convert.FromHexString(staticKeyHex), ("Static/ok.ini", Encoding.UTF8.GetBytes("static=1")));
        FakePak.WriteEncryptedV7(Path.Combine(_box.Paks, "pack_unmatched.pak"), Mount, GuidBytes(guidUnmatched), Convert.FromHexString(unmatchedHex), ("Static/miss.ini", Encoding.UTF8.GetBytes("miss=1")));
        FakePak.WriteEncryptedV7(Path.Combine(_box.Paks, "pack_manual.pak"), Mount, GuidBytes(guidManual), Convert.FromHexString(manualKeyHex), ("Static/man.ini", Encoding.UTF8.GetBytes("man=1")));

        // Build unpacked PE with 2 hits of validKey + 1 hit of decoyKey (3 matches -> 2 unique) AND a packed PE with .tvm0
        var seqValid = EncodeMovC7Pattern(Convert.FromHexString(staticKeyHex));
        var seqDecoy = EncodeMovC7Pattern(Convert.FromHexString(decoyKeyHex));
        var code = new byte[512];
        Buffer.BlockCopy(seqDecoy, 0, code, 16, seqDecoy.Length);
        Buffer.BlockCopy(seqValid, 0, code, 128, seqValid.Length);
        Buffer.BlockCopy(seqValid, 0, code, 256, seqValid.Length);

        var win64Dir = Path.Combine(_box.Game, "SilverPalace", "Binaries", "Win64");
        WriteSyntheticPe64(Path.Combine(win64Dir, "SilverPalaceClient-Win64-Shipping.exe"), ".text", code);
        var packedNoise = new byte[4096];
        new Random(42).NextBytes(packedNoise);
        WriteSyntheticPe64(Path.Combine(win64Dir, "SilverPalaceClient-Win64-ShippingBase.dll"), ".tvm0", packedNoise);

        var store = new SecureKeyStore(Path.Combine(_box.Root, "ks_static.dat"), new PassThroughKeyProtector());
        KeyDiscoveryService.ImportToStore(store, KeyGuidHelper.FromFGuid(guidManual), manualKeyHex, null);

        Directory.CreateDirectory(Path.Combine(_box.Root, "config"));
        File.WriteAllText(Path.Combine(_box.Root, "config", "settings.json"), $$"""{"game_dir":"{{_box.Game.Replace("\\", "\\\\")}}"}""");
        var settings = DeducerSettings.LoadOptional(_box.Root, _ => null);
        var discovery = await KeyDiscoveryService.DiscoverAllAsync(_box.Root, settings, store, _ => null);

        Assert.NotNull(discovery.ExecutableInspections);
        Assert.Equal(2, discovery.ExecutableInspections!.Count);
        var unpackedInsp = discovery.ExecutableInspections.Single(i => i.FileName == "SilverPalaceClient-Win64-Shipping.exe");
        Assert.False(unpackedInsp.IsPackedOrProtected);
        Assert.Equal(3, unpackedInsp.PatternMatches);
        Assert.Equal(2, unpackedInsp.UniqueCandidatesCount);

        var packedInsp = discovery.ExecutableInspections.Single(i => i.FileName == "SilverPalaceClient-Win64-ShippingBase.dll");
        Assert.True(packedInsp.IsPackedOrProtected);
        Assert.Contains(packedInsp.PackedOrProtectedSections, s => s.StartsWith(".tvm0", StringComparison.OrdinalIgnoreCase));

        var scan = ContainerScanner.Scan(_box.Game, discovery, null, "1.0.63.6");
        Assert.NotNull(scan.KeyCoverage);
        Assert.Equal(2, scan.KeyCoverage!.ValidatedGuidCount);
        Assert.Equal(1, scan.KeyCoverage.AutomaticallyDiscoveredValidatedCount);
        Assert.Equal(1, scan.KeyCoverage.ExecutableStaticValidatedCount);
        Assert.Equal(1, scan.KeyCoverage.ManuallyProvidedValidatedCount);
        Assert.True(scan.KeyCoverage.StaticCandidatesRejectedCount >= 1);

        // Unmatched encrypted pak stays KEY_MISSING rather than being falsely flagged KEY_INVALID by an unassigned decoy
        Assert.Equal(KeyStatus.KEY_MISSING, scan.Containers.Single(c => c.ContainerName == "pack_unmatched").KeyStatus);
        // Validated manual key keeps its MANUALLY_PROVIDED provenance
        Assert.Equal(KeyOriginKind.MANUALLY_PROVIDED, scan.KeyMappings.Single(m => m.Guid == KeyGuidHelper.FromFGuid(guidManual)).Origin);
        Assert.Equal(KeyOriginKind.EXECUTABLE_STATIC_ANALYSIS, scan.KeyMappings.Single(m => m.Guid == KeyGuidHelper.FromFGuid(guidStatic)).Origin);
    }

    [Fact]
    public async Task KeyDiscovery_accepts_base64_key_bundle_batches_into_store_and_redacts_secrets()
    {
        static byte[] GuidBytes(CUE4Parse.UE4.Objects.Core.Misc.FGuid g)
        {
            var b = new byte[16];
            BitConverter.GetBytes(g.A).CopyTo(b, 0);
            BitConverter.GetBytes(g.B).CopyTo(b, 4);
            BitConverter.GetBytes(g.C).CopyTo(b, 8);
            BitConverter.GetBytes(g.D).CopyTo(b, 12);
            return b;
        }

        var guid = new CUE4Parse.UE4.Objects.Core.Misc.FGuid(0xABCDEF01u, 0x23456789u, 0x0F1E2D3Cu, 0x4B5A6978u);
        var guidText = KeyGuidHelper.FromFGuid(guid);
        var rawKey = Enumerable.Range(0x10, 32).Select(i => (byte)i).ToArray();
        var base64Key = Convert.ToBase64String(rawKey);
        var keyHex = "0x" + Convert.ToHexString(rawKey);

        FakePak.WriteEncryptedV7(
            Path.Combine(_box.Paks, "pack_b64.pak"),
            Mount,
            GuidBytes(guid),
            rawKey,
            ("Cfg/b64.ini", Encoding.UTF8.GetBytes("b64=1")));

        var bundlePath = Path.Combine(_box.Root, "pakkeys_b64.json");
        File.WriteAllText(bundlePath, $$"""{"{{guidText}}":"{{base64Key}}"}""");

        var preview = KeyDiscoveryService.PreviewImport(null, null, bundlePath);
        Assert.True(preview.CanImport);
        Assert.Equal(1, preview.ParsedCount);
        Assert.Empty(preview.Errors);
        Assert.Equal(guidText, preview.Items[0].Guid);

        var store = new SecureKeyStore(Path.Combine(_box.Root, "ks_b64.dat"), new PassThroughKeyProtector());
        var import = KeyDiscoveryService.ImportToStore(store, null, null, bundlePath);
        Assert.Equal(1, import.ImportedCount);
        Assert.Empty(import.Errors);

        Assert.True(ArchiveKey.TryParse(keyHex, out var secretObj) && secretObj != null);
        var redacted = SecretRedactor.Redact($"Key leak check {base64Key}", [secretObj!]);
        Assert.DoesNotContain(base64Key, redacted, StringComparison.Ordinal);
        Assert.Contains("[REDACTED_KEY]", redacted, StringComparison.Ordinal);

        Directory.CreateDirectory(Path.Combine(_box.Root, "config"));
        File.WriteAllText(Path.Combine(_box.Root, "config", "settings.json"), $$"""{"game_dir":"{{_box.Game.Replace("\\", "\\\\")}}"}""");
        var settings = DeducerSettings.LoadOptional(_box.Root, _ => null);
        var discovery = await KeyDiscoveryService.DiscoverAllAsync(_box.Root, settings, store, _ => null);
        var scan = ContainerScanner.Scan(_box.Game, discovery, null, "1.0.63.6");

        Assert.NotNull(scan.KeyCoverage);
        Assert.Equal(1, scan.KeyCoverage!.ValidatedGuidCount);
        Assert.Equal(0, scan.KeyCoverage.AutomaticallyDiscoveredValidatedCount);
        Assert.Equal(1, scan.KeyCoverage.ManuallyProvidedValidatedCount);
        Assert.Equal(ContainerPayloadStatus.READABLE, scan.Containers.Single(c => c.ContainerName == "pack_b64").PayloadStatus);
    }

    private sealed class StubHttpHandler(Func<HttpRequestMessage, HttpResponseMessage> respond) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken) =>
            Task.FromResult(respond(request));
    }
}

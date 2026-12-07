using System.Text;
using Deducer.Core.Archives;
using Deducer.Core.Config;
using Deducer.Core.Pipeline;
using Deducer.Core.Security;
using Deducer.Tests;

namespace Deducer.Tests;

public sealed class PipelineOrchestratorTests : IDisposable
{
    private const string Mount = "../../../SilverPalace/Content/";
    private readonly Sandbox _box = new();
    public void Dispose() => _box.Dispose();

    [Fact]
    public async Task Missing_game_dir_waits_for_input_and_missing_tsv_does_not_block_extraction()
    {
        var emptyRoot = Directory.CreateTempSubdirectory("deducer-empty-").FullName;
        try
        {
            var store = new SecureKeyStore(Path.Combine(emptyRoot, "ks.dat"), new PassThroughKeyProtector());
            using var orch = new PipelineOrchestrator(emptyRoot, store, _ => null);
            await orch.StartAndWaitAsync();
            var st = orch.GetStatus();
            Assert.Equal(PipelineState.WAITING_FOR_INPUT, st.State);
            Assert.Equal("game_dir_missing", st.WaitingReason);
        }
        finally
        {
            Directory.Delete(emptyRoot, true);
        }
    }

    [Fact]
    public async Task Auto_pipeline_extracts_verifies_checkpoints_and_handles_locked_containers()
    {
        // Prepare real fake game files (proto + data table + locked pak + standard Data/locked_known_names.tsv)
        const string schema = "message Item { optional uint32 id = 1; optional bytes name = 2; } message Item_ARRAY { repeated Item items = 1; }";
        var tableBytes = Wire.Data(schema, new Wire().Int(1, 42).Text(2, "Munin").Done);
        var protoBytes = Encoding.UTF8.GetBytes("syntax = \"proto2\";\nmessage PingReq { optional uint32 seq = 1; }\n");

        FakePak.Write(Path.Combine(_box.Paks, "base.pak"), Mount,
            ("TableData/item.data", tableBytes),
            ("Proto/ping.proto", protoBytes),
            ("Config/app.ini", Encoding.UTF8.GetBytes("[App]\nVersion=1\n")));
        File.WriteAllText(Path.Combine(_box.Paks, "version.txt"), "1.0.63.6");
        FakePak.WriteLocked(Path.Combine(_box.Game, "SilverPalace", "Saved", "PersistentDownloadDir", "Paks", "Extra-1.0.63.6-001", "secret.pak"));

        Directory.CreateDirectory(Path.Combine(_box.Root, "Data"));
        File.WriteAllText(Path.Combine(_box.Root, "Data", "LOCKED_DATA_REPORT.md"), "# Report\n1.0.63.6 2026-12-03\n");
        File.WriteAllText(Path.Combine(_box.Root, "Data", "locked_known_names.tsv"),
            "secret\t/Game/ArtRes/CharRes/Boss/AshleyBoss/SK_Boss\r\n");

        var store = new SecureKeyStore(Path.Combine(_box.Root, "ks.dat"), new PassThroughKeyProtector());
        using var orch = new PipelineOrchestrator(_box.Root, store, _ => null);

        await orch.StartAndWaitAsync(ExtractScope.Core);
        var st = orch.GetStatus();

        // Locked container makes overall run PARTIAL_COMPLETED while readable core assets succeed
        Assert.Equal(PipelineState.PARTIAL_COMPLETED, st.State);
        Assert.Equal("1.0.63.6", st.GameBuild);
        Assert.True(st.HasKnownIndex);
        Assert.False(st.KnownIndexVersionMismatch);
        Assert.Equal(2, st.ContainersScanned);
        Assert.Equal(1, st.ContainersReadable);
        Assert.Equal(1, st.ContainersWaitingForKey);
        Assert.True(st.AssetsVerified >= 2);
        Assert.Equal(0, st.AssetsFailed);

        // Verify files were written ONLY under output/Library/SilverPalace/<build>/Extracted/
        var ws = orch.GetWorkspaceState();
        Assert.Contains(ws.ExtractedAssets, a => a.SourcePath.EndsWith("item.data") && a.Status == AssetAvailabilityStatus.EXTRACTED_VERIFIED);
        Assert.Contains(ws.ExtractedAssets, a => a.SourcePath.EndsWith("ping.proto") && a.Status == AssetAvailabilityStatus.EXTRACTED_VERIFIED);
        Assert.All(ws.ExtractedAssets, a => Assert.False(PathGuard.IsInside(a.FullOutputPath, _box.Game)));

        // Known Asset Index must link AshleyBoss -> KEY_MISSING (never PAYLOAD_READABLE!)
        var knownHit = orch.KnownIndex!.Search(q: "AshleyBoss").Items.Single();
        Assert.Equal(AssetAvailabilityStatus.KEY_MISSING, knownHit.Status);

        // Incremental run skips re-extracting unchanged verified files
        var firstTime = ws.ExtractedAssets.First(a => a.SourcePath.EndsWith("item.data")).ExtractedAt;
        await orch.StartAndWaitAsync(ExtractScope.Core);
        var st2 = orch.GetStatus();
        var secondTime = orch.GetWorkspaceState().ExtractedAssets.First(a => a.SourcePath.EndsWith("item.data")).ExtractedAt;
        Assert.Equal(firstTime, secondTime);
        Assert.True(st2.AssetsSkippedUnchanged >= 2);
        Assert.Contains(orch.ScanResult!.Containers, c => c.ContainerName == "base" && c.ExtractionStatus == ContainerExtractionStatus.SKIPPED_UNCHANGED);

        // Full scope extracts raw/text config as well and classifies raw/text verification honestly
        await orch.StartAndWaitAsync(ExtractScope.Full);
        var fullWs = orch.GetWorkspaceState();
        Assert.Contains(fullWs.ExtractedAssets, a => a.SourcePath.EndsWith("app.ini") && a.Status == AssetAvailabilityStatus.EXTRACTED_VERIFIED);
    }

    [Fact]
    public async Task Importing_missing_guid_key_unlocks_newly_accessible_container_without_reextracting_unchanged_assets()
    {
        const string schema = "message Item { optional uint32 id = 1; } message Item_ARRAY { repeated Item items = 1; }";
        FakePak.Write(Path.Combine(_box.Paks, "open.pak"), Mount,
            ("Proto/open.proto", Encoding.UTF8.GetBytes("syntax=\"proto2\";\n")),
            ("TableData/item.data", Wire.Data(schema, new Wire().Int(1, 1).Done)));
        File.WriteAllText(Path.Combine(_box.Paks, "version.txt"), "1.0.63.6");

        var dynGuid = new CUE4Parse.UE4.Objects.Core.Misc.FGuid(0x55667788u, 0x11223344u, 0x99AABBCu, 0xDDEEFF00u);
        var guidBytes = new byte[16];
        BitConverter.GetBytes(dynGuid.A).CopyTo(guidBytes, 0);
        BitConverter.GetBytes(dynGuid.B).CopyTo(guidBytes, 4);
        BitConverter.GetBytes(dynGuid.C).CopyTo(guidBytes, 8);
        BitConverter.GetBytes(dynGuid.D).CopyTo(guidBytes, 12);
        var dynKeyHex = "00112233445566778899AABBCCDDEEFF00112233445566778899AABBCCDDEEFF";

        FakePak.WriteEncryptedV7(
            Path.Combine(_box.Game, "SilverPalace", "Saved", "PersistentDownloadDir", "Paks", "Extra-1.0.63.6-001", "locked_dyn.pak"),
            Mount,
            guidBytes,
            Convert.FromHexString(dynKeyHex),
            ("Proto/unlocked.proto", Encoding.UTF8.GetBytes("syntax=\"proto2\";\nmessage Unlocked {}\n")));

        var store = new SecureKeyStore(Path.Combine(_box.Root, "ks_unlock.dat"), new PassThroughKeyProtector());
        using var orch = new PipelineOrchestrator(_box.Root, store, _ => null);

        // Initial run: open.pak succeeds, locked_dyn.pak is KEY_MISSING -> NOT_COMPLETE (0/1)
        await orch.StartAndWaitAsync(ExtractScope.Core);
        var st1 = orch.GetStatus();
        Assert.Equal(PipelineState.PARTIAL_COMPLETED, st1.State);
        Assert.NotNull(st1.KeyCoverage);
        Assert.Equal(1, st1.KeyCoverage!.ExpectedGuidCount);
        Assert.Equal(0, st1.KeyCoverage.ValidatedGuidCount);
        Assert.False(st1.KeyCoverage.IsAllKeysComplete);
        var openProtoTime = orch.GetWorkspaceState().ExtractedAssets.First(a => a.SourcePath.EndsWith("open.proto")).ExtractedAt;

        // Import matching GUID key, then re-run: unlocks locked_dyn.pak -> COMPLETE (1/1), skips unchanged open.proto
        var importRes = KeyDiscoveryService.ImportToStore(store, KeyGuidHelper.FromFGuid(dynGuid), dynKeyHex, null);
        Assert.Equal(1, importRes.ImportedCount);
        await orch.StartAndWaitAsync(ExtractScope.Core);

        var st2 = orch.GetStatus();
        Assert.Equal(PipelineState.COMPLETED, st2.State);
        Assert.True(st2.KeyCoverage!.IsAllKeysComplete);
        Assert.Equal("COMPLETE", st2.KeyCoverage.CompletionGate);
        Assert.Equal(100.0, st2.KeyCoverage.CoveragePercent);
        Assert.True(st2.AssetsSkippedUnchanged >= 2);
        Assert.True(orch.Library!.Files.ContainsKey("SilverPalace/Content/Proto/open.proto"));
        Assert.True(orch.Library!.Files.ContainsKey("SilverPalace/Content/Proto/unlocked.proto"));
        var ws2 = orch.GetWorkspaceState();
        Assert.Contains(ws2.ExtractedAssets, a => a.SourcePath.EndsWith("unlocked.proto") && a.Status == AssetAvailabilityStatus.EXTRACTED_VERIFIED);
        Assert.Equal(openProtoTime, ws2.ExtractedAssets.First(a => a.SourcePath.EndsWith("open.proto")).ExtractedAt);

        // Ensure zero files were written inside the game folder
        Assert.All(Directory.EnumerateFiles(_box.Game, "*", SearchOption.AllDirectories),
            f => Assert.True(f.EndsWith(".pak", StringComparison.OrdinalIgnoreCase) || f.EndsWith("version.txt", StringComparison.OrdinalIgnoreCase)));
    }

    [Fact]
    public async Task Build_change_creates_separate_library_namespace_and_incremental_tsv_reimports_on_change()
    {
        FakePak.Write(Path.Combine(_box.Paks, "base.pak"), Mount, ("Proto/a.proto", Encoding.UTF8.GetBytes("syntax=\"proto2\";\n")));
        var versionDir = Path.Combine(_box.Game, "SilverPalace", "Saved", "Version");
        Directory.CreateDirectory(versionDir);
        File.WriteAllText(Path.Combine(versionDir, "Version.txt"), "1.0.63.6");
        Directory.CreateDirectory(Path.Combine(_box.Root, "Data"));
        var tsvFile = Path.Combine(_box.Root, "Data", "locked_known_names.tsv");
        File.WriteAllText(tsvFile, "packA\t/Game/ArtRes/CharRes/Hero/Munin/SK_Munin\r\n");

        var store = new SecureKeyStore(Path.Combine(_box.Root, "ks_build.dat"), new PassThroughKeyProtector());
        using var orch = new PipelineOrchestrator(_box.Root, store, _ => null);
        await orch.StartAndWaitAsync(ExtractScope.Core);
        Assert.Single(orch.KnownIndex!.Records);
        Assert.True(Directory.Exists(Path.Combine(orch.Settings.OutputDir, "Library", "SilverPalace", "1.0.63.6", "Extracted")));

        // Modify TSV -> next run detects SHA-256 change and re-imports incrementally
        File.WriteAllText(tsvFile, "packA\t/Game/ArtRes/CharRes/Hero/Munin/SK_Munin\r\npackB\t/Game/ArtRes/CharRes/Hero/Hugin/SK_Hugin\r\n");
        await orch.StartAndWaitAsync(ExtractScope.Core);
        Assert.Equal(2, orch.KnownIndex!.Records.Count);

        // Change game build -> creates separate namespace 1.0.64.0
        File.WriteAllText(Path.Combine(versionDir, "Version.txt"), "1.0.64.0");
        await orch.StartAndWaitAsync(ExtractScope.Core);
        Assert.Equal("1.0.64.0", orch.GetStatus().GameBuild);
        Assert.True(Directory.Exists(Path.Combine(orch.Settings.OutputDir, "Library", "SilverPalace", "1.0.64.0", "Extracted")));
    }

    [Fact]
    public async Task Low_disk_space_preflight_stops_safely_without_corrupting_existing_output()
    {
        FakePak.Write(Path.Combine(_box.Paks, "base.pak"), Mount, ("Proto/ping.proto", Encoding.UTF8.GetBytes("syntax=\"proto2\";\n")));
        File.WriteAllText(Path.Combine(_box.Paks, "version.txt"), "1.0.63.6");
        var store = new SecureKeyStore(Path.Combine(_box.Root, "ks.dat"), new PassThroughKeyProtector());

        // Require absurdly high free space (1 PB) to simulate low-disk preflight failure safely
        using var orch = new PipelineOrchestrator(_box.Root, store, _ => null, minFreeDiskBytes: 1_000_000_000_000_000L);
        await orch.StartAndWaitAsync(ExtractScope.Core);

        var st = orch.GetStatus();
        Assert.Equal(PipelineState.PARTIAL_COMPLETED, st.State);
        Assert.Contains(st.Blockers, b => b.Contains("Low disk space", StringComparison.OrdinalIgnoreCase));
        Assert.Empty(orch.GetWorkspaceState().ExtractedAssets);
    }

    [Fact]
    public void OutputVerifier_rejects_corrupted_json_and_png_and_marks_raw_unverified()
    {
        var extractedRoot = Path.Combine(_box.Root, "out", "Extracted");
        var badJson = OutputVerifier.WriteAndVerifyAtomic(extractedRoot, _box.Game, "Tables/bad.json", Encoding.UTF8.GetBytes("{invalid"), "json");
        Assert.False(badJson.Success);
        Assert.Equal(AssetAvailabilityStatus.CORRUPTED, badJson.Status);

        var badPng = OutputVerifier.WriteAndVerifyAtomic(extractedRoot, _box.Game, "ArtRes/bad.png", [1, 2, 3, 4], "png");
        Assert.False(badPng.Success);
        Assert.Equal(AssetAvailabilityStatus.CORRUPTED, badPng.Status);

        var validRaw = OutputVerifier.WriteAndVerifyAtomic(extractedRoot, _box.Game, "Other/bin.uexp", [10, 20, 30], "raw", expectedRawSize: 3);
        Assert.True(validRaw.Success);
        Assert.Equal(AssetAvailabilityStatus.EXTRACTED_UNVERIFIED, validRaw.Status);

        Assert.True(OutputVerifier.IsDiskFull(new IOException("Disk full") { HResult = unchecked((int)0x80070070) }));
        Assert.False(OutputVerifier.IsDiskFull(new IOException("Other IO error")));

        Assert.Throws<ArgumentException>(() => OutputVerifier.WriteAndVerifyAtomic(extractedRoot, _box.Game, "../escape.txt", [1], "text"));
    }

    [Fact]
    public async Task Corrupt_tsv_does_not_stop_container_scan_and_checkpoint_resumes_cleanly()
    {
        FakePak.Write(Path.Combine(_box.Paks, "base.pak"), Mount,
            ("Proto/a.proto", Encoding.UTF8.GetBytes("syntax=\"proto2\";\n")),
            ("Proto/b.proto", Encoding.UTF8.GetBytes("syntax=\"proto2\";\n")));
        File.WriteAllText(Path.Combine(_box.Paks, "version.txt"), "1.0.63.6");

        // Place a corrupt TSV in Data/
        Directory.CreateDirectory(Path.Combine(_box.Root, "Data"));
        File.WriteAllBytes(Path.Combine(_box.Root, "Data", "locked_known_names.tsv"), [0, 0, 1, 2, 3]);

        // Pre-seed a checkpoint as if a previous run extracted a.proto before crashing
        var preOut = OutputVerifier.WriteAndVerifyAtomic(
            ExtractionService.ExtractedRoot(_box.Root, _box.Game, "1.0.63.6"),
            _box.Game,
            "Protocol/SilverPalace/Content/Proto/a.proto",
            Encoding.UTF8.GetBytes("syntax=\"proto2\";\n"),
            "proto");
        Assert.True(preOut.Success);

        var cpDir = Path.Combine(_box.Root, "Library", "SilverPalace", "1.0.63.6", "Cache");
        Directory.CreateDirectory(cpDir);
        var cp = new PipelineCheckpoint { Build = "1.0.63.6", GameDir = _box.Game, Scope = ExtractScope.Core };
        cp.ExtractedItems["SilverPalace/Content/Proto/a.proto"] = new ExtractedAssetRecord(
            "SilverPalace/Content/Proto/a.proto",
            "Protocol/SilverPalace/Content/Proto/a.proto",
            Path.Combine(ExtractionService.ExtractedRoot(_box.Root, _box.Game, "1.0.63.6"), "Protocol", "SilverPalace", "Content", "Proto", "a.proto"),
            "Protocol", "proto", preOut.SizeBytes, preOut.Sha256, "0|17|base.pak",
            AssetAvailabilityStatus.EXTRACTED_VERIFIED, preOut.Reason, DateTimeOffset.UtcNow.AddMinutes(-5));
        File.WriteAllText(Path.Combine(cpDir, "checkpoint.json"), System.Text.Json.JsonSerializer.Serialize(cp, new System.Text.Json.JsonSerializerOptions(System.Text.Json.JsonSerializerDefaults.Web)));

        var store = new SecureKeyStore(Path.Combine(_box.Root, "ks.dat"), new PassThroughKeyProtector());
        using var orch = new PipelineOrchestrator(_box.Root, store, _ => null);
        await orch.StartAndWaitAsync(ExtractScope.Core);

        var st = orch.GetStatus();
        Assert.Equal(PipelineState.COMPLETED, st.State);
        Assert.False(st.HasKnownIndex);
        Assert.Contains(orch.GetWorkspaceState().ExtractedAssets, x => x.SourcePath.EndsWith("b.proto"));
    }

    [Fact]
    public async Task Pause_resume_cancel_and_update_game_dir_behave_safely()
    {
        var emptyRoot = Directory.CreateTempSubdirectory("deducer-orch-flow-").FullName;
        try
        {
            var store = new SecureKeyStore(Path.Combine(emptyRoot, "ks.dat"), new PassThroughKeyProtector());
            using var orch = new PipelineOrchestrator(emptyRoot, store, _ => null);
            await orch.StartAndWaitAsync();
            Assert.Equal(PipelineState.WAITING_FOR_INPUT, orch.GetStatus().State);

            // Selecting game dir directly at SilverPalace subfolder normalizes cleanly and saves setting
            orch.UpdateSettings(new SettingsUpdate(GameDir: Path.Combine(_box.Game, "SilverPalace")));
            Assert.Equal(Path.GetFullPath(_box.Game), orch.Settings.GameDir);

            // Cancellation stops cleanly without throwing
            var task = orch.Start(ExtractScope.Core);
            orch.Pause();
            orch.Resume();
            orch.Cancel();
            await task;
            Assert.True(orch.GetStatus().State is PipelineState.CANCELLED or PipelineState.COMPLETED or PipelineState.PARTIAL_COMPLETED);
        }
        finally
        {
            Directory.Delete(emptyRoot, true);
        }
    }

    [Fact]
    public async Task Orchestrator_builds_honest_file_accounting_and_asset_provenance_snapshot()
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

        File.WriteAllText(Path.Combine(_box.Root, "config", "settings.json"), $$"""
            {
              "game_dir": "{{_box.Game.Replace("\\", "\\\\")}}",
              "output_dir": "output",
              "cache_dir": "cache",
              "auto_process_on_launch": false
            }
            """);

        // 1 Core (.proto) + 1 Full-only (.json) in base.pak, plus 1 encrypted locked container + known TSV entry
        FakePak.Write(Path.Combine(_box.Paks, "base.pak"), Mount,
            ("Proto/msg.proto", Encoding.UTF8.GetBytes("syntax=\"proto2\";\nmessage Msg {}\n")),
            ("Config/ui.json", Encoding.UTF8.GetBytes("{\"ui\":true}")));

        var missingGuid = new CUE4Parse.UE4.Objects.Core.Misc.FGuid(0x71717171u, 0x72727272u, 0x73737373u, 0x74747474u);
        FakePak.WriteEncryptedV7(
            Path.Combine(_box.Paks, "locked_other.pak"),
            Mount,
            GuidBytes(missingGuid),
            new byte[32],
            ("Art/secret.data", Encoding.UTF8.GetBytes("locked")));

        Directory.CreateDirectory(Path.Combine(_box.Root, "Data"));
        var tsvPath = Path.Combine(_box.Root, "Data", "locked_known_names.tsv");
        File.WriteAllText(tsvPath, "locked_other\t/Game/ArtRes/LockedItem\r\n");

        var store = new SecureKeyStore(Path.Combine(_box.Root, "ks_acct.dat"), new PassThroughKeyProtector());
        using var orch = new PipelineOrchestrator(_box.Root, store, _ => null);
        Assert.True(orch.ImportTsv(tsvPath, "1.0.63.6", true).CanImport);

        await orch.StartAndWaitAsync(ExtractScope.Core);

        var st = orch.GetStatus();
        Assert.NotNull(st.FileAccounting);
        Assert.Equal(2, st.FileAccounting!.DiscoveredUniqueFiles);
        Assert.Equal(1, st.FileAccounting.EligibleCoreFiles);
        Assert.Equal(2, st.FileAccounting.EligibleFullFiles);
        Assert.Equal(1, st.FileAccounting.ExtractedTotal);
        Assert.Equal(1, st.FileAccounting.VerifiedTotal);
        Assert.Equal(1, st.FileAccounting.PendingFullNonCoreFiles);
        Assert.Equal(1, st.FileAccounting.IndexedKnownLocked);
        Assert.Equal(1, st.FileAccounting.LockedContainers);

        var openProv = orch.DiagnoseAssetFull("SilverPalace/Content/Proto/msg.proto");
        Assert.Equal("base", openProv.ContainerName);
        Assert.Equal(KeyStatus.NOT_REQUIRED, openProv.KeyStatus);
        Assert.Equal(KeyOriginKind.NONE, openProv.KeyOrigin);
        Assert.Equal(AssetAvailabilityStatus.EXTRACTED_VERIFIED, openProv.ExtractionStatus);

        var lockedProv = orch.DiagnoseAssetFull("/Game/ArtRes/LockedItem");
        Assert.Equal("locked_other", lockedProv.ContainerName);
        Assert.Equal(KeyStatus.KEY_MISSING, lockedProv.KeyStatus);
        Assert.Equal(AssetAvailabilityStatus.KEY_MISSING, lockedProv.KnownIndexStatus);
        Assert.Equal(AssetAvailabilityStatus.KEY_MISSING, lockedProv.ExtractionStatus);
    }

    [Fact]
    public async Task Full_extraction_separates_unsupported_formats_verifies_svg_and_bom_json_and_reuses_relocated_checkpoint()
    {
        var outA = Path.Combine(_box.Root, "outA");
        var outB = Path.Combine(_box.Root, "outB");
        File.WriteAllText(Path.Combine(_box.Root, "config", "settings.json"), $$"""
            {
              "game_dir": "{{_box.Game.Replace("\\", "\\\\")}}",
              "output_dir": "{{outA.Replace("\\", "\\\\")}}",
              "cache_dir": "{{Path.Combine(_box.Root, "cache_r2").Replace("\\", "\\\\")}}",
              "auto_process_on_launch": false
            }
            """);

        var bomJson = new byte[] { 0xEF, 0xBB, 0xBF }
            .Concat(Encoding.UTF8.GetBytes("{\n  /* comment */\n  \"ok\": true,\n}\n"))
            .ToArray();
        var svgBytes = Encoding.UTF8.GetBytes("<svg xmlns=\"http://www.w3.org/2000/svg\"><rect width=\"4\" height=\"4\"/></svg>");
        var ubulkBytes = new byte[] { 0xDE, 0xAD, 0xBE, 0xEF, 1, 2, 3, 4 };

        FakePak.Write(Path.Combine(_box.Paks, "base.pak"), Mount,
            ("Config/bom.json", bomJson),
            ("UI/icon.svg", svgBytes),
            ("Movies/clip.ubulk", ubulkBytes));

        var store = new SecureKeyStore(Path.Combine(_box.Root, "ks_r2.dat"), new PassThroughKeyProtector());
        using var orch = new PipelineOrchestrator(_box.Root, store, _ => null);
        await orch.StartAndWaitAsync(ExtractScope.Full);

        var stA = orch.GetStatus();
        Assert.Equal(PipelineState.COMPLETED, stA.State);
        Assert.NotNull(stA.FileAccounting);
        Assert.Equal(2, stA.FileAccounting!.ExtractedTotal);
        Assert.Equal(2, stA.FileAccounting.VerifiedTotal);
        Assert.Equal(1, stA.FileAccounting.UnsupportedTotal);
        Assert.Equal(0, stA.FileAccounting.FailedTotal);

        var wsA = orch.GetWorkspaceState();
        Assert.Equal(2, wsA.ExtractedAssets.Count);
        Assert.All(wsA.ExtractedAssets, item => Assert.Equal(AssetAvailabilityStatus.EXTRACTED_VERIFIED, item.Status));
        Assert.Single(wsA.UnsupportedAssets!);
        Assert.Contains(wsA.UnsupportedAssets!, u => u.SourcePath.EndsWith("clip.ubulk", StringComparison.OrdinalIgnoreCase));

        // Never dump raw unsupported binaries on disk
        var extractedRootA = ExtractionService.ExtractedRoot(outA, _box.Game, stA.GameBuild);
        Assert.Empty(Directory.GetFiles(extractedRootA, "*.ubulk", SearchOption.AllDirectories));

        // Relocate output directory and confirm checkpoint skips unchanged verified outputs cleanly
        foreach (var dir in Directory.GetDirectories(outA, "*", SearchOption.AllDirectories))
            Directory.CreateDirectory(dir.Replace(outA, outB, StringComparison.OrdinalIgnoreCase));
        foreach (var file in Directory.GetFiles(outA, "*", SearchOption.AllDirectories))
            File.Copy(file, file.Replace(outA, outB, StringComparison.OrdinalIgnoreCase), true);

        orch.UpdateSettings(new SettingsUpdate(OutputDir: outB));
        await orch.StartAndWaitAsync(ExtractScope.Full);

        var stB = orch.GetStatus();
        Assert.Equal(PipelineState.COMPLETED, stB.State);
        Assert.Equal(2, stB.FileAccounting!.ExtractedTotal);
        Assert.Equal(2, stB.FileAccounting.VerifiedTotal);
        Assert.Equal(1, stB.FileAccounting.UnsupportedTotal);
        var extractedRootB = ExtractionService.ExtractedRoot(outB, _box.Game, stB.GameBuild);
        Assert.All(orch.GetWorkspaceState().ExtractedAssets, item =>
            Assert.StartsWith(extractedRootB, item.FullOutputPath, StringComparison.OrdinalIgnoreCase));
    }

    [Fact]
    public async Task Full_extraction_handles_newly_supported_formats_linked_sidecars_and_extractor_upgrade()
    {
        var outDir = Path.Combine(_box.Root, "out_full");
        File.WriteAllText(Path.Combine(_box.Root, "config", "settings.json"), $$"""
            {
              "game_dir": "{{_box.Game.Replace("\\", "\\\\")}}",
              "output_dir": "{{outDir.Replace("\\", "\\\\")}}",
              "cache_dir": "{{Path.Combine(_box.Root, "cache_full").Replace("\\", "\\\\")}}",
              "auto_process_on_launch": false
            }
            """);

        // Valid SFNT font, empty .md, valid HCACEPIP .upipelinecache, .ubulk WITH mounted parent, and orphan .ubulk
        var sfnt = new byte[] { 0x00, 0x01, 0x00, 0x00, 0x00, 0x10, 0x00, 0x00 };
        var hcacepip = new byte[32];
        Encoding.ASCII.GetBytes("HCACEPIP").CopyTo(hcacepip, 0);
        BitConverter.GetBytes(29u).CopyTo(hcacepip, 8);
        var linkedBulk = new byte[] { 1, 2, 3, 4 };
        var orphanBulk = new byte[] { 5, 6, 7, 8 };

        // OutputVerifier checks for ttf and 0-byte expected text
        var verifyRoot = Path.Combine(_box.Root, "verify_check");
        Assert.True(OutputVerifier.WriteAndVerifyAtomic(verifyRoot, _box.Game, "Fonts/f.ttf", sfnt, "ttf").Success);
        Assert.False(OutputVerifier.WriteAndVerifyAtomic(verifyRoot, _box.Game, "Fonts/bad.ttf", [1, 2, 3, 4], "ttf").Success);
        Assert.True(OutputVerifier.WriteAndVerifyAtomic(verifyRoot, _box.Game, "Text/empty.md", [], "text", expectedRawSize: 0).Success);
        Assert.False(OutputVerifier.WriteAndVerifyAtomic(verifyRoot, _box.Game, "Text/bad.json", [], "json").Success);

        FakePak.Write(Path.Combine(_box.Paks, "base.pak"), Mount,
            ("Fonts/Test.ufont", sfnt),
            ("Docs/README.md", []),
            ("Shaders/Test.upipelinecache", hcacepip),
            ("Textures/T_Hero.uasset", [0xC1, 0x83, 0x2A, 0x9E]),
            ("Textures/T_Hero.ubulk", linkedBulk),
            ("Movies/Orphan.ubulk", orphanBulk));

        // Pre-seed a v1 checkpoint with Test.ufont cached as Unsupported to verify ExtractorVersion=2 re-evaluates it
        var build = "unassociated";
        var cpDir = Path.Combine(outDir, "Library", "SilverPalace", build, "Cache");
        Directory.CreateDirectory(cpDir);
        var v1Cp = new PipelineCheckpoint { Build = build, GameDir = _box.Game, Scope = ExtractScope.Full, ExtractorVersion = 1 };
        v1Cp.UnsupportedItems["SilverPalace/Content/Fonts/Test.ufont"] = new UnsupportedExtractionItem(
            "SilverPalace/Content/Fonts/Test.ufont", "Fonts", "ufont", sfnt.Length,
            $"0|{sfnt.Length}|base.pak", "Unsupported raw binary format (.ufont)", DateTimeOffset.UtcNow);
        File.WriteAllText(Path.Combine(cpDir, "checkpoint.json"),
            System.Text.Json.JsonSerializer.Serialize(v1Cp, new System.Text.Json.JsonSerializerOptions(System.Text.Json.JsonSerializerDefaults.Web)));

        var store = new SecureKeyStore(Path.Combine(_box.Root, "ks_full.dat"), new PassThroughKeyProtector());
        using var orch = new PipelineOrchestrator(_box.Root, store, _ => null);
        await orch.StartAndWaitAsync(ExtractScope.Full);

        var st = orch.GetStatus();
        Assert.Equal(PipelineState.COMPLETED, st.State);
        Assert.NotNull(st.FileAccounting);
        // 3 extracted (Test.ufont -> .ttf, README.md, Test.upipelinecache -> .json), 1 sidecar (T_Hero.ubulk), 2 unsupported (T_Hero.uasset without media bridge + Orphan.ubulk)
        Assert.Equal(3, st.FileAccounting!.ExtractedTotal);
        Assert.Equal(3, st.FileAccounting.VerifiedTotal);
        Assert.Equal(1, st.FileAccounting.SidecarLinkedTotal);
        Assert.Equal(2, st.FileAccounting.UnsupportedTotal);
        Assert.Equal(0, st.FileAccounting.FailedTotal);

        var extractedRoot = ExtractionService.ExtractedRoot(outDir, _box.Game, st.GameBuild);
        Assert.Empty(Directory.GetFiles(extractedRoot, "*.ubulk", SearchOption.AllDirectories));
        Assert.Single(Directory.GetFiles(extractedRoot, "*.ttf", SearchOption.AllDirectories));
    }

    [Fact]
    public async Task Future_build_with_unseen_assets_casing_changes_and_unknown_classes_works_without_hardcoding()
    {
        var outDir = Path.Combine(_box.Root, "out_future");
        File.WriteAllText(Path.Combine(_box.Root, "config", "settings.json"), $$"""
            {
              "game_dir": "{{_box.Game.Replace("\\", "\\\\")}}",
              "output_dir": "{{outDir.Replace("\\", "\\\\")}}",
              "cache_dir": "{{Path.Combine(_box.Root, "cache_future").Replace("\\", "\\\\")}}",
              "auto_process_on_launch": false
            }
            """);

        // Completely new future build version (2.5.0.1) & unseen pak/folder names
        var versionDir = Path.Combine(_box.Game, "SilverPalace", "Saved", "Version");
        Directory.CreateDirectory(versionDir);
        File.WriteAllText(Path.Combine(versionDir, "Version.txt"), "2.5.0.1");

        // 13 standalone supported formats + 3 parent-linked sidecars (.uasset/.umap/.uptnl) + 1 opaque encrypted .bin = 17 mounted files
        var sfnt = new byte[] { 0x00, 0x01, 0x00, 0x00, 0x00, 0x10, 0x00, 0x00 };
        var hcacepip = new byte[32];
        Encoding.ASCII.GetBytes("HCACEPIP").CopyTo(hcacepip, 0);
        BitConverter.GetBytes(30u).CopyTo(hcacepip, 8);

        var shaderArc = new byte[28];
        BitConverter.GetBytes(2u).CopyTo(shaderArc, 0);
        BitConverter.GetBytes(1u).CopyTo(shaderArc, 4);

        var tmpPkg = new byte[64];
        BitConverter.GetBytes(0x9E2A83C1u).CopyTo(tmpPkg, 0);
        BitConverter.GetBytes(-8).CopyTo(tmpPkg, 4);
        Encoding.ASCII.GetBytes("/Game/Expansion2/FutureRef").CopyTo(tmpPkg, 8);

        var icu = new byte[32];
        BitConverter.GetBytes((ushort)24).CopyTo(icu, 0);
        icu[2] = 0xDA; icu[3] = 0x27;
        Encoding.ASCII.GetBytes("ResB").CopyTo(icu, 12);

        using var lmMs = new MemoryStream();
        using (var bw = new BinaryWriter(lmMs, Encoding.UTF8, leaveOpen: true))
        {
            bw.Write(new byte[] { 0x4F, 0xEE, 0x4C, 0xA1, 0x68, 0x48, 0x55, 0x83, 0x6C, 0x4C, 0x46, 0xBD, 0x70, 0xDA, 0x50, 0x7C });
            bw.Write((byte)1);
            bw.Write(3); bw.Write(Encoding.UTF8.GetBytes("en\0"));
            bw.Write(12); bw.Write(Encoding.UTF8.GetBytes("Game.locres\0"));
            bw.Write(0);
        }

        var bgRaw = Encoding.ASCII.GetBytes("future_id_1\0");
        using var bgCompMs = new MemoryStream();
        using (var zl = new System.IO.Compression.ZLibStream(bgCompMs, System.IO.Compression.CompressionLevel.Fastest, leaveOpen: true))
            zl.Write(bgRaw, 0, bgRaw.Length);
        var bgComp = bgCompMs.ToArray();
        var bgid = new byte[16 + bgComp.Length];
        Encoding.ASCII.GetBytes("BGIDSUB\0").CopyTo(bgid, 0);
        BitConverter.GetBytes(1u).CopyTo(bgid, 8);
        BitConverter.GetBytes(bgRaw.Length).CopyTo(bgid, 12);
        bgComp.CopyTo(bgid, 16);

        var voxRaw = new byte[20];
        BitConverter.GetBytes(1u).CopyTo(voxRaw, 0);
        BitConverter.GetBytes(8).CopyTo(voxRaw, 4);
        BitConverter.GetBytes(8).CopyTo(voxRaw, 8);
        BitConverter.GetBytes(4).CopyTo(voxRaw, 12);
        BitConverter.GetBytes(50f).CopyTo(voxRaw, 16);
        using var voxCompMs = new MemoryStream();
        using (var zl = new System.IO.Compression.ZLibStream(voxCompMs, System.IO.Compression.CompressionLevel.Fastest, leaveOpen: true))
            zl.Write(voxRaw, 0, voxRaw.Length);
        var voxComp = voxCompMs.ToArray();
        var voxBin = new byte[49 + voxComp.Length];
        BitConverter.GetBytes(0x9E2A83C1u).CopyTo(voxBin, 0);
        BitConverter.GetBytes(0x22222222u).CopyTo(voxBin, 4);
        BitConverter.GetBytes(131072L).CopyTo(voxBin, 8);
        voxBin[16] = 3;
        BitConverter.GetBytes((long)voxComp.Length).CopyTo(voxBin, 17);
        BitConverter.GetBytes((long)voxRaw.Length).CopyTo(voxBin, 25);
        BitConverter.GetBytes((long)voxComp.Length).CopyTo(voxBin, 33);
        BitConverter.GetBytes((long)voxRaw.Length).CopyTo(voxBin, 41);
        voxComp.CopyTo(voxBin, 49);

        using var bnkMs = new MemoryStream();
        using (var bw = new BinaryWriter(bnkMs, Encoding.ASCII, leaveOpen: true))
        {
            bw.Write(Encoding.ASCII.GetBytes("BKHD"));
            bw.Write(8u);
            bw.Write(154u);
            bw.Write(999u);
        }

        // Minimal valid Lua 5.4 chunk
        var lua54 = new List<byte> { 0x1B, (byte)'L', (byte)'u', (byte)'a', 0x54, 0x00, 0x19, 0x93, 0x0D, 0x0A, 0x1A, 0x0A, 4, 8, 8 };
        var i8 = new byte[8]; BitConverter.GetBytes(0x5678L).CopyTo(i8, 0); lua54.AddRange(i8);
        var d8 = new byte[8]; BitConverter.GetBytes(370.5).CopyTo(d8, 0); lua54.AddRange(d8);
        lua54.Add(0);
        lua54.AddRange([0x80, 0x81, 0x81, 0, 0, 2, 0x81]);
        lua54.AddRange(BitConverter.GetBytes(71u));
        lua54.AddRange([0x80, 0x80, 0x80, 0x80, 0x80, 0x80, 0x80]);

        var opaqueBin = new byte[64];
        new Random(42).NextBytes(opaqueBin);

        FakePak.Write(Path.Combine(_box.Paks, "pakchunk999-FutureExpansion-WindowsClient.pak"), Mount,
            ("Expansion2/NewHero/DA_FutureHero.uasset", [0xC1, 0x83, 0x2A, 0x9E]),
            ("Expansion2/NewHero/newhero_tex.uasset", [0xC1, 0x83, 0x2A, 0x9E]),
            ("Expansion2/NewHero/newhero_tex.ubulk", [1, 2, 3, 4]),
            ("Expansion2/NewHero/newhero_tex.uptnl", [5, 6, 7, 8]),
            ("Expansion2/NewWorld/Map_FutureCity.umap", [0xC1, 0x83, 0x2A, 0x9E]),
            ("Expansion2/NewWorld/Map_FutureCity.ubulk", [9, 10, 11, 12]),
            ("Expansion2/Audio/Bank_Future.bnk", bnkMs.ToArray()),
            ("Expansion2/Scripts/Main.luac", [.. lua54]),
            ("Expansion2/Fonts/FutureFont.ufont", sfnt),
            ("Expansion2/Icu/future.res", icu),
            ("Expansion2/Loc/Future.locmeta", lmMs.ToArray()),
            ("Expansion2/Data/future.bgiddata", bgid),
            ("Expansion2/Voxel/0.bin", voxBin),
            ("Expansion2/Shaders/Future.upipelinecache", hcacepip),
            ("Expansion2/Shaders/Future.ushaderbytecode", shaderArc),
            ("Expansion2/Temp/future.tmp", tmpPkg),
            ("Expansion2/Docs/CHANGELOG.md", []),
            ("Expansion2/Encrypted/opaque.bin", opaqueBin));

        // Pre-seed a v1 checkpoint with a case-variant stale unsupported entry (NewHero_Tex.ubulk vs newhero_tex.ubulk)
        var cpDir = Path.Combine(outDir, "Library", "SilverPalace", "2.5.0.1", "Cache");
        Directory.CreateDirectory(cpDir);
        var staleCp = new PipelineCheckpoint { Build = "2.5.0.1", GameDir = _box.Game, Scope = ExtractScope.Full, ExtractorVersion = 1 };
        staleCp.UnsupportedItems["SilverPalace/Content/Expansion2/NewHero/NewHero_Tex.ubulk"] = new UnsupportedExtractionItem(
            "SilverPalace/Content/Expansion2/NewHero/NewHero_Tex.ubulk", "EngineAsset", "ubulk", 4,
            "0|4|pakchunk999-FutureExpansion-WindowsClient.pak", "Bulk mip/mesh streaming buffer", DateTimeOffset.UtcNow);
        staleCp.UnsupportedItems["SilverPalace/Content/Expansion2/RemovedInFuturePatch.uasset"] = new UnsupportedExtractionItem(
            "SilverPalace/Content/Expansion2/RemovedInFuturePatch.uasset", "EngineAsset", "uasset", 10,
            "0|10|old.pak", "Removed asset", DateTimeOffset.UtcNow);
        File.WriteAllText(Path.Combine(cpDir, "checkpoint.json"),
            System.Text.Json.JsonSerializer.Serialize(staleCp, new System.Text.Json.JsonSerializerOptions(System.Text.Json.JsonSerializerDefaults.Web)));

        var store = new SecureKeyStore(Path.Combine(_box.Root, "ks_future.dat"), new PassThroughKeyProtector());
        using var orch = new PipelineOrchestrator(_box.Root, store, _ => null, adapters: new FutureMockAdapters());
        await orch.StartAndWaitAsync(ExtractScope.Full);

        var st = orch.GetStatus();
        Assert.Equal("2.5.0.1", st.GameBuild);
        Assert.Equal(PipelineState.COMPLETED, st.State);
        Assert.NotNull(st.FileAccounting);
        var fa = st.FileAccounting!;
        Assert.Equal(18, fa.DiscoveredUniqueFiles);
        Assert.Equal(14, fa.ExtractedTotal);
        Assert.Equal(14, fa.VerifiedTotal);
        Assert.Equal(3, fa.SidecarLinkedTotal);
        Assert.Equal(1, fa.UnsupportedTotal);
        Assert.Equal(0, fa.FailedTotal);
        Assert.Equal(0, fa.PendingTotal);
        Assert.Equal(fa.DiscoveredUniqueFiles, fa.MountedExtractedTotal + fa.SidecarLinkedTotal + fa.UnsupportedTotal + fa.FailedTotal + fa.PendingTotal);

        // Stale case-variant and removed entries must be completely pruned
        var ws = orch.GetWorkspaceState();
        Assert.Single(ws.UnsupportedAssets!);
        Assert.Equal("SilverPalace/Content/Expansion2/Encrypted/opaque.bin", ws.UnsupportedAssets![0].SourcePath);

        // Incremental second run skips 100% of items with 0 queued
        await orch.StartAndWaitAsync(ExtractScope.Full);
        var st2 = orch.GetStatus();
        Assert.Equal(0, st2.FileAccounting!.QueuedLastRun);
        Assert.Equal(18, st2.AssetsSkippedUnchanged);
        Assert.Equal(14, st2.FileAccounting.ExtractedTotal);
        Assert.Equal(3, st2.FileAccounting.SidecarLinkedTotal);
        Assert.Equal(1, st2.FileAccounting.UnsupportedTotal);
    }

    private sealed class FutureMockBridge : IMediaConverterBridge
    {
        public bool IsTextureAsset(string path) => false;
        public bool IsModelAsset(string path) => false;
        public byte[] ConvertTexturePng(string path) => [];
        public byte[] ConvertModelGlb(string path) => [];
        public MediaUassetConversion? ConvertUasset(string path) =>
            new(true, "EngineAsset", "json", ".json", Encoding.UTF8.GetBytes("{\"class\":\"FutureCustomDataAsset\"}"));
        public MediaUassetConversion? ConvertUmap(string path) =>
            new(true, "Worlds", "json", ".json", Encoding.UTF8.GetBytes("{\"class\":\"FutureWorldMap\"}"));
    }

    private sealed class FutureMockAdapters : IPipelineHostAdapters
    {
        public IMediaConverterBridge? CreateMediaBridge(GameLibrary library, DeducerSettings settings) => new FutureMockBridge();
        public void OnLibraryReady(DeducerSettings settings, GameLibrary library) { }
    }
}

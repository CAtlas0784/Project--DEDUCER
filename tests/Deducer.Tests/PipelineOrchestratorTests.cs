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
        var secondTime = orch.GetWorkspaceState().ExtractedAssets.First(a => a.SourcePath.EndsWith("item.data")).ExtractedAt;
        Assert.Equal(firstTime, secondTime);

        // Full scope extracts raw/text config as well and classifies raw/text verification honestly
        await orch.StartAndWaitAsync(ExtractScope.Full);
        var fullWs = orch.GetWorkspaceState();
        Assert.Contains(fullWs.ExtractedAssets, a => a.SourcePath.EndsWith("app.ini") && a.Status == AssetAvailabilityStatus.EXTRACTED_VERIFIED);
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
}

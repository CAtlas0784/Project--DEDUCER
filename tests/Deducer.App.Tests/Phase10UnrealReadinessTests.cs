using System.Diagnostics;
using System.Text.Json;
using Deducer.Core.Archives;
using Deducer.Core.Config;
using Deducer.Core.Diagnostics;
using Deducer.Core.Engine;
using Deducer.Core.Security;
using Deducer.Media;
using Deducer.Media.Engine;

namespace Deducer.App.Tests;

public class Phase10UnrealReadinessTests
{
    private static string RepoRoot =>
        Path.GetFullPath(Path.Combine(AppContext.BaseDirectory, "..", "..", "..", "..", ".."));

    [Fact]
    public async Task Unreal_importer_passes_offline_mock_verification_for_master_materials_slots_sockets_and_capture()
    {
        var settingsPath = Path.Combine(RepoRoot, "config", "settings.json");
        if (!File.Exists(settingsPath)) return;
        var settings = DeducerSettings.Load(RepoRoot);
        if (string.IsNullOrEmpty(settings.GameDir) || !Directory.Exists(settings.GameDir)) return;

        var store = new SecureKeyStore();
        var disc = KeyDiscoveryService.DiscoverAll(RepoRoot, settings, store);
        var scan = ContainerScanner.Scan(settings.GameDir, disc);
        using var lib = GameLibrary.Open(settings.GameDir, scan.ValidatedKeys);
        var pkgs = new Packages(lib.Provider);
        var mats = new MaterialReader(pkgs);
        var worldReader = new WorldSceneReader(pkgs, mats);
        var vfxReader = new NiagaraVfxReader(pkgs, mats);
        var adapter = new UnrealAssetAdapter(pkgs, worldReader, mats, vfxReader);
        var ue = new UnrealRendererBackend(RepoRoot);

        var outDir = Path.Combine(RepoRoot, "output", "reports", "phase10_unreal");
        var huginDir = Path.Combine(outDir, "hugin");
        Directory.CreateDirectory(huginDir);

        var huginRoot = "SilverPalace/Content/ArtRes/CharRes/Hero/Hugin/Default/Role/Meshes/Combat/SK_HuginDefault_C_Body01.uasset";
        var huginScene = await adapter.BuildNormalizedSceneAsync(new AssetAdapterQuery(huginRoot, "character", BundleExportDir: huginDir));
        var huginRes = await ue.RenderSceneAsync(new RenderRequest(
            "p10_ue_hugin", huginScene, huginDir, Path.Combine(huginDir, "hugin_ue54.png")));
        Assert.NotNull(huginRes.BundleManifestPath);
        Assert.True(File.Exists(huginRes.BundleManifestPath));

        // Run offline mock-unreal verification harness against Hugin bundle
        var harness = Path.Combine(RepoRoot, "scripts", "test_ue54_importer_offline.py");
        var psi = new ProcessStartInfo("python", $"\"{harness}\" \"{huginRes.BundleManifestPath}\"")
        {
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            UseShellExecute = false,
            CreateNoWindow = true,
        };
        using var proc = Process.Start(psi)!;
        var stdout = await proc.StandardOutput.ReadToEndAsync();
        var stderr = await proc.StandardError.ReadToEndAsync();
        await proc.WaitForExitAsync();
        Assert.True(proc.ExitCode == 0, $"Offline UE5.4 harness failed: {stderr}\n{stdout}");

        using var doc = JsonDocument.Parse(stdout);
        Assert.True(doc.RootElement.GetProperty("masterMaterials").GetArrayLength() >= 4);
        Assert.True(doc.RootElement.GetProperty("meshMaterialSlotsBound").GetInt32() > 0);
        Assert.True(doc.RootElement.GetProperty("socketAttachments").GetInt32() >= 1);
        Assert.NotEqual("None", doc.RootElement.GetProperty("capture").GetProperty("captureMethod").GetString());

        // Verify live render remains honestly Blocked if UE 5.4 is not installed
        if (ue.ProbeRuntime().Availability != RendererAvailability.Available)
        {
            var blocked = await ue.RenderSceneAsync(new RenderRequest(
                "p10_ue_blocked", huginScene, huginDir, Path.Combine(huginDir, "blocked.png"),
                EngineOptions: new Dictionary<string, object?> { ["requireLiveRender"] = true }));
            Assert.False(blocked.Success);
            Assert.Equal("Blocked", blocked.Status);
        }
    }
}

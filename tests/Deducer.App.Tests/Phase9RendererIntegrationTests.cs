using Deducer.Core.Archives;
using Deducer.Core.Config;
using Deducer.Core.Diagnostics;
using Deducer.Core.Engine;
using Deducer.Core.Security;
using Deducer.Media;
using Deducer.Media.Engine;

namespace Deducer.App.Tests;

public class Phase9RendererIntegrationTests
{
    private static string RepoRoot =>
        Path.GetFullPath(Path.Combine(AppContext.BaseDirectory, "..", "..", "..", "..", ".."));

    [Fact]
    public void Settings_persist_unreal_and_render_defaults_in_isolated_root()
    {
        var tmpRoot = Path.Combine(Path.GetTempPath(), "deducer_p9_" + Guid.NewGuid().ToString("N")[..8]);
        Directory.CreateDirectory(Path.Combine(tmpRoot, "config"));
        try
        {
            var s = DeducerSettings.LoadOptional(tmpRoot);
            var updated = s.Update(new SettingsUpdate(
                UnrealEnginePath: @"C:\Custom\UE_5.4",
                UnrealProjectPath: @"C:\Custom\DeducerUe54Poc.uproject",
                PreferredRenderer: "blender-native-gpu",
                DefaultRenderWidth: 1600,
                DefaultRenderHeight: 900,
                DefaultRenderSamples: 32,
                RenderTimeoutSeconds: 300));

            Assert.Equal(@"C:\Custom\UE_5.4", updated.UnrealEnginePath);
            Assert.Equal(@"C:\Custom\DeducerUe54Poc.uproject", updated.UnrealProjectPath);
            Assert.Equal("blender-native-gpu", updated.PreferredRenderer);
            Assert.Equal(1600, updated.DefaultRenderWidth);
            Assert.Equal(900, updated.DefaultRenderHeight);
            Assert.Equal(32, updated.DefaultRenderSamples);
            Assert.Equal(300, updated.RenderTimeoutSeconds);

            var reloaded = DeducerSettings.LoadOptional(tmpRoot).View();
            Assert.Equal("blender-native-gpu", reloaded.PreferredRenderer);
            Assert.Equal(1600, reloaded.DefaultRenderWidth);
            Assert.Equal(300, reloaded.RenderTimeoutSeconds);
        }
        finally
        {
            try { Directory.Delete(tmpRoot, true); } catch { }
        }
    }

    [Fact]
    public async Task Registry_exposes_honest_availability_and_executes_both_backends_without_silent_fallback()
    {
        var settingsPath = Path.Combine(RepoRoot, "config", "settings.json");
        if (!File.Exists(settingsPath)) return;
        var settings = DeducerSettings.Load(RepoRoot);
        if (string.IsNullOrEmpty(settings.GameDir) || !Directory.Exists(settings.GameDir)) return;

        var store = new SecureKeyStore();
        var disc = KeyDiscoveryService.DiscoverAll(RepoRoot, settings, store);
        var scan = ContainerScanner.Scan(settings.GameDir, disc);
        using var lib = GameLibrary.Open(settings.GameDir, scan.ValidatedKeys);
        var media = new MediaService(lib.Provider, settings.CacheDir, settings.GameDir);

        var reg = media.CreateMultiEngineRegistry(RepoRoot, lib.Version, settings.GameDir, settings);
        var blenderDesc = reg.Backends.First(b => b.Id == "blender-native-gpu");
        var unrealDesc = reg.Backends.First(b => b.Id == "unreal-native");
        var unityDesc = reg.Backends.First(b => b.Id == "unity-native");

        Assert.Equal(RendererAvailability.Available, blenderDesc.Availability);
        Assert.NotEqual(RendererAvailability.MissingRuntime, unrealDesc.Availability);
        Assert.True(unityDesc.Availability is RendererAvailability.MissingRuntime or RendererAvailability.NotValidated);

        var outDir = Path.Combine(RepoRoot, "output", "reports", "phase9_integration");
        Directory.CreateDirectory(outDir);
        var huginRoot = "SilverPalace/Content/ArtRes/CharRes/Hero/Hugin/Default/Role/Meshes/Combat/SK_HuginDefault_C_Body01.uasset";
        var adapter = reg.GetAdapter("unreal-asset-adapter")!;
        var scene = await adapter.BuildNormalizedSceneAsync(new AssetAdapterQuery(huginRoot, "character", BundleExportDir: outDir));

        // 1. Unreal backend bundle export + explicit blocked error when live render required
        var ue = reg.GetRenderer("unreal-native")!;
        var ueBundle = await ue.RenderSceneAsync(new RenderRequest("p9_ue_bundle", scene, outDir, Path.Combine(outDir, "ue.png")));
        Assert.True(ueBundle.Success);
        Assert.True(File.Exists(ueBundle.BundleManifestPath));

        if (unrealDesc.Availability != RendererAvailability.Available)
        {
            var ueBlocked = await ue.RenderSceneAsync(new RenderRequest(
                "p9_ue_blocked", scene, outDir, Path.Combine(outDir, "ue_blocked.png"),
                EngineOptions: new Dictionary<string, object?> { ["requireLiveRender"] = true }));
            Assert.False(ueBlocked.Success);
            Assert.Equal("Blocked", ueBlocked.Status);
        }

        // 2. Blender backend live render via registry + ShutdownAsync check
        reg.SelectRenderer("blender-native-gpu");
        var bl = reg.GetRenderer(reg.ActiveRendererId)!;
        var outPng = Path.Combine(outDir, "p9_hugin_integrated.png");
        var blRes = await bl.RenderSceneAsync(new RenderRequest(
            "p9_blender", scene, outDir, outPng, 960, 720, 16, "eevee",
            EngineOptions: new Dictionary<string, object?> { ["gameProfile"] = "silver-palace" }));
        Assert.True(blRes.Success, blRes.Error);
        Assert.True(File.Exists(outPng));
        await bl.ShutdownAsync();
    }
}

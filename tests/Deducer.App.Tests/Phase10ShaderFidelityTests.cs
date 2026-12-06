using System.Text.Json;
using Deducer.Core.Archives;
using Deducer.Core.Config;
using Deducer.Core.Diagnostics;
using Deducer.Core.Engine;
using Deducer.Core.Security;
using Deducer.Media;
using Deducer.Media.Engine;

namespace Deducer.App.Tests;

public class Phase10ShaderFidelityTests
{
    private static string RepoRoot =>
        Path.GetFullPath(Path.Combine(AppContext.BaseDirectory, "..", "..", "..", "..", ".."));

    [Fact]
    public async Task Blender_profile_wires_texarray_colorcard_dirt_waterstain_sdf_aniso_and_opacitybrow()
    {
        var settingsPath = Path.Combine(RepoRoot, "config", "settings.json");
        if (!File.Exists(settingsPath)) return;
        var settings = DeducerSettings.Load(RepoRoot);
        if (string.IsNullOrEmpty(settings.GameDir) || !Directory.Exists(settings.GameDir)) return;

        var blenderBackend = new BlenderNativeRendererBackend(RepoRoot);
        if (blenderBackend.ProbeRuntime().Availability != RendererAvailability.Available) return;

        var store = new SecureKeyStore();
        var disc = KeyDiscoveryService.DiscoverAll(RepoRoot, settings, store);
        var scan = ContainerScanner.Scan(settings.GameDir, disc);
        using var lib = GameLibrary.Open(settings.GameDir, scan.ValidatedKeys);
        var pkgs = new Packages(lib.Provider);
        var mats = new MaterialReader(pkgs);
        var worldReader = new WorldSceneReader(pkgs, mats);
        var vfxReader = new NiagaraVfxReader(pkgs, mats);
        var adapter = new UnrealAssetAdapter(pkgs, worldReader, mats, vfxReader);

        var outDir = Path.Combine(RepoRoot, "output", "reports", "phase10_shader");
        var worldBundle = Path.Combine(outDir, "world_bundle");
        var charBundle = Path.Combine(outDir, "hugin_bundle");
        Directory.CreateDirectory(worldBundle);
        Directory.CreateDirectory(charBundle);

        // 1. World shader fidelity (TexArray multi-slice + ColorCard LUT + Dirt4LayerMask + WaterStain4LayerMask)
        var owMap = "SilverPalace/Content/Maps/WP/SP_OW_Main/SP_OW_Main.umap";
        var worldRes = WorldRegionBuilder.Build(worldReader, adapter, worldBundle, new WorldRegionRequest(
            owMap, RegionCenterMeters: [960f, 0f, 700f], HalfExtentMeters: 64f, MaxCells: 5, MaxNodes: 650, IncludePersistent: true));

        var worldPng = Path.Combine(outDir, "01_p10_world_shaders.png");
        var worldRender = await blenderBackend.RenderSceneAsync(new RenderRequest(
            "p10_world_shader", worldRes.Scene, worldBundle, worldPng, 1280, 720, 20, "eevee",
            EngineOptions: new Dictionary<string, object?>
            {
                ["gameProfile"] = "silver-palace-world",
                ["skyMode"] = "daytime",
                ["shots"] = new[] { new { preset = "world_detail", outputPath = worldPng, fovDeg = 42.0 } },
            }));
        Assert.True(worldRender.Success, worldRender.Error);

        var worldReportPath = Path.Combine(outDir, "01_p10_world_shaders_shader_report.json");
        Assert.True(File.Exists(worldReportPath));
        using var worldReportDoc = JsonDocument.Parse(File.ReadAllText(worldReportPath));
        var wCounts = worldReportDoc.RootElement.GetProperty("featureCounts");
        Assert.True(wCounts.GetProperty("texArrayReconstructed").GetInt32() > 0);
        Assert.True(wCounts.GetProperty("colorCardLutReconstructed").GetInt32() > 0);
        Assert.True(wCounts.GetProperty("dirtMaskReconstructed").GetInt32() > 0);
        var hasWaterStainTex = worldRes.Scene.Materials.Any(m =>
            m.ExtraTextures?.Keys.Any(k => k.Contains("WaterStain", StringComparison.OrdinalIgnoreCase)) == true);
        if (hasWaterStainTex)
            Assert.True(wCounts.GetProperty("waterStainMaskReconstructed").GetInt32() > 0);

        // 2. Character shader fidelity (Face _SDF + Hair AnisoMaskPS + FrontHair OpacityBrow approximation)
        var huginRoot = "SilverPalace/Content/ArtRes/CharRes/Hero/Hugin/Default/Role/Meshes/Combat/SK_HuginDefault_C_Body01.uasset";
        var huginScene = await adapter.BuildNormalizedSceneAsync(new AssetAdapterQuery(huginRoot, "character", BundleExportDir: charBundle));
        var huginPng = Path.Combine(outDir, "02_p10_hugin_shaders.png");
        var huginRender = await blenderBackend.RenderSceneAsync(new RenderRequest(
            "p10_hugin_shader", huginScene, charBundle, huginPng, 960, 720, 20, "eevee",
            EngineOptions: new Dictionary<string, object?>
            {
                ["gameProfile"] = "silver-palace",
                ["shots"] = new[] { new { preset = "face_closeup", outputPath = huginPng, fovDeg = 35.0 } },
            }));
        Assert.True(huginRender.Success, huginRender.Error);

        var charReportPath = Path.Combine(outDir, "02_p10_hugin_shaders_shader_report.json");
        Assert.True(File.Exists(charReportPath));
        using var charReportDoc = JsonDocument.Parse(File.ReadAllText(charReportPath));
        var cCounts = charReportDoc.RootElement.GetProperty("featureCounts");
        Assert.True(cCounts.GetProperty("faceSdfReconstructed").GetInt32() > 0);
        Assert.True(cCounts.GetProperty("anisoMaskReconstructed").GetInt32() > 0);
        Assert.True(cCounts.GetProperty("opacityBrowApproximated").GetInt32() > 0);
    }
}

using System.Text.Json;
using Deducer.Core.Archives;
using Deducer.Core.Config;
using Deducer.Core.Diagnostics;
using Deducer.Core.Engine;
using Deducer.Core.Security;
using Deducer.Media;
using Deducer.Media.Engine;

namespace Deducer.App.Tests;

public class Phase6RendererComparisonTests
{
    private static string RepoRoot =>
        Path.GetFullPath(Path.Combine(AppContext.BaseDirectory, "..", "..", "..", "..", ".."));

    [Fact]
    public async Task Controlled_ab_comparison_captures_identical_camera_metrics_for_hugin_and_world()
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

        var outDir = Path.Combine(RepoRoot, "output", "reports", "phase6_ab_comparison");
        var huginBundle = Path.Combine(outDir, "hugin_bundle");
        var worldBundle = Path.Combine(outDir, "world_bundle");
        Directory.CreateDirectory(huginBundle);
        Directory.CreateDirectory(worldBundle);

        var huginRoot = "SilverPalace/Content/ArtRes/CharRes/Hero/Hugin/Default/Role/Meshes/Combat/SK_HuginDefault_C_Body01.uasset";
        var huginScene = await adapter.BuildNormalizedSceneAsync(new AssetAdapterQuery(huginRoot, "character", BundleExportDir: huginBundle));

        var huginBase = await blenderBackend.RenderSceneAsync(new RenderRequest(
            "p6_hugin_base", huginScene, huginBundle, Path.Combine(outDir, "hugin_a_baseline_front.png"), 960, 720, 20, "eevee",
            EngineOptions: new Dictionary<string, object?>
            {
                ["gameProfile"] = "principled_baseline",
                ["shots"] = new[]
                {
                    new { preset = "front", outputPath = Path.Combine(outDir, "hugin_a_baseline_front.png"), fovDeg = 38.0 },
                    new { preset = "hair_closeup", outputPath = Path.Combine(outDir, "hugin_a_baseline_hair.png"), fovDeg = 36.0 },
                }
            }));
        Assert.True(huginBase.Success, huginBase.Error);

        var huginToon = await blenderBackend.RenderSceneAsync(new RenderRequest(
            "p6_hugin_toon", huginScene, huginBundle, Path.Combine(outDir, "hugin_b_semantic_front.png"), 960, 720, 20, "eevee",
            EngineOptions: new Dictionary<string, object?>
            {
                ["gameProfile"] = "silver-palace",
                ["shots"] = new[]
                {
                    new { preset = "front", outputPath = Path.Combine(outDir, "hugin_b_semantic_front.png"), fovDeg = 38.0 },
                    new { preset = "hair_closeup", outputPath = Path.Combine(outDir, "hugin_b_semantic_hair.png"), fovDeg = 36.0 },
                }
            }));
        Assert.True(huginToon.Success, huginToon.Error);

        var owMap = "SilverPalace/Content/Maps/WP/SP_OW_Main/SP_OW_Main.umap";
        var worldRes = WorldRegionBuilder.Build(worldReader, adapter, worldBundle, new WorldRegionRequest(
            owMap, HalfExtentMeters: 64f, MaxCells: 5, MaxNodes: 650, IncludePersistent: true));

        var worldBase = await blenderBackend.RenderSceneAsync(new RenderRequest(
            "p6_world_base", worldRes.Scene, worldBundle, Path.Combine(outDir, "world_a_baseline_iso.png"), 1280, 720, 20, "eevee",
            EngineOptions: new Dictionary<string, object?>
            {
                ["gameProfile"] = "principled_baseline",
                ["shots"] = new[]
                {
                    new { preset = "world_isometric", outputPath = Path.Combine(outDir, "world_a_baseline_iso.png"), fovDeg = 46.0 },
                    new { preset = "world_street", outputPath = Path.Combine(outDir, "world_a_baseline_street.png"), fovDeg = 52.0 },
                }
            }));
        Assert.True(worldBase.Success, worldBase.Error);

        var worldSp = await blenderBackend.RenderSceneAsync(new RenderRequest(
            "p6_world_sp", worldRes.Scene, worldBundle, Path.Combine(outDir, "world_b_semantic_iso.png"), 1280, 720, 20, "eevee",
            EngineOptions: new Dictionary<string, object?>
            {
                ["gameProfile"] = "silver-palace-world",
                ["skyMode"] = "daytime",
                ["shots"] = new[]
                {
                    new { preset = "world_isometric", outputPath = Path.Combine(outDir, "world_b_semantic_iso.png"), fovDeg = 46.0 },
                    new { preset = "world_street", outputPath = Path.Combine(outDir, "world_b_semantic_street.png"), fovDeg = 52.0 },
                }
            }));
        Assert.True(worldSp.Success, worldSp.Error);

        File.WriteAllText(Path.Combine(outDir, "comparison_metrics.json"), JsonSerializer.Serialize(new
        {
            huginBaseline = new { huginBase.DurationSeconds, huginBase.PeakMemoryBytes, huginBase.TrianglesRendered },
            huginSemantic = new { huginToon.DurationSeconds, huginToon.PeakMemoryBytes, huginToon.TrianglesRendered },
            worldBaseline = new { worldBase.DurationSeconds, worldBase.PeakMemoryBytes, worldBase.TrianglesRendered, instances = worldRes.Diagnostics.TotalInstances },
            worldSemantic = new { worldSp.DurationSeconds, worldSp.PeakMemoryBytes, worldSp.TrianglesRendered, instances = worldRes.Diagnostics.TotalInstances },
        }, new JsonSerializerOptions { WriteIndented = true }));
    }
}

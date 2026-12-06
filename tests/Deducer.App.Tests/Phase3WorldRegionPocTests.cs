using System.Text.Json;
using Deducer.Core.Archives;
using Deducer.Core.Config;
using Deducer.Core.Diagnostics;
using Deducer.Core.Engine;
using Deducer.Core.Security;
using Deducer.Media;
using Deducer.Media.Engine;

namespace Deducer.App.Tests;

public class Phase3WorldRegionPocTests
{
    private static string RepoRoot =>
        Path.GetFullPath(Path.Combine(AppContext.BaseDirectory, "..", "..", "..", "..", ".."));

    [Fact]
    public async Task Bounded_world_region_poc_reconstructs_and_renders_with_instancing()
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

        var outDir = Path.Combine(RepoRoot, "output", "reports", "phase3_world_region_poc");
        var bundleDir = Path.Combine(outDir, "bundle");
        Directory.CreateDirectory(bundleDir);

        var owMap = "SilverPalace/Content/Maps/WP/SP_OW_Main/SP_OW_Main.umap";
        var res = WorldRegionBuilder.Build(worldReader, adapter, bundleDir, new WorldRegionRequest(
            owMap,
            RegionCenterMeters: null, // uses SP_OW_Main RecommendedFocus [960, 0, 700]
            HalfExtentMeters: 64f,
            MaxCells: 5,
            MaxNodes: 650,
            IncludePersistent: true));

        File.WriteAllText(Path.Combine(outDir, "world_region_diagnostics.json"),
            JsonSerializer.Serialize(res.Diagnostics, new JsonSerializerOptions { WriteIndented = true }));

        Assert.True(res.Diagnostics.CellsLoaded >= 3);
        Assert.True(res.Diagnostics.UniqueMeshes >= 50);
        Assert.True(res.Diagnostics.TotalInstances >= 500);
        Assert.True(res.Scene.Nodes.Count >= 100);

        var isoPng = Path.Combine(outDir, "01_region_overview_isometric.png");
        var streetPng = Path.Combine(outDir, "02_region_street_level.png");
        var detailPng = Path.Combine(outDir, "03_region_detail_closeup.png");

        var render = await blenderBackend.RenderSceneAsync(new RenderRequest(
            "phase3_world_region", res.Scene, bundleDir, isoPng, 1280, 720, 24, "eevee",
            EngineOptions: new Dictionary<string, object?>
            {
                ["gameProfile"] = "silver-palace-world",
                ["skyMode"] = "daytime",
                ["shots"] = new object[]
                {
                    new { preset = "world_isometric", outputPath = isoPng, fovDeg = 46.0 },
                    new { preset = "world_street", outputPath = streetPng, fovDeg = 52.0 },
                    new { preset = "world_detail", outputPath = detailPng, fovDeg = 42.0 },
                }
            }));

        Assert.True(render.Success, render.Error);
        Assert.True(File.Exists(isoPng));
        Assert.True(File.Exists(streetPng));
        Assert.True(File.Exists(detailPng));
    }
}

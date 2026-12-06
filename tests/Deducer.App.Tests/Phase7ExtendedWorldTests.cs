using System.Text.Json;
using Deducer.Core.Archives;
using Deducer.Core.Config;
using Deducer.Core.Diagnostics;
using Deducer.Core.Engine;
using Deducer.Core.Security;
using Deducer.Media;
using Deducer.Media.Engine;

namespace Deducer.App.Tests;

public class Phase7ExtendedWorldTests
{
    private static string RepoRoot =>
        Path.GetFullPath(Path.Combine(AppContext.BaseDirectory, "..", "..", "..", "..", ".."));

    [Fact]
    public async Task Extended_ring_world_reconstruction_renders_continuous_district()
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

        var outDir = Path.Combine(RepoRoot, "output", "reports", "phase7_extended_world");
        var bundleDir = Path.Combine(outDir, "bundle");
        Directory.CreateDirectory(bundleDir);

        var owMap = "SilverPalace/Content/Maps/WP/SP_OW_Main/SP_OW_Main.umap";
        var res = WorldRegionBuilder.Build(worldReader, adapter, bundleDir, new WorldRegionRequest(
            owMap,
            RegionCenterMeters: null,
            HalfExtentMeters: 48f,
            MaxCells: 14,
            MaxNodes: 1200,
            IncludePersistent: true,
            RingCount: 2,
            RingStepMeters: 48f,
            IncludeLandscape: true));

        Assert.True(res.Diagnostics.RingsProcessed == 3);
        Assert.True(res.Diagnostics.CellsLoaded >= 10, $"Expected >=10 cells across 2 rings, got {res.Diagnostics.CellsLoaded}");
        Assert.True(res.Diagnostics.TotalInstances >= 3000, $"Expected >=3000 instances, got {res.Diagnostics.TotalInstances}");
        Assert.NotNull(res.Diagnostics.MissingDependencies);

        var widePng = Path.Combine(outDir, "01_ring2_wide_overview.png");
        var isoPng = Path.Combine(outDir, "02_ring2_isometric.png");
        var streetPng = Path.Combine(outDir, "03_ring2_street_level.png");
        var detailPng = Path.Combine(outDir, "04_ring2_detail_closeup.png");

        var render = await blenderBackend.RenderSceneAsync(new RenderRequest(
            "phase7_extended_world", res.Scene, bundleDir, widePng, 1280, 720, 20, "eevee",
            EngineOptions: new Dictionary<string, object?>
            {
                ["gameProfile"] = "silver-palace-world",
                ["skyMode"] = "daytime",
                ["shots"] = new object[]
                {
                    new { preset = "world_isometric", outputPath = widePng, fovDeg = 52.0 },
                    new { preset = "world_isometric", outputPath = isoPng, fovDeg = 42.0 },
                    new { preset = "world_street", outputPath = streetPng, fovDeg = 52.0 },
                    new { preset = "world_detail", outputPath = detailPng, fovDeg = 42.0 },
                }
            }));

        Assert.True(render.Success, render.Error);
        File.WriteAllText(Path.Combine(outDir, "extended_world_diagnostics.json"),
            JsonSerializer.Serialize(new
            {
                res.Diagnostics,
                render.DurationSeconds,
                render.PeakMemoryBytes,
                render.TrianglesRendered,
            }, new JsonSerializerOptions { WriteIndented = true }));
    }
}

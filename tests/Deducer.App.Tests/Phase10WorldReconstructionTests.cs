using System.Text.Json;
using Deducer.Core.Archives;
using Deducer.Core.Config;
using Deducer.Core.Diagnostics;
using Deducer.Core.Engine;
using Deducer.Core.Security;
using Deducer.Media;
using Deducer.Media.Engine;

namespace Deducer.App.Tests;

public class Phase10WorldReconstructionTests
{
    private static string RepoRoot =>
        Path.GetFullPath(Path.Combine(AppContext.BaseDirectory, "..", "..", "..", "..", ".."));

    [Fact]
    public async Task Multi_ring_world_populates_all_3_rings_and_recovers_embedded_roads_and_landscape()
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

        var outDir = Path.Combine(RepoRoot, "output", "reports", "phase10_world");
        var bundleDir = Path.Combine(outDir, "bundle");
        Directory.CreateDirectory(bundleDir);

        var owMap = "SilverPalace/Content/Maps/WP/SP_OW_Main/SP_OW_Main.umap";
        var overview = worldReader.ReadOverview(owMap);

        // Scan SP_OW_Main for Landscape / Terrain cells across all grids
        var landscapeGridCells = overview.Cells
            .Where(c => !c.IsHlod && c.State == "readable" && !string.IsNullOrWhiteSpace(c.PackagePath) &&
                        (c.GridName.Contains("Landscape", StringComparison.OrdinalIgnoreCase) ||
                         c.Name.Contains("Landscape", StringComparison.OrdinalIgnoreCase)))
            .Take(8)
            .Select(c => new { c.Name, c.GridName, c.PackagePath, c.Center })
            .ToArray();

        // 1. Multi-ring reconstruction around [960, 0, 700] with per-ring caps so Ring 0, 1, 2 all populate
        var res = WorldRegionBuilder.Build(worldReader, adapter, bundleDir, new WorldRegionRequest(
            owMap,
            RegionCenterMeters: [960f, 0f, 700f],
            HalfExtentMeters: 32f,
            MaxCells: 12,
            MaxNodes: 1500,
            IncludePersistent: true,
            RingCount: 2,
            RingStepMeters: 48f,
            IncludeLandscape: true,
            MaxCellsPerRing: 4,
            MaxNodesPerRing: 500));

        Assert.Equal(3, res.Diagnostics.RingsProcessed);
        Assert.NotNull(res.Diagnostics.CellsPerRing);
        Assert.Equal(3, res.Diagnostics.CellsPerRing!.Count);
        Assert.True(res.Diagnostics.CellsPerRing[0] > 0, "Ring 0 must load >= 1 cell");
        Assert.True(res.Diagnostics.CellsPerRing[1] > 0, "Ring 1 must load >= 1 cell");
        Assert.True(res.Diagnostics.CellsPerRing[2] > 0, "Ring 2 must load >= 1 cell");
        Assert.True(res.Diagnostics.EmbeddedGroundAndRoadMeshesLoaded > 0,
            $"Expected embedded road/ground GLBs > 0, got {res.Diagnostics.EmbeddedGroundAndRoadMeshesLoaded}");
        Assert.NotNull(res.Diagnostics.MissingDependencySummary);

        // 2. Verify UnrealAssetAdapter.BuildNormalizedSceneAsync delegates world queries to WorldRegionBuilder
        var adapterScene = await adapter.BuildNormalizedSceneAsync(new AssetAdapterQuery(
            owMap, "world", MaxNodes: 600, BundleExportDir: null,
            RegionCenterMeters: [960f, 0f, 700f], HalfExtentMeters: 32f, MaxCells: 6, RingCount: 2, RingStepMeters: 48f));
        Assert.True(adapterScene.EngineExtensions?.ContainsKey("cellsPerRing") == true);

        // 3. Render multi-ring world with recovered embedded roads/sidewalks/ground
        var widePng = Path.Combine(outDir, "01_p10_world_overview.png");
        var streetPng = Path.Combine(outDir, "02_p10_world_street.png");
        var detailPng = Path.Combine(outDir, "03_p10_world_detail.png");

        var render = await blenderBackend.RenderSceneAsync(new RenderRequest(
            "phase10_world", res.Scene, bundleDir, widePng, 1280, 720, 20, "eevee",
            EngineOptions: new Dictionary<string, object?>
            {
                ["gameProfile"] = "silver-palace-world",
                ["skyMode"] = "daytime",
                ["shots"] = new object[]
                {
                    new { preset = "world_isometric", outputPath = widePng, fovDeg = 48.0 },
                    new { preset = "world_street", outputPath = streetPng, fovDeg = 52.0 },
                    new { preset = "world_detail", outputPath = detailPng, fovDeg = 42.0 },
                }
            }));

        Assert.True(render.Success, render.Error);
        Assert.True(File.Exists(widePng));
        Assert.True(File.Exists(streetPng));
        Assert.True(File.Exists(detailPng));

        File.WriteAllText(Path.Combine(outDir, "phase10_world_diagnostics.json"),
            JsonSerializer.Serialize(new
            {
                overviewHasLandscape = overview.HasLandscape,
                grids = overview.Grids,
                landscapeGridCellsFound = landscapeGridCells.Length,
                landscapeGridCells,
                res.Diagnostics,
                renderDurationSeconds = render.DurationSeconds,
                renderTriangles = render.TrianglesRendered,
            }, new JsonSerializerOptions { WriteIndented = true }));
    }
}

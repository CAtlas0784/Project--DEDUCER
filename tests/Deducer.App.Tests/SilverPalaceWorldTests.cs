using Deducer.Core.Archives;
using Deducer.Core.Config;
using Deducer.Core.Diagnostics;
using Deducer.Core.Security;
using Deducer.Media;

namespace Deducer.App.Tests;

public class SilverPalaceWorldTests
{
    private static (GameLibrary Lib, Packages Pkgs, WorldSceneReader Reader)? TryOpenLive()
    {
        var root = Path.GetFullPath(Path.Combine(AppContext.BaseDirectory, "..", "..", "..", "..", ".."));
        if (!File.Exists(Path.Combine(root, "config", "settings.json")))
            return null;

        var settings = DeducerSettings.Load(root);
        if (string.IsNullOrEmpty(settings.GameDir) || !Directory.Exists(settings.GameDir))
            return null;

        var store = new SecureKeyStore();
        var disc = KeyDiscoveryService.DiscoverAll(root, settings, store);
        var scan = ContainerScanner.Scan(settings.GameDir, disc);
        var lib = GameLibrary.Open(settings.GameDir, scan.ValidatedKeys);
        var pkgs = new Packages(lib.Provider);
        var mats = new MaterialReader(pkgs);
        var reader = new WorldSceneReader(pkgs, mats);
        return (lib, pkgs, reader);
    }

    [Fact]
    public void WorldSceneReader_reconstructs_open_world_fastgeo_and_streaming_levels_from_live_vfs()
    {
        var live = TryOpenLive();
        if (live == null) return; // Skip cleanly in environments without Silver Palace install

        using var lib = live.Value.Lib;
        var reader = live.Value.Reader;

        var maps = reader.BuildMapCatalog();
        Assert.True(maps.Count > 5000);
        Assert.Contains(maps, m => m.Category == "Open World" && m.Path.EndsWith("SP_OW_Main.umap", StringComparison.OrdinalIgnoreCase));
        Assert.Contains(maps, m => m.Category == "Interiors");

        // 1. Open World persistent root + WorldPartition cells + LevelInstances
        var owOverview = reader.ReadOverview("SilverPalace/Content/Maps/WP/SP_OW_Main/SP_OW_Main.umap");
        Assert.True(owOverview.HasWorldPartition);
        Assert.True(owOverview.Cells.Count > 17_000);
        Assert.True(owOverview.StreamingLevels.Count >= 30);

        // 2. Generated WP Cell with USPFastGeoContainer StaticMeshComponents
        var cell1 = reader.ReadPage("SilverPalace/Content/Maps/WP/SP_OW_Main/SP_OW_Main/_Generated_/DKH2BT6E5AF75S11KRMFUX4T7.umap", 0, 500);
        Assert.True(cell1.HasFastGeoContainer);
        Assert.True(cell1.Renderables.Count >= 4);
        Assert.Contains(cell1.Renderables, r => r.SourceTag == "FastGeo" && r.MeshId != null);

        // 3. Generated WP Cell with USPFastGeoContainer StaticMesh + InstancedStaticMeshComponents
        var cell2 = reader.ReadPage("SilverPalace/Content/Maps/WP/SP_OW_Main/SP_OW_Main/_Generated_/9SMR5C2VM2IA6VO5774GSIJ9N.umap", 0, 500);
        Assert.True(cell2.HasFastGeoContainer);
        Assert.True(cell2.TotalInstances > 0);
        Assert.Contains(cell2.Renderables, r => r.InstanceCount > 0 && r.InstanceTransforms is { Length: > 0 });

        // 4. Interior map with StreamingLevels
        var intOverview = reader.ReadOverview("SilverPalace/Content/ArtRes/MindPalace/Level/MindPalace_Int02.umap");
        Assert.True(intOverview.StreamingLevels.Count >= 35);
    }
}

using System.Text.Json;
using Deducer.Core.Archives;
using Deducer.Core.Config;
using Deducer.Core.Diagnostics;
using Deducer.Core.Engine;
using Deducer.Core.Security;
using Deducer.Media;
using Deducer.Media.Engine;

namespace Deducer.App.Tests;

public class Phase5UnrealBackendPocTests
{
    private static string RepoRoot =>
        Path.GetFullPath(Path.Combine(AppContext.BaseDirectory, "..", "..", "..", "..", ".."));

    private static string OutputRoot(DeducerSettings settings) =>
        !string.IsNullOrWhiteSpace(settings.OutputDir) ? settings.OutputDir : Path.Combine(RepoRoot, "output");

    [Fact]
    public async Task Unreal_backend_poc_tests_a_through_e_validate_interchange_and_blocked_status()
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

        var ueBackend = new UnrealRendererBackend(RepoRoot);
        var probe = ueBackend.ProbeRuntime();
        Assert.Equal("unreal-native", probe.Id);
        Assert.True(File.Exists(Path.Combine(RepoRoot, "unreal_poc", "DeducerUe54Poc", "DeducerUe54Poc.uproject")));
        Assert.True(File.Exists(Path.Combine(RepoRoot, "scripts", "ue54_scene_importer.py")));

        var outDir = Path.Combine(OutputRoot(settings), "reports", "phase5_unreal_poc");
        Directory.CreateDirectory(outDir);

        // Test A: Hugin Character Bundle (with front bangs + 6 deterministic cameras)
        var huginDir = Path.Combine(outDir, "test_a_hugin");
        Directory.CreateDirectory(huginDir);
        var huginRoot = "SilverPalace/Content/ArtRes/CharRes/Hero/Hugin/Default/Role/Meshes/Combat/SK_HuginDefault_C_Body01.uasset";
        var huginScene = await adapter.BuildNormalizedSceneAsync(new AssetAdapterQuery(huginRoot, "character", BundleExportDir: huginDir));
        var huginShots = new[]
        {
            new { name = "front", preset = "front", fovDeg = 38.0 },
            new { name = "3quarter", preset = "3quarter", fovDeg = 38.0 },
            new { name = "side", preset = "side", fovDeg = 38.0 },
            new { name = "back", preset = "back", fovDeg = 38.0 },
            new { name = "face_closeup", preset = "face_closeup", fovDeg = 35.0 },
            new { name = "hair_closeup", preset = "hair_closeup", fovDeg = 36.0 },
        };
        var resA = await ueBackend.RenderSceneAsync(new RenderRequest(
            "test_a_hugin", huginScene, huginDir, Path.Combine(huginDir, "hugin_ue54.png"),
            EngineOptions: new Dictionary<string, object?> { ["shots"] = huginShots }));
        Assert.True(resA.Success);
        Assert.True(File.Exists(resA.BundleManifestPath));
        Assert.True(File.Exists(Path.Combine(Path.GetDirectoryName(resA.BundleManifestPath!)!, "reconstruct_in_ue54.py")));
        foreach (var g in huginScene.Geometries.Where(g => g.GlbAssetPath != null))
            Assert.True(File.Exists(Path.Combine(huginDir, g.GlbAssetPath!)), $"Missing GLB {g.GlbAssetPath}");

        // Test B: 5-cell World Region Bundle
        var worldDir = Path.Combine(outDir, "test_b_world");
        Directory.CreateDirectory(worldDir);
        var owMap = "SilverPalace/Content/Maps/WP/SP_OW_Main/SP_OW_Main.umap";
        var worldRes = WorldRegionBuilder.Build(worldReader, adapter, worldDir, new WorldRegionRequest(
            owMap, HalfExtentMeters: 64f, MaxCells: 5, MaxNodes: 650, IncludePersistent: true));
        var resB = await ueBackend.RenderSceneAsync(new RenderRequest(
            "test_b_world", worldRes.Scene, worldDir, Path.Combine(worldDir, "world_ue54.png")));
        Assert.True(resB.Success);
        Assert.True(File.Exists(resB.BundleManifestPath));

        // Test C: Repeated Asset Instancing preserved (no mesh duplication)
        var instNode = worldRes.Scene.Nodes.FirstOrDefault(n => (n.InstanceTransforms?.Count ?? 0) > 5);
        Assert.NotNull(instNode);
        Assert.Single(worldRes.Scene.Geometries, g => g.MeshId.Equals(instNode!.MeshId, StringComparison.OrdinalIgnoreCase));

        // Test D: Multi-material validation (frontHair, hair, characterFace, characterSkin, characterEye, characterToon, world PBR)
        Assert.Contains(huginScene.Materials, m => m.SemanticClass == "frontHair" && m.DoubleSided);
        Assert.Contains(huginScene.Materials, m => m.SemanticClass == "hair" && m.DoubleSided);
        Assert.Contains(huginScene.Materials, m => m.SemanticClass == "characterFace");
        Assert.Contains(huginScene.Materials, m => m.SemanticClass == "characterSkin");
        Assert.Contains(huginScene.Materials, m => m.SemanticClass == "characterEye");
        Assert.Contains(huginScene.Materials, m => m.SemanticClass == "characterToon");
        Assert.Contains(worldRes.Scene.Materials, m => m.BaseColorTexture != null && m.NormalTexture != null);

        // Test E: Stability (repeat export + strict requireLiveRender honest Blocked check)
        var resA2 = await ueBackend.RenderSceneAsync(new RenderRequest(
            "test_a_hugin", huginScene, huginDir, Path.Combine(huginDir, "hugin_ue54.png"),
            EngineOptions: new Dictionary<string, object?> { ["shots"] = huginShots }));
        Assert.True(resA2.Success);
        using var mDoc = JsonDocument.Parse(File.ReadAllText(resA2.BundleManifestPath!));
        Assert.Equal("deducer.ue54.bundle.v2", mDoc.RootElement.GetProperty("schema").GetString());
        Assert.Equal(huginScene.Nodes.Count, mDoc.RootElement.GetProperty("nodeCount").GetInt32());

        if (probe.Availability != RendererAvailability.Available)
        {
            var blocked = await ueBackend.RenderSceneAsync(new RenderRequest(
                "test_e_blocked", huginScene, huginDir, Path.Combine(huginDir, "blocked.png"),
                EngineOptions: new Dictionary<string, object?> { ["requireLiveRender"] = true }));
            Assert.False(blocked.Success);
            Assert.Equal("Blocked", blocked.Status);
            Assert.Null(blocked.OutputImagePath);
        }

        File.WriteAllText(Path.Combine(outDir, "phase5_poc_summary.json"), JsonSerializer.Serialize(new
        {
            ueAvailability = probe.Availability.ToString(),
            huginNodes = huginScene.Nodes.Count,
            huginGeometries = huginScene.Geometries.Count,
            huginMaterials = huginScene.Materials.Count,
            worldNodes = worldRes.Scene.Nodes.Count,
            worldGeometries = worldRes.Scene.Geometries.Count,
            worldInstances = worldRes.Diagnostics.TotalInstances,
            repeatedAssetSample = new { instNode!.Name, instNode.MeshId, instanceCount = instNode.InstanceTransforms!.Count },
        }, new JsonSerializerOptions { WriteIndented = true }));
    }

    [Fact]
    public async Task Cut014_sequence_live_ue54_render_exports_characters_camera_vfx_and_saved_umap()
    {
        var settingsPath = Path.Combine(RepoRoot, "config", "settings.json");
        if (!File.Exists(settingsPath)) return;
        var settings = DeducerSettings.Load(RepoRoot);
        if (string.IsNullOrEmpty(settings.GameDir) || !Directory.Exists(settings.GameDir)) return;

        var ueBackend = new UnrealRendererBackend(RepoRoot, () => settings.UnrealEnginePath, () => settings.UnrealProjectPath, () => 480);
        if (ueBackend.ProbeRuntime().Availability != RendererAvailability.Available) return;

        var store = new SecureKeyStore();
        var disc = KeyDiscoveryService.DiscoverAll(RepoRoot, settings, store);
        var scan = ContainerScanner.Scan(settings.GameDir, disc);
        using var lib = GameLibrary.Open(settings.GameDir, scan.ValidatedKeys);
        var media = new MediaService(lib.Provider, settings.CacheDir, settings.GameDir);
        var reg = media.CreateMultiEngineRegistry(RepoRoot, lib.Version, settings.GameDir, settings);
        var adapter = reg.GetAdapter("unreal-asset-adapter")!;

        var cut014 = "SilverPalace/Content/ArtRes/SeqRes/Chapter000/Act001/Sec001/Cut014_H/MainSEQ/Chapter000_Act001_Sec001_Cut014_H_MAINSEQ.uasset";
        var outDir = Path.Combine(OutputRoot(settings), "reports", "phase5_unreal_poc", "test_cut014");
        Directory.CreateDirectory(outDir);

        var scene = await adapter.BuildNormalizedSceneAsync(new AssetAdapterQuery(
            cut014, "sequence", MaxNodes: 400, BundleExportDir: outDir, EvalTimeSeconds: 28.36f,
            VideoStartSeconds: 27.6f, VideoEndSeconds: 31.6f, VideoFps: 15f));

        Assert.True(scene.Cameras.Count >= 1, $"Expected >=1 camera in Cut014, got {scene.Cameras.Count}");
        Assert.True(scene.VfxSystems.Count >= 1, $"Expected >=1 VFX system in Cut014, got {scene.VfxSystems.Count}");
        Assert.True(scene.Nodes.Count(n => n.Layer == "sequence") > 0, "Expected sequence actor/character nodes > 0");
        Assert.True(scene.Nodes.Count(n => n.Layer != "sequence") <= 700, "Expected background world nodes <= 700");

        var pngOut = Path.Combine(outDir, "render.png");
        var res = await ueBackend.RenderSceneAsync(new RenderRequest(
            "test_cut014", scene, outDir, pngOut, 1280, 720, 15,
            EngineOptions: new Dictionary<string, object?> { ["requireLiveRender"] = true, ["renderVideo"] = true }));

        Assert.True(res.Success, res.Error);
        Assert.True(File.Exists(pngOut) && new FileInfo(pngOut).Length > 1024, $"Missing or empty render.png at {pngOut}");
        var mp4Out = Path.Combine(outDir, "render.mp4");
        Assert.True(File.Exists(mp4Out) && new FileInfo(mp4Out).Length > 200_000, $"Missing or small render.mp4 at {mp4Out}");
        var umapDisk = Path.Combine(RepoRoot, "unreal_poc", "DeducerUe54Poc", "Content", "DeducerImport", "Maps", "DeducerScene_test_cut014.umap");
        Assert.True(File.Exists(umapDisk) && new FileInfo(umapDisk).Length > 1024, $"Missing saved .umap at {umapDisk}");
    }

    [Fact]
    public async Task Cut018_sequence_live_ue54_video_render_produces_clean_frames_and_mp4()
    {
        var settingsPath = Path.Combine(RepoRoot, "config", "settings.json");
        if (!File.Exists(settingsPath)) return;
        var settings = DeducerSettings.Load(RepoRoot);
        if (string.IsNullOrEmpty(settings.GameDir) || !Directory.Exists(settings.GameDir)) return;

        var ueBackend = new UnrealRendererBackend(RepoRoot, () => settings.UnrealEnginePath, () => settings.UnrealProjectPath, () => 480);
        if (ueBackend.ProbeRuntime().Availability != RendererAvailability.Available) return;

        var store = new SecureKeyStore();
        var disc = KeyDiscoveryService.DiscoverAll(RepoRoot, settings, store);
        var scan = ContainerScanner.Scan(settings.GameDir, disc);
        using var lib = GameLibrary.Open(settings.GameDir, scan.ValidatedKeys);
        var media = new MediaService(lib.Provider, settings.CacheDir, settings.GameDir);
        var reg = media.CreateMultiEngineRegistry(RepoRoot, lib.Version, settings.GameDir, settings);
        var adapter = reg.GetAdapter("unreal-asset-adapter")!;

        var cut018 = "SilverPalace/Content/ArtRes/SeqRes/Chapter000/Act001/Sec001/Cut018_H/MainSEQ/Chapter000_Act001_Sec001_Cut018_H_MAINSEQ.uasset";
        var outDir = Path.Combine(OutputRoot(settings), "reports", "phase5_unreal_poc", "test_cut018");
        Directory.CreateDirectory(outDir);

        var scene = await adapter.BuildNormalizedSceneAsync(new AssetAdapterQuery(
            cut018, "sequence", MaxNodes: 400, BundleExportDir: outDir,
            EvalTimeSeconds: 37.5f, VideoStartSeconds: 36.5f, VideoEndSeconds: 38.4f, VideoFps: 12f));

        Assert.True(scene.Cameras.Count >= 1, $"Expected >=1 camera in Cut018, got {scene.Cameras.Count}");
        Assert.True(scene.Nodes.Count(n => n.Layer == "sequence") > 0, "Expected sequence nodes > 0 in Cut018");
        Assert.DoesNotContain(scene.Nodes, n => n.Name.Contains("Monocular", StringComparison.OrdinalIgnoreCase) && n.Name.Contains("Vase", StringComparison.OrdinalIgnoreCase));

        var pngOut = Path.Combine(outDir, "render.png");
        var mp4Out = Path.Combine(outDir, "render.mp4");
        var res = await ueBackend.RenderSceneAsync(new RenderRequest(
            "test_cut018", scene, outDir, pngOut, 1280, 720, 24,
            EngineOptions: new Dictionary<string, object?>
            {
                ["requireLiveRender"] = true,
                ["renderVideo"] = true,
                ["outputVideoPath"] = mp4Out,
            }));

        Assert.True(res.Success, res.Error);
        Assert.True(res.FramesRendered >= 12, $"Expected >=12 rendered frames, got {res.FramesRendered}");
        Assert.True(File.Exists(pngOut) && new FileInfo(pngOut).Length > 1024, $"Missing render.png at {pngOut}");
        Assert.True(File.Exists(mp4Out) && new FileInfo(mp4Out).Length > 1024, $"Missing render.mp4 at {mp4Out}");
        var umapDisk = Path.Combine(RepoRoot, "unreal_poc", "DeducerUe54Poc", "Content", "DeducerImport", "Maps", "DeducerScene_test_cut018.umap");
        Assert.True(File.Exists(umapDisk) && new FileInfo(umapDisk).Length > 1024, $"Missing saved .umap at {umapDisk}");
    }

    [Fact]
    [Trait("Category", "FullRender")]
    public async Task Cut014_full_timeline_fhd60_ue54_mp4()
    {
        var settingsPath = Path.Combine(RepoRoot, "config", "settings.json");
        if (!File.Exists(settingsPath)) return;
        var settings = DeducerSettings.Load(RepoRoot);
        if (string.IsNullOrEmpty(settings.GameDir) || !Directory.Exists(settings.GameDir)) return;

        var ueBackend = new UnrealRendererBackend(RepoRoot, () => settings.UnrealEnginePath, () => settings.UnrealProjectPath, () => 3600);
        if (ueBackend.ProbeRuntime().Availability != RendererAvailability.Available) return;

        var store = new SecureKeyStore();
        var disc = KeyDiscoveryService.DiscoverAll(RepoRoot, settings, store);
        var scan = ContainerScanner.Scan(settings.GameDir, disc);
        using var lib = GameLibrary.Open(settings.GameDir, scan.ValidatedKeys);
        var media = new MediaService(lib.Provider, settings.CacheDir, settings.GameDir);
        var reg = media.CreateMultiEngineRegistry(RepoRoot, lib.Version, settings.GameDir, settings);
        var adapter = reg.GetAdapter("unreal-asset-adapter")!;

        var cut014 = "SilverPalace/Content/ArtRes/SeqRes/Chapter000/Act001/Sec001/Cut014_H/MainSEQ/Chapter000_Act001_Sec001_Cut014_H_MAINSEQ.uasset";
        var outDir = Path.Combine(OutputRoot(settings), "reports", "phase5_unreal_poc", "cut014_fhd60_full");
        Directory.CreateDirectory(outDir);

        var scene = await adapter.BuildNormalizedSceneAsync(new AssetAdapterQuery(
            cut014, "sequence", MaxNodes: 400, BundleExportDir: outDir, EvalTimeSeconds: 28.36f,
            VideoStartSeconds: 0f, VideoEndSeconds: 66.633f, VideoFps: 60f));

        Assert.True(scene.Cameras.Count >= 1, $"Expected >=1 camera in Cut014, got {scene.Cameras.Count}");

        var pngOut = Path.Combine(outDir, "render.png");
        var mp4Out = Path.Combine(outDir, "render.mp4");
        var res = await ueBackend.RenderSceneAsync(new RenderRequest(
            "cut014_fhd60_full", scene, outDir, pngOut, 1920, 1080, 60,
            EngineOptions: new Dictionary<string, object?>
            {
                ["requireLiveRender"] = true,
                ["renderVideo"] = true,
                ["outputVideoPath"] = mp4Out,
            }));

        Assert.True(res.Success, res.Error);
        Assert.True(res.FramesRendered >= 3900, $"Expected >=3900 FHD60 frames, got {res.FramesRendered}");
        Assert.True(File.Exists(mp4Out) && new FileInfo(mp4Out).Length > 1_000_000, $"Missing or small FHD60 render.mp4 at {mp4Out}");

        var videosDir = Path.Combine(OutputRoot(settings), "videos");
        Directory.CreateDirectory(videosDir);
        var finalVideo = Path.Combine(videosDir, "Cut014_UE54_FHD60_FullTimeline.mp4");
        File.Copy(mp4Out, finalVideo, overwrite: true);
    }
}

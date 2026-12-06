using System.Text.Json;
using Deducer.Core.Archives;
using Deducer.Core.Config;
using Deducer.Core.Diagnostics;
using Deducer.Core.Engine;
using Deducer.Core.Security;
using Deducer.Media;
using Deducer.Media.Engine;

namespace Deducer.App.Tests;

public class Phase2CharacterMaterialPocTests
{
    private static string RepoRoot =>
        Path.GetFullPath(Path.Combine(AppContext.BaseDirectory, "..", "..", "..", "..", ".."));

    [Fact]
    public async Task Munin_complete_semantic_character_poc_renders_ab_comparison()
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

        var outDir = Path.Combine(RepoRoot, "output", "reports", "phase2_character_poc");
        var bundleDir = Path.Combine(outDir, "bundle");
        Directory.CreateDirectory(bundleDir);

        var muninRoot = "SilverPalace/Content/ArtRes/CharRes/Hero/Munin/Default/Role/Meshes/Combat/SK_MuninDefault_C_Body01.uasset";
        var scene = await adapter.BuildNormalizedSceneAsync(new AssetAdapterQuery(muninRoot, "character", BundleExportDir: bundleDir));

        // 1. Assert face deduplication: C_Face01 active, U_Face01 NOT active
        var activeFaces = scene.Nodes.Where(n => n.Name.Contains("Face", StringComparison.OrdinalIgnoreCase)).ToArray();
        Assert.Single(activeFaces);
        Assert.Contains("C_Face01", activeFaces[0].Name, StringComparison.OrdinalIgnoreCase);

        // 2. Assert Reactor01 socket transform is non-identity (attached to shoulder_acc_l_01, not [0,0,0])
        var reactorNode = scene.Nodes.FirstOrDefault(n => n.Name.Contains("Reactor01", StringComparison.OrdinalIgnoreCase));
        Assert.NotNull(reactorNode);
        var rPos = reactorNode!.Transform.PositionMetersYUp;
        Assert.True(Math.Abs(rPos[0]) + Math.Abs(rPos[1]) + Math.Abs(rPos[2]) > 0.2f,
            $"Expected non-zero shoulder socket transform for Reactor01, got [{rPos[0]}, {rPos[1]}, {rPos[2]}]");

        // 3. Assert semantic material classification (no longer all 'unlit')
        Assert.Contains(scene.Materials, m => m.SemanticClass == "characterToon");
        Assert.Contains(scene.Materials, m => m.SemanticClass == "characterFace");
        Assert.Contains(scene.Materials, m => m.SemanticClass == "characterEye");
        Assert.Contains(scene.Materials, m => m.SemanticClass is "hair" or "frontHair");

        // Save normalized scene summary for report
        File.WriteAllText(Path.Combine(outDir, "munin_scene_summary.json"),
            JsonSerializer.Serialize(new
            {
                nodeCount = scene.Nodes.Count,
                nodes = scene.Nodes.Select(n => new { n.Name, n.Layer, n.ComponentClass, pos = n.Transform.PositionMetersYUp, rot = n.Transform.RotationQuatYUp, n.EngineExtensions }),
                materialCount = scene.Materials.Count,
                materials = scene.Materials.Select(m => new { m.Name, m.ParentPath, m.BlendMode, m.ShaderProfile, m.SemanticClass, m.BaseColorTexture, m.NormalTexture, m.OrmTexture, m.ExtraTextures, m.EvidenceTags })
            }, new JsonSerializerOptions { WriteIndented = true }));

        // 4. Render A: Baseline Principled
        var baselinePng = Path.Combine(outDir, "01_munin_baseline_principled.png");
        var resBase = await blenderBackend.RenderSceneAsync(new RenderRequest(
            "phase2_munin_baseline", scene, bundleDir, baselinePng, 960, 720, 24, "eevee",
            EngineOptions: new Dictionary<string, object?> { ["gameProfile"] = "principled_baseline", ["skyMode"] = "studio" }));
        Assert.True(resBase.Success, resBase.Error);
        Assert.True(File.Exists(baselinePng));

        // 5. Render B: Silver Palace Semantic Toon (Full, Face Close-up, 3/4 Back)
        var toonFullPng = Path.Combine(outDir, "02_munin_semantic_toon_full.png");
        var toonFacePng = Path.Combine(outDir, "03_munin_semantic_toon_face_closeup.png");
        var toonBackPng = Path.Combine(outDir, "04_munin_semantic_toon_3quarter_back.png");
        var resToon = await blenderBackend.RenderSceneAsync(new RenderRequest(
            "phase2_munin_toon", scene, bundleDir, toonFullPng, 960, 720, 24, "eevee",
            EngineOptions: new Dictionary<string, object?>
            {
                ["gameProfile"] = "silver-palace",
                ["skyMode"] = "studio",
                ["shots"] = new object[]
                {
                    new { preset = "full", outputPath = toonFullPng, fovDeg = 38.0 },
                    new { preset = "face_closeup", outputPath = toonFacePng, fovDeg = 32.0 },
                    new { preset = "back_3quarter", outputPath = toonBackPng, fovDeg = 38.0 },
                }
            }));
        Assert.True(resToon.Success, resToon.Error);
        Assert.True(File.Exists(toonFullPng));
        Assert.True(File.Exists(toonFacePng));
        Assert.True(File.Exists(toonBackPng));
    }
}

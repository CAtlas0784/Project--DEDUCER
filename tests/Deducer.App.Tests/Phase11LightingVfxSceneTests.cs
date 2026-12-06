using System.Text.Json;
using Deducer.Core.Archives;
using Deducer.Core.Config;
using Deducer.Core.Diagnostics;
using Deducer.Core.Engine;
using Deducer.Core.Security;
using Deducer.Media;
using Deducer.Media.Engine;
using SixLabors.ImageSharp;
using SixLabors.ImageSharp.PixelFormats;

namespace Deducer.App.Tests;

public class Phase11LightingVfxSceneTests
{
    private static string RepoRoot =>
        Path.GetFullPath(Path.Combine(AppContext.BaseDirectory, "..", "..", "..", "..", ".."));

    [Fact]
    public async Task Custom_multi_light_and_bloom_render_hugin_and_validate_outputs()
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

        var outDir = Path.Combine(RepoRoot, "output", "reports", "phase11");
        var bundle = Path.Combine(outDir, "multilight_bundle");
        Directory.CreateDirectory(bundle);

        var huginPath = "SilverPalace/Content/ArtRes/CharRes/Hero/Hugin/Default/Role/Meshes/Combat/SK_HuginDefault_C_Body01.uasset";
        var baseScene = await adapter.BuildNormalizedSceneAsync(new AssetAdapterQuery(huginPath, "character", BundleExportDir: bundle));

        var customLights = new[]
        {
            new NormalizedLight("sun_key", "CustomKeySun", "directional", new NormalizedTransform([2f, 4f, 2f], [0f, 0f, 0f, 1f], [1f, 1f, 1f]), [1f, 0.94f, 0.88f], 2.2f, 0f),
            new NormalizedLight("warm_point", "WarmRimPoint", "point", new NormalizedTransform([-1.5f, 1.8f, -1.2f], [0f, 0f, 0f, 1f], [1f, 1f, 1f]), [1f, 0.62f, 0.30f], 3.5f, 0.35f),
            new NormalizedLight("cool_spot", "CoolFillSpot", "spot", new NormalizedTransform([1.6f, 2.0f, 1.4f], [0f, 0f, 0f, 1f], [1f, 1f, 1f]), [0.45f, 0.72f, 1f], 3.0f, 0.25f),
            new NormalizedLight("sky", "StudioSky", "skylight", new NormalizedTransform([0f, 0f, 0f], [0f, 0f, 0f, 1f], [1f, 1f, 1f]), [0.18f, 0.20f, 0.26f], 0.9f, 0f),
        };
        var litScene = baseScene with { Lights = customLights };

        var png = Path.Combine(outDir, "07_hugin_multilight_bloom.png");
        var res = await blenderBackend.RenderSceneAsync(new RenderRequest(
            "p11_multilight", litScene, bundle, png, 960, 720, 20, "eevee",
            EngineOptions: new Dictionary<string, object?>
            {
                ["gameProfile"] = "silver-palace",
                ["renderSettings"] = new Dictionary<string, object?>
                {
                    ["exposure"] = 0.15,
                    ["enableBloom"] = true,
                    ["bloomThreshold"] = 0.85,
                }
            }));
        Assert.True(res.Success, res.Error);
        Assert.True(SceneValidationService.ValidateRenderOutput(png, 960, 720).Passed);

        var reportPath = Path.Combine(outDir, "07_hugin_multilight_bloom_shader_report.json");
        using var doc = JsonDocument.Parse(File.ReadAllText(reportPath));
        Assert.True(doc.RootElement.GetProperty("lightCount").GetInt32() >= 3);
    }

    [Fact]
    public async Task Niagara_vfx_mesh_and_sprite_render_with_honest_simulation_status()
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

        var vfxPath = lib.Provider.Files.Keys.FirstOrDefault(k => k.EndsWith("NS_C001_A004_S001_C003_H_Shot021a_001.uasset", StringComparison.OrdinalIgnoreCase))
            ?? lib.Provider.Files.Keys.FirstOrDefault(k => k.EndsWith(".uasset", StringComparison.OrdinalIgnoreCase) && Path.GetFileNameWithoutExtension(k).StartsWith("NS_", StringComparison.OrdinalIgnoreCase));
        if (vfxPath == null) return;

        var outDir = Path.Combine(RepoRoot, "output", "reports", "phase11");
        var vfxBundle = Path.Combine(outDir, "vfx_bundle");
        Directory.CreateDirectory(vfxBundle);

        var vfxScene = await adapter.BuildNormalizedSceneAsync(new AssetAdapterQuery(vfxPath, "vfx", BundleExportDir: vfxBundle));
        Assert.NotEmpty(vfxScene.VfxSystems);
        Assert.All(vfxScene.VfxSystems.SelectMany(v => v.Renderers), r =>
            Assert.Contains(r.SimulationStatus, new[] { "moduleResolved", "partial", "approximated" }, StringComparer.OrdinalIgnoreCase));
        Assert.True(SceneValidationService.ValidateSceneBundle(vfxScene, vfxBundle).Passed);

        var vfxPng = Path.Combine(outDir, "08_niagara_vfx_p11.png");
        var res = await blenderBackend.RenderSceneAsync(new RenderRequest(
            "p11_vfx", vfxScene, vfxBundle, vfxPng, 960, 720, 20, "eevee",
            EngineOptions: new Dictionary<string, object?>
            {
                ["gameProfile"] = "silver-palace",
                ["renderSettings"] = new Dictionary<string, object?> { ["enableBloom"] = true, ["bloomThreshold"] = 0.8 },
            }));
        Assert.True(res.Success, res.Error);
        Assert.True(SceneValidationService.ValidateRenderOutput(vfxPng, 960, 720).Passed);

        var reportPath = Path.Combine(outDir, "08_niagara_vfx_p11_shader_report.json");
        using var doc = JsonDocument.Parse(File.ReadAllText(reportPath));
        Assert.Contains("No Native Niagara VM", doc.RootElement.GetProperty("vfxReconstructionMode").GetString(), StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void SceneValidationService_catches_invalid_skin_weights_missing_files_and_blank_images()
    {
        // 1. Invalid skeleton & skinning
        var badMesh = new MeshData
        {
            Name = "bad",
            Kind = "skeletal",
            Materials = [],
            Lods =
            [
                new MeshLod
                {
                    Position = [0, 0, 0, 1, 0, 0, 0, 1, 0],
                    Normal = [0, 0, 1, 0, 0, 1, 0, 0, 1],
                    Tangent = [1, 0, 0, 1, 1, 0, 0, 1, 1, 0, 0, 1],
                    Uvs = [],
                    Index = [0, 1, 2],
                    Sections = [new MeshSection(0, 0, 3)],
                    SkinIndex = [0, 0, 0, 0, 99, 0, 0, 0, 0, 0, 0, 0],
                    SkinWeight = [0.5f, 0, 0, 0, 1, 0, 0, 0, 1, 0, 0, 0],
                }
            ],
            Bones = [new MeshBone("Root", -1, [0, 0, 0], [0, 0, 0, 1], [1, 1, 1])],
        };

        var skinVal = SceneValidationService.ValidateSkeletonAndSkin(badMesh);
        Assert.False(skinVal.Passed);
        Assert.True(skinVal.InvalidBoneIndexCount >= 1);
        Assert.True(skinVal.MaxWeightSumDrift > 0.02f);

        // 2. Missing bundle GLB
        var tmpDir = Path.Combine(Path.GetTempPath(), "deducer_p11_val_" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(tmpDir);
        try
        {
            var badScene = new NormalizedSceneGraph(
                "s1", "BadScene", GameEngineKind.Unreal, "5.4",
                [0, 0, 0], [1, 1, 1],
                [],
                [new NormalizedGeometryRef("m1", "MissingMesh", "skeletal", 10, 3, 1, [0, 0, 0], [1, 1, 1], "missing.glb", new AssetProvenance(GameEngineKind.Unreal, null, null, null, null, "mesh"))],
                [], [], [], [], [], [], []);
            var bVal = SceneValidationService.ValidateSceneBundle(badScene, tmpDir);
            Assert.False(bVal.Passed);
            Assert.True(bVal.MissingOrInvalidGlbCount >= 1);
            Assert.Contains(bVal.Issues, e => e.Contains("missing.glb", StringComparison.OrdinalIgnoreCase));

            // 3. Blank uniform black PNG
            var blankPng = Path.Combine(tmpDir, "blank.png");
            using (var img = new Image<Rgba32>(64, 64, new Rgba32(0, 0, 0, 255)))
                img.Save(blankPng);
            var rVal = SceneValidationService.ValidateRenderOutput(blankPng, 64, 64);
            Assert.False(rVal.Passed);
            Assert.True(rVal.IsBlankOrSolid);
            Assert.Contains(rVal.Issues, e => e.Contains("blank", StringComparison.OrdinalIgnoreCase));
        }
        finally
        {
            Directory.Delete(tmpDir, true);
        }
    }
}

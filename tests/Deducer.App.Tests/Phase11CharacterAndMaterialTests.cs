using System.Text.Json;
using Deducer.Core.Archives;
using Deducer.Core.Config;
using Deducer.Core.Diagnostics;
using Deducer.Core.Engine;
using Deducer.Core.Security;
using Deducer.Media;
using Deducer.Media.Engine;

namespace Deducer.App.Tests;

public class Phase11CharacterAndMaterialTests
{
    private static string RepoRoot =>
        Path.GetFullPath(Path.Combine(AppContext.BaseDirectory, "..", "..", "..", "..", ".."));

    [Fact]
    public async Task Hugin_npc_and_boss_reconstruct_with_diagnostics_and_phase11_shaders()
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
        var animReader = new AnimSceneReader(pkgs);
        var adapter = new UnrealAssetAdapter(pkgs, worldReader, mats, vfxReader, animReader: animReader);

        var outDir = Path.Combine(RepoRoot, "output", "reports", "phase11");
        Directory.CreateDirectory(outDir);

        // 1. Hugin (primary subject)
        var huginPath = "SilverPalace/Content/ArtRes/CharRes/Hero/Hugin/Default/Role/Meshes/Combat/SK_HuginDefault_C_Body01.uasset";
        var hBundle = Path.Combine(outDir, "hugin_bundle");
        Directory.CreateDirectory(hBundle);
        var hScene = await adapter.BuildNormalizedSceneAsync(new AssetAdapterQuery(huginPath, "character", BundleExportDir: hBundle));
        Assert.NotNull(hScene.EngineExtensions);
        Assert.True(hScene.EngineExtensions!.ContainsKey("characterDiagnostics"));

        var hBundleVal = SceneValidationService.ValidateSceneBundle(hScene, hBundle);
        Assert.True(hBundleVal.Passed, string.Join("; ", hBundleVal.Issues));

        var hMesh = new SkeletalMeshConverter(pkgs, mats).Convert(huginPath);
        Assert.NotNull(hMesh);
        var hSkinVal = SceneValidationService.ValidateSkeletonAndSkin(hMesh);
        Assert.True(hSkinVal.Passed, string.Join("; ", hSkinVal.Issues));
        Assert.True(hSkinVal.BoneCount > 20);

        var hPng = Path.Combine(outDir, "01_hugin_p11.png");
        var hRes = await blenderBackend.RenderSceneAsync(new RenderRequest(
            "p11_hugin", hScene, hBundle, hPng, 960, 720, 20, "eevee",
            EngineOptions: new Dictionary<string, object?> { ["gameProfile"] = "silver-palace" }));
        Assert.True(hRes.Success, hRes.Error);
        var hImgVal = SceneValidationService.ValidateRenderOutput(hPng, 960, 720);
        Assert.True(hImgVal.Passed, string.Join("; ", hImgVal.Issues));

        var hShaderReportPath = Path.Combine(outDir, "01_hugin_p11_shader_report.json");
        Assert.True(File.Exists(hShaderReportPath));
        using var reportDoc = JsonDocument.Parse(File.ReadAllText(hShaderReportPath));
        var fc = reportDoc.RootElement.GetProperty("featureCounts");
        Assert.True(fc.GetProperty("mraFullChannelReconstructed").GetInt32() > 0);

        // 2. Boss: MrWatchBurn (fallback to Grimm if unavailable)
        var bossPath = lib.Provider.Files.Keys.FirstOrDefault(k =>
            k.EndsWith(".uasset", StringComparison.OrdinalIgnoreCase) &&
            k.Contains("MrWatchBurn", StringComparison.OrdinalIgnoreCase) &&
            k.Contains("Body", StringComparison.OrdinalIgnoreCase) &&
            Path.GetFileNameWithoutExtension(k).StartsWith("SK_", StringComparison.OrdinalIgnoreCase));
        if (bossPath != null)
        {
            var bBundle = Path.Combine(outDir, "boss_bundle");
            Directory.CreateDirectory(bBundle);
            var bScene = await adapter.BuildNormalizedSceneAsync(new AssetAdapterQuery(bossPath, "character", BundleExportDir: bBundle));
            Assert.True(SceneValidationService.ValidateSceneBundle(bScene, bBundle).Passed);
            var bPng = Path.Combine(outDir, "02_mr_watch_burn_p11.png");
            var bRes = await blenderBackend.RenderSceneAsync(new RenderRequest(
                "p11_boss", bScene, bBundle, bPng, 960, 720, 20, "eevee",
                EngineOptions: new Dictionary<string, object?> { ["gameProfile"] = "silver-palace" }));
            Assert.True(bRes.Success, bRes.Error);
            Assert.True(SceneValidationService.ValidateRenderOutput(bPng, 960, 720).Passed);
        }

        // 3. Modular NPC: SK_C_YoungWoman_Up200001_A1B1
        var npcPath = lib.Provider.Files.Keys.FirstOrDefault(k => k.EndsWith("SK_C_YoungWoman_Up200001_A1B1.uasset", StringComparison.OrdinalIgnoreCase));
        if (npcPath != null)
        {
            var nBundle = Path.Combine(outDir, "npc_bundle");
            Directory.CreateDirectory(nBundle);
            var nScene = await adapter.BuildNormalizedSceneAsync(new AssetAdapterQuery(npcPath, "character", BundleExportDir: nBundle));
            Assert.True(SceneValidationService.ValidateSceneBundle(nScene, nBundle).Passed);
            var nPng = Path.Combine(outDir, "03_npc_young_woman_p11.png");
            var nRes = await blenderBackend.RenderSceneAsync(new RenderRequest(
                "p11_npc", nScene, nBundle, nPng, 960, 720, 20, "eevee",
                EngineOptions: new Dictionary<string, object?> { ["gameProfile"] = "silver-palace" }));
            Assert.True(nRes.Success, nRes.Error);
            Assert.True(SceneValidationService.ValidateRenderOutput(nPng, 960, 720).Passed);
        }
    }

    [Fact]
    public async Task Material_preview_kind_renders_silver_palace_material_ball()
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
        var animReader = new AnimSceneReader(pkgs);
        var adapter = new UnrealAssetAdapter(pkgs, worldReader, mats, vfxReader, animReader: animReader);

        var miPath = lib.Provider.Files.Keys.FirstOrDefault(k => k.EndsWith("MI_MrWatchBurn_Hair01_A.uasset", StringComparison.OrdinalIgnoreCase))
            ?? lib.Provider.Files.Keys.FirstOrDefault(k => k.EndsWith("MI_Paraffin_01_B.uasset", StringComparison.OrdinalIgnoreCase));
        if (miPath == null) return;

        var outDir = Path.Combine(RepoRoot, "output", "reports", "phase11");
        var matBundle = Path.Combine(outDir, "material_preview_bundle");
        Directory.CreateDirectory(matBundle);

        var matScene = await adapter.BuildNormalizedSceneAsync(new AssetAdapterQuery(miPath, "material", BundleExportDir: matBundle));
        Assert.Single(matScene.Geometries);
        Assert.NotEmpty(matScene.Materials);
        Assert.True(SceneValidationService.ValidateSceneBundle(matScene, matBundle).Passed);

        var matPng = Path.Combine(outDir, "04_material_preview_p11.png");
        var res = await blenderBackend.RenderSceneAsync(new RenderRequest(
            "p11_mat_preview", matScene, matBundle, matPng, 768, 768, 20, "eevee",
            EngineOptions: new Dictionary<string, object?> { ["gameProfile"] = "silver-palace" }));
        Assert.True(res.Success, res.Error);
        var imgVal = SceneValidationService.ValidateRenderOutput(matPng, 768, 768);
        Assert.True(imgVal.Passed, string.Join("; ", imgVal.Issues));
    }
}

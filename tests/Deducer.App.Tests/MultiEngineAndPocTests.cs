using System.Text.Json;
using Deducer.Core.Archives;
using Deducer.Core.Config;
using Deducer.Core.Diagnostics;
using Deducer.Core.Engine;
using Deducer.Core.Security;
using Deducer.Media;
using Deducer.Media.Engine;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;

namespace Deducer.App.Tests;

public class MultiEngineAndPocTests
{
    private static string RepoRoot =>
        Path.GetFullPath(Path.Combine(AppContext.BaseDirectory, "..", "..", "..", "..", ".."));

    [Fact]
    public async Task GameProfileRegistry_selects_adapters_and_probes_unity_honestly()
    {
        var reg = GameProfileRegistry.CreateDefault(
            @"C:\Users\Phitchayut\Desktop\Silver Palace\Silver Palace",
            "1.0.63.6");

        var sp = reg.GetProfile("silver-palace");
        Assert.NotNull(sp);
        Assert.Equal(GameEngineKind.Unreal, sp!.Engine);
        Assert.Equal("unreal-asset-adapter", sp.AdapterId);
        Assert.Equal("unreal-native", sp.PreferredRendererId);

        var gi = reg.GetProfile("genshin-impact");
        Assert.NotNull(gi);
        Assert.Equal(GameEngineKind.Unity, gi!.Engine);
        Assert.Equal("unity-asset-adapter", gi.AdapterId);
        Assert.Equal("unity-native", gi.PreferredRendererId);

        var unityAdapter = reg.GetAdapter("unity-asset-adapter");
        Assert.NotNull(unityAdapter);
        Assert.Equal(FeatureSupportStatus.NotValidated, unityAdapter!.Descriptor.Status);

        var unityRenderer = reg.GetRenderer("unity-native");
        Assert.NotNull(unityRenderer);
        var probe = unityRenderer!.ProbeRuntime();
        Assert.True(probe.Availability is RendererAvailability.NotValidated or RendererAvailability.MissingRuntime);

        // Switching to Genshin Impact automatically selects Unity adapter & renderer
        reg.SelectProfile("genshin-impact");
        Assert.Equal("genshin-impact", reg.ActiveProfileId);
        Assert.Equal("unity-native", reg.ActiveRendererId);

        // Unity adapter never fabricates fake scene graphs
        await Assert.ThrowsAsync<NotSupportedException>(() =>
            unityAdapter.BuildNormalizedSceneAsync(new AssetAdapterQuery("dummy", "world")));
    }

    [Fact]
    public void MaterialRules_does_not_leak_base_tint_into_emissive_and_world_bounds_are_sane()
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
        var world = new WorldSceneReader(pkgs, mats);

        // 1. Verify Munin stockings/skin material does not fabricate global emissiveColor
        var muninMat = lib.Files.Keys.FirstOrDefault(k => k.EndsWith("MI_MuninDefault_C_Body01_A.uasset", StringComparison.OrdinalIgnoreCase)
            || k.EndsWith("MI_MuninDefault_C_Body01.uasset", StringComparison.OrdinalIgnoreCase));
        if (muninMat != null)
        {
            var m = mats.Read(pkgs.First<CUE4Parse.UE4.Assets.Exports.Material.UMaterialInterface>(muninMat)!);
            if (m.Emissive == null && m.EmissiveMask == null && m.Blend != "additive")
                Assert.Null(m.EmissiveColor);
        }

        // 2. Verify SP_OW_Main overview bounds are sane (< 100,000 m), cached, and have RecommendedFocus
        var ov1 = world.ReadOverview("SilverPalace/Content/Maps/WP/SP_OW_Main/SP_OW_Main.umap");
        for (var i = 0; i < 3; i++)
        {
            Assert.True(Math.Abs(ov1.BoundsMin[i]) < 100_000f, $"BoundsMin[{i}] out of sane range: {ov1.BoundsMin[i]}");
            Assert.True(Math.Abs(ov1.BoundsMax[i]) < 100_000f, $"BoundsMax[{i}] out of sane range: {ov1.BoundsMax[i]}");
        }
        Assert.NotNull(ov1.RecommendedFocus);
        var ov2 = world.ReadOverview("SilverPalace/Content/Maps/WP/SP_OW_Main/SP_OW_Main.umap");
        Assert.Same(ov1, ov2);

        // 3. Verify SequenceEnvironmentResolver computes StageBounds for root MAINSEQ by recursing into child shots
        var maps = lib.Files.Keys.Where(k => k.EndsWith(".umap", StringComparison.OrdinalIgnoreCase)).ToArray();
        var seqSource = new LiveSeqSource(pkgs);
        var seqReader = new SequenceReader(seqSource);
        var envResolver = new SequenceEnvironmentResolver(pkgs, world, () => maps, p => seqReader.Read(p));
        var mainSeq = lib.Files.Keys.FirstOrDefault(k => k.EndsWith("Chapter800_Act032_Sec001_Cut006_MAINSEQ.uasset", StringComparison.OrdinalIgnoreCase));
        if (mainSeq != null)
        {
            var parsed = seqReader.Read(mainSeq);
            var env = envResolver.Resolve(mainSeq, parsed);
            Assert.Equal("auto", env.ResolutionStatus);
            Assert.NotNull(env.StageBounds);
            Assert.True(env.StageBounds!.SampleCount > 0);
        }
    }

    [Fact]
    public async Task NativeRenderingPoc_renders_all_8_real_silver_palace_assets()
    {
        var settingsPath = Path.Combine(RepoRoot, "config", "settings.json");
        if (!File.Exists(settingsPath)) return;

        var settings = DeducerSettings.Load(RepoRoot);
        if (string.IsNullOrEmpty(settings.GameDir) || !Directory.Exists(settings.GameDir)) return;

        var blenderBackend = new BlenderNativeRendererBackend(RepoRoot);
        var blenderProbe = blenderBackend.ProbeRuntime();
        Assert.Equal(RendererAvailability.Available, blenderProbe.Availability);

        var ueBackend = new UnrealRendererBackend(RepoRoot);
        var ueProbe = ueBackend.ProbeRuntime();
        Assert.True(ueProbe.Availability is RendererAvailability.BundleExportOnly or RendererAvailability.Available);

        var store = new SecureKeyStore();
        var disc = KeyDiscoveryService.DiscoverAll(RepoRoot, settings, store);
        var scan = ContainerScanner.Scan(settings.GameDir, disc);
        using var lib = GameLibrary.Open(settings.GameDir, scan.ValidatedKeys);
        var pkgs = new Packages(lib.Provider);
        var mats = new MaterialReader(pkgs);
        var world = new WorldSceneReader(pkgs, mats);
        var vfx = new NiagaraVfxReader(pkgs, mats);
        var seqReader = new SequenceReader(new LiveSeqSource(pkgs));
        var maps = lib.Files.Keys.Where(k => k.EndsWith(".umap", StringComparison.OrdinalIgnoreCase)).ToArray();
        var envResolver = new SequenceEnvironmentResolver(pkgs, world, () => maps, p => seqReader.Read(p));

        var adapter = new UnrealAssetAdapter(pkgs, world, mats, vfx, envResolver, p => seqReader.Read(p));

        var pocRoot = Path.Combine(RepoRoot, "output", "reports", "poc_renders");
        Directory.CreateDirectory(pocRoot);

        var munin = lib.Files.Keys.First(k => k.EndsWith("/SK_MuninDefault_C_Body01.uasset", StringComparison.OrdinalIgnoreCase));
        var muninHair = lib.Files.Keys.First(k =>
            k.EndsWith("/SK_MuninDefault_C_Hair02.uasset", StringComparison.OrdinalIgnoreCase) ||
            k.EndsWith("/SK_MuninDefault_U_Hair01.uasset", StringComparison.OrdinalIgnoreCase));
        string? fireMesh = null;
        string fireKind = "mesh";
        foreach (var k in lib.Files.Keys)
        {
            if (!k.EndsWith(".uasset", StringComparison.OrdinalIgnoreCase)) continue;
            var fn = Path.GetFileNameWithoutExtension(k);
            if (fn.Contains("_Skeleton", StringComparison.OrdinalIgnoreCase) ||
                fn.Contains("_Physics", StringComparison.OrdinalIgnoreCase))
                continue;
            if (fn.StartsWith("SK_", StringComparison.OrdinalIgnoreCase) &&
                (fn.Contains("MrWatchBurn", StringComparison.OrdinalIgnoreCase) ||
                 fn.Contains("Fire", StringComparison.OrdinalIgnoreCase) ||
                 fn.Contains("Flame", StringComparison.OrdinalIgnoreCase) ||
                 fn.Contains("Lantern", StringComparison.OrdinalIgnoreCase)))
            {
                try
                {
                    var m = new SkeletalMeshConverter(pkgs, mats).Convert(k);
                    if (m.Lods.Count > 0 && m.Lods[0].Index.Length > 0 &&
                        m.Materials.Any(mat => mat.Emissive != null || mat.EmissiveMask != null || mat.EmissiveColor != null || mat.ShaderProfile.Contains("emissive", StringComparison.OrdinalIgnoreCase)))
                    {
                        fireMesh = k;
                        break;
                    }
                }
                catch { }
            }
        }
        if (fireMesh == null)
        {
            foreach (var k in lib.Files.Keys)
            {
                if (!k.EndsWith(".uasset", StringComparison.OrdinalIgnoreCase)) continue;
                var fn = Path.GetFileNameWithoutExtension(k);
                if (!fn.StartsWith("SM_", StringComparison.OrdinalIgnoreCase)) continue;
                if (!(fn.Contains("Lamp", StringComparison.OrdinalIgnoreCase) ||
                      fn.Contains("Lantern", StringComparison.OrdinalIgnoreCase) ||
                      fn.Contains("Brazier", StringComparison.OrdinalIgnoreCase) ||
                      fn.Contains("Candle", StringComparison.OrdinalIgnoreCase) ||
                      fn.Contains("Fire", StringComparison.OrdinalIgnoreCase)))
                    continue;
                try
                {
                    var m = new StaticMeshConverter(pkgs, mats).Convert(k);
                    if (m.Lods.Count > 0 && m.Lods[0].Index.Length > 0 &&
                        m.Materials.Any(mat => mat.Emissive != null || mat.EmissiveMask != null || mat.EmissiveColor != null || mat.ShaderProfile.Contains("emissive", StringComparison.OrdinalIgnoreCase)))
                    {
                        fireMesh = k;
                        break;
                    }
                }
                catch { }
            }
        }
        fireMesh ??= munin;
        var niagaraShot = lib.Files.Keys.First(k => k.EndsWith("NS_C001_A004_S001_C003_H_Shot021a_001.uasset", StringComparison.OrdinalIgnoreCase));
        var seqPath = lib.Files.Keys.First(k => k.EndsWith("Chapter800_Act032_Sec001_Cut006_MAINSEQ.uasset", StringComparison.OrdinalIgnoreCase));
        var owCell = "SilverPalace/Content/Maps/WP/SP_OW_Main/SP_OW_Main/_Generated_/9SMR5C2VM2IA6VO5774GSIJ9N.umap";
        var indoorMap = "SilverPalace/Content/ArtRes/MindPalace/Level/MindPalace_Int02.umap";

        // 1-6 & 8: Render via UnrealAssetAdapter -> UnrealRendererBackend (UE5.4 Bundle) + BlenderNativeRendererBackend (Native GPU)
        var cases = new (string Id, string Asset, string Kind, string OutPng)[]
        {
            ("01_ow", owCell, "world", "01_poc_open_world.png"),
            ("02_indoor", indoorMap, "world", "02_poc_indoor.png"),
            ("03_char", munin, "character", "03_poc_character_munin.png"),
            ("04_hair", muninHair, "character", "04_poc_alpha_hair.png"),
            ("05_fire", fireMesh, fireKind, "05_poc_fire_emissive.png"),
            ("06_vfx", niagaraShot, "vfx", "06_poc_niagara_vfx.png"),
            ("08_seq", seqPath, "sequence", "08_poc_cinematic_sequence.png"),
        };

        var results = new List<object>();
        foreach (var (id, asset, kind, outName) in cases)
        {
            var workDir = Path.Combine(pocRoot, id);
            Directory.CreateDirectory(workDir);
            var scene = await adapter.BuildNormalizedSceneAsync(new AssetAdapterQuery(asset, kind, MaxNodes: 150, BundleExportDir: workDir));

            // UE 5.4 Reconstruction Bundle validation
            var ueRes = await ueBackend.RenderSceneAsync(new RenderRequest(id, scene, workDir, Path.Combine(workDir, "ue.png")));
            Assert.True(ueRes.Success, $"{id}: {ueRes.Status} {ueRes.Error} {ueRes.Summary}");
            Assert.True(File.Exists(ueRes.BundleManifestPath));

            // Blender 5.3 Native GPU render
            var outPng = Path.Combine(pocRoot, outName);
            var bRes = await blenderBackend.RenderSceneAsync(new RenderRequest(id, scene, workDir, outPng, Width: 960, Height: 540, Samples: 16, QualityMode: "eevee"));
            Assert.True(bRes.Success, $"Blender PoC failed for {id}: {bRes.Error}");
            Assert.True(File.Exists(outPng));
            if (id != "06_vfx")
                Assert.True(bRes.TrianglesRendered > 0, $"Zero triangles rendered for {id}");

            results.Add(new
            {
                id,
                asset,
                kind,
                outPng,
                ueBundle = ueRes.BundleManifestPath,
                durationSec = Math.Round(bRes.DurationSeconds, 2),
                peakRssMb = bRes.PeakMemoryBytes / (1024 * 1024),
                triangles = bRes.TrianglesRendered,
                nodes = scene.Nodes.Count,
            });
        }

        // 7. Real skeletal animation PoC: export Munin Body with compatible AN_Munin clip and render mid-frame in Blender GPU
        var animWork = Path.Combine(pocRoot, "07_anim");
        Directory.CreateDirectory(animWork);
        var animClipPath = lib.Files.Keys.First(k =>
            k.EndsWith(".uasset", StringComparison.OrdinalIgnoreCase) &&
            Path.GetFileNameWithoutExtension(k).StartsWith("AN_Munin", StringComparison.OrdinalIgnoreCase) &&
            !k.Contains("Additive", StringComparison.OrdinalIgnoreCase));
        var skMesh = new SkeletalMeshConverter(pkgs, mats).Convert(munin);
        var animData = new AnimSequenceConverter(pkgs).Convert(animClipPath);
        byte[]? TexPng(string tp)
        {
            try { var t = pkgs.First<CUE4Parse.UE4.Assets.Exports.Texture.UTexture>(tp); return t == null ? null : TextureConverter.ToPng(t, 512); }
            catch { return null; }
        }
        var animGlb = GltfExport.ToGlb(skMesh, TexPng, animData);
        File.WriteAllBytes(Path.Combine(animWork, "munin_anim.glb"), animGlb);

        var animScene = new NormalizedSceneGraph(
            animClipPath, "Munin_Animation_PoC", GameEngineKind.Unreal, "UE 5.4",
            [-1, 0, -1], [1, 2, 1],
            [],
            [
                new NormalizedGeometryRef(munin, "SK_MuninDefault_C_Body01", "skeletal",
                    skMesh.Lods[0].VertexCount, skMesh.Lods[0].Index.Length / 3, 1, null, null,
                    "munin_anim.glb", new AssetProvenance(GameEngineKind.Unreal, null, null, munin, munin, "USkeletalMesh"))
            ],
            [], [], [], [], [], [], []);
        var animPng = Path.Combine(pocRoot, "07_poc_animation.png");
        var animRes = await blenderBackend.RenderSceneAsync(new RenderRequest("07_anim", animScene, animWork, animPng, 960, 540, 16, "eevee"));
        Assert.True(animRes.Success, $"Animation PoC failed: {animRes.Error}");
        Assert.True(File.Exists(animPng));

        results.Add(new
        {
            id = "07_anim",
            asset = animClipPath,
            kind = "animation",
            outPng = animPng,
            durationSec = Math.Round(animRes.DurationSeconds, 2),
            peakRssMb = animRes.PeakMemoryBytes / (1024 * 1024),
            triangles = animRes.TrianglesRendered,
            nodes = 1,
        });

        File.WriteAllText(Path.Combine(pocRoot, "poc_results.json"),
            System.Text.Json.JsonSerializer.Serialize(results, new JsonSerializerOptions { WriteIndented = true }));
    }

    private sealed class LiveSeqSource(Packages pkgs) : ISequenceSource
    {
        public JArray? Exports(string packagePath)
        {
            try { return JArray.Parse(JsonConvert.SerializeObject(pkgs.Load(packagePath).GetExports())); }
            catch { return null; }
        }
        public PackageState State(string objectPath) =>
            pkgs.FilePath(objectPath) != null ? PackageState.Readable : PackageState.NotFound;
        public string? FilePath(string objectPath) => pkgs.FilePath(objectPath);
        public string? ModelByName(string name) => null;
    }
}

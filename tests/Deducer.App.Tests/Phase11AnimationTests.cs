using Deducer.Core.Archives;
using Deducer.Core.Config;
using Deducer.Core.Diagnostics;
using Deducer.Core.Engine;
using Deducer.Core.Security;
using Deducer.Media;
using Deducer.Media.Engine;

namespace Deducer.App.Tests;

public class Phase11AnimationTests
{
    private static string RepoRoot =>
        Path.GetFullPath(Path.Combine(AppContext.BaseDirectory, "..", "..", "..", "..", ".."));

    [Fact]
    public async Task Animation_evaluator_and_animated_glb_render_produce_distinct_frames()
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

        var huginMesh = "SilverPalace/Content/ArtRes/CharRes/Hero/Hugin/Default/Role/Meshes/Combat/SK_HuginDefault_C_Body01.uasset";
        var candidates = lib.Provider.Files.Keys.Where(k =>
            k.EndsWith(".uasset", StringComparison.OrdinalIgnoreCase) &&
            k.Contains("/Hero/Hugin/", StringComparison.OrdinalIgnoreCase) &&
            Path.GetFileNameWithoutExtension(k).StartsWith("AN_", StringComparison.OrdinalIgnoreCase) &&
            !k.Contains("Additive", StringComparison.OrdinalIgnoreCase) &&
            !k.Contains("Montage", StringComparison.OrdinalIgnoreCase) &&
            !k.Contains("AimOffset", StringComparison.OrdinalIgnoreCase))
            .OrderByDescending(k => k.Contains("Idle", StringComparison.OrdinalIgnoreCase) || k.Contains("Stand", StringComparison.OrdinalIgnoreCase))
            .ToArray();

        var mesh = new SkeletalMeshConverter(pkgs, mats).Convert(huginMesh);
        Assert.NotNull(mesh);

        string? animPath = null;
        AnimData? anim = null;
        var animConv = new AnimSequenceConverter(pkgs);
        foreach (var cand in candidates.Take(30))
        {
            try
            {
                var a = animConv.Convert(cand);
                if (a.Frames > 1 && a.Duration > 0f)
                {
                    var ev = AnimationEvaluator.Evaluate(mesh, a, sampleCount: 3);
                    if (ev.MatchRatio > 0.25f && ev.MaxJointDisplacementMeters > 0.005f)
                    {
                        animPath = cand;
                        anim = a;
                        break;
                    }
                }
            }
            catch { }
        }
        Assert.NotNull(animPath);
        Assert.NotNull(anim);

        var eval = AnimationEvaluator.Evaluate(mesh, anim, sampleCount: 5);
        Assert.True(eval.FrameCount > 1, $"Expected multi-frame animation, got {eval.FrameCount}");
        Assert.True(eval.DurationSeconds > 0f);
        Assert.True(eval.MatchRatio > 0.25f, $"Expected bone match ratio > 0.25, got {eval.MatchRatio}");
        Assert.Equal(5, eval.SampleTimes.Length);

        var outDir = Path.Combine(RepoRoot, "output", "reports", "phase11");
        var animBundle = Path.Combine(outDir, "anim_bundle");
        Directory.CreateDirectory(animBundle);

        var animScene = await adapter.BuildNormalizedSceneAsync(new AssetAdapterQuery(
            animPath, "animation", BundleExportDir: animBundle, TargetMeshPath: huginMesh));
        Assert.NotNull(animScene.EngineExtensions);
        Assert.True(animScene.EngineExtensions!.ContainsKey("animation"));
        Assert.True(animScene.EngineExtensions!.ContainsKey("animationEvaluation"));
        Assert.True(SceneValidationService.ValidateSceneBundle(animScene, animBundle).Passed);

        var frame0Png = Path.Combine(outDir, "05_anim_frame0.png");
        var frame50Png = Path.Combine(outDir, "06_anim_frame50.png");
        var shots = new[]
        {
            new Dictionary<string, object?> { ["name"] = "frame0", ["outputPath"] = frame0Png, ["preset"] = "3quarter", ["frameFraction"] = 0.0 },
            new Dictionary<string, object?> { ["name"] = "frame15", ["outputPath"] = frame50Png, ["preset"] = "3quarter", ["frameFraction"] = 0.15 },
        };
        var res = await blenderBackend.RenderSceneAsync(new RenderRequest(
            "p11_anim", animScene, animBundle, frame0Png, 960, 720, 16, "eevee",
            EngineOptions: new Dictionary<string, object?>
            {
                ["gameProfile"] = "silver-palace",
                ["shots"] = shots,
            }));
        Assert.True(res.Success, res.Error);
        Assert.True(SceneValidationService.ValidateRenderOutput(frame0Png, 960, 720).Passed);
        Assert.True(SceneValidationService.ValidateRenderOutput(frame50Png, 960, 720).Passed);

        var b0 = File.ReadAllBytes(frame0Png);
        var b50 = File.ReadAllBytes(frame50Png);
        Assert.False(b0.SequenceEqual(b50), "Expected frame 0 and frame 50 animation renders to differ.");
    }
}

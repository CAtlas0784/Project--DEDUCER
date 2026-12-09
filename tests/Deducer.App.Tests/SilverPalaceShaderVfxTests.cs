using Deducer.Core.Archives;
using Deducer.Core.Config;
using Deducer.Core.Diagnostics;
using Deducer.Core.Security;
using Deducer.Media;

namespace Deducer.App.Tests;

public class SilverPalaceShaderVfxTests
{
    private static (GameLibrary Lib, Packages Pkgs, MaterialReader Mats)? TryOpenLive()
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
        return (lib, pkgs, mats);
    }

    [Fact]
    public void Munin_front_hair_and_lash_shadow_shaders_are_classified_properly()
    {
        var live = TryOpenLive();
        if (live == null) return;

        using var lib = live.Value.Lib;
        var pkgs = live.Value.Pkgs;
        var mats = live.Value.Mats;
        var previewReader = new MaterialPreviewReader(pkgs, mats);

        var frontHairPath = lib.Files.Keys.FirstOrDefault(k => k.EndsWith("MI_MuninDefault_C_Hair01_A02.uasset", StringComparison.OrdinalIgnoreCase));
        Assert.NotNull(frontHairPath);
        var frontPreview = previewReader.ReadPreview(frontHairPath!);
        Assert.NotNull(frontPreview);
        Assert.Equal("frontHair", frontPreview!.Pbr.ShaderProfile);
        Assert.NotNull(frontPreview.Pbr.FrontHairOpacity);
        Assert.NotNull(frontPreview.Classifications);
        Assert.NotEmpty(frontPreview.Classifications!);

        var lashPath = lib.Files.Keys.FirstOrDefault(k => k.EndsWith("MI_MuninDefault_C_LashShadow01_A.uasset", StringComparison.OrdinalIgnoreCase));
        Assert.NotNull(lashPath);
        var lashPreview = previewReader.ReadPreview(lashPath!);
        Assert.NotNull(lashPreview);
        Assert.True(
            string.Equals(lashPreview!.Pbr.Blend, "modulate", StringComparison.OrdinalIgnoreCase) ||
            string.Equals(lashPreview.Pbr.ShaderProfile, "eyeModulate", StringComparison.OrdinalIgnoreCase),
            $"Expected modulate/eyeModulate for LashShadow01_A, got blend={lashPreview.Pbr.Blend}, profile={lashPreview.Pbr.ShaderProfile}");
    }

    [Fact]
    public void Fire_and_emissive_materials_expose_emissive_shader_metadata()
    {
        var live = TryOpenLive();
        if (live == null) return;

        using var lib = live.Value.Lib;
        var pkgs = live.Value.Pkgs;
        var mats = live.Value.Mats;
        var previewReader = new MaterialPreviewReader(pkgs, mats);

        // A solid material with a glow of its own. Its name must not turn it into a flame: that flooded it white.
        var solid = lib.Files.Keys.FirstOrDefault(k => k.EndsWith("MI_MrWatchBurn_Hair01_A.uasset", StringComparison.OrdinalIgnoreCase));
        Assert.NotNull(solid);
        Assert.Equal("hair", previewReader.ReadPreview(solid!)!.Pbr.ShaderProfile);

        var firePath = lib.Files.Keys.FirstOrDefault(k =>
            k.EndsWith("MI_Paraffin_01_B.uasset", StringComparison.OrdinalIgnoreCase));
        Assert.NotNull(firePath);

        var preview = previewReader.ReadPreview(firePath!);
        Assert.NotNull(preview);
        var info = preview!.Pbr;
        Assert.True(
            info.ShaderProfile == "emissiveFire" || info.EmissiveColor != null || info.EmissiveMask != null || info.Emissive != null,
            $"Expected emissive/fire metadata on {firePath}, got profile={info.ShaderProfile}, emissive={info.Emissive}, mask={info.EmissiveMask}");
    }

    [Fact]
    public void NiagaraVfxReader_parses_shot_and_character_niagara_systems()
    {
        var live = TryOpenLive();
        if (live == null) return;

        using var lib = live.Value.Lib;
        var pkgs = live.Value.Pkgs;
        var mats = live.Value.Mats;
        var reader = new NiagaraVfxReader(pkgs, mats);

        var shotNs = lib.Files.Keys.FirstOrDefault(k => k.EndsWith("NS_C001_A004_S001_C003_H_Shot021a_001.uasset", StringComparison.OrdinalIgnoreCase));
        Assert.NotNull(shotNs);

        var vfx = reader.Read(shotNs!);
        Assert.NotNull(vfx);
        Assert.NotEmpty(vfx!.Emitters);
        Assert.NotEmpty(vfx.Renderers);

        var charNs = lib.Files.Keys.FirstOrDefault(k =>
            k.Contains("/EffectRes/Char/", StringComparison.OrdinalIgnoreCase) &&
            Path.GetFileName(k).StartsWith("NS_", StringComparison.OrdinalIgnoreCase) &&
            k.EndsWith(".uasset", StringComparison.OrdinalIgnoreCase));
        if (charNs != null)
        {
            var charVfx = reader.Read(charNs);
            Assert.NotNull(charVfx);
            Assert.NotEmpty(charVfx!.Emitters);
        }
    }

    [Fact]
    public void NiagaraVfxReader_extracts_dynamic_material_parameters_and_channel_names()
    {
        var live = TryOpenLive();
        if (live == null) return;

        using var lib = live.Value.Lib;
        var reader = new NiagaraVfxReader(live.Value.Pkgs, live.Value.Mats);
        var dash = reader.Read("SilverPalace/Content/ArtRes/EffectRes/Char/BOSS/Ashley/Skill/Attack01/State4/NS_BossAshley_ATK01_Dash.uasset");
        Assert.NotNull(dash);

        // At least one renderer carries the authored lifetime curve for Parameter0.X (0 -> 0.7 -> 0.3).
        var withDyn = dash!.Renderers.Where(r => r.Curves?.Any(c => c.BindingHint == "DynamicParam0.X") == true).ToArray();
        Assert.NotEmpty(withDyn);
        var xCurves = withDyn.Select(r => r.Curves!.First(c => c.BindingHint == "DynamicParam0.X")).ToArray();
        Assert.All(xCurves, c => Assert.True(c.Samples.Length >= 2));
        Assert.Contains(xCurves, c => c.Samples.Max() - c.Samples.Min() > 0.1f);

        // M_FX_BaseNew names its channels, so the client can route X/Y to the AddColor UV offset.
        var names = withDyn.Select(r => r.Material?.FxBaseNew?.DynamicParameterNames).FirstOrDefault(n => n != null);
        Assert.NotNull(names);
        Assert.Equal("AddColorOffsetU", names![0]);
        Assert.Equal("AddColorOffsetV", names[1]);
    }

    [Fact]
    public void NiagaraVfxReader_does_not_double_apply_scale_color_curve()
    {
        var live = TryOpenLive();
        if (live == null) return;

        using var lib = live.Value.Lib;
        var reader = new NiagaraVfxReader(live.Value.Pkgs, live.Value.Mats);

        // The client multiplies Color by the ScaleColor curve every frame. If the reader also seeds
        // Color from that curve's first sample, the start color becomes curve[0]^2.
        var checkedRenderers = 0;
        foreach (var item in reader.BuildCatalog().Take(150))
        {
            NiagaraVfxSystemData? sys;
            try { sys = reader.Read(item.Path); } catch { continue; }
            if (sys == null) continue;
            foreach (var r in sys.Renderers)
            {
                var scaleColor = r.Curves?.FirstOrDefault(c => c.Kind == "color" && c.BindingHint == "ScaleColor" && c.Samples.Length >= 4);
                if (scaleColor == null || r.Color == null) continue;
                checkedRenderers++;
                Assert.False(
                    r.Color.Take(4).SequenceEqual(scaleColor.Samples.Take(4)),
                    $"{item.Name}/{r.Name}: Color was seeded from the ScaleColor curve it is then multiplied by");
            }
        }
        _ = checkedRenderers;
    }

    [Fact]
    public void NiagaraVfxReader_extracts_per_emitter_materials_subuv_stateless_and_curves()
    {
        var live = TryOpenLive();
        if (live == null) return;

        using var lib = live.Value.Lib;
        var pkgs = live.Value.Pkgs;
        var mats = live.Value.Mats;
        var reader = new NiagaraVfxReader(pkgs, mats);

        // 1. Multi-emitter distinctness + OverrideMaterials + 8x8 SubUV
        var smokePath = "SilverPalace/Content/ArtRes/EffectRes/Char/BOSS/Ashley/Skill/Attack11/NS_FX_BossAshley_Attack11_Smoke_700.uasset";
        var smoke = reader.Read(smokePath);
        Assert.NotNull(smoke);
        Assert.Equal(3, smoke!.Emitters.Count);
        Assert.Equal(3, smoke.Renderers.Count);
        var smokeSprite = smoke.Renderers.First(r => r.RendererKind == "sprite");
        Assert.Equal(8f, smokeSprite.SubImageSize[0]);
        Assert.Equal(8f, smokeSprite.SubImageSize[1]);
        Assert.All(smoke.Renderers, r => Assert.NotNull(r.Material));
        Assert.True(smoke.Renderers.Select(r => r.Material!.Name).Distinct(StringComparer.OrdinalIgnoreCase).Count() >= 3);

        // 2. Stateless one-shot emitter (AuraRing): exact Burst, Lifetime, MeshScale (Y-up), Curves, OverrideMaterial
        var auraPath = "SilverPalace/Content/ArtRes/EffectRes/Char/BOSS/Ashley/Skill/Attack5/State04/NS_FX_BossAshley_ATK05_AuraRing.uasset";
        var aura = reader.Read(auraPath);
        Assert.NotNull(aura);
        Assert.Single(aura!.Renderers);
        var auraR = aura.Renderers[0];
        Assert.Equal("Stateless", auraR.EmitterMode);
        Assert.Equal("moduleResolved", auraR.SimulationStatus);
        Assert.False(auraR.IsLooping);
        Assert.Equal(1, auraR.BurstCount);
        Assert.Equal(0.6f, auraR.LifetimeMin);
        Assert.NotNull(auraR.InitialSize);
        Assert.Equal(2.4f, auraR.InitialSize![0], 2);
        Assert.Equal(0.05f, auraR.InitialSize![1], 2); // UE Z=0.05 -> Three Y=0.05
        Assert.Equal(2.4f, auraR.InitialSize![2], 2);
        Assert.NotNull(auraR.Material);
        Assert.NotNull(auraR.Curves);
        Assert.True(auraR.Curves!.Count >= 2);
        Assert.All(auraR.Curves, c => Assert.True(c.Samples.Length >= c.ChannelCount * 2));

        // 3. Hybrid Ribbon + Stateless Sprite: units converted cm -> m once
        var ribbonPath = "SilverPalace/Content/ArtRes/EffectRes/Char/BOSS/Ashley/Skill/Attack01/State4/NS_BossAshley_ATK01_Ribbon.uasset";
        var ribbon = reader.Read(ribbonPath);
        Assert.NotNull(ribbon);
        Assert.Equal(2, ribbon!.Renderers.Count);
        var ribR = ribbon.Renderers.First(r => r.RendererKind == "ribbon");
        Assert.NotNull(ribR.Ribbon?.TilingLengthMeters);
        Assert.Equal(5.5f, ribR.Ribbon!.TilingLengthMeters!.Value, 2);
        var ribSprite = ribbon.Renderers.First(r => r.RendererKind == "sprite");
        Assert.Equal(-0.5f, ribSprite.CameraOffsetMeters);
        Assert.NotNull(ribSprite.InitialSize);
        Assert.Equal(5.0f, ribSprite.InitialSize![0], 2);

        // 4. Baked classic CPU emitter (Shot021a): 7x7 SubUV, null baked numeric fields (no fake defaults)
        var shotPath = "SilverPalace/Content/ArtRes/SeqRes/Chapter001/Act004/Sec001/Cut003_H/Shot021a/FX/Particles/NS_C001_A004_S001_C003_H_Shot021a_001.uasset";
        var shot = reader.Read(shotPath);
        Assert.NotNull(shot);
        Assert.Single(shot!.Renderers);
        Assert.Equal(7f, shot.Renderers[0].SubImageSize[0]);
        Assert.Equal(7f, shot.Renderers[0].SubImageSize[1]);
        Assert.Null(shot.Renderers[0].SpawnRate);
        Assert.Null(shot.Renderers[0].LifetimeMin);

        // 5. Coverage report
        var cov = reader.BuildCoverageReport(30);
        Assert.True(cov.TotalCatalogSystems > 1000);
        Assert.Equal(30, cov.SampledSystems);
        Assert.Equal(0, cov.FailedSystems);
        Assert.True(cov.TotalEmitters >= 30);
        Assert.NotEmpty(cov.TopModules);
    }

    [Fact]
    public void M_FX_Ash_materials_emit_ash_profile_and_linear_rg_colors()
    {
        var live = TryOpenLive();
        if (live == null) return;

        using var lib = live.Value.Lib;
        var pkgs = live.Value.Pkgs;
        var mats = live.Value.Mats;

        var ashPath = "SilverPalace/Content/ArtRes/EffectRes/Assets/Materials/Ash/MI_FX_Ash_301.uasset";
        var mi = pkgs.Load(ashPath).GetExports().OfType<CUE4Parse.UE4.Assets.Exports.Material.UMaterialInterface>().FirstOrDefault();
        Assert.NotNull(mi);

        var info = mats.Read(mi!);
        Assert.Equal("fxAsh", info.ShaderProfile);
        Assert.Null(info.FxBaseNew);
        Assert.Null(info.Opacity);
        Assert.NotNull(info.Ash);
        Assert.True(info.Ash!.ColorBright[0] > info.Ash.ColorDark[0]);
        Assert.Contains("T_Smoke_Subuv_010_D", info.BaseColor ?? "", StringComparison.OrdinalIgnoreCase);

        var dustPath = lib.Files.Keys.FirstOrDefault(k => k.EndsWith("NS_OPW_AirborneDust_002.uasset", StringComparison.OrdinalIgnoreCase));
        Assert.NotNull(dustPath);
        var vfx = new NiagaraVfxReader(pkgs, mats).Read(dustPath!);
        Assert.NotNull(vfx);
        var empty001 = vfx!.Renderers.FirstOrDefault(r => r.EmitterName == "Empty001");
        var empty004 = vfx.Renderers.FirstOrDefault(r => r.EmitterName == "Empty004");
        Assert.NotNull(empty001?.Material?.Ash);
        Assert.NotNull(empty004?.Material?.Ash);
        Assert.Equal("fxAsh", empty001!.Material!.ShaderProfile);
        Assert.Equal("fxAsh", empty004!.Material!.ShaderProfile);
        Assert.NotNull(empty001.Material.Ash!.DynamicParameterNames);
    }

    [Fact]
    public void MindPalace_MindGhost_and_RMFMP_materials_resolve_non_white_ghost_colors_and_rim()
    {
        var live = TryOpenLive();
        if (live == null) return;

        using var lib = live.Value.Lib;
        var pkgs = live.Value.Pkgs;
        var mats = live.Value.Mats;

        var ghostPaths = lib.Provider.Files.Values
            .Where(f => f.Extension == "uasset" && (
                (f.Path.Contains("/ArtRes/MindPalace/Interaction/", StringComparison.OrdinalIgnoreCase) && f.NameWithoutExtension.StartsWith("MI_Scene_MindGhost_", StringComparison.OrdinalIgnoreCase)) ||
                (f.Path.Contains("/ArtRes/MindPalace/RMFMP/Common/", StringComparison.OrdinalIgnoreCase) && f.NameWithoutExtension.StartsWith("MI_RMFMP_CombineTex", StringComparison.OrdinalIgnoreCase))))
            .Select(f => f.PathWithoutExtension)
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToArray();
        Assert.True(ghostPaths.Length >= 30, $"Expected 30+ MindGhost/RMFMP materials, found {ghostPaths.Length}");

        foreach (var path in ghostPaths)
        {
            var mi = pkgs.Load(path).GetExports().OfType<CUE4Parse.UE4.Assets.Exports.Material.UMaterialInterface>().FirstOrDefault();
            Assert.NotNull(mi);
            var info = mats.Read(mi!);
            Assert.Equal("mindGhost", info.ShaderProfile);
            Assert.Null(info.BaseColor);
            // Must not clip to plain white [1, 1, 1] when BaseMap is T_BaseMap_White placeholder.
            Assert.True(info.Color[0] < 0.5f && info.Color[1] < 0.5f && info.Color[2] < 0.5f,
                $"{path} resolved overly bright color [{info.Color[0]:0.##}, {info.Color[1]:0.##}, {info.Color[2]:0.##}]");
            Assert.NotNull(info.Sheen?.RimColor);
            Assert.True(info.Sheen!.RimStrength > 0f);
        }

        // Textured Mind Palace props inheriting M_Scene_MindGhost must keep their real BaseMap intact.
        var footprint = lib.Files.Keys.FirstOrDefault(k => k.EndsWith("MI_Int_MP_FootPrint_A_Stone_01.uasset", StringComparison.OrdinalIgnoreCase));
        Assert.NotNull(footprint);
        var fpMi = pkgs.Load(footprint!).GetExports().OfType<CUE4Parse.UE4.Assets.Exports.Material.UMaterialInterface>().FirstOrDefault();
        Assert.NotNull(fpMi);
        var fpInfo = mats.Read(fpMi!);
        Assert.NotNull(fpInfo.BaseColor);
        Assert.NotEqual("mindGhost", fpInfo.ShaderProfile);
    }
}

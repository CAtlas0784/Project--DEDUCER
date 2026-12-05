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

        var firePath = lib.Files.Keys.FirstOrDefault(k =>
            k.EndsWith("MI_MrWatchBurn_Hair01_A.uasset", StringComparison.OrdinalIgnoreCase) ||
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
}

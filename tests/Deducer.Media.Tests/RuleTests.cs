using CUE4Parse.UE4.Assets.Exports.Material;
using CUE4Parse.UE4.Objects.Core.Math;

namespace Deducer.Media.Tests;

public class RuleTests
{
    private static MaterialInfo Pbr(params (string, string)[] textures)
    {
        var p = new MaterialParameters { Name = "m", InstanceTextures = textures.Length, Blend = EBlendMode.BLEND_Masked };
        p.Textures.AddRange(textures);
        return MaterialRules.ToPbr(p, t => t == "" ? null : t, t => t.EndsWith("_Linear"));
    }

    [Fact] public void MapsByParameterName()
    {
        var m = Pbr(("NormalMap", "/x/T_A_N"), ("BaseMap", "/x/T_A_D"), ("MRA Map", "/x/T_A_MRA"), ("EmissiveMap", "/x/T_E_Linear"));
        Assert.Equal(("/x/T_A_D", "/x/T_A_N", "/x/T_A_MRA", "mra"), (m.BaseColor, m.Normal, m.Orm, m.OrmLayout));
        Assert.Null(m.Emissive);
        Assert.Equal(("masked", "/x/T_A_D"), (m.Blend, m.Opacity));
    }

    [Fact] public void PackedNormalAlsoServesAsOrm()
    {
        var m = Pbr(("BaseMap", "/x/T_A_D"), ("NRM", "/x/T_A_NRM"));
        Assert.Equal(("/x/T_A_NRM", "/x/T_A_NRM", "nrm"), (m.Normal, m.Orm, m.OrmLayout));
    }

    // A detail map never wins over the material's own base map...
    [Fact] public void SecondaryMapsAreNotTheMainMap() =>
        Assert.Equal("/x/T_A_D", Pbr(("DetailColorMap", "/x/T_Rust_D"), ("BaseMap", "/x/T_A_D")).BaseColor);

    // ...but layered scenery without one draws its tiled DetailColorMap, not plain white (fe61768).
    [Fact] public void LayeredSurfaceWithoutBaseMapUsesItsDetailMap() =>
        Assert.Equal("/x/T_Rust_D", Pbr(("DetailColorMap", "/x/T_Rust_D")).BaseColor);

    [Fact] public void WaterWithoutBaseMapTakesItsDeepColour()
    {
        var p = new MaterialParameters { Name = "MI_RiverWater_Opaque" };
        p.Vectors["Color Deep"] = new FLinearColor(.0075f, .02325f, .06f, 1);
        Assert.Equal([.0075f, .02325f, .06f, 1f], MaterialRules.ToPbr(p, _ => null, _ => false).Color);
    }

    [Fact] public void TintComesFromTheVector()
    {
        var p = new MaterialParameters { Name = "m" };
        p.Vectors["BaseColorTint"] = new FLinearColor(.5f, .25f, 1, 1);
        Assert.Equal([.5f, .25f, 1f, 1f], MaterialRules.ToPbr(p, _ => null, _ => false).Color);
    }

    [Theory, InlineData("Lip_Open", "mouth"), InlineData("EyeBrow_Up", "brow"), InlineData("L_Blink", "eye"), InlineData("Cheek", "other")]
    public void MorphGroups(string name, string group) => Assert.Equal(group, MorphRules.Group(name));

    private static readonly string[] Models =
    [
        "G/H/SetA/SK_One_C_Body01.uasset", "G/H/SetA/SK_One_C_Face01.uasset", "G/H/SetA/SK_One_C_Hair01.uasset", "G/H/SetA/SK_One_C_Hair02.uasset",
        "G/H/SetA/SK_One_C_Hat01.uasset", "G/H/SetA/SK_One_C_State01_Body01.uasset", "G/H/SetB/SK_One_U_Face01.uasset", "G/H/SetB/SK_One_U_Body01.uasset",
        "G/H/SetA/SK_Two_C_Face01.uasset", "G/Z/SK_One_C_Face01.uasset",
    ];

    private static string[] Parts(string path) => CharacterRules.Assemble(path, Models).Select(p => $"{p.Role}:{p.Path}").ToArray();

    [Fact] public void BodyGetsItsOwnParts() => Assert.Equal(
        ["body:G/H/SetA/SK_One_C_Body01.uasset", "face:G/H/SetA/SK_One_C_Face01.uasset", "hair:G/H/SetA/SK_One_C_Hair01.uasset",
         "hat:G/H/SetA/SK_One_C_Hat01.uasset"], Parts(Models[0]));

    [Fact] public void StateBodyReusesThePlainParts() => Assert.Equal(4, Parts(Models[5]).Length);

    [Fact] public void ShowBodyKeepsItsFaceAndBorrowsTheRest()
    {
        var parts = Parts("G/H/SetB/SK_One_U_Body01.uasset");
        Assert.Contains("face:G/H/SetB/SK_One_U_Face01.uasset", parts);
        Assert.Contains("hat:G/H/SetA/SK_One_C_Hat01.uasset", parts);
    }

    [Fact] public void OtherPartsStandAlone() => Assert.Equal(["face:" + Models[1]], Parts(Models[1]));
}

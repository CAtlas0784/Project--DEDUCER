namespace Deducer.Media;

public sealed record FxBaseNewParams(
    float[]? BaseColorCtrl = null,
    float[]? BaseOffset = null,
    bool BaseRadialUv = false,
    float BaseDistortion = 0f,
    float BaseDesaturation = 0f,
    string? AddColorTexture = null,
    float[]? AddColorCtrl = null,
    float[]? AddOffset = null,
    float[]? AddChannelSelect = null,
    bool AddRadialUv = false,
    float AddDistortion = 0f,
    float AddAlphaAddOrMulti = 1f,
    float AddColorAddOrMulti = 1f,
    string? DistortionTexture = null,
    float[]? DistortionCtrl = null,
    bool DistortionRadialUv = false,
    float[]? DistortionIntensity = null,
    float[]? DistortionChannelMask = null,
    string? MaskTexture = null,
    float[]? MaskCtrl = null,
    float[]? MaskOffset = null,
    float[]? MaskChannelSelect = null,
    string? DissolveTexture = null,
    float[]? DissolveCtrl = null,
    bool DissolveRadialUv = false,
    float DissolveDistortion = 0f,
    float[]? DissolveChannelSelect = null,
    float DissolveControl = 0f,
    float DissolveEdgeSharpness = 5f,
    float[]? DissolveEdgeColor = null,
    bool FresnelFade = false,
    float FresnelPower = 2.5f,
    string[]? DynamicParameterNames = null);

public sealed record CharacterShaderParams(
    string? LightingBlendMask = null,
    float? DividingLineOffset = null,
    float[]? DividingLineColor = null,
    float? FresnelLightStrength = null,
    float[]? FresnelLightColor = null,
    float? FresnelShadeStrength = null,
    float[]? FresnelShadeColor = null,
    float? RimFraction = null,
    float? RimExponent = null);

/// <summary>
/// The gloss of Silver Palace's pearl skin, crystal and liquid silver materials: a matcap (the reflection, looked up by
/// the view-space normal) with its strength on the lit and shaded side, and a coloured rim.
/// </summary>
public sealed record SheenParams(string? Matcap, float MatcapLight, float MatcapShade, float[]? RimColor, float RimStrength, float RimWidth, float RimSmooth, bool Metal = false);

/// <summary>M_FX_Ash particles: R is smoke thickness, G is dissolve ramp, ColorBright/ColorDark interpolate via R.</summary>
public sealed record AshParams(float[] ColorDark, float[] ColorBright, string[]? DynamicParameterNames = null);

/// <summary>
/// Foliage "Lut" materials (M_Foliage and kin with the static switch UseLut): the colours of the atlas (DA) are not colours but
/// a lookup. Per pixel, where the packed normal map's blue channel (NR.b) is on, the colour is
/// <c>LUT(u = DA.r, v = (RowStart + slot * RowsPerSlot + 0.5) / 1024)</c> with <c>slot = max(round(LutNum * NR.b) - 1, 0)</c>;
/// where it is off (bark) the DA colour is used as it is. RowStart / RowsPerSlot come from the placement's custom primitive
/// data (float 5 of M_Foliage: the integer part is the first row, or the first block of 4 rows when the fraction is 0).
/// <paramref name="PlaceholderSpecies"/>: the placement's value is not known here, so RowStart is a placeholder green ramp.
/// </summary>
public sealed record FoliageLutParams(string Lut, float LutNum, float RowStart, float RowsPerSlot, bool PlaceholderSpecies);

public sealed record MaterialInfo(string Name, string? BaseColor, string? Normal, string? Orm, string? OrmLayout, string? Emissive,
    string? Opacity, float[] Color, float Metallic, float Roughness, string Blend, float AlphaCutoff, bool DoubleSided,
    string ShadingModel = "defaultLit",
    string ShaderProfile = "standard",
    string? ParentPath = null,
    string? EmissiveMask = null,
    float[]? EmissiveColor = null,
    float? FrontHairOpacity = null,
    float[]? UvTransform = null,
    float[]? Flipbook = null,
    float[]? Fresnel = null,
    IReadOnlyList<string>? Warnings = null,
    FxBaseNewParams? FxBaseNew = null,
    CharacterShaderParams? CharacterShader = null,
    /// <summary>Fake cloud / light cards (MIT_Fake_Cloud…): fully faded out when the camera is this close, in metres.</summary>
    float? CameraFadeDistance = null,
    SheenParams? Sheen = null,
    AshParams? Ash = null,
    FoliageLutParams? FoliageLut = null);

public sealed record MeshSection(int Material, int First, int Count);

public sealed class MeshLod
{
    public required float[] Position { get; init; }
    public required float[] Normal { get; init; }
    /// <summary>xyz plus bitangent sign.</summary>
    public required float[] Tangent { get; init; }
    public required float[][] Uvs { get; init; }
    public byte[]? Color { get; init; }
    public ushort[]? SkinIndex { get; init; }
    public float[]? SkinWeight { get; init; }
    public required uint[] Index { get; init; }
    public required MeshSection[] Sections { get; init; }
    /// <summary>The LOD's number in the asset. Stripped LODs are not kept, so this can be larger than its position.</summary>
    public int Source { get; init; }
    public int VertexCount => Position.Length / 3;
}

public sealed record MeshBone(string Name, int Parent, float[] T, float[] R, float[] S);
public sealed record MeshMorph(string Name, string Group, uint[] Index, float[] Delta);

public sealed class MeshData
{
    public required string Name { get; init; }
    public required string Kind { get; init; }
    public required IReadOnlyList<MaterialInfo> Materials { get; init; }
    public required IReadOnlyList<MeshLod> Lods { get; init; }
    public IReadOnlyList<MeshBone> Bones { get; init; } = [];
    public IReadOnlyList<MeshMorph> Morphs { get; init; } = [];
    /// <summary>
    /// Unreal's LOD switch points (RenderData.ScreenSize), one per LOD number: LOD i is drawn while the mesh's
    /// screen size is below ScreenSize[i]. Null when they could not be read.
    /// </summary>
    public float[]? ScreenSize { get; init; }
    /// <summary>The lowest LOD number the game draws (UStaticMesh.MinLOD).</summary>
    public int MinLod { get; init; }

    public (float[] Min, float[] Max) Bounds()
    {
        float[] min = [float.MaxValue, float.MaxValue, float.MaxValue], max = [float.MinValue, float.MinValue, float.MinValue];
        var p = Lods[0].Position;
        for (var i = 0; i < p.Length; i++)
        {
            min[i % 3] = Math.Min(min[i % 3], p[i]);
            max[i % 3] = Math.Max(max[i % 3], p[i]);
        }
        return p.Length == 0 ? (new float[3], new float[3]) : (min, max);
    }

    public byte[] ToDmdl()
    {
        var blob = new BlobBuilder();
        var (min, max) = Bounds();
        var lods = Lods.Select(l => new
        {
            l.VertexCount,
            Position = blob.Add(l.Position),
            Normal = blob.Add(l.Normal),
            Tangent = blob.Add(l.Tangent),
            Uvs = l.Uvs.Select(u => blob.Add(u)).ToArray(),
            Color = l.Color == null ? null : blob.Add(l.Color),
            SkinIndex = l.SkinIndex == null ? null : blob.Add(l.SkinIndex),
            SkinWeight = l.SkinWeight == null ? null : blob.Add(l.SkinWeight),
            Index = blob.Add(l.Index),
            l.Sections,
            l.Source,
        }).ToArray();
        var morphs = Morphs.Select(m => new { m.Name, m.Group, Index = blob.Add(m.Index), Delta = blob.Add(m.Delta) }).ToArray();
        return Container.Pack("DMDL", new { Name, Kind, Bounds = new { min, max }, Materials, Lods = lods, Bones, Morphs = morphs, ScreenSize, MinLod }, blob);
    }
}

/// <summary>
/// Unreal's triangles are clockwise in its left-handed space. Mirroring into three.js space already makes them
/// counter-clockwise, so the index order is kept.
/// </summary>
internal static class Winding
{
    /// <summary>Share of triangles whose counter-clockwise face normal agrees with the vertex normals.</summary>
    public static double OutwardShare(MeshLod lod)
    {
        long agree = 0, total = 0;
        for (var i = 0; i + 2 < lod.Index.Length; i += 3)
        {
            var d = Agreement(lod, i);
            if (Math.Abs(d) < 1e-12) continue;
            total++;
            if (d > 0) agree++;
        }
        return total == 0 ? 1 : (double)agree / total;
    }

    private static double Agreement(MeshLod lod, int i)
    {
        int a = (int)lod.Index[i] * 3, b = (int)lod.Index[i + 1] * 3, c = (int)lod.Index[i + 2] * 3;
        var p = lod.Position;
        var n = lod.Normal;
        double ux = p[b] - p[a], uy = p[b + 1] - p[a + 1], uz = p[b + 2] - p[a + 2];
        double vx = p[c] - p[a], vy = p[c + 1] - p[a + 1], vz = p[c + 2] - p[a + 2];
        double fx = uy * vz - uz * vy, fy = uz * vx - ux * vz, fz = ux * vy - uy * vx;
        return fx * (n[a] + n[b] + n[c]) + fy * (n[a + 1] + n[b + 1] + n[c + 1]) + fz * (n[a + 2] + n[b + 2] + n[c + 2]);
    }
}

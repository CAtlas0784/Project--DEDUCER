using CUE4Parse.UE4.Assets.Exports.Material;
using CUE4Parse.UE4.Assets.Exports.Texture;
using CUE4Parse.UE4.Assets.Objects;
using CUE4Parse.UE4.Objects.Core.Math;
using CUE4Parse.UE4.Objects.UObject;

namespace Deducer.Media;

public sealed record MaterialScalarParam(string Name, float Value, string DefinedIn);

public sealed record MaterialVectorParam(string Name, float[] Rgba, string Hex, string DefinedIn);

public sealed record MaterialTextureParam(
    string Name,
    string? ObjectPath,
    string? FilePath,
    string? MappedChannel,
    string DefinedIn);

public sealed record MaterialSwitchParam(string Name, bool Value, string DefinedIn);

public sealed record MaterialPropertyClassification(string Property, string Status, string Note);

public sealed record MaterialPreviewData(
    string Name,
    string ClassName,
    string FilePath,
    string? ParentObjectPath,
    string? ParentFilePath,
    string BlendMode,
    string ShadingModel,
    bool TwoSided,
    float? OpacityMaskClipValue,
    MaterialInfo Pbr,
    IReadOnlyList<MaterialScalarParam> Scalars,
    IReadOnlyList<MaterialVectorParam> Vectors,
    IReadOnlyList<MaterialTextureParam> Textures,
    IReadOnlyList<MaterialSwitchParam> StaticSwitches,
    IReadOnlyList<string> MappedChannels,
    IReadOnlyList<string> UnsupportedProperties,
    IReadOnlyList<MaterialPropertyClassification>? Classifications = null);

/// <summary>Builds interactive 3D preview data for UMaterial and UMaterialInstanceConstant, honestly listing unsupported shader features.</summary>
public sealed class MaterialPreviewReader(Packages packages, MaterialReader materialReader)
{
    public MaterialPreviewData? ReadPreview(string path)
    {
        var filePath = packages.FilePath(path);
        if (filePath == null) return null;
        var mat = packages.Load(filePath).GetExports().OfType<UMaterialInterface>().FirstOrDefault();
        if (mat == null) return null;

        var pbr = materialReader.Read(mat);

        var chain = CollectChain(mat);
        var rootMat = chain.LastOrDefault();

        string? parentObj = null;
        string? parentFile = null;
        if (mat.TryGetValue<FPackageIndex>(out var parentIdx, "Parent") && parentIdx is { IsNull: false })
        {
            parentObj = Packages.ObjectPath(parentIdx);
            parentFile = packages.FilePath(parentIdx);
        }

        var blendMode = pbr.Blend;
        var twoSided = pbr.DoubleSided;
        var shadingModel = "DefaultLit";
        float? clipValue = null;

        // Walk root -> child so child BasePropertyOverrides win
        foreach (var node in ((IEnumerable<UMaterialInterface>)chain).Reverse())
        {
            if (node.Properties.FirstOrDefault(p => p.Name.Text == "BlendMode")?.Tag?.GenericValue is { } bm)
                blendMode = bm.ToString() ?? blendMode;
            if (node.Properties.FirstOrDefault(p => p.Name.Text == "ShadingModel")?.Tag?.GenericValue is { } sm)
                shadingModel = sm.ToString() ?? shadingModel;
            if (node.Properties.FirstOrDefault(p => p.Name.Text == "TwoSided")?.Tag?.GenericValue is bool ts)
                twoSided = ts;

            if (UnwrapStruct(node.Properties.FirstOrDefault(p => p.Name.Text == "BasePropertyOverrides")?.Tag?.GenericValue) is FStructFallback bpo)
            {
                if (bpo.Properties.FirstOrDefault(p => p.Name.Text == "BlendMode")?.Tag?.GenericValue is { } obm)
                    blendMode = obm.ToString() ?? blendMode;
                if (bpo.Properties.FirstOrDefault(p => p.Name.Text == "ShadingModel")?.Tag?.GenericValue is { } osm)
                    shadingModel = osm.ToString() ?? shadingModel;
                if (bpo.Properties.FirstOrDefault(p => p.Name.Text == "TwoSided")?.Tag?.GenericValue is bool ots)
                    twoSided = ots;
                if (bpo.Properties.FirstOrDefault(p => p.Name.Text == "OpacityMaskClipValue")?.Tag?.GenericValue is float ocv)
                    clipValue = ocv;
            }
        }

        var scalars = new Dictionary<string, MaterialScalarParam>(StringComparer.OrdinalIgnoreCase);
        var vectors = new Dictionary<string, MaterialVectorParam>(StringComparer.OrdinalIgnoreCase);
        var textures = new Dictionary<string, MaterialTextureParam>(StringComparer.OrdinalIgnoreCase);
        var switches = new Dictionary<string, MaterialSwitchParam>(StringComparer.OrdinalIgnoreCase);

        foreach (var node in ((IEnumerable<UMaterialInterface>)chain).Reverse())
        {
            var owner = node.Name;
            ReadScalarParams(node, owner, scalars);
            ReadVectorParams(node, owner, vectors);
            ReadTextureParams(node, owner, textures, pbr);
            ReadStaticSwitches(node, owner, switches);
        }

        var mapped = new List<string>();
        if (pbr.BaseColor != null || pbr.Color is { Length: > 0 }) mapped.Add("BaseColor");
        if (pbr.Normal != null) mapped.Add("Normal");
        if (pbr.Orm != null) mapped.Add($"ORM ({pbr.OrmLayout ?? "R/M/AO"})");
        else
        {
            mapped.Add($"Roughness ({pbr.Roughness:0.##})");
            mapped.Add($"Metallic ({pbr.Metallic:0.##})");
        }
        if (pbr.Emissive != null) mapped.Add("Emissive");
        if (pbr.Opacity != null) mapped.Add("Opacity");
        if (pbr.DoubleSided) mapped.Add("DoubleSided");
        if (pbr.Blend != "Opaque") mapped.Add($"Blend ({pbr.Blend})");

        var unsupported = BuildUnsupportedList(mat, rootMat, shadingModel, blendMode, scalars.Values, vectors.Values, textures.Values, switches.Values, pbr);
        var classifications = BuildClassifications(shadingModel, blendMode, textures.Values, pbr);

        return new MaterialPreviewData(
            mat.Name,
            mat.ExportType,
            filePath,
            parentObj,
            parentFile,
            NormalizeEnum(blendMode),
            NormalizeEnum(shadingModel),
            twoSided,
            clipValue,
            pbr,
            scalars.Values.OrderBy(x => x.Name, StringComparer.OrdinalIgnoreCase).ToList(),
            vectors.Values.OrderBy(x => x.Name, StringComparer.OrdinalIgnoreCase).ToList(),
            textures.Values.OrderBy(x => x.Name, StringComparer.OrdinalIgnoreCase).ToList(),
            switches.Values.OrderBy(x => x.Name, StringComparer.OrdinalIgnoreCase).ToList(),
            mapped,
            unsupported,
            classifications);
    }

    private static IReadOnlyList<MaterialPropertyClassification> BuildClassifications(
        string shadingModel,
        string blendMode,
        IEnumerable<MaterialTextureParam> textures,
        MaterialInfo pbr)
    {
        var normShade = NormalizeEnum(shadingModel);
        var normBlend = NormalizeEnum(blendMode);
        var missingTex = textures.Where(t => t.FilePath == null && t.ObjectPath != null).ToArray();
        var hasUvAnim = pbr.UvTransform != null || pbr.Flipbook != null;
        var list = new List<MaterialPropertyClassification>
        {
            new("Base Color", pbr.BaseColor != null ? "CorrectlySupported" : "Approximated", pbr.BaseColor != null ? "Base texture + clamped tint mapped." : "Scalar color tint only."),
            new("Normal", pbr.Normal != null ? "CorrectlySupported" : "Untested", pbr.Normal != null ? "BC5 tangent-space normal reconstruction." : "No normal map assigned."),
            new("Roughness", pbr.Orm != null ? "CorrectlySupported" : "Approximated", pbr.Orm != null ? $"Packed ORM channel ({pbr.OrmLayout ?? "mra"})." : $"Scalar fallback ({pbr.Roughness:0.##})."),
            new("Metallic", pbr.Orm != null ? "CorrectlySupported" : "Approximated", pbr.Orm != null ? $"Packed ORM channel ({pbr.OrmLayout ?? "mra"})." : $"Scalar fallback ({pbr.Metallic:0.##})."),
            new("Specular", "Approximated", "Standard dielectric F0 via PBR metallic/roughness."),
            new("Opacity / Opacity Mask", pbr.Opacity != null ? "CorrectlySupported" : "Untested", pbr.Opacity != null ? $"Alpha mask/channel active (cutoff {pbr.AlphaCutoff:0.##})." : "Opaque surface."),
            new("Emissive", (pbr.Emissive != null || pbr.EmissiveMask != null) ? (pbr.ShaderProfile == "emissiveFire" ? "Approximated" : "CorrectlySupported") : "Untested",
                pbr.EmissiveMask != null ? "Linear emissive mask + HDR tint applied." : pbr.Emissive != null ? "Emissive texture applied." : "No emissive map."),
            new("Two-Sided Rendering", "CorrectlySupported", pbr.DoubleSided ? "DoubleSide enabled." : "FrontSide culling."),
            new("Blend Mode", normBlend is "Opaque" or "Masked" or "Translucent" or "Additive" ? "CorrectlySupported" : "Approximated", $"{normBlend} -> profile '{pbr.ShaderProfile}'."),
            new("Shading Model", normShade is "DefaultLit" or "Unlit" ? "CorrectlySupported" : "Approximated", $"{normShade} -> WebGL PBR / Blender Principled BSDF."),
            new("UV Transformations", hasUvAnim ? "Approximated" : "CorrectlySupported", hasUvAnim ? "UV scale/offset/panner/flipbook reconstructed." : "Standard UV0."),
            new("Texture Channels", "CorrectlySupported", "sRGB vs linear color-space + ORM channel unpacking."),
            new("Vertex Color", "CorrectlySupported", "Vertex COLOR_0 attribute preserved."),
            new("Fresnel", pbr.Fresnel != null ? "Approximated" : "Untested", pbr.Fresnel != null ? "Rim Fresnel exponent/intensity approximated." : "Not used."),
            new("Depth Fade / Refraction / WPO", "Unsupported", "Cooked UE HLSL node expressions (DepthFade, Refraction, WPO) are stripped in shipping builds."),
            new("Static Switches & Permutations", "Unsupported", "Cooked HLSL static permutations cannot be dynamically recompiled."),
        };
        if (missingTex.Length > 0)
            list.Add(new("Texture Dependencies", "MissingDependency", $"{missingTex.Length} referenced texture(s) unresolved in mounted VFS."));
        return list;
    }

    private static List<UMaterialInterface> CollectChain(UMaterialInterface start)
    {
        var chain = new List<UMaterialInterface>();
        var visited = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        UMaterialInterface? cur = start;
        for (var i = 0; i < 16 && cur != null; i++)
        {
            var key = cur.GetPathName();
            if (!visited.Add(key)) break;
            chain.Add(cur);
            if (!cur.TryGetValue<FPackageIndex>(out var parent) || parent == null || parent.IsNull) break;
            if (!parent.TryLoad<UMaterialInterface>(out var next)) break;
            cur = next;
        }
        return chain;
    }

    private static FStructFallback? UnwrapStruct(object? val) => val switch
    {
        FStructFallback fb => fb,
        FScriptStruct ss => ss.StructType as FStructFallback,
        _ => null,
    };

    private static void ReadScalarParams(UMaterialInterface node, string owner, Dictionary<string, MaterialScalarParam> dest)
    {
        if (node.Properties.FirstOrDefault(p => p.Name.Text == "ScalarParameterValues")?.Tag?.GenericValue is not UScriptArray arr) return;
        foreach (var item in arr.Properties)
        {
            if (UnwrapStruct(item?.GenericValue) is not FStructFallback st) continue;
            var name = ReadParamName(st);
            if (name == null) continue;
            if (st.Properties.FirstOrDefault(p => p.Name.Text == "ParameterValue")?.Tag?.GenericValue is float v)
                dest[name] = new MaterialScalarParam(name, v, owner);
        }
    }

    private static void ReadVectorParams(UMaterialInterface node, string owner, Dictionary<string, MaterialVectorParam> dest)
    {
        if (node.Properties.FirstOrDefault(p => p.Name.Text == "VectorParameterValues")?.Tag?.GenericValue is not UScriptArray arr) return;
        foreach (var item in arr.Properties)
        {
            if (UnwrapStruct(item?.GenericValue) is not FStructFallback st) continue;
            var name = ReadParamName(st);
            if (name == null) continue;
            var rawVal = st.Properties.FirstOrDefault(p => p.Name.Text == "ParameterValue")?.Tag?.GenericValue;
            if (rawVal is FScriptStruct fs) rawVal = fs.StructType;
            if (rawVal is FLinearColor c)
                dest[name] = new MaterialVectorParam(name, [c.R, c.G, c.B, c.A], c.Hex, owner);
        }
    }

    private void ReadTextureParams(UMaterialInterface node, string owner, Dictionary<string, MaterialTextureParam> dest, MaterialInfo pbr)
    {
        if (node.Properties.FirstOrDefault(p => p.Name.Text == "TextureParameterValues")?.Tag?.GenericValue is not UScriptArray arr) return;
        foreach (var item in arr.Properties)
        {
            if (UnwrapStruct(item?.GenericValue) is not FStructFallback st) continue;
            var name = ReadParamName(st);
            if (name == null) continue;
            var texIdx = st.Properties.FirstOrDefault(p => p.Name.Text == "ParameterValue")?.Tag?.GenericValue as FPackageIndex;
            var objPath = Packages.ObjectPath(texIdx);
            var filePath = packages.FilePath(texIdx);
            var mapped = ClassifyMappedChannel(filePath, pbr);
            dest[name] = new MaterialTextureParam(name, objPath, filePath, mapped, owner);
        }
    }

    private static void ReadStaticSwitches(UMaterialInterface node, string owner, Dictionary<string, MaterialSwitchParam> dest)
    {
        if (UnwrapStruct(node.Properties.FirstOrDefault(p => p.Name.Text is "StaticParametersRuntime" or "StaticParameters")?.Tag?.GenericValue) is not FStructFallback sp) return;
        if (sp.Properties.FirstOrDefault(p => p.Name.Text == "StaticSwitchParameters")?.Tag?.GenericValue is not UScriptArray arr) return;
        foreach (var item in arr.Properties)
        {
            if (UnwrapStruct(item?.GenericValue) is not FStructFallback st) continue;
            var name = ReadParamName(st);
            if (name == null) continue;
            var val = st.Properties.FirstOrDefault(p => p.Name.Text == "Value")?.Tag?.GenericValue is true;
            dest[name] = new MaterialSwitchParam(name, val, owner);
        }
    }

    private static string? ReadParamName(FStructFallback st)
    {
        if (UnwrapStruct(st.Properties.FirstOrDefault(p => p.Name.Text == "ParameterInfo")?.Tag?.GenericValue) is FStructFallback info)
            return info.Properties.FirstOrDefault(p => p.Name.Text == "Name")?.Tag?.GenericValue?.ToString();
        return st.Properties.FirstOrDefault(p => p.Name.Text == "ParameterName")?.Tag?.GenericValue?.ToString();
    }

    private static string? ClassifyMappedChannel(string? filePath, MaterialInfo pbr)
    {
        if (filePath == null) return null;
        if (string.Equals(filePath, pbr.BaseColor, StringComparison.OrdinalIgnoreCase)) return "BaseColor";
        if (string.Equals(filePath, pbr.Normal, StringComparison.OrdinalIgnoreCase)) return "Normal";
        if (string.Equals(filePath, pbr.Orm, StringComparison.OrdinalIgnoreCase)) return "ORM";
        if (string.Equals(filePath, pbr.Emissive, StringComparison.OrdinalIgnoreCase)) return "Emissive";
        if (string.Equals(filePath, pbr.Opacity, StringComparison.OrdinalIgnoreCase)) return "Opacity";
        return null;
    }

    private static List<string> BuildUnsupportedList(
        UMaterialInterface mat,
        UMaterialInterface? rootMat,
        string shadingModel,
        string blendMode,
        IEnumerable<MaterialScalarParam> scalars,
        IEnumerable<MaterialVectorParam> vectors,
        IEnumerable<MaterialTextureParam> textures,
        IEnumerable<MaterialSwitchParam> switches,
        MaterialInfo pbr)
    {
        var list = new List<string>();
        var normShading = NormalizeEnum(shadingModel);
        if (!normShading.Equals("DefaultLit", StringComparison.OrdinalIgnoreCase) &&
            !normShading.Equals("Unlit", StringComparison.OrdinalIgnoreCase))
            list.Add($"ShadingModel '{normShading}' is approximated with standard PBR lighting (Three.js MeshStandardMaterial).");

        var normBlend = NormalizeEnum(blendMode);
        if (normBlend.Contains("Modulate", StringComparison.OrdinalIgnoreCase) ||
            normBlend.Contains("AlphaComposite", StringComparison.OrdinalIgnoreCase))
            list.Add($"BlendMode '{normBlend}' has no exact Three.js MeshStandardMaterial equivalent.");

        var unmappedTex = textures.Where(t => t.MappedChannel == null).Select(t => t.Name).ToList();
        if (unmappedTex.Count > 0)
            list.Add($"Unmapped Texture parameters (masks / LUTs / anime ramps / WPO): {string.Join(", ", unmappedTex.Take(12))}{(unmappedTex.Count > 12 ? $" (+{unmappedTex.Count - 12} more)" : "")}.");

        var shaderParams = scalars.Select(s => s.Name).Concat(vectors.Select(v => v.Name))
            .Where(n => !n.Contains("Roughness", StringComparison.OrdinalIgnoreCase) &&
                        !n.Contains("Metallic", StringComparison.OrdinalIgnoreCase) &&
                        !n.Contains("BaseColor", StringComparison.OrdinalIgnoreCase) &&
                        !n.Equals("Color", StringComparison.OrdinalIgnoreCase))
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToList();
        if (shaderParams.Count > 0)
            list.Add($"Custom scalar/vector shader parameters not executed by WebGL PBR: {string.Join(", ", shaderParams.Take(14))}{(shaderParams.Count > 14 ? $" (+{shaderParams.Count - 14} more)" : "")}.");

        if (switches.Any())
            list.Add($"Static shader switches ({switches.Count()}) represent cooked HLSL permutations that cannot be dynamically recompiled in preview.");

        if (mat is UMaterial || rootMat is UMaterial)
            list.Add("Custom Unreal node graphs (WorldPositionOffset, custom HLSL nodes, UV panning/distortions) are stripped in cooked builds and not evaluated in Three.js.");

        return list;
    }

    private static string NormalizeEnum(string s)
    {
        var idx = s.LastIndexOf("::", StringComparison.Ordinal);
        return idx >= 0 ? s[(idx + 2)..] : s;
    }
}

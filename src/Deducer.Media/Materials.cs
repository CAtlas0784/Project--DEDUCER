using System.Collections.Concurrent;
using CUE4Parse.UE4.Assets.Exports.Material;
using CUE4Parse.UE4.Assets.Exports.Texture;
using CUE4Parse.UE4.Assets.Objects;
using CUE4Parse.UE4.Objects.Core.Math;
using CUE4Parse.UE4.Objects.UObject;

namespace Deducer.Media;

/// <summary>A parameter set collected from a material instance and its parents, nearest first.</summary>
public sealed class MaterialParameters
{
    public string Name { get; set; } = "";
    /// <summary>Parameter name to texture object path.</summary>
    public List<(string Name, string Path)> Textures { get; } = [];
    /// <summary>How many of <see cref="Textures"/> come from instances; the rest are defaults of the base material.</summary>
    public int InstanceTextures { get; set; }
    public Dictionary<string, float> Scalars { get; } = new(StringComparer.OrdinalIgnoreCase);
    public Dictionary<string, FLinearColor> Vectors { get; } = new(StringComparer.OrdinalIgnoreCase);
    public EBlendMode? Blend { get; set; }
    public bool? TwoSided { get; set; }
    public float? Clip { get; set; }
}

/// <summary>Name rules that turn a game material into a plain PBR description.</summary>
public static class MaterialRules
{
    private static readonly string[] BaseNames = ["basemap", "basecolormap", "basecolortexture", "basecolor", "basetexture", "basetex", "diffusemap", "diffuse", "diffusetexture", "albedomap", "albedo", "colormap", "texture", "tex", "maintex"];
    private static readonly string[] NormalNames = ["normalmap", "normal", "basenormalmap", "normaltexture", "texnormal", "nrm", "nmr", "nr"];
    private static readonly string[] OrmNames = ["mramap", "mra", "mrae", "mraemap", "ormmap", "orm", "armmap"];
    private static readonly string[] EmissiveNames = ["emissivemap", "emissive", "emissivetexture", "emissivetex"];
    private static readonly string[] TintNames = ["basecolortint", "basemapcolor", "basecolor", "basecolorcolor", "tint", "colortint", "diffusecolor", "maincolor"];
    private static readonly string[] BaseSuffix = ["d", "da"], NormalSuffix = ["n", "nrm", "nmr", "nr", "ns"], OrmSuffix = ["mra", "mrae"], EmissiveSuffix = ["e"];

    public static string Normalize(string name) => new(name.Where(char.IsLetterOrDigit).Select(char.ToLowerInvariant).ToArray());

    /// <summary>Last <c>_part</c> of a texture name, lower case.</summary>
    public static string Suffix(string path)
    {
        var name = path[(path.LastIndexOf('/') + 1)..];
        var dot = name.IndexOf('.');
        if (dot >= 0) name = name[..dot];
        var cut = name.LastIndexOf('_');
        return cut < 0 ? "" : name[(cut + 1)..].ToLowerInvariant();
    }

    /// <summary>
    /// Channel order from the texture suffixes, checked against channel averages (nr / ns are only a guess): mra = metallic, roughness, AO; nrm = normal xy, roughness, metallic;
    /// nmr = normal xy, metallic, roughness; nr / ns = normal xy, mask, roughness; mrae = mra plus an emissive mask.
    /// </summary>
    public static string? Layout(string? path) => path == null ? null : Suffix(path) switch
    {
        "mra" => "mra",
        "mrae" => "mrae",
        "nrm" => "nrm",
        "nmr" => "nmr",
        "nr" or "ns" => "nr",
        _ => null,
    };

    private static string? Pick(MaterialParameters p, string[] names, string[] suffixes, Func<string, bool>? accept = null)
    {
        bool Ok(string path) => accept == null || accept(path);
        foreach (var wanted in names)
            foreach (var (name, path) in p.Textures.Take(p.InstanceTextures))
                if (Normalize(name) == wanted && Ok(path)) return path;
        foreach (var suffix in suffixes)
            foreach (var (name, path) in p.Textures.Take(p.InstanceTextures))
                // Secondary maps share the suffixes of the main map.
                if (Suffix(path) == suffix && Ok(path) && !IsSecondary(name)) return path;
        foreach (var wanted in names)
            foreach (var (name, path) in p.Textures.Skip(p.InstanceTextures))
                if (Normalize(name) == wanted && Ok(path)) return path;
        return null;
    }

    private static bool IsSecondary(string parameter)
    {
        var n = Normalize(parameter);
        return n.Contains("detail") || n.Contains("rust") || n.Contains("dirt") || n.Contains("noise") || n.Contains("mask") || n.Contains("jitter")
               || n.Contains("caustic") || n.Contains("refract") || n.Contains("dissolve") || n.Contains("distortion") || n.Contains("offset") || n.Contains("rain")
               || n.Contains("drop") || n.Contains("wet") || n.Contains("mobile") || n.Contains("crystal") || n.Contains("sparkle");
    }

    /// <param name="linear">Whether a texture is stored without sRGB; such emissive textures are masks, not colours.</param>
    public static MaterialInfo ToPbr(MaterialParameters p, Func<string, string?> file, Func<string, bool> linear)
    {
        var baseColor = file(Pick(p, BaseNames, BaseSuffix) ?? "");
        var normal = file(Pick(p, NormalNames, NormalSuffix) ?? "");
        var orm = file(Pick(p, OrmNames, OrmSuffix) ?? "");
        var layout = orm == null ? null : Layout(orm) ?? "mra";
        if (orm == null && Layout(normal) is { } packed) (orm, layout) = (normal, packed);
        var emissive = file(Pick(p, EmissiveNames, EmissiveSuffix, path => !linear(path)) ?? "");
        var blend = p.Blend switch
        {
            EBlendMode.BLEND_Masked => "masked",
            EBlendMode.BLEND_Translucent or EBlendMode.BLEND_AlphaComposite or EBlendMode.BLEND_TranslucentColoredTransmittance => "translucent",
            EBlendMode.BLEND_Additive => "additive",
            EBlendMode.BLEND_Modulate => "modulate",
            _ => "opaque",
        };
        float[] color = [1, 1, 1, 1];
        foreach (var name in TintNames)
        {
            var hit = p.Vectors.FirstOrDefault(v => Normalize(v.Key) == name);
            if (hit.Key == null) continue;
            color = [hit.Value.R, hit.Value.G, hit.Value.B, 1];
            break;
        }
        return new MaterialInfo(p.Name, baseColor, normal, orm, layout, emissive, blend is "masked" or "translucent" ? baseColor : null, color,
            orm == null ? 0 : 1, orm == null ? 0.8f : 1, blend, p.Clip ?? 0.3333f, p.TwoSided ?? false);
    }
}

public sealed class MaterialReader(Packages packages)
{
    private const int MaxCacheEntries = 4096;
    private readonly ConcurrentDictionary<string, MaterialInfo> _cache = new(StringComparer.OrdinalIgnoreCase);

    public static MaterialInfo Default(string name) => new(name, null, null, null, null, null, null, [0.6f, 0.6f, 0.6f, 1], 0, 0.8f, "opaque", 0.3333f, false);

    public void Clear() => _cache.Clear();

    public MaterialInfo Read(FPackageIndex? index, string fallbackName = "material")
    {
        var path = Packages.ObjectPath(index);
        if (path == null) return Default(fallbackName);
        if (_cache.Count > MaxCacheEntries && !_cache.ContainsKey(path)) _cache.Clear();
        return _cache.GetOrAdd(path, _ =>
        {
            try { return index!.TryLoad(out var o) && o is UMaterialInterface m ? Read(m) : Default(path[(path.LastIndexOf('.') + 1)..]); }
            catch (Exception) { return Default(path[(path.LastIndexOf('.') + 1)..]); }
        });
    }

    public MaterialInfo Read(UMaterialInterface material) => MaterialRules.ToPbr(Collect(material), p => packages.FilePath(p), IsLinear);

    private bool IsLinear(string objectPath)
    {
        try { return packages.First<UTexture>(objectPath) is { SRGB: false }; }
        catch (Exception) { return false; }
    }

    public static MaterialParameters Collect(UMaterialInterface material)
    {
        var p = new MaterialParameters { Name = material.Name };
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        UMaterialInterface? current = material;
        for (var depth = 0; current != null && depth < 32; depth++)
        {
            if (current is not UMaterialInstance instance)
            {
                p.InstanceTextures = p.Textures.Count;
                AddBase(p, current, seen);
                break;
            }
            if (instance is UMaterialInstanceConstant c)
            {
                // "None" counts too: it hides the parent's value.
                foreach (var t in c.TextureParameterValues ?? [])
                    if (seen.Add(t.Name) && Packages.ObjectPath(t.ParameterValue) is { } path) p.Textures.Add((t.Name, path));
                foreach (var s in c.ScalarParameterValues ?? []) p.Scalars.TryAdd(s.Name, s.ParameterValue);
                foreach (var v in c.VectorParameterValues ?? [])
                    if (v.ParameterValue is { } value) p.Vectors.TryAdd(v.Name, value);
            }
            if (instance.BasePropertyOverrides is { } o)
            {
                if (o.bOverride_BlendMode) p.Blend ??= o.BlendMode;
                if (o.bOverride_TwoSided) p.TwoSided ??= o.TwoSided;
                if (o.bOverride_OpacityMaskClipValue) p.Clip ??= o.OpacityMaskClipValue;
            }
            p.InstanceTextures = p.Textures.Count;
            current = instance.Parent is { IsNull: false } parent && parent.TryLoad(out var loaded) ? loaded as UMaterialInterface : null;
        }
        return p;
    }

    private static void AddBase(MaterialParameters p, UMaterialInterface material, HashSet<string> seen)
    {
        if (material is UMaterial m)
        {
            p.Blend ??= m.BlendMode;
            p.TwoSided ??= m.TwoSided;
            p.Clip ??= m.OpacityMaskClipValue;
        }
        // RuntimeEntries is a fixed array in parameter type order: scalar, vector, double vector, texture, ...
        if (material.CachedExpressionData is not { } cached) return;
        var names = cached.Properties.Where(x => x.Name.Text == "RuntimeEntries").ToDictionary(x => x.ArrayIndex, x => x.Tag?.GetValue(typeof(FStructFallback)) as FStructFallback);
        string[] Names(int type) => names.GetValueOrDefault(type)?.GetOrDefault<FStructFallback[]>("ParameterInfoSet", [])
            .Select(x => x.GetOrDefault<FName>("Name").Text).ToArray() ?? [];
        var textures = cached.GetOrDefault<FSoftObjectPath[]>("TextureValues", []);
        foreach (var (name, value) in Names(3).Zip(textures))
            if (seen.Add(name) && !value.AssetPathName.IsNone) p.Textures.Add((name, value.AssetPathName.Text));
        foreach (var (name, value) in Names(0).Zip(cached.GetOrDefault<float[]>("ScalarValues", []))) p.Scalars.TryAdd(name, value);
        foreach (var (name, value) in Names(1).Zip(cached.GetOrDefault<FLinearColor[]>("VectorValues", []))) p.Vectors.TryAdd(name, value);
    }
}

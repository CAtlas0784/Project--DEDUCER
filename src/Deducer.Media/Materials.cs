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
    public string? ShadingModel { get; set; }
    public string? ParentPath { get; set; }
    public List<string> ParentNames { get; } = [];
    /// <summary>Base material's DynamicParameter channel names (X,Y,Z,W per parameter index), as authored.</summary>
    public string[] DynamicParameterNames { get; set; } = [];
    /// <summary>Static switch parameters of the instances, nearest first (e.g. UseLut).</summary>
    public Dictionary<string, bool> Switches { get; } = new(StringComparer.OrdinalIgnoreCase);
    /// <summary>Object paths of the textures the base material references (parameters or not), e.g. the foliage LUT.</summary>
    public List<string> ReferencedTextures { get; } = [];
}

/// <summary>Name rules that turn a game material into a plain PBR description.</summary>
public static class MaterialRules
{
    // "T_BaseColor_Mask" is the colour-plus-alpha (_DA) map of the PCG decal materials (M_DecalPCG_SurfaceDomain).
    private static readonly string[] BaseNames = ["basemap", "basecolormap", "basecolortexture", "basecolortexturesubuv", "tbasecolormask", "basecolormask", "basecolor", "basetexture", "basetex", "diffusemap", "diffuse", "diffusetexture", "albedomap", "albedo", "colormap", "texture", "tex", "maintex"];
    private static readonly string[] NormalNames = ["normalmap", "normal", "basenormalmap", "normaltexture", "texnormal", "nrm", "nmr", "nr"];
    private static readonly string[] OrmNames = ["mramap", "mra", "mrae", "mraemap", "ormmap", "orm", "armmap"];
    private static readonly string[] EmissiveNames = ["emissivemap", "emissive", "emissivetexture", "emissivetex", "firetex", "flametex", "glowmap", "emissivemask"];
    private static readonly string[] OpacityNames = ["opacitymap", "opacitymask", "opacitymasktexture", "opacitytex", "alphamap", "alphamask", "alphatex", "alpha", "maskmap", "masktexture", "hairalpha"];
    private static readonly string[] TintNames = ["basecolortint", "basemapcolor", "basecolor", "basecolorcolor", "tint", "colortint", "diffusecolor", "maincolor"];
    private static readonly string[] EmissiveTintNames = ["emissivecolor", "emissivetint", "glowcolor", "firecolor", "flamecolor", "emissive"];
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

    // Stand-in textures that a parent material leaves in a slot; drawing one shows something the game does not.
    // Matched by name prefix under Temp_Resource/Texture (object and file paths alike). That folder also holds real
    // effect art, so the folder alone is no test.
    private static readonly string[] Placeholders =
    [
        "BaseMap/T_BaseMap_White",
        "BaseMap/T_BaseMap_Black",
        // The studio's "deprecated asset" warning (magenta "[Dump] [废弃资产]" on black); also T_DumpAssetReminder.
        "BaseMap/T_Dump",
        // 1x1 black layer mask: it came out as the surface's opacity map.
        "BaseMap/T_Foundation_Mask_Default",
        // A caustic-like noise picture: taken as an emissive map it lit stone and wooden props with white veins.
        "Noise/T_Emissive_Default",
    ];

    /// <summary>Whether a material texture is a stand-in rather than part of the surface.</summary>
    public static bool IsPlaceholderTexture(string path) =>
        Placeholders.Any(p => path.Contains("/Temp_Resource/Texture/" + p, StringComparison.OrdinalIgnoreCase)) ||
        path.Contains("T_BaseMap_White_Linear", StringComparison.OrdinalIgnoreCase) ||
        path.Contains("Engine/EngineResources/DefaultTexture", StringComparison.OrdinalIgnoreCase);

    private static string? Pick(MaterialParameters p, string[] names, string[] suffixes, Func<string, bool>? accept = null)
    {
        bool Ok(string path) => !IsPlaceholderTexture(path) && (accept == null || accept(path));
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
    private static SheenParams? Sheen(MaterialParameters p, Func<string, string?> file, bool hasBaseColor)
    {
        bool Parent(string name) => p.ParentNames.Any(n => n.Contains(name, StringComparison.OrdinalIgnoreCase));
        if (Parent("PearllikeSkin"))
            return file(Pick(p, ["matcap"], []) ?? "") is { } matcap
                ? new SheenParams(matcap, ScalarOf(p, ["matcaplightintensity"], 1f), ScalarOf(p, ["matcapshadowintensity"], 1f), null, 0f, 0f, 0f)
                : null;
        if (Parent("M_Crystal") && TryVectorOf(p, ["fresnelcolor"]) is { } rim)
            return new SheenParams(null, 0f, 0f, rim, ScalarOf(p, ["fresnelinlightstrength"], 0f), ScalarOf(p, ["fresnelwidth"], 0.5f), ScalarOf(p, ["fresnelsmooth"], 0.5f));
        // The liquid silver (M_Sliver): its shine is a matcap picture of an environment.
        if (Parent("M_Sliver"))
            return file(Pick(p, ["matcapmap"], []) ?? "") is { } env
                ? new SheenParams(env, ScalarOf(p, ["matcapintensitylight"], 1f), ScalarOf(p, ["matcapintensityshade"], 1f), null, 0f, 0f, 0f, Metal: true)
                : null;
        // Mind Palace ghost/memory shaders (M_Scene_MindGhost): soft lavender-blue Fresnel rim when no BaseMap is present.
        if (!hasBaseColor && (Parent("M_Scene_MindGhost") || Parent("MIT_Scene_MindGhost"))
            && TryVectorOf(p, ["colorfresnel", "diffusecolorfresnel"]) is { } ghostRim)
        {
            var rimInt = Math.Clamp(ScalarOf(p, ["outfresnelintensity"], 0.3f), 0.05f, 0.6f);
            var rimPow = Math.Clamp(ScalarOf(p, ["outfresnel"], 1.8f), 0.5f, 6f);
            return new SheenParams(null, 0f, 0f, [ghostRim[0], ghostRim[1], ghostRim[2]], rimInt, Math.Clamp(1f / rimPow, 0.15f, 0.75f), 0.4f);
        }
        return null;
    }

    public static MaterialInfo ToPbr(MaterialParameters p, Func<string, string?> file, Func<string, bool> linear)
    {
        var baseColor = file(Pick(p, BaseNames, BaseSuffix) ?? "");
        var normal = file(Pick(p, NormalNames, NormalSuffix) ?? "");
        var orm = file(Pick(p, OrmNames, OrmSuffix) ?? "");
        var layout = orm == null ? null : Layout(orm) ?? "mra";
        if (orm == null && Layout(normal) is { } packed) (orm, layout) = (normal, packed);
        var emissive = file(Pick(p, EmissiveNames, EmissiveSuffix, path => !linear(path)) ?? "");
        var emissiveMask = file(Pick(p, EmissiveNames, EmissiveSuffix, path => linear(path)) ?? "");
        var dedicatedOpacity = file(Pick(p, OpacityNames, []) ?? "");
        // Fake cloud / light cards (MIT_Fake_Cloud_Static…): CloudMap is both colour and coverage, Color tints it, and
        // the card fades out within FadeDistance of the camera (cm), so a card the camera sits in is not a wall.
        float? cameraFade = null;
        if (file(Pick(p, ["cloudmap"], []) ?? "") is { } cloud)
        {
            baseColor ??= cloud;
            dedicatedOpacity ??= cloud;
            if (p.Scalars.FirstOrDefault(s => Normalize(s.Key) == "fadedistance") is { Key: not null } fade) cameraFade = fade.Value / 100f;
        }
        // Layered scenery (MIT_PBR_MutilLayer…) has no base map of its own: its surface is the tiled DetailColorMap,
        // over which a mask blends rust, dirt and edge layers. Only that first layer is drawn; without it the
        // surface came out plain white.
        var layered = false;
        if (baseColor == null && file(Pick(p, ["detailcolormap"], []) ?? "") is { } detail)
        {
            baseColor = detail;
            layered = true;
        }
        var blend = p.Blend switch
        {
            EBlendMode.BLEND_Masked => "masked",
            EBlendMode.BLEND_Translucent or EBlendMode.BLEND_AlphaComposite or EBlendMode.BLEND_TranslucentColoredTransmittance => "translucent",
            EBlendMode.BLEND_Additive => "additive",
            EBlendMode.BLEND_Modulate => "modulate",
            _ => "opaque",
        };
        float[] color = [1, 1, 1, 1];
        // River and sea water (M_RiverWater_Opaque…) has no base map: its body colour is "Color Deep". Without it the
        // river came out as a white sheet across open-world cutscenes (Cut011_H).
        string[] tintNames = cameraFade != null ? ["color", .. TintNames] : layered ? ["detailmapcolor", .. TintNames]
            : baseColor == null ? ["colordeep", .. TintNames] : TintNames;
        foreach (var name in tintNames)
        {
            var hit = p.Vectors.FirstOrDefault(v => Normalize(v.Key) == name);
            if (hit.Key == null) continue;
            // Clamp over-bright HDR tint multipliers so SDR albedo does not clip to pure white.
            color = [Math.Clamp(hit.Value.R, 0f, 1.25f), Math.Clamp(hit.Value.G, 0f, 1.25f), Math.Clamp(hit.Value.B, 0f, 1.25f), 1];
            break;
        }

        var shading = (p.ShadingModel ?? "MSM_DefaultLit").Replace("MSM_", "", StringComparison.OrdinalIgnoreCase);
        var shadingNorm = shading.Length > 0 ? char.ToLowerInvariant(shading[0]) + shading[1..] : "defaultLit";

        // Front hair / bangs: how solid they stay over the eyes and brows, which the game calls "OpacityBrow".
        float? frontHairOpacity = null;
        var isFrontHair = (p.ParentPath != null && p.ParentPath.Contains("FrontHair", StringComparison.OrdinalIgnoreCase))
                          || p.ParentNames.Any(n => n.Contains("FrontHair", StringComparison.OrdinalIgnoreCase));
        // The lit value first; `ScatterOpacity` is the light shining through hair, a different thing.
        foreach (var name in (string[])["opacitybrowlightopacityintensity", "opacitybrowshadeopacityintensity"])
        {
            if (p.Scalars.FirstOrDefault(s => Normalize(s.Key) == name) is not { Key: not null } fho) continue;
            frontHairOpacity = Math.Clamp(fho.Value, 0.20f, 0.90f);
            break;
        }
        if (frontHairOpacity == null && isFrontHair) frontHairOpacity = 0.5f;

        var isHair = isFrontHair || (p.ParentPath != null && p.ParentPath.Contains("NewHair", StringComparison.OrdinalIgnoreCase))
                     || p.ParentNames.Any(n => n.Contains("NewHair", StringComparison.OrdinalIgnoreCase))
                     || shadingNorm.Contains("hair", StringComparison.OrdinalIgnoreCase);

        float emissiveIntensity = 1f;
        foreach (var sName in (string[])["emissiveintensitylight", "emissiveintensity", "emissiveboost", "emissivestrength", "glowintensity", "burnintensity", "fireintensity"])
        {
            var hit = p.Scalars.FirstOrDefault(s => Normalize(s.Key) == sName);
            if (hit.Key != null)
            {
                emissiveIntensity = Math.Clamp(hit.Value, 0f, 12f);
                break;
            }
        }

        // A name alone must not make a surface fire: the fire path floods it with light and scrolls its UVs, which
        // turned opaque surfaces (every material of the boss "Paraffin", "Fire…"/"Burn…" props) white. Flames are
        // see-through; a solid material shows its glow through its own emissive map or mask.
        var isFire = (p.Name.Contains("Burn", StringComparison.OrdinalIgnoreCase) ||
                      p.Name.Contains("Fire", StringComparison.OrdinalIgnoreCase) ||
                      p.Name.Contains("Flame", StringComparison.OrdinalIgnoreCase) ||
                      (p.ParentPath?.Contains("Fire", StringComparison.OrdinalIgnoreCase) ?? false))
                     && blend is "additive" or "translucent";

        // Emissive color + intensity: only emit when an actual emissive map, emissive mask, fire shader, or additive blend exists.
        float[]? emissiveColor = null;
        var hasGenuineEmissive = emissive != null || emissiveMask != null || isFire || blend == "additive";
        if (hasGenuineEmissive)
        {
            foreach (var vName in EmissiveTintNames)
            {
                var hit = p.Vectors.FirstOrDefault(v => Normalize(v.Key) == vName);
                if (hit.Key == null) continue;
                emissiveColor = [hit.Value.R, hit.Value.G, hit.Value.B, emissiveIntensity];
                break;
            }
            if (emissiveColor == null && (emissive != null || emissiveMask != null || isFire))
                emissiveColor = [1f, 0.55f, 0.15f, emissiveIntensity];
        }

        bool HasParent(string token) =>
            (p.ParentPath != null && p.ParentPath.Contains(token, StringComparison.OrdinalIgnoreCase))
            || p.ParentNames.Any(n => n.Contains(token, StringComparison.OrdinalIgnoreCase));

        var isFxAsh = HasParent("M_FX_Ash");
        var isMindGhost = HasParent("M_Scene_MindGhost") || HasParent("MIT_Scene_MindGhost");
        if (isMindGhost && baseColor == null)
        {
            // Mind Palace ghost surfaces keep T_BaseMap_White as a placeholder BaseMap and BaseColorTint=1,
            // while driving surface tone via Diffuse BaseColorA/B & BaseColorA/B plus ColorFresnel rim.
            var diffA = TryVectorOf(p, ["diffusebasecolora"]);
            var diffB = TryVectorOf(p, ["diffusebasecolorb"]);
            var baseA = TryVectorOf(p, ["basecolora"]);
            var baseB = TryVectorOf(p, ["basecolorb"]);
            var pickA = diffA ?? baseA ?? [0.04f, 0.04f, 0.07f];
            var pickB = diffB ?? baseB ?? [0.10f, 0.11f, 0.20f];
            var str = diffA != null
                ? Math.Clamp(ScalarOf(p, ["diffusecolorbstrength"], 1f), 0f, 1f) * 0.65f
                : Math.Max(0.45f, Math.Clamp(ScalarOf(p, ["colorbstrength"], 0.5f), 0f, 1f));
            color = [
                Math.Clamp((pickA[0] + (pickB[0] - pickA[0]) * str) * color[0], 0f, 1f),
                Math.Clamp((pickA[1] + (pickB[1] - pickA[1]) * str) * color[1], 0f, 1f),
                Math.Clamp((pickA[2] + (pickB[2] - pickA[2]) * str) * color[2], 0f, 1f),
                1f,
            ];
        }

        // Foliage "Lut" (M_Foliage with the static switch UseLut, see FoliageLutParams): the DA atlas holds lookup values,
        // not colours. Impostors (M_Impostor_Foliage) pack their atlas differently and are left alone.
        FoliageLutParams? foliageLut = null;
        // Grass (M_Grass_Lut: Gen_Foliage_Grass_Lawn…) has the same CPDSpecies / LutNum parameters and per-placement float 5, always on;
        // its packed map is "NR" or "NS" (same channels as far as known). Unverified against the compiled shader: assumed to use the same table.
        var isGrassLut = HasParent("M_Grass_Lut");
        var foliageLutOn = isGrassLut || (p.Switches.TryGetValue("UseLut", out var useLut) && useLut && HasParent("M_Foliage"));
        if (foliageLutOn && baseColor != null && layout == "nr" && orm == normal && (Suffix(normal!) == "nr" || (isGrassLut && Suffix(normal!) == "ns")))
        {
            // The grass material's own "LUT" parameter is T_SatMap_D, a landscape global colour map (world position, not a species table);
            // the species rows (CPDSpecies 528.4, 952.4) index the shared foliage colour table.
            var lutObject = p.ReferencedTextures.FirstOrDefault(t => t.Contains("ColorLUT", StringComparison.OrdinalIgnoreCase));
            lutObject ??= "/Game/ArtRes/Common/Textures/LUT/T_Foliage_ColorLUT2D.T_Foliage_ColorLUT2D";
            if (file(lutObject) is { } lutFile)
            {
                // CPDSpecies packs the first row (integer part) and the rows per slot (first decimal digit, 0 = blocks of 4).
                var species = ScalarOf(p, ["cpdspecies"], 0f);
                var first = MathF.Floor(species);
                var digit = (int)MathF.Round((species - first) * 10f);
                var rowStart = first * (digit == 0 ? 4f : 1f);
                var rowsPerSlot = digit == 0 ? 4f : digit;
                // The material's own value is the default of a value each placement sets; 0 is the magenta (unused) rows of the LUT.
                // 100 = a fresh plain green ramp (rows 100-103; the first block, 64-67, is dark olive).
                var placeholder = first < 1f;
                if (placeholder) (rowStart, rowsPerSlot) = (100f, 4f);
                foliageLut = new FoliageLutParams(lutFile, Math.Max(1f, ScalarOf(p, ["lutnum"], 1f)), rowStart, rowsPerSlot, placeholder);
                // The LUT permutation reads no base colour tint.
                color = [1f, 1f, 1f, 1f];
            }
        }

        var shaderProfile = blend == "modulate" || HasParent("MIT_Eye_FakeShadow") ? "eyeModulate"
            : HasParent("MIT_EyeTrans") || HasParent("M_IrisRing") ? "eyeAdditive"
            : HasParent("MIT_EyeLenses") || HasParent("M_EyeMatcap") ? "eyeCornea"
            : HasParent("MIT_Eye") || HasParent("M_Eye") ? "characterEye"
            : HasParent("MIT_Face") || HasParent("M_Face") ? "characterFace"
            : HasParent("MIT_Skin") || HasParent("M_Skin") ? "characterSkin"
            : isFire ? "emissiveFire"
            : isFrontHair ? "frontHair"
            : isHair ? "hair"
            : foliageLut != null ? "foliageLut"
            : isFxAsh ? "fxAsh"
            : isMindGhost && baseColor == null ? "mindGhost"
            : HasParent("MIT_Pantyhose") || HasParent("M_Pantyhose") ? "characterPantyhose"
            : HasParent("MIT_GeneralReactor") || HasParent("M_NewReactor") ? "characterReactor"
            : HasParent("MIT_CharacterPBR") || HasParent("M_CharacterPBR") ? "characterToon"
            : shadingNorm.Equals("unlit", StringComparison.OrdinalIgnoreCase) ? "unlit"
            : "standard";

        // UV tiling / offset / panner
        float su = ScalarOf(p, ["tilingu", "scaleu", "uscaling"], 1f);
        float sv = ScalarOf(p, ["tilingv", "scalev", "vscaling"], 1f);
        float ou = ScalarOf(p, ["offsetu", "uoffset"], 0f);
        float ov = ScalarOf(p, ["offsetv", "voffset"], 0f);
        float panU = ScalarOf(p, ["speedu", "pannerx", "uscrollspeed"], 0f);
        float panV = ScalarOf(p, ["speedv", "pannery", "vscrollspeed"], 0f);
        var warnings = new List<string>();
        if (foliageLut is { PlaceholderSpecies: true })
            warnings.Add("Foliage LUT: the species row comes from each placement's custom primitive data (the world viewer reads float 5 per placement and swaps in the species row); a placeholder green ramp (rows 100-103) is drawn where a placement has none.");
        if (layered)
        {
            su *= ScalarOf(p, ["detailmapcolortiling"], 1f);
            sv *= ScalarOf(p, ["detailmapcolortiling"], 1f);
            warnings.Add("Layered material: only the detail colour layer is drawn (no mask, rust, dirt or edge layers).");
        }
        // A reactor (the glowing core of a gauntlet) is black with a picture inside it, tinted and lit by itself. The
        // game also turns that picture and sets it behind the surface; here it lies on the surface.
        if (shaderProfile == "characterReactor" && file(Pick(p, ["centraltex"], []) ?? "") is { } core
            && TryVectorOf(p, ["centercolortint"]) is { } glow)
        {
            emissive = core;
            if (TryVectorOf(p, ["basecolor"]) is { } surface) color = [surface[0], surface[1], surface[2], 1];
            emissiveColor = [glow[0], glow[1], glow[2], Math.Clamp(ScalarOf(p, ["centraltextotalintensity"], 1f), 0f, 12f)];
        }
        if (shaderProfile == "emissiveFire" && panU == 0f && panV == 0f)
        {
            panV = 0.22f;
            warnings.Add("Approximate upward flame UV scroll applied (UE custom graph panner).");
        }
        float[]? uvTransform = (su != 1f || sv != 1f || ou != 0f || ov != 0f || panU != 0f || panV != 0f)
            ? [su, sv, ou, ov, panU, panV]
            : null;

        // Flipbook
        float rows = ScalarOf(p, ["subimagesvertical", "rows", "flipbookrows"], 0f);
        float cols = ScalarOf(p, ["subimageshorizontal", "cols", "columns", "flipbookcols"], 0f);
        float fps = ScalarOf(p, ["framerate", "flipbookfps", "speed"], 12f);
        float[]? flipbook = rows > 1 && cols > 1 ? [rows, cols, fps] : null;

        // Fresnel / Rim: NEVER output fake HDR emissive fresnel on character/standard/unlit meshes!
        // Only allow controlled rim on genuine emissiveFire shaders (<= 1.2).
        float[]? fresnel = null;
        if (shaderProfile == "emissiveFire")
        {
            float fExp = ScalarOf(p, ["powerimlightexponentin", "powerrimlightexponentin", "fresnelexponent"], 0f);
            float fInt = ScalarOf(p, ["powerrimlightlightintensity", "fresnelintensity", "rimintensity"], 0f);
            if (fExp > 0f && fInt > 0f)
                fresnel = [fExp, Math.Clamp(fInt, 0f, 1.2f), emissiveColor?[0] ?? 1f, emissiveColor?[1] ?? 0.6f, emissiveColor?[2] ?? 0.2f];
        }

        // Stylized Character Shader Parameters (M_CharacterPBR / M_Skin / M_NewHair)
        CharacterShaderParams? characterShader = null;
        if (shaderProfile is "characterToon" or "characterSkin" or "characterFace" or "hair" or "frontHair")
        {
            var lbMask = file(Pick(p, ["lightingblendmask", "lbmask"], []) ?? "");
            float? divOffset = TryScalarOf(p, ["dividinglinelightoffset"]);
            float[]? divColor = TryVectorOf(p, ["dividinglinecolor"]);
            float? fLightStr = TryScalarOf(p, ["fresnellightstrength"]);
            float[]? fLightCol = TryVectorOf(p, ["fresnelinlightcolor"]);
            float? fShadeStr = TryScalarOf(p, ["fresnelshadestrength"]);
            float[]? fShadeCol = TryVectorOf(p, ["fresnelinshadecolor"]);
            float? rimFrac = TryScalarOf(p, ["powerrimlightfractionin"]);
            float? rimExp = TryScalarOf(p, ["powerrimlightexponentin"]);
            if (lbMask != null || divOffset != null || divColor != null || fLightStr != null || fShadeStr != null || rimFrac != null)
            {
                characterShader = new CharacterShaderParams(
                    LightingBlendMask: lbMask,
                    DividingLineOffset: divOffset,
                    DividingLineColor: divColor,
                    FresnelLightStrength: fLightStr,
                    FresnelLightColor: fLightCol,
                    FresnelShadeStrength: fShadeStr,
                    FresnelShadeColor: fShadeCol,
                    RimFraction: rimFrac,
                    RimExponent: rimExp);
            }
        }

        // Silver Palace Ash shader (M_FX_Ash): linear RG packed smoke (R=thickness/lerp, G=dissolve ramp).
        AshParams? ash = null;
        if (isFxAsh)
        {
            var dark = TryVectorOf(p, ["colordark"]) ?? [0.149f, 0.149f, 0.149f];
            var bright = TryVectorOf(p, ["colorbright"]) ?? [0.486f, 0.486f, 0.486f];
            ash = new AshParams(
                [Math.Clamp(dark[0], 0f, 4f), Math.Clamp(dark[1], 0f, 4f), Math.Clamp(dark[2], 0f, 4f)],
                [Math.Clamp(bright[0], 0f, 4f), Math.Clamp(bright[1], 0f, 4f), Math.Clamp(bright[2], 0f, 4f)],
                p.DynamicParameterNames.Length > 0 ? p.DynamicParameterNames : null);
        }

        // Silver Palace VFX Uber-Shader (M_FX_BaseNew)
        FxBaseNewParams? fxBaseNew = null;
        var hasFxBase = !isFxAsh && (HasParent("M_FX_BaseNew") || HasParent("M_FX_") ||
            p.Textures.Any(t => Normalize(t.Name) is "distortiontexture" or "dissolvetexture" or "addcolortexture"));
        if (hasFxBase)
        {
            var addTex = file(Pick(p, ["addcolortexture"], []) ?? "");
            var distTex = file(Pick(p, ["distortiontexture"], []) ?? "");
            var maskTex = file(Pick(p, ["masktexture"], []) ?? "");
            var dissTex = file(Pick(p, ["dissolvetexture"], []) ?? "");

            var maskR = ScalarOf(p, ["activemaskr"], 0f);
            var maskG = ScalarOf(p, ["activemaskg"], 0f);
            var maskB = ScalarOf(p, ["activemaskb"], 0f);
            var maskA = ScalarOf(p, ["activemaska"], 0f);
            float[]? maskCh = (maskR + maskG + maskB + maskA) > 0.01f
                ? [maskR, maskG, maskB, maskA]
                : TryVectorOf(p, ["maskchannelselect"]);

            fxBaseNew = new FxBaseNewParams(
                BaseColorCtrl: TryVectorOf(p, ["basecolorctrl"]),
                BaseOffset: [ScalarOf(p, ["baseoffsetu"], 0f), ScalarOf(p, ["baseoffsetv"], 0f)],
                BaseRadialUv: ScalarOf(p, ["basecolorradialuv"], 0f) > 0.5f,
                BaseDistortion: ScalarOf(p, ["basedistortion"], 0f),
                BaseDesaturation: ScalarOf(p, ["basecolordesaturation"], 0f),
                AddColorTexture: addTex,
                AddColorCtrl: TryVectorOf(p, ["addcolorctrl"]),
                AddOffset: [ScalarOf(p, ["addoffsetu"], 0f), ScalarOf(p, ["addoffsetv"], 0f)],
                AddChannelSelect: TryVectorOf(p, ["addcolorchannelselect"]),
                AddRadialUv: ScalarOf(p, ["addcolorradialuv"], 0f) > 0.5f,
                AddDistortion: ScalarOf(p, ["adddistortion"], 0f),
                AddAlphaAddOrMulti: ScalarOf(p, ["addalphaaddormuti"], 1f),
                AddColorAddOrMulti: ScalarOf(p, ["addcoloraddormuti"], 1f),
                DistortionTexture: distTex,
                DistortionCtrl: TryVectorOf(p, ["distortionctrl"]),
                DistortionRadialUv: ScalarOf(p, ["distortionradialuv"], 0f) > 0.5f,
                DistortionIntensity: [ScalarOf(p, ["udistortionintensity"], 0f), ScalarOf(p, ["vdistortionintensity"], 0f)],
                DistortionChannelMask: TryVectorOf(p, ["distortionchannelmask"]),
                MaskTexture: maskTex,
                MaskCtrl: TryVectorOf(p, ["maskctrl"]),
                MaskOffset: [ScalarOf(p, ["maskoffsetu"], 0f), ScalarOf(p, ["maskoffsetv"], 0f)],
                MaskChannelSelect: maskCh,
                DissolveTexture: dissTex,
                DissolveCtrl: TryVectorOf(p, ["dissovletexturectrl", "dissolvetexturectrl"]),
                DissolveRadialUv: ScalarOf(p, ["dissolveradialuv"], 0f) > 0.5f,
                DissolveDistortion: ScalarOf(p, ["dissolvedistortion"], 0f),
                DissolveChannelSelect: TryVectorOf(p, ["dissovlechannelselect", "dissolvechannelselect"]),
                DissolveControl: ScalarOf(p, ["dissolvecontrol"], 0f),
                DissolveEdgeSharpness: ScalarOf(p, ["dissolveedgesharpness"], 5f),
                DissolveEdgeColor: TryVectorOf(p, ["dissolveedgecolor"]),
                FresnelFade: ScalarOf(p, ["01fresnelfade", "fresnelfade"], 0f) > 0.5f,
                FresnelPower: ScalarOf(p, ["fresnelpower", "fresnelexponent"], 2.5f),
                DynamicParameterNames: p.DynamicParameterNames.Length > 0 ? p.DynamicParameterNames : null);
        }

        var opacityOut = isFxAsh ? null : dedicatedOpacity ?? (blend is "masked" or "translucent" or "modulate" ? baseColor : null);
        return new MaterialInfo(p.Name, baseColor, normal, orm, layout, emissive, opacityOut, color,
            orm == null ? 0 : 1, orm == null ? 0.8f : 1, blend, p.Clip ?? 0.3333f, (p.TwoSided ?? false) || isHair,
            shadingNorm, shaderProfile, p.ParentPath, emissiveMask, emissiveColor, frontHairOpacity,
            uvTransform, flipbook, fresnel, warnings.Count > 0 ? warnings : null, fxBaseNew, characterShader, cameraFade, Sheen(p, file, baseColor != null), ash, foliageLut);
    }

    private static float? TryScalarOf(MaterialParameters p, string[] names)
    {
        foreach (var n in names)
        {
            var hit = p.Scalars.FirstOrDefault(s => Normalize(s.Key) == n);
            if (hit.Key != null) return hit.Value;
        }
        return null;
    }

    private static float[]? TryVectorOf(MaterialParameters p, string[] names)
    {
        foreach (var n in names)
        {
            var hit = p.Vectors.FirstOrDefault(v => Normalize(v.Key) == n);
            if (hit.Key != null) return [hit.Value.R, hit.Value.G, hit.Value.B, hit.Value.A];
        }
        return null;
    }

    private static float ScalarOf(MaterialParameters p, string[] names, float fallback)
    {
        foreach (var n in names)
        {
            var hit = p.Scalars.FirstOrDefault(s => Normalize(s.Key) == n);
            if (hit.Key != null) return hit.Value;
        }
        return fallback;
    }
}

public sealed class MaterialReader(Packages packages)
{
    private const int MaxCacheEntries = 4096;
    private readonly ConcurrentDictionary<string, MaterialInfo> _cache = new(StringComparer.OrdinalIgnoreCase);
    private readonly ConcurrentDictionary<string, MaterialParameters> _collectedByName = new(StringComparer.OrdinalIgnoreCase);

    public static MaterialInfo Default(string name) => new(name, null, null, null, null, null, null, [0.6f, 0.6f, 0.6f, 1], 0, 0.8f, "opaque", 0.3333f, false);

    public void Clear()
    {
        _cache.Clear();
        _collectedByName.Clear();
    }

    public MaterialParameters? TryGetCollected(string materialName) =>
        _collectedByName.TryGetValue(materialName, out var p) ? p : null;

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

    public MaterialInfo Read(UMaterialInterface material)
    {
        var collected = Collect(material);
        _collectedByName[collected.Name] = collected;
        return MaterialRules.ToPbr(collected, p => packages.FilePath(p), IsLinear);
    }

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
            if (instance.StaticParameters?.StaticSwitchParameters is { } switches)
                foreach (var sw in switches)
                    if (sw.ParameterInfo?.Name.Text is { Length: > 0 } switchName) p.Switches.TryAdd(switchName, sw.Value);
            if (instance.BasePropertyOverrides is { } o)
            {
                if (o.bOverride_BlendMode) p.Blend ??= o.BlendMode;
                if (o.bOverride_TwoSided) p.TwoSided ??= o.TwoSided;
                if (o.bOverride_OpacityMaskClipValue) p.Clip ??= o.OpacityMaskClipValue;
            }
            p.InstanceTextures = p.Textures.Count;
            if (instance.Parent is { IsNull: false } parent)
            {
                p.ParentPath ??= Packages.ObjectPath(parent);
                if (parent.TryLoad(out var loaded) && loaded is UMaterialInterface nextMat)
                {
                    p.ParentNames.Add(nextMat.Name);
                    current = nextMat;
                    continue;
                }
            }
            current = null;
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
            p.ShadingModel ??= m.ShadingModel.ToString();
            if (m.ReferencedTextures is { } referenced)
                foreach (var reference in referenced)
                    if (Packages.ObjectPath(reference) is { Length: > 0 } referencedPath) p.ReferencedTextures.Add(referencedPath);
        }
        // RuntimeEntries is a fixed array in parameter type order: scalar, vector, double vector, texture, ...
        if (material.CachedExpressionData is not { } cached) return;
        var names = cached.Properties.Where(x => x.Name.Text == "RuntimeEntries").ToDictionary(x => x.ArrayIndex, x => x.Tag?.GetValue(typeof(FStructFallback)) as FStructFallback);
        string[] Names(int type) => names.GetValueOrDefault(type)?.GetOrDefault<FStructFallback[]>("ParameterInfoSet", [])
            .Select(x => x.GetOrDefault<FName>("Name").Text).ToArray() ?? [];
        if (p.DynamicParameterNames.Length == 0)
            p.DynamicParameterNames = cached.GetOrDefault<FName[]>("DynamicParameterNames", []).Select(n => n.Text).ToArray();
        var textures = cached.GetOrDefault<FSoftObjectPath[]>("TextureValues", []);
        foreach (var (name, value) in Names(3).Zip(textures))
            if (seen.Add(name) && !value.AssetPathName.IsNone) p.Textures.Add((name, value.AssetPathName.Text));
        foreach (var (name, value) in Names(0).Zip(cached.GetOrDefault<float[]>("ScalarValues", []))) p.Scalars.TryAdd(name, value);
        foreach (var (name, value) in Names(1).Zip(cached.GetOrDefault<FLinearColor[]>("VectorValues", []))) p.Vectors.TryAdd(name, value);
    }
}

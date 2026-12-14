using CUE4Parse.UE4.Assets.Exports;
using CUE4Parse.UE4.Assets.Objects;
using CUE4Parse.UE4.Objects.Core.Math;
using CUE4Parse.UE4.Objects.UObject;

namespace Deducer.Media;

/// <param name="Kind"><c>point</c>, <c>spot</c>, <c>rect</c> or <c>directional</c>.</param>
/// <param name="Position">three.js metres, in the level's own space.</param>
/// <param name="Direction">three.js unit vector the light shines along (spot, rect and directional lights).</param>
/// <param name="Intensity">Candelas for inverse-squared lights; Unreal's raw brightness for exponent-falloff lights,
/// which it never converts; lux for directional lights.</param>
/// <param name="Range">Attenuation radius in metres: Unreal fades the light to zero there.</param>
/// <param name="Color">Linear RGB (sRGB <c>LightColor</c> decoded), times the temperature tint when used.</param>
/// <param name="Exponent">Falloff exponent when the light does not use inverse-squared falloff; 0 when it does.</param>
/// <param name="MaxDistance">The game stops drawing the light beyond this camera distance (metres); 0 = always.</param>
/// <param name="Affects"><c>both</c>, <c>characters</c> or <c>world</c>. Silver Palace's engine lights character
/// ("limited") materials and the rest apart: a shot's face and rim lights set <c>bValidForNonLimitedMaterial</c>
/// false, its set lights <c>bValidForLimitedMaterial</c> false.</param>
public sealed record MapLight(string Id, string Actor, string Kind, float[] Position, float[] Direction, float Intensity, float Range,
    float[] Color, float InnerCone, float OuterCone, float Exponent, bool Shadows, float SourceRadius, float MaxDistance, string Affects = "both",
    /// <summary>Factor from the component's <c>Intensity</c> to <see cref="Intensity"/>, for a sequence's keys.</summary>
    float Unit = 1,
    /// <summary>The temperature tint in <see cref="Color"/>, which a keyed colour still gets.</summary>
    float[]? Tint = null,
    /// <summary>Whether <c>bUseTemperature</c> starts on, and the tint for its <c>Temperature</c> even when it starts off.</summary>
    bool UseTemperature = false, float[]? TempTint = null);

/// <param name="Sh">Radiance as 9 spherical-harmonic RGB coefficients (27 floats, three.js axes and basis).</param>
public sealed record MapSky(float[] Sh, float Intensity, float[] Color, string? Source);

/// <param name="ExposureEv100">Exposure of the level's unbound post-process volume (EV100), when it fixes one.</param>
/// <param name="MainLight">The characters' main light a shot sets (<c>BP_CloseDoorTrigger.OverrideMainLightParam</c>).</param>
/// <param name="ManualEv100">EV100 of a post-process volume with manual exposure, bounded or not: a shot's LGTMap sets
/// one per shot (Cut020_H's biases run from -2.5 to 0). Exposure = 1 / (1.2 · 2^EV100).</param>
public sealed record MapLighting(IReadOnlyList<MapLight> Lights, MapSky? Sky, float? ExposureEv100, MapMainLight? MainLight = null, float? ManualEv100 = null,
    IReadOnlyList<MapReflection>? Reflections = null, MapPost? Post = null, IReadOnlyList<MapEffect>? Effects = null,
    /// <summary>The actors whose keys set the manual exposure and the main light.</summary>
    string? ManualActor = null, string? MainActor = null,
    IReadOnlyList<MapGrade>? Grades = null, MapFog? Fog = null);

/// <summary>
/// The level's exponential height fog, as Unreal integrates it, in metres of the level's space. Silver Palace's own
/// second fog and aerial-perspective settings are not part of it: only its shaders say what they do.
/// </summary>
/// <param name="Density">Unreal's <c>FogDensity / 1000</c> per centimetre, here per metre.</param>
/// <param name="Falloff">Likewise <c>FogHeightFalloff</c>.</param>
/// <param name="Height">Height of the fog component.</param>
/// <param name="Color">Linear inscattering luminance.</param>
public sealed record MapFog(float Density, float Falloff, float Height, float Start, float MaxOpacity, float Cutoff, float[] Color);

/// <summary>
/// The colour grading a post-process volume overrides: white balance, Unreal's colour correction and film curve.
/// <c>Values</c> holds each overridden setting by its Unreal name (a number, or X/Y/Z/W).
/// </summary>
/// <param name="Min">Bounds in the level's space (three.js metres); null for an unbound volume.</param>
public sealed record MapGrade(float Priority, float[]? Min, float[]? Max, float BlendRadius, IReadOnlyDictionary<string, float[]> Values);

/// <summary>A Niagara actor the level places and switches on itself; three.js space of the level.</summary>
public sealed record MapEffect(string System, float[] Position, float[] Rotation, float[] Scale);

/// <summary>What a post-process volume adds beyond exposure; a value the volume does not override is zero.</summary>
public sealed record MapPost(float Bloom, float Vignette);

/// <summary>
/// What a level reflects: a reflection capture whose source is an authored cubemap, or the sky light's own cubemap
/// (<c>sky</c>, used outside every capture). Silver Palace's extra "Boost" metallic/glossiness filters are not applied.
/// </summary>
/// <param name="Shape"><c>box</c>, <c>sphere</c> or <c>sky</c>.</param>
/// <param name="Position">three.js metres, in the level's own space.</param>
/// <param name="Extent">Box half extents (three.js axes), or the sphere radius three times; zero for the sky.</param>
/// <param name="Tint">Linear RGB the cubemap is multiplied by.</param>
/// <param name="Angle">Unreal's <c>SourceCubemapAngle</c> in degrees.</param>
public sealed record MapReflection(string Shape, float[] Position, float[] Extent, string Cubemap, float[] Tint, float Angle);

/// <summary>
/// Silver Palace's character key light: a directional light only character materials see. A level overrides it
/// with a <c>BP_CloseDoorTrigger</c>; the airship's own triggers are disabled, each shot's LGTMap sets one.
/// </summary>
/// <param name="Intensity">Unreal's directional intensity (lux).</param>
/// <param name="Color">Linear RGB, temperature tint applied.</param>
/// <param name="Direction">three.js unit vector the light travels along (57 of 64 airship shots point it down).</param>
public sealed record MapMainLight(float Intensity, float[] Color, float[] Direction,
    bool UseTemperature = false, float[]? TempTint = null);

/// <summary>
/// Lights placed in a level. Silver Palace bakes no lightmaps (every airship <c>_BuiltData</c> outside the
/// AmbientLight levels is empty); its rooms are lit at run time by these point and spot lights.
/// </summary>
public sealed class MapLightReader(Packages packages)
{
    public MapLighting Read(string mapPath)
    {
        var pkg = packages.Load(mapPath);
        var exports = pkg.GetExports().ToArray();
        var byPath = exports.ToDictionary(e => e.GetPathName(), StringComparer.OrdinalIgnoreCase);
        var templates = new Dictionary<string, UObject?>(StringComparer.OrdinalIgnoreCase);
        var lights = new List<MapLight>();
        MapSky? sky = null;
        float? exposure = null;
        MapMainLight? main = null;
        float? manual = null;
        var reflections = new List<MapReflection>();
        (float Priority, MapPost Post)? post = null;
        var effects = new List<MapEffect>();
        string? manualActor = null, mainActor = null;
        var grades = new List<MapGrade>();
        MapFog? fog = null;
        foreach (var e in exports)
        {
            if (e.ExportType == "ExponentialHeightFogComponent")
            {
                if (Bool(e, "bVisible", templates) != false) fog ??= Fog(e, byPath, templates);
                continue;
            }
            if (e.ExportType == "SkyLightComponent")
            {
                sky ??= Sky(e, templates);
                if (Reflection(e, "sky", byPath, templates) is { } skyReflection) reflections.Add(skyReflection);
                continue;
            }
            if (e.ExportType is "BoxReflectionCaptureComponent" or "SphereReflectionCaptureComponent")
            {
                if (Reflection(e, e.ExportType[0] == 'B' ? "box" : "sphere", byPath, templates) is { } capture) reflections.Add(capture);
                continue;
            }
            if (e.ExportType == "NiagaraComponent" && e.Outer?.Class?.Name.ToString() == "NiagaraActor")
            {
                if (Bool(e, "bAutoActivate", templates) == false || Bool(e, "bVisible", templates) == false) continue;
                if (Tag(e, "Asset", templates)?.Tag?.GenericValue is not FPackageIndex asset || packages.FilePath(asset) is not { } system) continue;
                var at = WorldTransform(e, byPath, templates);
                effects.Add(new MapEffect(system, Coord.Position(at.Translation), Coord.Rotation(at.Rotation), Coord.Scale(at.Scale3D)));
                continue;
            }
            if (e.ExportType == "PostProcessVolume")
            {
                exposure ??= Exposure(e);
                if (manual == null && ManualExposure(e) is { } found_) { manual = found_; manualActor = e.Name; }
                if (Grade(e, byPath, templates) is { } grade) grades.Add(grade);
                if (Post(e) is { } found && (post == null || found.Priority > post.Value.Priority)) post = found;
                continue;
            }
            if (e.ExportType == "BP_CloseDoorTrigger_C")
            {
                if (main == null && MainLight(e) is { } light) { main = light; mainActor = e.Name; }
                continue;
            }
            var kind = e.ExportType switch
            {
                "PointLightComponent" => "point",
                "SpotLightComponent" => "spot",
                "RectLightComponent" => "rect",
                "DirectionalLightComponent" => "directional",
                _ => null,
            };
            if (kind == null) continue;
            if (Bool(e, "bVisible", templates) == false || Bool(e, "bAffectsWorld", templates) == false) continue;
            var world = WorldTransform(e, byPath, templates);
            var outer = Float(e, "OuterConeAngle", templates) ?? 44f;
            var inner = Math.Min(Float(e, "InnerConeAngle", templates) ?? 0f, outer);
            var squared = kind != "directional" && (Bool(e, "bUseInverseSquaredFalloff", templates) ?? true);
            var intensity = Float(e, "Intensity", templates) ?? kind switch { "rect" => 4f, "directional" => 3.14159f, _ => 5000f };
            // Unreal converts units only for inverse-squared lights; exponent-falloff ones use Intensity as it is.
            var unit = squared ? Units(Text(e, "IntensityUnits", templates), kind == "spot" ? MathF.Cos(outer * MathF.PI / 180f) : -1f) : 1f;
            intensity *= unit;
            var color = LinearColor(e, templates);
            var useTemp = Bool(e, "bUseTemperature", templates) == true;
            var tempK = Float(e, "Temperature", templates);
            var tempTint = tempK is { } k ? Tint([1, 1, 1], k) : null;
            var warmth = useTemp ? (tempTint ?? Tint([1, 1, 1], 6500f)) : null;
            if (warmth != null) color = [color[0] * warmth[0], color[1] * warmth[1], color[2] * warmth[2]];
            var forward = world.Rotation.RotateVector(new FVector(1, 0, 0));
            lights.Add(new MapLight(e.GetPathName(), e.Outer?.Name.Text ?? "", kind, Coord.Position(world.Translation),
                Coord.Direction(forward.X, forward.Y, forward.Z), intensity,
                (Float(e, "AttenuationRadius", templates) ?? 1000f) / 100f, color, inner, outer,
                squared || kind == "directional" ? 0f : Float(e, "LightFalloffExponent", templates) ?? 8f,
                Bool(e, "CastShadows", templates) ?? true, (Float(e, "SourceRadius", templates) ?? 0f) / 100f,
                (Float(e, "MaxDrawDistance", templates) ?? 0f) / 100f,
                (Bool(e, "bValidForLimitedMaterial", templates) ?? true, Bool(e, "bValidForNonLimitedMaterial", templates) ?? true) switch
                {
                    (true, false) => "characters",
                    (false, true) => "world",
                    (false, false) => "none",
                    _ => "both",
                }, unit, warmth, useTemp, tempTint ?? warmth));
        }
        if (exports.FirstOrDefault(e => e.ExportType == "SkyManager") is { } manager && TimeOfDay(manager, templates) is { } tod)
        {
            sky = tod.Sky ?? sky;
            exposure = tod.Exposure ?? exposure;
            // The manager's own sun; other directional lights (the weather's lightning flash) are not the sun.
            var sunActor = (manager.Properties.FirstOrDefault(p => p.Name.Text == "DirectionalLight")?.Tag?.GenericValue as FPackageIndex)?.Name;
            var sunAt = sunActor == null ? -1 : lights.FindIndex(l => l.Kind == "directional" && l.Actor.Equals(sunActor, StringComparison.OrdinalIgnoreCase));
            if (sunAt >= 0)
            {
                lights.RemoveAll(l => l.Kind == "directional" && l != lights[sunAt]);
                var sun = lights.First(l => l.Kind == "directional");
                lights[lights.IndexOf(sun)] = sun with { Intensity = tod.SunIntensity ?? sun.Intensity, Color = tod.SunColor ?? sun.Color };
            }
        }
        return new MapLighting(lights, sky, exposure, main, manual, reflections, post?.Post, effects, manualActor, mainActor, grades, fog);
    }

    /// <summary>
    /// The level's time of day: a <c>SkyManager</c> names its preset (<c>SettingsName</c>, e.g. <c>Sky_World_Sunny_Noon</c>,
    /// asset <c>DA_Sky_Sky_World_Sunny_Noon</c>), a <c>SkyManagerDataAsset</c> holding the sun, the sky light and the
    /// post-process the game applies over the level's own placeholders (<c>SP_OW_Main</c>'s sky light is a red boss-stage
    /// capture). A preset may leave a setting to its <c>ParentConfig</c>. Not read: fog, the sun's direction (the preset
    /// has none of its own here), the toon light settings (<c>ToonIntensityScale</c>, <c>ToonTemperature</c>).
    /// </summary>
    private (MapSky? Sky, float? Exposure, float? SunIntensity, float[]? SunColor)? TimeOfDay(UObject manager, Dictionary<string, UObject?> templates)
    {
        if (manager.Properties.FirstOrDefault(p => p.Name.Text == "SettingsName")?.Tag?.GenericValue?.ToString() is not { Length: > 0 } name || name == "None") return null;
        var file = packages.Provider.Files.Values.FirstOrDefault(f => f.Extension == "uasset"
            && f.NameWithoutExtension.Equals("DA_Sky_" + name, StringComparison.OrdinalIgnoreCase) && !f.Path.Contains("_Mobile", StringComparison.OrdinalIgnoreCase));
        if (file == null) return null;
        try
        {
            var chain = new List<UObject>();
            for (UObject? preset = packages.Load(file.Path).GetExports().FirstOrDefault(x => x.ExportType == "SkyManagerDataAsset"); preset != null && chain.Count < 4;
                 preset = (preset.Properties.FirstOrDefault(p => p.Name.Text == "ParentConfig")?.Tag?.GenericValue as FPackageIndex)?.Load<UObject>())
                chain.Add(preset);
            object? Setting(string key) => chain.Select(c => c.Properties.FirstOrDefault(p => p.Name.Text == key)?.Tag?.GenericValue).FirstOrDefault(v => v != null);
            var skyLight = (Setting("SkyLightSettings") as FPackageIndex)?.Load<UObject>();
            var sun = (Setting("DirectionalLightSettings") as FPackageIndex)?.Load<UObject>();
            var exposure = Setting("PostProcessSettings") is FScriptStruct { StructType: FStructFallback settings } ? Exposure(settings) : null;
            float[]? color = null;
            if (sun != null)
            {
                color = LinearColor(sun, templates);
                if (Bool(sun, "bUseTemperature", templates) == true && Tint([1, 1, 1], Float(sun, "Temperature", templates) ?? 6500f) is { } warm)
                    color = [color[0] * warm[0], color[1] * warm[1], color[2] * warm[2]];
            }
            return (skyLight == null ? null : Sky(skyLight, templates), exposure, sun == null ? null : Float(sun, "Intensity", templates), color);
        }
        catch (Exception ex) when (ex is not OutOfMemoryException) { return null; }
    }

    // The defaults are the component's own (HeightFogComponent.cpp).
    private static MapFog Fog(UObject e, Dictionary<string, UObject> byPath, Dictionary<string, UObject?> templates) => new(
        (Float(e, "FogDensity", templates) ?? 0.02f) / 10f,
        (Float(e, "FogHeightFalloff", templates) ?? 0.2f) / 10f,
        Coord.Position(WorldTransform(e, byPath, templates).Translation)[1],
        (Float(e, "StartDistance", templates) ?? 0f) / 100f,
        Float(e, "FogMaxOpacity", templates) ?? 1f,
        (Float(e, "FogCutoffDistance", templates) ?? 0f) / 100f,
        // A linear colour above 1, unlike a light's.
        Tag(e, "FogInscatteringLuminance", templates)?.Tag?.GenericValue is FScriptStruct { StructType: FLinearColor c } ? [c.R, c.G, c.B] : [0, 0, 0]);

    private static MapGrade? Grade(UObject volume, Dictionary<string, UObject> byPath, Dictionary<string, UObject?> templates)
    {
        object? Of(UObject o, string name) => o.Properties.FirstOrDefault(p => p.Name.Text == name)?.Tag?.GenericValue;
        if (Of(volume, "bEnabled") is false || Of(volume, "bMobileOnly") is true) return null;
        if (Of(volume, "Settings") is not FScriptStruct { StructType: FStructFallback settings }) return null;
        object? Get(string name) => settings.Properties.FirstOrDefault(p => p.Name.Text == name)?.Tag?.GenericValue;
        var values = new Dictionary<string, float[]>();
        foreach (var property in settings.Properties)
        {
            var name = property.Name.Text;
            if (!(name.StartsWith("White", StringComparison.Ordinal) || name.StartsWith("Color", StringComparison.Ordinal) || name.StartsWith("Film", StringComparison.Ordinal))) continue;
            if (Get("bOverride_" + name) is not true) continue;
            switch (property.Tag?.GenericValue)
            {
                case float n: values[name] = [n]; break;
                case double d: values[name] = [(float)d]; break;
                case FScriptStruct { StructType: { } four } when Axes(four) is { } v: values[name] = v; break;
            }
        }
        if (values.Count == 0) return null;
        float[]? min = null, max = null;
        if (Of(volume, "bUnbound") is not true)
        {
            if (Bounds(volume, byPath, templates) is not { } box) return null;
            (min, max) = box;
        }
        return new MapGrade(Of(volume, "Priority") is float p ? p : 0f, min, max,
            (Of(volume, "BlendRadius") is float radius ? radius : 100f) / 100f, values);
    }

    /// <summary>X, Y, Z, W of a four-part vector, however the reader typed it.</summary>
    private static float[]? Axes(object vector)
    {
        float? One(string name) => (vector.GetType().GetField(name)?.GetValue(vector) ?? vector.GetType().GetProperty(name)?.GetValue(vector)) switch
        {
            float f => f, double d => (float)d, _ => null,
        };
        return One("X") is { } x && One("Y") is { } y && One("Z") is { } z && One("W") is { } w ? [x, y, z, w] : null;
    }

    /// <summary>The box around a volume's brush, from the corners of its collision shapes.</summary>
    private static (float[] Min, float[] Max)? Bounds(UObject volume, Dictionary<string, UObject> byPath, Dictionary<string, UObject?> templates)
    {
        object? Of(IEnumerable<FPropertyTag> props, string name) => props.FirstOrDefault(p => p.Name.Text == name)?.Tag?.GenericValue;
        if (Of(volume.Properties, "BrushComponent") is not FPackageIndex index || index.Load() is not { } brush) return null;
        if (Of(brush.Properties, "BrushBodySetup") is not FPackageIndex setupIndex || setupIndex.Load() is not { } setup) return null;
        if (Of(setup.Properties, "AggGeom") is not FScriptStruct { StructType: FStructFallback geometry }) return null;
        if (Of(geometry.Properties, "ConvexElems") is not UScriptArray shapes) return null;
        var world = WorldTransform(brush, byPath, templates);
        float[] min = [float.MaxValue, float.MaxValue, float.MaxValue], max = [float.MinValue, float.MinValue, float.MinValue];
        foreach (var shape in shapes.Properties)
        {
            if (shape.GenericValue is not FScriptStruct { StructType: FStructFallback element }) continue;
            if (Of(element.Properties, "VertexData") is not UScriptArray vertices) continue;
            foreach (var vertex in vertices.Properties)
            {
                if (vertex.GenericValue is not FScriptStruct { StructType: FVector local }) continue;
                var at = Coord.Position(world.TransformPosition(local));
                for (var i = 0; i < 3; i++) { min[i] = MathF.Min(min[i], at[i]); max[i] = MathF.Max(max[i], at[i]); }
            }
        }
        return min[0] <= max[0] ? (min, max) : null;
    }

    private (float Priority, MapPost Post)? Post(UObject volume)
    {
        if (volume.Properties.FirstOrDefault(p => p.Name.Text == "bEnabled")?.Tag?.GenericValue is false) return null;
        if (volume.Properties.FirstOrDefault(p => p.Name.Text == "Settings")?.Tag?.GenericValue is not FScriptStruct { StructType: FStructFallback settings }) return null;
        object? Get(string name) => settings.Properties.FirstOrDefault(p => p.Name.Text == name)?.Tag?.GenericValue;
        bool Overrides(string name) => Get("bOverride_" + name) is true;
        float Number(string name, float missing) => Overrides(name) && Get(name) is { } v and (float or double) ? Convert.ToSingle(v) : missing;
        var result = new MapPost(Number("BloomIntensity", 0f), Number("VignetteIntensity", 0f));
        if (result.Bloom <= 0 && result.Vignette <= 0) return null;
        var priority = volume.Properties.FirstOrDefault(p => p.Name.Text == "Priority")?.Tag?.GenericValue is float f ? f : 0f;
        return (priority, result);
    }

    private MapReflection? Reflection(UObject e, string shape, Dictionary<string, UObject> byPath, Dictionary<string, UObject?> templates)
    {
        // A capture of the scene itself would need the baked data, which these levels leave empty.
        if (shape != "sky" && Text(e, "ReflectionSourceType", templates)?.EndsWith("SpecifiedCubemap", StringComparison.Ordinal) != true) return null;
        // A sky light set to its SkyLightData reflects the processed cube inside that asset; the Cubemap it still
        // holds is a leftover Unreal ignores.
        var processed = shape == "sky" && Text(e, "SourceType", templates)?.EndsWith("SpecifiedSkyLightData", StringComparison.Ordinal) == true;
        if (shape == "sky" && !processed && Text(e, "SourceType", templates)?.EndsWith("SpecifiedCubemap", StringComparison.Ordinal) != true) return null;
        if (Tag(e, processed ? "SkyLightData" : "Cubemap", templates)?.Tag?.GenericValue is not FPackageIndex index || packages.FilePath(index) is not { } cubemap) return null;
        var world = WorldTransform(e, byPath, templates);
        float[] tint = shape == "sky"
            ? LinearColor(e, templates, "ReflectionLightColor")
            : LinearColor(e, templates, "ReflectionTintColor");
        var strength = Float(e, shape == "sky" ? "Intensity" : "Brightness", templates) ?? 1f;
        float[] extent = [0, 0, 0];
        if (shape == "sphere")
        {
            var radius = (Float(e, "InfluenceRadius", templates) ?? 1000f) * MathF.Max(world.Scale3D.X, MathF.Max(world.Scale3D.Y, world.Scale3D.Z)) / 100f;
            extent = [radius, radius, radius];
        }
        // A box capture's influence is the component's transform applied to a ±1 cm box.
        else if (shape == "box") extent = [MathF.Abs(world.Scale3D.X) / 100f, MathF.Abs(world.Scale3D.Z) / 100f, MathF.Abs(world.Scale3D.Y) / 100f];
        return new MapReflection(shape, Coord.Position(world.Translation), extent, cubemap,
            [tint[0] * strength, tint[1] * strength, tint[2] * strength], processed ? 0f : Float(e, "SourceCubemapAngle", templates) ?? 0f);
    }

    /// <summary>
    /// Manual exposure without the physical camera: Unreal then uses EV100 = 0 shifted by the bias, i.e. an
    /// exposure of 2^bias / 1.2, returned as EV100 = -bias.
    /// </summary>
    private static float? ManualExposure(UObject volume)
    {
        if (volume.Properties.FirstOrDefault(p => p.Name.Text == "bEnabled")?.Tag?.GenericValue is false) return null;
        if (volume.Properties.FirstOrDefault(p => p.Name.Text == "Settings")?.Tag?.GenericValue is not FScriptStruct { StructType: FStructFallback settings }) return null;
        object? Get(string name) => settings.Properties.FirstOrDefault(p => p.Name.Text == name)?.Tag?.GenericValue;
        if (Get("AutoExposureMethod")?.ToString()?.EndsWith("AEM_Manual") != true || Get("AutoExposureApplyPhysicalCameraExposure") is true) return null;
        return -(Get("AutoExposureBias") switch { float f => f, double d => (float)d, _ => 0f });
    }

    /// <summary>An enabled, desktop trigger's main light (each LGTMap also holds a <c>bMobileOnly</c> copy).</summary>
    private static MapMainLight? MainLight(UObject trigger)
    {
        object? Prop(IEnumerable<FPropertyTag> props, string name) => props.FirstOrDefault(p => p.Name.Text == name)?.Tag?.GenericValue;
        if (Prop(trigger.Properties, "bMobileOnly") is true || Prop(trigger.Properties, "bEnable") is false) return null;
        if (Prop(trigger.Properties, "OverrideMainLightParam") is not FScriptStruct { StructType: FStructFallback p }) return null;
        float? Num(string name) => Prop(p.Properties, name) switch { float f => f, double d => (float)d, _ => null };
        // Cooked as a three-float struct that CUE4Parse may type as FVector or TIntVector3<float>: read X/Y/Z by name.
        if (Num("Intensity") is not { } intensity || Prop(p.Properties, "LightDirection") is not FScriptStruct { StructType: { } dirStruct }) return null;
        static float Axis(object s, string name) => (s.GetType().GetField(name)?.GetValue(s) ?? s.GetType().GetProperty(name)?.GetValue(s)) switch
        {
            float f => f, double d => (float)d, int i => i, _ => float.NaN,
        };
        var dir = (X: Axis(dirStruct, "X"), Y: Axis(dirStruct, "Y"), Z: Axis(dirStruct, "Z"));
        if (float.IsNaN(dir.X + dir.Y + dir.Z)) return null;
        float[] color = [1, 1, 1];
        if (Prop(p.Properties, "LightColor") is FScriptStruct { StructType: FColor c }) color = [Srgb(c.R), Srgb(c.G), Srgb(c.B)];
        var useTemp = Prop(p.Properties, "bUseTemperature") is true;
        var tempK = Num("Temperature");
        var tempTint = tempK is { } k ? Tint([1, 1, 1], k) : null;
        if (useTemp) color = Tint(color, tempK ?? 6500f);
        var d = Coord.Direction((float)dir.X, (float)dir.Y, (float)dir.Z);
        var length = MathF.Sqrt(d[0] * d[0] + d[1] * d[1] + d[2] * d[2]);
        return length > 1e-6f ? new MapMainLight(intensity, color, [d[0] / length, d[1] / length, d[2] / length], useTemp, tempTint) : null;
    }

    private static float Srgb(byte v) { var c = v / 255f; return c <= 0.04045f ? c / 12.92f : MathF.Pow((c + 0.055f) / 1.055f, 2.4f); }

    /// <summary>Fixed exposure of an unbound, enabled volume: the middle of its auto-exposure range plus bias.</summary>
    private static float? Exposure(UObject volume)
    {
        if (volume.Properties.FirstOrDefault(p => p.Name.Text == "bUnbound")?.Tag?.GenericValue is not true) return null;
        if (volume.Properties.FirstOrDefault(p => p.Name.Text == "bEnabled")?.Tag?.GenericValue is false) return null;
        if (volume.Properties.FirstOrDefault(p => p.Name.Text == "Settings")?.Tag?.GenericValue is not FScriptStruct { StructType: FStructFallback settings }) return null;
        return Exposure(settings);
    }

    /// <summary>Post-process settings' fixed exposure: the middle of the auto-exposure range plus bias.</summary>
    private static float? Exposure(FStructFallback settings)
    {
        float? Get(string name) => settings.Properties.FirstOrDefault(p => p.Name.Text == name)?.Tag?.GenericValue switch { float f => f, double d => (float)d, _ => null };
        if (Get("AutoExposureMinBrightness") is not { } min) return null;
        var max = Get("AutoExposureMaxBrightness") ?? min;
        return (min + max) / 2 + (Get("AutoExposureBias") ?? 0);
    }

    /// <summary>
    /// The sky light's captured irradiance (<c>SkyLightData.IrradianceEnvironmentMap</c>): 9 RGB coefficients of
    /// radiance, interleaved per coefficient (its DC term × Y00 matches the asset's <c>AverageBrightness</c>).
    /// Unreal's basis is z-up with Y1-1 = -y and Y11 = -x; moved to three.js axes (x, z, y), only bands 0–1 are kept
    /// because band 2 does not move between the two frames by a swap of indices.
    /// </summary>
    private MapSky? Sky(UObject e, Dictionary<string, UObject?> templates)
    {
        var path = Tag(e, "SkyLightData", templates)?.Tag?.GenericValue as FPackageIndex;
        var objectPath = Packages.ObjectPath(path);
        if (objectPath == null) return null;
        try
        {
            var file = objectPath.Split('.')[0];
            var data = packages.Load(packages.FilePath(path!) ?? ("SilverPalace/Content/" + file["/Game/".Length..] + ".uasset"))
                .GetExports().FirstOrDefault(x => x.ExportType == "SkyLightData");
            if (data?.Properties.FirstOrDefault(p => p.Name.Text == "IrradianceEnvironmentMap")?.Tag?.GenericValue is not UScriptArray array) return null;
            var ue = array.Properties.Select(p => p?.GenericValue switch { float f => f, double d => (float)d, _ => 0f }).ToArray();
            if (ue.Length < 12) return null;
            var sh = new float[27];
            for (var c = 0; c < 3; c++)
            {
                sh[0 * 3 + c] = ue[0 * 3 + c];
                sh[1 * 3 + c] = ue[2 * 3 + c];   // three y (up)   = Unreal z
                sh[2 * 3 + c] = -ue[1 * 3 + c];  // three z        = Unreal y, whose basis is -y
                sh[3 * 3 + c] = -ue[3 * 3 + c];  // three x        = Unreal x, whose basis is -x
            }
            return new MapSky(sh, Float(e, "Intensity", templates) ?? 1f, LinearColor(e, templates), objectPath);
        }
        catch (Exception ex) when (ex is not OutOfMemoryException) { return null; }
    }

    /// <summary>Unreal's <c>ULocalLightComponent::GetUnitsConversionFactor</c> to candelas (unitless is 1/16 of Unreal's old scale).</summary>
    private static float Units(string? units, float cosHalfCone) => units switch
    {
        "ELightUnits::Candelas" or "Candelas" => 1f,
        "ELightUnits::Lumens" or "Lumens" => 1f / (2f * MathF.PI * (1f - Math.Clamp(cosHalfCone, -1f, 0.9999f))),
        "ELightUnits::EV" or "EV" => 1f, // converted below only when seen; none in the airship
        _ => 16f / 10000f,
    };

    private static float[] LinearColor(UObject e, Dictionary<string, UObject?> templates, string name = "LightColor")
    {
        if (Tag(e, name, templates)?.Tag?.GenericValue is not { } value) return [1, 1, 1];
        var c = value switch
        {
            FColor f => f,
            FScriptStruct { StructType: FColor sf } => sf,
            _ => new FColor(255, 255, 255, 255),
        };
        static float Lin(byte b) { var s = b / 255f; return s <= 0.04045f ? s / 12.92f : MathF.Pow((s + 0.055f) / 1.055f, 2.4f); }
        return [Lin(c.R), Lin(c.G), Lin(c.B)];
    }

    /// <summary>Black-body tint, normalised so 6500 K is white (Unreal divides by the D65 colour the same way).</summary>
    private static float[] Tint(float[] color, float kelvin)
    {
        static (float R, float G, float B) Body(float k)
        {
            var t = k / 100f;
            var r = t <= 66 ? 1f : Math.Clamp(1.292936186f * MathF.Pow(t - 60, -0.1332047592f), 0, 1);
            var g = t <= 66 ? Math.Clamp(0.3900815788f * MathF.Log(t) - 0.6318414438f, 0, 1) : Math.Clamp(1.129890861f * MathF.Pow(t - 60, -0.0755148492f), 0, 1);
            var b = t >= 66 ? 1f : t <= 19 ? 0f : Math.Clamp(0.5432067891f * MathF.Log(t - 10) - 1.19625408f, 0, 1);
            static float Lin(float s) => s <= 0.04045f ? s / 12.92f : MathF.Pow((s + 0.055f) / 1.055f, 2.4f);
            return (Lin(r), Lin(g), Lin(b));
        }
        var (r, g, b) = Body(kelvin);
        var (wr, wg, wb) = Body(6500f);
        return [color[0] * r / wr, color[1] * g / wg, color[2] * b / wb];
    }

    private static FTransform WorldTransform(UObject comp, Dictionary<string, UObject> byPath, Dictionary<string, UObject?> templates)
    {
        var chain = new List<UObject>();
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        for (UObject? cur = comp; cur != null && chain.Count < 16 && seen.Add(cur.GetPathName());)
        {
            chain.Add(cur);
            var parent = Packages.ObjectPath(Tag(cur, "AttachParent", templates)?.Tag?.GenericValue as FPackageIndex);
            cur = parent != null && byPath.TryGetValue(parent, out var p) ? p : null;
        }
        var acc = FTransform.Identity;
        for (var i = chain.Count - 1; i >= 0; i--)
        {
            var c = chain[i];
            var loc = Tag(c, "RelativeLocation", templates)?.Tag?.GenericValue switch { FVector v => v, FScriptStruct { StructType: FVector sv } => sv, _ => FVector.ZeroVector };
            var rot = Tag(c, "RelativeRotation", templates)?.Tag?.GenericValue switch { FRotator r => r, FScriptStruct { StructType: FRotator sr } => sr, _ => new FRotator(0, 0, 0) };
            var scale = Tag(c, "RelativeScale3D", templates)?.Tag?.GenericValue switch { FVector v => v, FScriptStruct { StructType: FVector sv } => sv, _ => new FVector(1, 1, 1) };
            acc = Compose(acc, new FTransform(rot.Quaternion(), loc, scale));
        }
        return acc;
    }

    private static FTransform Compose(FTransform parent, FTransform child)
    {
        var scaled = new FVector(parent.Scale3D.X * child.Translation.X, parent.Scale3D.Y * child.Translation.Y, parent.Scale3D.Z * child.Translation.Z);
        var moved = parent.Rotation.RotateVector(scaled);
        var q1 = parent.Rotation;
        var q2 = child.Rotation;
        var rotation = new FQuat(
            q1.W * q2.X + q1.X * q2.W + q1.Y * q2.Z - q1.Z * q2.Y,
            q1.W * q2.Y - q1.X * q2.Z + q1.Y * q2.W + q1.Z * q2.X,
            q1.W * q2.Z + q1.X * q2.Y - q1.Y * q2.X + q1.Z * q2.W,
            q1.W * q2.W - q1.X * q2.X - q1.Y * q2.Y - q1.Z * q2.Z);
        rotation.Normalize();
        return new FTransform(rotation, parent.Translation + moved,
            new FVector(parent.Scale3D.X * child.Scale3D.X, parent.Scale3D.Y * child.Scale3D.Y, parent.Scale3D.Z * child.Scale3D.Z));
    }

    private static float? Float(UObject e, string name, Dictionary<string, UObject?> templates) => Tag(e, name, templates)?.Tag?.GenericValue switch
    {
        float f => f,
        double d => (float)d,
        int i => i,
        _ => null,
    };

    private static bool? Bool(UObject e, string name, Dictionary<string, UObject?> templates) => Tag(e, name, templates)?.Tag?.GenericValue as bool?;

    private static string? Text(UObject e, string name, Dictionary<string, UObject?> templates) => Tag(e, name, templates)?.Tag?.GenericValue?.ToString();

    /// <summary>The property on the component or, when the level left it at the blueprint's value, on its template.</summary>
    private static FPropertyTag? Tag(UObject obj, string name, Dictionary<string, UObject?> templates)
    {
        UObject? cur = obj;
        for (var depth = 0; depth < 4 && cur != null; depth++)
        {
            if (cur.Properties.FirstOrDefault(p => p.Name.Text == name) is { } hit) return hit;
            if (cur.Template == null || cur.Template.GetPathName() is not { Length: > 0 } path) break;
            if (!templates.TryGetValue(path, out var next))
            {
                try { next = cur.Template.Load(); }
                catch { next = null; }
                templates[path] = next;
            }
            cur = next;
        }
        return null;
    }

    /// <summary>Property names and values of each light component, for checking what the level stores.</summary>
    public IReadOnlyList<Dictionary<string, string?>> Dump(string mapPath) => packages.Load(mapPath).GetExports()
        .Where(e => e.ExportType.EndsWith("LightComponent", StringComparison.Ordinal) || e.ExportType is "PostProcessVolume" or "BoxReflectionCaptureComponent" or "SkyLightComponent" or "StaticMeshComponent" or "StaticMeshActor" || e.ExportType.Contains("Trigger", StringComparison.Ordinal))
        .Select(e =>
        {
            var d = new Dictionary<string, string?> { ["$type"] = e.ExportType, ["$name"] = e.GetPathName() };
            foreach (var p in e.Properties) d[p.Name.Text] = Show(p.Tag?.GenericValue);
            return d;
        }).ToArray();

    private static string? Show(object? value) => value switch
    {
        FScriptStruct { StructType: FStructFallback fb } => "{" + string.Join("; ", fb.Properties.Select(p => p.Name.Text + "=" + Show(p.Tag?.GenericValue))) + "}",
        UScriptArray a => "[" + string.Join(", ", a.Properties.Take(12).Select(p => Show(p?.GenericValue))) + "]",
        _ => value?.ToString(),
    };
}

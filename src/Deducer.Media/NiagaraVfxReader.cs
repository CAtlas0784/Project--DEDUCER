using System.Globalization;
using CUE4Parse.UE4.Assets;
using CUE4Parse.UE4.Assets.Exports;
using CUE4Parse.UE4.Assets.Exports.Material;
using CUE4Parse.UE4.Assets.Exports.StaticMesh;
using CUE4Parse.UE4.Assets.Objects;
using CUE4Parse.UE4.Objects.Core.Math;
using CUE4Parse.UE4.Objects.Core.Misc;
using CUE4Parse.UE4.Objects.UObject;

namespace Deducer.Media;

public sealed record NiagaraVfxModuleData(
    string Name,
    string Stage, // system | emitter | spawn | update | stateless
    string Status, // supported | approximated | unsupported
    string Source, // statelessModule | vmStatScope | rapidIteration
    IReadOnlyDictionary<string, object?>? Inputs = null);

public sealed record NiagaraVfxCurveData(
    string Name,
    string Kind, // float | vec2 | vec3 | color
    int ChannelCount,
    float MinTime,
    float MaxTime,
    float[] Samples,
    string? BindingHint = null);

public sealed record NiagaraVfxSpawnInfo(
    string Type, // Burst | Rate
    float SpawnTime,
    int? BurstCountMin,
    int? BurstCountMax,
    float? RateMin,
    float? RateMax,
    float SpawnProbability);

public sealed record NiagaraVfxShapeLocation(
    string Shape, // Sphere | Box | Cylinder | Ring | Torus | Plane
    float[]? BoxSize,
    float? SphereRadius,
    float? CylinderRadius,
    float? CylinderHeight,
    float? RingRadius,
    float? DiscCoverage,
    float? TorusLargeRadius,
    float? TorusHandleRadius,
    float[]? PlaneSize,
    float[]? Offset,
    float[]? RotationEulerDeg,
    float[]? Scale,
    bool SurfaceOnly);

public sealed record NiagaraVfxVelocitySpec(
    string Mode, // Linear | InCone | FromPoint
    float[]? LinearMin,
    float[]? LinearMax,
    float? ConeSpeedMin,
    float? ConeSpeedMax,
    float? ConeAngleDeg,
    float? PointSpeedMin,
    float? PointSpeedMax,
    float[]? PointOrigin);

public sealed record NiagaraVfxSubUvSpec(
    string AnimationMode,
    int? NumFrames,
    float? PlayRate,
    float? StartFrame,
    NiagaraVfxCurveData? FrameIndexCurve,
    bool SubImageBlend);

public sealed record NiagaraVfxRibbonSpec(
    string? UvDistributionMode,
    float? TilingLengthMeters,
    int? WidthSegmentationCount,
    float? RibbonWidthMeters);

public sealed record NiagaraVfxMeshSpec(
    float[]? MeshScale,
    float[]? MeshRotationEulerDeg,
    float[]? PivotOffsetMeters,
    float[]? RotationRateDegPerSec,
    string? MeshFacingMode);

public sealed record NiagaraVfxLightSpec(
    float? RadiusMeters,
    NiagaraVfxCurveData? RadiusCurveMeters,
    float? FalloffExponent);

public sealed record NiagaraVfxFeatureSummary(
    IReadOnlyList<string> Supported,
    IReadOnlyList<string> Approximated,
    IReadOnlyList<string> Unsupported,
    IReadOnlyList<string> Unavailable);

public sealed record NiagaraVfxUserParameter(
    string Name,
    string TypeName,
    object? DefaultValue);

public sealed record NiagaraVfxRendererData(
    string RendererKind, // sprite | mesh | ribbon | light | other
    string RawType,
    string Name,
    string EmitterName,
    string? MaterialObjectPath,
    string? MaterialFilePath,
    MaterialInfo? Material,
    string? MeshObjectPath,
    string? MeshFilePath,
    float[] SubImageSize, // [cols, rows]
    string Alignment,
    string FacingMode,
    float? SpawnRate,
    int? BurstCount,
    float? LifetimeMin,
    float? LifetimeMax,
    float[]? InitialSize, // [x, y, z] in meters (Y-up)
    float[]? Velocity, // [x, y, z] in m/s (Y-up)
    float[]? Color, // [r, g, b, a]
    bool? IsLooping,
    string SimulationStatus, // moduleResolved | partial | approximated
    IReadOnlyList<string> Warnings,
    string? EmitterMode = null, // Stateless | Standard
    string? SimTarget = null, // Stateless | CPUSim | GPUComputeSim
    bool? LocalSpace = null,
    bool? Deterministic = null,
    int? RandomSeed = null,
    string? LoopBehavior = null, // Once | Multiple | Infinite
    float? LoopDuration = null,
    float? LoopDelay = null,
    int? LoopCount = null,
    IReadOnlyList<NiagaraVfxSpawnInfo>? SpawnInfos = null,
    float[]? Gravity = null, // m/s^2 Y-up
    float[]? Acceleration = null, // m/s^2 Y-up
    float? Drag = null,
    float? SpriteRotationDeg = null,
    float? SpriteRotationRateDegPerSec = null,
    float? CameraOffsetMeters = null,
    float[]? CustomFacingVector = null,
    float[]? CustomAlignmentVector = null,
    float[]? FixedBoundsMin = null,
    float[]? FixedBoundsMax = null,
    NiagaraVfxShapeLocation? ShapeLocation = null,
    NiagaraVfxVelocitySpec? VelocitySpec = null,
    NiagaraVfxSubUvSpec? SubUv = null,
    NiagaraVfxRibbonSpec? Ribbon = null,
    NiagaraVfxMeshSpec? MeshSettings = null,
    NiagaraVfxLightSpec? LightSettings = null,
    IReadOnlyList<NiagaraVfxModuleData>? Modules = null,
    IReadOnlyList<NiagaraVfxCurveData>? Curves = null,
    IReadOnlyList<string>? ActiveBindings = null,
    IReadOnlyList<string>? DataInterfaceTypes = null,
    NiagaraVfxFeatureSummary? Features = null);

public sealed record NiagaraVfxSystemData(
    string AssetPath,
    string Name,
    string Kind,
    IReadOnlyList<string> Emitters,
    IReadOnlyList<NiagaraVfxRendererData> Renderers,
    IReadOnlyList<string> MissingDependencies,
    IReadOnlyList<string> Warnings,
    IReadOnlyList<NiagaraVfxUserParameter>? UserParameters = null,
    string? SystemLoopBehavior = null,
    float? SystemLoopDuration = null);

public sealed record NiagaraVfxCatalogItem(string Path, string Name, string Category);

public sealed record NiagaraVfxCoverageCount(string Name, int Count);

public sealed record NiagaraVfxCoverageReport(
    int TotalCatalogSystems,
    int SampledSystems,
    int FailedSystems,
    int TotalEmitters,
    int CpuEmitters,
    int GpuEmitters,
    int StatelessEmitters,
    int TotalRenderers,
    int ModuleResolvedRenderers,
    int PartialRenderers,
    int ApproximatedRenderers,
    int SpritesWithRealTexture,
    int SpritesNeedingRadialFallback,
    int MeshesWithMaterial,
    int MeshesMissingMaterial,
    IReadOnlyList<NiagaraVfxCoverageCount> RendererKinds,
    IReadOnlyList<NiagaraVfxCoverageCount> TopModules,
    IReadOnlyList<NiagaraVfxCoverageCount> DataInterfaces);

/// <summary>
/// Extracts per-emitter renderers, OverrideMaterials, SubUV flipbook grids, Stateless module graphs,
/// VM StatScope module stacks, ShaderLUT curves, and honest simulation diagnostics from
/// <c>UNiagaraSystem</c> and <c>UNiagaraEmitter</c> packages.
/// </summary>
public sealed partial class NiagaraVfxReader(Packages packages, MaterialReader materials, NiagaraGpuShaderExtractor? gpuShaders = null)
{
    private static readonly HashSet<string> SupportedModuleNames = new(StringComparer.OrdinalIgnoreCase)
    {
        "EmitterState", "SystemState", "SpawnRate", "SpawnBurst_Instantaneous",
        "InitializeParticle", "ParticleState", "ScaleColor", "ScaleSpriteSize", "ScaleMeshSize",
        "ScaleSpriteSizeBySpeed", "AddVelocity", "ShapeLocation", "Drag", "GravityForce",
        "AccelerationForce", "SolveForcesAndVelocity", "SolveVelocitiesAndForces",
        "SubUVAnimation", "SpriteRotationRate", "MeshRotationRate", "InitialMeshOrientation",
        "UpdateMeshOrientation", "SpriteFacingAndAlignment", "CameraOffset", "LightAttributes",
        "DynamicMaterialParameters", "ApplyOwnerScaleToAttributes", "CurlNoiseForce",
    };

    private static readonly HashSet<string> ApproximatedModuleNames = new(StringComparer.OrdinalIgnoreCase)
    {
        "SpawnPerUnit", "VortexVelocity", "PointAttractionForce", "ApplyInitialForces",
        "ScaleRibbonWidth", "RibbonFacing", "CullVis", "DecalAttributes", "MeshIndex",
        "SetVariables(Custom)", "Empty",
    };

    public IReadOnlyList<NiagaraVfxCatalogItem> BuildCatalog()
    {
        return packages.Provider.Files.Values
            .Where(f => f.Extension.Equals("uasset", StringComparison.OrdinalIgnoreCase) &&
                        (f.Path.Contains("/EffectRes/", StringComparison.OrdinalIgnoreCase) ||
                         f.Path.Contains("/FX/", StringComparison.OrdinalIgnoreCase) ||
                         f.Path.Contains("/SeqRes/", StringComparison.OrdinalIgnoreCase) ||
                         f.Path.Contains("/CharacterCreation/", StringComparison.OrdinalIgnoreCase)) &&
                        f.NameWithoutExtension.StartsWith("NS_", StringComparison.OrdinalIgnoreCase))
            .OrderBy(f => f.Path, StringComparer.OrdinalIgnoreCase)
            .Select(f =>
            {
                var cat = f.Path.Contains("/EffectRes/Char/", StringComparison.OrdinalIgnoreCase) ? "Character"
                    : f.Path.Contains("/SeqRes/", StringComparison.OrdinalIgnoreCase) ? "Sequence"
                    : "Environment";
                return new NiagaraVfxCatalogItem(f.Path, f.NameWithoutExtension, cat);
            })
            .ToArray();
    }

    public NiagaraVfxSystemData? Read(string path)
    {
        var filePath = packages.FilePath(path);
        if (filePath == null) return null;

        var pkg = packages.Load(filePath);
        var exports = pkg.GetExports().ToArray();
        var primary = exports.FirstOrDefault(e => e.ExportType == "NiagaraSystem")
            ?? exports.FirstOrDefault(e => e.ExportType == "NiagaraEmitter");
        if (primary == null) return null;

        var missingDeps = new List<string>();
        var sysWarnings = new List<string>();

        var userParams = ExtractUserParameters(primary);
        var (sysLoopBehavior, sysLoopDuration) = ExtractSystemState(primary);
        var systemUpdateScript = ResolveScriptProp(primary, "SystemUpdateScript");
        var compiledVariables = ExtractCompiledVariableNames(primary);

        var emitterRecords = ResolveEmitters(primary, exports, missingDeps, sysWarnings);

        var emitterNames = emitterRecords.Select(e => e.HandleName).Distinct(StringComparer.OrdinalIgnoreCase).ToArray();
        var renderers = new List<NiagaraVfxRendererData>();

        foreach (var em in emitterRecords)
        {
            if (em.Mode == "Stateless" && em.StatelessEmitter != null)
            {
                ExtractStatelessEmitter(em, sysLoopBehavior, sysLoopDuration, missingDeps, renderers);
            }
            else if (em.StandardEmitter != null)
            {
                ExtractStandardEmitter(em, systemUpdateScript, compiledVariables, sysLoopBehavior, sysLoopDuration, missingDeps, renderers);
            }
        }

        if (renderers.Count == 0)
            sysWarnings.Add("NiagaraSystem contains no active Sprite/Mesh/Ribbon/Light renderers.");

        return new NiagaraVfxSystemData(
            filePath,
            primary.Name,
            primary.ExportType,
            emitterNames,
            renderers,
            missingDeps.Distinct(StringComparer.OrdinalIgnoreCase).ToArray(),
            sysWarnings,
            userParams.Count > 0 ? userParams : null,
            sysLoopBehavior,
            sysLoopDuration);
    }

    public NiagaraVfxCoverageReport BuildCoverageReport(int sampleLimit = 200)
    {
        var catalog = BuildCatalog();
        var take = Math.Clamp(sampleLimit, 1, catalog.Count);
        var step = Math.Max(1, catalog.Count / take);
        var sample = new List<NiagaraVfxCatalogItem>(take);
        for (var i = 0; i < catalog.Count && sample.Count < take; i += step)
            sample.Add(catalog[i]);

        int failed = 0, totalEmitters = 0, cpu = 0, gpu = 0, stateless = 0;
        int totalRenderers = 0, modResolved = 0, partial = 0, approx = 0;
        int spritesTex = 0, spritesRadial = 0, meshesMat = 0, meshesNoMat = 0;
        var kindCounts = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
        var modCounts = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
        var diCounts = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);

        foreach (var item in sample)
        {
            try
            {
                var data = Read(item.Path);
                if (data == null) { failed++; continue; }

                var seenEmitters = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                foreach (var r in data.Renderers)
                {
                    totalRenderers++;
                    kindCounts[r.RendererKind] = kindCounts.GetValueOrDefault(r.RendererKind) + 1;

                    if (seenEmitters.Add(r.EmitterName))
                    {
                        totalEmitters++;
                        if (string.Equals(r.SimTarget, "Stateless", StringComparison.OrdinalIgnoreCase)) stateless++;
                        else if (string.Equals(r.SimTarget, "GPUComputeSim", StringComparison.OrdinalIgnoreCase)) gpu++;
                        else cpu++;
                    }

                    switch (r.SimulationStatus)
                    {
                        case "moduleResolved": modResolved++; break;
                        case "partial": partial++; break;
                        default: approx++; break;
                    }

                    if (r.RendererKind == "sprite")
                    {
                        var hasTex = r.Material != null &&
                                     (!string.IsNullOrEmpty(r.Material.BaseColor) ||
                                      !string.IsNullOrEmpty(r.Material.Opacity) ||
                                      !string.IsNullOrEmpty(r.Material.Emissive) ||
                                      !string.IsNullOrEmpty(r.Material.EmissiveMask));
                        if (hasTex) spritesTex++;
                        else spritesRadial++;
                    }
                    else if (r.RendererKind == "mesh")
                    {
                        if (r.Material != null) meshesMat++;
                        else meshesNoMat++;
                    }

                    if (r.Modules != null)
                    {
                        foreach (var m in r.Modules)
                            modCounts[m.Name] = modCounts.GetValueOrDefault(m.Name) + 1;
                    }
                    if (r.DataInterfaceTypes != null)
                    {
                        foreach (var di in r.DataInterfaceTypes)
                            diCounts[di] = diCounts.GetValueOrDefault(di) + 1;
                    }
                }
            }
            catch
            {
                failed++;
            }
        }

        return new NiagaraVfxCoverageReport(
            catalog.Count,
            sample.Count,
            failed,
            totalEmitters,
            cpu,
            gpu,
            stateless,
            totalRenderers,
            modResolved,
            partial,
            approx,
            spritesTex,
            spritesRadial,
            meshesMat,
            meshesNoMat,
            kindCounts.OrderByDescending(kv => kv.Value).Select(kv => new NiagaraVfxCoverageCount(kv.Key, kv.Value)).ToArray(),
            modCounts.OrderByDescending(kv => kv.Value).Take(30).Select(kv => new NiagaraVfxCoverageCount(kv.Key, kv.Value)).ToArray(),
            diCounts.OrderByDescending(kv => kv.Value).Take(20).Select(kv => new NiagaraVfxCoverageCount(kv.Key, kv.Value)).ToArray());
    }

    // ------------------------------------------------------------------------
    // Stateless Emitter Extraction (100% Unbaked UE5.4 Modules)
    // ------------------------------------------------------------------------
    private void ExtractStatelessEmitter(
        ResolvedEmitter em,
        string? sysLoopBehavior,
        float? sysLoopDuration,
        List<string> missingDeps,
        List<NiagaraVfxRendererData> outRenderers)
    {
        var sl = em.StatelessEmitter!;
        var rendererProps = CollectRendererProperties(sl, PropVal(sl, "RendererProperties") as UScriptArray, em.ScopeExports);
        if (rendererProps.Count == 0) return;

        // EmitterState
        string? loopBehavior = null;
        float? loopDuration = null;
        float? loopDelay = null;
        int? loopCount = null;
        if (UnwrapStruct(PropVal(sl, "EmitterState")) is { } es)
        {
            loopBehavior = NormalizeLoopBehavior(PropVal(es, "LoopBehavior")?.ToString());
            if (TryReadScalarDist(PropVal(es, "LoopDuration"), out var ldMin, out var ldMax) && (ldMin > 0 || ldMax > 0))
                loopDuration = (ldMin + ldMax) * 0.5f;
            if (TryReadScalarDist(PropVal(es, "LoopDelay"), out var delayMin, out var delayMax) && (delayMin > 0 || delayMax > 0))
                loopDelay = (delayMin + delayMax) * 0.5f;
            if (PropVal(es, "LoopCount") is int lc && lc > 0)
                loopCount = lc;
        }
        loopBehavior ??= sysLoopBehavior ?? "Infinite";
        loopDuration ??= sysLoopDuration;
        bool? isLooping = loopBehavior switch
        {
            "Once" => false,
            "Multiple" => (loopCount ?? 1) > 1,
            "Infinite" => true,
            _ => null,
        };

        // SpawnInfos
        var spawnInfos = new List<NiagaraVfxSpawnInfo>();
        float totalSpawnRate = 0f;
        int totalBurst = 0;
        var hasRate = false;
        var hasBurst = false;
        if (PropVal(sl, "SpawnInfos") is UScriptArray siArr)
        {
            foreach (var item in siArr.Properties)
            {
                var st = UnwrapStruct(item?.GenericValue);
                if (st == null || !BoolProp(st, "bEnabled", true)) continue;
                var rawType = PropVal(st, "Type")?.ToString() ?? "Burst";
                var isBurstType = rawType.Contains("Burst", StringComparison.OrdinalIgnoreCase);
                var spawnTime = NumProp(st, "SpawnTime") ?? 0f;
                var prob = TryReadScalarDist(PropVal(st, "SpawnProbability"), out var pMin, out var pMax) ? (pMin + pMax) * 0.5f : 1f;

                if (isBurstType)
                {
                    hasBurst = true;
                    int bMin = 1, bMax = 1;
                    if (TryReadScalarDist(PropVal(st, "Amount"), out var aMin, out var aMax))
                    {
                        bMin = Math.Max(0, (int)MathF.Round(aMin));
                        bMax = Math.Max(bMin, (int)MathF.Round(aMax));
                    }
                    totalBurst += (bMin + bMax) / 2;
                    spawnInfos.Add(new NiagaraVfxSpawnInfo("Burst", spawnTime, bMin, bMax, null, null, prob));
                }
                else
                {
                    hasRate = true;
                    float rMin = 0f, rMax = 0f;
                    if (TryReadScalarDist(PropVal(st, "Rate"), out var rrMin, out var rrMax))
                    {
                        rMin = Math.Max(0f, rrMin);
                        rMax = Math.Max(rMin, rrMax);
                    }
                    totalSpawnRate += (rMin + rMax) * 0.5f;
                    spawnInfos.Add(new NiagaraVfxSpawnInfo("Rate", spawnTime, null, null, rMin, rMax, prob));
                }
            }
        }

        // Modules
        var modules = new List<NiagaraVfxModuleData>();
        var curves = new List<NiagaraVfxCurveData>();
        var supported = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var approx = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var unsup = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var unavail = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        if (hasBurst) supported.Add("SpawnBurst");
        if (hasRate) supported.Add("SpawnRate");
        supported.Add("EmitterState");

        float? lifeMin = null, lifeMax = null;
        float[]? initColor = null;
        float[]? initSpriteSize = null; // [x, y, 1] meters
        float[]? initMeshScale = null; // [x, y, z] Y-up
        float? initRibbonWidth = null; // meters
        float[]? linearVel = null; // m/s Y-up
        float[]? gravity = null; // m/s^2 Y-up
        float[]? acceleration = null; // m/s^2 Y-up
        float? drag = null;
        float? spriteRotRate = null;
        float? cameraOffset = null;
        float[]? customFacing = null;
        float[]? customAlign = null;
        float[]? meshInitRot = null;
        float[]? meshRotRate = null;
        NiagaraVfxShapeLocation? shapeLoc = null;
        NiagaraVfxVelocitySpec? velSpec = null;
        NiagaraVfxSubUvSpec? subUvSpec = null;
        NiagaraVfxLightSpec? lightSpec = null;

        if (PropVal(sl, "Modules") is UScriptArray modArr)
        {
            foreach (var mEntry in modArr.Properties)
            {
                if (mEntry?.GenericValue is not FPackageIndex mIdx || mIdx.IsNull) continue;
                if (!mIdx.TryLoad(out var modObj) || modObj == null) continue;

                var modName = modObj.ExportType.Replace("NiagaraStatelessModule_", "", StringComparison.Ordinal);
                var status = ClassifyModule(modName);
                var inputs = new Dictionary<string, object?>(StringComparer.OrdinalIgnoreCase);

                switch (modName)
                {
                    case "InitializeParticle":
                    {
                        if (TryReadScalarDist(PropVal(modObj, "LifetimeDistribution"), out var lMin, out var lMax) && lMax > 0)
                        {
                            lifeMin = Math.Max(0.02f, lMin);
                            lifeMax = Math.Max(lifeMin.Value, lMax);
                            inputs["lifetimeMin"] = lifeMin;
                            inputs["lifetimeMax"] = lifeMax;
                        }
                        if (TryReadColorDist(PropVal(modObj, "ColorDistribution"), out var colSamples, out var isColCurve))
                        {
                            if (colSamples.Length >= 4)
                            {
                                initColor = [colSamples[0], colSamples[1], colSamples[2], colSamples[3]];
                                inputs["color"] = initColor;
                            }
                            if (isColCurve)
                                curves.Add(new NiagaraVfxCurveData("InitialColor", "color", 4, 0f, 1f, DownsampleSamples(colSamples, 4, 32), "InitialColor"));
                        }
                        if (TryReadVec2Dist(PropVal(modObj, "SpriteSizeDistribution"), out var sMin, out var sMax))
                        {
                            var sx = (sMin[0] + sMax[0]) * 0.5f / 100f;
                            var sy = (sMin[1] + sMax[1]) * 0.5f / 100f;
                            if (sx > 0 || sy > 0)
                            {
                                initSpriteSize = [Math.Max(0.005f, sx), Math.Max(0.005f, sy), 1f];
                                inputs["spriteSizeMeters"] = initSpriteSize;
                            }
                        }
                        if (TryReadVec3Dist(PropVal(modObj, "MeshScaleDistribution"), out var msMin, out var msMax))
                        {
                            var mx = (msMin[0] + msMax[0]) * 0.5f;
                            var my = (msMin[1] + msMax[1]) * 0.5f;
                            var mz = (msMin[2] + msMax[2]) * 0.5f;
                            if (mx != 0 || my != 0 || mz != 0)
                            {
                                initMeshScale = [mx, mz, my]; // UE (X,Y,Z) -> Three (X,Z,Y)
                                inputs["meshScale"] = initMeshScale;
                            }
                        }
                        if (TryReadScalarDist(PropVal(modObj, "RibbonWidthDistribution"), out var rwMin, out var rwMax) && rwMax > 0)
                        {
                            initRibbonWidth = (rwMin + rwMax) * 0.5f / 100f;
                            inputs["ribbonWidthMeters"] = initRibbonWidth;
                        }
                        break;
                    }
                    case "ScaleColor":
                    {
                        if (TryReadColorDist(PropVal(modObj, "ScaleDistribution"), out var samples, out _) && samples.Length >= 4)
                        {
                            var c = new NiagaraVfxCurveData("ScaleColor", "color", 4, 0f, 1f, DownsampleSamples(samples, 4, 32), "ScaleColor");
                            curves.Add(c);
                            inputs["samples"] = c.Samples.Length / 4;
                        }
                        break;
                    }
                    case "DynamicMaterialParameters":
                    {
                        // Parameter0..3 x X/Y/Z/W. Only channels with authored data are emitted; the
                        // material decides what each channel drives (DynamicParameterNames).
                        var written = 0;
                        for (var pi = 0; pi < 4; pi++)
                        {
                            var param = UnwrapStruct(PropVal(modObj, $"Parameter{pi}"));
                            if (param == null) continue;
                            foreach (var ch in new[] { "X", "Y", "Z", "W" })
                            {
                                var dist = PropVal(param, $"{ch}ChannelDistribution");
                                float[]? samples = null;
                                if (TryReadScalarCurve(dist, out var cs)) samples = DownsampleSamples(cs, 1, 32);
                                else if (TryReadScalarDist(dist, out var dMin, out var dMax)) { var mid = (dMin + dMax) * 0.5f; samples = [mid, mid]; }
                                if (samples == null) continue;
                                curves.Add(new NiagaraVfxCurveData($"DynamicParam{pi}.{ch}", "float", 1, 0f, 1f, samples, $"DynamicParam{pi}.{ch}"));
                                written++;
                            }
                        }
                        inputs["channels"] = written;
                        break;
                    }
                    case "ScaleSpriteSize":
                    {
                        if (TryReadVec2Curve(PropVal(modObj, "ScaleDistribution"), out var samples) && samples.Length >= 2)
                        {
                            var c = new NiagaraVfxCurveData("ScaleSpriteSize", "vec2", 2, 0f, 1f, DownsampleSamples(samples, 2, 32), "ScaleSpriteSize");
                            curves.Add(c);
                            inputs["samples"] = c.Samples.Length / 2;
                        }
                        break;
                    }
                    case "ScaleMeshSize":
                    {
                        if (TryReadVec3Curve(PropVal(modObj, "ScaleDistribution"), swapYz: true, out var samples) && samples.Length >= 3)
                        {
                            var c = new NiagaraVfxCurveData("ScaleMeshSize", "vec3", 3, 0f, 1f, DownsampleSamples(samples, 3, 32), "ScaleMeshSize");
                            curves.Add(c);
                            inputs["samples"] = c.Samples.Length / 3;
                        }
                        break;
                    }
                    case "AddVelocity":
                    {
                        var vTypeRaw = PropVal(modObj, "VelocityType")?.ToString() ?? "Linear";
                        var vMode = vTypeRaw.Contains("Cone", StringComparison.OrdinalIgnoreCase) ? "InCone"
                            : vTypeRaw.Contains("Point", StringComparison.OrdinalIgnoreCase) ? "FromPoint"
                            : "Linear";
                        float[]? lMinM = null, lMaxM = null;
                        float? cMin = null, cMax = null, cAng = null, pMin = null, pMax = null;
                        float[]? pOriginM = null;
                        if (vMode == "Linear" && TryReadVec3Dist(PropVal(modObj, "LinearVelocityDistribution"), out var vMin, out var vMax))
                        {
                            lMinM = UeCmVecToThreeMeters(vMin);
                            lMaxM = UeCmVecToThreeMeters(vMax);
                            linearVel = [(lMinM[0] + lMaxM[0]) * 0.5f, (lMinM[1] + lMaxM[1]) * 0.5f, (lMinM[2] + lMaxM[2]) * 0.5f];
                        }
                        else if (vMode == "InCone")
                        {
                            if (TryReadScalarDist(PropVal(modObj, "ConeVelocityDistribution"), out var cvMin, out var cvMax))
                            {
                                cMin = cvMin / 100f;
                                cMax = cvMax / 100f;
                                var spd = (cMin.Value + cMax.Value) * 0.5f;
                                linearVel = [0f, spd, 0f];
                            }
                            cAng = NumProp(modObj, "ConeAngle");
                        }
                        else if (vMode == "FromPoint")
                        {
                            if (TryReadScalarDist(PropVal(modObj, "PointVelocityDistribution"), out var pvMin, out var pvMax))
                            {
                                pMin = pvMin / 100f;
                                pMax = pvMax / 100f;
                            }
                            if (TryReadVector(PropVal(modObj, "PointOrigin"), out var po))
                                pOriginM = UeCmVecToThreeMeters(po);
                        }
                        velSpec = new NiagaraVfxVelocitySpec(vMode, lMinM, lMaxM, cMin, cMax, cAng, pMin, pMax, pOriginM);
                        inputs["mode"] = vMode;
                        break;
                    }
                    case "ShapeLocation":
                    {
                        var spRaw = PropVal(modObj, "ShapePrimitive")?.ToString() ?? "Sphere";
                        var shape = spRaw.Contains("Box", StringComparison.OrdinalIgnoreCase) ? "Box"
                            : spRaw.Contains("Cylinder", StringComparison.OrdinalIgnoreCase) ? "Cylinder"
                            : spRaw.Contains("Ring", StringComparison.OrdinalIgnoreCase) ? "Ring"
                            : spRaw.Contains("Torus", StringComparison.OrdinalIgnoreCase) ? "Torus"
                            : spRaw.Contains("Plane", StringComparison.OrdinalIgnoreCase) ? "Plane"
                            : "Sphere";
                        float[]? boxM = null, planeM = null, offsetM = null, rotDeg = null, scaleV = null;
                        float? sphR = null, cylR = null, cylH = null, ringR = null, discCov = null, torLR = null, torHR = null;
                        if (TryReadVec3Dist(PropVal(modObj, "BoxSize"), out var bxMin, out var bxMax))
                            boxM = UeCmVecToThreeMeters([(bxMin[0] + bxMax[0]) * 0.5f, (bxMin[1] + bxMax[1]) * 0.5f, (bxMin[2] + bxMax[2]) * 0.5f]);
                        if (TryReadVec2Dist(PropVal(modObj, "PlaneSize"), out var plMin, out var plMax))
                            planeM = [(plMin[0] + plMax[0]) * 0.5f / 100f, (plMin[1] + plMax[1]) * 0.5f / 100f];
                        if (TryReadScalarDist(PropVal(modObj, "SphereRadius"), out var sr0, out var sr1) && sr1 > 0)
                            sphR = (sr0 + sr1) * 0.5f / 100f;
                        if (TryReadScalarDist(PropVal(modObj, "CylinderRadius"), out var cr0, out var cr1) && cr1 > 0)
                            cylR = (cr0 + cr1) * 0.5f / 100f;
                        if (TryReadScalarDist(PropVal(modObj, "CylinderHeight"), out var ch0, out var ch1))
                            cylH = (ch0 + ch1) * 0.5f / 100f;
                        if (TryReadScalarDist(PropVal(modObj, "RingRadius"), out var rr0, out var rr1) && rr1 > 0)
                            ringR = (rr0 + rr1) * 0.5f / 100f;
                        if (TryReadScalarDist(PropVal(modObj, "DiscCoverage"), out var dc0, out var dc1))
                            discCov = (dc0 + dc1) * 0.5f;
                        if (TryReadScalarDist(PropVal(modObj, "TorusLargeRadius"), out var tl0, out var tl1) && tl1 > 0)
                            torLR = (tl0 + tl1) * 0.5f / 100f;
                        if (TryReadScalarDist(PropVal(modObj, "TorusHandleRadius"), out var th0, out var th1) && th1 > 0)
                            torHR = (th0 + th1) * 0.5f / 100f;
                        if (TryReadVec3Dist(PropVal(modObj, "ShapeLocationOffset"), out var of0, out var of1))
                            offsetM = UeCmVecToThreeMeters([(of0[0] + of1[0]) * 0.5f, (of0[1] + of1[1]) * 0.5f, (of0[2] + of1[2]) * 0.5f]);
                        if (TryReadVec3Dist(PropVal(modObj, "ShapeRotation"), out var rt0, out var rt1))
                            rotDeg = [(rt0[0] + rt1[0]) * 0.5f, (rt0[2] + rt1[2]) * 0.5f, (rt0[1] + rt1[1]) * 0.5f];
                        if (TryReadVec3Dist(PropVal(modObj, "ShapeScale"), out var sc0, out var sc1))
                            scaleV = [(sc0[0] + sc1[0]) * 0.5f, (sc0[2] + sc1[2]) * 0.5f, (sc0[1] + sc1[1]) * 0.5f];

                        shapeLoc = new NiagaraVfxShapeLocation(shape, boxM, sphR, cylR, cylH, ringR, discCov, torLR, torHR, planeM, offsetM, rotDeg, scaleV, BoolProp(modObj, "bCylinderSurfaceOnly", false));
                        inputs["shape"] = shape;
                        break;
                    }
                    case "GravityForce":
                    {
                        if (TryReadVec3Dist(PropVal(modObj, "GravityDistribution"), out var gMin, out var gMax))
                        {
                            gravity = UeCmVecToThreeMeters([(gMin[0] + gMax[0]) * 0.5f, (gMin[1] + gMax[1]) * 0.5f, (gMin[2] + gMax[2]) * 0.5f]);
                            inputs["gravityMetersPerSec2"] = gravity;
                        }
                        break;
                    }
                    case "AccelerationForce":
                    {
                        if (TryReadVec3Dist(PropVal(modObj, "AccelerationDistribution"), out var aMin, out var aMax))
                        {
                            acceleration = UeCmVecToThreeMeters([(aMin[0] + aMax[0]) * 0.5f, (aMin[1] + aMax[1]) * 0.5f, (aMin[2] + aMax[2]) * 0.5f]);
                            inputs["accelerationMetersPerSec2"] = acceleration;
                        }
                        break;
                    }
                    case "Drag":
                    {
                        if (TryReadScalarDist(PropVal(modObj, "DragDistribution"), out var dMin, out var dMax))
                        {
                            drag = (dMin + dMax) * 0.5f;
                            inputs["drag"] = drag;
                        }
                        break;
                    }
                    case "SubUVAnimation":
                    {
                        var numFrames = PropVal(modObj, "NumFrames") is int nf ? nf : (int?)null;
                        var mode = CleanEnum(PropVal(modObj, "AnimationMode")?.ToString()) ?? "Linear";
                        NiagaraVfxCurveData? frameCurve = null;
                        if (TryReadScalarCurve(PropVal(modObj, "FrameIndex"), out var fSamples) && fSamples.Length >= 2)
                        {
                            frameCurve = new NiagaraVfxCurveData("SubUVFrameIndex", "float", 1, 0f, 1f, DownsampleSamples(fSamples, 1, 32), "SubUVAnimation");
                            curves.Add(frameCurve);
                        }
                        subUvSpec = new NiagaraVfxSubUvSpec(mode, numFrames, null, null, frameCurve, true);
                        inputs["mode"] = mode;
                        inputs["numFrames"] = numFrames;
                        break;
                    }
                    case "SpriteRotationRate":
                    {
                        if (TryReadScalarDist(PropVal(modObj, "RotationRateDistribution"), out var rMin, out var rMax))
                        {
                            spriteRotRate = (rMin + rMax) * 0.5f;
                            inputs["rotationRateDegPerSec"] = spriteRotRate;
                        }
                        break;
                    }
                    case "MeshRotationRate":
                    {
                        if (TryReadVec3Dist(PropVal(modObj, "RotationRateDistribution"), out var rMin, out var rMax))
                        {
                            meshRotRate = [(rMin[0] + rMax[0]) * 0.5f, (rMin[2] + rMax[2]) * 0.5f, (rMin[1] + rMax[1]) * 0.5f];
                            inputs["rotationRateDegPerSec"] = meshRotRate;
                        }
                        break;
                    }
                    case "InitialMeshOrientation":
                    {
                        if (TryReadVec3Dist(PropVal(modObj, "Rotation"), out var rMin, out var rMax))
                        {
                            meshInitRot = [(rMin[0] + rMax[0]) * 0.5f, (rMin[2] + rMax[2]) * 0.5f, (rMin[1] + rMax[1]) * 0.5f];
                            inputs["rotationDeg"] = meshInitRot;
                        }
                        break;
                    }
                    case "SpriteFacingAndAlignment":
                    {
                        if (TryReadVec3Dist(PropVal(modObj, "SpriteFacing"), out var fMin, out var fMax))
                            customFacing = [(fMin[0] + fMax[0]) * 0.5f, (fMin[2] + fMax[2]) * 0.5f, (fMin[1] + fMax[1]) * 0.5f];
                        if (TryReadVec3Dist(PropVal(modObj, "SpriteAlignment"), out var aMin, out var aMax))
                            customAlign = [(aMin[0] + aMax[0]) * 0.5f, (aMin[2] + aMax[2]) * 0.5f, (aMin[1] + aMax[1]) * 0.5f];
                        break;
                    }
                    case "CameraOffset":
                    {
                        if (TryReadScalarDist(PropVal(modObj, "CameraOffsetDistribution"), out var cMin, out var cMax))
                        {
                            cameraOffset = (cMin + cMax) * 0.5f / 100f;
                            inputs["cameraOffsetMeters"] = cameraOffset;
                        }
                        break;
                    }
                    case "LightAttributes":
                    {
                        float? radM = null;
                        NiagaraVfxCurveData? radCurve = null;
                        if (TryReadScalarCurve(PropVal(modObj, "Radius"), out var rSamples) && rSamples.Length >= 2)
                        {
                            var meters = rSamples.Select(v => v / 100f).ToArray();
                            radCurve = new NiagaraVfxCurveData("LightRadius", "float", 1, 0f, 1f, DownsampleSamples(meters, 1, 32), "LightRadius");
                            curves.Add(radCurve);
                            radM = meters[0];
                        }
                        else if (TryReadScalarDist(PropVal(modObj, "Radius"), out var lr0, out var lr1) && lr1 > 0)
                        {
                            radM = (lr0 + lr1) * 0.5f / 100f;
                        }
                        float? falloff = TryReadScalarDist(PropVal(modObj, "FalloffExponent"), out var fe0, out var fe1) && fe1 > 0 ? (fe0 + fe1) * 0.5f : null;
                        lightSpec = new NiagaraVfxLightSpec(radM, radCurve, falloff);
                        break;
                    }
                    case "ScaleSpriteSizeBySpeed":
                    {
                        if (TryReadVec2Dist(PropVal(modObj, "MinScaleFactor"), out var minS, out _))
                            inputs["minScaleFactor"] = minS;
                        if (TryReadVec2Dist(PropVal(modObj, "MaxScaleFactor"), out var maxS, out _))
                            inputs["maxScaleFactor"] = maxS;
                        break;
                    }
                }

                if (status == "supported") supported.Add(modName);
                else if (status == "approximated") approx.Add(modName);
                else unsup.Add(modName);

                modules.Add(new NiagaraVfxModuleData(modName, "stateless", status, "statelessModule", inputs.Count > 0 ? inputs : null));
            }
        }

        var simStatus = unsup.Count == 0 && (lifeMax != null || spawnInfos.Count > 0) ? "moduleResolved" : "partial";
        var features = new NiagaraVfxFeatureSummary(
            supported.OrderBy(x => x).ToArray(),
            approx.OrderBy(x => x).ToArray(),
            unsup.OrderBy(x => x).ToArray(),
            unavail.OrderBy(x => x).ToArray());

        foreach (var r in rendererProps)
        {
            var rWarnings = new List<string>();
            var kind = RendererKindOf(r.ExportType);
            var (matObj, matFile, matInfo, meshObj, meshFile, meshSettings) = ResolveRendererAssets(r, kind, missingDeps, rWarnings);
            meshSettings = MergeMeshSettings(meshSettings, initMeshScale, meshInitRot, meshRotRate);

            var sub = ExtractSubImageSize(r, matInfo);
            var alignment = CleanEnum(PropVal(r, "Alignment")?.ToString()) ?? "Unaligned";
            var facing = CleanEnum(PropVal(r, "FacingMode")?.ToString()) ?? "FaceCamera";
            var subBlend = BoolProp(r, "bSubImageBlend", false);
            var bindings = ExtractActiveBindings(r);

            float[]? initSize = kind switch
            {
                "mesh" => initMeshScale ?? meshSettings?.MeshScale,
                "ribbon" => initRibbonWidth.HasValue ? [initRibbonWidth.Value, initRibbonWidth.Value, 1f] : null,
                _ => initSpriteSize,
            };

            NiagaraVfxRibbonSpec? ribbonSpec = null;
            if (kind == "ribbon")
                ribbonSpec = ExtractRibbonSpec(r, initRibbonWidth);

            var finalSubUv = subUvSpec != null
                ? subUvSpec with { SubImageBlend = subBlend }
                : (sub[0] > 1 || sub[1] > 1 ? new NiagaraVfxSubUvSpec("Linear", (int)(sub[0] * sub[1]), null, null, null, subBlend) : null);

            outRenderers.Add(new NiagaraVfxRendererData(
                kind,
                r.ExportType,
                r.Name,
                em.HandleName,
                matObj,
                matFile,
                matInfo,
                meshObj,
                meshFile,
                sub,
                alignment,
                facing,
                hasRate ? totalSpawnRate : (hasBurst ? 0f : null),
                hasBurst ? totalBurst : (hasRate ? 0 : null),
                lifeMin,
                lifeMax,
                initSize,
                linearVel,
                initColor,
                isLooping,
                simStatus,
                rWarnings,
                EmitterMode: "Stateless",
                SimTarget: "Stateless",
                LocalSpace: true,
                Deterministic: true,
                RandomSeed: 0,
                LoopBehavior: loopBehavior,
                LoopDuration: loopDuration,
                LoopDelay: loopDelay,
                LoopCount: loopCount,
                SpawnInfos: spawnInfos.Count > 0 ? spawnInfos : null,
                Gravity: gravity,
                Acceleration: acceleration,
                Drag: drag,
                SpriteRotationRateDegPerSec: spriteRotRate,
                CameraOffsetMeters: cameraOffset,
                CustomFacingVector: customFacing,
                CustomAlignmentVector: customAlign,
                ShapeLocation: shapeLoc,
                VelocitySpec: velSpec,
                SubUv: finalSubUv,
                Ribbon: ribbonSpec,
                MeshSettings: meshSettings,
                LightSettings: lightSpec,
                Modules: modules,
                Curves: curves.Count > 0 ? curves : null,
                ActiveBindings: bindings,
                Features: features));
        }
    }

    // ------------------------------------------------------------------------
    // Classic Stateful Emitter Extraction (CPUSim / GPUComputeSim)
    // ------------------------------------------------------------------------
    private void ExtractStandardEmitter(
        ResolvedEmitter em,
        UObject? systemUpdateScript,
        HashSet<string> compiledVars,
        string? sysLoopBehavior,
        float? sysLoopDuration,
        List<string> missingDeps,
        List<NiagaraVfxRendererData> outRenderers)
    {
        var emitter = em.StandardEmitter!;
        var versionData = SelectVersionData(emitter, em.TargetVersion);
        object src = (object?)versionData ?? emitter;

        var simTarget = CleanEnum(PropVal(src, "SimTarget")?.ToString()) ?? "CPUSim";
        var isGpu = simTarget.Contains("GPU", StringComparison.OrdinalIgnoreCase);
        var localSpace = BoolProp(src, "bLocalSpace", false);
        var deterministic = BoolProp(src, "bDeterminism", false);
        var seed = PropVal(src, "RandomSeed") is int rs ? rs : 0;

        float[]? fixedBoundsMin = null, fixedBoundsMax = null;
        if (UnwrapStruct(PropVal(src, "FixedBounds")) is { } fb)
        {
            if (TryReadVector(PropVal(fb, "Min"), out var bMin)) fixedBoundsMin = UeCmVecToThreeMeters(bMin);
            if (TryReadVector(PropVal(fb, "Max"), out var bMax)) fixedBoundsMax = UeCmVecToThreeMeters(bMax);
        }

        var rendererProps = CollectRendererProperties(emitter, PropVal(src, "RendererProperties") as UScriptArray, em.ScopeExports);
        if (rendererProps.Count == 0) return;

        // Collect scripts for this emitter
        var spawnScript = ResolveScriptProp(src, "SpawnScriptProps") ?? ResolveScriptProp(emitter, "SpawnScriptProps");
        var updateScript = ResolveScriptProp(src, "UpdateScriptProps") ?? ResolveScriptProp(emitter, "UpdateScriptProps");
        var gpuScript = ResolveScriptProp(src, "GPUComputeScript");

        // Extract modules from StatScopes
        var modules = new List<NiagaraVfxModuleData>();
        var seenMods = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var supported = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var approx = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var unsup = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        void IngestScopes(UObject? script, string stage, string? emitterPrefixFilter)
        {
            if (script == null) return;
            var vm = UnwrapStruct(PropVal(script, "CachedScriptVM"));
            if (vm == null || PropVal(vm, "StatScopes") is not UScriptArray arr) return;
            foreach (var item in arr.Properties)
            {
                var st = UnwrapStruct(item?.GenericValue);
                var fn = st != null ? StrProp(st, "FriendlyName") : null;
                if (string.IsNullOrWhiteSpace(fn)) continue;
                if (fn is "Main" or "MapMain" or "MapSpawnMain" or "MapUpdateMain" or "SpawnScript" or "UpdateScript" or "SystemUpdateScript" or "SystemSpawnScript" or "GPUComputeScript" or "SystemState")
                    continue;
                if (emitterPrefixFilter != null)
                {
                    if (!fn.EndsWith("_" + emitterPrefixFilter, StringComparison.OrdinalIgnoreCase) &&
                        !fn.Equals(emitterPrefixFilter, StringComparison.OrdinalIgnoreCase))
                        continue;
                }

                var clean = CleanStatScopeModuleName(fn, emitterPrefixFilter);
                if (string.IsNullOrWhiteSpace(clean) || !seenMods.Add($"{stage}:{clean}")) continue;
                var status = ClassifyModule(clean);
                if (status == "supported") supported.Add(clean);
                else if (status == "approximated") approx.Add(clean);
                else unsup.Add(clean);
                modules.Add(new NiagaraVfxModuleData(clean, stage, status, "vmStatScope"));
            }
        }

        IngestScopes(systemUpdateScript, "system", em.HandleName);
        IngestScopes(spawnScript, "spawn", null);
        IngestScopes(updateScript, "update", null);
        if (isGpu) IngestScopes(gpuScript, "update", null);

        // Extract ShaderLUT curves from ResolvedDataInterfaces on Spawn/Update/GPU scripts
        var curves = new List<NiagaraVfxCurveData>();
        var diTypes = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var seenCurvePaths = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var sc in new[] { spawnScript, updateScript, gpuScript })
        {
            if (sc == null) continue;
            ExtractCurvesFromScript(sc, curves, diTypes, seenCurvePaths);
        }

        // Detect spawn mode & loop behavior honestly from compiled metadata
        var hasBurstVar = compiledVars.Contains($"{em.HandleName}.SpawnBurst_Instantaneous.SpawnBurst") ||
                          modules.Any(m => m.Name.Contains("SpawnBurst", StringComparison.OrdinalIgnoreCase));
        var hasRateVar = compiledVars.Contains($"{em.HandleName}.SpawnRate.SpawnOutputInfo") ||
                         modules.Any(m => m.Name.Equals("SpawnRate", StringComparison.OrdinalIgnoreCase));

        string? loopBehavior = sysLoopBehavior;
        float? loopDuration = sysLoopDuration;
        bool? isLooping = sysLoopBehavior switch
        {
            "Once" when hasBurstVar && !hasRateVar => false,
            "Infinite" => true,
            _ => null,
        };

        // Initial color from ColorCurve LUT if present (never fabricated!)
        float[]? curveInitColor = null;
        // Only seed from an unbound curve: a ScaleColor-bound curve is multiplied again per particle
        // on the client, so seeding Color from it would square the start color.
        var colorCurve = curves.FirstOrDefault(c => c.Kind == "color" && c.Samples.Length >= 4 && c.BindingHint == null);
        if (colorCurve != null)
            curveInitColor = [colorCurve.Samples[0], colorCurve.Samples[1], colorCurve.Samples[2], colorCurve.Samples[3]];

        // Unbaked RapidIterationParameters fallback (just in case any asset isn't baked)
        float? ripSpawn = null, ripLife = null;
        float[]? ripColor = null;
        foreach (var sc in new[] { spawnScript, updateScript })
        {
            if (sc == null) continue;
            ReadRapidIterationIfAny(sc, ref ripSpawn, ref ripLife, ref ripColor);
        }

        var unavail = new List<string>();
        if (ripSpawn == null) unavail.Add(hasBurstVar && !hasRateVar ? "BurstCount (baked in VM)" : "SpawnRate (baked in VM)");
        if (ripLife == null) unavail.Add("LifetimeMin/Max (baked in VM)");
        unavail.Add("InitialSize (baked in VM)");
        unavail.Add("Velocity (baked in VM)");
        if (curveInitColor == null && ripColor == null) unavail.Add("Color (baked in VM)");
        if (isGpu) unavail.Add("GPUComputeScript HLSL");

        var simStatus = !isGpu && (curves.Count > 0 || modules.Count > 0) ? "partial" : "approximated";
        var features = new NiagaraVfxFeatureSummary(
            supported.OrderBy(x => x).ToArray(),
            approx.OrderBy(x => x).ToArray(),
            unsup.OrderBy(x => x).ToArray(),
            unavail);

        foreach (var r in rendererProps)
        {
            var rWarnings = new List<string>();
            if (isGpu)
                rWarnings.Add("GPUComputeSim emitter: HLSL simulation shader is not executed; using extracted materials, SubUV, and ShaderLUT curves.");
            else
                rWarnings.Add("CPU VM numeric inputs are baked in cooked bytecode; using extracted materials, SubUV, StatScope modules, and ShaderLUT curves.");

            var kind = RendererKindOf(r.ExportType);
            var (matObj, matFile, matInfo, meshObj, meshFile, meshSettings) = ResolveRendererAssets(r, kind, missingDeps, rWarnings);
            var sub = ExtractSubImageSize(r, matInfo);
            var alignment = CleanEnum(PropVal(r, "Alignment")?.ToString()) ?? "Unaligned";
            var facing = CleanEnum(PropVal(r, "FacingMode")?.ToString()) ?? "FaceCamera";
            var subBlend = BoolProp(r, "bSubImageBlend", false);
            var bindings = ExtractActiveBindings(r);

            NiagaraVfxRibbonSpec? ribbonSpec = kind == "ribbon" ? ExtractRibbonSpec(r, null) : null;
            NiagaraVfxSubUvSpec? subUv = (sub[0] > 1 || sub[1] > 1 || modules.Any(m => m.Name.Contains("SubUV", StringComparison.OrdinalIgnoreCase)))
                ? new NiagaraVfxSubUvSpec("Linear", (int)(sub[0] * sub[1]), null, null, null, subBlend)
                : null;

            var spawnInfos = new List<NiagaraVfxSpawnInfo>();
            if (hasBurstVar) spawnInfos.Add(new NiagaraVfxSpawnInfo("Burst", 0f, null, null, null, null, 1f));
            if (hasRateVar) spawnInfos.Add(new NiagaraVfxSpawnInfo("Rate", 0f, null, null, ripSpawn, ripSpawn, 1f));

            outRenderers.Add(new NiagaraVfxRendererData(
                kind,
                r.ExportType,
                r.Name,
                em.HandleName,
                matObj,
                matFile,
                matInfo,
                meshObj,
                meshFile,
                sub,
                alignment,
                facing,
                ripSpawn,
                null,
                ripLife,
                ripLife,
                null,
                null,
                curveInitColor ?? ripColor,
                isLooping,
                simStatus,
                rWarnings,
                EmitterMode: "Standard",
                SimTarget: simTarget,
                LocalSpace: localSpace,
                Deterministic: deterministic,
                RandomSeed: seed,
                LoopBehavior: loopBehavior,
                LoopDuration: loopDuration,
                SpawnInfos: spawnInfos.Count > 0 ? spawnInfos : null,
                FixedBoundsMin: fixedBoundsMin,
                FixedBoundsMax: fixedBoundsMax,
                SubUv: subUv,
                Ribbon: ribbonSpec,
                MeshSettings: meshSettings,
                Modules: modules.Count > 0 ? modules : null,
                Curves: curves.Count > 0 ? curves : null,
                ActiveBindings: bindings,
                DataInterfaceTypes: diTypes.Count > 0 ? diTypes.OrderBy(x => x).ToArray() : null,
                Features: features));
        }
    }

    // ------------------------------------------------------------------------
    // Asset, Material, Mesh, Curve, and Property Helpers
    // ------------------------------------------------------------------------
    private (string? MatObj, string? MatFile, MaterialInfo? MatInfo, string? MeshObj, string? MeshFile, NiagaraVfxMeshSpec? MeshSettings)
        ResolveRendererAssets(UObject r, string kind, List<string> missingDeps, List<string> warnings)
    {
        FPackageIndex? matIdx = null;
        string? meshObj = null;
        string? meshFile = null;
        NiagaraVfxMeshSpec? meshSettings = null;
        UStaticMesh? loadedStaticMesh = null;

        // Mesh extraction (including Scale, Rotation, PivotOffset)
        if (PropVal(r, "Meshes") is UScriptArray meshArr)
        {
            foreach (var entry in meshArr.Properties)
            {
                var st = UnwrapStruct(entry?.GenericValue);
                if (st != null && PropVal(st, "Mesh") is FPackageIndex mIdx && !mIdx.IsNull)
                {
                    meshObj = Packages.ObjectPath(mIdx);
                    meshFile = packages.FilePath(mIdx);
                    if (meshObj != null && meshFile == null) missingDeps.Add(meshObj);

                    float[]? mScale = TryReadVector(PropVal(st, "Scale"), out var sv) ? [sv.X, sv.Z, sv.Y] : null;
                    float[]? mRot = TryReadRotator(PropVal(st, "Rotation"), out var rv) ? [rv[0], rv[2], rv[1]] : null;
                    float[]? mPivot = TryReadVector(PropVal(st, "PivotOffset"), out var pv) ? UeCmVecToThreeMeters(pv) : null;
                    var mFacing = CleanEnum(PropVal(r, "FacingMode")?.ToString());
                    meshSettings = new NiagaraVfxMeshSpec(mScale, mRot, mPivot, null, mFacing);

                    try { if (mIdx.TryLoad(out var mo) && mo is UStaticMesh sm) loadedStaticMesh = sm; }
                    catch { }
                    break;
                }
            }
        }
        if (meshObj == null && PropVal(r, "ParticleMesh", "Mesh") is FPackageIndex singleMesh && !singleMesh.IsNull)
        {
            meshObj = Packages.ObjectPath(singleMesh);
            meshFile = packages.FilePath(singleMesh);
            if (meshObj != null && meshFile == null) missingDeps.Add(meshObj);
            try { if (singleMesh.TryLoad(out var mo) && mo is UStaticMesh sm) loadedStaticMesh = sm; }
            catch { }
        }

        // Material resolution:
        // 1) For Mesh renderers, check OverrideMaterials[0].ExplicitMat (used by 99% of Silver Palace mesh VFX!)
        if (kind == "mesh" && PropVal(r, "OverrideMaterials") is UScriptArray ovArr && ovArr.Properties.Count > 0)
        {
            var ovEnabled = BoolProp(r, "bOverrideMaterials", true);
            if (ovEnabled)
            {
                foreach (var ovEntry in ovArr.Properties)
                {
                    var st = UnwrapStruct(ovEntry?.GenericValue);
                    if (st != null && PropVal(st, "ExplicitMat") is FPackageIndex exIdx && !exIdx.IsNull)
                    {
                        matIdx = exIdx;
                        break;
                    }
                }
            }
        }

        // 2) Direct Material / ParticleMeshMaterial
        if (matIdx == null || matIdx.IsNull)
            matIdx = PropVal(r, "Material", "ParticleMeshMaterial") as FPackageIndex;

        var matObj = Packages.ObjectPath(matIdx);
        var matFile = packages.FilePath(matIdx);
        MaterialInfo? matInfo = null;
        if (matIdx != null && !matIdx.IsNull)
        {
            try
            {
                if (matIdx.TryLoad(out var loaded) && loaded is UMaterialInterface mi)
                {
                    matInfo = materials.Read(mi);
                    if (matInfo.Warnings != null) warnings.AddRange(matInfo.Warnings);
                }
                else if (matObj != null)
                {
                    missingDeps.Add(matObj);
                    warnings.Add($"Material asset unresolved: {matObj}");
                }
            }
            catch (Exception ex)
            {
                warnings.Add($"Material read failed: {ex.Message}");
            }
        }

        // 3) Fallback to StaticMesh's first material slot if mesh renderer has no override material
        if (matInfo == null && loadedStaticMesh != null && loadedStaticMesh.StaticMaterials is { Length: > 0 })
        {
            var slotMat = loadedStaticMesh.StaticMaterials[0].MaterialInterface;
            if (slotMat != null && !slotMat.IsNull)
            {
                matObj ??= Packages.ObjectPath(slotMat);
                matFile ??= packages.FilePath(slotMat);
                try
                {
                    if (slotMat.TryLoad(out var smLoaded) && smLoaded is UMaterialInterface smi)
                        matInfo = materials.Read(smi);
                }
                catch { }
            }
        }

        return (matObj, matFile, matInfo, meshObj, meshFile, meshSettings);
    }

    private static float[] ExtractSubImageSize(UObject r, MaterialInfo? matInfo)
    {
        float cols = 1f, rows = 1f;
        if (TryReadVector2D(PropVal(r, "SubImageSize"), out var sx, out var sy) && (sx > 1f || sy > 1f))
        {
            cols = Math.Max(1f, sx);
            rows = Math.Max(1f, sy);
        }
        else if (matInfo?.Flipbook is { Length: >= 2 } fb)
        {
            rows = Math.Max(1f, fb[0]);
            cols = Math.Max(1f, fb[1]);
        }
        return [cols, rows];
    }

    private static NiagaraVfxRibbonSpec ExtractRibbonSpec(UObject r, float? widthMeters)
    {
        string? uvMode = null;
        float? tilingMeters = null;
        if (UnwrapStruct(PropVal(r, "UV0Settings")) is { } uvSt)
        {
            uvMode = CleanEnum(PropVal(uvSt, "DistributionMode")?.ToString());
            var tl = NumProp(uvSt, "TilingLength");
            if (tl.HasValue && tl.Value > 0) tilingMeters = tl.Value / 100f;
        }
        var segs = PropVal(r, "WidthSegmentationCount") is int ws ? ws : (int?)null;
        return new NiagaraVfxRibbonSpec(uvMode, tilingMeters, segs, widthMeters);
    }

    private static NiagaraVfxMeshSpec? MergeMeshSettings(
        NiagaraVfxMeshSpec? baseSpec,
        float[]? initScale,
        float[]? initRotDeg,
        float[]? rotRateDegPerSec)
    {
        if (baseSpec == null && initScale == null && initRotDeg == null && rotRateDegPerSec == null)
            return null;
        return new NiagaraVfxMeshSpec(
            initScale ?? baseSpec?.MeshScale,
            initRotDeg ?? baseSpec?.MeshRotationEulerDeg,
            baseSpec?.PivotOffsetMeters,
            rotRateDegPerSec ?? baseSpec?.RotationRateDegPerSec,
            baseSpec?.MeshFacingMode);
    }

    private static IReadOnlyList<string>? ExtractActiveBindings(UObject r)
    {
        var list = new List<string>();
        foreach (var p in r.Properties)
        {
            if (!p.Name.Text.EndsWith("Binding", StringComparison.Ordinal)) continue;
            var st = UnwrapStruct(p.Tag?.GenericValue);
            if (st == null) continue;
            if (BoolProp(st, "bBindingExistsOnSource", false))
            {
                list.Add(p.Name.Text[..^"Binding".Length]);
            }
            else if (UnwrapStruct(PropVal(st, "ResolvedParameter")) is { } rp &&
                     StrProp(rp, "Name") is { } rn &&
                     !rn.Equals("None", StringComparison.OrdinalIgnoreCase))
            {
                list.Add(p.Name.Text[..^"Binding".Length]);
            }
        }
        return list.Count > 0 ? list : null;
    }

    private static void ExtractCurvesFromScript(
        UObject script,
        List<NiagaraVfxCurveData> curves,
        HashSet<string> diTypes,
        HashSet<string> seenPaths)
    {
        if (PropVal(script, "ResolvedDataInterfaces") is not UScriptArray rdi) return;
        foreach (var item in rdi.Properties)
        {
            var st = UnwrapStruct(item?.GenericValue);
            if (st == null) continue;
            var name = StrProp(st, "Name") ?? StrProp(st, "CompileName") ?? "Curve";
            if (PropVal(st, "ResolvedDataInterface") is not FPackageIndex diIdx || diIdx.IsNull) continue;
            if (!diIdx.TryLoad(out var diObj) || diObj == null) continue;

            diTypes.Add(diObj.ExportType);
            if (!diObj.ExportType.EndsWith("Curve", StringComparison.OrdinalIgnoreCase)) continue;
            var key = diObj.GetFullName();
            if (!seenPaths.Add(key)) continue;

            if (PropVal(diObj, "ShaderLUT") is not UScriptArray lutArr || lutArr.Properties.Count == 0) continue;
            var raw = new float[lutArr.Properties.Count];
            for (var i = 0; i < raw.Length; i++)
                raw[i] = ToFloat(lutArr.Properties[i]?.GenericValue) ?? 0f;

            var (kind, channels) = diObj.ExportType switch
            {
                "NiagaraDataInterfaceColorCurve" => ("color", 4),
                "NiagaraDataInterfaceVectorCurve" => ("vec3", 3),
                "NiagaraDataInterfaceVector2DCurve" => ("vec2", 2),
                _ => ("float", 1),
            };
            if (raw.Length < channels) continue;

            var minT = NumProp(diObj, "LUTMinTime") ?? 0f;
            var invRange = NumProp(diObj, "LUTInvTimeRange");
            var maxT = NumProp(diObj, "LUTMaxTime") ?? (invRange is > 1e-5f ? minT + 1f / invRange.Value : 1f);

            // Convert VectorCurve from UE Z-up -> Three Y-up (no unit assumption on generic vector curves, just axis swap)
            if (channels == 3)
            {
                for (var i = 0; i + 2 < raw.Length; i += 3)
                    (raw[i + 1], raw[i + 2]) = (raw[i + 2], raw[i + 1]);
            }

            var down = DownsampleSamples(raw, channels, 32);
            var hint = InferCurveBindingHint(name);
            curves.Add(new NiagaraVfxCurveData(name, kind, channels, minT, maxT, down, hint));
        }
    }

    private static string? InferCurveBindingHint(string name)
    {
        if (name.Contains("ScaleColor", StringComparison.OrdinalIgnoreCase) || name.Contains("ColorFromCurve", StringComparison.OrdinalIgnoreCase))
            return "ScaleColor";
        if (name.Contains("Scale Alpha", StringComparison.OrdinalIgnoreCase) || name.Contains("ScaleAlpha", StringComparison.OrdinalIgnoreCase))
            return "ScaleAlpha";
        if (name.Contains("ScaleSpriteSizeBySpeed", StringComparison.OrdinalIgnoreCase))
            return "ScaleSpriteSizeBySpeed";
        if (name.Contains("ScaleSpriteSize", StringComparison.OrdinalIgnoreCase) || name.Contains("SpriteSize", StringComparison.OrdinalIgnoreCase))
            return "ScaleSpriteSize";
        if (name.Contains("ScaleMeshSize", StringComparison.OrdinalIgnoreCase) || name.Contains("MeshSize", StringComparison.OrdinalIgnoreCase))
            return "ScaleMeshSize";
        if (name.Contains("SubUV", StringComparison.OrdinalIgnoreCase))
            return "SubUVAnimation";
        return null;
    }

    private static void ReadRapidIterationIfAny(UObject script, ref float? spawn, ref float? life, ref float[]? color)
    {
        var rip = UnwrapStruct(PropVal(script, "RapidIterationParameters"));
        if (rip == null) return;
        if (PropVal(rip, "SortedParameterOffsets") is not UScriptArray offsets || offsets.Properties.Count == 0) return;
        if (PropVal(rip, "ParameterData") is not UScriptArray dataArr || dataArr.Properties.Count == 0) return;

        var bytes = new byte[dataArr.Properties.Count];
        for (var i = 0; i < bytes.Length; i++)
            bytes[i] = Convert.ToByte(dataArr.Properties[i]?.GenericValue ?? 0, CultureInfo.InvariantCulture);

        foreach (var item in offsets.Properties)
        {
            var st = UnwrapStruct(item?.GenericValue);
            var name = st != null ? StrProp(st, "Name") : null;
            var off = st != null && PropVal(st, "Offset") is int o ? o : -1;
            if (name == null || off < 0 || off + 4 > bytes.Length) continue;
            if (name.Contains("SpawnRate.SpawnRate", StringComparison.OrdinalIgnoreCase))
                spawn ??= BitConverter.ToSingle(bytes, off);
            else if (name.Contains("InitializeParticle.Lifetime", StringComparison.OrdinalIgnoreCase))
                life ??= BitConverter.ToSingle(bytes, off);
            else if (name.Contains("InitializeParticle.Color", StringComparison.OrdinalIgnoreCase) && off + 16 <= bytes.Length)
                color ??= [BitConverter.ToSingle(bytes, off), BitConverter.ToSingle(bytes, off + 4), BitConverter.ToSingle(bytes, off + 8), BitConverter.ToSingle(bytes, off + 12)];
        }
    }

    private static List<NiagaraVfxUserParameter> ExtractUserParameters(UObject primary)
    {
        var result = new List<NiagaraVfxUserParameter>();
        var ep = UnwrapStruct(PropVal(primary, "ExposedParameters"));
        if (ep == null || PropVal(ep, "SortedParameterOffsets") is not UScriptArray arr) return result;
        var dataArr = PropVal(ep, "ParameterData") as UScriptArray;
        byte[]? bytes = null;
        if (dataArr != null && dataArr.Properties.Count > 0)
        {
            bytes = new byte[dataArr.Properties.Count];
            for (var i = 0; i < bytes.Length; i++)
                bytes[i] = Convert.ToByte(dataArr.Properties[i]?.GenericValue ?? 0, CultureInfo.InvariantCulture);
        }

        foreach (var item in arr.Properties)
        {
            var st = UnwrapStruct(item?.GenericValue);
            if (st == null) continue;
            var name = StrProp(st, "Name");
            if (string.IsNullOrWhiteSpace(name)) continue;
            var off = PropVal(st, "Offset") is int o ? o : -1;
            var typeDef = UnwrapStruct(PropVal(st, "TypeDef"));
            var cls = (PropVal(typeDef, "ClassStructOrEnum") as FPackageIndex)?.Name ?? "Unknown";
            object? val = null;
            if (bytes != null && off >= 0)
            {
                if (cls.Contains("Float", StringComparison.OrdinalIgnoreCase) && off + 4 <= bytes.Length)
                    val = BitConverter.ToSingle(bytes, off);
                else if (cls.Contains("Bool", StringComparison.OrdinalIgnoreCase) && off + 4 <= bytes.Length)
                    val = BitConverter.ToInt32(bytes, off) != 0;
                else if (cls.Contains("Int", StringComparison.OrdinalIgnoreCase) && off + 4 <= bytes.Length)
                    val = BitConverter.ToInt32(bytes, off);
                else if ((cls.Contains("LinearColor", StringComparison.OrdinalIgnoreCase) || cls.Contains("Vector4", StringComparison.OrdinalIgnoreCase)) && off + 16 <= bytes.Length)
                    val = new[] { BitConverter.ToSingle(bytes, off), BitConverter.ToSingle(bytes, off + 4), BitConverter.ToSingle(bytes, off + 8), BitConverter.ToSingle(bytes, off + 12) };
            }
            result.Add(new NiagaraVfxUserParameter(name, cls, val));
        }
        return result;
    }

    private static (string? LoopBehavior, float? LoopDuration) ExtractSystemState(UObject primary)
    {
        var ss = UnwrapStruct(PropVal(primary, "SystemStateDataStruct"));
        if (ss == null) return (null, null);
        var lb = NormalizeLoopBehavior(PropVal(ss, "LoopBehavior")?.ToString());
        float? ld = TryReadScalarDist(PropVal(ss, "LoopDuration"), out var min, out var max) && max > 0 ? (min + max) * 0.5f : null;
        return (lb, ld);
    }

    private static HashSet<string> ExtractCompiledVariableNames(UObject primary)
    {
        var set = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var scd = UnwrapStruct(PropVal(primary, "SystemCompiledData"));
        var dscd = UnwrapStruct(PropVal(scd, "DataSetCompiledData"));
        if (PropVal(dscd, "Variables") is not UScriptArray arr) return set;
        foreach (var item in arr.Properties)
        {
            var st = UnwrapStruct(item?.GenericValue);
            var n = st != null ? StrProp(st, "Name") : null;
            if (!string.IsNullOrWhiteSpace(n)) set.Add(n);
        }
        return set;
    }

    private UObject? LoadUObject(FPackageIndex idx, List<string> missingDeps, List<string> warnings, out IReadOnlyList<UObject>? pkgExports)
    {
        pkgExports = null;
        try
        {
            if (idx.TryLoad(out var obj) && obj != null)
                return obj;
        }
        catch { }

        var objPath = Packages.ObjectPath(idx);
        var extFile = packages.FilePath(idx);
        if (extFile != null)
        {
            try
            {
                var extPkg = packages.Load(extFile);
                pkgExports = extPkg.GetExports().ToArray();
                return pkgExports.FirstOrDefault(e => e.ExportType is "NiagaraEmitter" or "NiagaraStatelessEmitter");
            }
            catch (Exception ex)
            {
                warnings.Add($"Failed loading emitter dependency {extFile}: {ex.Message}");
            }
        }
        else if (objPath != null)
        {
            missingDeps.Add(objPath);
        }
        return null;
    }

    private static List<UObject> CollectRendererProperties(UObject emitterObj, UScriptArray? arr, IReadOnlyList<UObject> scopeExports)
    {
        var list = new List<UObject>();
        var seen = new HashSet<UObject>();
        if (arr != null)
        {
            foreach (var item in arr.Properties)
            {
                if (item?.GenericValue is FPackageIndex rIdx && !rIdx.IsNull && rIdx.TryLoad(out var rObj) && rObj != null)
                {
                    if (BoolProp(rObj, "bIsEnabled", true) && seen.Add(rObj))
                        list.Add(rObj);
                }
            }
        }
        if (list.Count == 0)
        {
            foreach (var r in scopeExports)
            {
                if (r.ExportType.StartsWith("Niagara", StringComparison.Ordinal) &&
                    r.ExportType.EndsWith("RendererProperties", StringComparison.Ordinal) &&
                    r.Outer?.Name.Text.Equals(emitterObj.Name, StringComparison.OrdinalIgnoreCase) == true &&
                    BoolProp(r, "bIsEnabled", true) &&
                    seen.Add(r))
                {
                    list.Add(r);
                }
            }
        }
        return list;
    }

    private static FStructFallback? SelectVersionData(UObject emitter, FGuid? targetVersion)
    {
        if (PropVal(emitter, "VersionData") is not UScriptArray vd || vd.Properties.Count == 0)
            return null;
        if (targetVersion != null)
        {
            foreach (var entry in vd.Properties)
            {
                var st = UnwrapStruct(entry?.GenericValue);
                if (st == null) continue;
                var vg = PropVal(st, "Version") is FGuid g ? g : ReadGuid(UnwrapStruct(PropVal(st, "Version")));
                if (vg != null && vg.Value == targetVersion.Value)
                    return st;
            }
        }
        return UnwrapStruct(vd.Properties[0]?.GenericValue);
    }

    private static UObject? ResolveScriptProp(object? owner, string propName)
    {
        if (owner == null) return null;
        var val = PropVal(owner, propName);
        if (val is FPackageIndex direct && !direct.IsNull)
            return direct.TryLoad(out var obj) ? obj : null;
        var st = UnwrapStruct(val);
        if (st != null && PropVal(st, "Script") is FPackageIndex nested && !nested.IsNull)
            return nested.TryLoad(out var nObj) ? nObj : null;
        return null;
    }

    // ------------------------------------------------------------------------
    // Distribution & Primitive Decoders
    // ------------------------------------------------------------------------
    private static bool TryReadScalarDist(object? raw, out float min, out float max)
    {
        min = 0f; max = 0f;
        var st = UnwrapStruct(raw);
        if (st == null)
        {
            if (ToFloat(raw) is { } f) { min = max = f; return true; }
            return false;
        }
        if (PropVal(st, "Values") is UScriptArray vals && vals.Properties.Count > 0)
        {
            float lo = float.MaxValue, hi = float.MinValue;
            foreach (var v in vals.Properties)
            {
                if (ToFloat(v?.GenericValue) is { } fv)
                {
                    if (fv < lo) lo = fv;
                    if (fv > hi) hi = fv;
                }
            }
            if (lo <= hi) { min = lo; max = hi; return true; }
        }
        if (PropVal(st, "Min") is { } mn && ToFloat(mn) is { } fMin)
        {
            var fMax = ToFloat(PropVal(st, "Max")) ?? fMin;
            min = fMin; max = fMax;
            return true;
        }
        return false;
    }

    private static bool TryReadScalarCurve(object? raw, out float[] samples)
    {
        samples = [];
        var st = UnwrapStruct(raw);
        if (st == null) return false;
        var mode = PropVal(st, "Mode")?.ToString() ?? "";
        if (PropVal(st, "Values") is not UScriptArray vals || vals.Properties.Count < 2) return false;
        if (!mode.Contains("Curve", StringComparison.OrdinalIgnoreCase) && vals.Properties.Count <= 2) return false;
        samples = vals.Properties.Select(v => ToFloat(v?.GenericValue) ?? 0f).ToArray();
        return samples.Length >= 2;
    }

    private static bool TryReadColorDist(object? raw, out float[] samples, out bool isCurve)
    {
        samples = []; isCurve = false;
        var st = UnwrapStruct(raw);
        if (st == null) return false;
        var mode = PropVal(st, "Mode")?.ToString() ?? "";
        if (PropVal(st, "Values") is UScriptArray vals && vals.Properties.Count > 0)
        {
            var list = new List<float>(vals.Properties.Count * 4);
            foreach (var v in vals.Properties)
            {
                if (TryReadColor(v?.GenericValue, out var c))
                    list.AddRange(c);
            }
            if (list.Count >= 4)
            {
                samples = list.ToArray();
                isCurve = mode.Contains("Curve", StringComparison.OrdinalIgnoreCase) || vals.Properties.Count > 2;
                return true;
            }
        }
        if (TryReadColor(PropVal(st, "Min"), out var cMin))
        {
            samples = cMin;
            return true;
        }
        return false;
    }

    private static bool TryReadVec2Dist(object? raw, out float[] min, out float[] max)
    {
        min = [0f, 0f]; max = [0f, 0f];
        var st = UnwrapStruct(raw);
        if (st == null) return false;
        if (PropVal(st, "Values") is UScriptArray vals && vals.Properties.Count > 0)
        {
            if (TryReadVector2D(vals.Properties[0]?.GenericValue, out var vx0, out var vy0))
            {
                min = [vx0, vy0];
                max = vals.Properties.Count > 1 && TryReadVector2D(vals.Properties[^1]?.GenericValue, out var vx1, out var vy1)
                    ? [vx1, vy1]
                    : [vx0, vy0];
                return true;
            }
        }
        if (TryReadVector2D(PropVal(st, "Min"), out var x0, out var y0))
        {
            var hasMax = TryReadVector2D(PropVal(st, "Max"), out var x1, out var y1);
            min = [x0, y0];
            max = hasMax ? [x1, y1] : [x0, y0];
            return true;
        }
        return false;
    }

    private static bool TryReadVec2Curve(object? raw, out float[] samples)
    {
        samples = [];
        var st = UnwrapStruct(raw);
        if (st == null || PropVal(st, "Values") is not UScriptArray vals || vals.Properties.Count < 2) return false;
        var mode = PropVal(st, "Mode")?.ToString() ?? "";
        if (!mode.Contains("Curve", StringComparison.OrdinalIgnoreCase) && vals.Properties.Count <= 2) return false;
        var list = new List<float>(vals.Properties.Count * 2);
        foreach (var v in vals.Properties)
        {
            if (TryReadVector2D(v?.GenericValue, out var x, out var y))
            {
                list.Add(x); list.Add(y);
            }
        }
        samples = list.ToArray();
        return samples.Length >= 4;
    }

    private static bool TryReadVec3Dist(object? raw, out float[] min, out float[] max)
    {
        min = [0f, 0f, 0f]; max = [0f, 0f, 0f];
        var st = UnwrapStruct(raw);
        if (st == null) return false;
        if (PropVal(st, "Values") is UScriptArray vals && vals.Properties.Count > 0)
        {
            if (TryReadVector(vals.Properties[0]?.GenericValue, out var a0))
            {
                min = [a0.X, a0.Y, a0.Z];
                max = vals.Properties.Count > 1 && TryReadVector(vals.Properties[^1]?.GenericValue, out var a1)
                    ? [a1.X, a1.Y, a1.Z]
                    : [a0.X, a0.Y, a0.Z];
                return true;
            }
        }
        if (TryReadVector(PropVal(st, "Min"), out var v0))
        {
            var hasMax = TryReadVector(PropVal(st, "Max"), out var v1);
            min = [v0.X, v0.Y, v0.Z];
            max = hasMax ? [v1.X, v1.Y, v1.Z] : [v0.X, v0.Y, v0.Z];
            return true;
        }
        return false;
    }

    private static bool TryReadVec3Curve(object? raw, bool swapYz, out float[] samples)
    {
        samples = [];
        var st = UnwrapStruct(raw);
        if (st == null || PropVal(st, "Values") is not UScriptArray vals || vals.Properties.Count < 2) return false;
        var mode = PropVal(st, "Mode")?.ToString() ?? "";
        if (!mode.Contains("Curve", StringComparison.OrdinalIgnoreCase) && vals.Properties.Count <= 2) return false;
        var list = new List<float>(vals.Properties.Count * 3);
        foreach (var v in vals.Properties)
        {
            if (TryReadVector(v?.GenericValue, out var vec))
            {
                list.Add(vec.X);
                if (swapYz) { list.Add(vec.Z); list.Add(vec.Y); }
                else { list.Add(vec.Y); list.Add(vec.Z); }
            }
        }
        samples = list.ToArray();
        return samples.Length >= 6;
    }

    private static float[] UeCmVecToThreeMeters(FVector v) => [v.X / 100f, v.Z / 100f, v.Y / 100f];
    private static float[] UeCmVecToThreeMeters(float[] v) => [v[0] / 100f, v[2] / 100f, v[1] / 100f];

    private static float[] DownsampleSamples(float[] raw, int channels, int maxSamples)
    {
        var count = raw.Length / channels;
        if (count <= maxSamples) return raw;
        var outArr = new float[maxSamples * channels];
        for (var i = 0; i < maxSamples; i++)
        {
            var srcIdx = (int)MathF.Round((float)i / (maxSamples - 1) * (count - 1));
            for (var c = 0; c < channels; c++)
                outArr[i * channels + c] = raw[srcIdx * channels + c];
        }
        return outArr;
    }

    private static string RendererKindOf(string exportType) => exportType switch
    {
        "NiagaraSpriteRendererProperties" => "sprite",
        "NiagaraMeshRendererProperties" => "mesh",
        "NiagaraRibbonRendererProperties" => "ribbon",
        "NiagaraLightRendererProperties" => "light",
        _ => "other",
    };

    private static string ClassifyModule(string name)
    {
        if (SupportedModuleNames.Contains(name)) return "supported";
        if (ApproximatedModuleNames.Contains(name)) return "approximated";
        return "unsupported";
    }

    private static string CleanStatScopeModuleName(string friendlyName, string? emitterName)
    {
        var s = friendlyName;
        if (!string.IsNullOrEmpty(emitterName) && s.EndsWith("_" + emitterName, StringComparison.OrdinalIgnoreCase))
            s = s[..^(emitterName.Length + 1)];
        else if (s.EndsWith("_Emitter", StringComparison.OrdinalIgnoreCase))
            s = s[..^"_Emitter".Length];

        if (s.StartsWith("SetVariables_", StringComparison.OrdinalIgnoreCase))
            return "SetVariables(Custom)";

        // Strip trailing 3-digit Niagara duplicate suffix like AddVelocity001 -> AddVelocity
        var digits = 0;
        while (digits < s.Length && char.IsDigit(s[s.Length - 1 - digits])) digits++;
        if (digits == 3 && s.Length > 3)
            s = s[..^3];
        return s;
    }

    private static string? NormalizeLoopBehavior(string? raw)
    {
        if (string.IsNullOrWhiteSpace(raw)) return null;
        if (raw.Contains("Once", StringComparison.OrdinalIgnoreCase)) return "Once";
        if (raw.Contains("Multiple", StringComparison.OrdinalIgnoreCase)) return "Multiple";
        if (raw.Contains("Infinite", StringComparison.OrdinalIgnoreCase)) return "Infinite";
        return CleanEnum(raw);
    }

    private static string? CleanEnum(string? raw)
    {
        if (string.IsNullOrWhiteSpace(raw)) return null;
        var idx = raw.LastIndexOf("::", StringComparison.Ordinal);
        return idx >= 0 ? raw[(idx + 2)..] : raw;
    }

    private static FStructFallback? UnwrapStruct(object? val) => val switch
    {
        FScriptStruct ss => ss.StructType as FStructFallback,
        FStructFallback fb => fb,
        _ => null,
    };

    private static object? PropVal(object? obj, params string[] names)
    {
        IList<FPropertyTag>? props = obj switch
        {
            UObject u => u.Properties,
            FStructFallback fb => fb.Properties,
            _ => null,
        };
        if (props == null) return null;
        foreach (var n in names)
        {
            var hit = props.FirstOrDefault(p => p.Name.Text.Equals(n, StringComparison.OrdinalIgnoreCase));
            if (hit != null) return hit.Tag?.GenericValue;
        }
        return null;
    }

    private static string? StrProp(object? obj, string name) => PropVal(obj, name)?.ToString();

    private static bool BoolProp(object? obj, string name, bool fallback) =>
        PropVal(obj, name) is bool b ? b : fallback;

    private static float? NumProp(object? obj, string name) => ToFloat(PropVal(obj, name));

    private static float? ToFloat(object? val) => val switch
    {
        float f => f,
        double d => (float)d,
        int i => i,
        uint u => u,
        _ => null,
    };

    private static FGuid? ReadGuid(FStructFallback? st)
    {
        if (st == null) return null;
        var a = PropVal(st, "A");
        var b = PropVal(st, "B");
        var c = PropVal(st, "C");
        var d = PropVal(st, "D");
        if (a is int ia && b is int ib && c is int ic && d is int id)
            return new FGuid((uint)ia, (uint)ib, (uint)ic, (uint)id);
        return null;
    }

    private static bool TryReadVector2D(object? raw, out float x, out float y)
    {
        x = 0f; y = 0f;
        if (raw is FVector2D v2) { x = v2.X; y = v2.Y; return true; }
        if (raw is FVector2d v2d) { x = (float)v2d.X; y = (float)v2d.Y; return true; }
        if (raw is TIntVector2<float> tv2) { x = tv2.X; y = tv2.Y; return true; }
        if (raw is FScriptStruct ss)
        {
            if (ss.StructType is FVector2D sv2) { x = sv2.X; y = sv2.Y; return true; }
            if (ss.StructType is FVector2d sv2d) { x = (float)sv2d.X; y = (float)sv2d.Y; return true; }
            if (ss.StructType is TIntVector2<float> stv2) { x = stv2.X; y = stv2.Y; return true; }
        }
        var st = UnwrapStruct(raw);
        if (st == null) return false;
        var px = ToFloat(PropVal(st, "X"));
        var py = ToFloat(PropVal(st, "Y"));
        if (px == null && py == null) return false;
        x = px ?? 0f; y = py ?? 0f;
        return true;
    }

    private static bool TryReadVector(object? raw, out FVector v)
    {
        v = default;
        if (raw is FVector fv) { v = fv; return true; }
        if (raw is FVector3d fvd) { v = new FVector((float)fvd.X, (float)fvd.Y, (float)fvd.Z); return true; }
        if (raw is TIntVector3<float> tv3) { v = new FVector(tv3.X, tv3.Y, tv3.Z); return true; }
        if (raw is FScriptStruct ss)
        {
            if (ss.StructType is FVector sfv) { v = sfv; return true; }
            if (ss.StructType is FVector3d sfvd) { v = new FVector((float)sfvd.X, (float)sfvd.Y, (float)sfvd.Z); return true; }
            if (ss.StructType is TIntVector3<float> stv3) { v = new FVector(stv3.X, stv3.Y, stv3.Z); return true; }
        }
        var st = UnwrapStruct(raw);
        if (st == null) return false;
        var px = ToFloat(PropVal(st, "X"));
        var py = ToFloat(PropVal(st, "Y"));
        var pz = ToFloat(PropVal(st, "Z"));
        if (px == null && py == null && pz == null) return false;
        v = new FVector(px ?? 0f, py ?? 0f, pz ?? 0f);
        return true;
    }

    private static bool TryReadRotator(object? raw, out float[] rot)
    {
        rot = [0f, 0f, 0f];
        if (raw is FRotator fr) { rot = [fr.Roll, fr.Pitch, fr.Yaw]; return true; }
        if (raw is FScriptStruct ss && ss.StructType is FRotator sfr) { rot = [sfr.Roll, sfr.Pitch, sfr.Yaw]; return true; }
        var st = UnwrapStruct(raw);
        if (st == null) return false;
        var r = ToFloat(PropVal(st, "Roll"));
        var p = ToFloat(PropVal(st, "Pitch"));
        var y = ToFloat(PropVal(st, "Yaw"));
        if (r == null && p == null && y == null) return false;
        rot = [r ?? 0f, p ?? 0f, y ?? 0f];
        return true;
    }

    private static bool TryReadColor(object? raw, out float[] rgba)
    {
        rgba = [1f, 1f, 1f, 1f];
        if (raw is FLinearColor lc) { rgba = [lc.R, lc.G, lc.B, lc.A]; return true; }
        if (raw is FScriptStruct ss && ss.StructType is FLinearColor slc) { rgba = [slc.R, slc.G, slc.B, slc.A]; return true; }
        var st = UnwrapStruct(raw);
        if (st == null) return false;
        var r = ToFloat(PropVal(st, "R"));
        var g = ToFloat(PropVal(st, "G"));
        var b = ToFloat(PropVal(st, "B"));
        var a = ToFloat(PropVal(st, "A"));
        if (r == null && g == null && b == null && a == null) return false;
        rgba = [r ?? 1f, g ?? 1f, b ?? 1f, a ?? 1f];
        return true;
    }

    private List<ResolvedEmitter> ResolveEmitters(UObject primary, UObject[] exports, List<string> missingDeps, List<string> sysWarnings)
    {
        var emitterRecords = new List<ResolvedEmitter>();

        if (primary.ExportType == "NiagaraEmitter")
        {
            var unique = StrProp(primary, "UniqueEmitterName") ?? primary.Name;
            emitterRecords.Add(new ResolvedEmitter(unique, "Standard", primary, null, null, exports));
        }
        else if (PropVal(primary, "EmitterHandles") is UScriptArray handles)
        {
            foreach (var h in handles.Properties)
            {
                var st = UnwrapStruct(h?.GenericValue);
                if (st == null) continue;
                var enabled = BoolProp(st, "bIsEnabled", true);
                if (!enabled) continue;

                var handleName = StrProp(st, "Name") ?? "Emitter";
                var emitterMode = CleanEnum(PropVal(st, "EmitterMode")?.ToString());

                UObject? standardEmitter = null;
                FGuid? targetVersion = null;
                UObject? statelessEmitter = null;
                IReadOnlyList<UObject> scopeExports = exports;

                if (PropVal(st, "StatelessEmitter") is FPackageIndex slIdx && !slIdx.IsNull)
                {
                    statelessEmitter = LoadUObject(slIdx, missingDeps, sysWarnings, out var extExports);
                    if (extExports != null) scopeExports = extExports;
                }

                if (PropVal(st, "VersionedInstance") is var viRaw && UnwrapStruct(viRaw) is { } viSt)
                {
                    if (PropVal(viSt, "Version") is FGuid vg) targetVersion = vg;
                    else if (UnwrapStruct(PropVal(viSt, "Version")) is { } vgSt) targetVersion = ReadGuid(vgSt);

                    if (PropVal(viSt, "Emitter") is FPackageIndex emIdx && !emIdx.IsNull)
                    {
                        standardEmitter = LoadUObject(emIdx, missingDeps, sysWarnings, out var extExports);
                        if (extExports != null) scopeExports = extExports;
                    }
                }

                if (standardEmitter == null && PropVal(st, "Instance") is FPackageIndex instIdx && !instIdx.IsNull)
                {
                    var obj = LoadUObject(instIdx, missingDeps, sysWarnings, out var extExports);
                    if (obj?.ExportType == "NiagaraStatelessEmitter") statelessEmitter = obj;
                    else if (obj != null) standardEmitter = obj;
                    if (extExports != null) scopeExports = extExports;
                }

                if (emitterMode == null)
                    emitterMode = statelessEmitter != null && standardEmitter == null ? "Stateless" : "Standard";

                if (string.Equals(emitterMode, "Stateless", StringComparison.OrdinalIgnoreCase) && statelessEmitter != null)
                {
                    emitterRecords.Add(new ResolvedEmitter(handleName, "Stateless", null, null, statelessEmitter, scopeExports));
                }
                else if (standardEmitter != null)
                {
                    emitterRecords.Add(new ResolvedEmitter(handleName, "Standard", standardEmitter, targetVersion, null, scopeExports));
                }
                else if (statelessEmitter != null)
                {
                    emitterRecords.Add(new ResolvedEmitter(handleName, "Stateless", null, null, statelessEmitter, scopeExports));
                }
            }
        }

        // Fallback if EmitterHandles was empty or omitted
        if (emitterRecords.Count == 0)
        {
            foreach (var e in exports.Where(x => x.ExportType == "NiagaraEmitter"))
            {
                var unique = StrProp(e, "UniqueEmitterName") ?? e.Name;
                emitterRecords.Add(new ResolvedEmitter(unique, "Standard", e, null, null, exports));
            }
            foreach (var se in exports.Where(x => x.ExportType == "NiagaraStatelessEmitter"))
            {
                var unique = StrProp(se, "UniqueEmitterName") ?? se.Name;
                emitterRecords.Add(new ResolvedEmitter(unique, "Stateless", null, null, se, exports));
            }
        }

        return emitterRecords;
    }

    private sealed record ResolvedEmitter(
        string HandleName,
        string Mode,
        UObject? StandardEmitter,
        FGuid? TargetVersion,
        UObject? StatelessEmitter,
        IReadOnlyList<UObject> ScopeExports);
}

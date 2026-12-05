using CUE4Parse.UE4.Assets;
using CUE4Parse.UE4.Assets.Exports;
using CUE4Parse.UE4.Assets.Exports.Material;
using CUE4Parse.UE4.Assets.Objects;
using CUE4Parse.UE4.Objects.Core.Math;
using CUE4Parse.UE4.Objects.UObject;

namespace Deducer.Media;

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
    float SpawnRate,
    int BurstCount,
    float LifetimeMin,
    float LifetimeMax,
    float[] InitialSize, // [x, y, z]
    float[] Velocity, // [x, y, z]
    float[] Color, // [r, g, b, a]
    bool IsLooping,
    string SimulationStatus, // parameterResolved | approximated
    IReadOnlyList<string> Warnings);

public sealed record NiagaraVfxSystemData(
    string AssetPath,
    string Name,
    string Kind,
    IReadOnlyList<string> Emitters,
    IReadOnlyList<NiagaraVfxRendererData> Renderers,
    IReadOnlyList<string> MissingDependencies,
    IReadOnlyList<string> Warnings);

public sealed record NiagaraVfxCatalogItem(string Path, string Name, string Category);

/// <summary>
/// Extracts renderers, materials, meshes, SubUV flipbook sizes, and emitter behavior parameters
/// from <c>UNiagaraSystem</c> and <c>UNiagaraEmitter</c> packages for interactive Three.js VFX preview.
/// </summary>
public sealed class NiagaraVfxReader(Packages packages, MaterialReader materials)
{
    public IReadOnlyList<NiagaraVfxCatalogItem> BuildCatalog()
    {
        return packages.Provider.Files.Values
            .Where(f => f.Extension.Equals("uasset", StringComparison.OrdinalIgnoreCase) &&
                        (f.Path.Contains("/EffectRes/", StringComparison.OrdinalIgnoreCase) ||
                         f.Path.Contains("/FX/", StringComparison.OrdinalIgnoreCase)) &&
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
        var primary = exports.FirstOrDefault(e => e.ExportType is "NiagaraSystem" or "NiagaraEmitter");
        if (primary == null) return null;

        var missingDeps = new List<string>();
        var sysWarnings = new List<string>();
        var emitters = new List<string>();
        var allExports = new List<UObject>(exports);

        foreach (var e in exports.Where(x => x.ExportType == "NiagaraEmitter"))
        {
            var unique = e.Properties.FirstOrDefault(p => p.Name.Text == "UniqueEmitterName")?.Tag?.GenericValue?.ToString();
            emitters.Add(!string.IsNullOrWhiteSpace(unique) ? unique : e.Name);
        }

        if (primary.Properties.FirstOrDefault(p => p.Name.Text == "EmitterHandles")?.Tag?.GenericValue is UScriptArray handles)
        {
            foreach (var h in handles.Properties)
            {
                var st = h?.GenericValue is FScriptStruct ss ? ss.StructType as FStructFallback : h?.GenericValue as FStructFallback;
                if (st == null) continue;
                var enabled = st.Properties.FirstOrDefault(p => p.Name.Text == "bIsEnabled")?.Tag?.GenericValue is not bool b || b;
                if (!enabled) continue;
                if (st.Properties.FirstOrDefault(p => p.Name.Text == "Name")?.Tag?.GenericValue?.ToString() is { } n &&
                    !emitters.Contains(n, StringComparer.OrdinalIgnoreCase))
                    emitters.Add(n);
                var instIdx = st.Properties.FirstOrDefault(p => p.Name.Text is "Instance" or "Source")?.Tag?.GenericValue as FPackageIndex;
                var instObj = Packages.ObjectPath(instIdx);
                var extFile = packages.FilePath(instIdx);
                if (extFile != null)
                {
                    try { allExports.AddRange(packages.Load(extFile).GetExports()); }
                    catch (Exception ex) { sysWarnings.Add($"Failed loading emitter instance {extFile}: {ex.Message}"); }
                }
                else if (instObj != null)
                {
                    missingDeps.Add(instObj);
                }
            }
        }

        // Collect exposed/rapid-iteration scalar & color hints from scripts/parameters
        var (hintSpawn, hintLife, hintSize, hintVel, hintColor) = ExtractParameterHints(allExports);

        var renderers = new List<NiagaraVfxRendererData>();
        foreach (var r in allExports.Where(x => x.ExportType.StartsWith("Niagara", StringComparison.Ordinal) &&
                                                x.ExportType.EndsWith("RendererProperties", StringComparison.Ordinal)))
        {
            var isEnabled = r.Properties.FirstOrDefault(p => p.Name.Text == "bIsEnabled")?.Tag?.GenericValue is not bool be || be;
            if (!isEnabled) continue;

            var rWarnings = new List<string>();
            var matIdx = r.Properties.FirstOrDefault(p => p.Name.Text is "Material" or "ParticleMeshMaterial")?.Tag?.GenericValue as FPackageIndex;
            var matObj = Packages.ObjectPath(matIdx);
            var matFile = packages.FilePath(matIdx);
            MaterialInfo? matInfo = null;
            if (matIdx != null && !matIdx.IsNull)
            {
                try
                {
                    if (matIdx.TryLoad(out var matObjLoaded) && matObjLoaded is UMaterialInterface mi)
                    {
                        matInfo = materials.Read(mi);
                        if (matInfo.Warnings != null) rWarnings.AddRange(matInfo.Warnings);
                    }
                    else if (matObj != null)
                    {
                        missingDeps.Add(matObj);
                        rWarnings.Add($"Material asset unresolved: {matObj}");
                    }
                }
                catch (Exception ex)
                {
                    rWarnings.Add($"Material read failed: {ex.Message}");
                }
            }

            string? meshObj = null;
            string? meshFile = null;
            if (r.Properties.FirstOrDefault(p => p.Name.Text == "Meshes")?.Tag?.GenericValue is UScriptArray meshArr)
            {
                foreach (var entry in meshArr.Properties)
                {
                    var st = entry?.GenericValue is FScriptStruct mss ? mss.StructType as FStructFallback : entry?.GenericValue as FStructFallback;
                    if (st != null && st.Properties.FirstOrDefault(p => p.Name.Text == "Mesh")?.Tag?.GenericValue is FPackageIndex mIdx)
                    {
                        meshObj = Packages.ObjectPath(mIdx);
                        meshFile = packages.FilePath(mIdx);
                        if (meshObj != null && meshFile == null) missingDeps.Add(meshObj);
                        if (meshObj != null) break;
                    }
                }
            }
            if (meshObj == null && r.Properties.FirstOrDefault(p => p.Name.Text is "ParticleMesh" or "Mesh")?.Tag?.GenericValue is FPackageIndex singleMesh)
            {
                meshObj = Packages.ObjectPath(singleMesh);
                meshFile = packages.FilePath(singleMesh);
                if (meshObj != null && meshFile == null) missingDeps.Add(meshObj);
            }

            var kind = r.ExportType switch
            {
                "NiagaraSpriteRendererProperties" => "sprite",
                "NiagaraMeshRendererProperties" => "mesh",
                "NiagaraRibbonRendererProperties" => "ribbon",
                "NiagaraLightRendererProperties" => "light",
                _ => "other",
            };

            float cols = 1f, rows = 1f;
            if (r.Properties.FirstOrDefault(p => p.Name.Text == "SubImageSize")?.Tag?.GenericValue is FVector2D sub)
            {
                cols = Math.Max(1f, sub.X);
                rows = Math.Max(1f, sub.Y);
            }
            else if (matInfo?.Flipbook is { Length: >= 2 } fb)
            {
                rows = Math.Max(1f, fb[0]);
                cols = Math.Max(1f, fb[1]);
            }

            var alignment = r.Properties.FirstOrDefault(p => p.Name.Text == "Alignment")?.Tag?.GenericValue?.ToString() ?? "Unaligned";
            var facing = r.Properties.FirstOrDefault(p => p.Name.Text == "FacingMode")?.Tag?.GenericValue?.ToString() ?? "FaceCamera";

            rWarnings.Add("Compiled Niagara VM/GPU curves are approximated in WebGL using extracted renderer materials, SubUV, and emitter parameter hints.");

            renderers.Add(new NiagaraVfxRendererData(
                kind,
                r.ExportType,
                r.Name,
                r.Outer?.Name.Text ?? emitters.FirstOrDefault() ?? primary.Name,
                matObj,
                matFile,
                matInfo,
                meshObj,
                meshFile,
                [cols, rows],
                alignment,
                facing,
                hintSpawn,
                hintSpawn <= 0 ? 8 : 0,
                Math.Max(0.25f, hintLife * 0.7f),
                Math.Max(0.5f, hintLife * 1.2f),
                [hintSize, hintSize, hintSize],
                hintVel,
                hintColor,
                true,
                "approximated",
                rWarnings));
        }

        if (renderers.Count == 0)
            sysWarnings.Add("NiagaraSystem contains no active Sprite/Mesh/Ribbon/Light renderers.");

        return new NiagaraVfxSystemData(
            filePath,
            primary.Name,
            primary.ExportType,
            emitters.Distinct(StringComparer.OrdinalIgnoreCase).ToArray(),
            renderers,
            missingDeps.Distinct(StringComparer.OrdinalIgnoreCase).ToArray(),
            sysWarnings);
    }

    private static (float SpawnRate, float Lifetime, float Size, float[] Velocity, float[] Color) ExtractParameterHints(List<UObject> exports)
    {
        float spawn = 18f, life = 1.4f, size = 0.35f;
        float[] vel = [0f, 0.8f, 0f];
        float[] col = [1f, 0.65f, 0.25f, 1f];

        foreach (var exp in exports)
        {
            foreach (var p in exp.Properties)
            {
                if (p.Name.Text.Contains("SpawnRate", StringComparison.OrdinalIgnoreCase) && p.Tag?.GenericValue is float f && f > 0 && f < 500)
                    spawn = f;
                else if (p.Name.Text.Contains("Lifetime", StringComparison.OrdinalIgnoreCase) && p.Tag?.GenericValue is float lf && lf > 0.05f && lf < 30f)
                    life = lf;
                else if (p.Name.Text.Contains("SpriteSize", StringComparison.OrdinalIgnoreCase) && p.Tag?.GenericValue is FVector2D sz && sz.X > 0 && sz.X < 500)
                    size = Math.Clamp(sz.X / 100f, 0.05f, 3f);
                else if (p.Name.Text.Contains("Color", StringComparison.OrdinalIgnoreCase) && p.Tag?.GenericValue is FLinearColor lc)
                    col = [Math.Clamp(lc.R, 0f, 2f), Math.Clamp(lc.G, 0f, 2f), Math.Clamp(lc.B, 0f, 2f), Math.Clamp(lc.A, 0.1f, 1f)];
            }
        }
        return (spawn, life, size, vel, col);
    }
}

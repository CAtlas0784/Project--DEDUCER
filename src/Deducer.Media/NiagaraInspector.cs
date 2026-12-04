using CUE4Parse.UE4.Assets;
using CUE4Parse.UE4.Assets.Exports;
using CUE4Parse.UE4.Assets.Objects;
using CUE4Parse.UE4.Objects.UObject;

namespace Deducer.Media;

public sealed record AssetNiagaraRendererInfo(
    string RendererType,
    string Name,
    string? EmitterName,
    string? MaterialObjectPath,
    string? MaterialFilePath,
    string? MeshObjectPath,
    string? MeshFilePath);

public sealed record AssetNiagaraInfo(
    string Kind,
    IReadOnlyList<string> Emitters,
    IReadOnlyList<AssetNiagaraRendererInfo> Renderers,
    int ExportCount,
    int ScriptCount,
    int DataInterfaceCount);

/// <summary>Extracts emitter hierarchy, renderer bindings, materials, and mesh references from UNiagaraSystem / UNiagaraEmitter assets.</summary>
public static class NiagaraInspector
{
    public static AssetNiagaraInfo? Inspect(Packages packages, IPackage pkg, IReadOnlyList<UObject> exports)
    {
        var primary = exports.FirstOrDefault(e => e.ExportType is "NiagaraSystem" or "NiagaraEmitter");
        if (primary == null) return null;

        var emitters = new List<string>();
        foreach (var e in exports.Where(x => x.ExportType == "NiagaraEmitter"))
        {
            var unique = e.Properties.FirstOrDefault(p => p.Name.Text == "UniqueEmitterName")?.Tag?.GenericValue?.ToString();
            emitters.Add(!string.IsNullOrWhiteSpace(unique) ? unique : e.Name);
        }

        // Also check EmitterHandles on NiagaraSystem if present
        var allExports = new List<UObject>(exports);
        if (emitters.Count == 0 && primary.Properties.FirstOrDefault(p => p.Name.Text == "EmitterHandles")?.Tag?.GenericValue is UScriptArray handles)
        {
            foreach (var h in handles.Properties)
            {
                var st = h?.GenericValue is FScriptStruct ss ? ss.StructType as FStructFallback : h?.GenericValue as FStructFallback;
                if (st == null) continue;
                if (st.Properties.FirstOrDefault(p => p.Name.Text == "Name")?.Tag?.GenericValue?.ToString() is { } n)
                    emitters.Add(n);
                var instIdx = st.Properties.FirstOrDefault(p => p.Name.Text is "Instance" or "Source")?.Tag?.GenericValue as FPackageIndex;
                if (packages.FilePath(instIdx) is { } extFile)
                {
                    try { allExports.AddRange(packages.Load(extFile).GetExports()); }
                    catch { }
                }
            }
        }

        var renderers = new List<AssetNiagaraRendererInfo>();
        foreach (var r in allExports.Where(x => x.ExportType.StartsWith("Niagara", StringComparison.Ordinal) &&
                                                x.ExportType.EndsWith("RendererProperties", StringComparison.Ordinal)))
        {
            var matIdx = r.Properties.FirstOrDefault(p => p.Name.Text is "Material" or "ParticleMeshMaterial")?.Tag?.GenericValue as FPackageIndex;
            var matObj = Packages.ObjectPath(matIdx);
            var matFile = packages.FilePath(matIdx);

            string? meshObj = null;
            string? meshFile = null;
            if (r.Properties.FirstOrDefault(p => p.Name.Text == "Meshes")?.Tag?.GenericValue is UScriptArray meshArr)
            {
                foreach (var entry in meshArr.Properties)
                {
                    var st = entry?.GenericValue is FScriptStruct mss ? mss.StructType as FStructFallback : entry?.GenericValue as FStructFallback;
                    if (st != null &&
                        st.Properties.FirstOrDefault(p => p.Name.Text == "Mesh")?.Tag?.GenericValue is FPackageIndex mIdx)
                    {
                        meshObj = Packages.ObjectPath(mIdx);
                        meshFile = packages.FilePath(mIdx);
                        if (meshObj != null) break;
                    }
                }
            }
            if (meshObj == null && r.Properties.FirstOrDefault(p => p.Name.Text is "ParticleMesh" or "Mesh")?.Tag?.GenericValue is FPackageIndex singleMesh)
            {
                meshObj = Packages.ObjectPath(singleMesh);
                meshFile = packages.FilePath(singleMesh);
            }

            renderers.Add(new AssetNiagaraRendererInfo(
                r.ExportType,
                r.Name,
                r.Outer?.Name.Text,
                matObj,
                matFile,
                meshObj,
                meshFile));
        }

        return new AssetNiagaraInfo(
            primary.ExportType,
            emitters.Distinct(StringComparer.OrdinalIgnoreCase).ToList(),
            renderers,
            exports.Count,
            exports.Count(x => x.ExportType == "NiagaraScript"),
            exports.Count(x => x.ExportType.StartsWith("NiagaraDataInterface", StringComparison.Ordinal)));
    }
}

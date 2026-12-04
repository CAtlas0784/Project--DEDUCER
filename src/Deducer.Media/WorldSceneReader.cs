using CUE4Parse.UE4.Assets;
using CUE4Parse.UE4.Assets.Exports;
using CUE4Parse.UE4.Assets.Exports.Component.StaticMesh;
using CUE4Parse.UE4.Assets.Exports.StaticMesh;
using CUE4Parse.UE4.Assets.Objects;
using CUE4Parse.UE4.Objects.Core.Math;
using CUE4Parse.UE4.Objects.UObject;

namespace Deducer.Media;

public sealed record WorldMeshRef(
    string MeshId,
    string? ObjectPath,
    string? FilePath,
    int? EmbeddedExportIndex,
    string State); // readable | locked | notFound

public sealed record WorldComponentNode(
    string Id,
    string ActorId,
    string ActorName,
    string ActorClass,
    string ComponentName,
    string ComponentClass,
    string? ParentComponentId,
    float[] Position, // Three.js meters [x, y, z]
    float[] Rotation, // Three.js quat [x, y, z, w]
    float[] Scale, // Three.js scale [x, y, z]
    float[] LocalPosition,
    float[] LocalRotation,
    float[] LocalScale,
    string? MeshId,
    IReadOnlyList<string?>? OverrideMaterials, // file paths or object names
    int InstanceCount,
    int TruncatedInstances,
    float[]? InstanceTransforms); // packed 10 floats per instance: pos[3], quat[4], scale[3]

public sealed record WorldActorSummary(
    string Id,
    string Name,
    string ClassName,
    string? RootComponentId,
    float[] Position,
    float[] Rotation,
    float[] Scale,
    int ComponentCount,
    int RenderableCount);

public sealed record WorldScenePage(
    string MapPath,
    string MapName,
    long FileBytes,
    bool HasFastGeoContainer,
    int TotalExports,
    int TotalActors,
    int TotalRenderables,
    int TotalInstances,
    int Offset,
    int Limit,
    bool HasMore,
    int MissingMeshRefs,
    IReadOnlyList<WorldActorSummary> Actors,
    IReadOnlyList<WorldComponentNode> Renderables,
    IReadOnlyList<WorldMeshRef> MeshCatalog);

/// <summary>
/// Parses .umap Levels, Actors, SceneComponents, StaticMeshComponents, InstancedStaticMeshComponents,
/// and Blueprint Template overrides into paginated 3D Three.js scene descriptors using actual VFS geometry.
/// </summary>
public sealed class WorldSceneReader(Packages packages, MaterialReader materials)
{
    public const long MaxPackageBytes = 192L * 1024 * 1024;
    private const int MaxInstancesPerComponent = 2500;

    public WorldScenePage ReadPage(string path, int offset = 0, int limit = 250)
    {
        var filePath = packages.FilePath(path)
            ?? throw new FileNotFoundException($"not in the opened archives: {path}");
        var gf = packages.File(filePath);
        if (gf.Size > MaxPackageBytes)
            throw new InvalidDataException($"Map package exceeds {MaxPackageBytes / (1024 * 1024)} MB safety limit ({gf.Size:N0} B).");

        offset = Math.Max(0, offset);
        limit = Math.Clamp(limit, 1, 1000);

        var pkg = packages.Load(filePath);
        var exports = pkg.GetExports().ToArray();
        var exportByPath = new Dictionary<string, UObject>(StringComparer.OrdinalIgnoreCase);
        var exportIndexByPath = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
        for (var i = 0; i < exports.Length; i++)
        {
            var e = exports[i];
            var p = e.GetPathName();
            exportByPath[p] = e;
            exportIndexByPath[p] = i;
        }

        var tplCache = new Dictionary<string, UObject?>(StringComparer.OrdinalIgnoreCase);
        var localCache = new Dictionary<string, FTransform>(StringComparer.OrdinalIgnoreCase);
        var worldCache = new Dictionary<string, FTransform>(StringComparer.OrdinalIgnoreCase);

        FTransform GetLocalTransform(UObject comp)
        {
            var key = comp.GetPathName();
            if (localCache.TryGetValue(key, out var cached)) return cached;

            var loc = ReadVector(comp, "RelativeLocation", tplCache) ?? FVector.ZeroVector;
            var rot = ReadRotator(comp, "RelativeRotation", tplCache)?.Quaternion() ?? FQuat.Identity;
            var scale = ReadVector(comp, "RelativeScale3D", tplCache) ?? new FVector(1f, 1f, 1f);
            var t = new FTransform(rot, loc, scale);
            localCache[key] = t;
            return t;
        }

        FTransform GetWorldTransform(UObject comp)
        {
            var key = comp.GetPathName();
            if (worldCache.TryGetValue(key, out var cached)) return cached;

            var chain = new List<UObject>();
            var visiting = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            UObject? cur = comp;
            for (var depth = 0; depth < 32 && cur != null; depth++)
            {
                var ck = cur.GetPathName();
                if (!visiting.Add(ck)) break;
                chain.Add(cur);
                var parentIdx = ReadPackageIndex(cur, "AttachParent", tplCache);
                var parentPath = Packages.ObjectPath(parentIdx);
                cur = parentPath != null && exportByPath.TryGetValue(parentPath, out var parentObj) ? parentObj : null;
            }

            var acc = FTransform.Identity;
            for (var i = chain.Count - 1; i >= 0; i--)
            {
                acc = ComposeUeTransform(acc, GetLocalTransform(chain[i]));
            }
            worldCache[key] = acc;
            return acc;
        }

        var meshCatalogMap = new Dictionary<string, WorldMeshRef>(StringComparer.OrdinalIgnoreCase);
        var actorRenderCounts = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
        var actorCompCounts = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);

        var allRenderables = new List<(UObject Export, string ActorId, string ActorName, string ActorClass)>();
        var actorExports = new List<UObject>();
        var totalInstances = 0;
        var hasFastGeo = exports.Any(e => e.ExportType.Contains("FastGeo", StringComparison.OrdinalIgnoreCase));

        foreach (var exp in exports)
        {
            if (exp.ExportType is "World" or "Level" or "WorldSettings" or "Model" or "MetaData" or "BodySetup" or "NavigationSystemModuleConfig")
                continue;

            var outer = exp.Outer;
            var isSceneComp = exp is UStaticMeshComponent || exp.ExportType is
                "StaticMeshComponent" or "InstancedStaticMeshComponent" or "HierarchicalInstancedStaticMeshComponent" or
                "PCGBuildingStaticMeshComponent" or "PCGManagedISMComponent" or "SceneComponent" or
                "PointLightComponent" or "SpotLightComponent" or "DirectionalLightComponent" or "ProceduralMeshComponent";

            if (isSceneComp)
            {
                var actorObj = ResolveActorOwner(exp);
                var actorId = actorObj?.GetPathName() ?? exp.GetPathName();
                var actorName = actorObj?.Name ?? exp.Name;
                var actorClass = actorObj?.ExportType ?? exp.ExportType;
                actorCompCounts[actorId] = actorCompCounts.GetValueOrDefault(actorId) + 1;

                if (exp is UStaticMeshComponent || exp.ExportType is
                    "StaticMeshComponent" or "InstancedStaticMeshComponent" or "HierarchicalInstancedStaticMeshComponent" or
                    "PCGBuildingStaticMeshComponent")
                {
                    allRenderables.Add((exp, actorId, actorName, actorClass));
                    actorRenderCounts[actorId] = actorRenderCounts.GetValueOrDefault(actorId) + 1;
                }
            }
            else if (exp.Properties.Any(p => p.Name.Text == "RootComponent") ||
                     exp.ExportType.EndsWith("Actor", StringComparison.Ordinal) ||
                     exp.ExportType.EndsWith("_C", StringComparison.Ordinal))
            {
                actorExports.Add(exp);
            }
        }

        // Group renderables by slice [offset .. offset + limit)
        var pageRenderables = new List<WorldComponentNode>();
        var missingMeshRefs = 0;
        var slice = allRenderables.Skip(offset).Take(limit).ToList();

        foreach (var (exp, actorId, actorName, actorClass) in slice)
        {
            var local = GetLocalTransform(exp);
            var world = GetWorldTransform(exp);

            var smIdx = ReadPackageIndex(exp, "StaticMesh", tplCache);
            var smObjPath = Packages.ObjectPath(smIdx);
            string? meshId = null;
            if (smObjPath != null)
            {
                if (!meshCatalogMap.TryGetValue(smObjPath, out var meshRef))
                {
                    int? embeddedIdx = null;
                    if (exportIndexByPath.TryGetValue(smObjPath, out var emb) && exports[emb] is UStaticMesh)
                        embeddedIdx = emb;

                    var smFile = embeddedIdx == null ? packages.FilePath(smIdx) : filePath;
                    var state = embeddedIdx != null ? "readable" : packages.State(smObjPath) switch
                    {
                        PackageState.Readable => "readable",
                        PackageState.Locked => "locked",
                        _ => "notFound"
                    };
                    meshRef = new WorldMeshRef(smObjPath, smObjPath, smFile, embeddedIdx, state);
                    meshCatalogMap[smObjPath] = meshRef;
                }
                meshId = meshRef.MeshId;
                if (meshRef.State != "readable") missingMeshRefs++;
            }

            var overrides = ReadOverrideMaterials(exp, tplCache);
            var parentIdx = ReadPackageIndex(exp, "AttachParent", tplCache);
            var parentId = Packages.ObjectPath(parentIdx);

            float[]? instPacked = null;
            var instCount = 0;
            var truncatedInst = 0;
            if (exp is UInstancedStaticMeshComponent ism && ism.PerInstanceSMData is { Length: > 0 } perInst)
            {
                instCount = perInst.Length;
                totalInstances += instCount;
                var take = Math.Min(instCount, MaxInstancesPerComponent);
                truncatedInst = instCount - take;
                instPacked = new float[take * 10];
                for (var i = 0; i < take; i++)
                {
                    var td = perInst[i].TransformData;
                    var instWorld = ComposeUeTransform(world, td);
                    var pos3 = Coord.Position(instWorld.Translation);
                    var rot3 = Coord.Rotation(instWorld.Rotation);
                    var scl3 = Coord.Scale(instWorld.Scale3D);
                    var o = i * 10;
                    instPacked[o] = pos3[0]; instPacked[o + 1] = pos3[1]; instPacked[o + 2] = pos3[2];
                    instPacked[o + 3] = rot3[0]; instPacked[o + 4] = rot3[1]; instPacked[o + 5] = rot3[2]; instPacked[o + 6] = rot3[3];
                    instPacked[o + 7] = scl3[0]; instPacked[o + 8] = scl3[1]; instPacked[o + 9] = scl3[2];
                }
            }

            pageRenderables.Add(new WorldComponentNode(
                exp.GetPathName(),
                actorId,
                actorName,
                actorClass,
                exp.Name,
                exp.ExportType,
                parentId,
                Coord.Position(world.Translation),
                Coord.Rotation(world.Rotation),
                Coord.Scale(world.Scale3D),
                Coord.Position(local.Translation),
                Coord.Rotation(local.Rotation),
                Coord.Scale(local.Scale3D),
                meshId,
                overrides,
                instCount,
                truncatedInst,
                instPacked));
        }

        // Count instances on non-sliced items if quick, or report accurate count for all ISMs
        if (offset > 0 || offset + limit < allRenderables.Count)
        {
            totalInstances = 0;
            foreach (var (exp, _, _, _) in allRenderables)
                if (exp is UInstancedStaticMeshComponent ism && ism.PerInstanceSMData != null)
                    totalInstances += ism.PerInstanceSMData.Length;
        }

        // Build actor summary list (up to 1500 actors to keep JSON light)
        var actorSummaries = new List<WorldActorSummary>();
        var actorSeen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var act in actorExports.Take(1500))
        {
            var id = act.GetPathName();
            if (!actorSeen.Add(id)) continue;
            var rootIdx = ReadPackageIndex(act, "RootComponent", tplCache);
            var rootPath = Packages.ObjectPath(rootIdx);
            var tr = FTransform.Identity;
            if (rootPath != null && exportByPath.TryGetValue(rootPath, out var rootComp))
                tr = GetWorldTransform(rootComp);
            actorSummaries.Add(new WorldActorSummary(
                id,
                act.Name,
                act.ExportType,
                rootPath,
                Coord.Position(tr.Translation),
                Coord.Rotation(tr.Rotation),
                Coord.Scale(tr.Scale3D),
                actorCompCounts.GetValueOrDefault(id),
                actorRenderCounts.GetValueOrDefault(id)));
        }

        // Include any actors discovered only via sliced components
        foreach (var node in pageRenderables)
        {
            if (actorSeen.Add(node.ActorId))
            {
                actorSummaries.Add(new WorldActorSummary(
                    node.ActorId,
                    node.ActorName,
                    node.ActorClass,
                    null,
                    node.Position,
                    node.Rotation,
                    node.Scale,
                    actorCompCounts.GetValueOrDefault(node.ActorId, 1),
                    actorRenderCounts.GetValueOrDefault(node.ActorId, 1)));
            }
        }

        return new WorldScenePage(
            filePath,
            Path.GetFileNameWithoutExtension(filePath),
            gf.Size,
            hasFastGeo,
            exports.Length,
            actorSummaries.Count,
            allRenderables.Count,
            totalInstances,
            offset,
            limit,
            offset + limit < allRenderables.Count,
            missingMeshRefs,
            actorSummaries,
            pageRenderables,
            meshCatalogMap.Values.ToList());
    }

    public byte[]? ReadEmbeddedStaticMeshDmdl(string umapPath, int exportIndex)
    {
        var filePath = packages.FilePath(umapPath);
        if (filePath == null) return null;
        var file = packages.File(filePath);
        var pkg = packages.Load(filePath);
        if (pkg is not IoPackage io) return null;
        var exports = pkg.GetExports().ToArray();
        if (exportIndex < 0 || exportIndex >= exports.Length || exports[exportIndex] is not UStaticMesh sm)
            return null;

        var expEntry = io.ExportMap[exportIndex];
        var startOffset = (int)io.Summary.TotalHeaderSize + (int)expEntry.CookedSerialOffset;
        var bytes = file.Read();
        if (startOffset < 0 || startOffset + 24 >= bytes.Length) return null;

        var payloads = new Dictionary<string, byte[]?>();
        byte[]? Bulk(int index)
        {
            if (index < 0 || index >= io.BulkDataMap.Length) return null;
            var entry = io.BulkDataMap[index];
            if (entry.SerialSize == 0) return [];
            var ext = (entry.Flags & 0x800) != 0 ? ".uptnl" : (entry.Flags & 0x1000) != 0 ? ".m.ubulk" : ".ubulk";
            if (!payloads.TryGetValue(ext, out var data))
                payloads[ext] = data = packages.Provider.Files.TryGetValue(file.PathWithoutExtension + ext, out var f) ? f.Read() : null;
            if (data == null && ext == ".uptnl") return [];
            if (data == null || entry.SerialOffset + entry.SerialSize > (ulong)data.Length) return null;
            return data.AsSpan((int)entry.SerialOffset, (int)entry.SerialSize).ToArray();
        }

        var read = StaticMeshReader.Read(bytes, startOffset, Bulk, sm.StaticMaterials?.Length ?? 0);
        var infos = (sm.StaticMaterials ?? [])
            .Select((m, i) => materials.Read(m.MaterialInterface, m.MaterialSlotName?.Text ?? $"slot {i}"))
            .ToList();
        var used = read.Lods.SelectMany(l => l.Sections).Max(s => s.Material);
        while (infos.Count <= used) infos.Add(MaterialReader.Default($"slot {infos.Count}"));
        return new MeshData { Name = sm.Name, Kind = "static", Materials = infos, Lods = read.Lods }.ToDmdl();
    }

    private static UObject? ResolveActorOwner(UObject comp)
    {
        UObject? cur = comp.Outer?.Load();
        for (var i = 0; i < 6 && cur != null; i++)
        {
            if (cur.ExportType is not "Level" and not "World" and not "Package")
            {
                if (cur.Properties.Any(p => p.Name.Text == "RootComponent") ||
                    cur.ExportType.Contains("Actor", StringComparison.Ordinal) ||
                    cur.ExportType.EndsWith("_C", StringComparison.Ordinal))
                    return cur;
            }
            cur = cur.Outer?.Load();
        }
        return comp.Outer?.Load();
    }

    private List<string?>? ReadOverrideMaterials(UObject exp, Dictionary<string, UObject?> tplCache)
    {
        var tag = ReadTag(exp, "OverrideMaterials", tplCache);
        if (tag?.Tag?.GenericValue is not UScriptArray arr || arr.Properties.Count == 0) return null;
        var result = new List<string?>(arr.Properties.Count);
        foreach (var item in arr.Properties)
        {
            if (item?.GenericValue is FPackageIndex idx && !idx.IsNull)
                result.Add(packages.FilePath(idx) ?? Packages.ObjectPath(idx));
            else
                result.Add(null);
        }
        return result.Any(x => x != null) ? result : null;
    }

    private static FTransform ComposeUeTransform(FTransform parent, FTransform child)
    {
        var scaled = new FVector(
            parent.Scale3D.X * child.Translation.X,
            parent.Scale3D.Y * child.Translation.Y,
            parent.Scale3D.Z * child.Translation.Z);
        var rotatedPos = parent.Rotation.RotateVector(scaled);
        var translation = new FVector(
            parent.Translation.X + rotatedPos.X,
            parent.Translation.Y + rotatedPos.Y,
            parent.Translation.Z + rotatedPos.Z);
        var rotation = MultiplyFQuat(parent.Rotation, child.Rotation);
        rotation.Normalize();
        var scale = new FVector(
            parent.Scale3D.X * child.Scale3D.X,
            parent.Scale3D.Y * child.Scale3D.Y,
            parent.Scale3D.Z * child.Scale3D.Z);
        return new FTransform(rotation, translation, scale);
    }

    private static FQuat MultiplyFQuat(FQuat q1, FQuat q2) => new(
        q1.W * q2.X + q1.X * q2.W + q1.Y * q2.Z - q1.Z * q2.Y,
        q1.W * q2.Y - q1.X * q2.Z + q1.Y * q2.W + q1.Z * q2.X,
        q1.W * q2.Z + q1.X * q2.Y - q1.Y * q2.X + q1.Z * q2.W,
        q1.W * q2.W - q1.X * q2.X - q1.Y * q2.Y - q1.Z * q2.Z);

    private static FPackageIndex? ReadPackageIndex(UObject obj, string propName, Dictionary<string, UObject?> tplCache) =>
        ReadTag(obj, propName, tplCache)?.Tag?.GenericValue as FPackageIndex;

    private static FVector? ReadVector(UObject obj, string propName, Dictionary<string, UObject?> tplCache) =>
        ReadTag(obj, propName, tplCache)?.Tag?.GenericValue is FVector v ? v : null;

    private static FRotator? ReadRotator(UObject obj, string propName, Dictionary<string, UObject?> tplCache) =>
        ReadTag(obj, propName, tplCache)?.Tag?.GenericValue is FRotator r ? r : null;

    private static FPropertyTag? ReadTag(UObject obj, string propName, Dictionary<string, UObject?> tplCache)
    {
        var visited = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        UObject? cur = obj;
        for (var depth = 0; depth < 4 && cur != null; depth++)
        {
            if (!visited.Add(cur.GetPathName())) break;
            var hit = cur.Properties.FirstOrDefault(p => p.Name.Text == propName);
            if (hit != null) return hit;

            if (cur.Template == null) break;
            var tplPath = cur.Template.GetPathName();
            if (string.IsNullOrEmpty(tplPath)) break;
            if (!tplCache.TryGetValue(tplPath, out var next))
            {
                try { next = cur.Template.Load(); }
                catch { next = null; }
                tplCache[tplPath] = next;
            }
            cur = next;
        }
        return null;
    }
}

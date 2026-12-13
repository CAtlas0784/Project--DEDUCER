using System.Collections.Concurrent;
using CUE4Parse.FileProvider.Objects;
using CUE4Parse.UE4.Assets;
using CUE4Parse.UE4.Assets.Exports;
using CUE4Parse.UE4.Assets.Exports.Component.StaticMesh;
using CUE4Parse.UE4.Assets.Exports.StaticMesh;
using CUE4Parse.UE4.Assets.Objects;
using CUE4Parse.UE4.Objects.Core.Math;
using CUE4Parse.UE4.Objects.UObject;

namespace Deducer.Media;

public sealed record WorldMapItem(
    string Path,
    string Name,
    string Category,
    long SizeBytes,
    bool IsGenerated,
    string? ParentMapPath,
    int GeneratedCellCount,
    string ContainerName);

public sealed record WorldSpatialGridInfo(
    string Name,
    float CellSizeMeters,
    float LoadingRangeMeters);

public sealed record WorldStreamingCellInfo(
    string Id,
    string Name,
    string GridName,
    string? PackagePath,
    string State,
    bool IsHlod,
    int Priority,
    float[] Center,
    float[] Extent,
    float[] BoundsMin,
    float[] BoundsMax,
    /// <summary>Streaming distance (metres, XZ) of this cell's grid; 0 when the grid is unknown.</summary>
    float LoadingRange = 0f);

public sealed record WorldSublevelInfo(
    string Name,
    string? PackagePath,
    string State,
    string SourceKind,
    float[] Position,
    float[] Rotation,
    float[] Scale,
    /// <summary>Where the level's own content is, in the map's space; set for an open world's level instances.</summary>
    float[]? BoundsMin = null,
    float[]? BoundsMax = null);

public sealed record WorldOverview(
    string MapPath,
    string MapName,
    string Category,
    long FileBytes,
    string ContainerName,
    bool HasWorldPartition,
    bool HasFastGeoContainer,
    bool HasLandscape,
    int TotalExports,
    int PersistentActorCount,
    int PersistentRenderableCount,
    int TotalInstances,
    float[] BoundsMin,
    float[] BoundsMax,
    IReadOnlyList<WorldSpatialGridInfo> Grids,
    IReadOnlyList<WorldStreamingCellInfo> Cells,
    IReadOnlyList<WorldSublevelInfo> StreamingLevels,
    float[]? RecommendedFocus = null);

public sealed record WorldMeshRef(
    string MeshId,
    string? ObjectPath,
    string? FilePath,
    int? EmbeddedExportIndex,
    string State, // readable | locked | notFound
    string? ContainerName = null);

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
    float[]? InstanceTransforms, // packed 10 floats per instance: pos[3], quat[4], scale[3]
    string? SourceTag = null, // Persistent | FastGeo | Landscape | Instanced
    float[]? CustomPrimitiveData = null);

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
    IReadOnlyList<WorldMeshRef> MeshCatalog,
    string? ContainerName = null,
    IReadOnlyList<string>? Warnings = null);

/// <summary>
/// Parses .umap Levels, Actors, SceneComponents, StaticMeshComponents, InstancedStaticMeshComponents,
/// WorldPartition spatial cells, StreamingLevels, LevelInstances, and Silver Palace USPFastGeoContainer clusters
/// into 3D Three.js scene descriptors using actual VFS geometry.
/// </summary>
public sealed class WorldSceneReader(Packages packages, MaterialReader materials)
{
    public const long MaxPackageBytes = 512L * 1024 * 1024;
    private const int MaxInstancesPerComponent = 20_000;
    // The viewer streams 6 cells at once and pages each one in turn; fewer slots than that drop a cell while it is still paging.
    private const int MaxCachedScenes = 12;

    private sealed record CachedRenderableEntry(
        string Id,
        string ActorId,
        string ActorName,
        string ActorClass,
        string ComponentName,
        string ComponentClass,
        string? ParentComponentId,
        FTransform WorldTransform,
        FTransform LocalTransform,
        FPackageIndex? StaticMeshIndex,
        string? StaticMeshPathHint,
        IReadOnlyList<string?>? OverrideMaterials,
        IReadOnlyList<FTransform>? InstanceWorldTransforms,
        int TotalInstanceCount,
        string SourceTag,
        float[]? CustomPrimitiveData = null);

    private sealed record CachedWorldScene(
        string FilePath,
        string MapName,
        long FileBytes,
        string ContainerName,
        bool HasFastGeoContainer,
        int TotalExports,
        int TotalInstances,
        IReadOnlyList<WorldActorSummary> Actors,
        IReadOnlyList<CachedRenderableEntry> Renderables,
        IReadOnlyDictionary<string, int> ExportIndexByPath,
        IReadOnlyDictionary<string, UObject> EmbeddedStaticMeshes,
        IReadOnlyList<string> Warnings);

    private readonly object _cacheGate = new();
    private readonly LinkedList<string> _sceneLru = new();
    private readonly Dictionary<string, CachedWorldScene> _sceneCache = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, WorldOverview> _overviewCache = new(StringComparer.OrdinalIgnoreCase);
    // Packages being parsed now: others asking for the same one wait for that parse instead of starting their own.
    private readonly Dictionary<string, Lazy<CachedWorldScene>> _sceneBuilds = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, Lazy<WorldOverview>> _overviewBuilds = new(StringComparer.OrdinalIgnoreCase);

    public void ClearCache()
    {
        lock (_cacheGate)
        {
            _sceneLru.Clear();
            _sceneCache.Clear();
            _overviewCache.Clear();
            _sceneBuilds.Clear();
            _overviewBuilds.Clear();
        }
    }

    public IReadOnlyList<WorldMapItem> BuildMapCatalog()
    {
        var umaps = packages.Provider.Files.Values
            .Where(f => f.Extension.Equals("umap", StringComparison.OrdinalIgnoreCase))
            .OrderBy(f => f.Path, StringComparer.OrdinalIgnoreCase)
            .ToArray();

        var cellCounts = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
        foreach (var gf in umaps)
        {
            var genIdx = gf.Path.IndexOf("/_Generated_/", StringComparison.OrdinalIgnoreCase);
            if (genIdx > 0)
            {
                var prefix = gf.Path[..genIdx];
                var parentName = Path.GetFileName(prefix);
                var parentPath = $"{prefix}/{parentName}.umap";
                cellCounts[parentPath] = cellCounts.GetValueOrDefault(parentPath) + 1;
            }
        }

        var list = new List<WorldMapItem>(umaps.Length);
        foreach (var gf in umaps)
        {
            var isGen = gf.Path.Contains("/_Generated_/", StringComparison.OrdinalIgnoreCase);
            string? parent = null;
            if (isGen)
            {
                var genIdx = gf.Path.IndexOf("/_Generated_/", StringComparison.OrdinalIgnoreCase);
                if (genIdx > 0)
                {
                    var prefix = gf.Path[..genIdx];
                    parent = $"{prefix}/{Path.GetFileName(prefix)}.umap";
                }
            }

            var genCount = cellCounts.GetValueOrDefault(gf.Path, 0);
            var category = ClassifyMapCategory(gf.Path, isGen, genCount);
            list.Add(new WorldMapItem(
                gf.Path,
                Path.GetFileNameWithoutExtension(gf.Path),
                category,
                gf.Size,
                isGen,
                parent,
                genCount,
                gf is GameFile g ? ContainerNameOf(g) : ""));
        }

        return list
            .OrderBy(m => CategorySortOrder(m.Category))
            .ThenByDescending(m => m.GeneratedCellCount)
            .ThenBy(m => m.Path, StringComparer.OrdinalIgnoreCase)
            .ToArray();
    }

    public WorldOverview ReadOverview(string path)
    {
        var filePath = packages.FilePath(path)
            ?? throw new FileNotFoundException($"not in the opened archives: {path}");

        Lazy<WorldOverview>? build;
        lock (_cacheGate)
        {
            if (_overviewCache.TryGetValue(filePath, out var cachedOv))
                return cachedOv;
            if (!_overviewBuilds.TryGetValue(filePath, out build))
                _overviewBuilds[filePath] = build = new Lazy<WorldOverview>(() => BuildOverview(filePath));
        }

        try
        {
            var built = build.Value;
            lock (_cacheGate)
            {
                if (_overviewCache.Count >= 16) _overviewCache.Clear();
                _overviewCache[filePath] = built;
            }
            return built;
        }
        finally
        {
            // Also after a failure: a Lazy keeps its exception, and the next request must try again.
            // Only this build: after ClearCache another one may be registered under the same path.
            lock (_cacheGate)
                if (_overviewBuilds.TryGetValue(filePath, out var current) && current == build) _overviewBuilds.Remove(filePath);
        }
    }

    private WorldOverview BuildOverview(string filePath)
    {
        var gf = packages.File(filePath);
        if (gf.Size > MaxPackageBytes)
            throw new InvalidDataException($"Map package exceeds {MaxPackageBytes / (1024 * 1024)} MB safety limit ({gf.Size:N0} B).");

        var pkg = packages.Load(filePath);
        var exports = pkg.GetExports().ToArray();
        var exportByPath = new Dictionary<string, UObject>(StringComparer.OrdinalIgnoreCase);
        foreach (var e in exports)
            exportByPath[e.GetPathName()] = e;

        var tplCache = new Dictionary<string, UObject?>(StringComparer.OrdinalIgnoreCase);
        var grids = new List<WorldSpatialGridInfo>();
        var cellDataByPath = new Dictionary<string, (string GridName, int Priority, FVector Pos, float Extent, FBox Bounds)>(StringComparer.OrdinalIgnoreCase);
        var levelStreamingByPath = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        var cellExports = new List<UObject>();
        var sublevels = new List<WorldSublevelInfo>();
        var levelInstances = new List<(int Index, FTransform Transform)>();
        var hasWorldPartition = false;
        var hasFastGeo = false;
        var hasLandscape = false;
        var persistentActorCount = 0;
        var persistentRenderableCount = 0;

        float[] bMin = [float.MaxValue, float.MaxValue, float.MaxValue];
        float[] bMax = [float.MinValue, float.MinValue, float.MinValue];
        static bool IsSanePoint(float[] pt) =>
            pt.Length >= 3 &&
            float.IsFinite(pt[0]) && float.IsFinite(pt[1]) && float.IsFinite(pt[2]) &&
            Math.Abs(pt[0]) < 100_000f && Math.Abs(pt[1]) < 100_000f && Math.Abs(pt[2]) < 100_000f;

        void ExpandBounds(float[] pt)
        {
            if (!IsSanePoint(pt)) return;
            for (var k = 0; k < 3; k++)
            {
                bMin[k] = Math.Min(bMin[k], pt[k]);
                bMax[k] = Math.Max(bMax[k], pt[k]);
            }
        }

        foreach (var exp in exports)
        {
            if (exp.ExportType == "WorldPartition") hasWorldPartition = true;
            if (exp.ExportType.Contains("FastGeo", StringComparison.OrdinalIgnoreCase)) hasFastGeo = true;
            if (exp.ExportType is "Landscape" or "LandscapeStreamingProxy" or "LandscapeComponent") hasLandscape = true;

            if (exp.ExportType == "WorldPartitionRuntimeSpatialHash")
            {
                // UE5.4 cooks the grids as "StreamingGrids"; older builds used "RuntimeStreamingData".
                var gridsProp = exp.Properties.FirstOrDefault(p => p.Name.Text is "StreamingGrids" or "RuntimeStreamingData");
                if (gridsProp?.Tag?.GenericValue is UScriptArray arr)
                {
                    foreach (var entry in arr.Properties)
                    {
                        var st = entry?.GenericValue is FScriptStruct ss ? ss.StructType as FStructFallback : entry?.GenericValue as FStructFallback;
                        if (st == null) continue;
                        var gName = st.GetOrDefault<FName>("GridName").Text;
                        var cellSize = st.GetOrDefault("CellSize", 0) / 100f; // int32 in UE5.4
                        var loadRange = st.GetOrDefault("LoadingRange", 0f) / 100f;
                        if (!string.IsNullOrEmpty(gName))
                            grids.Add(new WorldSpatialGridInfo(gName, cellSize, loadRange));
                    }
                }
            }
            else if (exp.ExportType == "WorldPartitionRuntimeCellDataSpatialHash")
            {
                var pos = exp.GetOrDefault<FVector>("Position", FVector.ZeroVector);
                var extent = exp.GetOrDefault("Extent", 0f);
                var priority = exp.GetOrDefault("Priority", 0);
                var gridName = exp.GetOrDefault<FName>("GridName").Text;
                var bounds = exp.GetOrDefault<FBox>("ContentBounds", new FBox(pos - new FVector(extent), pos + new FVector(extent)));
                cellDataByPath[exp.GetPathName()] = (string.IsNullOrEmpty(gridName) ? "MainGrid" : gridName, priority, pos, extent, bounds);
            }
            else if (exp.ExportType == "WorldPartitionLevelStreamingDynamic")
            {
                var pkgLoad = exp.Properties.FirstOrDefault(p => p.Name.Text == "PackageNameToLoad")?.Tag?.GenericValue?.ToString();
                if (!string.IsNullOrEmpty(pkgLoad))
                    levelStreamingByPath[exp.GetPathName()] = pkgLoad;
            }
            else if (exp.ExportType is "WorldPartitionRuntimeLevelStreamingCell" or "WorldPartitionRuntimeCell")
            {
                cellExports.Add(exp);
            }
            else if (exp.ExportType is "LevelStreamingDynamic" or "LevelStreamingAlwaysLoaded" or "LevelStreamingKismet")
            {
                var worldAsset = ReadSoftObjectPath(exp, "WorldAsset");
                if (!string.IsNullOrEmpty(worldAsset))
                {
                    var tr = ReadTransform(exp, "LevelTransform") ?? FTransform.Identity;
                    var pkgFile = packages.FilePath(worldAsset);
                    var state = pkgFile != null ? "readable" : packages.State(worldAsset) == PackageState.Locked ? "locked" : "notFound";
                    sublevels.Add(new WorldSublevelInfo(
                        exp.Name,
                        pkgFile ?? worldAsset,
                        state,
                        "StreamingLevel",
                        Coord.Position(tr.Translation),
                        Coord.Rotation(tr.Rotation),
                        Coord.Scale(tr.Scale3D)));
                }
            }
            else if (exp.ExportType.Contains("LevelInstance", StringComparison.OrdinalIgnoreCase))
            {
                var worldAsset = ReadSoftObjectPath(exp, "CookedWorldAsset") ?? ReadSoftObjectPath(exp, "WorldAsset");
                if (!string.IsNullOrEmpty(worldAsset))
                {
                    var rootIdx = ReadPackageIndex(exp, "RootComponent", tplCache);
                    var rootPath = Packages.ObjectPath(rootIdx);
                    var tr = rootPath != null && exportByPath.TryGetValue(rootPath, out var rootObj)
                        ? GetWorldTransformFromMap(rootObj, exportByPath, tplCache)
                        : FTransform.Identity;
                    var pkgFile = packages.FilePath(worldAsset);
                    var state = pkgFile != null ? "readable" : packages.State(worldAsset) == PackageState.Locked ? "locked" : "notFound";
                    if (pkgFile != null) levelInstances.Add((sublevels.Count, tr));
                    sublevels.Add(new WorldSublevelInfo(
                        exp.Name,
                        pkgFile ?? worldAsset,
                        state,
                        "LevelInstance",
                        Coord.Position(tr.Translation),
                        Coord.Rotation(tr.Rotation),
                        Coord.Scale(tr.Scale3D)));
                }
            }
            else if (exp is UStaticMeshComponent || exp.ExportType is
                     "StaticMeshComponent" or "InstancedStaticMeshComponent" or "HierarchicalInstancedStaticMeshComponent" or
                     "PCGBuildingStaticMeshComponent" or "PCGManagedISMComponent")
            {
                persistentRenderableCount++;
                var loc = ReadVector(exp, "RelativeLocation", tplCache);
                if (loc.HasValue) ExpandBounds(Coord.Position(loc.Value));
            }
            else if (exp.Properties.Any(p => p.Name.Text == "RootComponent") || exp.ExportType.EndsWith("Actor", StringComparison.Ordinal))
            {
                persistentActorCount++;
            }
        }

        // An open world streams its level instances by place. The instance's own position is not enough: some sit at the
        // world origin with their content far from it.
        if (cellExports.Count > 0)
            foreach (var (index, transform) in levelInstances)
                if (LevelContentBounds(sublevels[index].PackagePath!, transform) is { } box)
                    sublevels[index] = sublevels[index] with { BoundsMin = box.Min, BoundsMax = box.Max };

        var gridRange = new Dictionary<string, float>(StringComparer.OrdinalIgnoreCase);
        foreach (var g in grids) gridRange.TryAdd(g.Name, g.LoadingRangeMeters);

        var cells = new List<WorldStreamingCellInfo>(cellExports.Count);
        foreach (var cell in cellExports)
        {
            var dataIdx = ReadPackageIndex(cell, "RuntimeCellData", tplCache);
            var dataPath = Packages.ObjectPath(dataIdx);
            var lsIdx = ReadPackageIndex(cell, "LevelStreaming", tplCache);
            var lsPath = Packages.ObjectPath(lsIdx);

            var pkgLoad = lsPath != null && levelStreamingByPath.TryGetValue(lsPath, out var lPath) ? lPath : null;
            var fileLoad = pkgLoad != null ? packages.FilePath(pkgLoad) : null;
            var state = fileLoad != null ? "readable" : pkgLoad != null && packages.State(pkgLoad) == PackageState.Locked ? "locked" : "notFound";

            var (gridName, priority, pos, ext, box) = dataPath != null && cellDataByPath.TryGetValue(dataPath, out var cd)
                ? cd
                : ("MainGrid", 0, FVector.ZeroVector, 0f, new FBox(FVector.ZeroVector, FVector.ZeroVector));

            var center3 = Coord.Position(pos);
            var extMeters = ext / 100f;
            var min3 = Coord.Position(box.Min);
            var max3 = Coord.Position(box.Max);
            // Coord.Position negates Y -> Z flip in Three.js if needed; normalize min/max per axis
            float[] normMin = [Math.Min(min3[0], max3[0]), Math.Min(min3[1], max3[1]), Math.Min(min3[2], max3[2])];
            float[] normMax = [Math.Max(min3[0], max3[0]), Math.Max(min3[1], max3[1]), Math.Max(min3[2], max3[2])];
            var isHlod = gridName.StartsWith("HLOD", StringComparison.OrdinalIgnoreCase) ||
                         cell.Name.Contains("HLOD", StringComparison.OrdinalIgnoreCase);

            if (!isHlod && state == "readable" && extMeters > 0f && extMeters < 50_000f && IsSanePoint(normMin) && IsSanePoint(normMax))
            {
                ExpandBounds(normMin);
                ExpandBounds(normMax);
            }

            cells.Add(new WorldStreamingCellInfo(
                cell.GetPathName(),
                cell.Name,
                gridName,
                fileLoad ?? pkgLoad,
                state,
                isHlod,
                priority,
                center3,
                [extMeters, extMeters, extMeters],
                normMin,
                normMax,
                gridRange.GetValueOrDefault(gridName)));
        }

        if (bMin[0] == float.MaxValue)
        {
            bMin = [-50f, -10f, -50f];
            bMax = [50f, 50f, 50f];
        }

        float[] recFocus;
        var validDetailCells = cells.Where(c => !c.IsHlod && c.State == "readable" && IsSanePoint(c.Center) &&
            (Math.Abs(c.Center[0]) > 1f || Math.Abs(c.Center[2]) > 1f)).ToArray();
        if (validDetailCells.Length > 0)
        {
            // Pick median cell location so Open World opens on an actual populated district instead of (0,0,0).
            var xs = validDetailCells.Select(c => c.Center[0]).Order().ToArray();
            var ys = validDetailCells.Select(c => c.Center[1]).Order().ToArray();
            var zs = validDetailCells.Select(c => c.Center[2]).Order().ToArray();
            var mid = validDetailCells.Length / 2;
            recFocus = [xs[mid], ys[mid], zs[mid]];
        }
        else
        {
            recFocus = [(bMin[0] + bMax[0]) * 0.5f, (bMin[1] + bMax[1]) * 0.5f, (bMin[2] + bMax[2]) * 0.5f];
        }

        var isGen = filePath.Contains("/_Generated_/", StringComparison.OrdinalIgnoreCase);
        var ov = new WorldOverview(
            filePath,
            Path.GetFileNameWithoutExtension(filePath),
            ClassifyMapCategory(filePath, isGen, cells.Count),
            gf.Size,
            ContainerNameOf(gf),
            hasWorldPartition || cells.Count > 0,
            hasFastGeo,
            hasLandscape,
            exports.Length,
            persistentActorCount,
            persistentRenderableCount,
            0,
            bMin,
            bMax,
            grids.DistinctBy(g => g.Name, StringComparer.OrdinalIgnoreCase).ToArray(),
            cells.OrderBy(c => c.IsHlod).ThenBy(c => c.Priority).ToArray(),
            sublevels,
            recFocus);
        return ov;
    }

    public WorldScenePage ReadPage(string path, int offset = 0, int limit = 250)
    {
        var filePath = packages.FilePath(path)
            ?? throw new FileNotFoundException($"not in the opened archives: {path}");
        var gf = packages.File(filePath);
        if (gf.Size > MaxPackageBytes)
            throw new InvalidDataException($"Map package exceeds {MaxPackageBytes / (1024 * 1024)} MB safety limit ({gf.Size:N0} B).");

        offset = Math.Max(0, offset);
        limit = Math.Clamp(limit, 1, 2000);

        var scene = GetOrBuildCachedScene(filePath, gf);
        var slice = scene.Renderables.Skip(offset).Take(limit).ToList();

        var meshCatalogMap = new Dictionary<string, WorldMeshRef>(StringComparer.OrdinalIgnoreCase);
        var pageRenderables = new List<WorldComponentNode>(slice.Count);
        var missingMeshRefs = 0;

        foreach (var entry in slice)
        {
            var smObjPath = entry.StaticMeshPathHint ?? Packages.ObjectPath(entry.StaticMeshIndex);
            string? meshId = null;
            if (smObjPath != null)
            {
                if (!meshCatalogMap.TryGetValue(smObjPath, out var meshRef))
                {
                    int? embeddedIdx = null;
                    if (smObjPath.StartsWith("landscape:", StringComparison.OrdinalIgnoreCase) &&
                        int.TryParse(smObjPath["landscape:".Length..], out var lIdx))
                    {
                        embeddedIdx = lIdx;
                    }
                    else if (scene.ExportIndexByPath.TryGetValue(smObjPath, out var emb) && scene.EmbeddedStaticMeshes.ContainsKey(smObjPath))
                        embeddedIdx = emb;

                    var smFile = embeddedIdx == null
                        ? (entry.StaticMeshIndex != null ? packages.FilePath(entry.StaticMeshIndex) : packages.FilePath(smObjPath))
                        : filePath;
                    var state = embeddedIdx != null ? "readable" : packages.State(smObjPath) switch
                    {
                        PackageState.Readable => "readable",
                        PackageState.Locked => "locked",
                        _ => "notFound"
                    };
                    string? containerName = null;
                    if (smFile != null && packages.Provider.Files.TryGetValue(smFile, out var smGf))
                        containerName = ContainerNameOf(smGf);
                    meshRef = new WorldMeshRef(smObjPath, smObjPath, smFile, embeddedIdx, state, containerName);
                    meshCatalogMap[smObjPath] = meshRef;
                }
                meshId = meshRef.MeshId;
                if (meshRef.State != "readable") missingMeshRefs++;
            }

            float[]? instPacked = null;
            var instCount = entry.TotalInstanceCount;
            var truncatedInst = 0;
            if (entry.InstanceWorldTransforms is { Count: > 0 } instList)
            {
                var take = Math.Min(instList.Count, MaxInstancesPerComponent);
                truncatedInst = instCount - take;
                instPacked = new float[take * 10];
                for (var i = 0; i < take; i++)
                {
                    var iw = instList[i];
                    var pos3 = Coord.Position(iw.Translation);
                    var rot3 = Coord.Rotation(iw.Rotation);
                    var scl3 = Coord.Scale(iw.Scale3D);
                    var o = i * 10;
                    instPacked[o] = pos3[0]; instPacked[o + 1] = pos3[1]; instPacked[o + 2] = pos3[2];
                    instPacked[o + 3] = rot3[0]; instPacked[o + 4] = rot3[1]; instPacked[o + 5] = rot3[2]; instPacked[o + 6] = rot3[3];
                    instPacked[o + 7] = scl3[0]; instPacked[o + 8] = scl3[1]; instPacked[o + 9] = scl3[2];
                }
            }

            pageRenderables.Add(new WorldComponentNode(
                entry.Id,
                entry.ActorId,
                entry.ActorName,
                entry.ActorClass,
                entry.ComponentName,
                entry.ComponentClass,
                entry.ParentComponentId,
                Coord.Position(entry.WorldTransform.Translation),
                Coord.Rotation(entry.WorldTransform.Rotation),
                Coord.Scale(entry.WorldTransform.Scale3D),
                Coord.Position(entry.LocalTransform.Translation),
                Coord.Rotation(entry.LocalTransform.Rotation),
                Coord.Scale(entry.LocalTransform.Scale3D),
                meshId,
                entry.OverrideMaterials,
                instCount,
                truncatedInst,
                instPacked,
                entry.SourceTag,
                entry.CustomPrimitiveData));
        }

        // Only emit actors relevant to this page (plus top-level actors on page 0) to keep JSON light
        var pageActorIds = pageRenderables.Select(r => r.ActorId).ToHashSet(StringComparer.OrdinalIgnoreCase);
        var actorsOut = offset == 0
            ? scene.Actors.Where((a, idx) => idx < 500 || pageActorIds.Contains(a.Id)).ToArray()
            : scene.Actors.Where(a => pageActorIds.Contains(a.Id)).ToArray();

        return new WorldScenePage(
            scene.FilePath,
            scene.MapName,
            scene.FileBytes,
            scene.HasFastGeoContainer,
            scene.TotalExports,
            scene.Actors.Count,
            scene.Renderables.Count,
            scene.TotalInstances,
            offset,
            limit,
            offset + limit < scene.Renderables.Count,
            missingMeshRefs,
            actorsOut,
            pageRenderables,
            meshCatalogMap.Values.ToList(),
            scene.ContainerName,
            scene.Warnings);
    }

    public IReadOnlyDictionary<string, MaterialInfo> ResolveMaterialsBatch(IEnumerable<string> paths)
    {
        var result = new Dictionary<string, MaterialInfo>(StringComparer.OrdinalIgnoreCase);
        foreach (var raw in paths.Where(p => !string.IsNullOrWhiteSpace(p)).Distinct(StringComparer.OrdinalIgnoreCase).Take(256))
        {
            try
            {
                var mat = packages.First<CUE4Parse.UE4.Assets.Exports.Material.UMaterialInterface>(raw);
                if (mat != null)
                    result[raw] = materials.Read(mat);
            }
            catch { /* keep unresolved material absent so client falls back gracefully */ }
        }
        return result;
    }

    private CachedWorldScene GetOrBuildCachedScene(string filePath, GameFile gf)
    {
        Lazy<CachedWorldScene>? build;
        lock (_cacheGate)
        {
            if (_sceneCache.TryGetValue(filePath, out var hit))
            {
                _sceneLru.Remove(filePath);
                _sceneLru.AddFirst(filePath);
                return hit;
            }
            if (!_sceneBuilds.TryGetValue(filePath, out build))
                _sceneBuilds[filePath] = build = new Lazy<CachedWorldScene>(() => BuildCachedScene(filePath, gf));
        }

        try
        {
            var built = build.Value;
            lock (_cacheGate)
            {
                if (_sceneCache.TryGetValue(filePath, out var existing))
                    return existing;
                _sceneCache[filePath] = built;
                _sceneLru.AddFirst(filePath);
                while (_sceneLru.Count > MaxCachedScenes)
                {
                    var tail = _sceneLru.Last!.Value;
                    _sceneLru.RemoveLast();
                    _sceneCache.Remove(tail);
                }
            }
            return built;
        }
        finally
        {
            // Also after a failure: a Lazy keeps its exception, and the next request must try again.
            // Only this build: after ClearCache another one may be registered under the same path.
            lock (_cacheGate)
                if (_sceneBuilds.TryGetValue(filePath, out var current) && current == build) _sceneBuilds.Remove(filePath);
        }
    }

    private CachedWorldScene BuildCachedScene(string filePath, GameFile gf)
    {
        var pkg = packages.Load(filePath);
        var exports = pkg.GetExports().ToArray();
        var exportByPath = new Dictionary<string, UObject>(StringComparer.OrdinalIgnoreCase);
        var exportIndexByPath = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
        var embeddedStaticMeshes = new Dictionary<string, UObject>(StringComparer.OrdinalIgnoreCase);

        for (var i = 0; i < exports.Length; i++)
        {
            var e = exports[i];
            var p = e.GetPathName();
            exportByPath[p] = e;
            exportIndexByPath[p] = i;
            if (e is UStaticMesh) embeddedStaticMeshes[p] = e;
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
                acc = ComposeUeTransform(acc, GetLocalTransform(chain[i]));
            worldCache[key] = acc;
            return acc;
        }

        var actorRenderCounts = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
        var actorCompCounts = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
        var renderables = new List<CachedRenderableEntry>();
        var actorExports = new List<UObject>();
        var warnings = new List<string>();
        var seenIds = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var hasFastGeo = false;
        var totalInstances = 0;

        for (var i = 0; i < exports.Length; i++)
        {
            var exp = exports[i];
            if (exp.ExportType is "World" or "Level" or "WorldSettings" or "Model" or "MetaData" or "BodySetup" or "NavigationSystemModuleConfig")
                continue;

            if (exp.ExportType.Contains("FastGeo", StringComparison.OrdinalIgnoreCase))
            {
                hasFastGeo = true;
                if (pkg is IoPackage ioPkg)
                {
                    var fg = SilverPalaceFastGeoReader.Read(ioPkg, gf, i);
                    warnings.AddRange(fg.Warnings);
                    foreach (var fgItem in fg.Components)
                    {
                        if (!fgItem.Visible) continue;
                        var smPath = Packages.ObjectPath(fgItem.StaticMesh);
                        if (string.IsNullOrEmpty(smPath) || fgItem.StaticMesh.IsNull) continue;
                        if (IsNonVisualMesh(smPath, fgItem.ComponentName)) continue;

                        var fgId = $"{exp.GetPathName()}:{fgItem.ClusterIndex}:{fgItem.ComponentIndex}:{fgItem.ComponentName}";
                        if (!seenIds.Add(fgId)) continue;

                        var actorId = string.IsNullOrWhiteSpace(fgItem.ActorName) ? exp.GetPathName() : $"FastGeo:{fgItem.ActorName}";
                        var actorName = string.IsNullOrWhiteSpace(fgItem.ActorName) ? fgItem.ClusterName : fgItem.ActorName;
                        actorCompCounts[actorId] = actorCompCounts.GetValueOrDefault(actorId) + 1;
                        actorRenderCounts[actorId] = actorRenderCounts.GetValueOrDefault(actorId) + 1;

                        var overrides = fgItem.OverrideMaterials.Length == 0
                            ? null
                            : fgItem.OverrideMaterials.Select(m => m.IsNull ? null : (packages.FilePath(m) ?? Packages.ObjectPath(m))).ToArray();
                        if (overrides != null && overrides.All(x => x == null)) overrides = null;

                        FTransform[]? instWorld = null;
                        var instCount = 0;
                        if (fgItem.InstanceTransforms.Count > 0)
                        {
                            instCount = fgItem.InstanceTransforms.Count;
                            totalInstances += instCount;
                            // Verify whether InstanceTransforms are relative to fgItem.WorldTransform by comparing with WorldBoundsOrigin.
                            var first = fgItem.InstanceTransforms[0];
                            var composed0 = ComposeUeTransform(fgItem.WorldTransform, first);
                            var useComposed = DistSq(composed0.Translation, fgItem.WorldBoundsOrigin) <= DistSq(first.Translation, fgItem.WorldBoundsOrigin);
                            instWorld = new FTransform[instCount];
                            for (var k = 0; k < instCount; k++)
                                instWorld[k] = useComposed
                                    ? ComposeUeTransform(fgItem.WorldTransform, fgItem.InstanceTransforms[k])
                                    : fgItem.InstanceTransforms[k];
                        }

                        renderables.Add(new CachedRenderableEntry(
                            fgId,
                            actorId,
                            actorName,
                            "SPFastGeoContainer",
                            fgItem.ComponentName,
                            instCount > 0 ? "FastGeoInstancedStaticMeshComponent" : "FastGeoStaticMeshComponent",
                            null,
                            fgItem.WorldTransform,
                            fgItem.LocalTransform,
                            fgItem.StaticMesh,
                            smPath,
                            overrides,
                            instWorld,
                            instCount,
                            "FastGeo",
                            fgItem.CustomPrimitiveData));
                    }
                }
                continue;
            }

            if (exp.ExportType.Equals("LandscapeComponent", StringComparison.OrdinalIgnoreCase))
            {
                var id = exp.GetPathName();
                if (!seenIds.Add(id)) continue;
                var actorObj = ResolveActorOwner(exp);
                var actorId = actorObj?.GetPathName() ?? id;
                var actorName = actorObj?.Name ?? exp.Name;
                var actorClass = actorObj?.ExportType ?? "Landscape";
                actorCompCounts[actorId] = actorCompCounts.GetValueOrDefault(actorId) + 1;
                actorRenderCounts[actorId] = actorRenderCounts.GetValueOrDefault(actorId) + 1;
                var local = GetLocalTransform(exp);
                var world = GetWorldTransform(exp);
                renderables.Add(new CachedRenderableEntry(
                    id, actorId, actorName, actorClass, exp.Name, exp.ExportType,
                    Packages.ObjectPath(ReadPackageIndex(exp, "AttachParent", tplCache)),
                    world, local, null, $"landscape:{i}", null, null, 0, "Landscape"));
                continue;
            }

            var isSceneComp = exp is UStaticMeshComponent || exp.ExportType is
                "StaticMeshComponent" or "InstancedStaticMeshComponent" or "HierarchicalInstancedStaticMeshComponent" or
                "FoliageInstancedStaticMeshComponent" or "PCGBuildingStaticMeshComponent" or "PCGManagedISMComponent" or
                "SceneComponent" or "PointLightComponent" or "SpotLightComponent" or "DirectionalLightComponent" or "ProceduralMeshComponent";

            if (isSceneComp)
            {
                var actorObj = ResolveActorOwner(exp);
                var actorId = actorObj?.GetPathName() ?? exp.GetPathName();
                var actorName = actorObj?.Name ?? exp.Name;
                var actorClass = actorObj?.ExportType ?? exp.ExportType;
                actorCompCounts[actorId] = actorCompCounts.GetValueOrDefault(actorId) + 1;

                if (exp is UStaticMeshComponent || exp.ExportType is
                    "StaticMeshComponent" or "InstancedStaticMeshComponent" or "HierarchicalInstancedStaticMeshComponent" or
                    "FoliageInstancedStaticMeshComponent" or "PCGBuildingStaticMeshComponent" or "PCGManagedISMComponent")
                {
                    var id = exp.GetPathName();
                    if (!seenIds.Add(id)) continue;

                    var smIdx = ReadPackageIndex(exp, "StaticMesh", tplCache);
                    var smPath = Packages.ObjectPath(smIdx);
                    if (IsNonVisualMesh(smPath, exp.Name)) continue;
                    var local = GetLocalTransform(exp);
                    var world = GetWorldTransform(exp);
                    var overrides = ReadOverrideMaterials(exp, tplCache);
                    var parentIdx = ReadPackageIndex(exp, "AttachParent", tplCache);
                    var parentId = Packages.ObjectPath(parentIdx);

                    FTransform[]? instWorld = null;
                    var instCount = 0;
                    if (exp is UInstancedStaticMeshComponent ism && ism.PerInstanceSMData is { Length: > 0 } perInst)
                    {
                        instCount = perInst.Length;
                        totalInstances += instCount;
                        instWorld = new FTransform[instCount];
                        for (var k = 0; k < instCount; k++)
                            instWorld[k] = ComposeUeTransform(world, perInst[k].TransformData);
                    }

                    var cpd = ReadCustomPrimitiveData(exp, tplCache);

                    actorRenderCounts[actorId] = actorRenderCounts.GetValueOrDefault(actorId) + 1;
                    renderables.Add(new CachedRenderableEntry(
                        id,
                        actorId,
                        actorName,
                        actorClass,
                        exp.Name,
                        exp.ExportType,
                        parentId,
                        world,
                        local,
                        smIdx,
                        smPath,
                        overrides,
                        instWorld,
                        instCount,
                        instCount > 0 ? "Instanced" : "Persistent",
                        cpd));
                }
            }
            else if (exp.Properties.Any(p => p.Name.Text == "RootComponent") ||
                     exp.ExportType.EndsWith("Actor", StringComparison.Ordinal) ||
                     exp.ExportType.EndsWith("_C", StringComparison.Ordinal))
            {
                actorExports.Add(exp);
            }
        }

        var actorSummaries = new List<WorldActorSummary>();
        var actorSeen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var act in actorExports.Take(4000))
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

        foreach (var r in renderables)
        {
            if (actorSeen.Add(r.ActorId))
            {
                actorSummaries.Add(new WorldActorSummary(
                    r.ActorId,
                    r.ActorName,
                    r.ActorClass,
                    null,
                    Coord.Position(r.WorldTransform.Translation),
                    Coord.Rotation(r.WorldTransform.Rotation),
                    Coord.Scale(r.WorldTransform.Scale3D),
                    actorCompCounts.GetValueOrDefault(r.ActorId, 1),
                    actorRenderCounts.GetValueOrDefault(r.ActorId, 1)));
            }
        }

        return new CachedWorldScene(
            filePath,
            Path.GetFileNameWithoutExtension(filePath),
            gf.Size,
            ContainerNameOf(gf),
            hasFastGeo,
            exports.Length,
            totalInstances,
            actorSummaries,
            renderables,
            exportIndexByPath,
            embeddedStaticMeshes,
            warnings.Distinct().Take(20).ToArray());
    }

    public byte[]? ReadEmbeddedStaticMeshDmdl(string umapPath, int exportIndex) =>
        ReadEmbeddedStaticMesh(umapPath, exportIndex)?.ToDmdl();

    public MeshData? ReadEmbeddedStaticMesh(string umapPath, int exportIndex)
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
        if (read.Lods.Count == 0) return null;
        var infos = (sm.StaticMaterials ?? [])
            .Select((m, i) => materials.Read(m.MaterialInterface, m.MaterialSlotName?.Text ?? $"slot {i}"))
            .ToList();
        var used = read.Lods.SelectMany(l => l.Sections).Select(s => s.Material).DefaultIfEmpty(0).Max();
        while (infos.Count <= used) infos.Add(MaterialReader.Default($"slot {infos.Count}"));
        return new MeshData { Name = sm.Name, Kind = "static", Materials = infos, Lods = read.Lods, ScreenSize = read.ScreenSize, MinLod = StaticMeshReader.MinLod(sm) };
    }

    private static string ClassifyMapCategory(string path, bool isGenerated, int generatedCellCount)
    {
        if (isGenerated) return "Generated / Streaming Content";
        if (path.Contains("/SP_OW_Main/SP_OW_Main.umap", StringComparison.OrdinalIgnoreCase) || generatedCellCount >= 100)
            return "Open World";
        if (path.Contains("/CharacterCreation/", StringComparison.OrdinalIgnoreCase) ||
            path.Contains("/CharacterShow/", StringComparison.OrdinalIgnoreCase) ||
            path.Contains("CharShow", StringComparison.OrdinalIgnoreCase))
            return "Character Environments";
        if (path.Contains("/GaCha/", StringComparison.OrdinalIgnoreCase) ||
            path.Contains("/Event/", StringComparison.OrdinalIgnoreCase) ||
            path.Contains("Activity", StringComparison.OrdinalIgnoreCase))
            return "Event Maps";
        if (path.Contains("/MindPalace/", StringComparison.OrdinalIgnoreCase) ||
            path.Contains("_Int", StringComparison.OrdinalIgnoreCase) ||
            path.Contains("Interior", StringComparison.OrdinalIgnoreCase) ||
            path.Contains("Indoor", StringComparison.OrdinalIgnoreCase))
            return "Interiors";
        if (path.Contains("Dungeon", StringComparison.OrdinalIgnoreCase) ||
            path.Contains("/Ultimate/", StringComparison.OrdinalIgnoreCase) ||
            path.Contains("Boss", StringComparison.OrdinalIgnoreCase) ||
            path.Contains("Arena", StringComparison.OrdinalIgnoreCase))
            return "Dungeons";
        if (path.Contains("/SeqRes/", StringComparison.OrdinalIgnoreCase) ||
            path.Contains("/LevelSequenceRes/", StringComparison.OrdinalIgnoreCase) ||
            path.Contains("_ANIMap", StringComparison.OrdinalIgnoreCase))
            return "Sequence Sets";
        if (path.Contains("/Maps/", StringComparison.OrdinalIgnoreCase) ||
            path.Contains("/EnvRes/", StringComparison.OrdinalIgnoreCase) ||
            path.Contains("/ArtRes/LD/", StringComparison.OrdinalIgnoreCase))
            return "Regions";
        return "Other Maps";
    }

    private static int CategorySortOrder(string category) => category switch
    {
        "Open World" => 0,
        "Regions" => 1,
        "Dungeons" => 2,
        "Interiors" => 3,
        "Event Maps" => 4,
        "Character Environments" => 5,
        "Sequence Sets" => 6,
        "Other Maps" => 7,
        _ => 8,
    };

    /// <summary>
    /// Gameplay-only geometry that the game never draws: trigger volumes, collision proxies and engine basic shapes
    /// (used as blocking volumes / editor helpers). Drawing them buries the real city under boxes.
    /// </summary>
    internal static bool IsNonVisualMesh(string? meshPath, string? componentName)
    {
        if (string.Equals(componentName, "MeshCollisionComponent", StringComparison.OrdinalIgnoreCase)) return true;
        if (string.IsNullOrEmpty(meshPath)) return false;
        return meshPath.StartsWith("/Engine/BasicShapes/", StringComparison.OrdinalIgnoreCase) ||
               meshPath.Contains("/Trigger/", StringComparison.OrdinalIgnoreCase) ||
               meshPath.Contains("_Trigger_", StringComparison.OrdinalIgnoreCase) ||
               meshPath.Contains("/Collision/", StringComparison.OrdinalIgnoreCase) ||
               meshPath.Contains("/BlockMeshes/", StringComparison.OrdinalIgnoreCase) ||
               meshPath.Contains("/OpenWorld_Test/", StringComparison.OrdinalIgnoreCase) ||
               meshPath.Contains("SM_Ring01", StringComparison.OrdinalIgnoreCase);
    }

    private static string ContainerNameOf(GameFile gf)
    {
        var vfs = (gf as CUE4Parse.UE4.VirtualFileSystem.VfsEntry)?.Vfs;
        return vfs?.Name ?? "";
    }

    private static double DistSq(FVector a, FVector b)
    {
        double dx = a.X - b.X, dy = a.Y - b.Y, dz = a.Z - b.Z;
        return dx * dx + dy * dy + dz * dz;
    }

    /// <summary>Box around the placed components of a level, moved by the level's transform; null when it has none.</summary>
    private (float[] Min, float[] Max)? LevelContentBounds(string filePath, FTransform level)
    {
        try
        {
            if (packages.File(filePath).Size > MaxPackageBytes) return null;
            var exports = packages.Load(filePath).GetExports().ToArray();
            var exportByPath = new Dictionary<string, UObject>(StringComparer.OrdinalIgnoreCase);
            foreach (var e in exports) exportByPath[e.GetPathName()] = e;
            var tplCache = new Dictionary<string, UObject?>(StringComparer.OrdinalIgnoreCase);
            float[]? min = null, max = null;
            foreach (var e in exports)
            {
                // Only an explicit location: a component without one would count as the level's origin.
                if (!e.Properties.Any(p => p.Name.Text == "RelativeLocation")) continue;
                var point = Coord.Position(ComposeUeTransform(level, GetWorldTransformFromMap(e, exportByPath, tplCache)).Translation);
                if (!point.All(v => float.IsFinite(v) && Math.Abs(v) < 100_000f)) continue;
                min ??= [.. point];
                max ??= [.. point];
                for (var k = 0; k < 3; k++)
                {
                    min[k] = Math.Min(min[k], point[k]);
                    max[k] = Math.Max(max[k], point[k]);
                }
            }
            return min != null && max != null ? (min, max) : null;
        }
        catch (Exception)
        {
            // Unknown bounds: the viewer falls back to the instance's position, and reports the level when it loads it.
            return null;
        }
    }

    private FTransform GetWorldTransformFromMap(UObject comp, Dictionary<string, UObject> exportByPath, Dictionary<string, UObject?> tplCache)
    {
        var chain = new List<UObject>();
        var visiting = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        UObject? cur = comp;
        for (var depth = 0; depth < 16 && cur != null; depth++)
        {
            if (!visiting.Add(cur.GetPathName())) break;
            chain.Add(cur);
            var parentPath = Packages.ObjectPath(ReadPackageIndex(cur, "AttachParent", tplCache));
            cur = parentPath != null && exportByPath.TryGetValue(parentPath, out var p) ? p : null;
        }
        var acc = FTransform.Identity;
        for (var i = chain.Count - 1; i >= 0; i--)
        {
            var c = chain[i];
            var loc = ReadVector(c, "RelativeLocation", tplCache) ?? FVector.ZeroVector;
            var rot = ReadRotator(c, "RelativeRotation", tplCache)?.Quaternion() ?? FQuat.Identity;
            var scl = ReadVector(c, "RelativeScale3D", tplCache) ?? new FVector(1f, 1f, 1f);
            acc = ComposeUeTransform(acc, new FTransform(rot, loc, scl));
        }
        return acc;
    }

    private static string? ReadSoftObjectPath(UObject obj, string propName)
    {
        var tag = obj.Properties.FirstOrDefault(p => p.Name.Text == propName)?.Tag?.GenericValue;
        return tag switch
        {
            FSoftObjectPath soft when !soft.AssetPathName.IsNone => soft.AssetPathName.Text,
            FPackageIndex idx when !idx.IsNull => Packages.ObjectPath(idx),
            _ => tag?.ToString() is { Length: > 0 } s && s != "None" ? s : null,
        };
    }

    private static FTransform? ReadTransform(UObject obj, string propName)
    {
        var gv = obj.Properties.FirstOrDefault(p => p.Name.Text == propName)?.Tag?.GenericValue;
        return gv switch
        {
            FTransform t => t,
            FScriptStruct { StructType: FTransform st } => st,
            FScriptStruct { StructType: FStructFallback fb } => new FTransform(
                fb.GetOrDefault<FQuat>("Rotation", FQuat.Identity),
                fb.GetOrDefault<FVector>("Translation", FVector.ZeroVector),
                fb.GetOrDefault<FVector>("Scale3D", new FVector(1f, 1f, 1f))),
            _ => null,
        };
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

    private static float[]? ReadCustomPrimitiveData(UObject exp, Dictionary<string, UObject?> tplCache)
    {
        try
        {
            var tag = ReadTag(exp, "DefaultCustomPrimitiveData", tplCache) ?? ReadTag(exp, "CustomPrimitiveData", tplCache);
            if (tag?.Tag?.GenericValue is not FScriptStruct { StructType: FStructFallback fb }) return null;
            var arr = fb.Properties.FirstOrDefault(p => p.Name.Text == "Data")?.Tag?.GenericValue as UScriptArray;
            if (arr == null || arr.Properties.Count == 0) return null;
            var list = new List<float>(Math.Min(arr.Properties.Count, 16));
            foreach (var item in arr.Properties.Take(16))
            {
                if (item?.GenericValue is float f && float.IsFinite(f)) list.Add(f);
            }
            return list.Count > 0 ? list.ToArray() : null;
        }
        catch { return null; }
    }

    private static FPackageIndex? ReadPackageIndex(UObject obj, string propName, Dictionary<string, UObject?> tplCache) =>
        ReadTag(obj, propName, tplCache)?.Tag?.GenericValue as FPackageIndex;

    private static FVector? ReadVector(UObject obj, string propName, Dictionary<string, UObject?> tplCache) =>
        ReadTag(obj, propName, tplCache)?.Tag?.GenericValue switch
        {
            FVector v => v,
            FScriptStruct { StructType: FVector sv } => sv,
            _ => null,
        };

    private static FRotator? ReadRotator(UObject obj, string propName, Dictionary<string, UObject?> tplCache) =>
        ReadTag(obj, propName, tplCache)?.Tag?.GenericValue switch
        {
            FRotator r => r,
            FScriptStruct { StructType: FRotator sr } => sr,
            _ => null,
        };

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

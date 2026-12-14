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
    float LoadingRange = 0f,
    /// <summary>World Partition data layers of the cell (short asset names, e.g. Sky_Light_Day); null or empty when it has none.</summary>
    IReadOnlyList<string>? DataLayers = null,
    /// <summary>False when every data layer of the cell that the map lists is off at the start (see <see cref="WorldDataLayerInfo.Active"/>); true for a cell without layers.</summary>
    bool DataLayerActive = true);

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
    float[]? BoundsMax = null,
    /// <summary>Data layers of a level instance actor (short asset names); null or empty when it has none.</summary>
    IReadOnlyList<string>? DataLayers = null,
    /// <summary>False when every data layer of the level instance that the map lists is off at the start.</summary>
    bool DataLayerActive = true);

/// <summary>
/// One World Partition data layer of the map (a <c>DataLayerInstance</c> of its <c>WorldDataLayers</c> actor).
/// <see cref="Active"/> is what the viewer loads: the initial runtime state, except the game's own time-of-day and weather
/// layers, which the game switches at run time (see <see cref="Reason"/>).
/// </summary>
public sealed record WorldDataLayerInfo(
    string Name,
    string InstanceName,
    string? AssetPath,
    /// <summary>Runtime | Editor (an editor layer has no effect in the game).</summary>
    string Type,
    /// <summary>Activated | Loaded | Unloaded.</summary>
    string InitialState,
    /// <summary>True when the map itself stores the initial state; false when it was absent and the engine default (Unloaded) is assumed.</summary>
    bool StateFromData,
    bool Active,
    string Reason);

/// <summary>One persistent map in the level index: its streaming list, bounds and whether it is World Partition.</summary>
public sealed record WorldLevelIndexEntry(
    string Path,
    string Name,
    string Category,
    long Bytes,
    bool WorldPartition,
    bool HasLandscape,
    int GeneratedCells,
    int Cells,
    int CellsUnreadable,
    int SublevelsListed,
    int SublevelsReadable,
    float[] BoundsMin,
    float[] BoundsMax,
    IReadOnlyList<string> Sublevels,
    string? Error = null);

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
    float[]? RecommendedFocus = null,
    /// <summary>The map's data layers with their initial state; empty for a map without data layers.</summary>
    IReadOnlyList<WorldDataLayerInfo>? DataLayers = null);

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
    IReadOnlyList<string>? Warnings = null,
    /// <summary>Data layers (short asset names) of the actors on this page, by actor id; only actors that have some.</summary>
    IReadOnlyDictionary<string, string[]>? ActorDataLayers = null);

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
        IReadOnlyList<string> Warnings,
        IReadOnlyDictionary<string, string[]> ActorDataLayers);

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

    /// <summary>
    /// Every persistent map (not the generated cells) with its streaming list, bounds and World Partition flag, for the viewer's
    /// level picker. Built from <see cref="ReadOverview"/>; a map that cannot be read is listed with its error.
    /// </summary>
    public IReadOnlyList<WorldLevelIndexEntry> BuildLevelIndex()
    {
        var list = new List<WorldLevelIndexEntry>();
        foreach (var m in BuildMapCatalog().Where(m => !m.IsGenerated))
        {
            try
            {
                var o = ReadOverview(m.Path);
                list.Add(new WorldLevelIndexEntry(m.Path, m.Name, m.Category, m.SizeBytes, o.HasWorldPartition, o.HasLandscape, m.GeneratedCellCount,
                    o.Cells.Count, o.Cells.Count(c => c.State != "readable"), o.StreamingLevels.Count, o.StreamingLevels.Count(x => x.State == "readable"),
                    o.BoundsMin, o.BoundsMax, o.StreamingLevels.Select(x => x.PackagePath ?? x.Name).Take(200).ToArray()));
            }
            catch (Exception e)
            {
                list.Add(new WorldLevelIndexEntry(m.Path, m.Name, m.Category, m.SizeBytes, false, false, m.GeneratedCellCount, 0, 0, 0, 0, [], [], [], e.Message));
            }
        }
        return list;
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
        var dataLayerInstances = new List<UObject>();
        var worldDataLayerActors = new List<UObject>();
        var sublevelLayerNames = new Dictionary<int, List<string>>();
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
            else if (exp.ExportType.StartsWith("DataLayerInstance", StringComparison.Ordinal))
            {
                dataLayerInstances.Add(exp);
            }
            else if (exp.ExportType.EndsWith("WorldDataLayers", StringComparison.Ordinal))
            {
                worldDataLayerActors.Add(exp);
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
                    if (ReadLayerNames(exp) is { Count: > 0 } liLayers) sublevelLayerNames[sublevels.Count] = liLayers;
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

        // Data layers: the map's own list with the state each starts in, then what that makes of each cell and level instance.
        var dataLayers = BuildDataLayers(dataLayerInstances, worldDataLayerActors);
        var layerLookup = new Dictionary<string, WorldDataLayerInfo>(StringComparer.OrdinalIgnoreCase);
        foreach (var dl in dataLayers)
        {
            layerLookup.TryAdd(dl.Name, dl);
            layerLookup.TryAdd(dl.InstanceName, dl);
        }
        foreach (var (index, names) in sublevelLayerNames)
        {
            var (shortNames, active) = ResolveLayers(names, layerLookup);
            sublevels[index] = sublevels[index] with { DataLayers = shortNames, DataLayerActive = active };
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
            var cellLayerNames = ReadLayerNames(cell);
            if (dataPath != null && exportByPath.TryGetValue(dataPath, out var cellDataObj))
                cellLayerNames.AddRange(ReadLayerNames(cellDataObj));
            var (cellLayers, cellLayerActive) = ResolveLayers(cellLayerNames, layerLookup, IsLayerLogicAnd(cell));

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
                gridRange.GetValueOrDefault(gridName),
                cellLayers,
                cellLayerActive));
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
            recFocus,
            dataLayers);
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
            scene.Warnings,
            PageActorLayers(scene, pageRenderables));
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
        var actorLayers = new Dictionary<string, string[]>(StringComparer.OrdinalIgnoreCase);
        var actorLayersSeen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var hasFastGeo = false;
        var totalInstances = 0;

        // The actor's data layers (short asset names), read once per actor.
        void NoteActorLayers(string actorId, UObject? actorObj)
        {
            if (actorObj == null || !actorLayersSeen.Add(actorId)) return;
            var names = ReadLayerNames(actorObj);
            if (names.Count > 0)
                actorLayers[actorId] = names.Select(ShortLayerName).Where(n => n.Length > 0).Distinct(StringComparer.OrdinalIgnoreCase).ToArray();
        }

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
                NoteActorLayers(actorId, actorObj);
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

            var skeletal = IsSkeletalMeshComponent(exp);
            var isSceneComp = exp is UStaticMeshComponent || skeletal || IsOtherStaticMeshComponent(exp) || exp.ExportType is
                "StaticMeshComponent" or "InstancedStaticMeshComponent" or "HierarchicalInstancedStaticMeshComponent" or
                "FoliageInstancedStaticMeshComponent" or "PCGBuildingStaticMeshComponent" or "PCGManagedISMComponent" or
                "SceneComponent" or "PointLightComponent" or "SpotLightComponent" or "DirectionalLightComponent" or "ProceduralMeshComponent";

            if (isSceneComp)
            {
                var actorObj = ResolveActorOwner(exp);
                var actorId = actorObj?.GetPathName() ?? exp.GetPathName();
                var actorName = actorObj?.Name ?? exp.Name;
                var actorClass = actorObj?.ExportType ?? exp.ExportType;
                NoteActorLayers(actorId, actorObj);
                actorCompCounts[actorId] = actorCompCounts.GetValueOrDefault(actorId) + 1;

                if (exp is UStaticMeshComponent || skeletal || IsOtherStaticMeshComponent(exp) || exp.ExportType is
                    "StaticMeshComponent" or "InstancedStaticMeshComponent" or "HierarchicalInstancedStaticMeshComponent" or
                    "FoliageInstancedStaticMeshComponent" or "PCGBuildingStaticMeshComponent" or "PCGManagedISMComponent")
                {
                    var id = exp.GetPathName();
                    if (!seenIds.Add(id)) continue;
                    // An instanced component of a class the parser does not type has its instances in a property it did not read:
                    // one mesh at the component's origin would be wrong, so it is left out and counted.
                    if (exp is not UInstancedStaticMeshComponent && exp.ExportType.EndsWith("ISMComponent", StringComparison.Ordinal))
                    {
                        warnings.Add($"{exp.ExportType} {exp.Name}: instances not read, not drawn");
                        continue;
                    }

                    // A skeletal mesh is drawn in its reference pose through the same model route as a static mesh.
                    var smIdx = skeletal
                        ? ReadPackageIndex(exp, "SkeletalMesh", tplCache) ?? ReadPackageIndex(exp, "SkinnedAsset", tplCache)
                        : ReadPackageIndex(exp, "StaticMesh", tplCache);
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
            warnings.Distinct().Take(20).ToArray(),
            actorLayers);
    }

    /// <summary>A skeletal mesh placed in a map (an NPC, a creature, a prop with bones).</summary>
    public static bool IsSkeletalMeshComponent(UObject exp) =>
        exp.ExportType is "SkeletalMeshComponent" or "SkinnedMeshComponent" && exp.Properties.Any(p => p.Name.Text is "SkeletalMesh" or "SkinnedAsset");

    /// <summary>
    /// A mesh component of a class the lists above do not name (water, road snapshots, interior proxies): by its class name
    /// ending and a <c>StaticMesh</c> property, so new game classes of the same kind need no list entry.
    /// </summary>
    public static bool IsOtherStaticMeshComponent(UObject exp) =>
        (exp.ExportType.EndsWith("StaticMeshComponent", StringComparison.Ordinal) || exp.ExportType.EndsWith("ISMComponent", StringComparison.Ordinal)
         || exp.ExportType.EndsWith("SMComponent", StringComparison.Ordinal) || exp.ExportType.EndsWith("ProxyMeshComponent", StringComparison.Ordinal))
        && exp.Properties.Any(p => p.Name.Text == "StaticMesh");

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

    // ---- World Partition data layers -------------------------------------------------------------------------------

    /// <summary>
    /// Layers the game itself switches by time of day and weather (L18). Per prefix, the layer named here is the one on at the
    /// game's default time and weather (the default row of c_maptimesubleveltoddata: time 2 = noon, weather 1 = sunny).
    /// </summary>
    private static readonly (string Prefix, string DefaultSuffix)[] GameDefaultLayers =
    [
        ("Sky_World_", "Noon"),
        ("Sky_Light_", "Day"),
        ("Weather_", "NoRain"),
    ];

    private sealed class LayerDraft
    {
        public string Name = "";
        public string InstanceName = "";
        public string? InstancePath;
        public string? ParentPath;
        public string? AssetPath;
        public string Type = "Runtime";
        public string State = "Unloaded";
        public bool StateFromData;
        public bool Active;
        public string Reason = "";
    }

    private static int LayerStateRank(string state) => state switch { "Activated" => 2, "Loaded" => 1, _ => 0 };

    /// <summary>`/Game/Maps/X/DataLayers/Sky_Light_Day.Sky_Light_Day` (or an object name, or a quoted path) to `Sky_Light_Day`.</summary>
    internal static string ShortLayerName(string raw)
    {
        var s = raw.Trim();
        var q = s.IndexOf('\'');
        if (q >= 0)
        {
            var e = s.LastIndexOf('\'');
            s = e > q ? s[(q + 1)..e] : s[(q + 1)..];
        }
        s = s.Trim('"', '\'');
        var slash = s.LastIndexOf('/');
        if (slash >= 0) s = s[(slash + 1)..];
        var dot = s.LastIndexOf('.');
        if (dot >= 0) s = s[(dot + 1)..];
        return s;
    }

    private static string NormalizeLayerState(string? raw)
    {
        if (string.IsNullOrWhiteSpace(raw)) return "";
        // Unloaded before Loaded: "Unloaded" contains "loaded".
        if (raw.Contains("Unloaded", StringComparison.OrdinalIgnoreCase) || raw == "0") return "Unloaded";
        if (raw.Contains("Activated", StringComparison.OrdinalIgnoreCase) || raw == "2") return "Activated";
        if (raw.Contains("Loaded", StringComparison.OrdinalIgnoreCase) || raw == "1") return "Loaded";
        return "";
    }

    private static string NormalizeLayerType(string? raw)
    {
        if (string.IsNullOrWhiteSpace(raw)) return "";
        if (raw.Contains("Editor", StringComparison.OrdinalIgnoreCase) || raw == "1") return "Editor";
        if (raw.Contains("Runtime", StringComparison.OrdinalIgnoreCase) || raw == "0") return "Runtime";
        return "";
    }

    /// <summary>Names inside a property value: name arrays, object pointers, soft paths, and structs holding one of those.</summary>
    private static void CollectNames(object? value, List<string> into, int depth)
    {
        if (value == null || depth > 4) return;
        switch (value)
        {
            case UScriptArray arr:
                foreach (var item in arr.Properties) CollectNames(item?.GenericValue, into, depth + 1);
                break;
            case FName n:
                if (!n.IsNone && !string.IsNullOrEmpty(n.Text)) into.Add(n.Text);
                break;
            case FPackageIndex idx:
                if (Packages.ObjectPath(idx) is { Length: > 0 } path) into.Add(path);
                break;
            case FSoftObjectPath soft:
                if (!soft.AssetPathName.IsNone) into.Add(soft.AssetPathName.Text);
                break;
            case FScriptStruct { StructType: FStructFallback fb }:
                CollectStructNames(fb, into, depth);
                break;
            case FStructFallback fb2:
                CollectStructNames(fb2, into, depth);
                break;
        }
    }

    private static void CollectStructNames(FStructFallback fb, List<string> into, int depth)
    {
        // An FActorDataLayer holds the layer's name; a streaming cell's FDataLayerInstanceNames holds an array "DataLayers" of
        // instance names (DataLayer_<guid>). Anything else in a struct (a hash, a counter, bIsFirstDataLayerExternal) is not a name.
        foreach (var p in fb.Properties)
            if (p.Name.Text is "Name" or "DataLayerAsset" or "DataLayerInstanceName" or "DataLayers")
                CollectNames(p.Tag?.GenericValue, into, depth + 1);
    }

    /// <summary>Data layers an actor or a streaming cell names (DataLayerAssets, DataLayers, RuntimeDataLayers ...), as read, not yet shortened.</summary>
    private static List<string> ReadLayerNames(UObject obj)
    {
        var names = new List<string>();
        try
        {
            foreach (var p in obj.Properties)
            {
                var n = p.Name.Text;
                if (!n.Contains("DataLayer", StringComparison.OrdinalIgnoreCase)) continue;
                // DataLayersLogicOperatorOverride is the cell's And/Or rule (see IsLayerLogicAnd), not a layer.
                if (n.Contains("LogicOperator", StringComparison.OrdinalIgnoreCase)) continue;
                CollectNames(p.Tag?.GenericValue, names, 0);
            }
        }
        catch (Exception)
        {
            // An unreadable property list means no layers read for this object; the object then counts as having none.
        }
        return names;
    }

    /// <summary>
    /// True when a streaming cell's DataLayersLogicOperatorOverride is And: the cell loads only while every one of its layers
    /// is on. Otherwise Or, the engine default (SP_OW_Main's WorldPartition stores no DataLayersLogicOperator of its own).
    /// </summary>
    private static bool IsLayerLogicAnd(UObject obj)
    {
        try
        {
            var raw = obj.Properties.FirstOrDefault(p => p.Name.Text == "DataLayersLogicOperatorOverride")?.Tag?.GenericValue?.ToString();
            return raw != null && (raw.EndsWith("::And", StringComparison.OrdinalIgnoreCase) || raw.Equals("And", StringComparison.OrdinalIgnoreCase));
        }
        catch (Exception)
        {
            return false;
        }
    }

    private string? ReadLayerAssetType(string assetObjectPath)
    {
        try
        {
            var file = packages.FilePath(assetObjectPath);
            if (file == null) return null;
            var asset = packages.Load(file).GetExports().FirstOrDefault(e => e.ExportType.StartsWith("DataLayerAsset", StringComparison.Ordinal));
            var raw = asset?.Properties.FirstOrDefault(p => p.Name.Text == "DataLayerType")?.Tag?.GenericValue?.ToString();
            var t = NormalizeLayerType(raw);
            // The asset exists but stores no type: the engine default for an asset is Runtime.
            return asset != null ? (t.Length > 0 ? t : "Runtime") : null;
        }
        catch (Exception)
        {
            return null;
        }
    }

    /// <summary>
    /// The map's data layers: each DataLayerInstance of its WorldDataLayers actor with the state it starts in
    /// (InitialRuntimeState; the Initial*DataLayerNames lists of the actor refine it). A layer whose state is not stored starts
    /// Unloaded, the engine default. Then the game's own time-of-day and weather layers (<see cref="GameDefaultLayers"/>) are
    /// set to the game's default when the map's states do not name exactly one of a group, and a layer under an off parent is off.
    /// </summary>
    private List<WorldDataLayerInfo> BuildDataLayers(IReadOnlyList<UObject> instances, IReadOnlyList<UObject> worldDataLayers)
    {
        var drafts = new List<LayerDraft>();
        LayerDraft? Find(string shortName) =>
            drafts.FirstOrDefault(d => d.Name.Equals(shortName, StringComparison.OrdinalIgnoreCase) ||
                                       d.InstanceName.Equals(shortName, StringComparison.OrdinalIgnoreCase));

        foreach (var inst in instances)
        {
            var assets = new List<string>();
            CollectNames(inst.Properties.FirstOrDefault(p => p.Name.Text == "DataLayerAsset")?.Tag?.GenericValue, assets, 0);
            var assetPath = assets.FirstOrDefault();
            var stateRaw = inst.Properties.FirstOrDefault(p => p.Name.Text == "InitialRuntimeState")?.Tag?.GenericValue?.ToString();
            var state = NormalizeLayerState(stateRaw);
            var parent = inst.Properties.FirstOrDefault(p => p.Name.Text == "Parent")?.Tag?.GenericValue as FPackageIndex;
            var type = NormalizeLayerType(inst.Properties.FirstOrDefault(p => p.Name.Text == "DataLayerType")?.Tag?.GenericValue?.ToString());
            if (type.Length == 0 && assetPath != null) type = ReadLayerAssetType(assetPath) ?? "";
            drafts.Add(new LayerDraft
            {
                Name = ShortLayerName(string.IsNullOrEmpty(assetPath) ? inst.Name : assetPath),
                InstanceName = inst.Name,
                InstancePath = inst.GetPathName(),
                ParentPath = Packages.ObjectPath(parent),
                AssetPath = assetPath,
                Type = type.Length > 0 ? type : "Runtime",
                State = state.Length > 0 ? state : "Unloaded",
                StateFromData = state.Length > 0,
            });
        }

        // The WorldDataLayers actor also lists the layers that start Loaded or Activated; older cooks only have these lists.
        foreach (var wdl in worldDataLayers)
        {
            foreach (var p in wdl.Properties)
            {
                var pn = p.Name.Text;
                if (!pn.Contains("Initial", StringComparison.OrdinalIgnoreCase) || !pn.Contains("DataLayer", StringComparison.OrdinalIgnoreCase)) continue;
                var listed = pn.Contains("Active", StringComparison.OrdinalIgnoreCase) ? "Activated"
                    : pn.Contains("Loaded", StringComparison.OrdinalIgnoreCase) ? "Loaded" : null;
                if (listed == null) continue;
                var names = new List<string>();
                CollectNames(p.Tag?.GenericValue, names, 0);
                foreach (var raw in names)
                {
                    var shortName = ShortLayerName(raw);
                    if (shortName.Length == 0) continue;
                    var d = Find(shortName);
                    if (d == null)
                    {
                        drafts.Add(new LayerDraft { Name = shortName, InstanceName = shortName, AssetPath = raw.Contains('/') ? raw : null, State = listed, StateFromData = true });
                    }
                    else if (!d.StateFromData || LayerStateRank(listed) > LayerStateRank(d.State))
                    {
                        d.State = listed;
                        d.StateFromData = true;
                    }
                }
            }
        }

        // No layer stores a state: either every one starts Unloaded (the default, not written) or the instances could not be read.
        // The two cannot be told apart here, so nothing is hidden on their account (only the time-of-day groups below).
        var anyStateStored = drafts.Any(d => d.StateFromData);
        foreach (var d in drafts)
        {
            d.Active = d.Type == "Editor" || d.State == "Activated" || !anyStateStored;
            d.Reason = d.Type == "Editor" ? "editor layer, no effect in the game"
                : d.StateFromData ? $"initial state {d.State}"
                : anyStateStored ? "initial state not stored in the map: engine default Unloaded"
                : "no layer of this map stores an initial state: not hidden";
        }

        foreach (var (prefix, suffix) in GameDefaultLayers)
        {
            var members = drafts.Where(d => d.Type != "Editor" && d.Name.Length > prefix.Length &&
                                            d.Name.StartsWith(prefix, StringComparison.OrdinalIgnoreCase)).ToList();
            var chosen = members.FirstOrDefault(d => d.Name.Equals(prefix + suffix, StringComparison.OrdinalIgnoreCase));
            if (chosen == null) continue;
            // The map's own states name exactly one layer of the group: keep them.
            if (members.Count(d => d.State == "Activated") == 1) continue;
            foreach (var d in members)
            {
                var isDefault = ReferenceEquals(d, chosen);
                d.Active = isDefault;
                d.Reason = isDefault
                    ? $"the game's default for {prefix}* ({suffix}: noon, sunny); the map's initial states do not name exactly one of the group"
                    : $"not the game's default for {prefix}* ({suffix}); the game switches it at run time";
            }
        }

        // A layer under an off parent is off.
        var byPath = drafts.Where(d => d.InstancePath != null).GroupBy(d => d.InstancePath!, StringComparer.OrdinalIgnoreCase)
            .ToDictionary(g => g.Key, g => g.First(), StringComparer.OrdinalIgnoreCase);
        var effective = drafts.ToDictionary(d => d, d =>
        {
            var cur = d;
            for (var depth = 0; depth < 8 && cur.ParentPath != null && byPath.TryGetValue(cur.ParentPath, out var par); depth++)
            {
                if (!par.Active) return par.Name;
                cur = par;
            }
            return null;
        });

        return drafts.Select(d => new WorldDataLayerInfo(
            d.Name,
            d.InstanceName,
            d.AssetPath,
            d.Type,
            d.State,
            d.StateFromData,
            d.Active && effective[d] == null,
            effective[d] is { } off && d.Active ? $"{d.Reason}; its parent layer {off} is off" : d.Reason))
            .OrderBy(i => i.Name, StringComparer.OrdinalIgnoreCase)
            .ToList();
    }

    /// <summary>
    /// Short names of the layers an object names, and whether it is drawn: yes when it names none, or none that the map lists,
    /// or at least one that is active (an actor in several layers is there while any of them is). With <paramref name="all"/>
    /// (a cell whose DataLayersLogicOperatorOverride is And) every listed layer must be active. A streaming cell names its
    /// layers by instance (DataLayer_&lt;guid&gt;); those listed by the map are returned by their asset name (Sky_Light_Day).
    /// </summary>
    private static (string[] Names, bool Active) ResolveLayers(IEnumerable<string> raw, Dictionary<string, WorldDataLayerInfo> lookup, bool all = false)
    {
        var shortNames = raw.Select(ShortLayerName).Where(n => n.Length > 0).ToArray();
        var known = shortNames.Select(n => lookup.GetValueOrDefault(n)).Where(i => i != null).Select(i => i!).Distinct().ToList();
        var names = shortNames.Select(n => lookup.GetValueOrDefault(n)?.Name ?? n).Distinct(StringComparer.OrdinalIgnoreCase).ToArray();
        return (names, known.Count == 0 || (all ? known.All(i => i.Active) : known.Any(i => i.Active)));
    }

    private static IReadOnlyDictionary<string, string[]>? PageActorLayers(CachedWorldScene scene, List<WorldComponentNode> page)
    {
        if (scene.ActorDataLayers.Count == 0) return null;
        var result = new Dictionary<string, string[]>(StringComparer.OrdinalIgnoreCase);
        foreach (var r in page)
            if (scene.ActorDataLayers.TryGetValue(r.ActorId, out var layers)) result[r.ActorId] = layers;
        return result.Count > 0 ? result : null;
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

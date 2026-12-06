using Deducer.Core.Engine;
using Deducer.Media.Engine;

namespace Deducer.Media;

public sealed record WorldRegionRequest(
    string MapPath,
    float[]? RegionCenterMeters = null,
    float HalfExtentMeters = 64f,
    int MaxCells = 6,
    int MaxNodes = 600,
    bool IncludePersistent = true,
    int RingCount = 0,
    float RingStepMeters = 64f,
    bool IncludeLandscape = true,
    int? MaxCellsPerRing = null,
    int? MaxNodesPerRing = null);

public sealed record MissingDependencyEntry(
    string Kind,
    string ReferencePath,
    string SourcePackagePath,
    string SourceActorId,
    string Reason,
    string Category = "Unclassified");

public sealed record WorldRegionDiagnostics(
    string MapPath,
    float[] RegionCenter,
    float HalfExtentMeters,
    int CellsInBounds,
    int CellsLoaded,
    IReadOnlyList<string> SelectedCellPaths,
    int TotalActors,
    int TotalRenderables,
    int UniqueMeshes,
    int ResolvedMeshes,
    int TotalInstances,
    int UnresolvedMeshesTotal,
    int UnresolvedLocked,
    int UnresolvedNotFound,
    int UnresolvedNoMesh,
    int UnresolvedZeroInstances,
    int ResolvedMaterials,
    int UnresolvedMaterials,
    IReadOnlyList<string> UnresolvedPaths,
    IReadOnlyList<string> Warnings,
    int RingsProcessed = 1,
    IReadOnlyList<int>? CellsPerRing = null,
    int SkippedEmptyCells = 0,
    int UnloadedInBoundsCells = 0,
    int LandscapeComponentsLoaded = 0,
    int DuplicateActorsSkipped = 0,
    int DuplicateInstancesSkipped = 0,
    IReadOnlyList<MissingDependencyEntry>? MissingDependencies = null,
    IReadOnlyList<int>? NodesPerRing = null,
    IReadOnlyList<int>? InstancesPerRing = null,
    int EmbeddedGroundAndRoadMeshesLoaded = 0,
    IReadOnlyDictionary<string, int>? MissingDependencySummary = null);

public sealed record WorldRegionResult(
    NormalizedSceneGraph Scene,
    WorldRegionDiagnostics Diagnostics);

/// <summary>
/// Builds a spatially bounded World Partition region with explicit instancing and missing-reference diagnostics.
/// </summary>
public static class WorldRegionBuilder
{
    public static WorldRegionResult Build(
        WorldSceneReader worldReader,
        UnrealAssetAdapter adapter,
        string? bundleDir,
        WorldRegionRequest request,
        CancellationToken ct = default)
    {
        if (!string.IsNullOrWhiteSpace(bundleDir))
            Directory.CreateDirectory(bundleDir);

        var overview = worldReader.ReadOverview(request.MapPath);
        var center = request.RegionCenterMeters is { Length: >= 3 } rc
            ? rc
            : (overview.RecommendedFocus is { Length: >= 3 } rf ? rf : [0f, 0f, 0f]);

        var half = Math.Max(16f, request.HalfExtentMeters);
        var ringCount = Math.Clamp(request.RingCount, 0, 4);
        var ringStep = Math.Max(16f, request.RingStepMeters);
        var maxRadius = half + ringCount * ringStep;

        static float CellDistanceChebyshev(WorldStreamingCellInfo c, float[] ctr)
        {
            if (c.Center.Length < 3) return float.MaxValue;
            return Math.Max(Math.Abs(c.Center[0] - ctr[0]), Math.Abs(c.Center[2] - ctr[2]));
        }

        static bool CellOverlapsRadius(WorldStreamingCellInfo c, float[] ctr, float radius)
        {
            if (CellDistanceChebyshev(c, ctr) <= radius) return true;
            if (c.BoundsMin.Length >= 3 && c.BoundsMax.Length >= 3)
            {
                return c.BoundsMax[0] >= ctr[0] - radius && c.BoundsMin[0] <= ctr[0] + radius &&
                       c.BoundsMax[2] >= ctr[2] - radius && c.BoundsMin[2] <= ctr[2] + radius;
            }
            return false;
        }

        // Select non-HLOD, non-ProbeGI readable cells within or overlapping [center ± maxRadius]
        var inBounds = overview.Cells
            .Where(c => !c.IsHlod && c.State == "readable" && !string.IsNullOrWhiteSpace(c.PackagePath) && c.Center.Length >= 3)
            .Where(c => !c.GridName.Contains("ProbeGI", StringComparison.OrdinalIgnoreCase))
            .Where(c => CellOverlapsRadius(c, center, maxRadius))
            .OrderBy(c =>
            {
                var dx = c.Center[0] - center[0];
                var dz = c.Center[2] - center[2];
                return dx * dx + dz * dz;
            })
            .ThenBy(c => c.GridName.Contains("Main", StringComparison.OrdinalIgnoreCase) ? 0
                : c.GridName.Contains("Middle", StringComparison.OrdinalIgnoreCase) ? 1 : 2)
            .ToArray();

        var selectedCellPaths = new List<string>();
        var nodes = new List<NormalizedSceneNode>();
        var geometries = new Dictionary<string, NormalizedGeometryRef>(StringComparer.OrdinalIgnoreCase);
        var matList = new Dictionary<string, NormalizedMaterial>(StringComparer.OrdinalIgnoreCase);
        var texList = new Dictionary<string, NormalizedTextureRef>(StringComparer.OrdinalIgnoreCase);
        var warnings = new List<string>();
        var unresolvedPaths = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var missingDeps = new List<MissingDependencyEntry>();
        var seenCellPaths = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var seenActors = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var seenInstances = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        int totalActors = 0, totalRenderables = 0, totalInstances = 0;
        int unresolvedLocked = 0, unresolvedNotFound = 0, unresolvedNoMesh = 0, unresolvedZeroInstances = 0;
        int cellsLoaded = 0, skippedEmptyCells = 0, landscapeLoaded = 0, dupActors = 0, dupInstances = 0, embeddedGroundRoadLoaded = 0;
        var missingDepCounts = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);

        void RecordMissing(string kind, string refPath, string srcPkg, string srcActor, string reason, string category)
        {
            missingDepCounts[category] = missingDepCounts.GetValueOrDefault(category) + 1;
            missingDeps.Add(new MissingDependencyEntry(kind, refPath, srcPkg, srcActor, reason, category));
        }

        static string ClassifyNotFoundCategory(string path) =>
            path.Contains("/PCGToolLibrary/", StringComparison.OrdinalIgnoreCase) ||
            path.Contains("/Engine/Editor", StringComparison.OrdinalIgnoreCase)
                ? "EditorOnly"
                : "MissingAsset";

        float[]? regMin = null;
        float[]? regMax = null;

        void ExpandBounds(float[] p)
        {
            if (p.Length < 3) return;
            if (regMin == null || regMax == null)
            {
                regMin = [p[0], p[1], p[2]];
                regMax = [p[0], p[1], p[2]];
                return;
            }
            for (var i = 0; i < 3; i++)
            {
                if (p[i] < regMin[i]) regMin[i] = p[i];
                if (p[i] > regMax[i]) regMax[i] = p[i];
            }
        }

        (int NodesAdded, int InstancesAdded) IngestMap(string mapPath, bool filterByBounds, int maxNodesThisCall)
        {
            var limit = Math.Min(request.MaxNodes - nodes.Count, maxNodesThisCall);
            if (limit <= 0) return (0, 0);
            var addedNodes = 0;
            var addedInstances = 0;
            var page = worldReader.ReadPage(mapPath, 0, Math.Min(600, limit));
            totalActors += page.TotalActors;
            if (page.Warnings != null) warnings.AddRange(page.Warnings);

            var meshById = page.MeshCatalog.ToDictionary(m => m.MeshId, StringComparer.OrdinalIgnoreCase);
            foreach (var r in page.Renderables)
            {
                if (nodes.Count >= request.MaxNodes || addedNodes >= limit) break;
                ct.ThrowIfCancellationRequested();

                if (r.SourceTag == "Landscape" && !request.IncludeLandscape)
                    continue;

                if (filterByBounds && r.SourceTag != "Landscape")
                {
                    if (Math.Abs(r.Position[0] - center[0]) > maxRadius * 1.5f ||
                        Math.Abs(r.Position[2] - center[2]) > maxRadius * 1.5f)
                        continue;
                }

                if (!seenActors.Add($"{page.MapPath}::{r.Id}"))
                {
                    dupActors++;
                    continue;
                }

                totalRenderables++;

                if (string.IsNullOrWhiteSpace(r.MeshId))
                {
                    unresolvedNoMesh++;
                    RecordMissing("Mesh", "(empty)", page.MapPath, r.Id, "Empty MeshId on renderable component", "EmptyMeshRef");
                    continue;
                }

                if (!meshById.TryGetValue(r.MeshId, out var mRef))
                {
                    unresolvedNotFound++;
                    unresolvedPaths.Add(r.MeshId);
                    RecordMissing("Mesh", r.MeshId, page.MapPath, r.Id, "MeshId absent from page MeshCatalog", "MissingAsset");
                    continue;
                }

                if (mRef.State == "locked")
                {
                    unresolvedLocked++;
                    var lp = mRef.FilePath ?? mRef.ObjectPath ?? r.MeshId;
                    unresolvedPaths.Add(lp);
                    RecordMissing("Mesh", lp, page.MapPath, r.Id, "Source container is AES-locked", "AesLocked");
                    continue;
                }
                if (mRef.State != "readable")
                {
                    unresolvedNotFound++;
                    var np = mRef.FilePath ?? mRef.ObjectPath ?? r.MeshId;
                    unresolvedPaths.Add(np);
                    RecordMissing("Mesh", np, page.MapPath, r.Id, $"Mesh state is {mRef.State}", ClassifyNotFoundCategory(np));
                    continue;
                }

                var geomKey = mRef.EmbeddedExportIndex.HasValue ? $"{page.MapPath}::{r.MeshId}" : r.MeshId;
                if (!geometries.ContainsKey(geomKey))
                {
                    var glbRel = adapter.ExportWorldMeshGlb(
                        mRef.FilePath, page.MapPath, mRef.EmbeddedExportIndex, geomKey, bundleDir, matList, texList, out var meshMeta);
                    if (glbRel == null)
                    {
                        unresolvedNotFound++;
                        var fp = mRef.FilePath ?? mRef.ObjectPath ?? r.MeshId;
                        unresolvedPaths.Add(fp);
                        var cat = mRef.EmbeddedExportIndex.HasValue ? "EmbeddedExportFailed" : ClassifyNotFoundCategory(fp);
                        RecordMissing("Mesh", fp, page.MapPath, r.Id, "ExportWorldMeshGlb returned null", cat);
                        continue;
                    }
                    geometries[geomKey] = new NormalizedGeometryRef(
                        geomKey,
                        Path.GetFileNameWithoutExtension(mRef.ObjectPath ?? r.MeshId),
                        r.SourceTag == "Landscape" ? "landscape" : "static",
                        meshMeta.Vertices,
                        meshMeta.Triangles,
                        meshMeta.Lods,
                        meshMeta.BoundsMin,
                        meshMeta.BoundsMax,
                        glbRel,
                        new AssetProvenance(GameEngineKind.Unreal, null, mRef.ContainerName, mRef.FilePath, mRef.ObjectPath, r.ComponentClass, mRef.State));

                    if (mRef.EmbeddedExportIndex.HasValue && (r.SourceTag == "Landscape" ||
                        r.ComponentName.Contains("Street", StringComparison.OrdinalIgnoreCase) ||
                        r.ComponentName.Contains("Sidewalk", StringComparison.OrdinalIgnoreCase) ||
                        r.ComponentName.Contains("Ground", StringComparison.OrdinalIgnoreCase) ||
                        r.ComponentName.Contains("Road", StringComparison.OrdinalIgnoreCase) ||
                        r.ComponentName.Contains("Terrain", StringComparison.OrdinalIgnoreCase)))
                    {
                        embeddedGroundRoadLoaded++;
                    }
                }

                List<NormalizedTransform>? instTransforms = null;
                var nodeInstCount = 0;
                if (r.InstanceCount > 0)
                {
                    if (r.InstanceTransforms is { Length: >= 10 })
                    {
                        var take = r.InstanceTransforms.Length / 10;
                        instTransforms = new List<NormalizedTransform>(take);
                        for (var i = 0; i < take; i++)
                        {
                            var o = i * 10;
                            var ipos = new[] { r.InstanceTransforms[o], r.InstanceTransforms[o + 1], r.InstanceTransforms[o + 2] };
                            var ikey = $"{geomKey}|{MathF.Round(ipos[0], 2)}|{MathF.Round(ipos[1], 2)}|{MathF.Round(ipos[2], 2)}";
                            if (!seenInstances.Add(ikey))
                            {
                                dupInstances++;
                                continue;
                            }
                            ExpandBounds(ipos);
                            instTransforms.Add(new NormalizedTransform(
                                ipos,
                                [r.InstanceTransforms[o + 3], r.InstanceTransforms[o + 4], r.InstanceTransforms[o + 5], r.InstanceTransforms[o + 6]],
                                [r.InstanceTransforms[o + 7], r.InstanceTransforms[o + 8], r.InstanceTransforms[o + 9]]));
                        }
                        nodeInstCount = instTransforms.Count;
                    }
                    else
                    {
                        unresolvedZeroInstances++;
                    }
                }
                else
                {
                    ExpandBounds(r.Position);
                    nodeInstCount = 1;
                }
                totalInstances += nodeInstCount;
                addedInstances += nodeInstCount;

                Dictionary<string, object?>? nodeExt = null;
                if (r.CustomPrimitiveData is { Length: > 0 })
                {
                    nodeExt = new Dictionary<string, object?> { ["customPrimitiveData"] = r.CustomPrimitiveData };
                }

                nodes.Add(new NormalizedSceneNode(
                    r.Id,
                    r.ComponentName,
                    r.ActorClass,
                    r.ComponentClass,
                    r.SourceTag ?? "Persistent",
                    r.ParentComponentId,
                    new NormalizedTransform(r.Position, r.Rotation, r.Scale),
                    geomKey,
                    r.OverrideMaterials,
                    r.InstanceCount,
                    instTransforms,
                    new AssetProvenance(GameEngineKind.Unreal, null, page.ContainerName, page.MapPath, r.Id, r.ComponentClass),
                    nodeExt));
                if (r.SourceTag == "Landscape") landscapeLoaded++;
                addedNodes++;
            }
            return (addedNodes, addedInstances);
        }

        if (request.IncludePersistent)
        {
            var shouldFilterPersistent = request.RegionCenterMeters != null || overview.Cells.Count > 0;
            try { IngestMap(request.MapPath, filterByBounds: shouldFilterPersistent, Math.Min(250, request.MaxNodes)); }
            catch (Exception ex) { warnings.Add($"Persistent map {request.MapPath}: {ex.Message}"); }
        }

        var targetCells = Math.Max(1, request.MaxCells);
        var cellsPerRing = new int[ringCount + 1];
        var nodesPerRing = new int[ringCount + 1];
        var instancesPerRing = new int[ringCount + 1];
        var perRingCellCap = request.MaxCellsPerRing ?? (ringCount > 0 ? Math.Max(2, (int)Math.Ceiling((double)targetCells / (ringCount + 1))) : targetCells);
        var perRingNodeCap = request.MaxNodesPerRing ?? (ringCount > 0 ? Math.Max(120, (int)Math.Ceiling((double)request.MaxNodes / (ringCount + 1))) : request.MaxNodes);

        for (var ring = 0; ring <= ringCount; ring++)
        {
            if (cellsLoaded >= targetCells || nodes.Count >= request.MaxNodes) break;
            var rMin = ring == 0 ? 0f : half + (ring - 1) * ringStep;
            var rMax = half + ring * ringStep;
            var ringCells = inBounds.Where(c =>
            {
                var d = CellDistanceChebyshev(c, center);
                return ring == 0 ? d <= rMax : (d > rMin && d <= rMax);
            }).ToArray();

            var ringInspected = 0;
            var ringInspectCap = Math.Max(perRingCellCap * 10, 48);
            foreach (var cell in ringCells)
            {
                ct.ThrowIfCancellationRequested();
                if (cellsLoaded >= targetCells || cellsPerRing[ring] >= perRingCellCap ||
                    nodes.Count >= request.MaxNodes || nodesPerRing[ring] >= perRingNodeCap ||
                    ringInspected >= ringInspectCap)
                    break;
                if (!seenCellPaths.Add(cell.PackagePath!)) continue;
                ringInspected++;
                try
                {
                    var room = Math.Min(request.MaxNodes - nodes.Count, perRingNodeCap - nodesPerRing[ring]);
                    var (addedN, addedI) = IngestMap(cell.PackagePath!, filterByBounds: false, room);
                    if (addedN > 0)
                    {
                        cellsLoaded++;
                        cellsPerRing[ring]++;
                        nodesPerRing[ring] += addedN;
                        instancesPerRing[ring] += addedI;
                        selectedCellPaths.Add(cell.PackagePath!);
                    }
                    else
                    {
                        skippedEmptyCells++;
                    }
                }
                catch (Exception ex)
                {
                    warnings.Add($"Cell {cell.Name}: {ex.Message}");
                }
            }
        }

        var resolvedMats = matList.Values.Count(m => m.BaseColorTexture != null || m.NormalTexture != null || m.OrmTexture != null);
        var unresolvedMats = matList.Count - resolvedMats;

        var diag = new WorldRegionDiagnostics(
            request.MapPath,
            center,
            half,
            inBounds.Length,
            cellsLoaded,
            selectedCellPaths,
            totalActors,
            totalRenderables,
            geometries.Count,
            geometries.Count,
            totalInstances,
            unresolvedLocked + unresolvedNotFound + unresolvedNoMesh + unresolvedZeroInstances,
            unresolvedLocked,
            unresolvedNotFound,
            unresolvedNoMesh,
            unresolvedZeroInstances,
            resolvedMats,
            unresolvedMats,
            unresolvedPaths.OrderBy(p => p, StringComparer.OrdinalIgnoreCase).Take(200).ToArray(),
            warnings,
            RingsProcessed: ringCount + 1,
            CellsPerRing: cellsPerRing,
            SkippedEmptyCells: skippedEmptyCells,
            UnloadedInBoundsCells: Math.Max(0, inBounds.Length - cellsLoaded - skippedEmptyCells),
            LandscapeComponentsLoaded: landscapeLoaded,
            DuplicateActorsSkipped: dupActors,
            DuplicateInstancesSkipped: dupInstances,
            MissingDependencies: missingDeps.Take(250).ToArray(),
            NodesPerRing: nodesPerRing,
            InstancesPerRing: instancesPerRing,
            EmbeddedGroundAndRoadMeshesLoaded: embeddedGroundRoadLoaded,
            MissingDependencySummary: missingDepCounts);

        var scene = new NormalizedSceneGraph(
            SceneId: $"{overview.MapPath}#region",
            Title: $"{overview.MapName} Region",
            SourceEngine: GameEngineKind.Unreal,
            EngineVersion: "UE 5.4",
            BoundsMin: regMin ?? [center[0] - half, -20f, center[2] - half],
            BoundsMax: regMax ?? [center[0] + half, 80f, center[2] + half],
            Nodes: nodes,
            Geometries: geometries.Values.ToArray(),
            Materials: matList.Values.ToArray(),
            Textures: texList.Values.ToArray(),
            Cameras: [],
            Lights:
            [
                new NormalizedLight("sun", "DirectionalLight", "directional",
                    new NormalizedTransform([10, 25, 12], [0, 0, 0, 1], [1, 1, 1]), [1f, 0.96f, 0.90f], 2.5f)
            ],
            VfxSystems: [],
            TimelineTracks: [],
            Warnings: warnings,
            EngineExtensions: new Dictionary<string, object?>
            {
                ["cellsInBounds"] = inBounds.Length,
                ["cellsLoaded"] = cellsLoaded,
                ["ringsProcessed"] = ringCount + 1,
                ["cellsPerRing"] = cellsPerRing,
                ["nodesPerRing"] = nodesPerRing,
                ["instancesPerRing"] = instancesPerRing,
                ["landscapeComponentsLoaded"] = landscapeLoaded,
                ["embeddedGroundAndRoadMeshesLoaded"] = embeddedGroundRoadLoaded,
                ["totalInstances"] = totalInstances,
                ["uniqueMeshes"] = geometries.Count,
                ["missingDependencySummary"] = missingDepCounts,
            });

        return new WorldRegionResult(scene, diag);
    }
}

using System.Numerics;
using System.Text.Json;
using CUE4Parse.UE4.Assets.Exports.Animation;
using CUE4Parse.UE4.Assets.Exports.SkeletalMesh;
using CUE4Parse.UE4.Objects.Engine;
using Deducer.Core.Engine;

namespace Deducer.Media.Engine;

/// <summary>
/// Unreal Engine 5.4 asset adapter for Silver Palace.
/// Translates IoStore/pak packages into engine-agnostic NormalizedSceneGraph contracts while
/// preserving original UE5.4 material parameters, transforms, Niagara data, and provenance.
/// </summary>
public sealed class UnrealAssetAdapter(
    Packages packages,
    WorldSceneReader worldReader,
    MaterialReader materials,
    NiagaraVfxReader vfxReader,
    SequenceEnvironmentResolver? envResolver = null,
    Func<string, SequenceInfo?>? sequenceReader = null,
    AnimSceneReader? animReader = null) : IAssetAdapter
{
    public AssetAdapterDescriptor Descriptor { get; } = new(
        Id: "unreal-asset-adapter",
        DisplayName: "UnrealAssetAdapter (UE 5.4 / Silver Palace)",
        Engine: GameEngineKind.Unreal,
        VersionSupport: "Unreal Engine 5.4 (Silver Palace 1.0.63.6 IoStore + Pak)",
        Status: FeatureSupportStatus.Reconstructed,
        SupportedAssetKinds:
        [
            "StaticMesh (custom ray-tracing header)",
            "SkeletalMesh + MorphTargets",
            "Skeleton + ACL Animation",
            "Material & MaterialInstanceConstant",
            "Texture2D (BC1..BC7 / RGBA8)",
            "World / Level / WorldPartition / USPFastGeoContainer",
            "Landscape / LandscapeStreamingProxy",
            "NiagaraSystem / NiagaraEmitter",
            "LevelSequence",
        ],
        Limitations:
        [
            "Cooked UMaterial HLSL graphs are stripped in shipping builds; MaterialInstance parameters and shading models are preserved.",
            "StaticMesh and USPFastGeoContainer use Silver Palace 1.0.63.6 custom binary offsets.",
        ]);

    public bool CanHandle(string gameDir) =>
        !string.IsNullOrWhiteSpace(gameDir) &&
        Directory.Exists(Path.Combine(gameDir, "SilverPalace", "Content", "Paks"));

    public string? DetectGameVersion(string gameDir)
    {
        var conf = Path.Combine(gameDir, "SDKGamedata", "Version", "game.conf.dat");
        if (File.Exists(conf))
        {
            try
            {
                var txt = File.ReadAllText(conf);
                using var doc = JsonDocument.Parse(txt);
                if (doc.RootElement.TryGetProperty("version", out var v))
                    return v.GetString();
            }
            catch { }
        }
        return null;
    }

    public Task<NormalizedSceneGraph> BuildNormalizedSceneAsync(AssetAdapterQuery query, CancellationToken ct = default)
    {
        ct.ThrowIfCancellationRequested();
        var bundleDir = query.BundleExportDir;
        if (!string.IsNullOrWhiteSpace(bundleDir))
            Directory.CreateDirectory(bundleDir);

        return Task.FromResult(query.Kind.ToLowerInvariant() switch
        {
            "world" => BuildWorldGraph(query, bundleDir, ct),
            "character" => BuildCharacterGraph(query.AssetPath, bundleDir, ct),
            "mesh" => BuildSingleMeshGraph(query.AssetPath, bundleDir, ct),
            "material" => BuildMaterialPreviewGraph(query.AssetPath, bundleDir, ct),
            "animation" => BuildAnimationGraph(query.AssetPath, query.TargetMeshPath, bundleDir, ct),
            "vfx" => BuildVfxGraph(query.AssetPath, bundleDir, ct),
            "sequence" => BuildSequenceGraph(query.AssetPath, bundleDir, query.EvalTimeSeconds ?? 0f, query.VideoStartSeconds, query.VideoEndSeconds, query.VideoFps, ct),
            _ => BuildCharacterGraph(query.AssetPath, bundleDir, ct),
        });
    }

    private NormalizedSceneGraph BuildWorldGraph(AssetAdapterQuery query, string? bundleDir, CancellationToken ct)
    {
        var res = WorldRegionBuilder.Build(worldReader, this, bundleDir, new WorldRegionRequest(
            query.AssetPath,
            RegionCenterMeters: query.RegionCenterMeters,
            HalfExtentMeters: query.HalfExtentMeters,
            MaxCells: query.MaxCells,
            MaxNodes: query.MaxNodes,
            IncludePersistent: true,
            RingCount: query.RingCount,
            RingStepMeters: query.RingStepMeters,
            IncludeLandscape: query.IncludeLandscape), ct);
        return res.Scene;
    }

    private NormalizedSceneGraph BuildSingleMeshGraph(string meshPath, string? bundleDir, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        var matList = new Dictionary<string, NormalizedMaterial>(StringComparer.OrdinalIgnoreCase);
        var texList = new Dictionary<string, NormalizedTextureRef>(StringComparer.OrdinalIgnoreCase);
        var glbPath = ExportMeshGlb(meshPath, null, null, meshPath, bundleDir, matList, texList, out var meta);
        var isSkeletal = Path.GetFileNameWithoutExtension(meshPath).StartsWith("SK_", StringComparison.OrdinalIgnoreCase);
        var geometries = new List<NormalizedGeometryRef>();
        var nodes = new List<NormalizedSceneNode>();
        if (glbPath != null)
        {
            geometries.Add(new NormalizedGeometryRef(
                meshPath, Path.GetFileNameWithoutExtension(meshPath), isSkeletal ? "skeletal" : "static",
                meta.Vertices, meta.Triangles, meta.Lods, meta.BoundsMin, meta.BoundsMax, glbPath,
                new AssetProvenance(GameEngineKind.Unreal, null, null, meshPath, meshPath, isSkeletal ? "USkeletalMesh" : "UStaticMesh")));
            nodes.Add(new NormalizedSceneNode(
                meshPath, Path.GetFileNameWithoutExtension(meshPath), isSkeletal ? "SkeletalMesh" : "StaticMesh",
                isSkeletal ? "character" : "StaticMeshComponent", isSkeletal ? "character" : "Persistent", null,
                new NormalizedTransform([0, 0, 0], [0, 0, 0, 1], [1, 1, 1]),
                meshPath, null, 0, null,
                new AssetProvenance(GameEngineKind.Unreal, null, null, meshPath, meshPath, isSkeletal ? "USkeletalMesh" : "UStaticMesh")));
        }

        return new NormalizedSceneGraph(
            SceneId: meshPath,
            Title: Path.GetFileNameWithoutExtension(meshPath),
            SourceEngine: GameEngineKind.Unreal,
            EngineVersion: "UE 5.4",
            BoundsMin: meta.BoundsMin ?? [-1, 0, -1],
            BoundsMax: meta.BoundsMax ?? [1, 2, 1],
            Nodes: nodes,
            Geometries: geometries,
            Materials: matList.Values.ToArray(),
            Textures: texList.Values.ToArray(),
            Cameras: [],
            Lights:
            [
                new NormalizedLight("key", "StudioKey", "directional",
                    new NormalizedTransform([2, 4, 4], [0, 0, 0, 1], [1, 1, 1]), [1f, 0.96f, 0.92f], 1.8f)
            ],
            VfxSystems: [],
            TimelineTracks: [],
            Warnings: glbPath == null ? [$"Failed to export mesh {meshPath}"] : []);
    }

    private NormalizedSceneGraph BuildMultiCellWorldGraph(
        string primaryMapPath,
        IReadOnlyList<string> selectedCells,
        float[]? focusCenter,
        int maxNodes,
        string? bundleDir,
        CancellationToken ct)
    {
        var overview = worldReader.ReadOverview(primaryMapPath);
        var nodes = new List<NormalizedSceneNode>();
        var geometries = new Dictionary<string, NormalizedGeometryRef>(StringComparer.OrdinalIgnoreCase);
        var matList = new Dictionary<string, NormalizedMaterial>(StringComparer.OrdinalIgnoreCase);
        var texList = new Dictionary<string, NormalizedTextureRef>(StringComparer.OrdinalIgnoreCase);
        var warnings = new List<string>();
        var ingestedMaps = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var candidates = new List<(WorldScenePage Page, WorldComponentNode Node, WorldMeshRef? MeshRef)>();

        void CollectMap(string map)
        {
            if (!ingestedMaps.Add(map) || candidates.Count >= Math.Max(maxNodes * 24, 20000)) return;
            try
            {
                var page = worldReader.ReadPage(map, 0, 3000);
                var meshById = page.MeshCatalog.ToDictionary(m => m.MeshId, StringComparer.OrdinalIgnoreCase);
                foreach (var r in page.Renderables)
                {
                    ct.ThrowIfCancellationRequested();
                    WorldMeshRef? mRef = null;
                    if (r.MeshId != null) meshById.TryGetValue(r.MeshId, out mRef);
                    candidates.Add((page, r, mRef));
                }
            }
            catch (Exception ex)
            {
                warnings.Add($"Cell {map}: {ex.Message}");
            }
        }

        foreach (var cell in selectedCells.Take(6))
            CollectMap(cell);

        if (candidates.Count < 12)
        {
            var center = focusCenter is { Length: >= 3 } ? focusCenter : (overview.RecommendedFocus ?? [0f, 0f, 0f]);
            var extraCells = overview.Cells
                .Where(c => !c.IsHlod && c.State == "readable" && !string.IsNullOrWhiteSpace(c.PackagePath))
                .OrderBy(c => c.Center.Length >= 3 ? (c.Center[0] - center[0]) * (c.Center[0] - center[0]) + (c.Center[2] - center[2]) * (c.Center[2] - center[2]) : float.MaxValue)
                .Select(c => c.PackagePath!)
                .Where(p => !ingestedMaps.Contains(p))
                .Take(4)
                .ToArray();
            foreach (var c in extraCells)
            {
                if (candidates.Count >= Math.Max(maxNodes * 2, 600)) break;
                CollectMap(c);
            }
        }

        if (overview.StreamingLevels.Count > 0 && candidates.Count < Math.Max(maxNodes * 16, 12000))
        {
            var worldStem = Path.GetFileNameWithoutExtension(primaryMapPath);
            var prefix = worldStem.EndsWith("_P", StringComparison.OrdinalIgnoreCase) ? worldStem[..^2] : worldStem;
            static bool IsLowPrioritySublevel(string fn) =>
                fn.Contains("_Outside", StringComparison.OrdinalIgnoreCase) ||
                fn.Contains("_Vista", StringComparison.OrdinalIgnoreCase) ||
                fn.Contains("_AmbientLight", StringComparison.OrdinalIgnoreCase) ||
                fn.EndsWith("_VFX", StringComparison.OrdinalIgnoreCase) ||
                fn.EndsWith("_FX", StringComparison.OrdinalIgnoreCase) ||
                fn.EndsWith("_Light", StringComparison.OrdinalIgnoreCase) ||
                fn.EndsWith("_Audio", StringComparison.OrdinalIgnoreCase) ||
                fn.EndsWith("_Sound", StringComparison.OrdinalIgnoreCase) ||
                fn.EndsWith("_Collision", StringComparison.OrdinalIgnoreCase) ||
                fn.EndsWith("_Nav", StringComparison.OrdinalIgnoreCase);
            var matchingSubs = overview.StreamingLevels
                .Where(s => s.State == "readable" && !string.IsNullOrWhiteSpace(s.PackagePath))
                .OrderBy(s =>
                {
                    var fn = Path.GetFileNameWithoutExtension(s.PackagePath!);
                    if (IsLowPrioritySublevel(fn)) return 8;
                    if (!fn.StartsWith(prefix, StringComparison.OrdinalIgnoreCase)) return 9;
                    if (fn.Contains("Assets", StringComparison.OrdinalIgnoreCase)) return 0;
                    if (fn.Contains("Cinematic", StringComparison.OrdinalIgnoreCase)) return 1;
                    if (fn.Contains("Gameplay", StringComparison.OrdinalIgnoreCase)) return 2;
                    return 3;
                })
                .Where(s => Path.GetFileNameWithoutExtension(s.PackagePath!).StartsWith(prefix, StringComparison.OrdinalIgnoreCase)
                            || overview.StreamingLevels.Count <= 8)
                .ToArray();
            foreach (var sub in matchingSubs)
            {
                if (candidates.Count >= Math.Max(maxNodes * 24, 20000)) break;
                CollectMap(sub.PackagePath!);
            }
        }

        if (candidates.Count == 0)
            CollectMap(primaryMapPath);

        static bool HasProxyOverrideMaterial(WorldComponentNode n)
        {
            if (n.OverrideMaterials == null) return false;
            foreach (var ov in n.OverrideMaterials)
            {
                if (string.IsNullOrEmpty(ov)) continue;
                if (ov.Contains("BasicShapeMaterial", StringComparison.OrdinalIgnoreCase) ||
                    ov.Contains("MI_Decal_", StringComparison.OrdinalIgnoreCase) ||
                    ov.Contains("WorldGridMaterial", StringComparison.OrdinalIgnoreCase))
                    return true;
            }
            return false;
        }

        static float ArchitecturePenalty(string label)
        {
            if (label.Contains("Wall", StringComparison.OrdinalIgnoreCase) ||
                label.Contains("Ceiling", StringComparison.OrdinalIgnoreCase) ||
                label.Contains("Roof", StringComparison.OrdinalIgnoreCase) ||
                label.Contains("Floor", StringComparison.OrdinalIgnoreCase) ||
                label.Contains("Arch", StringComparison.OrdinalIgnoreCase) ||
                label.Contains("Window", StringComparison.OrdinalIgnoreCase) ||
                label.Contains("Column", StringComparison.OrdinalIgnoreCase) ||
                label.Contains("Pillar", StringComparison.OrdinalIgnoreCase) ||
                label.Contains("Balcony", StringComparison.OrdinalIgnoreCase) ||
                label.Contains("Stair", StringComparison.OrdinalIgnoreCase) ||
                label.Contains("Carpet", StringComparison.OrdinalIgnoreCase) ||
                label.Contains("BanquetHall", StringComparison.OrdinalIgnoreCase) ||
                label.Contains("FrontHall", StringComparison.OrdinalIgnoreCase) ||
                label.Contains("Door", StringComparison.OrdinalIgnoreCase) ||
                label.Contains("Curtain", StringComparison.OrdinalIgnoreCase) ||
                label.Contains("TopLight", StringComparison.OrdinalIgnoreCase) ||
                label.Contains("Chandelier", StringComparison.OrdinalIgnoreCase))
                return 0f;
            if (label.Contains("Food_", StringComparison.OrdinalIgnoreCase) ||
                label.Contains("Bread", StringComparison.OrdinalIgnoreCase) ||
                label.Contains("Jam", StringComparison.OrdinalIgnoreCase) ||
                label.Contains("Cookie", StringComparison.OrdinalIgnoreCase) ||
                label.Contains("Plate", StringComparison.OrdinalIgnoreCase) ||
                label.Contains("Cup", StringComparison.OrdinalIgnoreCase) ||
                label.Contains("Fork", StringComparison.OrdinalIgnoreCase) ||
                label.Contains("Knife", StringComparison.OrdinalIgnoreCase) ||
                label.Contains("Bottle", StringComparison.OrdinalIgnoreCase) ||
                label.Contains("BrokenDishes", StringComparison.OrdinalIgnoreCase) ||
                label.Contains("BrokenFlower", StringComparison.OrdinalIgnoreCase) ||
                label.Contains("Broken_Glass", StringComparison.OrdinalIgnoreCase) ||
                label.Contains("Leaf_Glass", StringComparison.OrdinalIgnoreCase) ||
                label.Contains("Decal", StringComparison.OrdinalIgnoreCase) ||
                label.Contains("Streamer", StringComparison.OrdinalIgnoreCase))
                return 85f;
            return 18f;
        }

        var cleanCandidates = candidates.Where(c => !HasProxyOverrideMaterial(c.Node)).ToList();
        if (cleanCandidates.Count == 0) cleanCandidates = candidates;

        IEnumerable<(WorldScenePage Page, WorldComponentNode Node, WorldMeshRef? MeshRef)> ordered = cleanCandidates;
        if (focusCenter is { Length: >= 3 } fc)
        {
            var fcNonZero = fc[0] * fc[0] + fc[1] * fc[1] + fc[2] * fc[2] > 25f;
            float DistSqToFocus((WorldScenePage Page, WorldComponentNode Node, WorldMeshRef? MeshRef) c)
            {
                var p = c.Node.Position;
                var isOrigin = MathF.Abs(p[0]) < 0.01f && MathF.Abs(p[1]) < 0.01f && MathF.Abs(p[2]) < 0.01f;
                if (isOrigin && c.Node.InstanceCount > 0 && c.Node.InstanceTransforms is { Length: >= 3 })
                    p = [c.Node.InstanceTransforms[0], c.Node.InstanceTransforms[1], c.Node.InstanceTransforms[2]];
                var dx = p[0] - fc[0];
                var dy = p[1] - fc[1];
                var dz = p[2] - fc[2];
                var d2 = dx * dx + dy * dy + dz * dz;
                if (fcNonZero && isOrigin && c.Node.InstanceCount == 0) d2 += 10_000_000f;
                return d2;
            }
            var filtered = fcNonZero
                ? cleanCandidates.Where(c =>
                {
                    var p = c.Node.Position;
                    var isOrigin = MathF.Abs(p[0]) < 0.01f && MathF.Abs(p[1]) < 0.01f && MathF.Abs(p[2]) < 0.01f;
                    return !isOrigin || (c.Node.InstanceCount > 0 && c.Node.InstanceTransforms is { Length: >= 3 });
                }).ToList()
                : cleanCandidates;
            var nearArch = filtered.Count(c =>
                !((c.MeshRef?.ObjectPath ?? c.Node.ComponentName ?? "").Contains("Billboard", StringComparison.OrdinalIgnoreCase)) &&
                DistSqToFocus(c) <= 150f * 150f);
            if (nearArch >= 20)
            {
                filtered = filtered.Where(c =>
                    !((c.MeshRef?.ObjectPath ?? c.Node.ComponentName ?? "").Contains("Billboard", StringComparison.OrdinalIgnoreCase))).ToList();
            }
            ordered = (filtered.Count > 0 ? filtered : cleanCandidates)
                .OrderBy(c => MathF.Sqrt(DistSqToFocus(c)) + ArchitecturePenalty(c.MeshRef?.ObjectPath ?? c.Node.ComponentName ?? ""));
        }

        foreach (var (page, r, mRef) in ordered.Take(maxNodes))
        {
            ct.ThrowIfCancellationRequested();
            string? glbPath = null;
            if (r.MeshId != null && mRef != null && mRef.State == "readable")
            {
                if (!geometries.ContainsKey(r.MeshId))
                {
                    var glbRel = ExportMeshGlb(mRef.FilePath, page.MapPath, mRef.EmbeddedExportIndex, r.MeshId, bundleDir, matList, texList, out var meshMeta);
                    glbPath = glbRel;
                    geometries[r.MeshId] = new NormalizedGeometryRef(
                        r.MeshId,
                        Path.GetFileNameWithoutExtension(mRef.ObjectPath ?? r.MeshId),
                        r.SourceTag == "Landscape" ? "landscape" : "static",
                        meshMeta.Vertices,
                        meshMeta.Triangles,
                        meshMeta.Lods,
                        meshMeta.BoundsMin,
                        meshMeta.BoundsMax,
                        glbRel,
                        new AssetProvenance(GameEngineKind.Unreal, null, mRef.ContainerName, mRef.FilePath, mRef.ObjectPath, r.ComponentClass, mRef.State));
                }
                else
                {
                    glbPath = geometries[r.MeshId].GlbAssetPath;
                }
            }

            List<NormalizedTransform>? instTransforms = null;
            if (r.InstanceCount > 0 && r.InstanceTransforms is { Length: >= 10 })
            {
                var totalInst = r.InstanceTransforms.Length / 10;
                var allInst = new List<NormalizedTransform>(totalInst);
                for (var i = 0; i < totalInst; i++)
                {
                    var o = i * 10;
                    allInst.Add(new NormalizedTransform(
                        [r.InstanceTransforms[o], r.InstanceTransforms[o + 1], r.InstanceTransforms[o + 2]],
                        [r.InstanceTransforms[o + 3], r.InstanceTransforms[o + 4], r.InstanceTransforms[o + 5], r.InstanceTransforms[o + 6]],
                        [r.InstanceTransforms[o + 7], r.InstanceTransforms[o + 8], r.InstanceTransforms[o + 9]]));
                }
                if (focusCenter is { Length: >= 3 } fc2)
                {
                    instTransforms = allInst
                        .OrderBy(t =>
                        {
                            var dx = t.PositionMetersYUp[0] - fc2[0];
                            var dy = t.PositionMetersYUp[1] - fc2[1];
                            var dz = t.PositionMetersYUp[2] - fc2[2];
                            return dx * dx + dy * dy + dz * dz;
                        })
                        .Take(500)
                        .ToList();
                }
                else
                {
                    instTransforms = allInst.Take(500).ToList();
                }
            }

            nodes.Add(new NormalizedSceneNode(
                r.Id, r.ComponentName, r.ActorClass, r.ComponentClass, r.SourceTag ?? "Persistent", r.ParentComponentId,
                new NormalizedTransform(r.Position, r.Rotation, r.Scale),
                r.MeshId, r.OverrideMaterials, r.InstanceCount, instTransforms,
                new AssetProvenance(GameEngineKind.Unreal, null, page.ContainerName, page.MapPath, r.Id, r.ComponentClass)));
        }

        return new NormalizedSceneGraph(
            SceneId: overview.MapPath,
            Title: overview.MapName,
            SourceEngine: GameEngineKind.Unreal,
            EngineVersion: "UE 5.4",
            BoundsMin: overview.BoundsMin,
            BoundsMax: overview.BoundsMax,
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
            Warnings: warnings);
    }

    private NormalizedSceneGraph BuildCharacterGraph(string rootModelPath, string? bundleDir, CancellationToken ct)
    {
        var skelList = packages.Provider.Files.Keys
            .Where(k => k.EndsWith(".uasset", StringComparison.OrdinalIgnoreCase) &&
                        (k.Contains("/Meshes/", StringComparison.OrdinalIgnoreCase) || k.Contains("/Role/", StringComparison.OrdinalIgnoreCase)) &&
                        Path.GetFileNameWithoutExtension(k).StartsWith("SK_", StringComparison.OrdinalIgnoreCase))
            .ToArray();

        var diag = CharacterAssemblyResolver.Resolve(packages, materials, skelList, [], rootModelPath);
        var nodes = new List<NormalizedSceneNode>();
        var geometries = new List<NormalizedGeometryRef>();
        var matList = new Dictionary<string, NormalizedMaterial>(StringComparer.OrdinalIgnoreCase);
        var texList = new Dictionary<string, NormalizedTextureRef>(StringComparer.OrdinalIgnoreCase);
        var vfxList = new List<NormalizedVfx>();
        var warnings = new List<string>(diag.Warnings);
        SkeletonSkinValidation? rootSkinValidation = null;

        foreach (var comp in diag.Components.Where(c => c.State == "readable" && c.DefaultActive))
        {
            ct.ThrowIfCancellationRequested();
            var glbPath = ExportMeshGlb(comp.Path, null, null, comp.Path, bundleDir, matList, texList, out var meta,
                comp.Path.Equals(rootModelPath, StringComparison.OrdinalIgnoreCase) ? m => rootSkinValidation = SceneValidationService.ValidateSkeletonAndSkin(m) : null);
            geometries.Add(new NormalizedGeometryRef(
                comp.Path,
                comp.Name,
                "skeletal",
                meta.Vertices,
                meta.Triangles,
                meta.Lods,
                meta.BoundsMin,
                meta.BoundsMax,
                glbPath,
                new AssetProvenance(GameEngineKind.Unreal, null, null, comp.Path, comp.Path, "USkeletalMesh")));

            var resolvedTr = new NormalizedTransform([0, 0, 0], [0, 0, 0, 1], [1, 1, 1]);
            bool? socketValid = null;
            if (!string.IsNullOrWhiteSpace(comp.AttachSocket))
                socketValid = TryResolveSocketTransform(rootModelPath, comp.AttachSocket, out resolvedTr);
            var nodeTransform = socketValid == true
                ? resolvedTr
                : new NormalizedTransform([0, 0, 0], [0, 0, 0, 1], [1, 1, 1]);
            if (socketValid == false)
                warnings.Add($"Socket '{comp.AttachSocket}' on component '{comp.Name}' could not be resolved on root skeleton.");

            nodes.Add(new NormalizedSceneNode(
                comp.Path,
                comp.Name,
                "CharacterPart",
                comp.Role,
                "character",
                null,
                nodeTransform,
                comp.Path,
                null,
                0,
                null,
                new AssetProvenance(GameEngineKind.Unreal, null, null, comp.Path, comp.Path, "USkeletalMesh"),
                new Dictionary<string, object?>
                {
                    ["attachSocket"] = comp.AttachSocket,
                    ["attachSocketValid"] = socketValid,
                    ["boneCount"] = comp.BoneCount,
                    ["matchedBoneCount"] = comp.MatchedBoneCount,
                }));
        }

        foreach (var av in diag.AttachedVfx.Where(v => v.DefaultActive))
        {
            var vfx = vfxReader.Read(av.Path);
            if (vfx != null) vfxList.Add(ToNormalizedVfx(vfx, av.AttachSocket));
        }

        float[]? charMin = null;
        float[]? charMax = null;
        foreach (var g in geometries)
        {
            if (g.BoundsMin is not { Length: >= 3 } bmin || g.BoundsMax is not { Length: >= 3 } bmax) continue;
            if (charMin == null || charMax == null)
            {
                charMin = [bmin[0], bmin[1], bmin[2]];
                charMax = [bmax[0], bmax[1], bmax[2]];
            }
            else
            {
                for (var i = 0; i < 3; i++)
                {
                    if (bmin[i] < charMin[i]) charMin[i] = bmin[i];
                    if (bmax[i] > charMax[i]) charMax[i] = bmax[i];
                }
            }
        }

        var inactiveComps = diag.Components.Where(c => c.State == "readable" && !c.DefaultActive)
            .Select(c => new { c.Name, c.Role, c.Source, c.AttachSocket, c.BoneCount, c.MatchedBoneCount, c.Warnings })
            .ToArray();
        var missingComps = diag.Components.Where(c => c.State != "readable")
            .Select(c => new { c.Name, c.Role, c.State, c.Path, c.Warnings })
            .ToArray();

        return new NormalizedSceneGraph(
            SceneId: rootModelPath,
            Title: Path.GetFileNameWithoutExtension(rootModelPath),
            SourceEngine: GameEngineKind.Unreal,
            EngineVersion: "UE 5.4",
            BoundsMin: charMin ?? [-1, 0, -1],
            BoundsMax: charMax ?? [1, 2, 1],
            Nodes: nodes,
            Geometries: geometries,
            Materials: matList.Values.ToArray(),
            Textures: texList.Values.ToArray(),
            Cameras: [],
            Lights:
            [
                new NormalizedLight("key", "StudioKey", "directional",
                    new NormalizedTransform([2, 4, 4], [0, 0, 0, 1], [1, 1, 1]), [1f, 0.96f, 0.92f], 1.8f)
            ],
            VfxSystems: vfxList,
            TimelineTracks: [],
            Warnings: warnings,
            EngineExtensions: new Dictionary<string, object?>
            {
                ["characterDiagnostics"] = new
                {
                    diag.SkeletonPath,
                    diag.BlueprintsInspected,
                    diag.HelperMeshesExcluded,
                    activeComponentCount = nodes.Count,
                    inactiveComponentCount = inactiveComps.Length,
                    inactiveComponents = inactiveComps,
                    missingComponentCount = missingComps.Length,
                    missingComponents = missingComps,
                    skeletonSkinValidation = rootSkinValidation,
                }
            });
    }

    private NormalizedSceneGraph BuildMaterialPreviewGraph(string materialPath, string? bundleDir, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        var previewReader = new MaterialPreviewReader(packages, materials);
        var preview = previewReader.ReadPreview(materialPath)
            ?? throw new FileNotFoundException($"Material asset not found: {materialPath}");
        var matList = new Dictionary<string, NormalizedMaterial>(StringComparer.OrdinalIgnoreCase);
        var texList = new Dictionary<string, NormalizedTextureRef>(StringComparer.OrdinalIgnoreCase);
        RegisterMaterial(preview.Pbr, bundleDir, matList, texList);

        var geometries = new List<NormalizedGeometryRef>();
        var nodes = new List<NormalizedSceneNode>();
        var mesh = CreatePreviewSphereMesh(preview.Pbr);
        var lod0 = mesh.Lods[0];
        var glbRel = "mat_preview_sphere.glb";
        if (!string.IsNullOrWhiteSpace(bundleDir))
        {
            byte[]? TexPng(string texPath)
            {
                try
                {
                    var tex = packages.First<CUE4Parse.UE4.Assets.Exports.Texture.UTexture>(texPath);
                    return tex == null ? null : TextureConverter.ToPng(tex, 1024);
                }
                catch { return null; }
            }
            File.WriteAllBytes(Path.Combine(bundleDir, glbRel), GltfExport.ToGlb(mesh, TexPng));
        }

        geometries.Add(new NormalizedGeometryRef(
            materialPath, preview.Name, "static", lod0.VertexCount, lod0.Index.Length / 3, 1,
            [-0.5f, -0.5f, -0.5f], [0.5f, 0.5f, 0.5f], glbRel,
            new AssetProvenance(GameEngineKind.Unreal, null, null, materialPath, materialPath, preview.ClassName)));
        nodes.Add(new NormalizedSceneNode(
            materialPath, preview.Name, "MaterialPreviewSphere", "StaticMeshComponent", "materialPreview", null,
            new NormalizedTransform([0, 0, 0], [0, 0, 0, 1], [1, 1, 1]),
            materialPath, null, 0, null,
            new AssetProvenance(GameEngineKind.Unreal, null, null, materialPath, materialPath, preview.ClassName)));

        return new NormalizedSceneGraph(
            SceneId: materialPath,
            Title: preview.Name,
            SourceEngine: GameEngineKind.Unreal,
            EngineVersion: "UE 5.4",
            BoundsMin: [-0.6f, 0f, -0.6f],
            BoundsMax: [0.6f, 1.1f, 0.6f],
            Nodes: nodes,
            Geometries: geometries,
            Materials: matList.Values.ToArray(),
            Textures: texList.Values.ToArray(),
            Cameras: [],
            Lights:
            [
                new NormalizedLight("key", "StudioKey", "directional",
                    new NormalizedTransform([2, 4, 4], [0, 0, 0, 1], [1, 1, 1]), [1f, 0.96f, 0.92f], 2.0f)
            ],
            VfxSystems: [],
            TimelineTracks: [],
            Warnings: preview.Pbr.Warnings ?? [],
            EngineExtensions: new Dictionary<string, object?>
            {
                ["materialPreview"] = new
                {
                    preview.Name,
                    preview.ClassName,
                    preview.ParentObjectPath,
                    preview.BlendMode,
                    preview.ShadingModel,
                    preview.TwoSided,
                    preview.MappedChannels,
                    preview.UnsupportedProperties,
                    preview.Classifications,
                }
            });
    }

    private NormalizedSceneGraph BuildAnimationGraph(string animAssetPath, string? targetMeshPath, string? bundleDir, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        var reader = animReader ?? new AnimSceneReader(packages);
        var resolved = reader.Resolve(animAssetPath);

        var seqPath = animAssetPath;
        if (resolved.ExportType.Equals("AnimMontage", StringComparison.OrdinalIgnoreCase) &&
            resolved.MontageSegments?.FirstOrDefault(s => s.Loadable && !string.IsNullOrEmpty(s.AnimFilePath)) is { } seg)
        {
            seqPath = seg.AnimFilePath!;
        }

        var meshPath = targetMeshPath;
        if (string.IsNullOrWhiteSpace(meshPath))
        {
            meshPath = resolved.CompatibleModels
                .OrderByDescending(m => m.Name.Contains("_C_Body01", StringComparison.OrdinalIgnoreCase))
                .ThenByDescending(m => m.Name.Contains("Body", StringComparison.OrdinalIgnoreCase))
                .Select(m => m.Path)
                .FirstOrDefault()
                ?? throw new FileNotFoundException($"No compatible SkeletalMesh found for animation: {animAssetPath}");
        }

        var mesh = new SkeletalMeshConverter(packages, materials).Convert(meshPath);
        var anim = new AnimSequenceConverter(packages).Convert(seqPath);
        var eval = AnimationEvaluator.Evaluate(mesh, anim, 5);
        var skinVal = SceneValidationService.ValidateSkeletonAndSkin(mesh);

        var matList = new Dictionary<string, NormalizedMaterial>(StringComparer.OrdinalIgnoreCase);
        var texList = new Dictionary<string, NormalizedTextureRef>(StringComparer.OrdinalIgnoreCase);
        foreach (var m in mesh.Materials)
            RegisterMaterial(m, bundleDir, matList, texList);

        var glbName = SanitizeName($"{Path.GetFileNameWithoutExtension(meshPath)}_{anim.Name}") + ".glb";
        if (!string.IsNullOrWhiteSpace(bundleDir))
        {
            byte[]? TexPng(string texPath)
            {
                try
                {
                    var tex = packages.First<CUE4Parse.UE4.Assets.Exports.Texture.UTexture>(texPath);
                    return tex == null ? null : TextureConverter.ToPng(tex, 1024);
                }
                catch { return null; }
            }
            var glbBytes = GltfExport.ToGlb(mesh, TexPng, anim);
            File.WriteAllBytes(Path.Combine(bundleDir, glbName), glbBytes);
        }

        var lod0 = mesh.Lods[0];
        var bounds = mesh.Bounds();
        var geometries = new List<NormalizedGeometryRef>
        {
            new(meshPath, mesh.Name, "skeletal", lod0.VertexCount, lod0.Index.Length / 3, mesh.Lods.Count,
                bounds.Min, bounds.Max, glbName,
                new AssetProvenance(GameEngineKind.Unreal, null, null, meshPath, meshPath, "USkeletalMesh"))
        };
        var nodes = new List<NormalizedSceneNode>
        {
            new(meshPath, mesh.Name, "AnimatedCharacter", "body", "character", null,
                new NormalizedTransform([0, 0, 0], [0, 0, 0, 1], [1, 1, 1]),
                meshPath, null, 0, null,
                new AssetProvenance(GameEngineKind.Unreal, null, null, meshPath, meshPath, "USkeletalMesh"))
        };

        var warnings = new List<string>(eval.Warnings);
        warnings.AddRange(skinVal.Issues);

        return new NormalizedSceneGraph(
            SceneId: animAssetPath,
            Title: $"{mesh.Name} :: {anim.Name}",
            SourceEngine: GameEngineKind.Unreal,
            EngineVersion: "UE 5.4",
            BoundsMin: bounds.Min,
            BoundsMax: bounds.Max,
            Nodes: nodes,
            Geometries: geometries,
            Materials: matList.Values.ToArray(),
            Textures: texList.Values.ToArray(),
            Cameras: [],
            Lights:
            [
                new NormalizedLight("key", "StudioKey", "directional",
                    new NormalizedTransform([2, 4, 4], [0, 0, 0, 1], [1, 1, 1]), [1f, 0.96f, 0.92f], 1.8f)
            ],
            VfxSystems: [],
            TimelineTracks: [],
            Warnings: warnings,
            EngineExtensions: new Dictionary<string, object?>
            {
                ["animation"] = new NormalizedAnimation(
                    seqPath, anim.Name, anim.Duration, anim.Fps, anim.Frames, anim.Additive,
                    new AssetProvenance(GameEngineKind.Unreal, null, null, seqPath, seqPath, resolved.ExportType)),
                ["animationEvaluation"] = eval,
                ["skeletonSkinValidation"] = skinVal,
                ["targetMeshPath"] = meshPath,
                ["compatibleModelCount"] = resolved.CompatibleModels.Count,
            });
    }

    private static MeshData CreatePreviewSphereMesh(MaterialInfo mat)
    {
        const int segs = 24, rings = 16;
        var pos = new List<float>();
        var nrm = new List<float>();
        var tan = new List<float>();
        var uv = new List<float>();
        var idx = new List<uint>();
        for (var y = 0; y <= rings; y++)
        {
            var v = (float)y / rings;
            var phi = v * MathF.PI;
            for (var x = 0; x <= segs; x++)
            {
                var u = (float)x / segs;
                var theta = u * MathF.PI * 2f;
                var nx = -MathF.Cos(theta) * MathF.Sin(phi);
                var ny = MathF.Cos(phi);
                var nz = MathF.Sin(theta) * MathF.Sin(phi);
                pos.Add(nx * 0.5f); pos.Add(ny * 0.5f); pos.Add(nz * 0.5f);
                nrm.Add(nx); nrm.Add(ny); nrm.Add(nz);
                tan.Add(-MathF.Sin(theta)); tan.Add(0f); tan.Add(MathF.Cos(theta)); tan.Add(1f);
                uv.Add(u); uv.Add(v);
            }
        }
        for (var y = 0; y < rings; y++)
        {
            for (var x = 0; x < segs; x++)
            {
                var a = (uint)(y * (segs + 1) + x);
                var b = a + (uint)(segs + 1);
                idx.Add(a); idx.Add(b); idx.Add(a + 1);
                idx.Add(b); idx.Add(b + 1); idx.Add(a + 1);
            }
        }
        var lod = new MeshLod
        {
            Position = pos.ToArray(),
            Normal = nrm.ToArray(),
            Tangent = tan.ToArray(),
            Uvs = [uv.ToArray()],
            Index = idx.ToArray(),
            Sections = [new MeshSection(0, 0, idx.Count)],
        };
        return new MeshData { Name = mat.Name + "_Preview", Kind = "static", Materials = [mat], Lods = [lod] };
    }

    private NormalizedSceneGraph BuildVfxGraph(string vfxPath, string? bundleDir, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        var data = vfxReader.Read(vfxPath) ?? throw new FileNotFoundException($"Niagara asset not found: {vfxPath}");
        var matList = new Dictionary<string, NormalizedMaterial>(StringComparer.OrdinalIgnoreCase);
        var texList = new Dictionary<string, NormalizedTextureRef>(StringComparer.OrdinalIgnoreCase);
        var geometries = new List<NormalizedGeometryRef>();
        var nodes = new List<NormalizedSceneNode>();

        foreach (var r in data.Renderers)
        {
            if (r.Material != null)
                RegisterMaterial(r.Material, bundleDir, matList, texList);
            if (!string.IsNullOrWhiteSpace(r.MeshFilePath))
            {
                var glb = ExportMeshGlb(r.MeshFilePath, null, null, r.MeshFilePath, bundleDir, matList, texList, out var meta);
                if (!geometries.Any(g => g.MeshId.Equals(r.MeshFilePath, StringComparison.OrdinalIgnoreCase)))
                {
                    geometries.Add(new NormalizedGeometryRef(
                        r.MeshFilePath, Path.GetFileNameWithoutExtension(r.MeshFilePath), "static",
                        meta.Vertices, meta.Triangles, meta.Lods, meta.BoundsMin, meta.BoundsMax, glb,
                        new AssetProvenance(GameEngineKind.Unreal, null, null, r.MeshFilePath, r.MeshObjectPath, "UStaticMesh")));
                }
                var s = r.InitialSize is { Length: >= 3 } ? r.InitialSize : [1f, 1f, 1f];
                nodes.Add(new NormalizedSceneNode(
                    $"{vfxPath}::{r.Name}",
                    r.Name,
                    "NiagaraMeshEmitter",
                    "NiagaraMeshRendererProperties",
                    "vfx",
                    null,
                    new NormalizedTransform([0, 0.6f, 0], [0, 0, 0, 1], [s[0], s[1], s[2]]),
                    r.MeshFilePath,
                    r.Material != null ? [r.Material.Name] : null,
                    0,
                    null,
                    new AssetProvenance(GameEngineKind.Unreal, null, null, r.MeshFilePath, r.MeshObjectPath, "UStaticMesh")));
            }
        }

        var norm = ToNormalizedVfx(data, null);
        return new NormalizedSceneGraph(
            SceneId: vfxPath,
            Title: data.Name,
            SourceEngine: GameEngineKind.Unreal,
            EngineVersion: "UE 5.4",
            BoundsMin: [-2, 0, -2],
            BoundsMax: [2, 3, 2],
            Nodes: nodes,
            Geometries: geometries,
            Materials: matList.Values.ToArray(),
            Textures: texList.Values.ToArray(),
            Cameras: [],
            Lights: [],
            VfxSystems: [norm],
            TimelineTracks: [],
            Warnings: data.Warnings,
            EngineExtensions: new Dictionary<string, object?>
            {
                ["emitterCount"] = data.Emitters.Count,
                ["rendererCount"] = data.Renderers.Count,
                ["missingDependencies"] = data.MissingDependencies,
                ["simulationStatus"] = "Material+Mesh+SubUV+Stateless/Curve Reconstructed (No Native Niagara VM)",
            });
    }

    private NormalizedSceneGraph BuildSequenceGraph(
        string sequencePath,
        string? bundleDir,
        float evalTime,
        float? videoStartSec,
        float? videoEndSec,
        float? videoFps,
        CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        var seq = sequenceReader?.Invoke(sequencePath);
        var env = envResolver?.Resolve(sequencePath, seq);
        var tracks = new List<NormalizedTimelineTrack>();
        if (seq != null)
        {
            foreach (var t in seq.Tracks)
            {
                var start = t.Sections.Count > 0 ? t.Sections.Min(s => s.Start) : seq.Start;
                var end = t.Sections.Count > 0 ? t.Sections.Max(s => s.End) : seq.End;
                tracks.Add(new NormalizedTimelineTrack(t.Id, t.Binding, t.Type, t.RawType, t.Name, (float)start, (float)end));
            }
        }

        var nodes = new List<NormalizedSceneNode>();
        var geometries = new Dictionary<string, NormalizedGeometryRef>(StringComparer.OrdinalIgnoreCase);
        var matList = new Dictionary<string, NormalizedMaterial>(StringComparer.OrdinalIgnoreCase);
        var texList = new Dictionary<string, NormalizedTextureRef>(StringComparer.OrdinalIgnoreCase);
        var cameras = new List<NormalizedCamera>();
        var vfxSystems = new List<NormalizedVfx>();
        var warnings = new List<string>();
        var exportedVfx = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        static float SampleSeqKeys(IReadOnlyList<SequenceKey>? keys, double t, float fallback)
        {
            if (keys == null || keys.Count == 0) return fallback;
            if (t <= keys[0].T) return (float)keys[0].V;
            if (t >= keys[^1].T) return (float)keys[^1].V;
            for (var i = 0; i < keys.Count - 1; i++)
            {
                if (t >= keys[i].T && t <= keys[i + 1].T)
                {
                    var span = Math.Max(1e-6, keys[i + 1].T - keys[i].T);
                    var f = (float)((t - keys[i].T) / span);
                    return (float)(keys[i].V + (keys[i + 1].V - keys[i].V) * f);
                }
            }
            return fallback;
        }

        var visitedSeqs = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        string[]? cachedSkelList = null;

        static Matrix4x4 ToMatrix(float[] pos, float[] rot, float[] scale)
        {
            var s = Matrix4x4.CreateScale(scale[0], scale[1], scale[2]);
            var q = new Quaternion(rot[0], rot[1], rot[2], rot[3]);
            if (q.LengthSquared() < 1e-8f) q = Quaternion.Identity;
            else q = Quaternion.Normalize(q);
            return s * Matrix4x4.CreateFromQuaternion(q) * Matrix4x4.CreateTranslation(pos[0], pos[1], pos[2]);
        }

        static string NormalizeSeqChannelKey(string name)
        {
            var k = new string(name.ToLowerInvariant().Where(char.IsLetterOrDigit).ToArray());
            if (k.StartsWith("location", StringComparison.Ordinal)) k = "t" + k["location".Length..];
            else if (k.StartsWith("translation", StringComparison.Ordinal)) k = "t" + k["translation".Length..];
            else if (k.StartsWith("position", StringComparison.Ordinal)) k = "t" + k["position".Length..];
            else if (k.StartsWith("rotation", StringComparison.Ordinal)) k = "r" + k["rotation".Length..];
            else if (k.StartsWith("rotator", StringComparison.Ordinal)) k = "r" + k["rotator".Length..];
            else if (k.StartsWith("scale3d", StringComparison.Ordinal)) k = "s" + k["scale3d".Length..];
            else if (k.StartsWith("scale", StringComparison.Ordinal)) k = "s" + k["scale".Length..];
            else if (k.StartsWith("quaternion", StringComparison.Ordinal)) k = "q" + k["quaternion".Length..];
            else if (k.StartsWith("quat", StringComparison.Ordinal)) k = "q" + k["quat".Length..];
            return k switch
            {
                "roll" or "rroll" => "rx",
                "pitch" or "rpitch" => "ry",
                "yaw" or "ryaw" => "rz",
                _ => k,
            };
        }

        static float SampleNormalizedChannel(Dictionary<string, List<SequenceKey>> channels, string targetKey, double t, float fallback)
        {
            if (channels.TryGetValue(targetKey, out var direct))
                return SampleSeqKeys(direct, t, fallback);
            foreach (var kv in channels)
            {
                if (NormalizeSeqChannelKey(kv.Key) == targetKey)
                    return SampleSeqKeys(kv.Value, t, fallback);
            }
            return fallback;
        }

        static Matrix4x4 EvalTrackTransformMatrix(SequenceInfo cur, string bindingId, double localTime)
        {
            var pos = new[] { 0f, 0f, 0f };
            var rot = new[] { 0f, 0f, 0f, 1f };
            var scl = new[] { 1f, 1f, 1f };
            var trSecs = cur.Tracks
                .Where(tr => tr.Type == "transform" && string.Equals(tr.Binding, bindingId, StringComparison.OrdinalIgnoreCase))
                .OrderBy(tr => tr.RawType == "LevelTransform" ? 1 : 0)
                .SelectMany(tr => tr.Sections.Where(s => s.Channels is { Count: > 0 }))
                .ToList();
            var trSec = trSecs.LastOrDefault(s => localTime >= s.Start - 1e-4 && localTime <= s.End + 1e-4)
                ?? trSecs.LastOrDefault(s => localTime >= s.End)
                ?? trSecs.FirstOrDefault();
            if (trSec?.Channels != null)
            {
                var hasQuat = trSec.Channels.ContainsKey("qw") || trSec.Channels.Keys.Any(k => NormalizeSeqChannelKey(k) == "qw");
                var tx = SampleNormalizedChannel(trSec.Channels, "tx", localTime, 0);
                var ty = SampleNormalizedChannel(trSec.Channels, "ty", localTime, 0);
                var tz = SampleNormalizedChannel(trSec.Channels, "tz", localTime, 0);
                pos = hasQuat ? [tx, ty, tz] : [tx / 100f, tz / 100f, ty / 100f];
                if (hasQuat)
                {
                    rot = [
                        SampleNormalizedChannel(trSec.Channels, "qx", localTime, 0),
                        SampleNormalizedChannel(trSec.Channels, "qy", localTime, 0),
                        SampleNormalizedChannel(trSec.Channels, "qz", localTime, 0),
                        SampleNormalizedChannel(trSec.Channels, "qw", localTime, 1),
                    ];
                }
                else
                {
                    var rx = SampleNormalizedChannel(trSec.Channels, "rx", localTime, 0);
                    var ry = SampleNormalizedChannel(trSec.Channels, "ry", localTime, 0);
                    var rz = SampleNormalizedChannel(trSec.Channels, "rz", localTime, 0);
                    if (MathF.Abs(rx) > 1e-5f || MathF.Abs(ry) > 1e-5f || MathF.Abs(rz) > 1e-5f)
                        rot = Coord.Euler(rx, ry, rz);
                }
                var sx = SampleNormalizedChannel(trSec.Channels, "sx", localTime, 1);
                var sy = SampleNormalizedChannel(trSec.Channels, "sy", localTime, 1);
                var sz = SampleNormalizedChannel(trSec.Channels, "sz", localTime, 1);
                scl = hasQuat ? [sx, sy, sz] : [sx, sz, sy];
            }
            return ToMatrix(pos, rot, scl);
        }

        var isVideoMode = seq != null && (videoStartSec.HasValue || videoEndSec.HasValue || videoFps.HasValue);
        var fps = isVideoMode ? Math.Clamp(videoFps ?? (seq!.Fps > 0 ? (float)seq.Fps : 30f), 1f, 60f) : 30f;
        var vStart = isVideoMode ? Math.Max((float)seq!.Start, videoStartSec ?? (float)seq.Start) : evalTime;
        var vEnd = isVideoMode ? Math.Min((float)seq!.End, videoEndSec ?? (float)seq.End) : evalTime;
        if (isVideoMode && vEnd <= vStart) vEnd = (float)seq!.End;
        var frameCount = isVideoMode ? Math.Clamp((int)Math.Floor((vEnd - vStart) * fps) + 1, 1, 18000) : 0;
        var seenSeqNodeGeoms = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        static bool IsSeqBindingVisible(SequenceInfo cur, string bindingId, double t)
        {
            var visSecs = cur.Tracks
                .Where(tr => tr.Type == "visibility" && string.Equals(tr.Binding, bindingId, StringComparison.OrdinalIgnoreCase))
                .SelectMany(tr => tr.Sections)
                .ToList();
            if (visSecs.Count == 0) return true;
            var active = visSecs.LastOrDefault(s => t >= s.Start - 1e-4 && t <= s.End + 1e-4)
                ?? visSecs.LastOrDefault(s => t >= s.End);
            if (active == null || active.Channels == null || active.Channels.Count == 0) return true;
            var first = active.Channels.First();
            var val = SampleSeqKeys(first.Value, t, 1);
            return first.Key.Contains("hidden", StringComparison.OrdinalIgnoreCase) ? val < 0.5f : val >= 0.5f;
        }

        void CollectSeqContent(SequenceInfo cur, double localTime, int depth, double? winStart = null, double? winEnd = null)
        {
            if (depth > 4 || !visitedSeqs.Add($"{cur.Path}@{localTime:F3}")) return;
            var bindingMap = cur.Bindings.ToDictionary(b => b.Id, StringComparer.OrdinalIgnoreCase);
            var localMatrices = new Dictionary<string, Matrix4x4>(StringComparer.OrdinalIgnoreCase);

            Matrix4x4 EvalLocalMatrix(string bindingId)
            {
                if (localMatrices.TryGetValue(bindingId, out var cached)) return cached;
                return localMatrices[bindingId] = EvalTrackTransformMatrix(cur, bindingId, localTime);
            }

            (float[] Pos, float[] Rot, float[] Scale) EvalWorldTransform(string bindingId)
            {
                var mat = Matrix4x4.Identity;
                var curId = bindingId;
                var guard = 0;
                while (!string.IsNullOrWhiteSpace(curId) && guard++ < 16)
                {
                    mat = mat * EvalLocalMatrix(curId);
                    curId = bindingMap.TryGetValue(curId, out var pb) ? pb.Parent : null;
                }
                if (Matrix4x4.Decompose(mat, out var sVec, out var rQuat, out var tVec))
                {
                    return ([tVec.X, tVec.Y, tVec.Z], [rQuat.X, rQuat.Y, rQuat.Z, rQuat.W], [sVec.X, sVec.Y, sVec.Z]);
                }
                return ([0f, 0f, 0f], [0f, 0f, 0f, 1f], [1f, 1f, 1f]);
            }

            var activeCutCam = cur.Tracks
                .Where(tr => tr.Type == "cameraCut")
                .SelectMany(tr => tr.Sections)
                .FirstOrDefault(s => localTime >= s.Start - 1e-4 && localTime <= s.End + 1e-4 && !string.IsNullOrWhiteSpace(s.Binding))
                ?.Binding;

            foreach (var b in cur.Bindings)
            {
                ct.ThrowIfCancellationRequested();
                if (!winStart.HasValue && !IsSeqBindingVisible(cur, b.Id, localTime)) continue;
                var (pos, rot, scl) = EvalWorldTransform(b.Id);

                if (b.Kind == "camera")
                {
                    var fovSec = cur.Tracks
                        .Where(tr => tr.Type == "float" && string.Equals(tr.Binding, b.Id, StringComparison.OrdinalIgnoreCase) &&
                                     tr.Name.Contains("FieldOfView", StringComparison.OrdinalIgnoreCase))
                        .SelectMany(tr => tr.Sections)
                        .FirstOrDefault(s => localTime >= s.Start - 1e-4 && localTime <= s.End + 1e-4);
                    var fov = fovSec?.Channels?.Values.FirstOrDefault() is { } fovKeys
                        ? Math.Clamp(SampleSeqKeys(fovKeys, localTime, 40f), 10f, 120f)
                        : 40f;
                    var cam = new NormalizedCamera(
                        b.Id, b.Name, new NormalizedTransform(pos, rot, [1, 1, 1]), fov, 0.05f, 3000f);
                    if (string.Equals(b.Id, activeCutCam, StringComparison.OrdinalIgnoreCase))
                        cameras.Insert(0, cam);
                    else
                        cameras.Add(cam);
                }
                else if (b.Kind == "vfx" && !string.IsNullOrWhiteSpace(b.Model) && exportedVfx.Add(b.Model!))
                {
                    try
                    {
                        var vd = vfxReader.Read(b.Model!);
                        if (vd != null)
                        {
                            vfxSystems.Add(ToNormalizedVfx(vd, null));
                            foreach (var r in vd.Renderers)
                                if (r.Material != null) RegisterMaterial(r.Material, bundleDir, matList, texList);
                        }
                    }
                    catch { }
                }
                else if (!string.IsNullOrWhiteSpace(b.Model) && b.Model.EndsWith(".uasset", StringComparison.OrdinalIgnoreCase))
                {
                    var animSec = cur.Tracks
                        .Where(tr => tr.Type == "animation" &&
                                     (string.Equals(tr.Binding, b.Id, StringComparison.OrdinalIgnoreCase) ||
                                      (!string.IsNullOrWhiteSpace(b.Parent) && string.Equals(tr.Binding, b.Parent, StringComparison.OrdinalIgnoreCase))))
                        .SelectMany(tr => tr.Sections)
                        .Where(s => !string.IsNullOrWhiteSpace(s.Anim))
                        .OrderBy(s => localTime >= s.Start - 1e-4 && localTime <= s.End + 1e-4 ? 0 : 1)
                        .FirstOrDefault();
                    var animPath = animSec?.Anim;
                    var animPlayRate = (animSec?.PlayRate ?? 1.0) <= 0 ? 1.0 : (animSec?.PlayRate ?? 1.0);
                    var animLocalTime = animSec != null
                        ? Math.Max(0.0, (localTime - animSec.Start) * animPlayRate + (animSec.StartOffset ?? 0.0))
                        : 0.0;
                    var isCharacterSkel = b.Assemble &&
                        Path.GetFileNameWithoutExtension(b.Model!).StartsWith("SK_", StringComparison.OrdinalIgnoreCase) &&
                        (b.Model!.Contains("/CharRes/", StringComparison.OrdinalIgnoreCase) || b.Model!.Contains("/Role/", StringComparison.OrdinalIgnoreCase)) &&
                        !b.Model!.Contains("/Prop/", StringComparison.OrdinalIgnoreCase) &&
                        !b.Model!.Contains("/Weapon/", StringComparison.OrdinalIgnoreCase);

                    if (isCharacterSkel)
                    {
                        cachedSkelList ??= packages.Provider.Files.Keys
                            .Where(k => k.EndsWith(".uasset", StringComparison.OrdinalIgnoreCase) &&
                                        (k.Contains("/Meshes/", StringComparison.OrdinalIgnoreCase) || k.Contains("/Role/", StringComparison.OrdinalIgnoreCase)) &&
                                        Path.GetFileNameWithoutExtension(k).StartsWith("SK_", StringComparison.OrdinalIgnoreCase))
                            .ToArray();
                        var diag = CharacterAssemblyResolver.Resolve(packages, materials, cachedSkelList, [], b.Model!);
                        foreach (var comp in diag.Components.Where(c => c.State == "readable" && c.DefaultActive))
                        {
                            ct.ThrowIfCancellationRequested();
                            var geomKey = animPath != null ? $"{comp.Path}::{animPath}" : comp.Path;
                            if (!geometries.ContainsKey(geomKey))
                            {
                                var glbRel = ExportMeshGlb(comp.Path, null, null, geomKey, bundleDir, matList, texList, out var meta, null, animPath);
                                geometries[geomKey] = new NormalizedGeometryRef(
                                    geomKey, comp.Name, "skeletal",
                                    meta.Vertices, meta.Triangles, meta.Lods, meta.BoundsMin, meta.BoundsMax, glbRel,
                                    new AssetProvenance(GameEngineKind.Unreal, null, null, comp.Path, comp.Path, "USkeletalMesh"));
                            }
                            var seqNodeKey = $"{cur.Name}::{b.Id}";
                            if (!seenSeqNodeGeoms.Add($"{seqNodeKey}::{geomKey}")) continue;
                            var ext = animPath != null ? new Dictionary<string, object?>
                            {
                                ["animAsset"] = animPath,
                                ["animLocalTime"] = animLocalTime,
                                ["animStartTime"] = animSec!.Start,
                                ["animStartOffset"] = animSec.StartOffset ?? 0.0,
                                ["animPlayRate"] = animPlayRate,
                                ["seqNodeKey"] = seqNodeKey,
                            } : new Dictionary<string, object?> { ["seqNodeKey"] = seqNodeKey };
                            nodes.Add(new NormalizedSceneNode(
                                $"seq::{cur.Name}::{b.Id}::{comp.Name}", $"{b.Name}_{comp.Name}", "SequenceCharacterPart", comp.Role, "sequence", b.Parent,
                                new NormalizedTransform(pos, rot, scl), geomKey, null, 0, null,
                                new AssetProvenance(GameEngineKind.Unreal, null, null, comp.Path, comp.Path, "USkeletalMesh"),
                                ext));
                        }
                    }
                    else
                    {
                        var isSkeletal = Path.GetFileNameWithoutExtension(b.Model!).StartsWith("SK_", StringComparison.OrdinalIgnoreCase);
                        var useAnim = isSkeletal ? animPath : null;
                        var geomKey = useAnim != null ? $"{b.Model!}::{useAnim}" : b.Model!;
                        if (!geometries.ContainsKey(geomKey))
                        {
                            var glbRel = ExportMeshGlb(b.Model!, null, null, geomKey, bundleDir, matList, texList, out var meta, null, useAnim);
                            geometries[geomKey] = new NormalizedGeometryRef(
                                geomKey, b.Name, isSkeletal ? "skeletal" : "static",
                                meta.Vertices, meta.Triangles, meta.Lods, meta.BoundsMin, meta.BoundsMax, glbRel,
                                new AssetProvenance(GameEngineKind.Unreal, null, null, b.Model, b.Model, "LevelSequenceActor"));
                        }
                        var seqNodeKey = $"{cur.Name}::{b.Id}";
                        if (!seenSeqNodeGeoms.Add($"{seqNodeKey}::{geomKey}")) continue;
                        var ext = useAnim != null ? new Dictionary<string, object?>
                        {
                            ["animAsset"] = useAnim,
                            ["animLocalTime"] = animLocalTime,
                            ["animStartTime"] = animSec!.Start,
                            ["animStartOffset"] = animSec.StartOffset ?? 0.0,
                            ["animPlayRate"] = animPlayRate,
                            ["seqNodeKey"] = seqNodeKey,
                        } : new Dictionary<string, object?> { ["seqNodeKey"] = seqNodeKey };
                        nodes.Add(new NormalizedSceneNode(
                            $"seq::{cur.Name}::{b.Id}", b.Name, "SequenceActor", b.Kind, "sequence", b.Parent,
                            new NormalizedTransform(pos, rot, scl), geomKey, null, 0, null,
                            new AssetProvenance(GameEngineKind.Unreal, null, null, b.Model, b.Model, "LevelSequenceActor"),
                            ext));
                    }
                }
            }

            if (depth >= 4) return;
            foreach (var tr in cur.Tracks.Where(t => t.Type == "shot"))
            {
                var matching = (winStart.HasValue && winEnd.HasValue
                    ? tr.Sections.Where(s => s.End >= winStart.Value - 1e-4 && s.Start <= winEnd.Value + 1e-4 && !string.IsNullOrWhiteSpace(s.Sequence))
                    : tr.Sections.Where(s => localTime >= s.Start - 1e-4 && localTime <= s.End + 1e-4 && !string.IsNullOrWhiteSpace(s.Sequence)))
                    .ToList();
                if (matching.Count == 0)
                {
                    var fallback = tr.Sections.FirstOrDefault(s => !string.IsNullOrWhiteSpace(s.Sequence));
                    if (fallback != null) matching.Add(fallback);
                }
                foreach (var activeShot in matching)
                {
                    try
                    {
                        var child = sequenceReader?.Invoke(activeShot.Sequence!);
                        if (child != null)
                        {
                            var pr = (activeShot.PlayRate ?? 1.0) <= 0 ? 1.0 : activeShot.PlayRate!.Value;
                            var ovS = winStart.HasValue ? Math.Max(winStart.Value, activeShot.Start) : localTime;
                            var ovE = winEnd.HasValue ? Math.Min(winEnd.Value, activeShot.End) : localTime;
                            var sampleT = winStart.HasValue ? 0.5 * (ovS + ovE) : localTime;
                            var childTime = child.Start + (sampleT - activeShot.Start) * pr + (activeShot.StartOffset ?? 0);
                            double? childWs = winStart.HasValue ? child.Start + (ovS - activeShot.Start) * pr + (activeShot.StartOffset ?? 0) : null;
                            double? childWe = winEnd.HasValue ? child.Start + (ovE - activeShot.Start) * pr + (activeShot.StartOffset ?? 0) : null;
                            CollectSeqContent(child, childTime, depth + 1, childWs, childWe);
                        }
                    }
                    catch { }
                }
            }
        }

        if (seq != null)
            CollectSeqContent(seq, isVideoMode ? 0.5 * (vStart + vEnd) : evalTime, 0, isVideoMode ? vStart : null, isVideoMode ? vEnd : null);

        float[]? stageCenter = null;
        var nonZeroCams = cameras
            .Select(cm => cm.Transform.PositionMetersYUp)
            .Where(cp => cp[0] * cp[0] + cp[1] * cp[1] + cp[2] * cp[2] > 1f)
            .ToArray();
        if (nonZeroCams.Length > 0)
        {
            var xs = nonZeroCams.Select(p => p[0]).Order().ToArray();
            var ys = nonZeroCams.Select(p => p[1]).Order().ToArray();
            var zs = nonZeroCams.Select(p => p[2]).Order().ToArray();
            var mid = nonZeroCams.Length / 2;
            stageCenter = [xs[mid], ys[mid], zs[mid]];
        }
        if (stageCenter == null && env?.StageBounds?.Center is { Length: >= 3 } c && (c[0] * c[0] + c[1] * c[1] + c[2] * c[2] > 1.0))
            stageCenter = [(float)c[0], (float)c[1], (float)c[2]];

        NormalizedSceneGraph baseGraph;
        if (env?.PrimaryMapPath is { Length: > 0 } mapPath)
        {
            baseGraph = BuildMultiCellWorldGraph(mapPath, env.SelectedCells, stageCenter, 700, bundleDir, ct);
        }
        else
        {
            baseGraph = new NormalizedSceneGraph(
                SceneId: sequencePath,
                Title: Path.GetFileNameWithoutExtension(sequencePath),
                SourceEngine: GameEngineKind.Unreal,
                EngineVersion: "UE 5.4",
                BoundsMin: [-5, 0, -5],
                BoundsMax: [5, 3, 5],
                Nodes: [],
                Geometries: [],
                Materials: [],
                Textures: [],
                Cameras: [],
                Lights: [],
                VfxSystems: [],
                TimelineTracks: tracks,
                Warnings: ["No environment map resolved for sequence."]);
        }

        var mergedNodes = baseGraph.Nodes.ToList();
        mergedNodes.AddRange(nodes);
        foreach (var g in baseGraph.Geometries) geometries.TryAdd(g.MeshId, g);
        foreach (var m in baseGraph.Materials) matList.TryAdd(m.MaterialId, m);
        foreach (var tx in baseGraph.Textures) texList.TryAdd(tx.TextureId, tx);
        var mergedWarnings = baseGraph.Warnings.Concat(warnings).Distinct().ToList();

        object? sequenceTimeline = null;
        if (isVideoMode && seq != null)
        {
            var camFrames = new List<object>(frameCount);
            var actorFrames = new Dictionary<string, object?[]>(StringComparer.OrdinalIgnoreCase);

            void SampleFrame(SequenceInfo cur, double localTime, int depth, int fi, List<(float[] Pos, float[] Rot, float Fov, bool IsCut)> fCams)
            {
                if (depth > 4) return;
                var bMap = cur.Bindings.ToDictionary(b => b.Id, StringComparer.OrdinalIgnoreCase);
                var lMats = new Dictionary<string, Matrix4x4>(StringComparer.OrdinalIgnoreCase);
                Matrix4x4 EvalLocal(string bid)
                {
                    if (lMats.TryGetValue(bid, out var c)) return c;
                    return lMats[bid] = EvalTrackTransformMatrix(cur, bid, localTime);
                }
                (float[] Pos, float[] Rot, float[] Scale) EvalWorld(string bid)
                {
                    var mat = Matrix4x4.Identity;
                    var cid = bid;
                    var g = 0;
                    while (!string.IsNullOrWhiteSpace(cid) && g++ < 16)
                    {
                        mat = mat * EvalLocal(cid);
                        cid = bMap.TryGetValue(cid, out var pb) ? pb.Parent : null;
                    }
                    if (Matrix4x4.Decompose(mat, out var sv, out var rq, out var tv))
                        return ([tv.X, tv.Y, tv.Z], [rq.X, rq.Y, rq.Z, rq.W], [sv.X, sv.Y, sv.Z]);
                    return ([0f, 0f, 0f], [0f, 0f, 0f, 1f], [1f, 1f, 1f]);
                }

                var cutId = cur.Tracks
                    .Where(tr => tr.Type == "cameraCut")
                    .SelectMany(tr => tr.Sections)
                    .FirstOrDefault(s => localTime >= s.Start - 1e-4 && localTime <= s.End + 1e-4 && !string.IsNullOrWhiteSpace(s.Binding))
                    ?.Binding;

                foreach (var b in cur.Bindings)
                {
                    if (!IsSeqBindingVisible(cur, b.Id, localTime)) continue;
                    if (b.Kind == "camera")
                    {
                        var (p, r, _) = EvalWorld(b.Id);
                        var fovSec = cur.Tracks
                            .Where(tr => tr.Type == "float" && string.Equals(tr.Binding, b.Id, StringComparison.OrdinalIgnoreCase) &&
                                         tr.Name.Contains("FieldOfView", StringComparison.OrdinalIgnoreCase))
                            .SelectMany(tr => tr.Sections)
                            .FirstOrDefault(s => localTime >= s.Start - 1e-4 && localTime <= s.End + 1e-4);
                        var fov = fovSec?.Channels?.Values.FirstOrDefault() is { } fk
                            ? Math.Clamp(SampleSeqKeys(fk, localTime, 40f), 10f, 120f)
                            : 40f;
                        fCams.Add((p, r, fov, string.Equals(b.Id, cutId, StringComparison.OrdinalIgnoreCase)));
                    }
                    else if (!string.IsNullOrWhiteSpace(b.Model) && b.Model.EndsWith(".uasset", StringComparison.OrdinalIgnoreCase))
                    {
                        var (p, r, s) = EvalWorld(b.Id);
                        var key = $"{cur.Name}::{b.Id}";
                        if (!actorFrames.TryGetValue(key, out var arr))
                            actorFrames[key] = arr = new object?[frameCount];
                        var animSecs = cur.Tracks
                            .Where(tr => tr.Type == "animation" &&
                                         (string.Equals(tr.Binding, b.Id, StringComparison.OrdinalIgnoreCase) ||
                                          (!string.IsNullOrWhiteSpace(b.Parent) && string.Equals(tr.Binding, b.Parent, StringComparison.OrdinalIgnoreCase))))
                            .SelectMany(tr => tr.Sections)
                            .Where(sec => !string.IsNullOrWhiteSpace(sec.Anim))
                            .ToList();
                        var animSec = animSecs.LastOrDefault(sec => localTime >= sec.Start - 1e-4 && localTime <= sec.End + 1e-4)
                            ?? animSecs.LastOrDefault(sec => localTime >= sec.End)
                            ?? animSecs.FirstOrDefault();
                        var animT = animSec != null
                            ? Math.Max(0.0, (Math.Min(localTime, animSec.End) - animSec.Start) * ((animSec.PlayRate ?? 1.0) <= 0 ? 1.0 : animSec.PlayRate!.Value) + (animSec.StartOffset ?? 0.0))
                            : -1.0;
                        arr[fi] = new { visible = true, pos = p, rot = r, scale = s, animTime = animT };
                    }
                }

                if (depth >= 4) return;
                foreach (var tr in cur.Tracks.Where(t => t.Type == "shot"))
                {
                    foreach (var activeShot in tr.Sections.Where(s => localTime >= s.Start - 1e-4 && localTime <= s.End + 1e-4 && !string.IsNullOrWhiteSpace(s.Sequence)))
                    {
                        try
                        {
                            var child = sequenceReader?.Invoke(activeShot.Sequence!);
                            if (child != null)
                            {
                                var pr = (activeShot.PlayRate ?? 1.0) <= 0 ? 1.0 : activeShot.PlayRate!.Value;
                                var childTime = child.Start + (localTime - activeShot.Start) * pr + (activeShot.StartOffset ?? 0);
                                SampleFrame(child, childTime, depth + 1, fi, fCams);
                            }
                        }
                        catch { }
                    }
                }
            }

            for (var fi = 0; fi < frameCount; fi++)
            {
                ct.ThrowIfCancellationRequested();
                var t = Math.Min(vEnd - 1e-4, vStart + fi / fps);
                var fCams = new List<(float[] Pos, float[] Rot, float Fov, bool IsCut)>();
                SampleFrame(seq, t, 0, fi, fCams);
                var chosen = fCams.LastOrDefault(x => x.IsCut);
                if (chosen.Pos == null && fCams.Count > 0) chosen = fCams[0];
                if (chosen.Pos == null && cameras.Count > 0)
                    chosen = (cameras[0].Transform.PositionMetersYUp, cameras[0].Transform.RotationQuatYUp, cameras[0].HorizontalFovDegrees, false);
                if (chosen.Pos != null)
                    camFrames.Add(new { t, pos = chosen.Pos, rot = chosen.Rot, fov = chosen.Fov });
            }

            sequenceTimeline = new
            {
                fps,
                startSec = vStart,
                endSec = vEnd,
                frameCount = camFrames.Count,
                cameraFrames = camFrames,
                actorFrames,
            };
        }

        return baseGraph with
        {
            SceneId = sequencePath,
            Title = Path.GetFileNameWithoutExtension(sequencePath),
            Nodes = mergedNodes,
            Geometries = geometries.Values.ToArray(),
            Materials = matList.Values.ToArray(),
            Textures = texList.Values.ToArray(),
            Cameras = cameras,
            VfxSystems = vfxSystems,
            TimelineTracks = tracks,
            Warnings = mergedWarnings,
            EngineExtensions = new Dictionary<string, object?>
            {
                ["environmentStatus"] = env?.ResolutionStatus ?? "none",
                ["environmentMap"] = env?.PrimaryMapPath,
                ["environmentMethod"] = env?.Method ?? "none",
                ["evalTimeSeconds"] = evalTime,
                ["sequenceTimeline"] = sequenceTimeline,
            },
        };
    }

    private static NormalizedVfx ToNormalizedVfx(NiagaraVfxSystemData data, string? attachSocket) =>
        new(
            data.AssetPath,
            data.Name,
            data.Kind,
            attachSocket,
            data.Emitters,
            data.Renderers.Select(r => new NormalizedVfxRenderer(
                r.RendererKind, r.RawType, r.Name, r.Material?.Name ?? r.MaterialFilePath ?? r.MaterialObjectPath,
                r.MeshFilePath ?? r.MeshObjectPath, r.SubImageSize, r.SpawnRate,
                r.LifetimeMin, r.LifetimeMax, r.InitialSize, r.Color, r.SimulationStatus, r.Warnings,
                r.EmitterName, r.SimTarget, r.IsLooping, r.BurstCount,
                new Dictionary<string, object?>
                {
                    ["emitterMode"] = r.EmitterMode,
                    ["localSpace"] = r.LocalSpace,
                    ["loopBehavior"] = r.LoopBehavior,
                    ["loopDuration"] = r.LoopDuration,
                    ["moduleCount"] = r.Modules?.Count ?? 0,
                    ["curveCount"] = r.Curves?.Count ?? 0,
                    ["features"] = r.Features,
                })).ToArray(),
            new AssetProvenance(GameEngineKind.Unreal, null, null, data.AssetPath, data.AssetPath, data.Kind));

    internal string? ExportWorldMeshGlb(
        string? filePath,
        string? umapPath,
        int? embeddedIndex,
        string meshId,
        string? bundleDir,
        Dictionary<string, NormalizedMaterial> matList,
        Dictionary<string, NormalizedTextureRef> texList,
        out (int Vertices, int Triangles, int Lods, float[]? BoundsMin, float[]? BoundsMax) meta) =>
        ExportMeshGlb(filePath, umapPath, embeddedIndex, meshId, bundleDir, matList, texList, out meta, null);

    private string? ExportMeshGlb(
        string? filePath,
        string? umapPath,
        int? embeddedIndex,
        string meshId,
        string? bundleDir,
        Dictionary<string, NormalizedMaterial> matList,
        Dictionary<string, NormalizedTextureRef> texList,
        out (int Vertices, int Triangles, int Lods, float[]? BoundsMin, float[]? BoundsMax) meta,
        Action<MeshData>? onMeshLoaded = null,
        string? animPath = null)
    {
        meta = (0, 0, 0, null, null);
        try
        {
            MeshData? mesh = null;
            if (embeddedIndex.HasValue && umapPath != null)
            {
                if (meshId.StartsWith("landscape:", StringComparison.OrdinalIgnoreCase) ||
                    meshId.Contains("::landscape:", StringComparison.OrdinalIgnoreCase))
                {
                    mesh = LandscapeReader.ReadComponentMesh(packages, materials, umapPath, embeddedIndex.Value);
                }
                else
                {
                    mesh = worldReader.ReadEmbeddedStaticMesh(umapPath, embeddedIndex.Value);
                }
                if (mesh == null && !string.IsNullOrWhiteSpace(bundleDir))
                {
                    var dmdl = worldReader.ReadEmbeddedStaticMeshDmdl(umapPath, embeddedIndex.Value);
                    if (dmdl != null)
                        File.WriteAllBytes(Path.Combine(bundleDir, SanitizeName(meshId) + ".dmdl"), dmdl);
                }
            }
            else if (!string.IsNullOrWhiteSpace(filePath))
            {
                var fn = Path.GetFileNameWithoutExtension(filePath);
                if (fn.StartsWith("SK_", StringComparison.OrdinalIgnoreCase))
                    mesh = new SkeletalMeshConverter(packages, materials).Convert(filePath);
                else
                    mesh = new StaticMeshConverter(packages, materials).Convert(filePath);
            }
            if (mesh == null || mesh.Lods.Count == 0) return null;
            onMeshLoaded?.Invoke(mesh);

            var lod0 = mesh.Lods[0];
            meta = (lod0.VertexCount, lod0.Index.Length / 3, mesh.Lods.Count, mesh.Bounds().Min, mesh.Bounds().Max);

            foreach (var m in mesh.Materials)
                RegisterMaterial(m, bundleDir, matList, texList);

            if (string.IsNullOrWhiteSpace(bundleDir)) return null;
            var meshStem = Path.GetFileNameWithoutExtension(filePath ?? meshId);
            var animStem = !string.IsNullOrWhiteSpace(animPath) ? "_" + Path.GetFileNameWithoutExtension(animPath) : "";
            var shortHash = Convert.ToHexString(System.Security.Cryptography.SHA1.HashData(System.Text.Encoding.UTF8.GetBytes(meshId)))[..8];
            var glbName = !string.IsNullOrWhiteSpace(animPath)
                ? SanitizeName($"{shortHash}_{meshStem}{animStem}") + ".glb"
                : SanitizeName(meshId) + ".glb";
            var glbFull = Path.Combine(bundleDir, glbName);
            if (!File.Exists(glbFull))
            {
                AnimData? animData = null;
                if (!string.IsNullOrWhiteSpace(animPath) && mesh.Bones.Count > 0)
                {
                    try { animData = new AnimSequenceConverter(packages).Convert(animPath); }
                    catch { animData = null; }
                }
                byte[]? TexPng(string texPath)
                {
                    try
                    {
                        var tex = packages.First<CUE4Parse.UE4.Assets.Exports.Texture.UTexture>(texPath);
                        return tex == null ? null : TextureConverter.ToPng(tex, 1024);
                    }
                    catch { return null; }
                }
                var glb = GltfExport.ToGlb(mesh, TexPng, animData);
                File.WriteAllBytes(glbFull, glb);
            }
            return glbName;
        }
        catch { return null; }
    }

    private void RegisterMaterial(
        MaterialInfo m,
        string? bundleDir,
        Dictionary<string, NormalizedMaterial> matList,
        Dictionary<string, NormalizedTextureRef> texList)
    {
        var key = m.Name;
        if (matList.ContainsKey(key)) return;

        var extraTex = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        var scalarParams = new Dictionary<string, float>(StringComparer.OrdinalIgnoreCase);
        var vectorParams = new Dictionary<string, float[]>(StringComparer.OrdinalIgnoreCase);
        var texArrayMeta = new Dictionary<string, object>();
        var evidenceTags = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
        {
            ["ShaderProfile"] = m.ShaderProfile is "characterToon" or "characterPantyhose" or "characterFace" or "characterSkin" or "characterEye" or "eyeAdditive" or "eyeCornea" or "eyeModulate" or "characterReactor" or "hair" or "frontHair"
                ? "Verified"
                : "Inferred"
        };

        void TryExportTextureArray(string paramName, string? texFile)
        {
            if (string.IsNullOrWhiteSpace(texFile) || string.IsNullOrWhiteSpace(bundleDir)) return;
            try
            {
                var arr = packages.First<CUE4Parse.UE4.Assets.Exports.Texture.UTexture2DArray>(texFile);
                if (arr == null) return;
                var info = TextureArrayConverter.Inspect(arr);
                if (info == null || info.SliceCount <= 0) return;

                var exportedSlices = new List<string>();
                var limit = Math.Min(info.SliceCount, 8);
                for (var s = 0; s < limit; s++)
                {
                    var slicePng = TextureArrayConverter.ToPng(arr, s, 1024);
                    if (slicePng == null || slicePng.Length == 0) continue;
                    var rel = $"tex_{SanitizeName(texFile)}_slice{s}.png";
                    var full = Path.Combine(bundleDir, rel);
                    if (!File.Exists(full)) File.WriteAllBytes(full, slicePng);
                    extraTex[$"{paramName}_Slice{s}"] = rel;
                    exportedSlices.Add(rel);
                }
                if (exportedSlices.Count > 0)
                {
                    texArrayMeta[paramName] = new
                    {
                        info.Width,
                        info.Height,
                        info.SliceCount,
                        info.PixelFormat,
                        info.MipCount,
                        exportedSlices,
                    };
                    evidenceTags[$"TextureArray:{paramName}"] = "Verified";
                }
            }
            catch { }
        }

        if (m.BaseColor != null)
            TryExportTextureArray("BaseMap", m.BaseColor);
        if (m.Normal != null)
            TryExportTextureArray("NormalMap", m.Normal);
        if (m.Orm != null)
            TryExportTextureArray("MRA", m.Orm);

        var collected = materials.TryGetCollected(m.Name);
        if (collected != null)
        {
            foreach (var (tName, tObjPath) in collected.Textures.Take(collected.InstanceTextures))
            {
                var normName = MaterialRules.Normalize(tName);
                var isCharExtra = normName is "lightingblendmask" or "sdfshadowmap" or "dynamicallyao" or "sdfspecularmap"
                    or "specularmask" or "detailnormalmap" or "matcapmap" or "dropmatcap" or "centraltex"
                    or "flowlightcolortex" or "flowlightmask" or "offsetshadowmask" or "promotionmask"
                    || normName.Contains("sdf") || normName.Contains("aniso") || normName.Contains("lbmask");
                var isWorldExtra = normName.Contains("colorcard") || normName.Contains("dirt") || normName.Contains("waterstain")
                    || normName.Contains("texarray") || normName.Contains("mask") || normName.Contains("dissolve")
                    || normName.Contains("distortion") || normName.Contains("noise") || normName.Contains("flow");
                if (isCharExtra || isWorldExtra)
                {
                    var texFile = packages.FilePath(tObjPath);
                    if (texFile != null)
                    {
                        var isSrgb = normName is "matcapmap" or "dropmatcap" or "centraltex" or "flowlightcolortex" or "flowlightmask" || normName.Contains("colorcard") || normName.Contains("texarray");
                        var exported = ExportTexturePng(texFile, bundleDir, texList, isSrgb);
                        if (exported != null)
                        {
                            extraTex[tName] = exported;
                            evidenceTags[$"Texture:{tName}"] = "Verified";
                        }
                        if (normName.Contains("texarray") || tObjPath.Contains("TexArray", StringComparison.OrdinalIgnoreCase))
                            TryExportTextureArray(tName, texFile);
                    }
                }
            }

            foreach (var (sName, sVal) in collected.Scalars)
            {
                if (sName.Contains("DividingLine", StringComparison.OrdinalIgnoreCase) ||
                    sName.Contains("RimLight", StringComparison.OrdinalIgnoreCase) ||
                    sName.Contains("PowerRim", StringComparison.OrdinalIgnoreCase) ||
                    sName.Contains("Specular", StringComparison.OrdinalIgnoreCase) ||
                    sName.Contains("Roughness", StringComparison.OrdinalIgnoreCase) ||
                    sName.Contains("Normal Intensity", StringComparison.OrdinalIgnoreCase) ||
                    sName.Contains("Outline", StringComparison.OrdinalIgnoreCase) ||
                    sName.Contains("Scatter", StringComparison.OrdinalIgnoreCase) ||
                    sName.Contains("Central Tex", StringComparison.OrdinalIgnoreCase) ||
                    sName.Contains("Dirt", StringComparison.OrdinalIgnoreCase) ||
                    sName.Contains("WaterStain", StringComparison.OrdinalIgnoreCase) ||
                    sName.Contains("ColorCard", StringComparison.OrdinalIgnoreCase) ||
                    sName.Contains("Slice", StringComparison.OrdinalIgnoreCase) ||
                    sName.Contains("Array", StringComparison.OrdinalIgnoreCase) ||
                    sName.Contains("OpacityBrow", StringComparison.OrdinalIgnoreCase) ||
                    sName.Contains("Aniso", StringComparison.OrdinalIgnoreCase) ||
                    sName.Contains("SDF", StringComparison.OrdinalIgnoreCase) ||
                    sName.Contains("FaceShadow", StringComparison.OrdinalIgnoreCase) ||
                    sName.Contains("TexArray", StringComparison.OrdinalIgnoreCase) ||
                    sName.Contains("Dissolve", StringComparison.OrdinalIgnoreCase) ||
                    sName.Contains("Distortion", StringComparison.OrdinalIgnoreCase) ||
                    sName.Contains("Emissive", StringComparison.OrdinalIgnoreCase) ||
                    sName.Contains("Fresnel", StringComparison.OrdinalIgnoreCase) ||
                    sName.Contains("Speed", StringComparison.OrdinalIgnoreCase) ||
                    sName.Equals("Opacity", StringComparison.OrdinalIgnoreCase) ||
                    sName.Equals("Metallic", StringComparison.OrdinalIgnoreCase))
                {
                    scalarParams[sName] = sVal;
                }
            }

            foreach (var (vName, vVal) in collected.Vectors)
            {
                if (vName.Contains("Color", StringComparison.OrdinalIgnoreCase) ||
                    vName.Contains("Tint", StringComparison.OrdinalIgnoreCase))
                {
                    vectorParams[vName] = [vVal.R, vVal.G, vVal.B, vVal.A];
                }
            }
        }

        if (m.BaseColor != null) evidenceTags["BaseColor"] = "Verified";
        if (m.Normal != null) evidenceTags["Normal"] = "Verified";
        if (m.Orm != null) evidenceTags["ORM"] = "Verified";
        if (m.Emissive != null) evidenceTags["Emissive"] = "Verified";

        var matExt = new Dictionary<string, object?>();
        if (texArrayMeta.Count > 0) matExt["textureArrays"] = texArrayMeta;
        if (m.UvTransform != null) matExt["uvTransform"] = m.UvTransform;
        if (m.Flipbook != null) matExt["flipbook"] = m.Flipbook;
        if (m.Fresnel != null) matExt["fresnel"] = m.Fresnel;
        if (m.FrontHairOpacity.HasValue) matExt["frontHairOpacity"] = m.FrontHairOpacity.Value;
        if (m.Warnings is { Count: > 0 }) matExt["warnings"] = m.Warnings;

        matList[key] = new NormalizedMaterial(
            key, m.Name, m.ParentPath, m.Blend, m.ShadingModel, m.ShaderProfile,
            m.DoubleSided, m.AlphaCutoff, m.Color, m.Metallic, m.Roughness, m.EmissiveColor,
            ExportTexturePng(m.BaseColor, bundleDir, texList, true),
            ExportTexturePng(m.Normal, bundleDir, texList, false),
            ExportTexturePng(m.Orm, bundleDir, texList, false),
            m.OrmLayout,
            ExportTexturePng(m.Emissive, bundleDir, texList, true),
            ExportTexturePng(m.EmissiveMask, bundleDir, texList, false),
            ExportTexturePng(m.Opacity, bundleDir, texList, false),
            [],
            new AssetProvenance(GameEngineKind.Unreal, null, null, m.ParentPath, m.Name, "UMaterialInterface"),
            matExt.Count > 0 ? matExt : null,
            m.ShaderProfile,
            extraTex.Count > 0 ? extraTex : null,
            scalarParams.Count > 0 ? scalarParams : null,
            vectorParams.Count > 0 ? vectorParams : null,
            evidenceTags);
    }

    private bool TryResolveSocketTransform(string rootSkelMeshPath, string socketOrBoneName, out NormalizedTransform resolved)
    {
        resolved = new NormalizedTransform([0, 0, 0], [0, 0, 0, 1], [1, 1, 1]);
        try
        {
            var sk = packages.First<USkeletalMesh>(rootSkelMeshPath);
            if (sk?.ReferenceSkeleton?.FinalRefBoneInfo is not { Length: > 0 } boneInfo ||
                sk.ReferenceSkeleton.FinalRefBonePose is not { Length: > 0 } bonePose)
                return false;

            var worldMats = new Matrix4x4[boneInfo.Length];
            var boneIndexByName = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
            for (var i = 0; i < boneInfo.Length; i++)
            {
                var name = boneInfo[i].Name.Text;
                boneIndexByName.TryAdd(name, i);
                var t = bonePose[i];
                var p = Coord.Position(t.Translation);
                var r = Coord.Rotation(t.Rotation);
                var s = Coord.Scale(t.Scale3D);
                var local = Matrix4x4.CreateScale(s[0], s[1], s[2])
                          * Matrix4x4.CreateFromQuaternion(new Quaternion(r[0], r[1], r[2], r[3]))
                          * Matrix4x4.CreateTranslation(p[0], p[1], p[2]);
                var parent = boneInfo[i].ParentIndex;
                worldMats[i] = parent >= 0 && parent < i ? local * worldMats[parent] : local;
            }

            Matrix4x4 targetMat;
            if (boneIndexByName.TryGetValue(socketOrBoneName, out var directIdx))
            {
                targetMat = worldMats[directIdx];
            }
            else
            {
                var skel = sk.Skeleton.Load<USkeleton>();
                var sockets = (sk.Sockets ?? []).Concat(skel?.Sockets ?? [])
                    .Select(s => s?.Load<USkeletalMeshSocket>())
                    .Where(s => s != null);
                var sock = sockets.FirstOrDefault(s =>
                    s!.SocketName.Text.Equals(socketOrBoneName, StringComparison.OrdinalIgnoreCase) ||
                    s.SocketName.Text.Equals("soc_" + socketOrBoneName, StringComparison.OrdinalIgnoreCase));
                if (sock == null || !boneIndexByName.TryGetValue(sock.BoneName.Text, out var bIdx))
                    return false;

                var p = Coord.Position(sock.RelativeLocation);
                var q = Coord.Rotation(sock.RelativeRotation.Quaternion());
                var s = Coord.Scale(sock.RelativeScale);
                var rel = Matrix4x4.CreateScale(s[0], s[1], s[2])
                        * Matrix4x4.CreateFromQuaternion(new Quaternion(q[0], q[1], q[2], q[3]))
                        * Matrix4x4.CreateTranslation(p[0], p[1], p[2]);
                targetMat = rel * worldMats[bIdx];
            }

            if (Matrix4x4.Decompose(targetMat, out var ds, out var dr, out var dp))
            {
                resolved = new NormalizedTransform(
                    [dp.X, dp.Y, dp.Z],
                    [dr.X, dr.Y, dr.Z, dr.W],
                    [ds.X, ds.Y, ds.Z]);
                return true;
            }
        }
        catch { }
        return false;
    }

    private NormalizedTransform ResolveSocketTransform(string rootSkelMeshPath, string socketOrBoneName) =>
        TryResolveSocketTransform(rootSkelMeshPath, socketOrBoneName, out var resolved)
            ? resolved
            : new NormalizedTransform([0, 0, 0], [0, 0, 0, 1], [1, 1, 1]);

    private string? ExportTexturePng(string? texPath, string? bundleDir, Dictionary<string, NormalizedTextureRef> texList, bool srgb)
    {
        if (string.IsNullOrWhiteSpace(texPath)) return null;
        if (texList.TryGetValue(texPath, out var existing)) return existing.ExportedPngPath ?? texPath;

        string? pngRel = null;
        int w = 0, h = 0;
        string fmt = "unknown";
        if (!string.IsNullOrWhiteSpace(bundleDir))
        {
            try
            {
                var tex = packages.First<CUE4Parse.UE4.Assets.Exports.Texture.UTexture>(texPath);
                if (tex != null)
                {
                    w = tex.PlatformData?.SizeX ?? 0;
                    h = tex.PlatformData?.SizeY ?? 0;
                    fmt = tex.Format.ToString();
                    pngRel = "tex_" + SanitizeName(texPath) + ".png";
                    var full = Path.Combine(bundleDir, pngRel);
                    if (!File.Exists(full))
                        File.WriteAllBytes(full, TextureConverter.ToPng(tex, 1024));
                }
            }
            catch { pngRel = null; }
        }

        texList[texPath] = new NormalizedTextureRef(
            texPath, Path.GetFileNameWithoutExtension(texPath), texPath, pngRel, w, h, srgb, !srgb, fmt,
            new AssetProvenance(GameEngineKind.Unreal, null, null, texPath, texPath, "UTexture2D"));
        return pngRel ?? texPath;
    }

    private static string SanitizeName(string s)
    {
        var invalid = Path.GetInvalidFileNameChars();
        var clean = new string(s.Select(c => invalid.Contains(c) || c is '/' or '\\' or ':' or '.' ? '_' : c).ToArray());
        return clean.Length > 80 ? clean[^80..] : clean;
    }
}

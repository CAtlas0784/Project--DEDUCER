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
            "sequence" => BuildSequenceGraph(query.AssetPath, bundleDir, ct),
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

        void IngestMap(string map)
        {
            if (!ingestedMaps.Add(map) || nodes.Count >= maxNodes) return;
            try
            {
                var page = worldReader.ReadPage(map, 0, Math.Min(300, maxNodes - nodes.Count));
                var meshById = page.MeshCatalog.ToDictionary(m => m.MeshId, StringComparer.OrdinalIgnoreCase);
                foreach (var r in page.Renderables)
                {
                    if (nodes.Count >= maxNodes) break;
                    ct.ThrowIfCancellationRequested();

                    string? glbPath = null;
                    if (r.MeshId != null && meshById.TryGetValue(r.MeshId, out var mRef) && mRef.State == "readable")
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
                        var take = Math.Min(r.InstanceTransforms.Length / 10, 500);
                        instTransforms = new List<NormalizedTransform>(take);
                        for (var i = 0; i < take; i++)
                        {
                            var o = i * 10;
                            instTransforms.Add(new NormalizedTransform(
                                [r.InstanceTransforms[o], r.InstanceTransforms[o + 1], r.InstanceTransforms[o + 2]],
                                [r.InstanceTransforms[o + 3], r.InstanceTransforms[o + 4], r.InstanceTransforms[o + 5], r.InstanceTransforms[o + 6]],
                                [r.InstanceTransforms[o + 7], r.InstanceTransforms[o + 8], r.InstanceTransforms[o + 9]]));
                        }
                    }

                    nodes.Add(new NormalizedSceneNode(
                        r.Id, r.ComponentName, r.ActorClass, r.ComponentClass, r.SourceTag ?? "Persistent", r.ParentComponentId,
                        new NormalizedTransform(r.Position, r.Rotation, r.Scale),
                        r.MeshId, r.OverrideMaterials, r.InstanceCount, instTransforms,
                        new AssetProvenance(GameEngineKind.Unreal, null, page.ContainerName, page.MapPath, r.Id, r.ComponentClass)));
                }
            }
            catch (Exception ex)
            {
                warnings.Add($"Cell {map}: {ex.Message}");
            }
        }

        foreach (var cell in selectedCells.Take(6))
            IngestMap(cell);

        int GlbNodeCount() => nodes.Count(n => n.MeshId != null && geometries.TryGetValue(n.MeshId, out var g) && g.GlbAssetPath != null);

        if (GlbNodeCount() < 12)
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
                if (GlbNodeCount() >= 24 || nodes.Count >= maxNodes) break;
                IngestMap(c);
            }
        }

        if (nodes.Count == 0)
            IngestMap(primaryMapPath);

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
                ["simulationStatus"] = "Material+Mesh+SubUV Approximated (No Native Niagara VM)",
            });
    }

    private NormalizedSceneGraph BuildSequenceGraph(string sequencePath, string? bundleDir, CancellationToken ct)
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

        if (env?.PrimaryMapPath is { Length: > 0 } mapPath)
        {
            var stageCenter = env.StageBounds?.Center is { Length: >= 3 } c
                ? new[] { (float)c[0], (float)c[1], (float)c[2] }
                : null;
            var worldGraph = BuildMultiCellWorldGraph(mapPath, env.SelectedCells, stageCenter, 150, bundleDir, ct);
            return worldGraph with
            {
                SceneId = sequencePath,
                Title = Path.GetFileNameWithoutExtension(sequencePath),
                TimelineTracks = tracks,
                EngineExtensions = new Dictionary<string, object?>
                {
                    ["environmentStatus"] = env.ResolutionStatus,
                    ["environmentMap"] = env.PrimaryMapPath,
                    ["environmentMethod"] = env.Method,
                },
            };
        }

        return new NormalizedSceneGraph(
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
                r.LifetimeMin, r.LifetimeMax, r.InitialSize, r.Color, r.SimulationStatus, r.Warnings)).ToArray(),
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
        Action<MeshData>? onMeshLoaded = null)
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
            var glbName = SanitizeName(meshId) + ".glb";
            var glbFull = Path.Combine(bundleDir, glbName);
            if (!File.Exists(glbFull))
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
                var glb = GltfExport.ToGlb(mesh, TexPng);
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

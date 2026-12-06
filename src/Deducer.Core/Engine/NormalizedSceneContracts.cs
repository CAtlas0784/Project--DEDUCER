namespace Deducer.Core.Engine;

/// <summary>
/// Engine-agnostic provenance metadata linking any normalized scene element back to its original package and container.
/// </summary>
public sealed record AssetProvenance(
    GameEngineKind SourceEngine,
    string? SourceBuild,
    string? ContainerName,
    string? PackagePath,
    string? ObjectPath,
    string? ExportClass,
    string State = "readable");

/// <summary>
/// Preserves both engine-native transform values (e.g. UE cm Z-up or Unity m Y-up LH) and
/// canonical right-handed Y-up meter coordinates for interchange.
/// </summary>
public sealed record NormalizedTransform(
    float[] PositionMetersYUp,
    float[] RotationQuatYUp,
    float[] ScaleYUp,
    float[]? NativePosition = null,
    float[]? NativeRotation = null,
    float[]? NativeScale = null,
    string NativeCoordinateSystem = "Unreal_ZUp_Cm_LH");

public sealed record NormalizedGeometryRef(
    string MeshId,
    string Name,
    string Kind, // static | skeletal | landscape | procedural
    int VertexCount,
    int TriangleCount,
    int LodCount,
    float[]? BoundsMin,
    float[]? BoundsMax,
    string? GlbAssetPath,
    AssetProvenance Provenance,
    IReadOnlyDictionary<string, object?>? EngineExtensions = null);

public sealed record NormalizedTextureRef(
    string TextureId,
    string Name,
    string? PackagePath,
    string? ExportedPngPath,
    int Width,
    int Height,
    bool Srgb,
    bool IsNormalMap,
    string PixelFormat,
    AssetProvenance Provenance);

public sealed record NormalizedMaterial(
    string MaterialId,
    string Name,
    string? ParentPath,
    string BlendMode,
    string ShadingModel,
    string ShaderProfile,
    bool DoubleSided,
    float AlphaCutoff,
    float[] BaseColorTint,
    float Metallic,
    float Roughness,
    float[]? EmissiveColor,
    string? BaseColorTexture,
    string? NormalTexture,
    string? OrmTexture,
    string? OrmLayout,
    string? EmissiveTexture,
    string? EmissiveMaskTexture,
    string? OpacityTexture,
    IReadOnlyList<EngineFeatureStatus> CapabilityClassifications,
    AssetProvenance Provenance,
    IReadOnlyDictionary<string, object?>? EngineExtensions = null,
    string? SemanticClass = null,
    IReadOnlyDictionary<string, string>? ExtraTextures = null,
    IReadOnlyDictionary<string, float>? ScalarParams = null,
    IReadOnlyDictionary<string, float[]>? VectorParams = null,
    IReadOnlyDictionary<string, string>? EvidenceTags = null);

public sealed record NormalizedSkeleton(
    string SkeletonId,
    string Name,
    IReadOnlyList<NormalizedBone> Bones,
    AssetProvenance Provenance);

public sealed record NormalizedBone(
    string Name,
    int ParentIndex,
    NormalizedTransform LocalTransform);

public sealed record NormalizedAnimation(
    string AnimationId,
    string Name,
    float DurationSeconds,
    float Fps,
    int FrameCount,
    string AdditiveMode,
    AssetProvenance Provenance,
    IReadOnlyDictionary<string, object?>? EngineExtensions = null);

public sealed record NormalizedCamera(
    string CameraId,
    string Name,
    NormalizedTransform Transform,
    float HorizontalFovDegrees,
    float NearClipMeters,
    float FarClipMeters,
    float? FocalLengthMm = null);

public sealed record NormalizedLight(
    string LightId,
    string Name,
    string Kind, // directional | point | spot | skylight
    NormalizedTransform Transform,
    float[] ColorRgb,
    float Intensity,
    float? RadiusMeters = null);

public sealed record NormalizedVfx(
    string VfxId,
    string Name,
    string SystemKind, // NiagaraSystem | UnityParticleSystem | Custom
    string? AttachSocket,
    IReadOnlyList<string> Emitters,
    IReadOnlyList<NormalizedVfxRenderer> Renderers,
    AssetProvenance Provenance,
    IReadOnlyDictionary<string, object?>? EngineExtensions = null);

public sealed record NormalizedVfxRenderer(
    string RendererKind, // sprite | mesh | ribbon | beam | light | other
    string RawType,
    string Name,
    string? MaterialPath,
    string? MeshPath,
    float[] SubImageSize,
    float? SpawnRate,
    float? LifetimeMin,
    float? LifetimeMax,
    float[]? InitialSize,
    float[]? ColorRgba,
    string SimulationStatus,
    IReadOnlyList<string> Warnings,
    string? EmitterName = null,
    string? SimTarget = null,
    bool? IsLooping = null,
    int? BurstCount = null,
    IReadOnlyDictionary<string, object?>? EngineExtensions = null);

public sealed record NormalizedTimelineTrack(
    string TrackId,
    string? BindingId,
    string TrackType,
    string RawType,
    string Name,
    float StartSeconds,
    float EndSeconds,
    IReadOnlyDictionary<string, object?>? EngineExtensions = null);

public sealed record NormalizedSceneNode(
    string NodeId,
    string Name,
    string ActorClass,
    string ComponentClass,
    string Layer,
    string? ParentNodeId,
    NormalizedTransform Transform,
    string? MeshId,
    IReadOnlyList<string?>? MaterialOverrides,
    int InstanceCount,
    IReadOnlyList<NormalizedTransform>? InstanceTransforms,
    AssetProvenance Provenance,
    IReadOnlyDictionary<string, object?>? EngineExtensions = null);

public sealed record NormalizedSceneGraph(
    string SceneId,
    string Title,
    GameEngineKind SourceEngine,
    string EngineVersion,
    float[] BoundsMin,
    float[] BoundsMax,
    IReadOnlyList<NormalizedSceneNode> Nodes,
    IReadOnlyList<NormalizedGeometryRef> Geometries,
    IReadOnlyList<NormalizedMaterial> Materials,
    IReadOnlyList<NormalizedTextureRef> Textures,
    IReadOnlyList<NormalizedCamera> Cameras,
    IReadOnlyList<NormalizedLight> Lights,
    IReadOnlyList<NormalizedVfx> VfxSystems,
    IReadOnlyList<NormalizedTimelineTrack> TimelineTracks,
    IReadOnlyList<string> Warnings,
    IReadOnlyDictionary<string, object?>? EngineExtensions = null);

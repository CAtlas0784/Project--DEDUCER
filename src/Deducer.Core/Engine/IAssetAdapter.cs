namespace Deducer.Core.Engine;

public sealed record AssetAdapterQuery(
    string AssetPath,
    string Kind, // world | character | material | vfx | sequence | animation
    int MaxNodes = 2000,
    bool IncludeInstances = true,
    string? BundleExportDir = null,
    float[]? RegionCenterMeters = null,
    float HalfExtentMeters = 64f,
    int MaxCells = 6,
    int RingCount = 0,
    float RingStepMeters = 64f,
    bool IncludeLandscape = true,
    string? TargetMeshPath = null,
    float? EvalTimeSeconds = null,
    float? VideoStartSeconds = null,
    float? VideoEndSeconds = null,
    float? VideoFps = null);

/// <summary>
/// Engine-specific asset adapter boundary. Implementations translate engine-native packages
/// (Unreal IoStore/uasset, Unity AssetBundles/serialized assets, etc.) into normalized scene graphs
/// while preserving original engine metadata and provenance.
/// </summary>
public interface IAssetAdapter
{
    AssetAdapterDescriptor Descriptor { get; }
    bool CanHandle(string gameDir);
    string? DetectGameVersion(string gameDir);
    Task<NormalizedSceneGraph> BuildNormalizedSceneAsync(AssetAdapterQuery query, CancellationToken ct = default);
}

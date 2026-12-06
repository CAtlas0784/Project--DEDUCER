using System.Text.Json.Serialization;

namespace Deducer.Core.Engine;

[JsonConverter(typeof(JsonStringEnumConverter))]
public enum GameEngineKind
{
    Unreal,
    Unity,
    Custom,
}

[JsonConverter(typeof(JsonStringEnumConverter))]
public enum FeatureSupportStatus
{
    Native,
    Reconstructed,
    Approximated,
    Unsupported,
    NotValidated,
    Blocked,
}

[JsonConverter(typeof(JsonStringEnumConverter))]
public enum RendererAvailability
{
    Available,
    BundleExportOnly,
    MissingRuntime,
    NotValidated,
    Error,
}

public sealed record EngineFeatureStatus(
    string Feature,
    FeatureSupportStatus Status,
    string Note);

public sealed record AssetAdapterDescriptor(
    string Id,
    string DisplayName,
    GameEngineKind Engine,
    string VersionSupport,
    FeatureSupportStatus Status,
    IReadOnlyList<string> SupportedAssetKinds,
    IReadOnlyList<string> Limitations);

public sealed record RendererBackendDescriptor(
    string Id,
    string DisplayName,
    GameEngineKind Engine,
    bool ProcessIsolated,
    RendererAvailability Availability,
    string? RuntimePath,
    string Detail,
    IReadOnlyList<EngineFeatureStatus> Capabilities);

public sealed record GameProfile(
    string Id,
    string GameName,
    GameEngineKind Engine,
    string EngineVersion,
    string AdapterId,
    string PreferredRendererId,
    IReadOnlyList<string> FallbackRendererIds,
    string? GameDir,
    bool GameDetected,
    IReadOnlyList<string> RuntimeDependencies,
    IReadOnlyList<string> SupportedFeatures,
    IReadOnlyList<string> UnsupportedFeatures,
    IReadOnlyList<string> KnownLimitations,
    string? RenderPipeline = null);

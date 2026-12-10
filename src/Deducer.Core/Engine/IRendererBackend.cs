namespace Deducer.Core.Engine;

public sealed record RenderRequest(
    string RequestId,
    NormalizedSceneGraph Scene,
    string OutputDirectory,
    string OutputImagePath,
    int Width = 1280,
    int Height = 720,
    int Samples = 32,
    string QualityMode = "eevee", // eevee | cycles | ue54_bundle | viewport
    float[]? CameraEye = null,
    float[]? CameraTarget = null,
    float CameraFovDeg = 42f,
    bool TransparentBackground = false,
    IReadOnlyDictionary<string, object?>? EngineOptions = null);

public sealed record RenderProcessMetrics(
    string BackendId,
    bool IsRunning,
    int? ProcessId,
    long? WorkingSetBytes,
    double LastRenderSeconds,
    int CompletedRenders,
    int CrashedRenders,
    string? LastError);

public sealed record RenderResult(
    bool Success,
    string BackendId,
    string Status, // Rendered | BundleExported | Blocked | Failed
    string? OutputImagePath,
    string? BundleManifestPath,
    double DurationSeconds,
    long PeakMemoryBytes,
    int TrianglesRendered,
    string Summary,
    IReadOnlyList<string> Warnings,
    string? Error = null,
    string? OutputVideoPath = null,
    string? FramesDirectory = null,
    int FramesRendered = 0,
    float VideoFps = 0f);

/// <summary>
/// Isolated rendering backend contract. Each engine backend owns its own native runtime integration,
/// shader interpretation, lighting, post-processing, and GPU resource lifecycle.
/// </summary>
public interface IRendererBackend
{
    RendererBackendDescriptor Descriptor { get; }
    RendererBackendDescriptor ProbeRuntime();
    Task<RenderResult> RenderSceneAsync(RenderRequest request, CancellationToken ct = default);
    RenderProcessMetrics GetProcessMetrics();
    Task ShutdownAsync();
}

using Deducer.Core.Engine;

namespace Deducer.Media.Engine;

/// <summary>
/// Interactive WebGL2 / Three.js viewport backend inside WebView2.
/// Kept as an explicit secondary interactive backend alongside native out-of-process renderers.
/// </summary>
public sealed class WebGlViewportBackend : IRendererBackend
{
    public RendererBackendDescriptor Descriptor => ProbeRuntime();

    public RendererBackendDescriptor ProbeRuntime() => new(
        Id: "webgl-viewport",
        DisplayName: "WebGlViewportBackend (Interactive WebView2 / Three.js)",
        Engine: GameEngineKind.Custom,
        ProcessIsolated: false,
        Availability: RendererAvailability.Available,
        RuntimePath: "WebView2 WebGL2",
        Detail: "Interactive real-time viewport with ACES Filmic tone mapping, alpha hair, emissive shaders, and World streaming.",
        Capabilities:
        [
            new("Interactive 3D Orbit/Fly", FeatureSupportStatus.Native, "60fps WebGL2 viewport inside desktop window."),
            new("PBR + Alpha Hair + Emissive", FeatureSupportStatus.Reconstructed, "Custom GLSL shader profiles mapped from UE MaterialInstances."),
            new("World Partition Streaming", FeatureSupportStatus.Reconstructed, "Progressive spatial streaming of FastGeo, StaticMeshes, and Landscape."),
            new("Niagara VFX", FeatureSupportStatus.Approximated, "Deterministic GPU sprite/mesh/ribbon preview from parsed Niagara parameters."),
        ]);

    public Task<RenderResult> RenderSceneAsync(RenderRequest request, CancellationToken ct = default) =>
        Task.FromResult(new RenderResult(
            Success: true,
            BackendId: "webgl-viewport",
            Status: "Rendered",
            OutputImagePath: null,
            BundleManifestPath: null,
            DurationSeconds: 0,
            PeakMemoryBytes: 0,
            TrianglesRendered: request.Scene.Geometries.Sum(g => g.TriangleCount),
            Summary: "Interactive WebGL2 viewport renders live in the DEDUCER desktop window.",
            Warnings: []));

    public RenderProcessMetrics GetProcessMetrics() =>
        new("webgl-viewport", true, Environment.ProcessId, null, 0, 0, 0, null);

    public Task ShutdownAsync() => Task.CompletedTask;
}

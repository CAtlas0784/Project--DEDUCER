using System.Text.Json;

namespace Deducer.Core.Engine;

/// <summary>
/// Future Unity native rendering backend contract (Built-in / URP / HDRP).
/// Probes local Unity Editor installations and reports NotValidated / MissingRuntime honestly
/// until a real Unity asset import & render test succeeds.
/// </summary>
public sealed class UnityRendererBackend : IRendererBackend
{
    private readonly NativeRendererProcessHost _host = new("unity-native");

    public RendererBackendDescriptor Descriptor => ProbeRuntime();

    public RendererBackendDescriptor ProbeRuntime()
    {
        var unityExe = FindUnityEditorExe();
        var avail = unityExe != null ? RendererAvailability.NotValidated : RendererAvailability.MissingRuntime;
        var detail = unityExe != null
            ? $"Unity Editor found at {unityExe}, but UnityAssetAdapter & pipeline shaders are NOT validated yet."
            : "Unity Editor / Runtime is not installed on this machine; Unity rendering is not validated.";

        return new RendererBackendDescriptor(
            Id: "unity-native",
            DisplayName: "UnityRendererBackend (Future Unity Target)",
            Engine: GameEngineKind.Unity,
            ProcessIsolated: true,
            Availability: avail,
            RuntimePath: unityExe,
            Detail: detail,
            Capabilities:
            [
                new("Built-in Render Pipeline", FeatureSupportStatus.NotValidated, "Target pipeline for Genshin Impact (Unity 2017.4.30f1)."),
                new("URP / HDRP", FeatureSupportStatus.NotValidated, "Separate material & shader property mapping required per pipeline."),
                new("Unity ParticleSystem", FeatureSupportStatus.NotValidated, "Requires native Unity ParticleSystem reconstruction."),
                new("Animator & Timeline", FeatureSupportStatus.NotValidated, "Requires Unity Animator/PlayableDirector integration."),
                new("Scene & Prefab Hierarchy", FeatureSupportStatus.NotValidated, "Requires Unity Scene/GameObject deserialization."),
            ]);
    }

    public Task<RenderResult> RenderSceneAsync(RenderRequest request, CancellationToken ct = default)
    {
        return Task.FromResult(new RenderResult(
            Success: false,
            BackendId: "unity-native",
            Status: "Blocked",
            OutputImagePath: null,
            BundleManifestPath: null,
            DurationSeconds: 0,
            PeakMemoryBytes: 0,
            TrianglesRendered: 0,
            Summary: "UnityRendererBackend is a future target and has not been validated against real Unity assets.",
            Warnings: ["Do not claim Unity/Genshin rendering support before genuine Unity asset validation."],
            Error: "NOT_VALIDATED: Unity runtime and asset pipeline not yet implemented."));
    }

    public RenderProcessMetrics GetProcessMetrics() => _host.GetMetrics();
    public Task ShutdownAsync() => _host.ShutdownAsync();

    private static string? FindUnityEditorExe()
    {
        var hubEditors = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "UnityHub", "editors.json");
        if (File.Exists(hubEditors))
        {
            try
            {
                using var doc = JsonDocument.Parse(File.ReadAllText(hubEditors));
                foreach (var prop in doc.RootElement.EnumerateObject())
                {
                    if (prop.Value.TryGetProperty("location", out var loc) && loc.ValueKind == JsonValueKind.Array)
                    {
                        foreach (var item in loc.EnumerateArray())
                        {
                            var p = item.GetString();
                            if (!string.IsNullOrWhiteSpace(p) && File.Exists(p)) return p;
                        }
                    }
                }
            }
            catch { }
        }

        foreach (var root in new[] { @"C:\Program Files\Unity\Hub\Editor", @"C:\Program Files\Unity" })
        {
            if (!Directory.Exists(root)) continue;
            var hit = Directory.EnumerateFiles(root, "Unity.exe", SearchOption.AllDirectories).FirstOrDefault();
            if (hit != null) return hit;
        }
        return null;
    }
}

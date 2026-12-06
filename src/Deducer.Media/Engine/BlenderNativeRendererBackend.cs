using System.Text;
using System.Text.Json;
using Deducer.Core.Engine;

namespace Deducer.Media.Engine;

/// <summary>
/// Out-of-process Native GPU Renderer using local Blender 5.3 (EEVEE Next / Cycles + OpenColorIO ACES).
/// Runs strictly in an isolated child process supervised by NativeRendererProcessHost.
/// </summary>
public sealed class BlenderNativeRendererBackend : IRendererBackend
{
    private static readonly JsonSerializerOptions JsonOpts = new(JsonSerializerDefaults.Web) { WriteIndented = true };
    private readonly NativeRendererProcessHost _host = new("blender-native-gpu");
    private readonly string _root;
    private readonly Func<int>? _timeoutSecondsProvider;

    public BlenderNativeRendererBackend(string root, Func<int>? timeoutSecondsProvider = null)
    {
        _root = root;
        _timeoutSecondsProvider = timeoutSecondsProvider;
    }

    public RendererBackendDescriptor Descriptor => ProbeRuntime();

    public RendererBackendDescriptor ProbeRuntime()
    {
        var exe = FindBlenderExe();
        var script = FindRendererScript();
        var ok = exe != null && script != null;
        var detail = ok
            ? $"Blender 5.3 native GPU renderer ready ({exe})."
            : exe == null
                ? "Blender 5.3 executable not found."
                : $"Renderer script missing at {Path.Combine(_root, "scripts", "blender_native_renderer.py")}.";

        return new RendererBackendDescriptor(
            Id: "blender-native-gpu",
            DisplayName: "BlenderNativeRendererBackend (EEVEE Next / Cycles GPU)",
            Engine: GameEngineKind.Unreal,
            ProcessIsolated: true,
            Availability: ok ? RendererAvailability.Available : RendererAvailability.MissingRuntime,
            RuntimePath: exe,
            Detail: detail,
            Capabilities:
            [
                new("ACES Filmic Color & Physical Lighting", FeatureSupportStatus.Native, "OpenColorIO AgX/Filmic + physical sun/studio lighting."),
                new("Static & Skeletal GLB Meshes", FeatureSupportStatus.Native, "Full PBR + Normal + Alpha + Double-Sided materials."),
                new("Hair Alpha & Emissive Shaders", FeatureSupportStatus.Reconstructed, "Principled BSDF alpha clip/blend + emissive mask nodes."),
                new("Landscape & World Assembly", FeatureSupportStatus.Reconstructed, "Multi-node world assembly with instancing & camera framing."),
                new("Process Isolation & Crash Recovery", FeatureSupportStatus.Native, "Runs in separate headless OS process with memory/timeout supervision."),
            ]);
    }

    public async Task<RenderResult> RenderSceneAsync(RenderRequest request, CancellationToken ct = default)
    {
        var exe = FindBlenderExe() ?? throw new FileNotFoundException("Blender executable not found.");
        var script = FindRendererScript() ?? throw new FileNotFoundException("scripts/blender_native_renderer.py not found.");

        Directory.CreateDirectory(request.OutputDirectory);
        var outDir = Path.GetDirectoryName(request.OutputImagePath);
        if (!string.IsNullOrWhiteSpace(outDir)) Directory.CreateDirectory(outDir);

        var manifestPath = Path.Combine(request.OutputDirectory, $"scene_{Sanitize(request.RequestId)}.json");
        File.WriteAllText(manifestPath, JsonSerializer.Serialize(new
        {
            requestId = request.RequestId,
            width = request.Width,
            height = request.Height,
            samples = request.Samples,
            qualityMode = request.QualityMode,
            cameraEye = request.CameraEye,
            cameraTarget = request.CameraTarget,
            cameraFovDeg = request.CameraFovDeg,
            transparentBackground = request.TransparentBackground,
            engineOptions = request.EngineOptions,
            scene = request.Scene,
        }, JsonOpts), new UTF8Encoding(false));

        var args = new[]
        {
            "--background",
            "--factory-startup",
            "--python-exit-code", "1",
            "--python", script,
            "--",
            manifestPath,
            request.OutputImagePath,
        };

        var timeoutSec = Math.Clamp(_timeoutSecondsProvider?.Invoke() ?? 240, 30, 1800);
        var run = await _host.RunAsync(exe, args, request.OutputDirectory, TimeSpan.FromSeconds(timeoutSec), ct);
        var warnings = new List<string>();
        if (!File.Exists(request.OutputImagePath) || run.ExitCode != 0)
        {
            return new RenderResult(
                Success: false,
                BackendId: "blender-native-gpu",
                Status: "Failed",
                OutputImagePath: null,
                BundleManifestPath: manifestPath,
                DurationSeconds: run.DurationSeconds,
                PeakMemoryBytes: run.PeakWorkingSetBytes,
                TrianglesRendered: request.Scene.Geometries.Sum(g => g.TriangleCount),
                Summary: $"Blender native render failed (exit={run.ExitCode}, timedOut={run.TimedOut}).",
                Warnings: warnings,
                Error: string.IsNullOrWhiteSpace(run.Stderr) ? run.Stdout : run.Stderr);
        }

        return new RenderResult(
            Success: true,
            BackendId: "blender-native-gpu",
            Status: "Rendered",
            OutputImagePath: request.OutputImagePath,
            BundleManifestPath: manifestPath,
            DurationSeconds: run.DurationSeconds,
            PeakMemoryBytes: run.PeakWorkingSetBytes,
            TrianglesRendered: request.Scene.Geometries.Sum(g => g.TriangleCount),
            Summary: $"Rendered {request.Width}x{request.Height} ({request.QualityMode}) in {run.DurationSeconds:F2}s, peak RSS {run.PeakWorkingSetBytes / (1024 * 1024)} MB.",
            Warnings: warnings);
    }

    public RenderProcessMetrics GetProcessMetrics() => _host.GetMetrics();
    public Task ShutdownAsync() => _host.ShutdownAsync();

    private string? FindRendererScript()
    {
        var p1 = Path.Combine(_root, "scripts", "blender_native_renderer.py");
        if (File.Exists(p1)) return p1;
        var p2 = Path.Combine(AppContext.BaseDirectory, "scripts", "blender_native_renderer.py");
        return File.Exists(p2) ? p2 : null;
    }

    private static string? FindBlenderExe()
    {
        var env = Environment.GetEnvironmentVariable("DEDUCER_BLENDER_EXE");
        if (!string.IsNullOrWhiteSpace(env) && File.Exists(env)) return env;

        foreach (var p in new[]
        {
            @"C:\Program Files\Blender Foundation\Blender 5.3\blender.exe",
            @"C:\Program Files\Blender Foundation\Blender 5.0\blender.exe",
            @"C:\Program Files\Blender Foundation\Blender 4.3\blender.exe",
            @"C:\Program Files\Blender Foundation\Blender 4.2\blender.exe",
        })
        {
            if (File.Exists(p)) return p;
        }
        return null;
    }

    private static string Sanitize(string s)
    {
        var bad = Path.GetInvalidFileNameChars();
        return new string(s.Select(c => bad.Contains(c) ? '_' : c).ToArray());
    }
}

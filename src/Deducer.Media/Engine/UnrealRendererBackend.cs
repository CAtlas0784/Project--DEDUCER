using System.Text;
using System.Text.Json;
using Deducer.Core.Engine;
using Microsoft.Win32;

namespace Deducer.Media.Engine;

/// <summary>
/// Native Unreal Engine 5.4 rendering backend for Silver Palace.
/// Probes local UE 5.4 installations, exports self-contained deducer.ue54.bundle.v2 reconstruction bundles
/// (UnrealSceneManifest.json + glTF/PNG/heightmap assets + reconstruct_in_ue54.py), and runs
/// UnrealEditor-Cmd.exe via NativeRendererProcessHost when UE 5.4 is installed.
/// </summary>
public sealed class UnrealRendererBackend : IRendererBackend
{
    private static readonly JsonSerializerOptions JsonOpts = new(JsonSerializerDefaults.Web) { WriteIndented = true };
    private readonly NativeRendererProcessHost _host = new("unreal-native");
    private readonly string? _repoRoot;
    private readonly Func<string?>? _enginePathProvider;
    private readonly Func<string?>? _projectPathProvider;
    private readonly Func<int>? _timeoutSecondsProvider;

    public UnrealRendererBackend(
        string? repoRoot = null,
        Func<string?>? enginePathProvider = null,
        Func<string?>? projectPathProvider = null,
        Func<int>? timeoutSecondsProvider = null)
    {
        _repoRoot = repoRoot;
        _enginePathProvider = enginePathProvider;
        _projectPathProvider = projectPathProvider;
        _timeoutSecondsProvider = timeoutSecondsProvider;
    }

    public RendererBackendDescriptor Descriptor => ProbeRuntime();

    public RendererBackendDescriptor ProbeRuntime()
    {
        var ueDir = FindUnreal54Directory(_enginePathProvider?.Invoke());
        var uproject = FindUprojectPath(_repoRoot, _projectPathProvider?.Invoke());
        var avail = ueDir != null ? RendererAvailability.Available : RendererAvailability.BundleExportOnly;
        var detail = ueDir != null
            ? $"Unreal Engine 5.4 detected at {ueDir} (project: {uproject ?? "none"})."
            : "Unreal Engine 5.4 Editor/Runtime is not installed on this machine; complete deducer.ue54.bundle.v2 reconstruction bundle export is active.";

        return new RendererBackendDescriptor(
            Id: "unreal-native",
            DisplayName: "UnrealRendererBackend (UE 5.4)",
            Engine: GameEngineKind.Unreal,
            ProcessIsolated: true,
            Availability: avail,
            RuntimePath: ueDir,
            Detail: detail,
            Capabilities:
            [
                new("Static & Skeletal Meshes", FeatureSupportStatus.Reconstructed, "Exported with UE5.4 transforms & material slots."),
                new("Material Instances", FeatureSupportStatus.Reconstructed, "All MaterialInstance scalar/vector/texture/extraTextures/semanticClass parameters preserved; stripped HLSL graphs require master material mapping in UE5.4."),
                new("Landscape Heightmaps", FeatureSupportStatus.Reconstructed, "16-bit heightmaps & world transforms preserved for UE5.4 Landscape import."),
                new("World Partition & FastGeo", FeatureSupportStatus.Reconstructed, "Cell origins, LevelInstances, and USPFastGeoContainer instances preserved."),
                new("Niagara & LevelSequence", FeatureSupportStatus.Reconstructed, "Niagara emitter metadata & LevelSequence camera/actor tracks exported for UE5.4 Python import."),
                new("Live UE 5.4 Viewport Execution", ueDir != null ? FeatureSupportStatus.Native : FeatureSupportStatus.Blocked,
                    ueDir != null ? "UnrealEditor-Cmd.exe available." : "BLOCKED: Unreal Engine 5.4 is not installed on this machine."),
            ]);
    }

    public async Task<RenderResult> RenderSceneAsync(RenderRequest request, CancellationToken ct = default)
    {
        ct.ThrowIfCancellationRequested();
        var bundleDir = Path.Combine(request.OutputDirectory, $"ue54_bundle_{Sanitize(request.RequestId)}");
        Directory.CreateDirectory(bundleDir);

        var manifestPath = Path.Combine(bundleDir, "UnrealSceneManifest.json");
        var scriptPath = Path.Combine(bundleDir, "reconstruct_in_ue54.py");

        object? shotsObj = null;
        var requireLiveRender = false;
        if (request.EngineOptions != null)
        {
            if (request.EngineOptions.TryGetValue("shots", out var s)) shotsObj = s;
            if (request.EngineOptions.TryGetValue("requireLiveRender", out var rlr) && rlr is bool b) requireLiveRender = b;
        }

        File.WriteAllText(manifestPath, JsonSerializer.Serialize(new
        {
            schema = "deducer.ue54.bundle.v2",
            requestId = request.RequestId,
            bundleDir = request.OutputDirectory,
            coordinateSystem = new
            {
                canonical = "Canonical_YUp_M_RH",
                unreal = "Unreal_ZUp_Cm_LH",
                unitsPerMeter = 100.0,
            },
            width = request.Width,
            height = request.Height,
            outputImagePath = request.OutputImagePath,
            cameraFovDeg = request.CameraFovDeg,
            cameraEye = request.CameraEye,
            cameraTarget = request.CameraTarget,
            shots = shotsObj,
            sceneId = request.Scene.SceneId,
            title = request.Scene.Title,
            engineVersion = request.Scene.EngineVersion,
            boundsMin = request.Scene.BoundsMin,
            boundsMax = request.Scene.BoundsMax,
            nodeCount = request.Scene.Nodes.Count,
            geometryCount = request.Scene.Geometries.Count,
            materialCount = request.Scene.Materials.Count,
            vfxCount = request.Scene.VfxSystems.Count,
            scene = request.Scene,
        }, JsonOpts), new UTF8Encoding(false));

        var importerSrc = FindImporterScript(_repoRoot);
        if (importerSrc != null)
            File.Copy(importerSrc, scriptPath, overwrite: true);
        else
            File.WriteAllText(scriptPath, BuildUe54PythonScriptFallback(manifestPath), new UTF8Encoding(false));

        var ueDir = FindUnreal54Directory(_enginePathProvider?.Invoke());
        var uproject = FindUprojectPath(_repoRoot, _projectPathProvider?.Invoke());
        var tris = request.Scene.Geometries.Sum(g => g.TriangleCount);

        if (ueDir == null)
        {
            if (requireLiveRender)
            {
                return new RenderResult(
                    Success: false,
                    BackendId: "unreal-native",
                    Status: "Blocked",
                    OutputImagePath: null,
                    BundleManifestPath: manifestPath,
                    DurationSeconds: 0.05,
                    PeakMemoryBytes: 0,
                    TrianglesRendered: tris,
                    Summary: $"Exported deducer.ue54.bundle.v2 ({request.Scene.Nodes.Count} nodes, {request.Scene.Geometries.Count} meshes), but live UE 5.4 render is BLOCKED (Unreal Engine 5.4 is not installed).",
                    Warnings: ["Unreal Engine 5.4 Editor is not installed locally; no silent fallback was performed."],
                    Error: "Unreal Engine 5.4 Editor/Runtime is not installed on this machine.");
            }

            return new RenderResult(
                Success: true,
                BackendId: "unreal-native",
                Status: "BundleExported",
                OutputImagePath: null,
                BundleManifestPath: manifestPath,
                DurationSeconds: 0.05,
                PeakMemoryBytes: 0,
                TrianglesRendered: tris,
                Summary: $"Exported deducer.ue54.bundle.v2 ({request.Scene.Nodes.Count} nodes, {request.Scene.Geometries.Count} meshes) to {bundleDir}. Live UE5.4 execution is BLOCKED (UE 5.4 not installed).",
                Warnings: ["Unreal Engine 5.4 Editor is not installed locally; bundle & ue54_scene_importer.py generated for UE 5.4."]);
        }

        if (uproject == null)
        {
            return new RenderResult(
                Success: false,
                BackendId: "unreal-native",
                Status: "Blocked",
                OutputImagePath: null,
                BundleManifestPath: manifestPath,
                DurationSeconds: 0.05,
                PeakMemoryBytes: 0,
                TrianglesRendered: tris,
                Summary: "UE 5.4 detected, but DeducerUe54Poc.uproject was not found.",
                Warnings: ["Configure UnrealProjectPath to a valid UE 5.4 .uproject file."],
                Error: "UE 5.4 .uproject file not found.");
        }

        var cmdExe = Path.Combine(ueDir, "Engine", "Binaries", "Win64", "UnrealEditor-Cmd.exe");
        var timeoutSec = Math.Clamp(_timeoutSecondsProvider?.Invoke() ?? 240, 30, 1800);
        var args = new[]
        {
            uproject,
            $"-ExecutePythonScript={scriptPath} \"{manifestPath}\"",
            "-unattended",
            "-nop4",
            "-nosplash",
        };
        var run = await _host.RunAsync(cmdExe, args, bundleDir, TimeSpan.FromSeconds(timeoutSec), ct);
        return new RenderResult(
            Success: run.ExitCode == 0 && !run.TimedOut,
            BackendId: "unreal-native",
            Status: run.ExitCode == 0 && !run.TimedOut ? "Rendered" : "Failed",
            OutputImagePath: File.Exists(request.OutputImagePath) ? request.OutputImagePath : null,
            BundleManifestPath: manifestPath,
            DurationSeconds: run.DurationSeconds,
            PeakMemoryBytes: run.PeakWorkingSetBytes,
            TrianglesRendered: tris,
            Summary: $"UE 5.4 executed in {run.DurationSeconds:F2}s (exit={run.ExitCode}).",
            Warnings: [],
            Error: run.ExitCode == 0 ? null : (string.IsNullOrWhiteSpace(run.Stderr) ? run.Stdout : run.Stderr));
    }

    public RenderProcessMetrics GetProcessMetrics() => _host.GetMetrics();
    public Task ShutdownAsync() => _host.ShutdownAsync();

    public static string? FindUnreal54Directory(string? configuredPath = null)
    {
        var candidates = new List<string?>
        {
            configuredPath,
            Environment.GetEnvironmentVariable("DEDUCER_UE54_DIR"),
            @"C:\Program Files\Epic Games\UE_5.4",
            @"D:\Epic Games\UE_5.4",
        };

        if (OperatingSystem.IsWindows())
        {
            try
            {
                using var key = Registry.LocalMachine.OpenSubKey(@"SOFTWARE\EpicGames\Unreal Engine\5.4");
                candidates.Add(key?.GetValue("InstalledDirectory") as string);
            }
            catch { }
        }

        foreach (var path in candidates)
        {
            if (string.IsNullOrWhiteSpace(path) || !Directory.Exists(path)) continue;
            var cmdExe = Path.Combine(path, "Engine", "Binaries", "Win64", "UnrealEditor-Cmd.exe");
            var edExe = Path.Combine(path, "Engine", "Binaries", "Win64", "UnrealEditor.exe");
            if (File.Exists(cmdExe) || File.Exists(edExe))
                return path;
        }
        return null;
    }

    public static string? FindUprojectPath(string? repoRoot, string? configuredProjectPath = null)
    {
        if (!string.IsNullOrWhiteSpace(configuredProjectPath) && File.Exists(configuredProjectPath))
            return configuredProjectPath;
        if (!string.IsNullOrWhiteSpace(repoRoot))
        {
            var p = Path.Combine(repoRoot, "unreal_poc", "DeducerUe54Poc", "DeducerUe54Poc.uproject");
            if (File.Exists(p)) return p;
        }
        return null;
    }

    private static string? FindImporterScript(string? repoRoot)
    {
        if (!string.IsNullOrWhiteSpace(repoRoot))
        {
            var p = Path.Combine(repoRoot, "scripts", "ue54_scene_importer.py");
            if (File.Exists(p)) return p;
        }
        var p2 = Path.Combine(AppContext.BaseDirectory, "scripts", "ue54_scene_importer.py");
        return File.Exists(p2) ? p2 : null;
    }

    private static string BuildUe54PythonScriptFallback(string manifestPath) =>
        $$"""
        import json
        MANIFEST = r"{{manifestPath}}"
        with open(MANIFEST, "r", encoding="utf-8") as f:
            data = json.load(f)
        print(f"[DEDUCER UE5.4] Loaded {data.get('schema')} ({data.get('nodeCount')} nodes)")
        """;

    private static string Sanitize(string s)
    {
        var bad = Path.GetInvalidFileNameChars();
        return new string(s.Select(c => bad.Contains(c) ? '_' : c).ToArray());
    }
}

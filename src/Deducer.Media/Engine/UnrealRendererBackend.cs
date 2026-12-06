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
        var openInEditor = false;
        var renderVideo = false;
        string? outputVideoPath = null;
        if (request.EngineOptions != null)
        {
            if (request.EngineOptions.TryGetValue("shots", out var s)) shotsObj = s;
            if (request.EngineOptions.TryGetValue("requireLiveRender", out var rlr) && rlr is bool b) requireLiveRender = b;
            if (request.EngineOptions.TryGetValue("openInEditor", out var oie) && oie is bool ob) openInEditor = ob;
            if (request.EngineOptions.TryGetValue("renderVideo", out var rv) && rv is bool rb) renderVideo = rb;
            if (request.EngineOptions.TryGetValue("outputVideoPath", out var ovp) && ovp is string ovs) outputVideoPath = ovs;
        }
        outputVideoPath ??= Path.Combine(request.OutputDirectory, "render.mp4");

        File.WriteAllText(manifestPath, JsonSerializer.Serialize(new
        {
            schema = "deducer.ue54.bundle.v2",
            requestId = request.RequestId,
            bundleDir = request.OutputDirectory,
            openInEditor,
            renderVideo,
            outputVideoPath,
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
        var timeoutSec = Math.Clamp(_timeoutSecondsProvider?.Invoke() ?? 240, 30, 3600);
        var pyPath = scriptPath.Replace('\\', '/');
        var manifestSlash = manifestPath.Replace('\\', '/');
        var args = new[]
        {
            uproject,
            $"-ExecCmds=py import os; os.environ['DEDUCER_UE54_MANIFEST']='{manifestSlash}'; os.environ['DEDUCER_UE54_DEFER_CAPTURE']='1'; os.environ['DEDUCER_UE54_IMPORT_BATCH_LIMIT']='55'; __file__='{pyPath}'; exec(open('{pyPath}').read())",
            "-unattended",
            "-nop4",
            "-nosplash",
        };
        var run = await _host.RunAsync(cmdExe, args, bundleDir, TimeSpan.FromSeconds(timeoutSec), ct);
        string? savedLevelPath = null;
        string? framesDir = null;
        var framesRendered = 0;
        var videoFps = 0f;
        var masterMaterialsRebuilt = false;
        var importBatchIncomplete = false;
        var reportWarnings = new List<string>();

        void ReadCaptureReport()
        {
            savedLevelPath = null;
            framesDir = null;
            framesRendered = 0;
            videoFps = 0f;
            masterMaterialsRebuilt = false;
            importBatchIncomplete = false;
            reportWarnings.Clear();
            foreach (var repPath in new[] { Path.Combine(request.OutputDirectory, "ue54_capture_report.json"), Path.Combine(bundleDir, "ue54_capture_report.json") })
            {
                if (!File.Exists(repPath)) continue;
                try
                {
                    using var doc = JsonDocument.Parse(File.ReadAllText(repPath));
                    if (doc.RootElement.TryGetProperty("savedLevelPath", out var sl))
                        savedLevelPath = sl.GetString();
                    if (doc.RootElement.TryGetProperty("masterMaterialsRebuilt", out var mmr) && mmr.ValueKind is JsonValueKind.True or JsonValueKind.False)
                        masterMaterialsRebuilt = mmr.GetBoolean();
                    if (doc.RootElement.TryGetProperty("importBatchIncomplete", out var ibi) && ibi.ValueKind is JsonValueKind.True or JsonValueKind.False)
                        importBatchIncomplete = ibi.GetBoolean();
                    if (doc.RootElement.TryGetProperty("capture", out var cap))
                    {
                        if (cap.TryGetProperty("framesDir", out var fd)) framesDir = fd.GetString();
                        if (cap.TryGetProperty("framesRendered", out var fr) && fr.TryGetInt32(out var frVal)) framesRendered = frVal;
                        if (cap.TryGetProperty("fps", out var fp) && fp.TryGetSingle(out var fpVal)) videoFps = fpVal;
                        if (cap.TryGetProperty("warnings", out var ws))
                            foreach (var w in ws.EnumerateArray())
                                if (w.GetString() is { Length: > 0 } wStr) reportWarnings.Add(wStr);
                    }
                    break;
                }
                catch { }
            }
        }

        ReadCaptureReport();
        var batchPass = 0;
        while (run.ExitCode == 0 && !run.TimedOut && importBatchIncomplete && batchPass < 15)
        {
            batchPass++;
            run = await _host.RunAsync(cmdExe, args, bundleDir, TimeSpan.FromSeconds(timeoutSec), ct);
            ReadCaptureReport();
        }
        if (run.ExitCode == 0 && !run.TimedOut && masterMaterialsRebuilt && framesRendered == 0 && !renderVideo)
        {
            // First pass compiled newly created Master Materials into DDC on exit; re-run once so renders use warm shaders.
            run = await _host.RunAsync(cmdExe, args, bundleDir, TimeSpan.FromSeconds(timeoutSec), ct);
            ReadCaptureReport();
        }

        string? finalVideoPath = null;
        if (renderVideo && framesRendered > 0 && !string.IsNullOrWhiteSpace(framesDir) && Directory.Exists(framesDir))
        {
            var pythonExe = FindPythonExecutable();
            if (pythonExe == null)
            {
                reportWarnings.Add("python.exe not found on PATH; skipped MP4 muxing.");
            }
            else
            {
                var encodePy = Path.Combine(bundleDir, "encode_mp4.py");
                File.WriteAllText(encodePy, $$"""
                    import cv2, glob, os, sys
                    frames_dir = sys.argv[1]
                    out_mp4 = sys.argv[2]
                    fps = float(sys.argv[3])
                    files = sorted(glob.glob(os.path.join(frames_dir, "frame_*.png")) + glob.glob(os.path.join(frames_dir, "frame_*.jpg")), key=lambda p: os.path.basename(p))
                    if not files:
                        sys.exit(2)
                    img0 = cv2.imread(files[0])
                    h, w = img0.shape[:2]
                    vw = None
                    for codec in ("avc1", "mp4v"):
                        cand = cv2.VideoWriter(out_mp4, cv2.VideoWriter_fourcc(*codec), fps, (w, h))
                        if cand.isOpened():
                            vw = cand
                            break
                        cand.release()
                    if vw is None:
                        sys.exit(3)
                    for f in files:
                        im = cv2.imread(f)
                        if im is not None:
                            vw.write(im)
                    vw.release()
                    """, new UTF8Encoding(false));
                var encRun = await _host.RunAsync(
                    pythonExe,
                    [encodePy, framesDir, outputVideoPath, (videoFps > 0 ? videoFps : 30f).ToString(System.Globalization.CultureInfo.InvariantCulture)],
                    bundleDir,
                    TimeSpan.FromSeconds(600),
                    ct);
                if (encRun.ExitCode == 0 && File.Exists(outputVideoPath) && new FileInfo(outputVideoPath).Length > 1024)
                    finalVideoPath = outputVideoPath;
                else
                    reportWarnings.Add($"MP4 encode warning (exit={encRun.ExitCode}): {encRun.Stderr}".Trim());
            }
        }

        var imageExists = File.Exists(request.OutputImagePath) && new FileInfo(request.OutputImagePath).Length > 1024;
        var savedLevelExistsOnDisk = false;
        if (!string.IsNullOrWhiteSpace(savedLevelPath))
        {
            var relUmap = savedLevelPath.StartsWith("/Game/", StringComparison.OrdinalIgnoreCase)
                ? savedLevelPath["/Game/".Length..].Replace('/', Path.DirectorySeparatorChar) + ".umap"
                : null;
            if (relUmap != null)
            {
                var umapDisk = Path.Combine(Path.GetDirectoryName(uproject)!, "Content", relUmap);
                savedLevelExistsOnDisk = File.Exists(umapDisk) && new FileInfo(umapDisk).Length > 1024;
            }
        }

        var processOk = run.ExitCode == 0 && !run.TimedOut;
        var missingRender = requireLiveRender && !openInEditor && !renderVideo && !imageExists;
        var missingVideo = requireLiveRender && renderVideo && framesRendered <= 0;
        var missingLevel = openInEditor && !savedLevelExistsOnDisk;
        var ok = processOk && !missingRender && !missingVideo && !missingLevel;
        string? errMsg = null;
        if (!processOk)
            errMsg = string.IsNullOrWhiteSpace(run.Stderr) ? run.Stdout : run.Stderr;
        else if (missingRender)
            errMsg = $"UE 5.4 completed without producing render PNG ({request.OutputImagePath}). {string.Join("; ", reportWarnings)}".Trim();
        else if (missingVideo)
            errMsg = $"UE 5.4 completed without rendering video frames ({framesDir ?? "none"}). {string.Join("; ", reportWarnings)}".Trim();
        else if (missingLevel)
            errMsg = $"UE 5.4 completed without saving level .umap ({savedLevelPath ?? "null"}). {string.Join("; ", reportWarnings)}".Trim();

        return new RenderResult(
            Success: ok,
            BackendId: "unreal-native",
            Status: ok ? "Rendered" : "Failed",
            OutputImagePath: imageExists ? request.OutputImagePath : null,
            BundleManifestPath: manifestPath,
            DurationSeconds: run.DurationSeconds,
            PeakMemoryBytes: run.PeakWorkingSetBytes,
            TrianglesRendered: tris,
            Summary: ok
                ? $"UE 5.4 executed in {run.DurationSeconds:F2}s (level={savedLevelPath ?? "none"}, png={(imageExists ? "OK" : "none")}, frames={framesRendered})."
                : $"UE 5.4 failed in {run.DurationSeconds:F2}s (exit={run.ExitCode}).",
            Warnings: reportWarnings,
            Error: errMsg,
            OutputVideoPath: finalVideoPath,
            FramesDirectory: framesDir,
            FramesRendered: framesRendered,
            VideoFps: videoFps);
    }

    public RenderProcessMetrics GetProcessMetrics() => _host.GetMetrics();
    public Task ShutdownAsync() => _host.ShutdownAsync();

    public static string? FindUnreal54Directory(string? configuredPath = null) =>
        Deducer.Core.Tooling.ToolLocator.FindUnreal54(configuredPath).Path;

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

    private static string? FindPythonExecutable()
    {
        var pathEnv = Environment.GetEnvironmentVariable("PATH") ?? "";
        foreach (var dir in pathEnv.Split(Path.PathSeparator, StringSplitOptions.RemoveEmptyEntries))
        {
            var cand = Path.Combine(dir.Trim().Trim('"'), "python.exe");
            if (File.Exists(cand)) return cand;
        }
        foreach (var fallback in new[]
        {
            @"C:\Python314\python.exe",
            @"C:\Python313\python.exe",
            @"C:\Python312\python.exe",
            @"C:\Python311\python.exe",
        })
        {
            if (File.Exists(fallback)) return fallback;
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

using System.Diagnostics;
using System.Runtime;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.Json;
using Deducer.Core.Archives;
using Deducer.Core.Audio;
using Deducer.Core.Config;
using Deducer.Core.Diagnostics;
using Deducer.Core.Pipeline;
using Deducer.Core.Tables;
using Deducer.Core.Video;
using Deducer.Media;

namespace Deducer.App;

/// <summary>Answers every <c>api/</c> route via the central <see cref="PipelineOrchestrator"/>.</summary>
internal sealed class Backend : IDisposable
{
    private sealed record ExportRequest(string[]? Paths, string Kind, string? Anim = null);
    private sealed record SettingsChange(
        string? Language = null,
        string? OutputDir = null,
        string? CacheDir = null,
        string? GameDir = null,
        bool? AutoProcessOnLaunch = null,
        bool? AutoExtractAllOnLaunch = null,
        int? MaxConcurrency = null,
        string? AudioDecoder = null,
        string? UnrealEnginePath = null,
        string? UnrealProjectPath = null,
        string? PreferredRenderer = null,
        int? DefaultRenderWidth = null,
        int? DefaultRenderHeight = null,
        int? DefaultRenderSamples = null,
        int? RenderTimeoutSeconds = null,
        string? BlenderPath = null);
    private sealed record EnvironmentIdRequest(string Id);
    private sealed record EnvironmentImportZipRequest(string ZipPath);
    private sealed record RevealRequest(string? Path);
    private sealed record WorldMaterialsRequest(string[]? Paths);
    private sealed record EngineSelectRequest(string Id);
    private sealed record EngineRenderRequest(
        string AssetPath,
        string Kind = "character",
        string? BackendId = null,
        int Width = 1280,
        int Height = 720,
        int Samples = 24,
        string QualityMode = "eevee",
        string? GameProfile = null,
        string? SkyMode = null,
        int RingCount = 0,
        float HalfExtentMeters = 64f,
        bool RequireLiveRender = false,
        float? TimeSec = null,
        bool OpenInEditor = false,
        bool RenderVideo = false,
        float? StartSec = null,
        float? EndSec = null,
        float? Fps = null);
    private sealed record PipelineStartRequest(string? Scope = null, bool Force = false, bool RetryFailedOnly = false);
    private sealed record TsvImportRequest(string Path, string? SourceBuild = null, bool ConfirmReplace = false);
    private sealed record KeyImportRequest(string? Guid = null, string? Key = null, string? FilePath = null);
    private sealed record ClearLibraryRequest(bool IncludeMediaCache = false);
    private sealed record PickerRequest(string? Title = null, string? Filter = null);
    private sealed record ExtractedFacetCache(IReadOnlyList<ExtractedAssetRecord> Source, int Verified, int Unverified, object[] Categories, object[] Formats);
    private sealed record UnsupportedRowEntry(
        UnsupportedExtractionItem Item,
        string PrimaryClass,
        string SupportTier,
        bool HasParentPackage,
        string? ParentPackagePath,
        string PreviewCapability);
    private sealed record UnsupportedFacetCache(
        IReadOnlyList<UnsupportedExtractionItem> Source,
        UnsupportedRowEntry[] Entries,
        object[] Categories,
        object[] Formats,
        object[] Tiers,
        object[] Classes,
        object[] Capabilities);

    private readonly string _root;
    private readonly PipelineOrchestrator _orchestrator;
    private readonly AssetInspectService _inspector;
    private readonly object _servicesGate = new();
    private GameServices? _services;
    private Deducer.Core.Engine.GameProfileRegistry? _engineRegistry;
    private ExtractedFacetCache? _extFacetCache;
    private UnsupportedFacetCache? _unsupFacetCache;
    private Func<string?, string?>? _pickFolder;
    private Func<string?, string?, string?>? _pickFile;
    private readonly System.Threading.Timer _memoryTimer;
    private readonly SemaphoreSlim _ueRenderGate = new(1, 1);
    private long _lastActivityTicks = Environment.TickCount64;
    private long _lastAutoTrimTicks;
    private int _trimming;

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool SetProcessWorkingSetSize(IntPtr proc, IntPtr min, IntPtr max);

    public Backend(string root)
    {
        _root = root;
        _orchestrator = new PipelineOrchestrator(root, adapters: new HostAdapters(this));
        _inspector = new AssetInspectService(_orchestrator);
        _orchestrator.StartOnLaunchIfEnabled();
        _memoryTimer = new System.Threading.Timer(_ => CheckMemoryPressure(), null, TimeSpan.FromSeconds(10), TimeSpan.FromSeconds(10));
    }

    public void SetPickers(Func<string?, string?> pickFolder, Func<string?, string?, string?> pickFile)
    {
        _pickFolder = pickFolder;
        _pickFile = pickFile;
    }

    /// <summary>
    /// A texture that is already on disk, answered without the worker pool: those workers are often all blocked behind
    /// conversions, and a cached texture then waited 1.4 s in the queue for a 10 ms read. Null when it is not cached.
    /// </summary>
    public Reply? TryCachedTexture(Request request)
    {
        if (request.Method != "GET" || request.Path != "api/texture" || CurrentServices() is not { } services) return null;
        if (!request.Query.TryGetValue("path", out var path) || string.IsNullOrEmpty(path)) return null;
        var max = request.Query.TryGetValue("maxSize", out var m) && int.TryParse(m, out var n) && n >= 0 ? n : 0;
        return services.Media.TryCachedTexture(path, max) is { } bytes ? Reply.Bytes(bytes) : null;
    }

    public async Task<Reply> Handle(Request request, string route)
    {
        if (route is not ("status" or "pipeline/status" or "system/memory"))
            Interlocked.Exchange(ref _lastActivityTicks, Environment.TickCount64);
        try
        {
            if (route == "setup") return Setup(request);
            if (TryHandleControlRoute(request, route, out var controlReply))
                return controlReply;

            var services = CurrentServices();
            if (services == null)
            {
                var st = _orchestrator.GetStatus();
                var setupView = DeducerSettings.Setup(_root);
                var needsSetup = st.State == PipelineState.WAITING_FOR_INPUT
                    || (st.State == PipelineState.FAILED && (!setupView.GameFound || !setupView.KeySet));
                return route == "status"
                    // A missing or unconfigured setup on first start shows the first-run screen cleanly.
                    ? Reply.Json(new
                    {
                        ready = false,
                        setup = needsSetup,
                        gameDir = st.GameDir,
                        version = st.GameBuild == "unassociated" ? "" : st.GameBuild,
                        counts = new Counts(0, 0, 0, 0, 0),
                        pipelineState = st.State.ToString(),
                        hasMainKey = st.HasMainKey,
                        hasKnownIndex = st.HasKnownIndex,
                        error = st.State == PipelineState.FAILED && !needsSetup ? st.DetailEn : null,
                    })
                    : Reply.Error(503, st.State == PipelineState.WAITING_FOR_INPUT ? st.DetailEn : "Pipeline is initializing or waiting for game folder");
            }

            return await Task.Run(() => RunGameRoute(services, request, route));
        }
        catch (VideoEncryptedException e) { return Reply.Json(new { error = e.Message, encrypted = true }, 422); }
        catch (FileNotFoundException e) { return Reply.Error(404, e.Message); }
        catch (AudioException e) { return Reply.Error(422, e.Message); }
        catch (Exception e) when (e is ArgumentException or ConfigException or JsonException) { return Reply.Error(400, e.Message); }
        catch (Exception e) when (e is TextureException or StaticMeshFormatException or SkeletalMeshException or AnimException or InvalidDataException)
        {
            return Reply.Error(422, e.Message);
        }
        catch (Exception e) { return Reply.Error(500, $"{e.GetType().Name}: {e.Message}"); }
    }

    private GameServices? CurrentServices()
    {
        lock (_servicesGate) return _services;
    }

    private Deducer.Core.Engine.GameProfileRegistry EnsureEngineRegistry(GameServices s)
    {
        lock (_servicesGate)
        {
            return _engineRegistry ??= s.Media.CreateMultiEngineRegistry(_root, s.Library.Version, s.Settings.GameDir, s.Settings);
        }
    }

    private bool TryHandleControlRoute(Request request, string route, out Reply reply)
    {
        string? Text(string name) => request.Query.GetValueOrDefault(name) is { Length: > 0 } v ? v : null;
        string Need(string name) => Text(name) ?? throw new ArgumentException($"missing parameter: {name}");
        int? Number(string name) => Text(name) is not { } v ? null : int.TryParse(v, out var n) && n >= 0 ? n : throw new ArgumentException($"not a number: {name}");
        T Body<T>() => request.Body.Length == 0
            ? Activator.CreateInstance<T>()
            : JsonSerializer.Deserialize<T>(request.Body, Reply.JsonOptions) ?? throw new ArgumentException("missing body");
        var (q, offset, limit) = (Text("q"), Number("offset") ?? 0, Math.Min(Number("limit") ?? 200, 5000));

        switch (request.Method, route)
        {
            case ("GET", "pipeline/status"):
                reply = Reply.Json(_orchestrator.GetStatus());
                return true;

            case ("POST", "pipeline/start"):
                var startReq = Body<PipelineStartRequest>();
                var scope = string.Equals(startReq.Scope, "Full", StringComparison.OrdinalIgnoreCase)
                    ? ExtractScope.Full
                    : string.Equals(startReq.Scope, "Core", StringComparison.OrdinalIgnoreCase)
                        ? ExtractScope.Core
                        : (ExtractScope?)null;
                _ = _orchestrator.Start(scope, startReq.Force, startReq.RetryFailedOnly);
                reply = Reply.Json(_orchestrator.GetStatus());
                return true;

            case ("POST", "pipeline/pause"):
                _orchestrator.Pause();
                reply = Reply.Json(_orchestrator.GetStatus());
                return true;

            case ("POST", "pipeline/resume"):
                _orchestrator.Resume();
                reply = Reply.Json(_orchestrator.GetStatus());
                return true;

            case ("POST", "pipeline/cancel"):
                _orchestrator.Cancel();
                reply = Reply.Json(_orchestrator.GetStatus());
                return true;

            case ("POST", "pipeline/retry"):
                _ = _orchestrator.Start(retryFailedOnly: true);
                reply = Reply.Json(_orchestrator.GetStatus());
                return true;

            case ("GET", "pipeline/history"):
                reply = Reply.Json(_orchestrator.GetWorkspaceState().History);
                return true;

            case ("GET", "pipeline/logs"):
                reply = Reply.Json(_orchestrator.GetStatus().RecentLogs);
                return true;

            case ("POST", "pipeline/report"):
                var (jsonPath, mdPath) = _orchestrator.ExportDiagnosticReport();
                reply = Reply.Json(new { jsonPath, markdownPath = mdPath });
                return true;

            case ("POST", "system/pick-folder"):
                var folderReq = Body<PickerRequest>();
                var pickedFolder = _pickFolder?.Invoke(folderReq.Title);
                reply = Reply.Json(new { path = pickedFolder });
                return true;

            case ("POST", "system/pick-file"):
                var fileReq = Body<PickerRequest>();
                var pickedFile = _pickFile?.Invoke(fileReq.Title, fileReq.Filter);
                reply = Reply.Json(new { path = pickedFile });
                return true;

            case ("POST", "system/detect-game"):
                var found = _orchestrator.DetectInstallations();
                reply = Reply.Json(new { candidates = found, current = _orchestrator.Settings.GameDir });
                return true;

            case ("POST", "system/clear-library"):
                var clearReq = Body<ClearLibraryRequest>();
                var freedLib = _orchestrator.ClearGeneratedOutputs(clearReq.IncludeMediaCache);
                reply = Reply.Json(new { freedBytes = freedLib });
                return true;

            case ("GET", "system/memory"):
                using (var proc = Process.GetCurrentProcess())
                {
                    reply = Reply.Json(new
                    {
                        managedBytes = GC.GetTotalMemory(false),
                        workingSetBytes = proc.WorkingSet64,
                        privateBytes = proc.PrivateMemorySize64,
                        gcCounts = new[] { GC.CollectionCount(0), GC.CollectionCount(1), GC.CollectionCount(2) },
                    });
                }
                return true;

            case ("POST", "system/trim-memory"):
                reply = Reply.Json(TrimMemory());
                return true;

            case ("POST", "reveal"):
                Reveal(_orchestrator.Settings.OutputDir, Body<RevealRequest>().Path);
                reply = Reply.Json(new { shown = true });
                return true;

            case ("GET", "settings"):
                reply = Reply.Json(_orchestrator.Settings.View());
                return true;

            case ("PUT", "settings"):
                var sc = Body<SettingsChange>();
                var updated = _orchestrator.UpdateSettings(new SettingsUpdate(
                    sc.Language, sc.OutputDir, sc.CacheDir, sc.GameDir, sc.AutoProcessOnLaunch, sc.AutoExtractAllOnLaunch, sc.MaxConcurrency, sc.AudioDecoder,
                    sc.UnrealEnginePath, sc.UnrealProjectPath, sc.PreferredRenderer, sc.DefaultRenderWidth, sc.DefaultRenderHeight, sc.DefaultRenderSamples, sc.RenderTimeoutSeconds, sc.BlenderPath));
                lock (_servicesGate) { _engineRegistry = null; }
                reply = Reply.Json(updated);
                return true;

            case ("GET", "environment/check"):
                reply = Reply.Json(Deducer.Core.Tooling.ToolLocator.CheckAll(_orchestrator.Settings, _root));
                return true;

            case ("POST", "environment/open-download"):
            {
                var dlReq = Body<EnvironmentIdRequest>();
                var url = dlReq.Id switch
                {
                    "blender" => "https://www.blender.org/download/",
                    "vgmstream" => "https://vgmstream.org/downloads/",
                    "unreal" or "unreal54" => "https://www.unrealengine.com/en-US/download",
                    "webview2" => "https://developer.microsoft.com/microsoft-edge/webview2/",
                    _ => throw new ArgumentException($"Unsupported download target: {dlReq.Id}"),
                };
                Process.Start(new ProcessStartInfo(url) { UseShellExecute = true })?.Dispose();
                reply = Reply.Json(new { opened = true, url });
                return true;
            }

            case ("POST", "environment/install-winget"):
            {
                var wReq = Body<EnvironmentIdRequest>();
                var wingetId = wReq.Id switch
                {
                    "blender" => "BlenderFoundation.Blender",
                    _ => throw new ArgumentException($"Winget install is not supported for: {wReq.Id}"),
                };
                if (!Deducer.Core.Tooling.ToolLocator.HasWinget())
                    throw new ArgumentException("winget is not available on this system; please use the download page instead.");

                var psi = new ProcessStartInfo("winget", $"install --id {wingetId} -e --accept-source-agreements --accept-package-agreements")
                {
                    UseShellExecute = false,
                    RedirectStandardOutput = true,
                    RedirectStandardError = true,
                    CreateNoWindow = true,
                };
                using var proc = Process.Start(psi) ?? throw new InvalidOperationException("Failed to start winget.");
                var stdoutTask = proc.StandardOutput.ReadToEndAsync();
                var stderrTask = proc.StandardError.ReadToEndAsync();
                if (!proc.WaitForExit(300_000))
                {
                    try { proc.Kill(entireProcessTree: true); } catch { }
                    throw new TimeoutException("winget install timed out.");
                }
                var output = string.Join("\n", new[] { stdoutTask.GetAwaiter().GetResult(), stderrTask.GetAwaiter().GetResult() }
                    .Where(x => !string.IsNullOrWhiteSpace(x)));
                lock (_servicesGate) { _engineRegistry = null; }
                var report = Deducer.Core.Tooling.ToolLocator.CheckAll(_orchestrator.Settings, _root);
                reply = Reply.Json(new { ok = proc.ExitCode == 0, exitCode = proc.ExitCode, output, report });
                return true;
            }

            case ("POST", "environment/import-vgmstream-zip"):
            {
                var zReq = Body<EnvironmentImportZipRequest>();
                var zipPath = (zReq.ZipPath ?? "").Trim().Trim('"');
                if (string.IsNullOrWhiteSpace(zipPath) || !File.Exists(zipPath))
                    throw new ArgumentException("Selected zip file was not found.");
                var destRoot = Path.GetFullPath(Path.Combine(_root, "tools", "vgmstream"));
                Directory.CreateDirectory(destRoot);
                var destPrefix = Path.TrimEndingDirectorySeparator(destRoot) + Path.DirectorySeparatorChar;
                using (var archive = System.IO.Compression.ZipFile.OpenRead(zipPath))
                {
                    foreach (var entry in archive.Entries)
                    {
                        if (string.IsNullOrEmpty(entry.Name)) continue;
                        var targetPath = Path.GetFullPath(Path.Combine(destRoot, entry.FullName));
                        if (!targetPath.StartsWith(destPrefix, StringComparison.OrdinalIgnoreCase))
                            throw new ArgumentException($"Unsafe zip entry path: {entry.FullName}");
                        Directory.CreateDirectory(Path.GetDirectoryName(targetPath)!);
                        using var src = entry.Open();
                        using var dst = File.Create(targetPath);
                        src.CopyTo(dst);
                    }
                }
                var exePath = Directory.EnumerateFiles(destRoot, "vgmstream-cli.exe", SearchOption.AllDirectories).FirstOrDefault()
                    ?? throw new ArgumentException("vgmstream-cli.exe was not found inside the selected zip archive.");
                _orchestrator.UpdateSettings(new SettingsUpdate(AudioDecoder: exePath));
                var report = Deducer.Core.Tooling.ToolLocator.CheckAll(_orchestrator.Settings, _root);
                reply = Reply.Json(new { ok = true, audioDecoder = exePath, report });
                return true;
            }

            case ("GET", "known-assets/meta"):
                var idxMeta = _orchestrator.KnownIndex;
                reply = Reply.Json(new
                {
                    loaded = idxMeta != null,
                    metadata = idxMeta?.Metadata,
                    facets = idxMeta?.Facets(),
                });
                return true;

            case ("GET", "known-assets"):
                var idx = _orchestrator.KnownIndex;
                if (idx == null)
                {
                    reply = Reply.Json(new
                    {
                        loaded = false,
                        total = 0,
                        items = Array.Empty<KnownAssetRecord>(),
                        metadata = (KnownAssetIndexMetadata?)null,
                        facets = (KnownAssetSearchFacets?)null,
                    });
                    return true;
                }
                AssetAvailabilityStatus? statusFilter = null;
                if (Text("status") is { } stText && Enum.TryParse<AssetAvailabilityStatus>(stText, true, out var parsedSt))
                    statusFilter = parsedSt;
                var page = idx.Search(q, Text("container"), Text("category"), statusFilter, Text("prefix"), offset, limit);
                reply = Reply.Json(new
                {
                    loaded = true,
                    total = page.Total,
                    items = page.Items,
                    metadata = idx.Metadata,
                    facets = offset == 0 || Text("facets") == "1" ? idx.Facets() : null,
                });
                return true;

            case ("POST", "known-assets/analyze"):
                var analyzeReq = Body<TsvImportRequest>();
                reply = Reply.Json(_orchestrator.PreviewTsvImport(analyzeReq.Path, analyzeReq.SourceBuild));
                return true;

            case ("POST", "known-assets/import"):
                var importReq = Body<TsvImportRequest>();
                var importRes = _orchestrator.ImportTsv(importReq.Path, importReq.SourceBuild, importReq.ConfirmReplace);
                reply = importRes.CanImport
                    ? Reply.Json(importRes)
                    : Reply.Json(new { error = importRes.FatalError ?? "Import failed", preview = importRes }, 400);
                return true;

            case ("GET", "containers"):
                var scan = _orchestrator.ScanResult;
                var allContainers = scan?.Containers ?? [];
                var ft = Text("fileType");
                var ks = Text("keyStatus");
                var ist = Text("indexStatus");
                var filtered = allContainers.Where(c =>
                    (string.IsNullOrEmpty(q) || c.ContainerName.Contains(q, StringComparison.OrdinalIgnoreCase) ||
                     c.PackageFolder.Contains(q, StringComparison.OrdinalIgnoreCase) ||
                     (c.KeyGuid?.Contains(q, StringComparison.OrdinalIgnoreCase) ?? false)) &&
                    (string.IsNullOrEmpty(ft) || c.FileType.ToString().Equals(ft, StringComparison.OrdinalIgnoreCase)) &&
                    (string.IsNullOrEmpty(ks) || c.KeyStatus.ToString().Equals(ks, StringComparison.OrdinalIgnoreCase)) &&
                    (string.IsNullOrEmpty(ist) || c.IndexStatus.ToString().Equals(ist, StringComparison.OrdinalIgnoreCase)))
                    .ToArray();
                reply = Reply.Json(new
                {
                    summary = scan?.Summary,
                    total = filtered.Length,
                    items = filtered.Skip(offset).Take(limit).ToArray(),
                });
                return true;

            case ("GET", "keys"):
                var s = _orchestrator.ScanResult;
                reply = Reply.Json(new
                {
                    mappings = s?.KeyMappings ?? [],
                    issues = s?.KeyIssues ?? [],
                    coverage = s?.KeyCoverage,
                    providers = s?.ProviderReports ?? [],
                    executableInspections = s?.ExecutableInspections ?? [],
                    missingGuids = s?.MissingGuids ?? [],
                });
                return true;

            case ("GET", "asset/provenance"):
                reply = Reply.Json(_orchestrator.DiagnoseAssetFull(Text("path")));
                return true;

            case ("POST", "keys/preview"):
                var previewReq = Body<KeyImportRequest>();
                reply = Reply.Json(_orchestrator.PreviewKeyImport(previewReq.Guid, previewReq.Key, previewReq.FilePath));
                return true;

            case ("POST", "keys/import"):
                var kr = Body<KeyImportRequest>();
                var keyImportResult = _orchestrator.ImportKeys(kr.Guid, kr.Key, kr.FilePath);
                reply = keyImportResult.Errors.Count > 0 && keyImportResult.ImportedCount == 0
                    ? Reply.Json(new { error = keyImportResult.Errors[0], result = keyImportResult }, 400)
                    : Reply.Json(keyImportResult);
                return true;

            case ("DELETE", "keys"):
                reply = Reply.Json(new { removed = _orchestrator.RemoveStoredKey(Need("guid")) });
                return true;

            case ("GET", "library/extracted"):
                var ws = _orchestrator.GetWorkspaceState();
                var catFilter = Text("category");
                var verFilter = Text("status");
                var fmtFilter = Text("format");
                var allExt = ws.ExtractedAssets;
                var extCache = _extFacetCache;
                if (extCache == null || !ReferenceEquals(extCache.Source, allExt))
                {
                    var verified = 0;
                    var unverified = 0;
                    var cats = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
                    var fmts = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
                    foreach (var e in allExt)
                    {
                        if (e.Status == AssetAvailabilityStatus.EXTRACTED_VERIFIED) verified++;
                        else if (e.Status == AssetAvailabilityStatus.EXTRACTED_UNVERIFIED) unverified++;
                        cats[e.Category] = cats.GetValueOrDefault(e.Category) + 1;
                        fmts[e.Format] = fmts.GetValueOrDefault(e.Format) + 1;
                    }
                    extCache = new ExtractedFacetCache(
                        allExt,
                        verified,
                        unverified,
                        cats.OrderByDescending(kv => kv.Value).Select(kv => (object)new { name = kv.Key, count = kv.Value }).ToArray(),
                        fmts.OrderByDescending(kv => kv.Value).Select(kv => (object)new { name = kv.Key, count = kv.Value }).ToArray());
                    _extFacetCache = extCache;
                }
                IReadOnlyList<ExtractedAssetRecord> extHits = string.IsNullOrEmpty(q) && string.IsNullOrEmpty(catFilter) && string.IsNullOrEmpty(verFilter) && string.IsNullOrEmpty(fmtFilter)
                    ? allExt
                    : allExt.Where(e =>
                        (string.IsNullOrEmpty(q) || e.SourcePath.Contains(q, StringComparison.OrdinalIgnoreCase) || e.OutputPath.Contains(q, StringComparison.OrdinalIgnoreCase) || e.SourceContainerPath.Contains(q, StringComparison.OrdinalIgnoreCase)) &&
                        (string.IsNullOrEmpty(catFilter) || e.Category.Equals(catFilter, StringComparison.OrdinalIgnoreCase)) &&
                        (string.IsNullOrEmpty(verFilter) || e.Status.ToString().Equals(verFilter, StringComparison.OrdinalIgnoreCase)) &&
                        (string.IsNullOrEmpty(fmtFilter) || e.Format.Equals(fmtFilter, StringComparison.OrdinalIgnoreCase)))
                        .ToArray();
                reply = Reply.Json(new
                {
                    total = extHits.Count,
                    items = extHits.Skip(offset).Take(limit).ToArray(),
                    verifiedCount = extCache.Verified,
                    unverifiedCount = extCache.Unverified,
                    unsupportedCount = ws.UnsupportedAssets?.Count ?? ws.Status.AssetsUnsupported,
                    failedCount = ws.FailedExtractions.Count,
                    categories = extCache.Categories,
                    formats = extCache.Formats,
                    outputFolder = ws.Status.OutputFolder,
                });
                return true;

            case ("GET", "library/unsupported"):
                var wsU = _orchestrator.GetWorkspaceState();
                var uCat = Text("category");
                var uFmt = Text("format");
                var uTier = Text("supportTier");
                var uClass = Text("className");
                var uCap = Text("capability");
                var allUnsup = wsU.UnsupportedAssets ?? [];
                var unsupCache = _unsupFacetCache;
                if (unsupCache == null || !ReferenceEquals(unsupCache.Source, allUnsup))
                {
                    var uCats = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
                    var uFmts = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
                    var uTiers = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
                    var uClasses = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
                    var uCaps = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
                    var entries = new UnsupportedRowEntry[allUnsup.Count];
                    for (var i = 0; i < allUnsup.Count; i++)
                    {
                        var u = allUnsup[i];
                        var c = AssetCatalogClassifier.ClassifyUnsupported(u);
                        entries[i] = new UnsupportedRowEntry(u, c.PrimaryClass, c.SupportTier, c.HasParentPackage, c.ParentPackagePath, c.PreviewCapability);
                        uCats[u.Category] = uCats.GetValueOrDefault(u.Category) + 1;
                        uFmts[u.Format] = uFmts.GetValueOrDefault(u.Format) + 1;
                        uTiers[c.SupportTier] = uTiers.GetValueOrDefault(c.SupportTier) + 1;
                        uClasses[c.PrimaryClass] = uClasses.GetValueOrDefault(c.PrimaryClass) + 1;
                        uCaps[c.PreviewCapability] = uCaps.GetValueOrDefault(c.PreviewCapability) + 1;
                    }
                    unsupCache = new UnsupportedFacetCache(
                        allUnsup,
                        entries,
                        uCats.OrderByDescending(kv => kv.Value).Select(kv => (object)new { name = kv.Key, count = kv.Value }).ToArray(),
                        uFmts.OrderByDescending(kv => kv.Value).Select(kv => (object)new { name = kv.Key, count = kv.Value }).ToArray(),
                        uTiers.OrderByDescending(kv => kv.Value).Select(kv => (object)new { name = kv.Key, count = kv.Value }).ToArray(),
                        uClasses.OrderByDescending(kv => kv.Value).Take(150).Select(kv => (object)new { name = kv.Key, count = kv.Value }).ToArray(),
                        uCaps.OrderByDescending(kv => kv.Value).Select(kv => (object)new { name = kv.Key, count = kv.Value }).ToArray());
                    _unsupFacetCache = unsupCache;
                }
                IReadOnlyList<UnsupportedRowEntry> unsupHits =
                    string.IsNullOrEmpty(q) && string.IsNullOrEmpty(uCat) && string.IsNullOrEmpty(uFmt) && string.IsNullOrEmpty(uTier) && string.IsNullOrEmpty(uClass) && string.IsNullOrEmpty(uCap)
                    ? unsupCache.Entries
                    : unsupCache.Entries.Where(r =>
                        (string.IsNullOrEmpty(q) || r.Item.SourcePath.Contains(q, StringComparison.OrdinalIgnoreCase) || r.PrimaryClass.Contains(q, StringComparison.OrdinalIgnoreCase) || r.Item.Reason.Contains(q, StringComparison.OrdinalIgnoreCase) || r.Item.SourceContainerPath.Contains(q, StringComparison.OrdinalIgnoreCase)) &&
                        (string.IsNullOrEmpty(uCat) || r.Item.Category.Equals(uCat, StringComparison.OrdinalIgnoreCase)) &&
                        (string.IsNullOrEmpty(uFmt) || r.Item.Format.Equals(uFmt, StringComparison.OrdinalIgnoreCase)) &&
                        (string.IsNullOrEmpty(uTier) || r.SupportTier.Equals(uTier, StringComparison.OrdinalIgnoreCase)) &&
                        (string.IsNullOrEmpty(uClass) || r.PrimaryClass.Equals(uClass, StringComparison.OrdinalIgnoreCase)) &&
                        (string.IsNullOrEmpty(uCap) || r.PreviewCapability.Equals(uCap, StringComparison.OrdinalIgnoreCase)))
                        .ToArray();
                reply = Reply.Json(new
                {
                    total = unsupHits.Count,
                    items = unsupHits.Skip(offset).Take(limit).Select(r => new
                    {
                        r.Item.SourcePath,
                        r.Item.Category,
                        r.Item.Format,
                        r.Item.SizeBytes,
                        r.Item.SourceFingerprint,
                        r.Item.Reason,
                        r.Item.RecordedAt,
                        r.Item.SourceContainerPath,
                        r.PrimaryClass,
                        r.SupportTier,
                        r.HasParentPackage,
                        r.ParentPackagePath,
                        r.PreviewCapability,
                    }).ToArray(),
                    byCategory = unsupCache.Categories,
                    byFormat = unsupCache.Formats,
                    byTier = unsupCache.Tiers,
                    byClass = unsupCache.Classes,
                    byCapability = unsupCache.Capabilities,
                });
                return true;

            case ("GET", "library/failed"):
                var allFailed = _orchestrator.GetWorkspaceState().FailedExtractions;
                IReadOnlyList<FailedExtractionItem> failedHits = string.IsNullOrEmpty(q)
                    ? allFailed
                    : allFailed.Where(f =>
                        f.SourcePath.Contains(q, StringComparison.OrdinalIgnoreCase) ||
                        f.Format.Contains(q, StringComparison.OrdinalIgnoreCase) ||
                        f.Error.Contains(q, StringComparison.OrdinalIgnoreCase) ||
                        f.SourceContainerPath.Contains(q, StringComparison.OrdinalIgnoreCase)).ToArray();
                reply = Reply.Json(new { total = failedHits.Count, items = failedHits.Skip(offset).Take(limit).ToArray() });
                return true;

            case ("GET", "library/file"):
                var relOut = Need("path");
                var stLib = _orchestrator.GetStatus();
                var extractedRoot = ExtractionService.ExtractedRoot(_orchestrator.Settings.OutputDir, _orchestrator.Settings.GameDir, stLib.GameBuild);
                var safeFull = PathGuard.Resolve(extractedRoot, relOut);
                if (!File.Exists(safeFull))
                {
                    reply = Reply.Error(404, "Extracted file does not exist on disk");
                    return true;
                }
                var extName = Path.GetExtension(safeFull).ToLowerInvariant();
                var mime = extName switch
                {
                    ".png" => "image/png",
                    ".svg" => "image/svg+xml; charset=utf-8",
                    ".json" => "application/json; charset=utf-8",
                    ".proto" or ".txt" or ".ini" or ".cfg" or ".csv" or ".md" or ".xml" or ".uplugin" or ".upluginmanifest" or ".uproject" => "text/plain; charset=utf-8",
                    ".wav" => "audio/wav",
                    ".webm" => "video/webm",
                    ".glb" => "model/gltf-binary",
                    ".ttf" => "font/ttf",
                    ".otf" => "font/otf",
                    _ => "application/octet-stream",
                };
                var fileBytes = File.ReadAllBytes(safeFull);
                reply = extName is ".webm" or ".wav"
                    ? Reply.Ranged(fileBytes, mime, request.Range)
                    : Reply.Bytes(fileBytes, mime);
                return true;

            case ("GET", "locked") when CurrentServices() == null:
                var lockedScan = _orchestrator.ScanResult;
                var idxOnly = _orchestrator.KnownIndex;
                var knownPage = idxOnly?.Search(q, offset: offset, limit: limit);
                reply = Reply.Json(new
                {
                    packs = Array.Empty<LockedPack>(),
                    containers = lockedScan?.Containers ?? [],
                    summary = lockedScan?.Summary,
                    metadata = idxOnly?.Metadata,
                    knownNames = knownPage != null
                        ? new Page<KnownName>(knownPage.Total, knownPage.Items.Select(i => new KnownName(i.ContainerName, i.PackagePath)).ToArray())
                        : GameLibrary.KnownLockedNames(_orchestrator.Settings.OutputDir, q, offset, limit),
                });
                return true;
        }

        reply = default!;
        return false;
    }

    /// <summary>
    /// <c>GET setup</c> reads the first-run values; <c>POST setup</c> saves them and starts opening the game again.
    /// Both work before the game is open, which is when they are needed.
    /// </summary>
    private Reply Setup(Request request)
    {
        if (request.Method != "POST") return Reply.Json(DeducerSettings.Setup(_root));
        try
        {
            DeducerSettings.SaveSetup(_root, JsonSerializer.Deserialize<SetupChange>(request.Body, Reply.JsonOptions) ?? new SetupChange());
            DeducerSettings.LoadOptional(_root, strictKeyFromErrors: true);
            lock (_servicesGate) { _services = null; }
            _ = _orchestrator.RestartAfterSettingsChangeAsync();
            return Reply.Json(new { ready = true });
        }
        catch (Exception e) when (e is ConfigException or JsonException) { return Reply.Json(new { ready = false, error = e.Message }); }
        catch (Exception e) { return Reply.Json(new { ready = false, error = $"{e.GetType().Name}: {e.Message}" }); }
    }

    private Reply RunGameRoute(GameServices s, Request request, string route)
    {
        string? Text(string name) => request.Query.GetValueOrDefault(name) is { Length: > 0 } v ? v : null;
        string Need(string name) => Text(name) ?? throw new ArgumentException($"missing parameter: {name}");
        int? Number(string name) => Text(name) is not { } v ? null : int.TryParse(v, out var n) && n >= 0 ? n : throw new ArgumentException($"not a number: {name}");
        T Body<T>() => JsonSerializer.Deserialize<T>(request.Body, Reply.JsonOptions) ?? throw new ArgumentException("missing body");
        var (q, offset, limit) = (Text("q"), Number("offset") ?? 0, Math.Min(Number("limit") ?? 200, 5000));

        switch (request.Method, route)
        {
            case ("GET", "status"):
                var st = _orchestrator.GetStatus();
                return Reply.Json(new
                {
                    ready = true,
                    setup = false,
                    gameDir = s.Library.GameDir,
                    version = s.Library.Version,
                    counts = new
                    {
                        s.Library.Counts.Paks,
                        s.Library.Counts.Utocs,
                        s.Library.Counts.LockedPaks,
                        s.Library.Counts.LockedUtocs,
                        s.Library.Counts.Files,
                        rawCopiesBeforeDedupe = s.Library.RawCopiesBeforeDedupe,
                    },
                    reconciledSummary = _orchestrator.ScanResult?.Summary,
                    keyCoverage = st.KeyCoverage,
                    fileAccounting = st.FileAccounting,
                    pipelineState = st.State.ToString(),
                    hasMainKey = st.HasMainKey,
                    hasKnownIndex = st.HasKnownIndex,
                });

            case ("GET", "files"): return Reply.Json(s.Library.Search(q, Text("ext"), Text("dir"), Number("patch"), offset, limit));

            case ("GET", "locked"):
                var scan = _orchestrator.ScanResult;
                var idx = _orchestrator.KnownIndex;
                Page<KnownName>? knownPage = null;
                if (idx != null)
                {
                    var p = idx.Search(q, offset: offset, limit: Math.Min(limit, 5000));
                    knownPage = new Page<KnownName>(p.Total, p.Items.Select(x => new KnownName(x.ContainerName, x.PackagePath)).ToArray());
                }
                else
                {
                    knownPage = GameLibrary.KnownLockedNames(s.Settings.OutputDir, q, offset, limit);
                }
                return Reply.Json(new
                {
                    packs = s.Library.SearchLocked(q),
                    knownNames = knownPage,
                    containers = scan?.Containers ?? [],
                    summary = scan?.Summary,
                    metadata = idx?.Metadata,
                });

            case ("GET", "raw"): return Reply.Bytes(s.Library.Read(Need("path"), Number("patch")));
            case ("POST", "export"):
                var export = Body<ExportRequest>();
                return Reply.Json(s.Export(export.Paths ?? [], export.Kind, export.Anim));

            case ("GET", "tables"): return Reply.Json(s.Tables.List(q, offset, limit));
            case ("GET", "table"): return Reply.Json(s.Tables.Page(Need("path"), Number("patch"), offset, limit, q));
            case ("GET", "text"): return Reply.Json(TextPage(s.Tables, Text("lang") ?? "th", q, offset, limit));
            case ("GET", "text/languages"): return Reply.Json(s.Tables.Languages.DistinctBy(l => l.Lang).OrderBy(l => l.Lang, StringComparer.Ordinal));
            case ("GET", "patches"): return Reply.Json(s.Patches.List());
            case ("GET", "patchdiff"): return Reply.Json(s.Patches.Diff(Need("path"), Number("patch") ?? throw new ArgumentException("missing parameter: patch")));
            case ("GET", "protocol/commands"): return Reply.Json(s.Protocol.Commands(q));
            case ("GET", "protocol/files"): return Reply.Json(s.Protocol.Files);
            case ("GET", "protocol/file"): return Reply.Bytes(Encoding.UTF8.GetBytes(s.Protocol.Text(Need("path"))), "text/plain; charset=utf-8");

            case ("GET", "models"): return Reply.Json(s.Media.Models(q, Text("kind"), offset, limit));
            case ("GET", "model"): return Reply.Bytes(s.Media.Model(Need("path")));
            case ("GET", "model/character"): return Reply.Json(s.Media.Character(Need("path")));
            case ("GET", "model/character/diagnostics"): return Reply.Json(s.Media.CharacterDiagnostics(Need("path")));
            case ("GET", "texture"): return Reply.Bytes(s.Media.Texture(Need("path"), Number("maxSize") ?? 0));
            case ("GET", "texture.png"):
            {
                var texPath = Need("path");
                var max = Number("maxSize") ?? 0;
                var png = Number("slice") is { } sIdx && sIdx >= 0
                    ? s.Media.TextureSlicePng(texPath, sIdx, max)
                    : s.Media.TexturePng(texPath, max);
                return Reply.Bytes(png, "image/png");
            }
            case ("GET", "material/preview"):
                return s.Media.PreviewMaterial(Need("path")) is { } matPrev
                    ? Reply.Json(matPrev)
                    : Reply.Error(404, "Material preview unavailable");
            case ("GET", "anim/resolve"):
                return Reply.Json(s.Media.ResolveAnimation(Need("path")));
            case ("GET", "anim/skeleton-rig"):
                return Reply.Bytes(s.Media.SkeletonRigDmdl(Need("path")));
            case ("GET", "physics/preview"):
                return Reply.Json(s.Media.PreviewPhysics(Need("path")));
            case ("GET", "vfx"):
            {
                var vfxPath = Need("path");
                return s.Media.CachedVfxJson("vfx-json", vfxPath, () => s.Media.ReadVfx(vfxPath), Reply.JsonOptions) is { } vfxJson
                    ? Reply.Bytes(vfxJson, "application/json; charset=utf-8")
                    : Reply.Error(404, "Niagara VFX asset not found or unsupported");
            }
            case ("GET", "vfx/field"):
                return s.Media.VectorField(Need("path")) is { Length: > 0 } voxels ? Reply.Bytes(voxels) : Reply.Error(404, "Not a 32³ vector field");
            case ("GET", "vfx/vm"):
            {
                var vmPath = Need("path");
                return s.Media.CachedVfxJson("vfx-vm-json", vmPath, () => s.Media.ReadVfxVm(vmPath), Reply.JsonOptions) is { } vmJson
                    ? Reply.Bytes(vmJson, "application/json; charset=utf-8")
                    : Reply.Error(404, "Not a Niagara system");
            }
            case ("GET", "vfx/gpu-shader"):
                return s.Media.ReadVfxGpuShader(Need("hash")) is { Length: > 0 } gpuJs
                    ? Reply.Bytes(gpuJs, "text/javascript; charset=utf-8")
                    : Reply.Error(404, "GPU shader module unavailable");
            case ("GET", "vfx/catalog"):
                return Reply.Json(s.Media.ListVfxCatalog(q, Text("char"), offset, Number("limit") ?? 100));
            case ("GET", "vfx/coverage"):
                return Reply.Json(s.Media.GetVfxCoverage(Number("sample") ?? 200));
            case ("GET", "world/maps"):
                return Reply.Json(s.Media.ListWorldMaps(
                    q,
                    Text("category"),
                    Text("includeGenerated") is "1" or "true",
                    offset,
                    Number("limit") ?? 150));
            case ("GET", "world/level-index"):
                return Reply.Json(s.Media.WorldLevelIndex());
            case ("GET", "world/overview"):
                return Reply.Json(s.Media.ReadWorldOverview(Need("path")));
            case ("GET", "world/lights"):
                return Reply.Json(Text("dump") is "1" ? s.Media.DumpMapLights(Need("path")) : s.Media.ReadMapLights(Need("path")));
            case ("GET", "geocache"):
                return Reply.Bytes(s.Media.GeometryCache(Need("path")));
            case ("GET", "world/cubemap"):
            {
                var tint = (Text("tint") ?? "1,1,1").Split(',').Select(v => float.Parse(v, System.Globalization.CultureInfo.InvariantCulture)).ToArray();
                var angle = float.Parse(Text("angle") ?? "0", System.Globalization.CultureInfo.InvariantCulture);
                return Reply.Bytes(s.Media.ReflectionMap(Need("path"), tint, angle, Text("sky") is "1"));
            }
            case ("GET", "world/scene"):
            {
                // Kept on disk, so a second open of a map does not parse its cells again. The key holds the build id of
                // the reader; offset and limit are clamped as ReadPage clamps them.
                var scenePath = Need("path");
                var (pageStart, pageSize) = (Math.Max(0, offset), Math.Clamp(Number("limit") ?? 250, 1, 2000));
                // CachedVfxJson answers null for a FileNotFoundException from the read (a missing map already threw while
                // the key was made), so keep that exception: it names the file that is really missing.
                FileNotFoundException? missing = null;
                var scenePage = s.Media.CachedVfxJson($"world-scene-v4-{pageStart}-{pageSize}", scenePath, () =>
                {
                    try { return s.Media.ReadWorldScene(scenePath, pageStart, pageSize); }
                    catch (FileNotFoundException notFound) { missing = notFound; throw; }
                }, Reply.JsonOptions);
                return scenePage != null
                    ? Reply.Bytes(scenePage, "application/json; charset=utf-8")
                    : throw (missing ?? new FileNotFoundException($"{scenePath}: a file this map needs could not be read"));
            }
            case ("POST", "world/materials"):
            {
                var req = Body<WorldMaterialsRequest>();
                return Reply.Json(s.Media.ResolveWorldMaterials(req.Paths ?? []));
            }
            case ("GET", "world/mesh"):
            {
                var wmesh = s.Media.ReadEmbeddedWorldMeshDmdl(Need("umap"), Number("exportIndex") ?? -1);
                return wmesh is { Length: > 0 }
                    ? Reply.Bytes(wmesh)
                    : Reply.Error(404, "Embedded static mesh not found in world package");
            }
            case ("GET", "world/landscape"):
            {
                var lmesh = s.Media.ReadLandscapeDmdl(Need("umap"), Number("exportIndex") ?? -1);
                return lmesh is { Length: > 0 }
                    ? Reply.Bytes(lmesh)
                    : Reply.Error(404, "Landscape component mesh not found in world package");
            }
            case ("GET", "engine/profiles"):
            {
                var reg = EnsureEngineRegistry(s);
                return Reply.Json(new
                {
                    activeProfileId = reg.ActiveProfileId,
                    activeRendererId = reg.ActiveRendererId,
                    profiles = reg.Profiles,
                    adapters = reg.Adapters,
                    backends = reg.Backends,
                });
            }
            case ("GET", "engine/backends"):
            {
                var reg = EnsureEngineRegistry(s);
                return Reply.Json(new
                {
                    activeRendererId = reg.ActiveRendererId,
                    backends = reg.Backends,
                    metrics = reg.Backends.Select(b => reg.GetRenderer(b.Id)?.GetProcessMetrics()).Where(m => m != null).ToArray(),
                });
            }
            case ("POST", "engine/profile/select"):
            {
                var reg = EnsureEngineRegistry(s);
                var req = Body<EngineSelectRequest>();
                var profile = reg.SelectProfile(req.Id);
                return Reply.Json(new
                {
                    activeProfileId = reg.ActiveProfileId,
                    activeRendererId = reg.ActiveRendererId,
                    profile,
                });
            }
            case ("POST", "engine/renderer/select"):
            {
                var reg = EnsureEngineRegistry(s);
                var req = Body<EngineSelectRequest>();
                var backend = reg.SelectRenderer(req.Id);
                _orchestrator.UpdateSettings(new SettingsUpdate(PreferredRenderer: req.Id));
                return Reply.Json(new
                {
                    activeProfileId = reg.ActiveProfileId,
                    activeRendererId = reg.ActiveRendererId,
                    backend,
                });
            }
            case ("POST", "engine/native-render/cancel"):
            {
                var reg = EnsureEngineRegistry(s);
                foreach (var b in reg.Backends)
                    reg.GetRenderer(b.Id)?.ShutdownAsync().GetAwaiter().GetResult();
                return Reply.Json(new { cancelled = true });
            }
            case ("GET", "engine/render-image"):
            {
                var imgPath = Need("path");
                var rendersRoot = Path.TrimEndingDirectorySeparator(Path.GetFullPath(Path.Combine(s.Settings.OutputDir, "renders")));
                var fullImg = Path.GetFullPath(imgPath);
                if (!fullImg.StartsWith(rendersRoot + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase) ||
                    !fullImg.EndsWith(".png", StringComparison.OrdinalIgnoreCase))
                {
                    return Reply.Error(403, "Only rendered PNG files inside output renders folder can be viewed.");
                }
                if (!File.Exists(fullImg)) return Reply.Error(404, "Rendered image not found.");
                return Reply.Bytes(File.ReadAllBytes(fullImg), "image/png");
            }
            case ("GET", "engine/render-frame"):
            {
                var dirPath = Need("dir");
                var frameIdx = Number("index") ?? 0;
                var rendersRoot = Path.TrimEndingDirectorySeparator(Path.GetFullPath(Path.Combine(s.Settings.OutputDir, "renders")));
                var fullDir = Path.GetFullPath(dirPath);
                if (!fullDir.StartsWith(rendersRoot + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase))
                    return Reply.Error(403, "Only frames inside output renders folder can be read.");
                var frameFile = Path.Combine(fullDir, $"frame_{frameIdx:00000}.png");
                if (!File.Exists(frameFile)) return Reply.Error(404, $"Frame {frameIdx} not found.");
                return Reply.Bytes(File.ReadAllBytes(frameFile), "image/png");
            }
            case ("GET", "engine/render-video"):
            {
                var vidPath = Need("path");
                var rendersRoot = Path.TrimEndingDirectorySeparator(Path.GetFullPath(Path.Combine(s.Settings.OutputDir, "renders")));
                var fullVid = Path.GetFullPath(vidPath);
                if (!fullVid.StartsWith(rendersRoot + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase) ||
                    !fullVid.EndsWith(".mp4", StringComparison.OrdinalIgnoreCase))
                {
                    return Reply.Error(403, "Only rendered MP4 files inside output renders folder can be streamed.");
                }
                if (!File.Exists(fullVid)) return Reply.Error(404, "Rendered video not found.");
                return Reply.Bytes(File.ReadAllBytes(fullVid), "video/mp4");
            }
            case ("POST", "engine/native-render"):
            {
                if (!_ueRenderGate.Wait(0))
                    return Reply.Error(409, "UE 5.4 render/export is already running. Please wait for it to finish.");
                try
                {
                    var reg = EnsureEngineRegistry(s);
                    var req = Body<EngineRenderRequest>();
                    var profile = reg.GetProfile(reg.ActiveProfileId)!;
                    var adapter = reg.GetAdapter(profile.AdapterId) ?? throw new InvalidOperationException("No adapter for active profile.");
                    var rendererId = string.IsNullOrWhiteSpace(req.BackendId) ? reg.ActiveRendererId : req.BackendId;
                    var renderer = reg.GetRenderer(rendererId) ?? throw new ArgumentException($"Unknown renderer backend: {rendererId}");

                    var probe = renderer.ProbeRuntime();
                    if (probe.Availability is Deducer.Core.Engine.RendererAvailability.MissingRuntime or Deducer.Core.Engine.RendererAvailability.NotValidated)
                    {
                        return Reply.Json(new Deducer.Core.Engine.RenderResult(
                            false, rendererId, "Blocked", null, null, 0, 0, 0,
                            $"Renderer '{rendererId}' is {probe.Availability}: {probe.Detail}",
                            ["No silent fallback performed."], probe.Detail), 422);
                    }

                    var outRoot = Path.Combine(s.Settings.OutputDir, "renders", DateTimeOffset.UtcNow.ToString("yyyyMMdd_HHmmss"));
                    Directory.CreateDirectory(outRoot);
                    var w = req.Width > 0 ? req.Width : s.Settings.DefaultRenderWidth;
                    var h = req.Height > 0 ? req.Height : s.Settings.DefaultRenderHeight;
                    var samples = req.Samples > 0 ? req.Samples : s.Settings.DefaultRenderSamples;

                    var scene = adapter.BuildNormalizedSceneAsync(new Deducer.Core.Engine.AssetAdapterQuery(
                        req.AssetPath,
                        req.Kind,
                        MaxNodes: req.RingCount > 0 ? 1500 : 400,
                        BundleExportDir: outRoot,
                        HalfExtentMeters: req.HalfExtentMeters > 0 ? req.HalfExtentMeters : 64f,
                        MaxCells: req.RingCount > 0 ? Math.Max(12, (req.RingCount + 1) * 4) : 6,
                        RingCount: req.RingCount,
                        RingStepMeters: req.HalfExtentMeters > 0 ? req.HalfExtentMeters : 64f,
                        IncludeLandscape: true,
                        EvalTimeSeconds: req.TimeSec,
                        VideoStartSeconds: req.RenderVideo ? req.StartSec : null,
                        VideoEndSeconds: req.RenderVideo ? req.EndSec : null,
                        VideoFps: req.RenderVideo ? req.Fps : null)).GetAwaiter().GetResult();
                    var outPng = Path.Combine(outRoot, "render.png");
                    var outMp4 = Path.Combine(outRoot, "render.mp4");
                    var opts = new Dictionary<string, object?>
                    {
                        ["gameProfile"] = string.IsNullOrWhiteSpace(req.GameProfile)
                            ? (req.Kind.Equals("world", StringComparison.OrdinalIgnoreCase) ? "silver-palace-world" : "silver-palace")
                            : req.GameProfile,
                        ["skyMode"] = string.IsNullOrWhiteSpace(req.SkyMode)
                            ? (req.Kind.Equals("world", StringComparison.OrdinalIgnoreCase) ? "daytime" : "studio")
                            : req.SkyMode,
                        ["requireLiveRender"] = req.RequireLiveRender,
                        ["openInEditor"] = req.OpenInEditor,
                        ["renderVideo"] = req.RenderVideo,
                        ["outputVideoPath"] = outMp4,
                    };
                    var result = renderer.RenderSceneAsync(new Deducer.Core.Engine.RenderRequest(
                        Guid.NewGuid().ToString("N")[..8], scene, outRoot, outPng,
                        w, h, samples, req.QualityMode, EngineOptions: opts)).GetAwaiter().GetResult();
                    if (req.OpenInEditor && result.Success && string.Equals(rendererId, "unreal-native", StringComparison.OrdinalIgnoreCase))
                    {
                        var ueDir = Deducer.Media.Engine.UnrealRendererBackend.FindUnreal54Directory();
                        var uproject = Deducer.Media.Engine.UnrealRendererBackend.FindUprojectPath(_root);
                        var ueEditor = ueDir != null ? Path.Combine(ueDir, "Engine", "Binaries", "Win64", "UnrealEditor.exe") : null;
                        if (ueEditor != null && File.Exists(ueEditor) && uproject != null)
                        {
                            string? savedLevel = null;
                            var candidates = new List<string> { Path.Combine(outRoot, "ue54_capture_report.json") };
                            if (result.BundleManifestPath != null)
                                candidates.Add(Path.Combine(Path.GetDirectoryName(result.BundleManifestPath)!, "ue54_capture_report.json"));
                            foreach (var capRep in candidates)
                            {
                                if (!File.Exists(capRep)) continue;
                                try
                                {
                                    using var doc = System.Text.Json.JsonDocument.Parse(File.ReadAllText(capRep));
                                    if (doc.RootElement.TryGetProperty("savedLevelPath", out var sl))
                                        savedLevel = sl.GetString();
                                    if (!string.IsNullOrWhiteSpace(savedLevel)) break;
                                }
                                catch { }
                            }
                            var umapExists = false;
                            if (!string.IsNullOrWhiteSpace(savedLevel) && savedLevel.StartsWith("/Game/", StringComparison.OrdinalIgnoreCase))
                            {
                                var rel = savedLevel["/Game/".Length..].Replace('/', Path.DirectorySeparatorChar) + ".umap";
                                var diskPath = Path.Combine(Path.GetDirectoryName(uproject)!, "Content", rel);
                                umapExists = File.Exists(diskPath) && new FileInfo(diskPath).Length > 1024;
                            }
                            if (!umapExists)
                            {
                                return Reply.Json(result with
                                {
                                    Success = false,
                                    Status = "Failed",
                                    Error = $"UE 5.4 level was not saved on disk ({savedLevel ?? "null"}); aborted launching empty Editor.",
                                }, 422);
                            }
                            var edArgs = $"\"{uproject}\" \"{savedLevel}\"";
                            System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(ueEditor, edArgs) { UseShellExecute = true });
                        }
                    }
                    return Reply.Json(result, result.Success ? 200 : 422);
                }
                finally
                {
                    _ueRenderGate.Release();
                }
            }
            case ("GET", "anims"):
            {
                var modelParam = Text("model");
                if (modelParam != null && modelParam.StartsWith("skelrig:", StringComparison.OrdinalIgnoreCase))
                {
                    var resolved = s.Media.ResolveAnimation(modelParam["skelrig:".Length..]);
                    modelParam = resolved.CompatibleModels.FirstOrDefault()?.Path;
                    if (modelParam == null)
                        return Reply.Json(new { total = 0, items = Array.Empty<object>() });
                }
                var anims = s.Media.Anims(modelParam, q, offset, limit);
                return Reply.Json(new
                {
                    anims.Total,
                    Items = anims.Items.Select(a => new
                    {
                        a.Path,
                        a.Name,
                        a.Duration,
                        a.Frames,
                        a.Additive,
                        a.Skeleton,
                        a.Error,
                        Timeline = s.Timelines.ForAnim(a.Path),
                    }),
                });
            }
            case ("GET", "anim"): return Reply.Bytes(s.Media.Anim(Need("path")));
            case ("GET", "sequences"): return Reply.Json(s.Media.Sequences(q, offset, limit));
            case ("GET", "timelines"): return Reply.Json(s.Timelines.Page(q, Text("group"), Text("role"), Text("sound"), offset, limit));
            case ("GET", "sequence"): return Reply.Bytes(s.Media.Sequence(Need("path")), "application/json; charset=utf-8");
            case ("GET", "sequence/environment"): return Reply.Json(s.Media.ResolveSequenceEnvironment(Need("path")));
            case ("GET", "videos"): return Reply.Json(s.Videos.List());
            case ("GET", "video"): return Reply.Ranged(s.Videos.Webm(Need("path")), "video/webm", request.Range);

            case ("GET", "audio/status"): return Reply.Json(new { decoder = s.Audio.CanDecode, voices = s.Audio.Voices });
            case ("GET", "audio/events"): return Reply.Json(s.Audio.Events(q, offset, limit));
            case ("GET", "audio/voices"): return Reply.Json(s.Audio.VoiceLines(q, offset, limit));
            case ("GET", "audio/wav"): return Reply.Bytes(s.Audio.Wav(Need("path")), "audio/wav");
            case ("GET", "audio/bank-wem"):
                if (!uint.TryParse(Need("wemId"), out var wemId)) throw new ArgumentException("invalid wemId");
                return Reply.Bytes(s.Audio.BankWemWav(Need("path"), wemId), "audio/wav");
            case ("GET", "font"):
                var fontPath = Need("path").Replace('\\', '/');
                if (!s.Library.Files.ContainsKey(fontPath)) throw new FileNotFoundException($"Font file not found: {fontPath}");
                var fontBytes = s.Library.GetCopy(fontPath).Read();
                var (validFont, fontMime) = AssetInspectService.ValidateFontHeader(fontBytes);
                if (!validFont) return Reply.Error(422, "Requested file does not start with a valid TTF/OTF/SFNT header.");
                return Reply.Bytes(fontBytes, fontMime);
            case ("GET", "asset/inspect"):
                return Reply.Json(_inspector.Inspect(s, Need("path"), Number("maxChars") ?? 65_000));
            case ("GET", "audio/cues") when Text("video") is { } video:
                return Reply.Json(s.Audio.VideoCues(video, Text("voice"), Text("text") ?? s.Settings.Language));
            case ("GET", "audio/cues"):
                var sequence = s.Library.Get(Need("path")).Path;
                var (voice, textLang) = (Text("voice"), Text("text") ?? s.Settings.Language);
                // Kept on disk (about 20 s for an open-world cut, at every open and every reload).
                return Reply.Json(s.Media.CachedIndexJson($"cues-v1|{sequence}|{voice}|{textLang}", () =>
                {
                    var (start, fps, events) = s.Media.SequenceEvents(sequence);
                    return s.Audio.SequenceCues(sequence, events.Select(e => new SequenceEvent(e.Time, e.Id)).ToArray(), start, fps, voice, textLang);
                }));

            case ("GET", "story/levels"):
                var levelSequence = s.Library.Get(Need("path")).Path;
                var (levelStart, levelFps, levelEvents) = s.Media.SequenceEvents(levelSequence);
                return Reply.Json(s.Audio.SequenceLevels(levelSequence, levelEvents.Select(e => new SequenceEvent(e.Time, e.Id)).ToArray(), levelStart, levelFps));

            // A recorded timeline, sent in pieces because it can be hundreds of megabytes.
            case ("POST", "video"):
                long? videoOffset = long.TryParse(Text("offset"), out var parsedOffset) ? parsedOffset : null;
                return Reply.Json(new { path = s.Exporter.Append($"videos/{Need("name")}.mp4", request.Body, (Number("part") ?? 0) == 0, videoOffset) });
            case ("POST", "cache/clear"): return Reply.Json(new { freedBytes = s.Media.ClearCache() + s.Audio.ClearCache() });

            case ("GET", "poses") when Text("name") is { } name:
                return s.Poses.Get(Need("model"), name) is { } pose ? Reply.Json(pose) : Reply.Error(404, "no such pose");
            case ("GET", "poses"): return Reply.Json(s.Poses.List(Text("model")));
            case ("PUT", "poses"): return Reply.Json(s.Poses.Put(Need("model"), Need("name"), Body<JsonElement>()));
            case ("DELETE", "poses"):
                return s.Poses.Delete(Need("model"), Need("name")) ? Reply.Json(new { deleted = true }) : Reply.Error(404, "no such pose");
        }
        return Reply.Error(404, $"no such route: {request.Method} {route}");
    }

    /// <summary>
    /// Opens Explorer at an exported file, or at the export folder. Only places inside that folder can be shown, so a
    /// page cannot make Explorer open anything else.
    /// </summary>
    private static void Reveal(string outputDir, string? path)
    {
        var root = Path.TrimEndingDirectorySeparator(Path.GetFullPath(outputDir));
        var full = Path.TrimEndingDirectorySeparator(Path.GetFullPath(string.IsNullOrEmpty(path) ? root : path));
        if (!full.Equals(root, StringComparison.OrdinalIgnoreCase) && !full.StartsWith(root + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase))
            throw new ArgumentException("only files in the export folder can be shown");
        if (full == root) Directory.CreateDirectory(root);
        else if (!File.Exists(full) && !Directory.Exists(full)) throw new FileNotFoundException("the exported file is no longer there");
        // A Windows path cannot hold a quote, so quoting it is safe.
        var arguments = File.Exists(full) ? $"/select,\"{full}\"" : $"\"{full}\"";
        System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo("explorer.exe", arguments) { UseShellExecute = false })?.Dispose();
    }

    private static object TextPage(TableService tables, string lang, string? q, int offset, int limit)
    {
        var page = tables.Text(lang, q, offset, limit);
        TableColumn Column(string name, string type) => new(name, type, false, "");
        return new { name = lang, schema = "", columns = new[] { Column("table", "string"), Column("id", "uint64"), Column("text", "string") }, total = page.Total, rows = page.Items };
    }

    private void CheckMemoryPressure()
    {
        try
        {
            var now = Environment.TickCount64;
            var elapsed = now - Interlocked.Read(ref _lastAutoTrimTicks);
            if (elapsed < 15_000) return;
            using var proc = Process.GetCurrentProcess();
            var ws = proc.WorkingSet64;
            var managed = GC.GetTotalMemory(false);
            // A few seconds after a load settles, give back what the garbage collector holds (no cache is dropped): loading a
            // scene leaves gigabytes of garbage in the managed heap and the process keeps it until the next collection.
            if (now - Interlocked.Read(ref _lastActivityTicks) >= 8_000 && elapsed >= 20_000 && managed > 500L * 1024 * 1024 && Interlocked.CompareExchange(ref _trimming, 1, 0) == 0)
            {
                try
                {
                    GCSettings.LargeObjectHeapCompactionMode = GCLargeObjectHeapCompactionMode.CompactOnce;
                    GC.Collect(GC.MaxGeneration, GCCollectionMode.Forced, blocking: true, compacting: true);
                    if (OperatingSystem.IsWindows()) SetProcessWorkingSetSize(proc.Handle, -1, -1);
                }
                finally { Interlocked.Exchange(ref _trimming, 0); Interlocked.Exchange(ref _lastAutoTrimTicks, Environment.TickCount64); }
                return;
            }
            var idle = now - Interlocked.Read(ref _lastActivityTicks) >= 60_000;
            var overIdleLimit = idle && elapsed >= 60_000 && (ws > 1_400L * 1024 * 1024 || managed > 950L * 1024 * 1024);
            var overHardLimit = ws > 2_200L * 1024 * 1024 || managed > 1_800L * 1024 * 1024;
            if (!overIdleLimit && !overHardLimit) return;
            Interlocked.Exchange(ref _lastAutoTrimTicks, now);
            TrimMemory();
        }
        catch { /* periodic best-effort trim */ }
    }

    private object TrimMemory()
    {
        if (Interlocked.CompareExchange(ref _trimming, 1, 0) != 0)
        {
            using var busyProc = Process.GetCurrentProcess();
            var m = GC.GetTotalMemory(false);
            return new { beforeWorkingSetBytes = busyProc.WorkingSet64, afterWorkingSetBytes = busyProc.WorkingSet64, beforeManagedBytes = m, afterManagedBytes = m, freedWorkingSetBytes = 0L };
        }
        try
        {
            using var proc = Process.GetCurrentProcess();
            var beforeWs = proc.WorkingSet64;
            var beforeManaged = GC.GetTotalMemory(false);

            CurrentServices()?.ClearInMemoryCaches();
            _extFacetCache = null;
            _unsupFacetCache = null;

            GCSettings.LargeObjectHeapCompactionMode = GCLargeObjectHeapCompactionMode.CompactOnce;
            GC.Collect(GC.MaxGeneration, GCCollectionMode.Aggressive, blocking: true, compacting: true);
            GC.WaitForPendingFinalizers();
            GC.Collect(GC.MaxGeneration, GCCollectionMode.Aggressive, blocking: true, compacting: true);
            if (OperatingSystem.IsWindows())
                SetProcessWorkingSetSize(proc.Handle, -1, -1);

            proc.Refresh();
            var afterWs = proc.WorkingSet64;
            var afterManaged = GC.GetTotalMemory(false);
            return new
            {
                beforeWorkingSetBytes = beforeWs,
                afterWorkingSetBytes = afterWs,
                beforeManagedBytes = beforeManaged,
                afterManagedBytes = afterManaged,
                freedWorkingSetBytes = Math.Max(0L, beforeWs - afterWs),
            };
        }
        finally
        {
            Interlocked.Exchange(ref _trimming, 0);
        }
    }

    public void Dispose()
    {
        _memoryTimer.Dispose();
        _ueRenderGate.Dispose();
        _orchestrator.Dispose();
    }

    private sealed class HostAdapters(Backend owner) : IPipelineHostAdapters
    {
        public IMediaConverterBridge CreateMediaBridge(GameLibrary library, DeducerSettings settings)
        {
            var services = owner.CurrentServices();
            if (services != null && ReferenceEquals(services.Library, library))
                return new MediaConverterBridge(services.Media);
            var media = new MediaService(library.Provider, settings.CacheDir, settings.GameDir);
            return new MediaConverterBridge(media);
        }

        public void OnLibraryReady(DeducerSettings settings, GameLibrary library)
        {
            var services = GameServices.FromLibrary(
                settings,
                library,
                owner._orchestrator.KnownIndex,
                owner._orchestrator.ScanResult,
                owner._orchestrator.DiagnosePackage);
            lock (owner._servicesGate)
            {
                owner._services = services;
            }
            _ = Task.Run(() =>
            {
                try
                {
                    services.Media.Models(limit: 1);
                    services.Media.Anims(limit: 1);
                    services.Audio.Warm();
                }
                catch (Exception) { }
            });
        }
    }
}

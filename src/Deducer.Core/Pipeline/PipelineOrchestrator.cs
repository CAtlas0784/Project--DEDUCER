using System.IO.Compression;
using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;
using Deducer.Core.Archives;
using Deducer.Core.Audio;
using Deducer.Core.Config;
using Deducer.Core.Diagnostics;
using Deducer.Core.Export;
using Deducer.Core.Patches;
using Deducer.Core.Poses;
using Deducer.Core.Protocol;
using Deducer.Core.Security;
using Deducer.Core.Tables;
using Deducer.Core.Video;

namespace Deducer.Core.Pipeline;

public sealed record PackageAvailabilityDetail(
    AssetAvailabilityStatus Status,
    string? ContainerName,
    string Reason);

public interface IPipelineHostAdapters
{
    IMediaConverterBridge? CreateMediaBridge(GameLibrary library, DeducerSettings settings);
    void OnLibraryReady(DeducerSettings settings, GameLibrary library);
}

public sealed class PipelineOrchestrator : IDisposable
{
    private const int MaxLogLines = 300;
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web)
    {
        WriteIndented = true,
        Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
    };
    private static readonly JsonSerializerOptions CompactJson = new(JsonSerializerDefaults.Web)
    {
        WriteIndented = false,
        Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
    };

    private readonly string _root;
    private readonly SecureKeyStore _keyStore;
    private readonly Func<string, string?> _env;
    private readonly IPipelineHostAdapters? _adapters;
    private readonly IReadOnlyList<IKeyProvider> _extraProviders;
    private readonly HttpMessageHandler? _httpHandler;
    private readonly ExtractionService _extractor = new();
    private readonly long _minFreeDiskBytes;

    private readonly object _stateGate = new();
    private readonly object _pauseGate = new();
    private ManualResetEventSlim _resumeEvent = new(true);
    private CancellationTokenSource? _runCts;
    private Task? _activeTask;

    private DeducerSettings _settings;
    private GameLibrary? _library;
    private TableService? _tables;
    private PatchService? _patches;
    private ProtocolService? _protocol;
    private VideoService? _videos;
    private Exporter? _exporter;
    private PoseStore? _poses;
    private AudioService? _audio;

    private ContainerScanResult? _scan;
    private KnownAssetIndex? _knownIndex;
    private PipelineCheckpoint _checkpoint = new();
    private List<PipelineRunHistoryEntry> _history = [];
    private WorkspaceListCache? _workspaceListCache;
    private readonly List<string> _logs = [];
    private IReadOnlyList<ArchiveKey> _knownSecrets = [];

    private PipelineState _state = PipelineState.IDLE;
    private PipelineState _prePauseState = PipelineState.EXTRACTING;
    private string _headlineTh = "พร้อมทำงาน";
    private string _headlineEn = "Ready";
    private string _detailTh = "รอเริ่มการตรวจสอบ";
    private string _detailEn = "Waiting to start";
    private string? _waitingReason;
    private ExtractScope _activeScope = ExtractScope.Core;
    private int _done;
    private int _total;
    private string _currentItem = "";
    private long _bytesProcessed;
    private int _skippedUnchanged;
    private DateTimeOffset? _extractStartedAt;
    private long _freeDiskBytes;
    private string _runId = "";
    private DateTimeOffset _startedAt = DateTimeOffset.UtcNow;
    private DateTimeOffset _updatedAt = DateTimeOffset.UtcNow;
    private string? _explicitTsvPath;
    private bool _keyDiscoveryRefreshed;
    private string _keyDiscoveryReason = "";
    private readonly List<string> _blockers = [];
    private int _cachedExtractedCount;
    private int _cachedVerifiedCount;
    private int _cachedUnsupportedCount;
    private int _cachedSidecarCount;
    private long _cachedOutputBytes;
    private int _cachedFailedCount;
    private int _lastQueuedCount;
    private IReadOnlyDictionary<string, int> _cachedByCategory = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
    private FileAccountingSummary? _cachedFileAccounting;

    public PipelineOrchestrator(
        string root,
        SecureKeyStore? keyStore = null,
        Func<string, string?>? env = null,
        IPipelineHostAdapters? adapters = null,
        long minFreeDiskBytes = 128L * 1024 * 1024,
        IEnumerable<IKeyProvider>? extraProviders = null,
        HttpMessageHandler? httpHandler = null)
    {
        _root = Path.GetFullPath(root);
        _keyStore = keyStore ?? new SecureKeyStore();
        _env = env ?? Environment.GetEnvironmentVariable;
        _adapters = adapters;
        _minFreeDiskBytes = minFreeDiskBytes;
        _extraProviders = extraProviders?.ToArray() ?? [];
        _httpHandler = httpHandler;
        _settings = DeducerSettings.LoadOptional(_root, _env);
    }

    public DeducerSettings Settings { get { lock (_stateGate) return _settings; } }
    public GameLibrary? Library { get { lock (_stateGate) return _library; } }
    public TableService? Tables { get { lock (_stateGate) return _tables; } }
    public PatchService? Patches { get { lock (_stateGate) return _patches; } }
    public ProtocolService? Protocol { get { lock (_stateGate) return _protocol; } }
    public VideoService? Videos { get { lock (_stateGate) return _videos; } }
    public Exporter? Exporter { get { lock (_stateGate) return _exporter; } }
    public PoseStore? Poses { get { lock (_stateGate) return _poses; } }
    public AudioService? Audio { get { lock (_stateGate) return _audio; } }
    public ContainerScanResult? ScanResult { get { lock (_stateGate) return _scan; } }
    public KnownAssetIndex? KnownIndex { get { lock (_stateGate) return _knownIndex; } }
    public SecureKeyStore KeyStore => _keyStore;

    public void StartOnLaunchIfEnabled()
    {
        if (_settings.AutoProcessOnLaunch)
            Start(_settings.AutoExtractAllOnLaunch ? ExtractScope.Full : ExtractScope.Core);
        else
            Log("Auto processing on launch is disabled in settings.");
    }

    public Task Start(ExtractScope? scopeOverride = null, bool forceReExtract = false, bool retryFailedOnly = false)
    {
        CancellationTokenSource cts;
        lock (_stateGate)
        {
            if (_activeTask is { IsCompleted: false })
                return _activeTask;

            _settings = DeducerSettings.LoadOptional(_root, _env);
            _activeScope = scopeOverride ?? (_settings.AutoExtractAllOnLaunch ? ExtractScope.Full : ExtractScope.Core);
            _runCts?.Dispose();
            _runCts = new CancellationTokenSource();
            cts = _runCts;
            _resumeEvent.Set();
            _runId = Guid.NewGuid().ToString("N")[..12];
            _startedAt = DateTimeOffset.UtcNow;
            _done = 0;
            _total = 0;
            _bytesProcessed = 0;
            _skippedUnchanged = 0;
            _extractStartedAt = null;
            _currentItem = "";
            _waitingReason = null;
            _keyDiscoveryRefreshed = false;
            _keyDiscoveryReason = "";
            _blockers.Clear();
            _activeTask = Task.Run(() => RunPipelineAsync(forceReExtract, retryFailedOnly, cts.Token));
            return _activeTask;
        }
    }

    public async Task StartAndWaitAsync(ExtractScope? scopeOverride = null, bool forceReExtract = false, bool retryFailedOnly = false)
    {
        await Start(scopeOverride, forceReExtract, retryFailedOnly);
    }

    public void Pause()
    {
        lock (_pauseGate)
        {
            if (_state is PipelineState.COMPLETED or PipelineState.PARTIAL_COMPLETED or PipelineState.CANCELLED or PipelineState.FAILED or PipelineState.IDLE or PipelineState.WAITING_FOR_INPUT or PipelineState.PAUSED)
                return;
            _prePauseState = _state;
            _resumeEvent.Reset();
            SetStage(PipelineState.PAUSED,
                "หยุดชั่วคราว", "Paused",
                "สามารถกดดำเนินการต่อเพื่อทำงานจากจุดล่าสุดได้ทันที", "Click Resume to continue from the last checkpoint.");
            Log("Pipeline paused by user.");
        }
    }

    public void Resume()
    {
        lock (_pauseGate)
        {
            if (_state != PipelineState.PAUSED) return;
            _resumeEvent.Set();
            SetStage(_prePauseState,
                "กำลังทำงานต่อจากจุดล่าสุด", "Resuming from checkpoint",
                "กำลังดำเนินการต่อ", "Continuing from checkpoint...");
            Log("Pipeline resumed by user.");
        }
    }

    public void Cancel()
    {
        lock (_stateGate)
        {
            _resumeEvent.Set();
            _runCts?.Cancel();
        }
        Log("Cancellation requested by user.");
    }

    public PipelineStatusSnapshot GetStatus()
    {
        lock (_stateGate)
        {
            var containers = _scan?.Containers ?? [];
            var build = ResolveBuildName();
            var hasMainKey = _settings.HasPrimaryKey || (_scan?.KeyMappings.Any(k => k.Guid == KeyGuidHelper.ZeroGuidHex && k.Status == KeyStatus.KEY_VALIDATED) ?? false);
            var elapsedSec = _extractStartedAt.HasValue ? Math.Max(0.1, (DateTimeOffset.UtcNow - _extractStartedAt.Value).TotalSeconds) : 0;
            var itemsPerSec = elapsedSec > 0 && _done > 0 ? Math.Round(_done / elapsedSec, 1) : 0;
            var bytesPerSec = elapsedSec > 0 && _bytesProcessed > 0 ? (long)(_bytesProcessed / elapsedSec) : 0;
            var byCategory = _cachedByCategory;

            return new PipelineStatusSnapshot(
                State: _state,
                HeadlineTh: _headlineTh,
                HeadlineEn: _headlineEn,
                DetailTh: _detailTh,
                DetailEn: _detailEn,
                WaitingReason: _waitingReason,
                AutoProcessOnLaunch: _settings.AutoProcessOnLaunch,
                AutoExtractAllOnLaunch: _settings.AutoExtractAllOnLaunch,
                ExtractScope: _activeScope,
                Done: _done,
                Total: _total,
                CurrentItem: _currentItem,
                BytesProcessed: _bytesProcessed,
                ContainersScanned: containers.Count,
                ContainersTotal: containers.Count,
                ContainersReadable: _scan?.Summary.ReadableContainers ?? 0,
                ContainersWaitingForKey: _scan?.Summary.WaitingForKeyContainers ?? 0,
                ContainersMissingFile: _scan?.Summary.MissingFileContainers ?? 0,
                ContainersError: _scan?.Summary.ErrorContainers ?? 0,
                KnownPathsTotal: _knownIndex?.Records.Count ?? 0,
                AssetsDiscovered: (_library?.Counts.Files ?? 0) + (_knownIndex?.Records.Count ?? 0),
                AssetsExtracted: _cachedExtractedCount,
                AssetsVerified: _cachedVerifiedCount,
                AssetsFailed: _cachedFailedCount,
                OutputBytes: _cachedOutputBytes,
                FreeDiskBytes: _freeDiskBytes,
                MinimumDiskBytes: _minFreeDiskBytes,
                GameDir: _settings.GameDir,
                GameDirSource: _settings.GameDirSource,
                GameBuild: build,
                HasMainKey: hasMainKey,
                HasKnownIndex: _knownIndex != null,
                KnownIndexVersionMismatch: _knownIndex?.Metadata.VersionMismatch ?? false,
                KnownIndexWarning: _knownIndex?.Metadata.MismatchWarning,
                OutputFolder: LibraryBuildFolder(build),
                Blockers: _blockers.ToArray(),
                RecentLogs: _logs.TakeLast(100).ToArray(),
                RunId: _runId,
                StartedAt: _startedAt,
                UpdatedAt: _updatedAt,
                AssetsSkippedUnchanged: _skippedUnchanged,
                PhysicalArchiveFiles: _scan?.Summary.PhysicalArchiveFiles ?? 0,
                LockedPakContainers: _scan?.Summary.LockedPakContainers ?? 0,
                LockedUtocContainers: _scan?.Summary.LockedUtocContainers ?? 0,
                TotalBytes: _scan?.Summary.TotalBytes ?? 0,
                ReadableBytes: _scan?.Summary.ReadableBytes ?? 0,
                LockedBytes: _scan?.Summary.LockedBytes ?? 0,
                ItemsPerSecond: itemsPerSec,
                BytesPerSecond: bytesPerSec,
                KeyCoverage: _scan?.KeyCoverage,
                ExtractedByCategory: byCategory,
                ProviderReports: _scan?.ProviderReports,
                KeyDiscoveryRefreshed: _keyDiscoveryRefreshed,
                KeyDiscoveryReason: _keyDiscoveryReason,
                FileAccounting: _cachedFileAccounting,
                AssetsUnsupported: _cachedUnsupportedCount,
                AssetsSidecarLinked: _cachedSidecarCount);
        }
    }

    public PipelineWorkspaceState GetWorkspaceState()
    {
        lock (_stateGate)
        {
            var extCount = _checkpoint.ExtractedItems.Count;
            var unsupCount = _checkpoint.UnsupportedItems.Count;
            var failCount = _checkpoint.FailedItems.Count;
            var histCount = _history.Count;
            var c = _workspaceListCache;
            if (c == null || !ReferenceEquals(c.Checkpoint, _checkpoint) || c.UpdatedAt != _checkpoint.UpdatedAt ||
                c.ExtCount != extCount || c.UnsupCount != unsupCount || c.FailCount != failCount || c.HistCount != histCount)
            {
                c = new WorkspaceListCache(
                    _checkpoint,
                    _checkpoint.UpdatedAt,
                    extCount,
                    unsupCount,
                    failCount,
                    histCount,
                    _checkpoint.ExtractedItems.Values.OrderBy(e => e.OutputPath, StringComparer.OrdinalIgnoreCase).ToArray(),
                    _checkpoint.FailedItems.Values.OrderBy(f => f.SourcePath, StringComparer.OrdinalIgnoreCase).ToArray(),
                    _history.OrderByDescending(h => h.StartedAt).ToArray(),
                    _checkpoint.UnsupportedItems.Values.OrderBy(u => u.SourcePath, StringComparer.OrdinalIgnoreCase).ToArray());
                _workspaceListCache = c;
            }
            return new PipelineWorkspaceState(
                Status: GetStatus(),
                Scan: _scan,
                KnownIndex: _knownIndex,
                ExtractedAssets: c.Extracted,
                FailedExtractions: c.Failed,
                History: c.History,
                UnsupportedAssets: c.Unsupported);
        }
    }

    public Task RestartAfterSettingsChangeAsync() => RestartAfterChangeAsync();

    public SettingsView UpdateSettings(SettingsUpdate update)
    {
        var previousGameDir = _settings.GameDir;
        var view = _settings.Update(update);
        if (update.AudioDecoder != null)
            Audio?.SetDecoder(_settings.AudioDecoder);
        if (update.GameDir != null && !string.Equals(previousGameDir, _settings.GameDir, StringComparison.OrdinalIgnoreCase))
        {
            Log($"Game directory updated to: {_settings.GameDir}");
            _ = RestartAfterChangeAsync();
        }
        return view;
    }

    public IReadOnlyList<GameInstallCandidate> DetectInstallations() =>
        DeducerSettings.DiscoverInstallations(_settings.GameDir);

    public KnownAssetImportPreview PreviewTsvImport(string tsvPath, string? sourceBuild = null) =>
        KnownAssetImporter.PreviewFile(tsvPath, ResolveBuildNameOrNull(), sourceBuild, _knownIndex);

    public KnownAssetImportPreview ImportTsv(string tsvPath, string? sourceBuild = null, bool confirmReplace = false)
    {
        var liveBuild = ResolveBuildNameOrNull();
        var (imported, preview) = KnownAssetImporter.ImportFile(tsvPath, liveBuild, sourceBuild, _knownIndex);
        if (!preview.CanImport || imported == null)
            return preview;
        if (preview.RequiresConfirmation && !confirmReplace)
            return preview;

        _explicitTsvPath = Path.GetFullPath(tsvPath);
        KnownAssetIndexStore.SaveAtomic(_settings.OutputDir, _settings.GameDir, imported);
        var enriched = EnrichKnownIndex(imported, _scan, _library, _checkpoint);
        lock (_stateGate)
        {
            _knownIndex = enriched;
        }
        if (_scan != null && !string.IsNullOrEmpty(_settings.GameDir))
        {
            var discovery = KeyDiscoveryService.DiscoverAll(_root, _settings, _keyStore, _env, _extraProviders, _httpHandler);
            var refreshed = ContainerScanner.Scan(_settings.GameDir, discovery, enriched, liveBuild);
            refreshed = ApplyExtractionCountsToScan(refreshed, _checkpoint, newlyExtractedPaths: null);
            lock (_stateGate) { _scan = refreshed; }
        }
        Log($"Imported Known Asset Index ({imported.Metadata.ValidRows} rows, {imported.Metadata.UniqueContainers} containers, build={imported.Metadata.SourceBuild}).");
        return preview;
    }

    public KeyImportPreview PreviewKeyImport(string? guidInput, string? keyText, string? filePath)
    {
        ContainerScanResult? scan;
        lock (_stateGate) scan = _scan;

        var expectedMap = new Dictionary<string, IReadOnlyList<string>>(StringComparer.OrdinalIgnoreCase);
        var validated = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        if (scan != null)
        {
            foreach (var m in scan.KeyMappings)
            {
                if (m.ContainerNames.Count > 0)
                    expectedMap[m.Guid] = m.ContainerNames;
                if (m.Status == KeyStatus.KEY_VALIDATED)
                    validated.Add(m.Guid);
            }
        }
        return KeyDiscoveryService.PreviewImport(guidInput, keyText, filePath, expectedMap, validated);
    }

    public KeyImportResult ImportKeys(string? guidInput, string? keyText, string? filePath)
    {
        var res = KeyDiscoveryService.ImportToStore(_keyStore, guidInput, keyText, filePath);
        if (res.ImportedCount > 0)
        {
            Log($"Stored {res.ImportedCount} authorized key mapping(s) in encrypted keystore (key material hidden).");
            _ = RestartAfterChangeAsync();
        }
        return res;
    }

    public bool RemoveStoredKey(string guidHex)
    {
        var removed = _keyStore.Remove(guidHex);
        if (removed)
        {
            Log($"Removed stored key mapping for GUID {KeyGuidHelper.FormatReadable(KeyGuidHelper.Normalize(guidHex))}.");
            _ = RestartAfterChangeAsync();
        }
        return removed;
    }

    public (string JsonPath, string MarkdownPath) ExportDiagnosticReport()
    {
        lock (_stateGate)
        {
            var build = ResolveBuildName();
            var scan = _scan ?? new ContainerScanResult(
                new ContainerScanSummary(0, 0, 0, 0, 0, 0, 0, 0, 0, 0, _knownIndex?.ContainerCounts.Count ?? 0, _knownIndex?.Records.Count ?? 0, build, DateTimeOffset.UtcNow),
                [], [], new Dictionary<CUE4Parse.UE4.Objects.Core.Misc.FGuid, ArchiveKey>(), []);
            return DiagnosticReportWriter.WriteRedacted(_settings.OutputDir, _settings.GameDir, build, scan, _knownIndex, _logs, BuildExtractionSummary(_checkpoint, _skippedUnchanged, 0, _knownIndex), _cachedFileAccounting);
        }
    }

    public long ClearGeneratedOutputs(bool includeMediaCache)
    {
        if (!string.IsNullOrEmpty(_settings.GameDir))
        {
            PathGuard.RequireOutside(_settings.OutputDir, _settings.GameDir, "output_dir");
            PathGuard.RequireOutside(_settings.CacheDir, _settings.GameDir, "cache_dir");
        }
        long freed = 0;
        var libFolder = Path.Combine(Path.GetFullPath(_settings.OutputDir), "Library");
        if (Directory.Exists(libFolder))
        {
            freed += FolderBytes(libFolder);
            Directory.Delete(libFolder, true);
        }
        if (includeMediaCache && Directory.Exists(_settings.CacheDir))
        {
            freed += FolderBytes(_settings.CacheDir);
            Directory.Delete(_settings.CacheDir, true);
        }
        lock (_stateGate)
        {
            _checkpoint = new PipelineCheckpoint();
            _history.Clear();
            _knownIndex = null;
            _lastQueuedCount = 0;
            _cachedFileAccounting = null;
            RefreshStatsLocked(_checkpoint);
        }
        Log($"Cleared generated Library/Cache data ({freed} bytes freed); game files were untouched.");
        return freed;
    }

    public PackageAvailabilityDetail DiagnosePackage(string? objectOrFilePath)
    {
        if (string.IsNullOrWhiteSpace(objectOrFilePath))
            return new PackageAvailabilityDetail(AssetAvailabilityStatus.UNKNOWN, null, "No path specified");

        GameLibrary? lib;
        KnownAssetIndex? idx;
        ContainerScanResult? scan;
        lock (_stateGate)
        {
            lib = _library;
            idx = _knownIndex;
            scan = _scan;
        }

        if (lib != null && TryResolveInLibrary(lib, objectOrFilePath) != null)
            return new PackageAvailabilityDetail(AssetAvailabilityStatus.PAYLOAD_READABLE, null, "Readable in mounted archives");

        var known = idx?.FindByPath(objectOrFilePath);
        if (known != null)
        {
            var cont = scan?.Containers.FirstOrDefault(c => c.ContainerName.Equals(known.ContainerName, StringComparison.OrdinalIgnoreCase));
            if (cont != null)
            {
                if (cont.IndexStatus == ContainerIndexStatus.FILE_MISSING)
                    return new PackageAvailabilityDetail(AssetAvailabilityStatus.FILE_MISSING, cont.ContainerName, $"Referenced container '{cont.ContainerName}' is missing from disk");
                if (cont.KeyStatus is KeyStatus.KEY_MISSING or KeyStatus.KEY_INVALID)
                    return new PackageAvailabilityDetail(AssetAvailabilityStatus.KEY_MISSING, cont.ContainerName, $"Known path in '{cont.ContainerName}'; waiting for authorized key");
                if (cont.IndexStatus is ContainerIndexStatus.LOCKED or ContainerIndexStatus.PARTIAL_METADATA)
                    return new PackageAvailabilityDetail(AssetAvailabilityStatus.INDEX_LOCKED, cont.ContainerName, $"Known path in '{cont.ContainerName}'; container index is locked");
            }
            return new PackageAvailabilityDetail(AssetAvailabilityStatus.KNOWN_PATH_ONLY, known.ContainerName, known.StatusReason);
        }

        return new PackageAvailabilityDetail(AssetAvailabilityStatus.FILE_MISSING, null, "Not found in mounted archives or known asset index");
    }

    public AssetProvenanceSnapshot DiagnoseAssetFull(string? objectOrFilePath)
    {
        if (string.IsNullOrWhiteSpace(objectOrFilePath))
        {
            return new AssetProvenanceSnapshot("", null, null, null, null, KeyStatus.KEY_MISSING, KeyOriginKind.NONE, "None", "UNKNOWN",
                AssetAvailabilityStatus.UNKNOWN, null, "No path specified", null);
        }

        GameLibrary? lib;
        KnownAssetIndex? idx;
        ContainerScanResult? scan;
        ExtractedAssetRecord? extracted;
        UnsupportedExtractionItem? unsupported;
        FailedExtractionItem? failed;
        lock (_stateGate)
        {
            lib = _library;
            idx = _knownIndex;
            scan = _scan;
            _checkpoint.ExtractedItems.TryGetValue(objectOrFilePath, out extracted);
            _checkpoint.UnsupportedItems.TryGetValue(objectOrFilePath, out unsupported);
            _checkpoint.FailedItems.TryGetValue(objectOrFilePath, out failed);
        }

        LinkedSidecarItem? sidecar = null;
        lock (_stateGate) { _checkpoint.SidecarItems.TryGetValue(objectOrFilePath, out sidecar); }

        string? containerName = null;
        string? pkgFolder = null;
        var resolvedPath = lib != null ? TryResolveInLibrary(lib, objectOrFilePath) : null;
        if (resolvedPath != null && lib != null)
        {
            var entry = lib.Files[resolvedPath];
            containerName = Path.GetFileNameWithoutExtension(entry.Latest.Info.Archive);
            pkgFolder = entry.Latest.Info.Package;
            if (extracted == null)
                lock (_stateGate) { _checkpoint.ExtractedItems.TryGetValue(resolvedPath, out extracted); }
            if (unsupported == null)
                lock (_stateGate) { _checkpoint.UnsupportedItems.TryGetValue(resolvedPath, out unsupported); }
            if (failed == null)
                lock (_stateGate) { _checkpoint.FailedItems.TryGetValue(resolvedPath, out failed); }
            if (sidecar == null)
                lock (_stateGate) { _checkpoint.SidecarItems.TryGetValue(resolvedPath, out sidecar); }
        }

        var known = idx?.FindByPath(objectOrFilePath);
        containerName ??= known?.ContainerName;

        var cont = !string.IsNullOrWhiteSpace(containerName)
            ? scan?.Containers.FirstOrDefault(c => c.ContainerName.Equals(containerName, StringComparison.OrdinalIgnoreCase))
            : null;
        var keyMap = cont?.KeyGuid != null && KeyGuidHelper.TryNormalize(cont.KeyGuid, out var normG)
            ? scan?.KeyMappings.FirstOrDefault(m => m.Guid.Equals(normG, StringComparison.OrdinalIgnoreCase))
            : null;

        var keyOrigin = keyMap?.Origin ?? KeyOriginKind.NONE;
        var keyStatus = cont?.KeyStatus ?? (resolvedPath != null ? KeyStatus.NOT_REQUIRED : KeyStatus.KEY_MISSING);
        var valState = keyMap?.ValidationState ?? KeyProvenanceHelper.ToValidationState(keyStatus, keyOrigin);

        var exStatus = extracted != null ? extracted.Status
            : unsupported != null ? AssetAvailabilityStatus.UNSUPPORTED_FORMAT
            : failed != null ? AssetAvailabilityStatus.ERROR
            : resolvedPath != null ? AssetAvailabilityStatus.PAYLOAD_READABLE
            : cont?.KeyStatus is KeyStatus.KEY_MISSING or KeyStatus.KEY_INVALID ? AssetAvailabilityStatus.KEY_MISSING
            : cont?.IndexStatus is ContainerIndexStatus.LOCKED or ContainerIndexStatus.PARTIAL_METADATA ? AssetAvailabilityStatus.INDEX_LOCKED
            : known?.Status ?? AssetAvailabilityStatus.FILE_MISSING;

        var reason = extracted?.VerificationReason
            ?? (sidecar != null ? $"Parent-linked streaming sidecar ({sidecar.ParentPackagePath})" : null)
            ?? unsupported?.Reason
            ?? failed?.Error
            ?? (resolvedPath != null ? "Payload readable in mounted archive" : cont?.Error ?? known?.StatusReason ?? "Not found");

        return new AssetProvenanceSnapshot(
            SourcePath: resolvedPath ?? objectOrFilePath,
            ContainerName: cont?.ContainerName ?? containerName,
            ContainerType: cont?.FileType.ToString(),
            PackageFolder: cont?.PackageFolder ?? pkgFolder,
            KeyGuid: cont?.KeyGuid,
            KeyStatus: keyStatus,
            KeyOrigin: keyOrigin,
            KeySource: keyMap?.SourceName ?? cont?.KeySource ?? "None",
            ValidationState: valState,
            ExtractionStatus: exStatus,
            ExtractedOutputPath: extracted?.OutputPath,
            VerificationReason: reason,
            KnownIndexStatus: known?.Status);
    }

    private async Task RestartAfterChangeAsync()
    {
        Cancel();
        Task? prev;
        lock (_stateGate) prev = _activeTask;
        if (prev != null)
        {
            try { await prev; } catch (Exception) { }
        }
        await Start(_activeScope);
    }

    private async Task RunPipelineAsync(bool forceReExtract, bool retryFailedOnly, CancellationToken ct)
    {
        try
        {
            ct.ThrowIfCancellationRequested();
            // 1. PREFLIGHT
            SetStage(PipelineState.PREFLIGHT, "กำลังเตรียมความพร้อม", "Checking environment", "กำลังตรวจสอบการตั้งค่าและพื้นที่จัดเก็บ", "Checking configuration and storage...");
            _freeDiskBytes = GetFreeDiskBytes(_settings.OutputDir);
            if (!string.IsNullOrEmpty(_settings.GameDir))
            {
                PathGuard.RequireOutside(_settings.OutputDir, _settings.GameDir, "output_dir");
                PathGuard.RequireOutside(_settings.CacheDir, _settings.GameDir, "cache_dir");
            }

            // 2. DETECT_GAME_INSTALLATION
            SetStage(PipelineState.DETECTING_GAME, "กำลังตรวจหาเกม", "Detecting game installation", "กำลังค้นหาโฟลเดอร์เกม Silver Palace", "Searching standard install locations...");
            var candidates = DeducerSettings.DiscoverInstallations(_settings.GameDir);
            if (string.IsNullOrEmpty(_settings.GameDir) && candidates.Count > 0)
            {
                _settings.Update(new SettingsUpdate(GameDir: candidates[0].Path));
                Log($"Auto-detected game folder ({candidates[0].Source}): {_settings.GameDir}");
            }

            if (string.IsNullOrEmpty(_settings.GameDir) || DeducerSettings.NormalizeGameDir(_settings.GameDir) == null)
            {
                lock (_stateGate) { _waitingReason = "game_dir_missing"; }
                _blockers.Add("Game installation folder was not found automatically. Select it once to continue.");
                SetStage(PipelineState.WAITING_FOR_INPUT,
                    "ไม่พบโฟลเดอร์เกม — เลือกตำแหน่งติดตั้งเกมหนึ่งครั้ง",
                    "Game folder not found — select installation once",
                    "กดปุ่มเลือกโฟลเดอร์เกมด้านล่าง แล้ว DEDUCER จะจำตำแหน่งและเริ่มตรวจสอบอัตโนมัติ",
                    "Choose the Silver Palace installation folder once and DEDUCER will remember it.");
                Log("Waiting for user to select game folder.");
                return;
            }

            await WaitIfPausedAsync(ct);

            var rawVersionGuess = DetectGameVersionQuick(_settings.GameDir);
            var preCheckpoint = !string.IsNullOrWhiteSpace(rawVersionGuess)
                ? LoadCheckpoint(rawVersionGuess, _settings.GameDir, _activeScope)
                : null;
            if (preCheckpoint != null)
            {
                lock (_stateGate) { RefreshStatsLocked(preCheckpoint); }
            }
            var cachedProviders = !string.IsNullOrWhiteSpace(rawVersionGuess) && !forceReExtract
                ? LoadCachedProviderReports(rawVersionGuess)
                : null;
            var preIndex = !string.IsNullOrWhiteSpace(rawVersionGuess)
                ? LoadOrAutoImportKnownIndex(rawVersionGuess)
                : _knownIndex;
            if (preIndex != null)
            {
                lock (_stateGate) { _knownIndex = preIndex; }
            }

            // 3. DISCOVER_AUTHORIZED_KEY_SOURCES & SCAN_CONTAINER_FILES & VALIDATE_KEYS
            SetStage(PipelineState.DISCOVERING_KEYS, "กำลังตรวจสอบคีย์ที่ใช้ได้", "Checking authorized keys", "กำลังค้นหาคีย์จากแหล่งที่อนุญาตในเครื่อง", "Discovering keys from configured, DPAPI, and authorized providers...");
            var discovery = await KeyDiscoveryService.DiscoverAllAsync(
                _root,
                _settings,
                _keyStore,
                _env,
                _extraProviders,
                _httpHandler,
                ct,
                provider =>
                {
                    if (provider.Kind != KeyProviderKind.AuthorizedHttpApi || cachedProviders == null)
                        return null;
                    if (cachedProviders.TryGetValue(provider.ProviderId, out var prev) &&
                        prev.Status == KeyProviderRunStatus.AVAILABLE &&
                        string.Equals(prev.SourceFingerprint, provider.ComputeFingerprint(), StringComparison.OrdinalIgnoreCase))
                    {
                        return prev with { Message = "Unchanged provider fingerprint — reused DPAPI-persisted keys.", CheckedAt = DateTimeOffset.UtcNow };
                    }
                    return null;
                });
            lock (_stateGate) { _knownSecrets = discovery.Candidates.Select(c => c.Key).ToArray(); }

            SetStage(PipelineState.SCANNING_CONTAINERS, "กำลังสแกนไฟล์เกม", "Scanning game containers", "กำลังอ่าน metadata และ Key GUID จากไฟล์แพ็กเกจ", "Scanning .pak and .utoc/.ucas containers...");
            var preliminaryScan = ContainerScanner.Scan(_settings.GameDir, discovery, preIndex, rawVersionGuess, ct);

            SetStage(PipelineState.VALIDATING_KEYS, "กำลังตรวจสอบคีย์ที่ใช้ได้", "Validating keys", "กำลังจับคู่และทดสอบคีย์กับแต่ละแพ็กเกจ", "Validating candidate keys per Container Key GUID...");
            await WaitIfPausedAsync(ct);

            // 4. DECRYPTING_INDEX / Open mounted archives with all validated keys
            SetStage(PipelineState.DECRYPTING_INDEX, "กำลังเตรียมรายการ Asset", "Opening readable archives", "กำลังเปิดแพ็กเกจที่มีคีย์ถูกต้อง", "Mounting archives with validated keys...");
            var nextLib = GameLibrary.Open(_settings.GameDir, preliminaryScan.ValidatedKeys);
            var build = !string.IsNullOrWhiteSpace(nextLib.Version) ? nextLib.Version : (rawVersionGuess ?? "unknown");
            var nextTables = new TableService(nextLib);
            var nextPatches = new PatchService(nextLib);
            var nextProtocol = new ProtocolService(nextLib);
            var nextVideos = new VideoService(nextLib);
            var nextExporter = new Exporter(_settings, nextLib, nextTables, nextVideos, nextProtocol);
            var nextPoses = new PoseStore(_settings);
            var nextDecoder = new WemDecoder(_settings.AudioDecoder, _settings.CacheDir);
            var nextAudio = new AudioService(nextLib, nextTables, nextDecoder);

            // 5. LOADING_INDEX (reuse pre-loaded TSV if build matches, avoiding double 415-archive scan)
            SetStage(PipelineState.LOADING_INDEX, "กำลังโหลดดัชนีชื่อไฟล์ที่ล็อก", "Loading known asset index", "กำลังค้นหาและตรวจสอบไฟล์ locked_known_names.tsv", "Loading Known Asset Index...");
            var index = preIndex != null && string.Equals(build, rawVersionGuess, StringComparison.OrdinalIgnoreCase)
                ? preIndex
                : LoadOrAutoImportKnownIndex(build);
            var finalScan = ApplyKnownIndexCountsToScan(preliminaryScan, index, build);

            // Load persisted checkpoint & history for this build
            var checkpoint = preCheckpoint != null && string.Equals(preCheckpoint.Build, build, StringComparison.OrdinalIgnoreCase)
                ? preCheckpoint
                : LoadCheckpoint(build, _settings.GameDir, _activeScope);
            checkpoint.GameDir = _settings.GameDir;
            checkpoint.Scope = _activeScope;

            var keyFpChanged = !string.Equals(checkpoint.KeySourcesFingerprint, discovery.CombinedFingerprint, StringComparison.OrdinalIgnoreCase);
            var invFpChanged = !string.Equals(checkpoint.ContainerInventoryFingerprint, finalScan.Summary.InventoryFingerprint, StringComparison.OrdinalIgnoreCase);
            var reason = string.IsNullOrEmpty(checkpoint.KeySourcesFingerprint)
                ? "Initial discovery for build"
                : keyFpChanged && invFpChanged ? "Key source and container inventory changed"
                : keyFpChanged ? "Key source configuration or store changed"
                : invFpChanged ? "Container inventory changed"
                : "Inputs unchanged since last run";
            lock (_stateGate)
            {
                _keyDiscoveryRefreshed = keyFpChanged || invFpChanged || string.IsNullOrEmpty(checkpoint.KeySourcesFingerprint);
                _keyDiscoveryReason = reason;
            }
            checkpoint.KeySourcesFingerprint = discovery.CombinedFingerprint;
            checkpoint.ContainerInventoryFingerprint = finalScan.Summary.InventoryFingerprint;
            checkpoint.LastKeyDiscoveryAt = DateTimeOffset.UtcNow;

            // Persist any newly validated keys coming from transient/external providers if not already stored in DPAPI store
            foreach (var m in finalScan.KeyMappings.Where(m => m.Status == KeyStatus.KEY_VALIDATED))
            {
                var cand = discovery.Candidates.FirstOrDefault(c => c.GuidHex.Equals(m.Guid, StringComparison.OrdinalIgnoreCase) && c.PersistToStoreIfValidated);
                if (cand != null && !cand.FromSecureStore)
                {
                    _keyStore.AddOrUpdate(cand.GuidHex, cand.Key, cand.SourceName, cand.Origin);
                }
            }

            var history = LoadHistory(build);
            if (index != null)
                index = EnrichKnownIndex(index, finalScan, nextLib, checkpoint);

            GameLibrary? previousLib;
            lock (_stateGate)
            {
                previousLib = _library;
                _library = nextLib;
                _tables = nextTables;
                _patches = nextPatches;
                _protocol = nextProtocol;
                _videos = nextVideos;
                _exporter = nextExporter;
                _poses = nextPoses;
                _audio = nextAudio;
                _scan = finalScan;
                _knownIndex = index;
                _checkpoint = checkpoint;
                _history = history;
                RefreshStatsLocked(checkpoint);
                _cachedFileAccounting = BuildFileAccounting(nextLib, finalScan, index, checkpoint, _lastQueuedCount);
            }
            _adapters?.OnLibraryReady(_settings, nextLib);
            previousLib?.Dispose();

            if (index?.Metadata.VersionMismatch == true && index.Metadata.MismatchWarning != null)
                _blockers.Add(index.Metadata.MismatchWarning);
            if (finalScan.Summary.WaitingForKeyContainers > 0)
                _blockers.Add($"{finalScan.Summary.WaitingForKeyContainers} container(s) require an authorized key that is not currently available ({finalScan.KeyCoverage?.MissingKeyGuidCount ?? 0} missing GUIDs).");

            Log($"Scanned {finalScan.Summary.TotalContainers} logical containers ({finalScan.Summary.PhysicalArchiveFiles} physical files, build={build}): {finalScan.Summary.ReadableContainers} readable, {finalScan.Summary.WaitingForKeyContainers} waiting for key. Key coverage: {finalScan.KeyCoverage?.ValidatedGuidCount ?? 0}/{finalScan.KeyCoverage?.ExpectedGuidCount ?? 0} ({finalScan.KeyCoverage?.CoveragePercent ?? 0:F2}%). Discovery: {reason}.");

            await WaitIfPausedAsync(ct);

            // 6. PLANNING & EXTRACTING & VERIFYING
            SetStage(PipelineState.PLANNING, "กำลังวางแผนแตกไฟล์", "Planning extraction", "กำลังตรวจสอบไฟล์ใหม่หรือไฟล์ที่เปลี่ยนแปลง", "Comparing fingerprints against previous checkpoint...");
            _freeDiskBytes = GetFreeDiskBytes(_settings.OutputDir);
            if (_freeDiskBytes > 0 && _freeDiskBytes < _minFreeDiskBytes)
            {
                var msg = $"Low disk space: {_freeDiskBytes >> 20} MB free, minimum {_minFreeDiskBytes >> 20} MB required.";
                _blockers.Add(msg);
                Log(msg);
                SetStage(PipelineState.PARTIAL_COMPLETED,
                    "พื้นที่จัดเก็บไม่เพียงพอ — เลือกโฟลเดอร์ปลายทางอื่นหรือเพิ่มพื้นที่ว่าง",
                    "Insufficient disk space — free up space or choose another folder",
                    msg, msg);
                return;
            }

            var extractedRoot = ExtractionService.ExtractedRoot(_settings.OutputDir, _settings.GameDir, build);
            var plannedEntries = _extractor.PlanEntries(nextLib, _activeScope);
            var workQueue = new List<GameFileEntry>();
            var skippedUnchanged = 0;
            var useFastStatVerify = plannedEntries.Count > 2000;
            var planResults = new (bool Skip, GameFileEntry Entry, ExtractedAssetRecord? Updated)[plannedEntries.Count];
            var planParallelism = _settings.MaxConcurrency > 0 ? _settings.MaxConcurrency : Math.Clamp(Environment.ProcessorCount / 2, 2, 8);
            var planChecked = 0;
            var extractorUpgraded = checkpoint.ExtractorVersion < ExtractionService.CurrentExtractorVersion;
            lock (_stateGate)
            {
                _total = plannedEntries.Count;
                _done = 0;
                _currentItem = "Checking verified output cache...";
            }

            // Same game files, keys, extractor and scope as a run that had nothing left to do: every output is still there, so
            // skip the per-file check (hundreds of thousands of stats, minutes on a busy disk). Verify or force re-extract redo it.
            var planKey = $"{finalScan.Summary.InventoryFingerprint}|{discovery.CombinedFingerprint}|{ExtractionService.CurrentExtractorVersion}|{_activeScope}|{plannedEntries.Count}"
                // The outputs' own folder, by path and creation time: clearing or moving it must bring planning back.
                + $"|{extractedRoot}|{(Directory.Exists(extractedRoot) ? Directory.GetCreationTimeUtc(extractedRoot).Ticks : 0)}";
            var planUnchanged = !forceReExtract && !retryFailedOnly && !extractorUpgraded
                && string.Equals(checkpoint.CleanPlanFingerprint, planKey, StringComparison.Ordinal);
            if (planUnchanged) Log("Planning skipped: game files, keys and scope unchanged since a complete run");
            if (!planUnchanged) Parallel.For(0, plannedEntries.Count, new ParallelOptions { MaxDegreeOfParallelism = planParallelism, CancellationToken = ct }, i =>
            {
                var entry = plannedEntries[i];
                var fp = ExtractionService.FingerprintOf(entry);
                if (Interlocked.Increment(ref planChecked) % 500 == 0)
                {
                    Volatile.Write(ref _done, planChecked);
                    Volatile.Write(ref _currentItem, entry.Path);
                }
                if (retryFailedOnly && !checkpoint.FailedItems.ContainsKey(entry.Path))
                    return;

                if (!forceReExtract && checkpoint.ExtractedItems.TryGetValue(entry.Path, out var prev) && prev.SourceFingerprint == fp)
                {
                    var needsAudioUpgrade = entry.Ext == "wem" && nextDecoder.Available && prev.Format == "raw";
                    var resolvedFullPath = !string.IsNullOrEmpty(prev.OutputPath)
                        ? PathGuard.Resolve(extractedRoot, prev.OutputPath)
                        : prev.FullOutputPath;
                    if (!needsAudioUpgrade && !string.IsNullOrEmpty(resolvedFullPath) && PathGuard.IsInside(resolvedFullPath, extractedRoot))
                    {
                        var fi = new FileInfo(resolvedFullPath);
                        if (fi.Exists)
                        {
                            if (useFastStatVerify &&
                                prev.Status == AssetAvailabilityStatus.EXTRACTED_VERIFIED &&
                                (prev.SizeBytes > 0 || prev.Format is "text" or "proto") &&
                                !string.IsNullOrEmpty(prev.Sha256) &&
                                fi.Length == prev.SizeBytes &&
                                fi.LastWriteTimeUtc <= prev.ExtractedAt.UtcDateTime.AddSeconds(10))
                            {
                                var containerStem = string.IsNullOrEmpty(prev.SourceContainerPath) ? ExtractionService.SourceContainerStemOf(entry) : prev.SourceContainerPath;
                                var updated = string.Equals(containerStem, prev.SourceContainerPath, StringComparison.Ordinal) &&
                                              string.Equals(resolvedFullPath, prev.FullOutputPath, StringComparison.OrdinalIgnoreCase)
                                    ? null
                                    : prev with { SourceContainerPath = containerStem, FullOutputPath = resolvedFullPath };
                                planResults[i] = (true, entry, updated);
                                return;
                            }

                            var recheck = OutputVerifier.VerifyExisting(extractedRoot, resolvedFullPath, prev.Format, prev.SizeBytes);
                            if (recheck.Success)
                            {
                                var containerStem = string.IsNullOrEmpty(prev.SourceContainerPath) ? ExtractionService.SourceContainerStemOf(entry) : prev.SourceContainerPath;
                                var updated = prev.Status == recheck.Status &&
                                              string.Equals(prev.VerificationReason, recheck.Reason, StringComparison.Ordinal) &&
                                              string.Equals(containerStem, prev.SourceContainerPath, StringComparison.Ordinal) &&
                                              string.Equals(resolvedFullPath, prev.FullOutputPath, StringComparison.OrdinalIgnoreCase)
                                    ? null
                                    : prev with
                                    {
                                        Status = recheck.Status,
                                        VerificationReason = recheck.Reason,
                                        SourceContainerPath = containerStem,
                                        FullOutputPath = resolvedFullPath,
                                    };
                                planResults[i] = (true, entry, updated);
                                return;
                            }
                        }
                    }
                }

                if (!forceReExtract && !retryFailedOnly &&
                    checkpoint.SidecarItems.TryGetValue(entry.Path, out var prevSidecar) &&
                    prevSidecar.SourceFingerprint == fp &&
                    nextLib.Files.ContainsKey(prevSidecar.ParentPackagePath))
                {
                    planResults[i] = (true, entry, null);
                    return;
                }

                if (!forceReExtract && !retryFailedOnly && !extractorUpgraded &&
                    checkpoint.UnsupportedItems.TryGetValue(entry.Path, out var prevUnsup) &&
                    prevUnsup.SourceFingerprint == fp)
                {
                    var canNowHandle = entry.Ext == "wem" && nextDecoder.Available;
                    if (!canNowHandle)
                    {
                        planResults[i] = (true, entry, null);
                        return;
                    }
                }

                planResults[i] = (false, entry, null);
            });

            if (planUnchanged) skippedUnchanged = plannedEntries.Count;
            foreach (var r in planResults)
            {
                if (r.Entry == null) continue;
                if (r.Skip)
                {
                    if (r.Updated != null)
                        checkpoint.ExtractedItems[r.Entry.Path] = r.Updated;
                    skippedUnchanged++;
                }
                else
                {
                    workQueue.Add(r.Entry);
                }
            }

            var mediaBridge = _activeScope == ExtractScope.Full ? _adapters?.CreateMediaBridge(nextLib, _settings) : null;
            var newlyExtractedPaths = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

            lock (_stateGate)
            {
                _skippedUnchanged = skippedUnchanged;
                _lastQueuedCount = workQueue.Count;
                _total = workQueue.Count;
                _done = 0;
                _extractStartedAt = DateTimeOffset.UtcNow;
                _cachedFileAccounting = BuildFileAccounting(nextLib, finalScan, index, checkpoint, _lastQueuedCount);
            }

            if (skippedUnchanged > 0)
                Log($"Skipped {skippedUnchanged:N0} unchanged verified asset(s) from checkpoint.");

            if (workQueue.Count > 0)
            {
                SetStage(PipelineState.EXTRACTING,
                    "กำลังเปิดข้อมูลและแตกไฟล์ที่รองรับ",
                    "Extracting and verifying supported assets",
                    $"กำลังประมวลผล {workQueue.Count:N0} ไฟล์ (บันทึกความคืบหน้าต่อเนื่อง)",
                    $"Processing {workQueue.Count:N0} files with incremental checkpointing...");

                var concurrency = _settings.MaxConcurrency > 0
                    ? _settings.MaxConcurrency
                    : Math.Clamp(Environment.ProcessorCount / 2, 2, 8);
                var parallelOpts = new ParallelOptions { MaxDegreeOfParallelism = concurrency, CancellationToken = ct };
                var checkpointCounter = 0;
                var lastCheckpointAt = DateTimeOffset.UtcNow;
                var checkpointLock = new object();
                var secrets = _knownSecrets.ToArray();

                await Parallel.ForEachAsync(workQueue, parallelOpts, async (entry, token) =>
                {
                    await WaitIfPausedAsync(token);
                    if (_freeDiskBytes > 0 && GetFreeDiskBytes(_settings.OutputDir) < _minFreeDiskBytes)
                        throw new InsufficientDiskSpaceException("Disk space dropped below safety threshold during extraction.");

                    var prevAttempts = checkpoint.FailedItems.TryGetValue(entry.Path, out var f) ? f.Attempts : 0;
                    if (retryFailedOnly && f != null && !ExtractionService.CanRetry(f))
                        return;

                    var outcome = _extractor.ExtractAndVerifyOne(
                        entry, extractedRoot, _settings.GameDir, nextLib, nextTables, nextProtocol, nextVideos, nextDecoder, mediaBridge, secrets, prevAttempts);

                    if (outcome.IsDiskFull)
                        throw new InsufficientDiskSpaceException(outcome.Failure?.Error ?? "Insufficient disk space during extraction.");

                    lock (checkpointLock)
                    {
                        if (outcome.Success && outcome.Record != null)
                        {
                            var rec = outcome.Record;
                            checkpoint.ExtractedItems.TryGetValue(entry.Path, out var prevRec);
                            var hadFail = checkpoint.FailedItems.Remove(entry.Path);
                            var hadUnsupported = checkpoint.UnsupportedItems.Remove(entry.Path);
                            var hadSidecar = checkpoint.SidecarItems.Remove(entry.Path);
                            checkpoint.ExtractedItems[entry.Path] = rec;
                            newlyExtractedPaths.Add(entry.Path);
                            Interlocked.Add(ref _bytesProcessed, rec.SizeBytes);
                            ApplyExtractedStatUpdate(prevRec, rec, hadFail, hadUnsupported, hadSidecar);
                        }
                        else if (outcome.Sidecar != null)
                        {
                            var hadFail = checkpoint.FailedItems.Remove(entry.Path);
                            var hadUnsupported = checkpoint.UnsupportedItems.Remove(entry.Path);
                            var isNewSidecar = !checkpoint.SidecarItems.ContainsKey(entry.Path);
                            checkpoint.SidecarItems[entry.Path] = outcome.Sidecar;
                            lock (_stateGate)
                            {
                                if (hadFail && _cachedFailedCount > 0) _cachedFailedCount--;
                                if (hadUnsupported && _cachedUnsupportedCount > 0) _cachedUnsupportedCount--;
                                if (isNewSidecar) _cachedSidecarCount++;
                            }
                        }
                        else if (outcome.Unsupported != null)
                        {
                            var hadFail = checkpoint.FailedItems.Remove(entry.Path);
                            var hadSidecar = checkpoint.SidecarItems.Remove(entry.Path);
                            var isNewUnsup = !checkpoint.UnsupportedItems.ContainsKey(entry.Path);
                            checkpoint.UnsupportedItems[entry.Path] = outcome.Unsupported;
                            lock (_stateGate)
                            {
                                if (hadFail && _cachedFailedCount > 0) _cachedFailedCount--;
                                if (hadSidecar && _cachedSidecarCount > 0) _cachedSidecarCount--;
                                if (isNewUnsup) _cachedUnsupportedCount++;
                            }
                        }
                        else if (outcome.Failure != null)
                        {
                            var isNewFail = !checkpoint.FailedItems.ContainsKey(entry.Path);
                            checkpoint.FailedItems[entry.Path] = outcome.Failure;
                            if (isNewFail)
                            {
                                lock (_stateGate) { _cachedFailedCount++; }
                            }
                        }
                        Interlocked.Increment(ref _done);
                        _currentItem = entry.Path;
                        checkpointCounter++;
                        var now = DateTimeOffset.UtcNow;
                        if (checkpointCounter >= 15000 && now - lastCheckpointAt >= TimeSpan.FromSeconds(45))
                        {
                            checkpointCounter = 0;
                            lastCheckpointAt = now;
                            checkpoint.LastCompletedStage = PipelineState.EXTRACTING;
                            checkpoint.UpdatedAt = now;
                            try
                            {
                                SaveCheckpoint(build, checkpoint);
                            }
                            catch (Exception cpEx) when (cpEx is IOException or UnauthorizedAccessException)
                            {
                                Log($"Deferred periodic checkpoint write: {cpEx.Message}");
                            }
                        }
                    }
                });
            }

            if (nextProtocol.AllCommands.Count > 0)
            {
                var cmdRec = _extractor.ExtractProtocolCommandsIndex(extractedRoot, _settings.GameDir, nextProtocol);
                if (cmdRec != null) checkpoint.ExtractedItems[cmdRec.SourcePath] = cmdRec;
            }

            SetStage(PipelineState.VERIFYING, "กำลังตรวจสอบไฟล์ผลลัพธ์", "Verifying outputs", "กำลังสรุปผลและบันทึกดัชนี", "Finalizing verified manifests and diagnostic report...");
            foreach (var c in finalScan.Containers)
            {
                checkpoint.ContainerFingerprints[c.ContainerName] = c.Fingerprint;
                if (!string.IsNullOrWhiteSpace(c.KeyGuid))
                    checkpoint.ContainerKeyGuids[c.ContainerName] = c.KeyGuid;
            }
            // Failed items are kept as they are: they failed for the same inputs (a container waiting for its key stays waiting), and
            // "retry failed" runs them again. Only a cancelled run records nothing.
            checkpoint.CleanPlanFingerprint = !ct.IsCancellationRequested ? planKey : "";
            if (_activeScope == ExtractScope.Full && !retryFailedOnly)
            {
                checkpoint.ExtractorVersion = ExtractionService.CurrentExtractorVersion;
                foreach (var k in checkpoint.UnsupportedItems.Keys.Where(k => !nextLib.Files.ContainsKey(k)).ToArray())
                    checkpoint.UnsupportedItems.Remove(k);
                foreach (var k in checkpoint.SidecarItems.Keys.Where(k => !nextLib.Files.ContainsKey(k)).ToArray())
                    checkpoint.SidecarItems.Remove(k);
                foreach (var k in checkpoint.FailedItems.Keys.Where(k => !nextLib.Files.ContainsKey(k)).ToArray())
                    checkpoint.FailedItems.Remove(k);
            }
            checkpoint.LastCompletedStage = PipelineState.VERIFYING;
            checkpoint.UpdatedAt = DateTimeOffset.UtcNow;
            SaveCheckpoint(build, checkpoint);
            lock (_stateGate) { RefreshStatsLocked(checkpoint); }

            finalScan = ApplyExtractionCountsToScan(finalScan, checkpoint, newlyExtractedPaths);
            if (index != null)
            {
                var finalIndex = EnrichKnownIndex(index, finalScan, nextLib, checkpoint);
                lock (_stateGate) { _knownIndex = finalIndex; }
            }
            var fileAccounting = BuildFileAccounting(nextLib, finalScan, _knownIndex, checkpoint, workQueue.Count);
            lock (_stateGate)
            {
                _scan = finalScan;
                _cachedFileAccounting = fileAccounting;
            }

            // Save non-secret key coverage ledger + diagnostic report
            SaveKeyCoverageLedger(build, finalScan, discovery, reason);
            var extractionSummary = BuildExtractionSummary(checkpoint, skippedUnchanged, newlyExtractedPaths.Count, _knownIndex);
            DiagnosticReportWriter.WriteRedacted(_settings.OutputDir, _settings.GameDir, build, finalScan, _knownIndex, _logs, extractionSummary, fileAccounting);

            var hasLockedOrFailed = finalScan.Summary.WaitingForKeyContainers > 0 || finalScan.Summary.ErrorContainers > 0 || finalScan.Summary.MissingFileContainers > 0 || checkpoint.FailedItems.Count > 0;
            var finalState = hasLockedOrFailed ? PipelineState.PARTIAL_COMPLETED : PipelineState.COMPLETED;
            if (finalState == PipelineState.PARTIAL_COMPLETED)
            {
                SetStage(finalState,
                    "เสร็จแล้ว (มีบางรายการที่ยังเปิดไม่ได้ เพราะไม่มีคีย์ที่ใช้ได้)",
                    "Finished with locked items awaiting authorized keys",
                    $"เปิดได้ {finalScan.Summary.ReadableContainers} ชุด · รอคีย์ {finalScan.Summary.WaitingForKeyContainers} ชุด · แตกไฟล์แล้ว {checkpoint.ExtractedItems.Count:N0} ไฟล์ (ข้ามเดิม {skippedUnchanged:N0})",
                    $"Readable: {finalScan.Summary.ReadableContainers} · Waiting for key: {finalScan.Summary.WaitingForKeyContainers} · Extracted: {checkpoint.ExtractedItems.Count:N0} files (skipped unchanged: {skippedUnchanged:N0})");
            }
            else
            {
                SetStage(finalState,
                    "เสร็จแล้ว",
                    "Completed",
                    $"สแกนครบ {finalScan.Summary.TotalContainers} ชุด · แตกไฟล์และตรวจสอบผ่าน {checkpoint.ExtractedItems.Values.Count(x => x.Status == AssetAvailabilityStatus.EXTRACTED_VERIFIED):N0} ไฟล์ (ข้ามเดิม {skippedUnchanged:N0})",
                    $"Scanned {finalScan.Summary.TotalContainers} containers · Extracted & verified {checkpoint.ExtractedItems.Values.Count(x => x.Status == AssetAvailabilityStatus.EXTRACTED_VERIFIED):N0} files (skipped unchanged: {skippedUnchanged:N0})");
            }

            var runEntry = new PipelineRunHistoryEntry(
                RunId: _runId,
                Build: build,
                Scope: _activeScope,
                StartedAt: _startedAt,
                FinishedAt: DateTimeOffset.UtcNow,
                FinalState: finalState,
                ContainersScanned: finalScan.Summary.TotalContainers,
                ContainersReadable: finalScan.Summary.ReadableContainers,
                ContainersWaitingForKey: finalScan.Summary.WaitingForKeyContainers,
                AssetsDiscovered: nextLib.Counts.Files + (_knownIndex?.Records.Count ?? 0),
                AssetsExtracted: checkpoint.ExtractedItems.Count,
                AssetsVerified: checkpoint.ExtractedItems.Values.Count(e => e.Status == AssetAvailabilityStatus.EXTRACTED_VERIFIED),
                AssetsFailed: checkpoint.FailedItems.Count,
                OutputBytes: checkpoint.ExtractedItems.Values.Sum(e => e.SizeBytes),
                SummaryMessage: _detailEn,
                AssetsSkippedUnchanged: skippedUnchanged,
                ExpectedKeyGuids: finalScan.KeyCoverage?.ExpectedGuidCount ?? 0,
                ValidatedKeyGuids: finalScan.KeyCoverage?.ValidatedGuidCount ?? 0,
                KeyCompletionGate: finalScan.KeyCoverage?.CompletionGate ?? "NOT_COMPLETE",
                AssetsUnsupported: checkpoint.UnsupportedItems.Count,
                AssetsSidecarLinked: checkpoint.SidecarItems.Count);
            history.Add(runEntry);
            SaveHistory(build, history);
            Log($"Pipeline finished ({finalState}): {runEntry.SummaryMessage}");
        }
        catch (OperationCanceledException)
        {
            SaveCheckpointSafely();
            SetStage(PipelineState.CANCELLED, "ยกเลิกแล้ว", "Cancelled", "สามารถเริ่มใหม่ได้ทุกเมื่อโดยงานที่เสร็จแล้วจะไม่ทำซ้ำ", "Cancelled safely. Completed items remain cached.");
            Log("Pipeline cancelled safely.");
        }
        catch (InsufficientDiskSpaceException diskEx)
        {
            SaveCheckpointSafely();
            _blockers.Add(diskEx.Message);
            SetStage(PipelineState.PARTIAL_COMPLETED,
                "พื้นที่จัดเก็บไม่เพียงพอ — เลือกโฟลเดอร์ปลายทางอื่นหรือเพิ่มพื้นที่ว่าง",
                "Insufficient disk space — choose another output folder or free space",
                diskEx.Message, diskEx.Message);
            Log($"Stopped extraction due to low disk space: {diskEx.Message}");
        }
        catch (Exception ex)
        {
            SaveCheckpointSafely();
            var safeErr = SecretRedactor.Redact($"{ex.GetType().Name}: {ex.Message}", _knownSecrets);
            _blockers.Add(safeErr);
            SetStage(PipelineState.FAILED,
                "เกิดข้อผิดพลาดระหว่างประมวลผล",
                "Processing failed",
                safeErr, safeErr);
            Log($"Pipeline failed: {safeErr}");
        }
    }

    private KnownAssetIndex? LoadOrAutoImportKnownIndex(string liveBuild)
    {
        if (!string.IsNullOrEmpty(_explicitTsvPath) && File.Exists(_explicitTsvPath))
        {
            var existingExplicit = KnownAssetIndexStore.TryLoad(_settings.OutputDir, _settings.GameDir, liveBuild, liveBuild);
            var explicitSha = KnownAssetImporter.TryComputeSha256(_explicitTsvPath);
            if (existingExplicit != null &&
                string.Equals(existingExplicit.Metadata.SourceBuild, liveBuild, StringComparison.OrdinalIgnoreCase) &&
                explicitSha != null &&
                string.Equals(existingExplicit.Metadata.FileSha256, explicitSha, StringComparison.OrdinalIgnoreCase))
            {
                return existingExplicit;
            }
            var (imported, preview) = KnownAssetImporter.ImportFile(_explicitTsvPath, liveBuild);
            if (preview.CanImport && imported != null)
            {
                KnownAssetIndexStore.SaveAtomic(_settings.OutputDir, _settings.GameDir, imported);
                return imported;
            }
        }

        var existing = KnownAssetIndexStore.TryLoad(_settings.OutputDir, _settings.GameDir, liveBuild, liveBuild);
        var discoveredTsv = KnownAssetIndexStore.LocateSourceTsv(_root, _settings.OutputDir);

        if (existing != null)
        {
            if (discoveredTsv == null)
                return existing;
            var sourceSha = KnownAssetImporter.TryComputeSha256(discoveredTsv);
            if (sourceSha == null ||
                (string.Equals(existing.Metadata.FileSha256, sourceSha, StringComparison.OrdinalIgnoreCase) &&
                 string.Equals(existing.Metadata.SourceBuild, liveBuild, StringComparison.OrdinalIgnoreCase)))
            {
                return existing;
            }
        }

        if (discoveredTsv == null) return null;

        var (autoImported, autoPreview) = KnownAssetImporter.ImportFile(discoveredTsv, liveBuild);
        if (autoPreview.CanImport && autoImported != null)
        {
            KnownAssetIndexStore.SaveAtomic(_settings.OutputDir, _settings.GameDir, autoImported);
            Log($"Auto-imported Known Asset Index from {Path.GetFileName(discoveredTsv)} ({autoImported.Metadata.ValidRows:N0} rows, incremental={existing != null}).");
            return autoImported;
        }
        if (!string.IsNullOrEmpty(autoPreview.FatalError))
            Log($"Auto-locate TSV skipped ({Path.GetFileName(discoveredTsv)}): {autoPreview.FatalError}");
        return existing;
    }

    private static ContainerScanResult ApplyExtractionCountsToScan(
        ContainerScanResult scan,
        PipelineCheckpoint checkpoint,
        HashSet<string>? newlyExtractedPaths)
    {
        var extractedByContainer = checkpoint.ExtractedItems.Values
            .GroupBy(e => string.IsNullOrEmpty(e.SourceContainerPath) ? "" : e.SourceContainerPath, StringComparer.OrdinalIgnoreCase)
            .ToDictionary(g => g.Key, g => g.ToArray(), StringComparer.OrdinalIgnoreCase);

        var failedByContainer = checkpoint.FailedItems.Values
            .GroupBy(f => string.IsNullOrEmpty(f.SourceContainerPath) ? "" : f.SourceContainerPath, StringComparer.OrdinalIgnoreCase)
            .ToDictionary(g => g.Key, g => g.ToArray(), StringComparer.OrdinalIgnoreCase);

        var updatedContainers = new List<ContainerRecord>(scan.Containers.Count);
        foreach (var c in scan.Containers)
        {
            if (c.PayloadStatus != ContainerPayloadStatus.READABLE)
            {
                updatedContainers.Add(c);
                continue;
            }

            var key = c.ContainerPath ?? c.ContainerName;
            extractedByContainer.TryGetValue(key, out var extItems);
            failedByContainer.TryGetValue(key, out var failItems);
            extItems ??= [];
            failItems ??= [];

            var extCount = extItems.Length;
            var verCount = extItems.Count(e => e.Status == AssetAvailabilityStatus.EXTRACTED_VERIFIED);
            var unverCount = extItems.Count(e => e.Status == AssetAvailabilityStatus.EXTRACTED_UNVERIFIED);
            var failCount = failItems.Length;
            var newlyCount = newlyExtractedPaths == null ? 0 : extItems.Count(e => newlyExtractedPaths.Contains(e.SourcePath));
            var skippedCount = Math.Max(0, extCount - newlyCount);

            var status = failCount > 0 && extCount == 0 ? ContainerExtractionStatus.FAILED
                : failCount > 0 ? ContainerExtractionStatus.PARTIAL
                : extCount == 0 ? ContainerExtractionStatus.NOT_STARTED
                : newlyExtractedPaths != null && newlyCount == 0 && skippedCount > 0 ? ContainerExtractionStatus.SKIPPED_UNCHANGED
                : unverCount > 0 && verCount == 0 ? ContainerExtractionStatus.EXTRACTED_UNVERIFIED
                : verCount > 0 && unverCount == 0 ? ContainerExtractionStatus.EXTRACTED_VERIFIED
                : ContainerExtractionStatus.PARTIAL;

            updatedContainers.Add(c with
            {
                ExtractedCount = extCount,
                VerifiedCount = verCount,
                SkippedUnchangedCount = skippedCount,
                FailedCount = failCount,
                ExtractionStatus = status,
            });
        }

        return scan with { Containers = updatedContainers };
    }

    private static object BuildExtractionSummary(
        PipelineCheckpoint checkpoint,
        int skippedUnchangedCount,
        int newlyExtractedCount,
        KnownAssetIndex? knownIndex)
    {
        var items = checkpoint.ExtractedItems.Values.ToArray();
        var byCategory = items
            .GroupBy(e => e.Category, StringComparer.OrdinalIgnoreCase)
            .ToDictionary(g => g.Key, g => g.Count(), StringComparer.OrdinalIgnoreCase);
        return new
        {
            extractedTotal = items.Length,
            verifiedTotal = items.Count(e => e.Status == AssetAvailabilityStatus.EXTRACTED_VERIFIED),
            unverifiedTotal = items.Count(e => e.Status == AssetAvailabilityStatus.EXTRACTED_UNVERIFIED),
            unsupportedTotal = checkpoint.UnsupportedItems.Count,
            failedTotal = checkpoint.FailedItems.Count,
            skippedUnchanged = skippedUnchangedCount > 0,
            skippedUnchangedCount,
            newlyExtractedThisRun = newlyExtractedCount,
            byCategory,
            knownIndex = knownIndex == null ? null : new
            {
                total = knownIndex.Records.Count,
                nameOnly = knownIndex.Records.Count(r => r.Status is AssetAvailabilityStatus.KNOWN_PATH_ONLY or AssetAvailabilityStatus.KEY_MISSING or AssetAvailabilityStatus.INDEX_LOCKED),
                payloadAvailable = knownIndex.Records.Count(r => r.Status is AssetAvailabilityStatus.PAYLOAD_READABLE or AssetAvailabilityStatus.EXTRACTED_VERIFIED or AssetAvailabilityStatus.EXTRACTED_UNVERIFIED),
            },
        };
    }

    private static KnownAssetIndex EnrichKnownIndex(
        KnownAssetIndex index,
        ContainerScanResult? scan,
        GameLibrary? library,
        PipelineCheckpoint checkpoint)
    {
        var byContainer = scan?.Containers
            .GroupBy(c => c.ContainerName, StringComparer.OrdinalIgnoreCase)
            .ToDictionary(g => g.Key, g => g.First(), StringComparer.OrdinalIgnoreCase);

        return index.WithUpdatedStatuses(record =>
        {
            if (library != null && TryResolveInLibrary(library, record.PackagePath) is { } resolvedPath)
            {
                if (checkpoint.ExtractedItems.TryGetValue(resolvedPath, out var ext))
                    return (ext.Status, ext.VerificationReason);
                return (AssetAvailabilityStatus.PAYLOAD_READABLE, "Readable in mounted archives");
            }
            if (byContainer != null && byContainer.TryGetValue(record.ContainerName, out var cont))
            {
                return cont.IndexStatus switch
                {
                    ContainerIndexStatus.FILE_MISSING => (AssetAvailabilityStatus.FILE_MISSING, $"Container '{cont.ContainerName}' was not found on disk"),
                    ContainerIndexStatus.CORRUPTED => (AssetAvailabilityStatus.CORRUPTED, cont.Error ?? "Container appears corrupted"),
                    ContainerIndexStatus.UNSUPPORTED_FORMAT => (AssetAvailabilityStatus.UNSUPPORTED_FORMAT, cont.Error ?? "Container format unsupported"),
                    _ when cont.KeyStatus is KeyStatus.KEY_MISSING or KeyStatus.KEY_INVALID =>
                        (AssetAvailabilityStatus.KEY_MISSING, $"Matched in '{cont.ContainerName}'; {cont.KeyStatus} ({KnownAssetImporter.DefaultStatusReason})"),
                    ContainerIndexStatus.LOCKED or ContainerIndexStatus.PARTIAL_METADATA =>
                        (AssetAvailabilityStatus.INDEX_LOCKED, $"Matched in '{cont.ContainerName}'; container index is locked"),
                    _ => (AssetAvailabilityStatus.KNOWN_PATH_ONLY, KnownAssetImporter.DefaultStatusReason),
                };
            }
            return (AssetAvailabilityStatus.KNOWN_PATH_ONLY, KnownAssetImporter.DefaultStatusReason);
        });
    }

    private static string? TryResolveInLibrary(GameLibrary library, string path)
    {
        if (library.Files.ContainsKey(path)) return path;
        var norm = path;
        var slash = norm.LastIndexOf('/');
        var dot = norm.IndexOf('.', slash + 1);
        if (dot > 0) norm = norm[..dot];
        if (norm.StartsWith("/Game/", StringComparison.OrdinalIgnoreCase))
        {
            var rel = "SilverPalace/Content/" + norm["/Game/".Length..];
            foreach (var ext in (string[])[".uasset", ".umap", ".data", ".proto", ".usm", ".wem"])
                if (library.Files.ContainsKey(rel + ext)) return rel + ext;
            if (library.Files.ContainsKey(rel)) return rel;
        }
        return null;
    }

    private async Task WaitIfPausedAsync(CancellationToken ct)
    {
        while (!_resumeEvent.IsSet)
        {
            ct.ThrowIfCancellationRequested();
            await Task.Delay(120, ct);
        }
    }

    private void SetStage(PipelineState state, string headlineTh, string headlineEn, string detailTh, string detailEn)
    {
        lock (_stateGate)
        {
            _state = state;
            _headlineTh = headlineTh;
            _headlineEn = headlineEn;
            _detailTh = detailTh;
            _detailEn = detailEn;
            _updatedAt = DateTimeOffset.UtcNow;
        }
    }

    private void Log(string line)
    {
        var safe = SecretRedactor.Redact($"[{DateTimeOffset.Now:HH:mm:ss}] {line}", _knownSecrets);
        lock (_stateGate)
        {
            _logs.Add(safe);
            if (_logs.Count > MaxLogLines)
                _logs.RemoveRange(0, _logs.Count - MaxLogLines);
        }
    }

    private string ResolveBuildName() => ResolveBuildNameOrNull() ?? "unassociated";

    private string? ResolveBuildNameOrNull()
    {
        if (!string.IsNullOrWhiteSpace(_library?.Version)) return _library.Version;
        if (!string.IsNullOrWhiteSpace(_scan?.Summary.GameBuild)) return _scan.Summary.GameBuild;
        return string.IsNullOrWhiteSpace(_settings.GameDir) ? null : DetectGameVersionQuick(_settings.GameDir);
    }

    private string LibraryBuildFolder(string build)
    {
        var safeBuild = string.IsNullOrWhiteSpace(build) ? "unassociated" : string.Concat(build.Select(c => Path.GetInvalidFileNameChars().Contains(c) ? '_' : c));
        return Path.Combine(Path.GetFullPath(_settings.OutputDir), "Library", "SilverPalace", safeBuild);
    }

    private string CacheDirForBuild(string build) => Path.Combine(LibraryBuildFolder(build), "Cache");

    private Dictionary<string, KeyProviderReport>? LoadCachedProviderReports(string build)
    {
        try
        {
            var file = Path.Combine(CacheDirForBuild(build), "key_coverage.json");
            if (!File.Exists(file)) return null;
            using var doc = JsonDocument.Parse(File.ReadAllText(file, Encoding.UTF8));
            if (!doc.RootElement.TryGetProperty("providers", out var arr) || arr.ValueKind != JsonValueKind.Array)
                return null;
            var list = JsonSerializer.Deserialize<List<KeyProviderReport>>(arr.GetRawText(), Json);
            return list?.ToDictionary(p => p.ProviderId, StringComparer.OrdinalIgnoreCase);
        }
        catch (Exception e) when (e is IOException or JsonException or UnauthorizedAccessException) { return null; }
    }

    private void SaveKeyCoverageLedger(string build, ContainerScanResult scan, KeyDiscoveryReport discovery, string reason)
    {
        try
        {
            if (!string.IsNullOrEmpty(_settings.GameDir))
                PathGuard.RequireOutside(_settings.OutputDir, _settings.GameDir, "output_dir");
            var dir = CacheDirForBuild(build);
            Directory.CreateDirectory(dir);
            var file = Path.Combine(dir, "key_coverage.json");
            var tmp = $"{file}.{Guid.NewGuid():N}.tmp";
            var payload = new
            {
                build,
                updatedAt = DateTimeOffset.UtcNow,
                discoveryReason = reason,
                keySourcesFingerprint = discovery.CombinedFingerprint,
                containerInventoryFingerprint = scan.Summary.InventoryFingerprint,
                keyCoverage = scan.KeyCoverage,
                providers = discovery.Providers,
                executableInspections = scan.ExecutableInspections,
                missingGuids = scan.MissingGuids,
                mappings = scan.KeyMappings,
                issues = scan.KeyIssues,
            };
            File.WriteAllText(tmp, SecretRedactor.Redact(JsonSerializer.Serialize(payload, Json), _knownSecrets), new UTF8Encoding(false));
            MoveWithRetry(tmp, file);
        }
        catch (Exception) { }
    }

    private PipelineCheckpoint LoadCheckpoint(string build, string gameDir, ExtractScope scope)
    {
        var dir = CacheDirForBuild(build);
        var binFile = Path.Combine(dir, "checkpoint.dat");
        var jsonFile = Path.Combine(dir, "checkpoint.json");
        var candidates = new List<(string Path, bool Compressed, DateTime WriteUtc)>();
        if (File.Exists(binFile))
            candidates.Add((binFile, true, File.GetLastWriteTimeUtc(binFile)));
        if (File.Exists(jsonFile))
            candidates.Add((jsonFile, false, File.GetLastWriteTimeUtc(jsonFile)));

        foreach (var cand in candidates.OrderByDescending(c => c.WriteUtc))
        {
            try
            {
                PipelineCheckpoint? loaded;
                using var fs = new FileStream(cand.Path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
                if (cand.Compressed)
                {
                    using var gz = new GZipStream(fs, CompressionMode.Decompress);
                    loaded = JsonSerializer.Deserialize<PipelineCheckpoint>(gz, Json);
                }
                else
                {
                    loaded = JsonSerializer.Deserialize<PipelineCheckpoint>(fs, Json);
                }

                if (loaded != null && string.Equals(loaded.Build, build, StringComparison.OrdinalIgnoreCase))
                {
                    NormalizeCheckpointDictionaries(loaded);
                    return loaded;
                }
            }
            catch (Exception e) when (e is IOException or JsonException or UnauthorizedAccessException or InvalidDataException) { }
        }
        return new PipelineCheckpoint { Build = build, GameDir = gameDir, Scope = scope };
    }

    private static void NormalizeCheckpointDictionaries(PipelineCheckpoint cp)
    {
        cp.ContainerFingerprints = new Dictionary<string, string>(cp.ContainerFingerprints ?? [], StringComparer.OrdinalIgnoreCase);
        cp.ContainerKeyGuids = new Dictionary<string, string>(cp.ContainerKeyGuids ?? [], StringComparer.OrdinalIgnoreCase);
        cp.ExtractedItems = new Dictionary<string, ExtractedAssetRecord>(cp.ExtractedItems ?? [], StringComparer.OrdinalIgnoreCase);
        cp.SidecarItems = new Dictionary<string, LinkedSidecarItem>(cp.SidecarItems ?? [], StringComparer.OrdinalIgnoreCase);
        cp.FailedItems = new Dictionary<string, FailedExtractionItem>(cp.FailedItems ?? [], StringComparer.OrdinalIgnoreCase);
        cp.UnsupportedItems = new Dictionary<string, UnsupportedExtractionItem>(cp.UnsupportedItems ?? [], StringComparer.OrdinalIgnoreCase);

        foreach (var k in cp.ExtractedItems.Keys)
        {
            cp.SidecarItems.Remove(k);
            cp.FailedItems.Remove(k);
            cp.UnsupportedItems.Remove(k);
        }
        foreach (var k in cp.SidecarItems.Keys)
        {
            cp.FailedItems.Remove(k);
            cp.UnsupportedItems.Remove(k);
        }
        foreach (var k in cp.FailedItems.Keys)
            cp.UnsupportedItems.Remove(k);
    }

    private void SaveCheckpointSafely()
    {
        try { SaveCheckpoint(ResolveBuildName(), _checkpoint); }
        catch (Exception) { }
    }

    private void SaveCheckpoint(string build, PipelineCheckpoint cp)
    {
        if (!string.IsNullOrEmpty(_settings.GameDir))
            PathGuard.RequireOutside(_settings.OutputDir, _settings.GameDir, "output_dir");
        var dir = CacheDirForBuild(build);
        Directory.CreateDirectory(dir);
        // Store compressed binary .dat cache so Windows Search / AV indexers do not lock multi-megabyte .json checkpoints.
        var file = Path.Combine(dir, "checkpoint.dat");
        var tmp = $"{file}.{Guid.NewGuid():N}.tmp";
        try
        {
            using (var fs = new FileStream(tmp, FileMode.Create, FileAccess.Write, FileShare.None))
            using (var gz = new GZipStream(fs, CompressionLevel.Fastest))
            {
                JsonSerializer.Serialize(gz, cp, CompactJson);
            }
            MoveWithRetry(tmp, file);

            var legacyJson = Path.Combine(dir, "checkpoint.json");
            if (File.Exists(legacyJson))
            {
                try { File.Delete(legacyJson); }
                catch (IOException) { }
                catch (UnauthorizedAccessException) { }
            }

            foreach (var staleTmp in Directory.EnumerateFiles(dir, "checkpoint.dat.*.tmp"))
            {
                try
                {
                    if (DateTime.UtcNow - File.GetLastWriteTimeUtc(staleTmp) > TimeSpan.FromMinutes(5))
                        File.Delete(staleTmp);
                }
                catch (IOException) { }
                catch (UnauthorizedAccessException) { }
            }
        }
        finally
        {
            if (File.Exists(tmp))
            {
                try { File.Delete(tmp); }
                catch (IOException) { }
                catch (UnauthorizedAccessException) { }
            }
        }
    }

    private static void MoveWithRetry(string sourceTempPath, string destPath)
    {
        for (var attempt = 1; ; attempt++)
        {
            try
            {
                File.Move(sourceTempPath, destPath, true);
                return;
            }
            catch (Exception ex) when (attempt < 6 && ex is IOException or UnauthorizedAccessException)
            {
                Thread.Sleep(75 * attempt);
            }
        }
    }

    private List<PipelineRunHistoryEntry> LoadHistory(string build)
    {
        try
        {
            var file = Path.Combine(CacheDirForBuild(build), "history.json");
            if (!File.Exists(file)) return [];
            return JsonSerializer.Deserialize<List<PipelineRunHistoryEntry>>(File.ReadAllText(file, Encoding.UTF8), Json) ?? [];
        }
        catch (Exception e) when (e is IOException or JsonException or UnauthorizedAccessException) { return []; }
    }

    private void SaveHistory(string build, List<PipelineRunHistoryEntry> entries)
    {
        var dir = CacheDirForBuild(build);
        Directory.CreateDirectory(dir);
        var file = Path.Combine(dir, "history.json");
        var tmp = $"{file}.{Guid.NewGuid():N}.tmp";
        File.WriteAllText(tmp, JsonSerializer.Serialize(entries.TakeLast(50).ToList(), Json), new UTF8Encoding(false));
        MoveWithRetry(tmp, file);
    }

    private static string? DetectGameVersionQuick(string gameDir) =>
        DeducerSettings.ReadVersionFromGameDir(gameDir);

    private static long GetFreeDiskBytes(string path)
    {
        try
        {
            var root = Path.GetPathRoot(Path.GetFullPath(path));
            return string.IsNullOrEmpty(root) ? 0 : new DriveInfo(root).AvailableFreeSpace;
        }
        catch (Exception e) when (e is IOException or ArgumentException or UnauthorizedAccessException) { return 0; }
    }

    private static long FolderBytes(string dir) =>
        Directory.Exists(dir) ? new DirectoryInfo(dir).EnumerateFiles("*", SearchOption.AllDirectories).Sum(f => f.Length) : 0;

    private void RefreshStatsLocked(PipelineCheckpoint cp)
    {
        var verified = 0;
        long bytes = 0;
        var cats = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
        foreach (var e in cp.ExtractedItems.Values)
        {
            if (e.Status == AssetAvailabilityStatus.EXTRACTED_VERIFIED) verified++;
            bytes += e.SizeBytes;
            cats[e.Category] = cats.GetValueOrDefault(e.Category) + 1;
        }
        _cachedExtractedCount = cp.ExtractedItems.Count;
        _cachedVerifiedCount = verified;
        _cachedUnsupportedCount = cp.UnsupportedItems.Count;
        _cachedSidecarCount = cp.SidecarItems.Count;
        _cachedOutputBytes = bytes;
        _cachedFailedCount = cp.FailedItems.Count;
        _cachedByCategory = cats.OrderBy(kv => kv.Key, StringComparer.OrdinalIgnoreCase)
            .ToDictionary(kv => kv.Key, kv => kv.Value, StringComparer.OrdinalIgnoreCase);
    }

    private void ApplyExtractedStatUpdate(ExtractedAssetRecord? previous, ExtractedAssetRecord current, bool removedFailure, bool removedUnsupported = false, bool removedSidecar = false)
    {
        lock (_stateGate)
        {
            if (removedFailure && _cachedFailedCount > 0)
                _cachedFailedCount--;
            if (removedUnsupported && _cachedUnsupportedCount > 0)
                _cachedUnsupportedCount--;
            if (removedSidecar && _cachedSidecarCount > 0)
                _cachedSidecarCount--;

            if (previous == null)
            {
                _cachedExtractedCount++;
                if (current.Status == AssetAvailabilityStatus.EXTRACTED_VERIFIED) _cachedVerifiedCount++;
                _cachedOutputBytes += current.SizeBytes;
                var nextCats = new Dictionary<string, int>(_cachedByCategory, StringComparer.OrdinalIgnoreCase)
                {
                    [current.Category] = _cachedByCategory.GetValueOrDefault(current.Category) + 1
                };
                _cachedByCategory = nextCats;
            }
            else
            {
                if (previous.Status == AssetAvailabilityStatus.EXTRACTED_VERIFIED) _cachedVerifiedCount--;
                if (current.Status == AssetAvailabilityStatus.EXTRACTED_VERIFIED) _cachedVerifiedCount++;
                _cachedOutputBytes += current.SizeBytes - previous.SizeBytes;
                if (!string.Equals(previous.Category, current.Category, StringComparison.OrdinalIgnoreCase))
                {
                    var nextCats = new Dictionary<string, int>(_cachedByCategory, StringComparer.OrdinalIgnoreCase);
                    var prevCount = nextCats.GetValueOrDefault(previous.Category);
                    if (prevCount <= 1) nextCats.Remove(previous.Category);
                    else nextCats[previous.Category] = prevCount - 1;
                    nextCats[current.Category] = nextCats.GetValueOrDefault(current.Category) + 1;
                    _cachedByCategory = nextCats;
                }
            }
        }
    }

    private static ContainerScanResult ApplyKnownIndexCountsToScan(ContainerScanResult scan, KnownAssetIndex? index, string build)
    {
        var updatedContainers = scan.Containers.Select(c =>
        {
            var knownCount = index?.ContainerCounts.GetValueOrDefault(c.ContainerName) ?? 0;
            var filteredEvidence = c.Evidence.Where(e => !e.EndsWith("matched in TSV index", StringComparison.OrdinalIgnoreCase)).ToList();
            if (knownCount > 0)
                filteredEvidence.Add($"{knownCount} known package paths matched in TSV index");
            return c with
            {
                KnownPathCount = knownCount,
                SourceBuild = build,
                Evidence = filteredEvidence,
            };
        }).ToArray();

        var updatedSummary = scan.Summary with
        {
            KnownIndexUniqueContainers = index?.ContainerCounts.Count ?? 0,
            KnownIndexTotalPaths = index?.Records.Count ?? 0,
            GameBuild = build,
        };
        return scan with { Summary = updatedSummary, Containers = updatedContainers };
    }

    internal static FileAccountingSummary BuildFileAccounting(
        GameLibrary library,
        ContainerScanResult scan,
        KnownAssetIndex? knownIndex,
        PipelineCheckpoint checkpoint,
        int queuedLastRun)
    {
        var extRaw = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
        var rawBinaryOnly = 0;
        var mountedExtracted = 0;
        var mountedSidecars = 0;
        var mountedUnsupported = 0;
        var mountedFailed = 0;
        var mountedPending = 0;
        var pendingFullNonCore = 0;
        var onDemandPreviewable = 0;
        var genuineUnsupported = 0;

        foreach (var f in library.Sorted)
        {
            var extKey = string.IsNullOrEmpty(f.Ext) ? "(none)" : f.Ext.ToLowerInvariant();
            extRaw[extKey] = extRaw.GetValueOrDefault(extKey) + 1;
            var isCore = extKey is "data" or "proto";
            if (extKey is not ("data" or "proto" or "usm" or "wem" or "uasset" or "umap" or "locres" or "png" or "svg" or "txt" or "ini" or "cfg" or "json" or "uplugin" or "upluginmanifest" or "uproject" or "xml" or "csv" or "lua" or "md" or "tps" or "pem" or "bnk" or "luac" or "ufont" or "ttf" or "otf" or "res" or "brk" or "icu" or "nrm" or "cfu" or "locmeta" or "bgiddata" or "ushaderbytecode" or "upipelinecache" or "tmp"))
                rawBinaryOnly++;

            // Strictly mutually exclusive primary partition across all unique mounted virtual paths:
            // Extracted > Sidecars > Unsupported > Failed > Pending
            if (checkpoint.ExtractedItems.ContainsKey(f.Path))
            {
                mountedExtracted++;
            }
            else if (checkpoint.SidecarItems.ContainsKey(f.Path))
            {
                mountedSidecars++;
            }
            else if (checkpoint.UnsupportedItems.TryGetValue(f.Path, out var unsup))
            {
                mountedUnsupported++;
                if (AssetCatalogClassifier.IsOnDemandPreviewable(unsup))
                    onDemandPreviewable++;
                else
                    genuineUnsupported++;
            }
            else if (checkpoint.FailedItems.ContainsKey(f.Path))
            {
                mountedFailed++;
            }
            else
            {
                mountedPending++;
                if (!isCore)
                    pendingFullNonCore++;
            }
        }

        var extCounts = extRaw
            .OrderByDescending(kv => kv.Value)
            .ToDictionary(kv => kv.Key, kv => kv.Value, StringComparer.OrdinalIgnoreCase);

        var eligibleCore = extCounts.GetValueOrDefault("data") + extCounts.GetValueOrDefault("proto");
        var rawCopies = library.RawCopiesBeforeDedupe > 0 ? library.RawCopiesBeforeDedupe : library.Sorted.Count;
        var dupOverrides = Math.Max(0, rawCopies - library.Sorted.Count);
        var indexedTotal = knownIndex?.Records.Count ?? 0;
        var indexedReadable = knownIndex?.Records.Count(r => r.Status is AssetAvailabilityStatus.PAYLOAD_READABLE or AssetAvailabilityStatus.EXTRACTED_VERIFIED or AssetAvailabilityStatus.EXTRACTED_UNVERIFIED) ?? 0;
        var indexedLocked = Math.Max(0, indexedTotal - indexedReadable);

        var extractedTotal = checkpoint.ExtractedItems.Count;
        var verifiedTotal = checkpoint.ExtractedItems.Values.Count(e => e.Status == AssetAvailabilityStatus.EXTRACTED_VERIFIED);
        var unverified = Math.Max(0, extractedTotal - verifiedTotal);
        var failedTotal = mountedFailed;
        var unsupportedTotal = mountedUnsupported;
        var derivedTotal = Math.Max(0, extractedTotal - mountedExtracted);
        var derivedNote = derivedTotal > 0 ? $" + {derivedTotal:N0} derived artifact(s) e.g. Protocol/cmd_id.json = {extractedTotal:N0} total extracted" : "";
        var note = $"Mounted {library.Sorted.Count:N0} unique virtual files across {scan.Summary.ReadableContainers} unlocked containers ({rawCopies:N0} raw VFS entries minus {dupOverrides:N0} patch overrides). Exact partition: {mountedExtracted:N0} mounted extracted + {mountedSidecars:N0} parent-linked sidecars + {mountedUnsupported:N0} unsupported/on-demand ({onDemandPreviewable:N0} viewable + {genuineUnsupported:N0} no-parser) + {mountedFailed:N0} failed + {mountedPending:N0} pending = {mountedExtracted + mountedSidecars + mountedUnsupported + mountedFailed + mountedPending:N0}{derivedNote}. Core (.data + .proto): {eligibleCore:N0}. TSV index ({indexedTotal:N0} name-only rows) covers {indexedLocked:N0} locked + {indexedReadable:N0} readable paths separately.";

        return new FileAccountingSummary(
            DiscoveredUniqueFiles: library.Sorted.Count,
            RawFileCopiesBeforeDedupe: rawCopies,
            DuplicatePatchOverrides: dupOverrides,
            IndexedKnownPaths: indexedTotal,
            IndexedKnownReadable: indexedReadable,
            IndexedKnownLocked: indexedLocked,
            EligibleCoreFiles: eligibleCore,
            EligibleFullFiles: library.Sorted.Count,
            QueuedLastRun: queuedLastRun,
            ExtractedTotal: extractedTotal,
            VerifiedTotal: verifiedTotal,
            ExtractedUnverifiedTotal: unverified,
            FailedTotal: failedTotal,
            PendingFullNonCoreFiles: pendingFullNonCore,
            LockedContainers: scan.Summary.WaitingForKeyContainers,
            LockedBytes: scan.Summary.LockedBytes,
            RawBinaryOnlyFiles: rawBinaryOnly,
            ExtensionCounts: extCounts,
            ReconciliationNote: note,
            UnsupportedTotal: unsupportedTotal,
            MountedExtractedTotal: mountedExtracted,
            DerivedArtifactsTotal: derivedTotal,
            PendingTotal: mountedPending,
            OnDemandPreviewableTotal: onDemandPreviewable,
            GenuineUnsupportedTotal: genuineUnsupported,
            SidecarLinkedTotal: mountedSidecars);
    }

    public void Dispose()
    {
        _runCts?.Cancel();
        _runCts?.Dispose();
        _resumeEvent.Dispose();
        _library?.Dispose();
    }

    private sealed class InsufficientDiskSpaceException(string message) : Exception(message);

    private sealed record WorkspaceListCache(
        PipelineCheckpoint Checkpoint,
        DateTimeOffset UpdatedAt,
        int ExtCount,
        int UnsupCount,
        int FailCount,
        int HistCount,
        ExtractedAssetRecord[] Extracted,
        FailedExtractionItem[] Failed,
        PipelineRunHistoryEntry[] History,
        UnsupportedExtractionItem[] Unsupported);
}

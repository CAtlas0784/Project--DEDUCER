using System.Collections.Concurrent;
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

    private readonly string _root;
    private readonly SecureKeyStore _keyStore;
    private readonly Func<string, string?> _env;
    private readonly IPipelineHostAdapters? _adapters;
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
    private long _freeDiskBytes;
    private string _runId = "";
    private DateTimeOffset _startedAt = DateTimeOffset.UtcNow;
    private DateTimeOffset _updatedAt = DateTimeOffset.UtcNow;
    private string? _explicitTsvPath;
    private readonly List<string> _blockers = [];

    public PipelineOrchestrator(
        string root,
        SecureKeyStore? keyStore = null,
        Func<string, string?>? env = null,
        IPipelineHostAdapters? adapters = null,
        long minFreeDiskBytes = 128L * 1024 * 1024)
    {
        _root = Path.GetFullPath(root);
        _keyStore = keyStore ?? new SecureKeyStore();
        _env = env ?? Environment.GetEnvironmentVariable;
        _adapters = adapters;
        _minFreeDiskBytes = minFreeDiskBytes;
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
            _currentItem = "";
            _waitingReason = null;
            _blockers.Clear();
            _activeTask = Task.Run(() => RunPipelineAsync(forceReExtract, retryFailedOnly, cts.Token), cts.Token);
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
            var extracted = _checkpoint.ExtractedItems.Values.ToArray();
            var verifiedCount = extracted.Count(e => e.Status == AssetAvailabilityStatus.EXTRACTED_VERIFIED);
            var outBytes = extracted.Sum(e => e.SizeBytes);
            var build = ResolveBuildName();
            var hasMainKey = _settings.HasPrimaryKey || (_scan?.KeyMappings.Any(k => k.Guid == KeyGuidHelper.ZeroGuidHex && k.Status == KeyStatus.KEY_VALIDATED) ?? false);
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
                AssetsExtracted: extracted.Length,
                AssetsVerified: verifiedCount,
                AssetsFailed: _checkpoint.FailedItems.Count,
                OutputBytes: outBytes,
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
                UpdatedAt: _updatedAt);
        }
    }

    public PipelineWorkspaceState GetWorkspaceState()
    {
        lock (_stateGate)
        {
            return new PipelineWorkspaceState(
                Status: GetStatus(),
                Scan: _scan,
                KnownIndex: _knownIndex,
                ExtractedAssets: _checkpoint.ExtractedItems.Values.OrderBy(e => e.OutputPath, StringComparer.OrdinalIgnoreCase).ToArray(),
                FailedExtractions: _checkpoint.FailedItems.Values.OrderBy(f => f.SourcePath, StringComparer.OrdinalIgnoreCase).ToArray(),
                History: _history.OrderByDescending(h => h.StartedAt).ToArray());
        }
    }

    public SettingsView UpdateSettings(SettingsUpdate update)
    {
        var previousGameDir = _settings.GameDir;
        var view = _settings.Update(update);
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
            // Refresh container KnownPathCount matches cleanly.
            var (candidates, issues) = KeyDiscoveryService.Discover(_root, _settings, _keyStore, _env);
            var refreshed = ContainerScanner.Scan(_settings.GameDir, candidates, issues, enriched, liveBuild);
            lock (_stateGate) { _scan = refreshed; }
        }
        Log($"Imported Known Asset Index ({imported.Metadata.ValidRows} rows, {imported.Metadata.UniqueContainers} containers, build={imported.Metadata.SourceBuild}).");
        return preview;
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
            return DiagnosticReportWriter.WriteRedacted(_settings.OutputDir, _settings.GameDir, build, scan, _knownIndex, _logs);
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

            // 3. DISCOVER_AUTHORIZED_KEY_SOURCES & SCAN_CONTAINER_FILES & VALIDATE_KEYS
            SetStage(PipelineState.DISCOVERING_KEYS, "กำลังตรวจสอบคีย์ที่ใช้ได้", "Checking authorized keys", "กำลังค้นหาคีย์จากแหล่งที่อนุญาตในเครื่อง", "Discovering keys from configured and local encrypted stores...");
            var (keyCandidates, keyIssues) = KeyDiscoveryService.Discover(_root, _settings, _keyStore, _env);
            lock (_stateGate) { _knownSecrets = keyCandidates.Select(c => c.Key).ToArray(); }

            SetStage(PipelineState.SCANNING_CONTAINERS, "กำลังสแกนไฟล์เกม", "Scanning game containers", "กำลังอ่าน metadata และ Key GUID จากไฟล์แพ็กเกจ", "Scanning .pak and .utoc/.ucas containers...");
            var rawVersionGuess = DetectGameVersionQuick(_settings.GameDir);
            var preliminaryScan = ContainerScanner.Scan(_settings.GameDir, keyCandidates, keyIssues, _knownIndex, rawVersionGuess, ct);

            SetStage(PipelineState.VALIDATING_KEYS, "กำลังตรวจสอบคีย์ที่ใช้ได้", "Validating keys", "กำลังจับคู่และทดสอบคีย์กับแต่ละแพ็กเกจ", "Validating candidate keys per Container Key GUID...");
            // (ContainerScanner.Scan already validates per-GUID keys via TestAesKey!)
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

            // 5. LOADING_INDEX (Auto-locate or reload TSV for this build)
            SetStage(PipelineState.LOADING_INDEX, "กำลังโหลดดัชนีชื่อไฟล์ที่ล็อก", "Loading known asset index", "กำลังค้นหาและตรวจสอบไฟล์ locked_known_names.tsv", "Loading Known Asset Index...");
            var index = LoadOrAutoImportKnownIndex(build);
            var finalScan = ContainerScanner.Scan(_settings.GameDir, keyCandidates, keyIssues, index, build, ct);

            // Load persisted checkpoint & history for this build
            var checkpoint = LoadCheckpoint(build, _settings.GameDir, _activeScope);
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
            }
            _adapters?.OnLibraryReady(_settings, nextLib);
            previousLib?.Dispose();

            if (index?.Metadata.VersionMismatch == true && index.Metadata.MismatchWarning != null)
                _blockers.Add(index.Metadata.MismatchWarning);
            if (finalScan.Summary.WaitingForKeyContainers > 0)
                _blockers.Add($"{finalScan.Summary.WaitingForKeyContainers} container(s) require an authorized key that is not currently available.");

            Log($"Scanned {finalScan.Summary.TotalContainers} containers (build={build}): {finalScan.Summary.ReadableContainers} readable, {finalScan.Summary.WaitingForKeyContainers} waiting for key.");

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
            foreach (var entry in plannedEntries)
            {
                ct.ThrowIfCancellationRequested();
                var fp = ExtractionService.FingerprintOf(entry);
                if (retryFailedOnly && !checkpoint.FailedItems.ContainsKey(entry.Path))
                    continue;
                if (!forceReExtract && checkpoint.ExtractedItems.TryGetValue(entry.Path, out var prev) && prev.SourceFingerprint == fp)
                {
                    // Incremental re-verify existing file instead of duplicating extraction work!
                    if (File.Exists(prev.FullOutputPath))
                    {
                        var recheck = OutputVerifier.VerifyExisting(extractedRoot, prev.FullOutputPath, prev.Format);
                        if (recheck.Success)
                        {
                            checkpoint.ExtractedItems[entry.Path] = prev with { Status = recheck.Status, VerificationReason = recheck.Reason };
                            continue;
                        }
                    }
                }
                workQueue.Add(entry);
            }

            var mediaBridge = _activeScope == ExtractScope.Full ? _adapters?.CreateMediaBridge(nextLib, _settings) : null;

            lock (_stateGate)
            {
                _total = workQueue.Count;
                _done = 0;
            }

            if (workQueue.Count > 0)
            {
                SetStage(PipelineState.EXTRACTING,
                    "กำลังเปิดข้อมูลและแตกไฟล์ที่รองรับ",
                    "Extracting and verifying supported assets",
                    $"กำลังประมวลผล {workQueue.Count:N0} ไฟล์ (บันทึกความคืบหน้าต่อเนื่อง)",
                    $"Processing {workQueue.Count:N0} files with incremental checkpointing...");

                var concurrency = _settings.MaxConcurrency > 0
                    ? _settings.MaxConcurrency
                    : Math.Clamp(Environment.ProcessorCount / 2, 1, 4);
                var parallelOpts = new ParallelOptions { MaxDegreeOfParallelism = concurrency, CancellationToken = ct };
                var checkpointCounter = 0;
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

                    var (ok, rec, fail) = _extractor.ExtractAndVerifyOne(
                        entry, extractedRoot, _settings.GameDir, nextLib, nextTables, nextProtocol, nextVideos, nextDecoder, mediaBridge, secrets, prevAttempts);

                    lock (checkpointLock)
                    {
                        if (ok && rec != null)
                        {
                            checkpoint.ExtractedItems[entry.Path] = rec;
                            checkpoint.FailedItems.Remove(entry.Path);
                            Interlocked.Add(ref _bytesProcessed, rec.SizeBytes);
                        }
                        else if (fail != null)
                        {
                            checkpoint.FailedItems[entry.Path] = fail;
                        }
                        Interlocked.Increment(ref _done);
                        _currentItem = entry.Path;
                        if (++checkpointCounter % 50 == 0)
                        {
                            checkpoint.LastCompletedStage = PipelineState.EXTRACTING;
                            checkpoint.UpdatedAt = DateTimeOffset.UtcNow;
                            SaveCheckpoint(build, checkpoint);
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
                checkpoint.ContainerFingerprints[c.ContainerName] = c.Fingerprint;
            checkpoint.LastCompletedStage = PipelineState.VERIFYING;
            checkpoint.UpdatedAt = DateTimeOffset.UtcNow;
            SaveCheckpoint(build, checkpoint);

            if (index != null)
            {
                var finalIndex = EnrichKnownIndex(index, finalScan, nextLib, checkpoint);
                lock (_stateGate) { _knownIndex = finalIndex; }
            }

            // 7. Write diagnostic report
            DiagnosticReportWriter.WriteRedacted(_settings.OutputDir, _settings.GameDir, build, finalScan, _knownIndex, _logs);

            var hasLockedOrFailed = finalScan.Summary.WaitingForKeyContainers > 0 || finalScan.Summary.ErrorContainers > 0 || checkpoint.FailedItems.Count > 0;
            var finalState = hasLockedOrFailed ? PipelineState.PARTIAL_COMPLETED : PipelineState.COMPLETED;
            if (finalState == PipelineState.PARTIAL_COMPLETED)
            {
                SetStage(finalState,
                    "เสร็จแล้ว (มีบางรายการที่ยังเปิดไม่ได้ เพราะไม่มีคีย์ที่ใช้ได้)",
                    "Finished with locked items awaiting authorized keys",
                    $"เปิดได้ {finalScan.Summary.ReadableContainers} ชุด · รอคีย์ {finalScan.Summary.WaitingForKeyContainers} ชุด · แตกไฟล์แล้ว {checkpoint.ExtractedItems.Count:N0} ไฟล์",
                    $"Readable: {finalScan.Summary.ReadableContainers} · Waiting for key: {finalScan.Summary.WaitingForKeyContainers} · Extracted: {checkpoint.ExtractedItems.Count:N0} files");
            }
            else
            {
                SetStage(finalState,
                    "เสร็จแล้ว",
                    "Completed",
                    $"สแกนครบ {finalScan.Summary.TotalContainers} ชุด · แตกไฟล์และตรวจสอบผ่าน {checkpoint.ExtractedItems.Values.Count(x => x.Status == AssetAvailabilityStatus.EXTRACTED_VERIFIED):N0} ไฟล์",
                    $"Scanned {finalScan.Summary.TotalContainers} containers · Extracted & verified {checkpoint.ExtractedItems.Values.Count(x => x.Status == AssetAvailabilityStatus.EXTRACTED_VERIFIED):N0} files");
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
                AssetsDiscovered: (nextLib.Counts.Files) + (_knownIndex?.Records.Count ?? 0),
                AssetsExtracted: checkpoint.ExtractedItems.Count,
                AssetsVerified: checkpoint.ExtractedItems.Values.Count(e => e.Status == AssetAvailabilityStatus.EXTRACTED_VERIFIED),
                AssetsFailed: checkpoint.FailedItems.Count,
                OutputBytes: checkpoint.ExtractedItems.Values.Sum(e => e.SizeBytes),
                SummaryMessage: _detailEn);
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
            var (imported, preview) = KnownAssetImporter.ImportFile(_explicitTsvPath, liveBuild);
            if (preview.CanImport && imported != null)
            {
                KnownAssetIndexStore.SaveAtomic(_settings.OutputDir, _settings.GameDir, imported);
                return imported;
            }
        }

        var existing = KnownAssetIndexStore.TryLoad(_settings.OutputDir, _settings.GameDir, liveBuild, liveBuild);
        if (existing != null) return existing;

        var discoveredTsv = KnownAssetIndexStore.LocateSourceTsv(_root, _settings.OutputDir);
        if (discoveredTsv == null) return null;

        var (autoImported, autoPreview) = KnownAssetImporter.ImportFile(discoveredTsv, liveBuild);
        if (autoPreview.CanImport && autoImported != null)
        {
            KnownAssetIndexStore.SaveAtomic(_settings.OutputDir, _settings.GameDir, autoImported);
            Log($"Auto-imported Known Asset Index from {Path.GetFileName(discoveredTsv)} ({autoImported.Metadata.ValidRows:N0} rows).");
            return autoImported;
        }
        if (!string.IsNullOrEmpty(autoPreview.FatalError))
            Log($"Auto-locate TSV skipped ({Path.GetFileName(discoveredTsv)}): {autoPreview.FatalError}");
        return null;
    }

    private static KnownAssetIndex EnrichKnownIndex(
        KnownAssetIndex index,
        ContainerScanResult? scan,
        GameLibrary? library,
        PipelineCheckpoint checkpoint)
    {
        var byContainer = scan?.Containers.ToDictionary(c => c.ContainerName, StringComparer.OrdinalIgnoreCase);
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

    private PipelineCheckpoint LoadCheckpoint(string build, string gameDir, ExtractScope scope)
    {
        try
        {
            var file = Path.Combine(CacheDirForBuild(build), "checkpoint.json");
            if (!File.Exists(file)) return new PipelineCheckpoint { Build = build, GameDir = gameDir, Scope = scope };
            var loaded = JsonSerializer.Deserialize<PipelineCheckpoint>(File.ReadAllText(file, Encoding.UTF8), Json);
            if (loaded != null && string.Equals(loaded.Build, build, StringComparison.OrdinalIgnoreCase))
                return loaded;
        }
        catch (Exception e) when (e is IOException or JsonException or UnauthorizedAccessException) { }
        return new PipelineCheckpoint { Build = build, GameDir = gameDir, Scope = scope };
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
        var file = Path.Combine(dir, "checkpoint.json");
        var tmp = $"{file}.{Guid.NewGuid():N}.tmp";
        File.WriteAllText(tmp, JsonSerializer.Serialize(cp, Json), new UTF8Encoding(false));
        File.Move(tmp, file, true);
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
        File.Move(tmp, file, true);
    }

    private static string? DetectGameVersionQuick(string gameDir)
    {
        try
        {
            var vt = Path.Combine(gameDir, "SilverPalace", "Saved", "Version", "Version.txt");
            if (File.Exists(vt))
            {
                var m = System.Text.RegularExpressions.Regex.Match(File.ReadAllText(vt), @"\d+(?:\.\d+){2,}");
                if (m.Success) return m.Value;
            }
        }
        catch (IOException) { }
        return null;
    }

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

    public void Dispose()
    {
        _runCts?.Cancel();
        _runCts?.Dispose();
        _resumeEvent.Dispose();
        _library?.Dispose();
    }

    private sealed class InsufficientDiskSpaceException(string message) : Exception(message);
}

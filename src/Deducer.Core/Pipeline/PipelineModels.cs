using System.Text.Json.Serialization;
using Deducer.Core.Archives;
using Deducer.Core.Diagnostics;
using Deducer.Core.Security;

namespace Deducer.Core.Pipeline;

[JsonConverter(typeof(JsonStringEnumConverter))]
public enum PipelineState
{
    IDLE,
    PREFLIGHT,
    DETECTING_GAME,
    SCANNING_CONTAINERS,
    LOADING_INDEX,
    DISCOVERING_KEYS,
    VALIDATING_KEYS,
    PLANNING,
    DECRYPTING_INDEX,
    EXTRACTING,
    VERIFYING,
    COMPLETED,
    PARTIAL_COMPLETED,
    WAITING_FOR_INPUT,
    PAUSED,
    CANCELLED,
    FAILED,
}

[JsonConverter(typeof(JsonStringEnumConverter))]
public enum ExtractScope
{
    Core,
    Full,
}

public sealed record ExtractedAssetRecord(
    string SourcePath,
    string OutputPath,
    string FullOutputPath,
    string Category,
    string Format,
    long SizeBytes,
    string Sha256,
    string SourceFingerprint,
    AssetAvailabilityStatus Status,
    string VerificationReason,
    DateTimeOffset ExtractedAt,
    int Attempts = 1,
    string SourceContainerPath = "");

public sealed record UnsupportedExtractionItem(
    string SourcePath,
    string Category,
    string Format,
    long SizeBytes,
    string SourceFingerprint,
    string Reason,
    DateTimeOffset RecordedAt,
    string SourceContainerPath = "");

public sealed record FailedExtractionItem(
    string SourcePath,
    string Format,
    string Error,
    int Attempts,
    DateTimeOffset FailedAt,
    string SourceContainerPath = "");

public sealed record LinkedSidecarItem(
    string SourcePath,
    string ParentPackagePath,
    string ParentKind,
    long SizeBytes,
    string SourceFingerprint,
    DateTimeOffset RecordedAt,
    string SourceContainerPath = "");

public sealed class PipelineCheckpoint
{
    public int ExtractorVersion { get; set; } = 1;
    public string Build { get; set; } = "";
    public string GameDir { get; set; } = "";
    public ExtractScope Scope { get; set; } = ExtractScope.Core;
    public PipelineState LastCompletedStage { get; set; } = PipelineState.IDLE;
    public string KeySourcesFingerprint { get; set; } = "";
    /// <summary>The inputs of the last run that planned no work and failed nothing; the same inputs skip planning.</summary>
    public string CleanPlanFingerprint { get; set; } = "";
    public string ContainerInventoryFingerprint { get; set; } = "";
    public DateTimeOffset? LastKeyDiscoveryAt { get; set; }
    public Dictionary<string, string> ContainerFingerprints { get; set; } = new(StringComparer.OrdinalIgnoreCase);
    public Dictionary<string, string> ContainerKeyGuids { get; set; } = new(StringComparer.OrdinalIgnoreCase);
    public Dictionary<string, ExtractedAssetRecord> ExtractedItems { get; set; } = new(StringComparer.OrdinalIgnoreCase);
    public Dictionary<string, UnsupportedExtractionItem> UnsupportedItems { get; set; } = new(StringComparer.OrdinalIgnoreCase);
    public Dictionary<string, FailedExtractionItem> FailedItems { get; set; } = new(StringComparer.OrdinalIgnoreCase);
    public Dictionary<string, LinkedSidecarItem> SidecarItems { get; set; } = new(StringComparer.OrdinalIgnoreCase);
    public DateTimeOffset UpdatedAt { get; set; } = DateTimeOffset.UtcNow;
}

public sealed record PipelineRunHistoryEntry(
    string RunId,
    string Build,
    ExtractScope Scope,
    DateTimeOffset StartedAt,
    DateTimeOffset FinishedAt,
    PipelineState FinalState,
    int ContainersScanned,
    int ContainersReadable,
    int ContainersWaitingForKey,
    int AssetsDiscovered,
    int AssetsExtracted,
    int AssetsVerified,
    int AssetsFailed,
    long OutputBytes,
    string SummaryMessage,
    int AssetsSkippedUnchanged = 0,
    int ExpectedKeyGuids = 0,
    int ValidatedKeyGuids = 0,
    string KeyCompletionGate = "NOT_COMPLETE",
    int AssetsUnsupported = 0,
    int AssetsSidecarLinked = 0);

public sealed record PipelineStatusSnapshot(
    PipelineState State,
    string HeadlineTh,
    string HeadlineEn,
    string DetailTh,
    string DetailEn,
    string? WaitingReason,
    bool AutoProcessOnLaunch,
    bool AutoExtractAllOnLaunch,
    ExtractScope ExtractScope,
    int Done,
    int Total,
    string CurrentItem,
    long BytesProcessed,
    int ContainersScanned,
    int ContainersTotal,
    int ContainersReadable,
    int ContainersWaitingForKey,
    int ContainersMissingFile,
    int ContainersError,
    int KnownPathsTotal,
    int AssetsDiscovered,
    int AssetsExtracted,
    int AssetsVerified,
    int AssetsFailed,
    long OutputBytes,
    long FreeDiskBytes,
    long MinimumDiskBytes,
    string GameDir,
    string GameDirSource,
    string GameBuild,
    bool HasMainKey,
    bool HasKnownIndex,
    bool KnownIndexVersionMismatch,
    string? KnownIndexWarning,
    string OutputFolder,
    IReadOnlyList<string> Blockers,
    IReadOnlyList<string> RecentLogs,
    string RunId,
    DateTimeOffset StartedAt,
    DateTimeOffset UpdatedAt,
    int AssetsSkippedUnchanged = 0,
    int PhysicalArchiveFiles = 0,
    int LockedPakContainers = 0,
    int LockedUtocContainers = 0,
    long TotalBytes = 0,
    long ReadableBytes = 0,
    long LockedBytes = 0,
    double ItemsPerSecond = 0,
    long BytesPerSecond = 0,
    KeyCoverageSummary? KeyCoverage = null,
    IReadOnlyDictionary<string, int>? ExtractedByCategory = null,
    IReadOnlyList<KeyProviderReport>? ProviderReports = null,
    bool KeyDiscoveryRefreshed = false,
    string KeyDiscoveryReason = "",
    FileAccountingSummary? FileAccounting = null,
    int AssetsUnsupported = 0,
    int AssetsSidecarLinked = 0);

public sealed record AssetProvenanceSnapshot(
    string SourcePath,
    string? ContainerName,
    string? ContainerType,
    string? PackageFolder,
    string? KeyGuid,
    KeyStatus KeyStatus,
    KeyOriginKind KeyOrigin,
    string KeySource,
    string ValidationState,
    AssetAvailabilityStatus ExtractionStatus,
    string? ExtractedOutputPath,
    string? VerificationReason,
    AssetAvailabilityStatus? KnownIndexStatus);

public sealed record PipelineWorkspaceState(
    PipelineStatusSnapshot Status,
    ContainerScanResult? Scan,
    KnownAssetIndex? KnownIndex,
    IReadOnlyList<ExtractedAssetRecord> ExtractedAssets,
    IReadOnlyList<FailedExtractionItem> FailedExtractions,
    IReadOnlyList<PipelineRunHistoryEntry> History,
    IReadOnlyList<UnsupportedExtractionItem>? UnsupportedAssets = null);

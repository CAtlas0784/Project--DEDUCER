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
    int Attempts = 1);

public sealed record FailedExtractionItem(
    string SourcePath,
    string Format,
    string Error,
    int Attempts,
    DateTimeOffset FailedAt);

public sealed class PipelineCheckpoint
{
    public string Build { get; set; } = "";
    public string GameDir { get; set; } = "";
    public ExtractScope Scope { get; set; } = ExtractScope.Core;
    public PipelineState LastCompletedStage { get; set; } = PipelineState.IDLE;
    public Dictionary<string, string> ContainerFingerprints { get; set; } = new(StringComparer.OrdinalIgnoreCase);
    public Dictionary<string, ExtractedAssetRecord> ExtractedItems { get; set; } = new(StringComparer.OrdinalIgnoreCase);
    public Dictionary<string, FailedExtractionItem> FailedItems { get; set; } = new(StringComparer.OrdinalIgnoreCase);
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
    string SummaryMessage);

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
    DateTimeOffset UpdatedAt);

public sealed record PipelineWorkspaceState(
    PipelineStatusSnapshot Status,
    ContainerScanResult? Scan,
    KnownAssetIndex? KnownIndex,
    IReadOnlyList<ExtractedAssetRecord> ExtractedAssets,
    IReadOnlyList<FailedExtractionItem> FailedExtractions,
    IReadOnlyList<PipelineRunHistoryEntry> History);

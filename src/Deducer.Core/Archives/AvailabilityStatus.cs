using System.Text.Json.Serialization;

namespace Deducer.Core.Archives;

[JsonConverter(typeof(JsonStringEnumConverter))]
public enum AssetAvailabilityStatus
{
    KNOWN_PATH_ONLY,
    INDEX_READABLE,
    KEY_MISSING,
    INDEX_LOCKED,
    PAYLOAD_READABLE,
    EXTRACTED_UNVERIFIED,
    EXTRACTED_VERIFIED,
    FILE_MISSING,
    UNSUPPORTED_FORMAT,
    CORRUPTED,
    UNRESOLVED_HASH,
    ERROR,
    UNKNOWN,
}

[JsonConverter(typeof(JsonStringEnumConverter))]
public enum KeyStatus
{
    NOT_REQUIRED,
    KEY_FOUND_UNVALIDATED,
    KEY_VALIDATED,
    KEY_MISSING,
    KEY_INVALID,
    KEY_SOURCE_UNAVAILABLE,
    KEY_VALIDATION_UNKNOWN,
}

[JsonConverter(typeof(JsonStringEnumConverter))]
public enum ContainerIndexStatus
{
    READABLE,
    LOCKED,
    PARTIAL_METADATA,
    FILE_MISSING,
    UNSUPPORTED_FORMAT,
    CORRUPTED,
    UNKNOWN,
    ERROR,
}

[JsonConverter(typeof(JsonStringEnumConverter))]
public enum ContainerPayloadStatus
{
    READABLE,
    LOCKED,
    FILE_MISSING,
    UNSUPPORTED_FORMAT,
    CORRUPTED,
    UNKNOWN,
    ERROR,
}

[JsonConverter(typeof(JsonStringEnumConverter))]
public enum ContainerExtractionStatus
{
    NOT_STARTED,
    IN_PROGRESS,
    EXTRACTED_VERIFIED,
    EXTRACTED_UNVERIFIED,
    PARTIAL,
    SKIPPED_UNCHANGED,
    BLOCKED,
    FAILED,
}

[JsonConverter(typeof(JsonStringEnumConverter))]
public enum ContainerFileType
{
    Pak,
    UtocUcas,
    Unknown,
}

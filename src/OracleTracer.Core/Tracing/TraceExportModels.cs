using System;

namespace OracleTracer.Tracing;

public enum TraceExportKind
{
    RawTrace = 0,
    CsvEvents = 1,
    SqlStatements = 2
}

public enum TraceExportStatus
{
    Completed = 0,
    Canceled = 1,
    InvalidPath = 2,
    SourceMissing = 3,
    SourceReplaced = 4,
    SourceTruncated = 5,
    SourceUnsafe = 6,
    SourceOverwriteBlocked = 7,
    OverwriteConfirmationRequired = 8,
    AccessDenied = 9,
    WriteFailed = 10,
    Unavailable = 11
}

public enum TraceExportSourceKind
{
    OfflineFile = 0,
    LiveCapture = 1
}

public readonly struct TraceExportFileIdentity : IEquatable<TraceExportFileIdentity>
{
    public TraceExportFileIdentity(
        uint volumeSerialNumber,
        ulong fileId,
        long? creationTimeUtcTicks = null)
    {
        VolumeSerialNumber = volumeSerialNumber;
        FileId = fileId;
        CreationTimeUtcTicks = creationTimeUtcTicks;
    }

    public uint VolumeSerialNumber { get; }

    public ulong FileId { get; }

    public long? CreationTimeUtcTicks { get; }

    public bool HasStrongIdentity => VolumeSerialNumber != 0 || FileId != 0;

    public bool MatchesSameFile(TraceExportFileIdentity other)
    {
        if (HasStrongIdentity != other.HasStrongIdentity)
        {
            return false;
        }

        if (HasStrongIdentity)
        {
            if (VolumeSerialNumber != other.VolumeSerialNumber || FileId != other.FileId)
            {
                return false;
            }
        }

        if (CreationTimeUtcTicks.HasValue && other.CreationTimeUtcTicks.HasValue)
        {
            return CreationTimeUtcTicks.Value == other.CreationTimeUtcTicks.Value;
        }

        return HasStrongIdentity || (!CreationTimeUtcTicks.HasValue && !other.CreationTimeUtcTicks.HasValue);
    }

    public bool MatchesSameFileIgnoreCreation(TraceExportFileIdentity other) =>
        HasStrongIdentity && other.HasStrongIdentity &&
        VolumeSerialNumber == other.VolumeSerialNumber &&
        FileId == other.FileId;

    public bool Equals(TraceExportFileIdentity other) =>
        VolumeSerialNumber == other.VolumeSerialNumber &&
        FileId == other.FileId &&
        CreationTimeUtcTicks == other.CreationTimeUtcTicks;

    public override bool Equals(object? obj) =>
        obj is TraceExportFileIdentity other && Equals(other);

    public override int GetHashCode()
    {
        unchecked
        {
            int hash = (int)VolumeSerialNumber;
            hash = (hash * 397) ^ FileId.GetHashCode();
            hash = (hash * 397) ^ CreationTimeUtcTicks.GetHashCode();
            return hash;
        }
    }

    public static bool operator ==(TraceExportFileIdentity left, TraceExportFileIdentity right) =>
        left.Equals(right);

    public static bool operator !=(TraceExportFileIdentity left, TraceExportFileIdentity right) =>
        !left.Equals(right);

    public override string ToString() =>
        VolumeSerialNumber.ToString("X8") + ":" + FileId.ToString("X16");
}

public sealed class TraceExportSourceMetadata
{
    public TraceExportSourceMetadata(
        TraceExportSourceKind sourceKind,
        string displayName,
        string resolvedPath,
        string? originalPath,
        long startOffset,
        long endOffset,
        bool fileWasAbsent,
        bool wasNeverCreated,
        bool hasBoundFile,
        TraceExportFileIdentity? boundIdentity,
        int prefixLength,
        byte[]? prefixHash,
        long anchorOffset,
        int anchorLength,
        byte[]? anchorHash,
        byte[]? rangeHash,
        bool isFinalized,
        bool isComplete,
        bool hasDiscontinuity,
        string? incompleteReason = null,
        bool bindsMayBePresent = false)
    {
        SourceKind = sourceKind;
        DisplayName = displayName ?? string.Empty;
        ResolvedPath = resolvedPath ?? string.Empty;
        OriginalPath = originalPath ?? string.Empty;
        StartOffset = startOffset;
        EndOffset = endOffset;
        FileWasAbsent = fileWasAbsent;
        WasNeverCreated = wasNeverCreated;
        HasBoundFile = hasBoundFile;
        BoundIdentity = boundIdentity;
        PrefixLength = prefixLength;
        PrefixHash = CloneBytes(prefixHash);
        AnchorOffset = anchorOffset;
        AnchorLength = anchorLength;
        AnchorHash = CloneBytes(anchorHash);
        RangeHash = CloneBytes(rangeHash);
        IsFinalized = isFinalized;
        IsComplete = isComplete;
        HasDiscontinuity = hasDiscontinuity;
        IncompleteReason = string.IsNullOrWhiteSpace(incompleteReason) ? null : incompleteReason!.Trim();
        BindsMayBePresent = bindsMayBePresent;
    }

    public TraceExportSourceKind SourceKind { get; }
    public string DisplayName { get; }
    public string ResolvedPath { get; }
    public string OriginalPath { get; }
    public long StartOffset { get; }
    public long EndOffset { get; }
    public long ExpectedByteCount => EndOffset >= StartOffset ? EndOffset - StartOffset : -1;
    public bool FileWasAbsent { get; }
    public bool WasNeverCreated { get; }
    public bool HasBoundFile { get; }
    public TraceExportFileIdentity? BoundIdentity { get; }
    public int PrefixLength { get; }
    public byte[]? PrefixHash { get; }
    public long AnchorOffset { get; }
    public int AnchorLength { get; }
    public byte[]? AnchorHash { get; }
    public byte[]? RangeHash { get; }
    public bool IsFinalized { get; }
    public bool IsComplete { get; }
    public bool HasDiscontinuity { get; }
    public string? IncompleteReason { get; }
    public bool BindsMayBePresent { get; }

    public bool CanExportRawTrace =>
        IsFinalized &&
        IsComplete &&
        !HasDiscontinuity &&
        StartOffset >= 0 &&
        EndOffset >= StartOffset &&
        (WasNeverCreated || !string.IsNullOrWhiteSpace(ResolvedPath));

    public byte[]? CopyPrefixHash() => CloneBytes(PrefixHash);

    public byte[]? CopyAnchorHash() => CloneBytes(AnchorHash);

    public byte[]? CopyRangeHash() => CloneBytes(RangeHash);

    private static byte[]? CloneBytes(byte[]? source)
    {
        if (source is null)
        {
            return null;
        }

        byte[] copy = new byte[source.Length];
        if (source.Length > 0)
        {
            Buffer.BlockCopy(source, 0, copy, 0, source.Length);
        }

        return copy;
    }
}

public sealed class TraceExportProgress
{
    public TraceExportProgress(long bytesWritten, long? totalBytes, int itemsWritten)
    {
        BytesWritten = bytesWritten < 0 ? 0 : bytesWritten;
        TotalBytes = totalBytes.HasValue && totalBytes.Value >= 0 ? totalBytes : null;
        ItemsWritten = itemsWritten < 0 ? 0 : itemsWritten;
    }

    public long BytesWritten { get; }
    public long? TotalBytes { get; }
    public int ItemsWritten { get; }
}

public sealed class TraceExportResult
{
    public TraceExportResult(
        TraceExportStatus status,
        string message,
        string destinationPath,
        long bytesWritten = 0,
        int eventCount = 0,
        int sqlStatementCount = 0)
    {
        Status = status;
        Message = message ?? string.Empty;
        DestinationPath = destinationPath ?? string.Empty;
        BytesWritten = bytesWritten < 0 ? 0 : bytesWritten;
        EventCount = eventCount < 0 ? 0 : eventCount;
        SqlStatementCount = sqlStatementCount < 0 ? 0 : sqlStatementCount;
    }

    public TraceExportStatus Status { get; }
    public string Message { get; }
    public string DestinationPath { get; }
    public long BytesWritten { get; }
    public int EventCount { get; }
    public int SqlStatementCount { get; }

    public bool IsSuccess => Status == TraceExportStatus.Completed;

    public bool IsError =>
        Status != TraceExportStatus.Completed &&
        Status != TraceExportStatus.Canceled &&
        Status != TraceExportStatus.OverwriteConfirmationRequired;

    public static TraceExportResult Completed(
        string destinationPath,
        string message,
        long bytesWritten,
        int eventCount = 0,
        int sqlStatementCount = 0) =>
        new(TraceExportStatus.Completed, message, destinationPath, bytesWritten, eventCount, sqlStatementCount);

    public static TraceExportResult Create(
        TraceExportStatus status,
        string message,
        string destinationPath) =>
        new(status, message, destinationPath);
}

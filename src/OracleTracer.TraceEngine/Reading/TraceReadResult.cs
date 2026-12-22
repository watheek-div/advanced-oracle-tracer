namespace OracleTracer.Reading;

public enum TraceReaderState
{
    Uninitialized = 0,
    WaitingForFile = 1,
    Active = 2,
    Finalized = 3,
    Truncated = 4,
    Replaced = 5,
    Missing = 6,
    InvalidPath = 7,
    Disposed = 8
}

public enum TraceReadStatus
{
    BaselineRecorded = 0,
    WaitingForFile = 1,
    Data = 2,
    NoNewData = 3,
    Completed = 4,
    Truncated = 5,
    Replaced = 6,
    Missing = 7,
    AccessDenied = 8,
    InvalidPath = 9,
    TransientError = 10,
    Unavailable = 11,
    Canceled = 12,
    Busy = 13,
    NotInitialized = 14,
    AlreadyInitialized = 15,
    AlreadyFinalized = 16,
    Disposed = 17
}

public sealed class TraceReadResult
{
    internal TraceReadResult(
        TraceReadStatus status,
        string text,
        long bytesRead,
        long offset,
        long initialOffset,
        bool isFinalized,
        string message)
    {
        Status = status;
        Text = text;
        BytesRead = bytesRead;
        Offset = offset;
        InitialOffset = initialOffset;
        IsFinalized = isFinalized;
        Message = message;
    }

    public TraceReadStatus Status { get; }

    public string Text { get; }

    public long BytesRead { get; }

    public long Offset { get; }

    public long InitialOffset { get; }

    public bool IsFinalized { get; }

    public string Message { get; }

    public bool HasText => Text.Length > 0;

    public bool IsDiscontinuity =>
        Status == TraceReadStatus.Truncated ||
        Status == TraceReadStatus.Replaced ||
        Status == TraceReadStatus.Missing;

    internal static TraceReadResult BaselineRecorded(long offset) =>
        new(
            TraceReadStatus.BaselineRecorded,
            string.Empty,
            0,
            offset,
            offset,
            false,
            "Initial trace file offset recorded before capture.");

    internal static TraceReadResult WaitingForFile(long offset, long initialOffset, string? message = null) =>
        new(
            TraceReadStatus.WaitingForFile,
            string.Empty,
            0,
            offset,
            initialOffset,
            false,
            string.IsNullOrWhiteSpace(message)
                ? "Trace file does not exist yet. Waiting for appended trace output."
                : message!.Trim());

    internal static TraceReadResult Data(string text, long bytesRead, long offset, long initialOffset) =>
        new(
            TraceReadStatus.Data,
            text,
            bytesRead,
            offset,
            initialOffset,
            false,
            "Read appended trace data.");

    internal static TraceReadResult NoNewData(long offset, long initialOffset) =>
        new(
            TraceReadStatus.NoNewData,
            string.Empty,
            0,
            offset,
            initialOffset,
            false,
            "No new trace bytes are available.");

    internal static TraceReadResult Completed(
        string text,
        long bytesRead,
        long offset,
        long initialOffset,
        string? message = null) =>
        new(
            TraceReadStatus.Completed,
            text,
            bytesRead,
            offset,
            initialOffset,
            true,
            string.IsNullOrWhiteSpace(message)
                ? "Final drain completed and decoder flushed."
                : message!.Trim());

    internal static TraceReadResult Simple(
        TraceReadStatus status,
        long offset,
        long initialOffset,
        string message,
        string? text = null,
        long bytesRead = 0) =>
        new(
            status,
            text ?? string.Empty,
            bytesRead,
            offset,
            initialOffset,
            false,
            message);
}

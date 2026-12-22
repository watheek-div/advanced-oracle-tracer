using System.Collections.Generic;

namespace OracleTracer.Parsing;

public sealed class TraceEvent
{
    internal TraceEvent(
        long sequence,
        TraceEventKind kind,
        string rawText,
        bool isTruncated,
        string? cursorId,
        string? sqlId,
        string? sqlText,
        long? elapsedMicroseconds,
        long? cpuMicroseconds,
        long? rows,
        string? waitName,
        IReadOnlyList<TraceBind>? binds = null)
    {
        Sequence = sequence;
        Kind = kind;
        RawText = rawText;
        IsTruncated = isTruncated;
        CursorId = cursorId;
        SqlId = sqlId;
        SqlText = sqlText;
        ElapsedMicroseconds = elapsedMicroseconds;
        CpuMicroseconds = cpuMicroseconds;
        Rows = rows;
        WaitName = waitName;
        Binds = binds ?? System.Array.Empty<TraceBind>();
    }

    public long Sequence { get; }

    public TraceEventKind Kind { get; }

    public string RawText { get; }

    public bool IsTruncated { get; }

    public string? CursorId { get; }

    public string? SqlId { get; }

    public string? SqlText { get; }

    public long? ElapsedMicroseconds { get; }

    public long? CpuMicroseconds { get; }

    public long? Rows { get; }

    public string? WaitName { get; }

    public IReadOnlyList<TraceBind> Binds { get; }
}

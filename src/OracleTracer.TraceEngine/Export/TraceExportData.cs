using System;
using System.Collections.Generic;
using OracleTracer.Parsing;
using OracleTracer.Tracing;

namespace OracleTracer.Export;

public sealed class TraceExportBindRecord
{
    public TraceExportBindRecord(
        int position,
        string? name,
        string? typeDisplay,
        string? value,
        TraceBindValueState valueState,
        bool isTruncated)
    {
        Position = position;
        Name = name ?? string.Empty;
        TypeDisplay = typeDisplay ?? string.Empty;
        Value = value ?? string.Empty;
        ValueState = valueState;
        IsTruncated = isTruncated;
    }

    public int Position { get; }
    public string Name { get; }
    public string TypeDisplay { get; }
    public string Value { get; }
    public TraceBindValueState ValueState { get; }
    public bool IsTruncated { get; }
}

public sealed class TraceExportEventRecord
{
    public TraceExportEventRecord(
        long sequence,
        int number,
        string kind,
        bool isSqlEvent,
        bool isTruncated,
        string? cursorId,
        string? sqlId,
        string? sqlText,
        string? statement,
        string? waitName,
        string? errorText,
        long? elapsedMicroseconds,
        long? cpuMicroseconds,
        long? rows,
        string? rawBlock,
        IReadOnlyList<TraceExportBindRecord>? binds = null)
    {
        Sequence = sequence;
        Number = number;
        Kind = kind ?? string.Empty;
        IsSqlEvent = isSqlEvent;
        IsTruncated = isTruncated;
        CursorId = cursorId ?? string.Empty;
        SqlId = sqlId ?? string.Empty;
        SqlText = sqlText ?? string.Empty;
        Statement = statement ?? string.Empty;
        WaitName = waitName;
        ErrorText = errorText ?? string.Empty;
        ElapsedMicroseconds = elapsedMicroseconds;
        CpuMicroseconds = cpuMicroseconds;
        Rows = rows;
        RawBlock = rawBlock ?? string.Empty;
        Binds = binds ?? Array.Empty<TraceExportBindRecord>();
    }

    public long Sequence { get; }
    public int Number { get; }
    public string Kind { get; }
    public bool IsSqlEvent { get; }
    public bool IsTruncated { get; }
    public string CursorId { get; }
    public string SqlId { get; }
    public string SqlText { get; }
    public string Statement { get; }
    public string? WaitName { get; }
    public string ErrorText { get; }
    public long? ElapsedMicroseconds { get; }
    public long? CpuMicroseconds { get; }
    public long? Rows { get; }
    public string RawBlock { get; }
    public IReadOnlyList<TraceExportBindRecord> Binds { get; }
}

public sealed class TraceExportRequest
{
    public TraceExportRequest(
        TraceExportKind kind,
        string destinationPath,
        TraceExportSourceMetadata? sourceMetadata,
        IReadOnlyList<TraceExportEventRecord>? filteredEvents,
        bool allowOverwrite = false,
        bool sourceIsIncomplete = false)
    {
        Kind = kind;
        DestinationPath = destinationPath ?? string.Empty;
        SourceMetadata = sourceMetadata;
        FilteredEvents = filteredEvents ?? Array.Empty<TraceExportEventRecord>();
        AllowOverwrite = allowOverwrite;
        SourceIsIncomplete = sourceIsIncomplete;
    }

    public TraceExportKind Kind { get; }
    public string DestinationPath { get; }
    public TraceExportSourceMetadata? SourceMetadata { get; }
    public IReadOnlyList<TraceExportEventRecord> FilteredEvents { get; }
    public bool AllowOverwrite { get; }
    public bool SourceIsIncomplete { get; }
}

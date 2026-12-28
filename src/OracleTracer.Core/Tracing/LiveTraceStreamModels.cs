using System;
using System.Globalization;
using System.IO;

namespace OracleTracer.Tracing;

public enum LiveTraceStreamStatus
{
    Inactive = 0,
    WaitingForFile = 1,
    WaitingForEvents = 2,
    Reading = 3,
    RetryingRead = 4,
    Draining = 5,
    Completed = 6,
    Incomplete = 7
}

public enum LiveTraceFileAccessState
{
    Unknown = 0,
    WaitingForFile = 1,
    Accessible = 2,
    AccessDenied = 3,
    Missing = 4,
    Unavailable = 5
}

public sealed class LiveTraceStreamSnapshot
{
    public LiveTraceStreamSnapshot(
        long captureId,
        LiveTraceStreamStatus status,
        TraceTargetPin target,
        TraceBaselineInfo baseline,
        DateTimeOffset startedAtUtc,
        DateTimeOffset? stoppedAtUtc,
        long bytesRead,
        long currentOffset,
        int eventsParsed,
        int truncatedEventCount,
        bool isError,
        bool isWarning,
        bool isFinalized,
        string statusText,
        TraceExportSourceMetadata? exportMetadata = null,
        LiveTraceFileAccessState fileAccessState = LiveTraceFileAccessState.Unknown)
    {
        CaptureId = captureId;
        Status = status;
        Target = target ?? throw new ArgumentNullException(nameof(target));
        Baseline = baseline ?? throw new ArgumentNullException(nameof(baseline));
        StartedAtUtc = startedAtUtc;
        StoppedAtUtc = stoppedAtUtc;
        BytesRead = bytesRead < 0 ? 0 : bytesRead;
        CurrentOffset = currentOffset < 0 ? 0 : currentOffset;
        EventsParsed = eventsParsed < 0 ? 0 : eventsParsed;
        TruncatedEventCount = truncatedEventCount < 0 ? 0 : truncatedEventCount;
        IsError = isError;
        IsWarning = isWarning;
        IsFinalized = isFinalized;
        StatusText = statusText ?? string.Empty;
        ExportMetadata = exportMetadata;
        FileAccessState = fileAccessState;
        SourceFileName = ExtractFileName(baseline.ResolvedTracePath, baseline.OriginalTracePath);
    }

    public long CaptureId { get; }
    public LiveTraceStreamStatus Status { get; }
    public TraceTargetPin Target { get; }
    public TraceBaselineInfo Baseline { get; }
    public DateTimeOffset StartedAtUtc { get; }
    public DateTimeOffset? StoppedAtUtc { get; }
    public long BytesRead { get; }
    public long CurrentOffset { get; }
    public int EventsParsed { get; }
    public int TruncatedEventCount { get; }
    public bool IsError { get; }
    public bool IsWarning { get; }
    public bool IsFinalized { get; }
    public string StatusText { get; }
    public TraceExportSourceMetadata? ExportMetadata { get; }
    public LiveTraceFileAccessState FileAccessState { get; }
    public string SourceFileName { get; }

    public bool IsActive =>
        Status == LiveTraceStreamStatus.WaitingForFile ||
        Status == LiveTraceStreamStatus.WaitingForEvents ||
        Status == LiveTraceStreamStatus.Reading ||
        Status == LiveTraceStreamStatus.RetryingRead ||
        Status == LiveTraceStreamStatus.Draining;

    public bool IsWaiting =>
        Status == LiveTraceStreamStatus.WaitingForFile ||
        Status == LiveTraceStreamStatus.WaitingForEvents;

    public bool IsDraining => Status == LiveTraceStreamStatus.Draining;

    public bool IsIncomplete => Status == LiveTraceStreamStatus.Incomplete;

    public string StateLabel => Status switch
    {
        LiveTraceStreamStatus.WaitingForFile => "Waiting for file",
        LiveTraceStreamStatus.WaitingForEvents => "Waiting for events",
        LiveTraceStreamStatus.Reading => "Reading",
        LiveTraceStreamStatus.RetryingRead => "Retrying read",
        LiveTraceStreamStatus.Draining => "Draining",
        LiveTraceStreamStatus.Completed => "Stopped (complete)",
        LiveTraceStreamStatus.Incomplete => IsActive ? "Incomplete" : "Stopped (incomplete)",
        _ => "Inactive"
    };

    public string FormatElapsed(DateTimeOffset nowUtc)
    {
        DateTimeOffset end = StoppedAtUtc ?? nowUtc;
        TimeSpan elapsed = end - StartedAtUtc;
        if (elapsed < TimeSpan.Zero)
        {
            elapsed = TimeSpan.Zero;
        }

        if (elapsed.TotalHours >= 1)
        {
            int hours = (int)Math.Floor(elapsed.TotalHours);
            return hours.ToString(CultureInfo.InvariantCulture) + ":" +
                   elapsed.Minutes.ToString("00", CultureInfo.InvariantCulture) + ":" +
                   elapsed.Seconds.ToString("00", CultureInfo.InvariantCulture);
        }

        return elapsed.Minutes.ToString("00", CultureInfo.InvariantCulture) + ":" +
               elapsed.Seconds.ToString("00", CultureInfo.InvariantCulture);
    }

    public string BuildSummaryText(DateTimeOffset nowUtc) =>
        StateLabel + " · " +
        Target.Identity.DisplayText + " · SID " +
        Target.Sid.ToString(CultureInfo.InvariantCulture) + ", Serial# " +
        Target.SerialNumber.ToString(CultureInfo.InvariantCulture) + " · " +
        FormatElapsed(nowUtc) + " · " +
        SourceFileName;

    public string BuildToolTipText(DateTimeOffset nowUtc)
    {
        string baselineText = Baseline.FileWasAbsent
            ? "0 B (file absent before enable)"
            : Baseline.InitialOffset.ToString(CultureInfo.InvariantCulture) + " B";
        string originalPart = !string.IsNullOrEmpty(Baseline.OriginalTracePath) &&
                              !string.Equals(Baseline.OriginalTracePath, Baseline.ResolvedTracePath, StringComparison.OrdinalIgnoreCase)
            ? Environment.NewLine + "Server path: " + Baseline.OriginalTracePath
            : string.Empty;

        return BuildSummaryText(nowUtc) + Environment.NewLine +
               "Source path: " + Baseline.ResolvedTracePath +
               originalPart + Environment.NewLine +
               "Baseline offset: " + baselineText + " · Current offset: " +
               CurrentOffset.ToString(CultureInfo.InvariantCulture) + " B · Read: " +
               BytesRead.ToString(CultureInfo.InvariantCulture) + " B · Events: " +
               EventsParsed.ToString(CultureInfo.InvariantCulture) +
               (TruncatedEventCount > 0
                   ? " (" + TruncatedEventCount.ToString(CultureInfo.InvariantCulture) + " truncated)"
                   : string.Empty) +
               Environment.NewLine + StatusText;
    }

    private static string ExtractFileName(string? resolvedPath, string? originalPath)
    {
        if (!string.IsNullOrWhiteSpace(resolvedPath))
        {
            string name = Path.GetFileName(resolvedPath!.Trim());
            if (!string.IsNullOrEmpty(name))
            {
                return name;
            }

            return resolvedPath.Trim();
        }

        if (!string.IsNullOrWhiteSpace(originalPath))
        {
            string name = Path.GetFileName(originalPath!.Trim());
            if (!string.IsNullOrEmpty(name))
            {
                return name;
            }

            return originalPath.Trim();
        }

        return "trace";
    }
}

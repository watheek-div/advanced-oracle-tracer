using System;
using System.Globalization;
using OracleTracer.Connection;
using OracleTracer.Sessions;

namespace OracleTracer.Tracing;

public enum TraceControlPhase
{
    Idle = 0,
    Starting = 1,
    Tracing = 2,
    Stopping = 3,
    Unconfirmed = 4
}

public enum TraceStopReason
{
    Manual = 0,
    Timeout = 1,
    Disconnect = 2,
    ApplicationClose = 3,
    SessionExited = 4
}

public enum TraceControlOperationStatus
{
    Started = 0,
    Stopped = 1,
    SessionAlreadyGone = 2,
    Rejected = 3,
    Failed = 4,
    Unconfirmed = 5,
    Canceled = 6,
    StatusConfirmed = 7,
    Cleared = 8
}

public sealed class TraceTargetPin
{
    public TraceTargetPin(
        long connectionGeneration,
        DatabaseIdentity identity,
        int sid,
        int serialNumber,
        string? originalTraceFile)
    {
        Identity = identity ?? throw new ArgumentNullException(nameof(identity));
        ConnectionGeneration = connectionGeneration;
        Sid = sid;
        SerialNumber = serialNumber;
        OriginalTraceFile = string.IsNullOrWhiteSpace(originalTraceFile) ? string.Empty : originalTraceFile!.Trim();
    }

    public long ConnectionGeneration { get; }
    public DatabaseIdentity Identity { get; }
    public int Sid { get; }
    public int SerialNumber { get; }
    public string OriginalTraceFile { get; }

    public SessionSelectionKey SelectionKey => new(Identity, Sid, SerialNumber);

    public bool HasValidIds => ConnectionGeneration > 0 && Sid > 0 && SerialNumber > 0;

    public string DisplayLabel =>
        "SID " + Sid.ToString(CultureInfo.InvariantCulture) +
        ", Serial# " + SerialNumber.ToString(CultureInfo.InvariantCulture) +
        " on " + Identity.DisplayText;

    public bool MatchesIdentity(DatabaseIdentity? other)
    {
        if (other is null)
        {
            return false;
        }

        return string.Equals(Identity.DatabaseName, other.DatabaseName, StringComparison.OrdinalIgnoreCase) &&
               string.Equals(Identity.InstanceName, other.InstanceName, StringComparison.OrdinalIgnoreCase);
    }

    public bool MatchesSession(long connectionGeneration, DatabaseIdentity? identity, int sid, int serialNumber) =>
        ConnectionGeneration == connectionGeneration &&
        Sid == sid &&
        SerialNumber == serialNumber &&
        MatchesIdentity(identity);

    public TraceTargetPin WithOriginalTraceFile(string? traceFile) =>
        new(ConnectionGeneration, Identity, Sid, SerialNumber, traceFile);
}

public sealed class TraceStartOptions
{
    public TraceStartOptions(bool waits = true, bool binds = false, TimeSpan? timeLimit = null)
    {
        if (timeLimit.HasValue && timeLimit.Value <= TimeSpan.Zero)
        {
            throw new ArgumentOutOfRangeException(nameof(timeLimit), "Time limit must be positive when specified.");
        }

        Waits = waits;
        Binds = binds;
        TimeLimit = timeLimit;
    }

    public bool Waits { get; }
    public bool Binds { get; }
    public TimeSpan? TimeLimit { get; }

    public string SummaryText
    {
        get
        {
            string waitsText = Waits ? "waits on" : "waits off";
            string bindsText = Binds ? "binds on" : "binds off";
            string limitText = TimeLimit.HasValue
                ? "limit " + FormatTimeLimit(TimeLimit.Value)
                : "no time limit";
            return waitsText + ", " + bindsText + ", " + limitText;
        }
    }

    private static string FormatTimeLimit(TimeSpan limit)
    {
        if (limit.TotalMinutes >= 1 && Math.Abs(limit.TotalMinutes - Math.Round(limit.TotalMinutes)) < 0.001)
        {
            return ((int)Math.Round(limit.TotalMinutes)).ToString(CultureInfo.InvariantCulture) + " min";
        }

        if (limit.TotalSeconds >= 1)
        {
            return limit.TotalSeconds.ToString("0.#", CultureInfo.InvariantCulture) + " s";
        }

        return ((int)Math.Ceiling(limit.TotalMilliseconds)).ToString(CultureInfo.InvariantCulture) + " ms";
    }
}

public sealed class TraceBaselineInfo
{
    public TraceBaselineInfo(
        TraceTargetPin target,
        string originalTracePath,
        string resolvedTracePath,
        long initialOffset,
        bool fileWasAbsent,
        bool usedDirectAccess,
        DateTimeOffset capturedAtUtc,
        string? fileIdentityDisplay)
    {
        Target = target ?? throw new ArgumentNullException(nameof(target));
        OriginalTracePath = originalTracePath ?? string.Empty;
        ResolvedTracePath = resolvedTracePath ?? string.Empty;
        InitialOffset = initialOffset;
        FileWasAbsent = fileWasAbsent;
        UsedDirectAccess = usedDirectAccess;
        CapturedAtUtc = capturedAtUtc;
        FileIdentityDisplay = fileIdentityDisplay;
    }

    public TraceTargetPin Target { get; }
    public string OriginalTracePath { get; }
    public string ResolvedTracePath { get; }
    public long InitialOffset { get; }
    public bool FileWasAbsent { get; }
    public bool UsedDirectAccess { get; }
    public DateTimeOffset CapturedAtUtc { get; }
    public string? FileIdentityDisplay { get; }

    public string DisplaySummary => FileWasAbsent
        ? "baseline offset 0 (file absent before enable)"
        : "baseline offset " + InitialOffset.ToString(CultureInfo.InvariantCulture) + " bytes";
}

public sealed class TraceControlOperationResult
{
    public TraceControlOperationResult(
        TraceControlOperationStatus status,
        TraceControlPhase phase,
        string message,
        TraceTargetPin? target = null,
        TraceBaselineInfo? baseline = null,
        string? recoveryGuidance = null,
        bool wasEnableInvoked = false,
        bool wasDisableInvoked = false,
        bool? observedTraceEnabled = null)
    {
        Status = status;
        Phase = phase;
        Message = message ?? string.Empty;
        Target = target;
        Baseline = baseline;
        RecoveryGuidance = string.IsNullOrWhiteSpace(recoveryGuidance) ? null : recoveryGuidance!.Trim();
        WasEnableInvoked = wasEnableInvoked;
        WasDisableInvoked = wasDisableInvoked;
        ObservedTraceEnabled = observedTraceEnabled;
    }

    public TraceControlOperationStatus Status { get; }
    public TraceControlPhase Phase { get; }
    public string Message { get; }
    public TraceTargetPin? Target { get; }
    public TraceBaselineInfo? Baseline { get; }
    public string? RecoveryGuidance { get; }
    public bool WasEnableInvoked { get; }
    public bool WasDisableInvoked { get; }
    public bool? ObservedTraceEnabled { get; }

    public bool IsSuccess =>
        Status == TraceControlOperationStatus.Started ||
        Status == TraceControlOperationStatus.Stopped ||
        Status == TraceControlOperationStatus.SessionAlreadyGone ||
        Status == TraceControlOperationStatus.StatusConfirmed ||
        Status == TraceControlOperationStatus.Cleared;

    public static string BuildRecoveryGuidance(TraceTargetPin target)
    {
        if (target is null)
        {
            return "Verify the session trace state in Oracle and ask a DBA to call DBMS_MONITOR.SESSION_TRACE_DISABLE if still enabled. Client-side time limits do not survive a client crash, forced exit, or lost connection.";
        }

        string sidText = target.Sid > 0 ? target.Sid.ToString(CultureInfo.InvariantCulture) : "<SID>";
        string serialText = target.SerialNumber > 0 ? target.SerialNumber.ToString(CultureInfo.InvariantCulture) : "<SERIAL#>";
        return "Verify V$SESSION.SQL_TRACE on " + target.Identity.DisplayText +
               " for SID " + sidText + ", SERIAL# " + serialText +
               ". If still enabled and safe to stop, ask a DBA to run: " +
               "EXEC DBMS_MONITOR.SESSION_TRACE_DISABLE(session_id => " + sidText +
               ", serial_num => " + serialText + "); " +
               "Client-side time limits do not survive a client crash, forced exit, or lost connection.";
    }
}

public sealed class TraceControlStateSnapshot
{
    public TraceControlStateSnapshot(
        TraceControlPhase phase,
        string statusText,
        string? recoveryGuidance,
        TraceTargetPin? target,
        TraceStartOptions? options,
        TraceBaselineInfo? baseline,
        bool canAttemptStop,
        bool canCheckStatus,
        bool canClearWarning,
        bool isError,
        bool isPending,
        DateTimeOffset? autoStopDeadlineUtc)
    {
        Phase = phase;
        StatusText = statusText ?? string.Empty;
        RecoveryGuidance = string.IsNullOrWhiteSpace(recoveryGuidance) ? null : recoveryGuidance!.Trim();
        Target = target;
        Options = options;
        Baseline = baseline;
        CanAttemptStop = canAttemptStop;
        CanCheckStatus = canCheckStatus;
        CanClearWarning = canClearWarning;
        IsError = isError;
        IsPending = isPending;
        AutoStopDeadlineUtc = autoStopDeadlineUtc;
    }

    public TraceControlPhase Phase { get; }
    public string StatusText { get; }
    public string? RecoveryGuidance { get; }
    public TraceTargetPin? Target { get; }
    public TraceStartOptions? Options { get; }
    public TraceBaselineInfo? Baseline { get; }
    public bool CanAttemptStop { get; }
    public bool CanCheckStatus { get; }
    public bool CanClearWarning { get; }
    public bool IsError { get; }
    public bool IsPending { get; }
    public DateTimeOffset? AutoStopDeadlineUtc { get; }

    public bool IsActive =>
        Phase == TraceControlPhase.Starting ||
        Phase == TraceControlPhase.Tracing ||
        Phase == TraceControlPhase.Stopping;

    public bool IsTransitioning =>
        Phase == TraceControlPhase.Starting ||
        Phase == TraceControlPhase.Stopping;

    public static TraceControlStateSnapshot Idle(string? statusText = null, TraceBaselineInfo? retainedBaseline = null) =>
        new(
            TraceControlPhase.Idle,
            string.IsNullOrWhiteSpace(statusText)
                ? "No active live trace. Select a dedicated user session to start tracing."
                : statusText!.Trim(),
            null,
            null,
            null,
            retainedBaseline,
            canAttemptStop: false,
            canCheckStatus: false,
            canClearWarning: false,
            isError: false,
            isPending: false,
            autoStopDeadlineUtc: null);
}

public sealed class SessionTraceStateObservation
{
    public SessionTraceStateObservation(
        long sequence,
        TraceTargetPin target,
        bool isTraceEnabled)
    {
        Sequence = sequence;
        Target = target ?? throw new ArgumentNullException(nameof(target));
        IsTraceEnabled = isTraceEnabled;
    }

    public long Sequence { get; }
    public TraceTargetPin Target { get; }
    public bool IsTraceEnabled { get; }
    public string SqlTraceDisplay => IsTraceEnabled ? "Enabled" : "Disabled";
}

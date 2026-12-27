namespace OracleTracer.Paths;

public enum TracePathResolutionStatus
{
    NoSessionSelected = 0,
    ServerModeUnknown = 1,
    NonDedicatedSession = 2,
    MissingProcessTracePath = 3,
    InvalidSourcePath = 4,
    UntrustedUncRejected = 5,
    NotConfigured = 6,
    MappingRequired = 7,
    AmbiguousMapping = 8,
    PathBoundaryViolation = 9,
    Resolved = 10,
    NotYetCreated = 11,
    Missing = 12,
    AccessDenied = 13,
    Unavailable = 14,
    Canceled = 15
}

public sealed class TracePathResolutionResult
{
    private TracePathResolutionResult(
        TracePathResolutionStatus status,
        TraceServerMode serverMode,
        string originalPath,
        string? resolvedPath,
        TracePathMapping? matchedMapping,
        bool usedDirectAccess,
        long? fileSizeBytes,
        string message)
    {
        Status = status;
        ServerMode = serverMode;
        OriginalPath = originalPath;
        ResolvedPath = resolvedPath;
        MatchedMapping = matchedMapping;
        UsedDirectAccess = usedDirectAccess;
        FileSizeBytes = fileSizeBytes;
        Message = message;
    }

    public TracePathResolutionStatus Status { get; }
    public TraceServerMode ServerMode { get; }
    public string OriginalPath { get; }
    public string? ResolvedPath { get; }
    public TracePathMapping? MatchedMapping { get; }
    public bool UsedDirectAccess { get; }
    public long? FileSizeBytes { get; }
    public string Message { get; }

    public bool IsAccessible => Status == TracePathResolutionStatus.Resolved;

    public bool CanRetry =>
        Status == TracePathResolutionStatus.Resolved ||
        Status == TracePathResolutionStatus.NotYetCreated ||
        Status == TracePathResolutionStatus.Missing ||
        Status == TracePathResolutionStatus.AccessDenied ||
        Status == TracePathResolutionStatus.Unavailable ||
        Status == TracePathResolutionStatus.Canceled;

    public static TracePathResolutionResult NoSessionSelected() =>
        new(
            TracePathResolutionStatus.NoSessionSelected,
            TraceServerMode.Unknown,
            string.Empty,
            null,
            null,
            false,
            null,
            "Select a dedicated session to resolve its trace file path.");

    public static TracePathResolutionResult ServerModeUnknown(string originalPath) =>
        new(
            TracePathResolutionStatus.ServerModeUnknown,
            TraceServerMode.Unknown,
            originalPath,
            null,
            null,
            false,
            null,
            "Session server mode is unknown (V$SESSION.SERVER unavailable or unrecognized). Trace path was not probed.");

    public static TracePathResolutionResult NonDedicatedSession(TraceServerMode serverMode, string originalPath) =>
        new(
            TracePathResolutionStatus.NonDedicatedSession,
            serverMode,
            originalPath,
            null,
            null,
            false,
            null,
            "Server mode is " + serverMode + ". Trace file resolution supports dedicated Oracle sessions only.");

    public static TracePathResolutionResult MissingProcessTracePath() =>
        new(
            TracePathResolutionStatus.MissingProcessTracePath,
            TraceServerMode.Dedicated,
            string.Empty,
            null,
            null,
            false,
            null,
            "No process trace path is available (V$PROCESS row or TRACEFILE is missing).");

    public static TracePathResolutionResult InvalidSourcePath(TraceServerMode serverMode, string originalPath, string message) =>
        new(
            TracePathResolutionStatus.InvalidSourcePath,
            serverMode,
            originalPath,
            null,
            null,
            false,
            null,
            message);

    public static TracePathResolutionResult UntrustedUncRejected(string originalPath) =>
        new(
            TracePathResolutionStatus.UntrustedUncRejected,
            TraceServerMode.Dedicated,
            originalPath,
            null,
            null,
            false,
            null,
            "Untrusted UNC trace path was not probed automatically. Choose Path mapping and click Configure to add an explicit mapping if this share is trusted.");

    public static TracePathResolutionResult NotConfigured(string originalPath) =>
        new(
            TracePathResolutionStatus.NotConfigured,
            TraceServerMode.Dedicated,
            originalPath,
            null,
            null,
            false,
            null,
            "Trace access is not selected for this connection. Choose Local access or Path mapping for this local Windows trace path.");

    public static TracePathResolutionResult MappingRequired(string originalPath, string message) =>
        new(
            TracePathResolutionStatus.MappingRequired,
            TraceServerMode.Dedicated,
            originalPath,
            null,
            null,
            false,
            null,
            message);

    public static TracePathResolutionResult AmbiguousMapping(string originalPath) =>
        new(
            TracePathResolutionStatus.AmbiguousMapping,
            TraceServerMode.Dedicated,
            originalPath,
            null,
            null,
            false,
            null,
            "Multiple configured mappings matched this trace path with different targets. Remove conflicting mappings.");

    public static TracePathResolutionResult PathBoundaryViolation(
        string originalPath,
        TracePathMapping? matchedMapping,
        string message) =>
        new(
            TracePathResolutionStatus.PathBoundaryViolation,
            TraceServerMode.Dedicated,
            originalPath,
            null,
            matchedMapping,
            false,
            null,
            message);

    public static TracePathResolutionResult Canceled(
        TraceServerMode serverMode,
        string originalPath,
        string? resolvedPath,
        TracePathMapping? matchedMapping,
        bool usedDirectAccess) =>
        new(
            TracePathResolutionStatus.Canceled,
            serverMode,
            originalPath,
            resolvedPath,
            matchedMapping,
            usedDirectAccess,
            null,
            "Trace file check was canceled. Use Retry to check again.");

    public static TracePathResolutionResult FromProbe(
        TraceServerMode serverMode,
        string originalPath,
        string resolvedPath,
        TracePathMapping? matchedMapping,
        bool usedDirectAccess,
        TraceFileProbeResult probeResult)
    {
        TracePathResolutionStatus status = probeResult.Status switch
        {
            TraceFileProbeStatus.Accessible => TracePathResolutionStatus.Resolved,
            TraceFileProbeStatus.NotYetCreated => TracePathResolutionStatus.NotYetCreated,
            TraceFileProbeStatus.Missing => TracePathResolutionStatus.Missing,
            TraceFileProbeStatus.AccessDenied => TracePathResolutionStatus.AccessDenied,
            TraceFileProbeStatus.NotAFile => TracePathResolutionStatus.InvalidSourcePath,
            TraceFileProbeStatus.InvalidPath => TracePathResolutionStatus.PathBoundaryViolation,
            _ => TracePathResolutionStatus.Unavailable
        };

        return new TracePathResolutionResult(
            status,
            serverMode,
            originalPath,
            resolvedPath,
            matchedMapping,
            usedDirectAccess,
            probeResult.FileSizeBytes,
            probeResult.Message);
    }
}

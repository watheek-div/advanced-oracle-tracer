using System;

namespace OracleTracer.Paths;

public enum TraceFileProbeStatus
{
    Accessible = 0,
    NotYetCreated = 1,
    Missing = 2,
    AccessDenied = 3,
    NotAFile = 4,
    Unavailable = 5,
    InvalidPath = 6
}

public sealed class TraceFileProbeResult
{
    private TraceFileProbeResult(
        TraceFileProbeStatus status,
        string message,
        long? fileSizeBytes)
    {
        Status = status;
        Message = message;
        FileSizeBytes = fileSizeBytes;
    }

    public TraceFileProbeStatus Status { get; }
    public string Message { get; }
    public long? FileSizeBytes { get; }

    public static TraceFileProbeResult Accessible(long? fileSizeBytes) =>
        new(TraceFileProbeStatus.Accessible, "Trace file is accessible (read-only check passed).", fileSizeBytes);

    public static TraceFileProbeResult NotYetCreated(string? message = null) =>
        new(
            TraceFileProbeStatus.NotYetCreated,
            string.IsNullOrWhiteSpace(message)
                ? "Trace file does not exist yet (or was removed), though its directory is accessible. Use Retry after Oracle writes trace output."
                : message!.Trim(),
            null);

    public static TraceFileProbeResult Missing(string? message = null) =>
        new(
            TraceFileProbeStatus.Missing,
            string.IsNullOrWhiteSpace(message)
                ? "Trace file directory was not found. Verify the mapping target path and try Retry."
                : message!.Trim(),
            null);

    public static TraceFileProbeResult AccessDenied(string? message = null) =>
        new(
            TraceFileProbeStatus.AccessDenied,
            string.IsNullOrWhiteSpace(message)
                ? "Access denied while checking the trace file path (read-only). Verify directory and file permissions, then try Retry."
                : message!.Trim(),
            null);

    public static TraceFileProbeResult NotAFile(string? message = null) =>
        new(
            TraceFileProbeStatus.NotAFile,
            string.IsNullOrWhiteSpace(message)
                ? "The resolved path points to a directory rather than a trace file."
                : message!.Trim(),
            null);

    public static TraceFileProbeResult Unavailable(string? message = null) =>
        new(
            TraceFileProbeStatus.Unavailable,
            string.IsNullOrWhiteSpace(message)
                ? "The trace file path is currently unavailable. Verify share connectivity and try Retry."
                : message!.Trim(),
            null);

    public static TraceFileProbeResult InvalidPath(string message) =>
        new(
            TraceFileProbeStatus.InvalidPath,
            string.IsNullOrWhiteSpace(message)
                ? "The resolved trace file path is not valid."
                : message.Trim(),
            null);
}

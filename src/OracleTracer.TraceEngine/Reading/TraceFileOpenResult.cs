using System;

namespace OracleTracer.Reading;

public enum TraceFileOpenStatus
{
    Opened = 0,
    FileNotYetCreated = 1,
    Missing = 2,
    AccessDenied = 3,
    NotAFile = 4,
    InvalidPath = 5,
    TransientError = 6,
    Unavailable = 7
}

public sealed class TraceFileOpenResult
{
    private TraceFileOpenResult(
        TraceFileOpenStatus status,
        ITraceFileHandle? handle,
        string message)
    {
        Status = status;
        Handle = handle;
        Message = message;
    }

    public TraceFileOpenStatus Status { get; }

    public ITraceFileHandle? Handle { get; }

    public string Message { get; }

    public static TraceFileOpenResult Opened(ITraceFileHandle handle)
    {
        if (handle is null)
        {
            throw new ArgumentNullException(nameof(handle));
        }

        return new TraceFileOpenResult(
            TraceFileOpenStatus.Opened,
            handle,
            "Trace file opened for read-only access.");
    }

    public static TraceFileOpenResult FileNotYetCreated(string? message = null) =>
        new(
            TraceFileOpenStatus.FileNotYetCreated,
            null,
            Normalize(message, "Trace file does not exist yet in the accessible directory."));

    public static TraceFileOpenResult Missing(string? message = null) =>
        new(
            TraceFileOpenStatus.Missing,
            null,
            Normalize(message, "Trace file or directory was not found."));

    public static TraceFileOpenResult AccessDenied(string? message = null) =>
        new(
            TraceFileOpenStatus.AccessDenied,
            null,
            Normalize(message, "Access denied while opening the trace file for read-only access."));

    public static TraceFileOpenResult NotAFile(string? message = null) =>
        new(
            TraceFileOpenStatus.NotAFile,
            null,
            Normalize(message, "The resolved path points to a directory rather than a trace file."));

    public static TraceFileOpenResult InvalidPath(string message) =>
        new(
            TraceFileOpenStatus.InvalidPath,
            null,
            Normalize(message, "The resolved trace file path is not valid."));

    public static TraceFileOpenResult TransientError(string? message = null) =>
        new(
            TraceFileOpenStatus.TransientError,
            null,
            Normalize(message, "A transient network or sharing error occurred while accessing the trace file."));

    public static TraceFileOpenResult Unavailable(string? message = null) =>
        new(
            TraceFileOpenStatus.Unavailable,
            null,
            Normalize(message, "Could not open the trace file due to an I/O error."));

    private static string Normalize(string? message, string fallback) =>
        string.IsNullOrWhiteSpace(message) ? fallback : message!.Trim();
}

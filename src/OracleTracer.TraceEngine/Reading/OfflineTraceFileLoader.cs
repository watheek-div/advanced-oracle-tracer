using System;
using System.Collections.Generic;
using System.IO;
using System.Security;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using OracleTracer.Parsing;

namespace OracleTracer.Reading;

public enum OfflineTraceLoadStatus
{
    Completed = 0,
    Canceled = 1,
    Missing = 2,
    AccessDenied = 3,
    NotAFile = 4,
    InvalidPath = 5,
    Unavailable = 6
}

public sealed class OfflineTraceProgress
{
    public OfflineTraceProgress(
        long bytesRead,
        long? totalBytes,
        int eventsParsed,
        int truncatedEventCount)
    {
        BytesRead = bytesRead;
        TotalBytes = totalBytes;
        EventsParsed = eventsParsed;
        TruncatedEventCount = truncatedEventCount;
    }

    public long BytesRead { get; }

    public long? TotalBytes { get; }

    public int EventsParsed { get; }

    public int TruncatedEventCount { get; }
}

public sealed class OfflineTraceLoadResult
{
    internal OfflineTraceLoadResult(
        OfflineTraceLoadStatus status,
        string message,
        long bytesRead,
        long? totalBytes,
        int eventCount,
        int truncatedEventCount,
        bool containsNullBytes)
    {
        Status = status;
        Message = message;
        BytesRead = bytesRead;
        TotalBytes = totalBytes;
        EventCount = eventCount;
        TruncatedEventCount = truncatedEventCount;
        ContainsNullBytes = containsNullBytes;
    }

    public OfflineTraceLoadStatus Status { get; }

    public string Message { get; }

    public long BytesRead { get; }

    public long? TotalBytes { get; }

    public int EventCount { get; }

    public int TruncatedEventCount { get; }

    public bool ContainsNullBytes { get; }

    public bool IsEmptyFile =>
        Status == OfflineTraceLoadStatus.Completed && BytesRead == 0 && EventCount == 0;

    public bool HasNoRecognizedRecords =>
        Status == OfflineTraceLoadStatus.Completed && BytesRead > 0 && EventCount == 0;

    public bool IsError =>
        Status != OfflineTraceLoadStatus.Completed && Status != OfflineTraceLoadStatus.Canceled;

    public static OfflineTraceLoadResult Create(
        OfflineTraceLoadStatus status,
        string message,
        long bytesRead,
        long? totalBytes,
        int eventCount,
        int truncatedEventCount,
        bool containsNullBytes = false) =>
        new(
            status,
            message,
            bytesRead,
            totalBytes,
            eventCount,
            truncatedEventCount,
            containsNullBytes);
}

public sealed class OfflineTraceFileLoader
{
    public const int DefaultReadBufferSize = 32 * 1024;
    public const int MaxAllowedReadBufferSize = 1024 * 1024;

    private static readonly Encoding Utf8NoBom =
        new UTF8Encoding(encoderShouldEmitUTF8Identifier: false, throwOnInvalidBytes: false);

    private readonly ITraceFileSource _fileSource;
    private readonly int _readBufferSize;

    public OfflineTraceFileLoader(
        ITraceFileSource? fileSource = null,
        int readBufferSize = DefaultReadBufferSize)
    {
        if (readBufferSize < 1 || readBufferSize > MaxAllowedReadBufferSize)
        {
            throw new ArgumentOutOfRangeException(
                nameof(readBufferSize),
                "Read buffer size must be between 1 and " + MaxAllowedReadBufferSize + " bytes.");
        }

        _fileSource = fileSource ?? new FileSystemTraceFileSource();
        _readBufferSize = readBufferSize;
    }

    public Task<OfflineTraceLoadResult> LoadAsync(
        string filePath,
        Action<IReadOnlyList<TraceEvent>, OfflineTraceProgress>? onBatch = null,
        Action<OfflineTraceProgress>? onProgress = null,
        CancellationToken cancellationToken = default)
    {
        if (cancellationToken.IsCancellationRequested)
        {
            return Task.FromResult(OfflineTraceLoadResult.Create(
                OfflineTraceLoadStatus.Canceled,
                "Trace file loading was canceled.",
                0,
                null,
                0,
                0));
        }

        if (string.IsNullOrWhiteSpace(filePath))
        {
            return Task.FromResult(OfflineTraceLoadResult.Create(
                OfflineTraceLoadStatus.InvalidPath,
                "The selected trace file path is not valid.",
                0,
                null,
                0,
                0));
        }

        Task<OfflineTraceLoadResult> workTask = Task.Factory.StartNew(
            () => ExecuteLoad(filePath, onBatch, onProgress, cancellationToken),
            CancellationToken.None,
            TaskCreationOptions.LongRunning,
            TaskScheduler.Default);

        if (!cancellationToken.CanBeCanceled)
        {
            return workTask;
        }

        return WaitWithCancellationAsync(workTask, cancellationToken);
    }

    private static Task<OfflineTraceLoadResult> WaitWithCancellationAsync(
        Task<OfflineTraceLoadResult> workTask,
        CancellationToken cancellationToken)
    {
        var tcs = new TaskCompletionSource<OfflineTraceLoadResult>(
            TaskCreationOptions.RunContinuationsAsynchronously);

        CancellationTokenRegistration registration = cancellationToken.Register(
            static state =>
            {
                ((TaskCompletionSource<OfflineTraceLoadResult>)state!).TrySetResult(
                    OfflineTraceLoadResult.Create(
                        OfflineTraceLoadStatus.Canceled,
                        "Trace file loading was canceled.",
                        0,
                        null,
                        0,
                        0));
            },
            tcs);

        workTask.ContinueWith(
            static (completed, state) =>
            {
                var tuple = (Tuple<TaskCompletionSource<OfflineTraceLoadResult>, CancellationTokenRegistration>)state!;
                tuple.Item2.Dispose();
                if (completed.IsFaulted)
                {
                    _ = completed.Exception;
                    tuple.Item1.TrySetResult(
                        OfflineTraceLoadResult.Create(
                            OfflineTraceLoadStatus.Unavailable,
                            "Could not read the trace file due to an unexpected error.",
                            0,
                            null,
                            0,
                            0));
                }
                else if (completed.IsCanceled)
                {
                    tuple.Item1.TrySetResult(
                        OfflineTraceLoadResult.Create(
                            OfflineTraceLoadStatus.Canceled,
                            "Trace file loading was canceled.",
                            0,
                            null,
                            0,
                            0));
                }
                else
                {
                    tuple.Item1.TrySetResult(completed.Result);
                }
            },
            Tuple.Create(tcs, registration),
            CancellationToken.None,
            TaskContinuationOptions.ExecuteSynchronously,
            TaskScheduler.Default);

        return tcs.Task;
    }

    private OfflineTraceLoadResult ExecuteLoad(
        string filePath,
        Action<IReadOnlyList<TraceEvent>, OfflineTraceProgress>? onBatch,
        Action<OfflineTraceProgress>? onProgress,
        CancellationToken cancellationToken)
    {
        ITraceFileHandle? handle = null;
        long bytesRead = 0;
        long? totalBytes = null;
        int eventCount = 0;
        int truncatedEventCount = 0;
        bool containsNullBytes = false;

        try
        {
            if (cancellationToken.IsCancellationRequested)
            {
                return OfflineTraceLoadResult.Create(
                    OfflineTraceLoadStatus.Canceled,
                    "Trace file loading was canceled.",
                    0,
                    null,
                    0,
                    0);
            }

            TraceFileOpenResult openResult = _fileSource.OpenReadOnly(filePath, cancellationToken);
            if (openResult.Status == TraceFileOpenStatus.Opened && openResult.Handle is not null)
            {
                handle = openResult.Handle;
            }

            if (cancellationToken.IsCancellationRequested)
            {
                return OfflineTraceLoadResult.Create(
                    OfflineTraceLoadStatus.Canceled,
                    "Trace file loading was canceled.",
                    0,
                    null,
                    0,
                    0);
            }

            if (handle is null)
            {
                return MapOpenFailure(openResult);
            }

            totalBytes = TryReadLength(handle);

            var parser = new TraceParser(includeUnknownEvents: false, retainEvents: false);
            Decoder decoder = Utf8NoBom.GetDecoder();
            byte[] buffer = new byte[_readBufferSize];
            char[] charBuffer = Array.Empty<char>();
            byte[] bomBuffer = new byte[3];
            int bomCount = 0;
            bool bomResolved = false;

            while (true)
            {
                if (cancellationToken.IsCancellationRequested)
                {
                    return OfflineTraceLoadResult.Create(
                        OfflineTraceLoadStatus.Canceled,
                        "Trace file loading was canceled.",
                        bytesRead,
                        totalBytes,
                        eventCount,
                        truncatedEventCount,
                        containsNullBytes);
                }

                int read = handle.ReadAt(bytesRead, buffer, 0, buffer.Length, cancellationToken);
                if (cancellationToken.IsCancellationRequested)
                {
                    return OfflineTraceLoadResult.Create(
                        OfflineTraceLoadStatus.Canceled,
                        "Trace file loading was canceled.",
                        bytesRead,
                        totalBytes,
                        eventCount,
                        truncatedEventCount,
                        containsNullBytes);
                }

                if (read <= 0)
                {
                    break;
                }

                if (!containsNullBytes && ContainsByte(buffer, 0, read, 0))
                {
                    containsNullBytes = true;
                }

                bytesRead += read;
                if (totalBytes.HasValue && bytesRead > totalBytes.Value)
                {
                    totalBytes = bytesRead;
                }

                int decodeOffset = 0;
                int decodeCount = read;

                if (!bomResolved)
                {
                    int needed = 3 - bomCount;
                    int copy = Math.Min(needed, decodeCount);
                    Buffer.BlockCopy(buffer, decodeOffset, bomBuffer, bomCount, copy);
                    bomCount += copy;
                    decodeOffset += copy;
                    decodeCount -= copy;

                    if (MatchesBomPrefix(bomBuffer, bomCount))
                    {
                        if (bomCount == 3)
                        {
                            bomResolved = true;
                            bomCount = 0;
                        }
                    }
                    else
                    {
                        bomResolved = true;
                        string prefixText = DecodeChunk(decoder, bomBuffer, 0, bomCount, flush: false, ref charBuffer);
                        bomCount = 0;
                        FeedChunk(
                            parser,
                            prefixText,
                            bytesRead,
                            totalBytes,
                            ref eventCount,
                            ref truncatedEventCount,
                            onBatch,
                            onProgress,
                            cancellationToken);
                    }
                }

                if (decodeCount > 0)
                {
                    string text = DecodeChunk(decoder, buffer, decodeOffset, decodeCount, flush: false, ref charBuffer);
                    FeedChunk(
                        parser,
                        text,
                        bytesRead,
                        totalBytes,
                        ref eventCount,
                        ref truncatedEventCount,
                        onBatch,
                        onProgress,
                        cancellationToken);
                }
                else
                {
                    ReportProgress(
                        new OfflineTraceProgress(bytesRead, totalBytes, eventCount, truncatedEventCount),
                        onProgress,
                        cancellationToken);
                }
            }

            if (cancellationToken.IsCancellationRequested)
            {
                return OfflineTraceLoadResult.Create(
                    OfflineTraceLoadStatus.Canceled,
                    "Trace file loading was canceled.",
                    bytesRead,
                    totalBytes,
                    eventCount,
                    truncatedEventCount,
                    containsNullBytes);
            }

            if (!bomResolved && bomCount > 0)
            {
                string trailingBomText = DecodeChunk(decoder, bomBuffer, 0, bomCount, flush: false, ref charBuffer);
                FeedChunk(
                    parser,
                    trailingBomText,
                    bytesRead,
                    totalBytes,
                    ref eventCount,
                    ref truncatedEventCount,
                    onBatch,
                    onProgress,
                    cancellationToken);
            }

            string flushedDecoderText = DecodeChunk(decoder, Array.Empty<byte>(), 0, 0, flush: true, ref charBuffer);
            if (flushedDecoderText.Length > 0)
            {
                FeedChunk(
                    parser,
                    flushedDecoderText,
                    bytesRead,
                    totalBytes,
                    ref eventCount,
                    ref truncatedEventCount,
                    onBatch,
                    onProgress,
                    cancellationToken);
            }

            if (cancellationToken.IsCancellationRequested)
            {
                return OfflineTraceLoadResult.Create(
                    OfflineTraceLoadStatus.Canceled,
                    "Trace file loading was canceled.",
                    bytesRead,
                    totalBytes,
                    eventCount,
                    truncatedEventCount,
                    containsNullBytes);
            }

            IReadOnlyList<TraceEvent> flushedEvents = parser.Flush();
            if (flushedEvents.Count > 0)
            {
                eventCount += flushedEvents.Count;
                truncatedEventCount += CountTruncated(flushedEvents);
                var progress = new OfflineTraceProgress(bytesRead, totalBytes, eventCount, truncatedEventCount);
                if (!cancellationToken.IsCancellationRequested)
                {
                    onBatch?.Invoke(flushedEvents, progress);
                }
            }
            else if (!cancellationToken.IsCancellationRequested)
            {
                onProgress?.Invoke(new OfflineTraceProgress(bytesRead, totalBytes, eventCount, truncatedEventCount));
            }

            if (cancellationToken.IsCancellationRequested)
            {
                return OfflineTraceLoadResult.Create(
                    OfflineTraceLoadStatus.Canceled,
                    "Trace file loading was canceled.",
                    bytesRead,
                    totalBytes,
                    eventCount,
                    truncatedEventCount,
                    containsNullBytes);
            }

            if (bytesRead == 0 && eventCount == 0)
            {
                return OfflineTraceLoadResult.Create(
                    OfflineTraceLoadStatus.Completed,
                    "File is empty. No trace events found.",
                    0,
                    totalBytes ?? 0,
                    0,
                    0,
                    containsNullBytes);
            }

            if (eventCount == 0)
            {
                string message = containsNullBytes
                    ? "No recognized Oracle trace records found. The file may contain binary or invalid text data."
                    : "No recognized Oracle trace records found in this file.";
                return OfflineTraceLoadResult.Create(
                    OfflineTraceLoadStatus.Completed,
                    message,
                    bytesRead,
                    totalBytes,
                    0,
                    0,
                    containsNullBytes);
            }

            string completedMessage = truncatedEventCount > 0
                ? "Loaded " + eventCount + " trace events (" + truncatedEventCount + " truncated)."
                : "Loaded " + eventCount + " trace events.";
            return OfflineTraceLoadResult.Create(
                OfflineTraceLoadStatus.Completed,
                completedMessage,
                bytesRead,
                totalBytes,
                eventCount,
                truncatedEventCount,
                containsNullBytes);
        }
        catch (OperationCanceledException)
        {
            return OfflineTraceLoadResult.Create(
                OfflineTraceLoadStatus.Canceled,
                "Trace file loading was canceled.",
                bytesRead,
                totalBytes,
                eventCount,
                truncatedEventCount,
                containsNullBytes);
        }
        catch (UnauthorizedAccessException)
        {
            return OfflineTraceLoadResult.Create(
                OfflineTraceLoadStatus.AccessDenied,
                "Access denied while reading the trace file.",
                bytesRead,
                totalBytes,
                eventCount,
                truncatedEventCount,
                containsNullBytes);
        }
        catch (SecurityException)
        {
            return OfflineTraceLoadResult.Create(
                OfflineTraceLoadStatus.AccessDenied,
                "Access denied while reading the trace file.",
                bytesRead,
                totalBytes,
                eventCount,
                truncatedEventCount,
                containsNullBytes);
        }
        catch (FileNotFoundException)
        {
            return OfflineTraceLoadResult.Create(
                OfflineTraceLoadStatus.Missing,
                "Trace file was not found.",
                bytesRead,
                totalBytes,
                eventCount,
                truncatedEventCount,
                containsNullBytes);
        }
        catch (DirectoryNotFoundException)
        {
            return OfflineTraceLoadResult.Create(
                OfflineTraceLoadStatus.Missing,
                "Trace file was not found.",
                bytesRead,
                totalBytes,
                eventCount,
                truncatedEventCount,
                containsNullBytes);
        }
        catch (IOException ex)
        {
            TraceFileOpenResult mapped = FileSystemTraceFileSource.MapIoException(filePath, ex, checkParentOnNotFound: false);
            return MapOpenFailure(mapped, bytesRead, totalBytes, eventCount, truncatedEventCount, containsNullBytes);
        }
        catch (Exception)
        {
            return OfflineTraceLoadResult.Create(
                OfflineTraceLoadStatus.Unavailable,
                "Could not read the trace file due to an unexpected error.",
                bytesRead,
                totalBytes,
                eventCount,
                truncatedEventCount,
                containsNullBytes);
        }
        finally
        {
            DisposeSafely(handle);
        }
    }

    private static void FeedChunk(
        TraceParser parser,
        string text,
        long bytesRead,
        long? totalBytes,
        ref int eventCount,
        ref int truncatedEventCount,
        Action<IReadOnlyList<TraceEvent>, OfflineTraceProgress>? onBatch,
        Action<OfflineTraceProgress>? onProgress,
        CancellationToken cancellationToken)
    {
        if (text.Length == 0 || cancellationToken.IsCancellationRequested)
        {
            ReportProgress(
                new OfflineTraceProgress(bytesRead, totalBytes, eventCount, truncatedEventCount),
                onProgress,
                cancellationToken);
            return;
        }

        IReadOnlyList<TraceEvent> events = parser.Feed(text);
        if (events.Count > 0)
        {
            eventCount += events.Count;
            truncatedEventCount += CountTruncated(events);
            if (!cancellationToken.IsCancellationRequested)
            {
                onBatch?.Invoke(
                    events,
                    new OfflineTraceProgress(bytesRead, totalBytes, eventCount, truncatedEventCount));
            }
        }
        else
        {
            ReportProgress(
                new OfflineTraceProgress(bytesRead, totalBytes, eventCount, truncatedEventCount),
                onProgress,
                cancellationToken);
        }
    }

    private static void ReportProgress(
        OfflineTraceProgress progress,
        Action<OfflineTraceProgress>? onProgress,
        CancellationToken cancellationToken)
    {
        if (!cancellationToken.IsCancellationRequested)
        {
            onProgress?.Invoke(progress);
        }
    }

    private static string DecodeChunk(
        Decoder decoder,
        byte[] bytes,
        int offset,
        int count,
        bool flush,
        ref char[] charBuffer)
    {
        int charCount = decoder.GetCharCount(bytes, offset, count, flush);
        if (charCount == 0)
        {
            return string.Empty;
        }

        if (charBuffer.Length < charCount)
        {
            charBuffer = new char[charCount];
        }

        int written = decoder.GetChars(bytes, offset, count, charBuffer, 0, flush);
        return written == 0 ? string.Empty : new string(charBuffer, 0, written);
    }

    private static bool MatchesBomPrefix(byte[] bomBuffer, int count)
    {
        if (count >= 1 && bomBuffer[0] != 0xEF)
        {
            return false;
        }

        if (count >= 2 && bomBuffer[1] != 0xBB)
        {
            return false;
        }

        if (count >= 3 && bomBuffer[2] != 0xBF)
        {
            return false;
        }

        return true;
    }

    private static bool ContainsByte(byte[] buffer, int offset, int count, byte target)
    {
        int end = offset + count;
        for (int i = offset; i < end; i++)
        {
            if (buffer[i] == target)
            {
                return true;
            }
        }

        return false;
    }

    private static int CountTruncated(IReadOnlyList<TraceEvent> events)
    {
        int count = 0;
        for (int i = 0; i < events.Count; i++)
        {
            if (events[i].IsTruncated)
            {
                count++;
            }
        }

        return count;
    }

    private static long? TryReadLength(ITraceFileHandle handle)
    {
        try
        {
            long length = handle.Length;
            return length >= 0 ? length : (long?)null;
        }
        catch (Exception)
        {
            return null;
        }
    }

    private static OfflineTraceLoadResult MapOpenFailure(
        TraceFileOpenResult openResult,
        long bytesRead = 0,
        long? totalBytes = null,
        int eventCount = 0,
        int truncatedEventCount = 0,
        bool containsNullBytes = false)
    {
        return openResult.Status switch
        {
            TraceFileOpenStatus.FileNotYetCreated or TraceFileOpenStatus.Missing =>
                OfflineTraceLoadResult.Create(
                    OfflineTraceLoadStatus.Missing,
                    "Trace file was not found.",
                    bytesRead,
                    totalBytes,
                    eventCount,
                    truncatedEventCount,
                    containsNullBytes),
            TraceFileOpenStatus.AccessDenied =>
                OfflineTraceLoadResult.Create(
                    OfflineTraceLoadStatus.AccessDenied,
                    "Access denied while opening the trace file for read-only access.",
                    bytesRead,
                    totalBytes,
                    eventCount,
                    truncatedEventCount,
                    containsNullBytes),
            TraceFileOpenStatus.NotAFile =>
                OfflineTraceLoadResult.Create(
                    OfflineTraceLoadStatus.NotAFile,
                    "The selected path points to a directory rather than a trace file.",
                    bytesRead,
                    totalBytes,
                    eventCount,
                    truncatedEventCount,
                    containsNullBytes),
            TraceFileOpenStatus.InvalidPath =>
                OfflineTraceLoadResult.Create(
                    OfflineTraceLoadStatus.InvalidPath,
                    openResult.Message,
                    bytesRead,
                    totalBytes,
                    eventCount,
                    truncatedEventCount,
                    containsNullBytes),
            TraceFileOpenStatus.TransientError =>
                OfflineTraceLoadResult.Create(
                    OfflineTraceLoadStatus.Unavailable,
                    openResult.Message,
                    bytesRead,
                    totalBytes,
                    eventCount,
                    truncatedEventCount,
                    containsNullBytes),
            _ =>
                OfflineTraceLoadResult.Create(
                    OfflineTraceLoadStatus.Unavailable,
                    "Could not read the trace file due to an I/O error.",
                    bytesRead,
                    totalBytes,
                    eventCount,
                    truncatedEventCount,
                    containsNullBytes)
        };
    }

    private static void DisposeSafely(ITraceFileHandle? handle)
    {
        if (handle is null)
        {
            return;
        }

        try
        {
            handle.Dispose();
        }
        catch (Exception)
        {
        }
    }
}

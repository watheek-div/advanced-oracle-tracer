using System;
using System.IO;
using System.Security;
using System.Security.Cryptography;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using OracleTracer.Paths;
using OracleTracer.Tracing;

namespace OracleTracer.Reading;

public sealed class IncrementalTraceReader : IDisposable
{
    private const int PrefixFingerprintMaxBytes = 256;
    private const int TailAnchorBytes = 64;
    private const int BaselineShrinkRetryCount = 2;

    private readonly object _gate = new();
    private readonly string _canonicalPath;
    private readonly TraceFileReaderOptions _options;
    private readonly ITraceFileSource _fileSource;
    private readonly Decoder _decoder;
    private readonly bool _stripLeadingBomEnabled;
    private readonly string? _pathValidationError;

    private TraceReaderState _state;
    private long _initialOffset;
    private long _offset;
    private bool _hasBoundFile;
    private TraceFileIdentity? _boundIdentity;
    private int _prefixLength;
    private byte[]? _prefixHash;
    private long _anchorOffset;
    private int _anchorLength;
    private byte[]? _anchorHash;
    private bool _checkLeadingUtf8Bom;
    private StreamingSha256? _intervalHasher;
    private byte[]? _finalIntervalHash;
    private bool _wasNeverCreated;
    private bool _hasDiscontinuity;
    private string? _discontinuityReason;
    private PendingOperation? _inFlight;

    public IncrementalTraceReader(
        string resolvedPath,
        TraceFileReaderOptions? options = null,
        ITraceFileSource? fileSource = null)
    {
        if (resolvedPath is null)
        {
            throw new ArgumentNullException(nameof(resolvedPath));
        }

        _options = options ?? TraceFileReaderOptions.Default;
        _fileSource = fileSource ?? new FileSystemTraceFileSource();
        _decoder = _options.Encoding.GetDecoder();
        _stripLeadingBomEnabled = _options.StripLeadingUtf8Bom && _options.Encoding.CodePage == 65001;

        if (TracePathValidator.TryParseWindowsFilePath(
                resolvedPath,
                out NormalizedTracePath? parsedPath,
                out string? validationError))
        {
            _canonicalPath = parsedPath!.CanonicalPath;
            _pathValidationError = null;
            _state = TraceReaderState.Uninitialized;
        }
        else
        {
            _canonicalPath = resolvedPath.Trim();
            _pathValidationError = validationError ?? "The resolved trace file path is not valid.";
            _state = TraceReaderState.InvalidPath;
        }
    }

    public string ResolvedPath => _canonicalPath;

    public TraceReaderState State
    {
        get
        {
            lock (_gate)
            {
                return _state;
            }
        }
    }

    public long InitialOffset
    {
        get
        {
            lock (_gate)
            {
                return _initialOffset;
            }
        }
    }

    public long CurrentOffset
    {
        get
        {
            lock (_gate)
            {
                return _offset;
            }
        }
    }

    public bool IsFinalized
    {
        get
        {
            lock (_gate)
            {
                return _state == TraceReaderState.Finalized;
            }
        }
    }

    public bool IsDisposed
    {
        get
        {
            lock (_gate)
            {
                return _state == TraceReaderState.Disposed;
            }
        }
    }

    public bool IsOperationInFlight
    {
        get
        {
            lock (_gate)
            {
                return _inFlight is not null;
            }
        }
    }

    public TraceFileIdentity? BoundIdentity
    {
        get
        {
            lock (_gate)
            {
                return _boundIdentity;
            }
        }
    }

    public Task WhenIdleAsync()
    {
        lock (_gate)
        {
            return _inFlight?.Completion ?? Task.CompletedTask;
        }
    }

    public TraceExportSourceMetadata CaptureExportMetadata(
        string? originalPath,
        bool fileWasAbsentAtBaseline,
        bool isComplete,
        string? incompleteReason = null,
        bool bindsMayBePresent = false)
    {
        lock (_gate)
        {
            bool finalized = _state == TraceReaderState.Finalized;
            bool discontinuity = _hasDiscontinuity ||
                                 _state == TraceReaderState.Truncated ||
                                 _state == TraceReaderState.Replaced ||
                                 _state == TraceReaderState.Missing;
            bool effectiveComplete = finalized && isComplete && !discontinuity;
            string? reason = _discontinuityReason ?? incompleteReason;
            if (!finalized && string.IsNullOrEmpty(reason))
            {
                reason = "Live trace capture was not cleanly finalized.";
            }

            TraceExportFileIdentity? exportIdentity = _boundIdentity.HasValue
                ? new TraceExportFileIdentity(
                    _boundIdentity.Value.VolumeSerialNumber,
                    _boundIdentity.Value.FileId,
                    _boundIdentity.Value.CreationTimeUtcTicks)
                : (TraceExportFileIdentity?)null;

            string displayName = Path.GetFileName(_canonicalPath);
            if (string.IsNullOrEmpty(displayName))
            {
                displayName = _canonicalPath;
            }

            byte[]? rangeHash = finalized ? _finalIntervalHash : null;

            return new TraceExportSourceMetadata(
                TraceExportSourceKind.LiveCapture,
                displayName,
                _canonicalPath,
                originalPath,
                startOffset: _initialOffset,
                endOffset: _offset,
                fileWasAbsent: fileWasAbsentAtBaseline,
                wasNeverCreated: _wasNeverCreated,
                hasBoundFile: _hasBoundFile,
                boundIdentity: exportIdentity,
                prefixLength: _prefixLength,
                prefixHash: _prefixHash,
                anchorOffset: _anchorOffset,
                anchorLength: _anchorLength,
                anchorHash: _anchorHash,
                rangeHash: rangeHash,
                isFinalized: finalized,
                isComplete: effectiveComplete,
                hasDiscontinuity: discontinuity,
                incompleteReason: reason,
                bindsMayBePresent: bindsMayBePresent);
        }
    }

    public Task<TraceReadResult> CaptureBaselineAsync(CancellationToken cancellationToken = default)
    {
        PendingOperation operation;
        lock (_gate)
        {
            if (cancellationToken.IsCancellationRequested)
            {
                return Task.FromResult(TraceReadResult.Simple(
                    TraceReadStatus.Canceled,
                    _offset,
                    _initialOffset,
                    "Baseline capture was canceled."));
            }

            if (_state == TraceReaderState.Disposed)
            {
                return Task.FromResult(TraceReadResult.Simple(
                    TraceReadStatus.Disposed,
                    _offset,
                    _initialOffset,
                    "The trace reader has been disposed."));
            }

            if (_state == TraceReaderState.InvalidPath)
            {
                return Task.FromResult(TraceReadResult.Simple(
                    TraceReadStatus.InvalidPath,
                    _offset,
                    _initialOffset,
                    _pathValidationError ?? "The resolved trace file path is not valid."));
            }

            if (_inFlight is not null)
            {
                return Task.FromResult(TraceReadResult.Simple(
                    TraceReadStatus.Busy,
                    _offset,
                    _initialOffset,
                    "Another trace file read operation is already in progress."));
            }

            if (_state != TraceReaderState.Uninitialized)
            {
                return Task.FromResult(TraceReadResult.Simple(
                    TraceReadStatus.AlreadyInitialized,
                    _offset,
                    _initialOffset,
                    "Baseline offset has already been recorded for this reader."));
            }

            operation = new PendingOperation();
            _inFlight = operation;
        }

        Task<TraceReadResult> workTask = Task.Factory.StartNew(
            () => ExecuteBaseline(operation, cancellationToken),
            CancellationToken.None,
            TaskCreationOptions.LongRunning,
            TaskScheduler.Default);
        operation.Completion = workTask;

        return WaitWithCancellationAsync(operation, workTask, cancellationToken, "Baseline capture was canceled.");
    }

    public Task<TraceReadResult> ReadOnceAsync(CancellationToken cancellationToken = default)
    {
        PendingOperation operation;
        ReadSnapshot snapshot;
        lock (_gate)
        {
            if (cancellationToken.IsCancellationRequested)
            {
                return Task.FromResult(TraceReadResult.Simple(
                    TraceReadStatus.Canceled,
                    _offset,
                    _initialOffset,
                    "Trace file read was canceled."));
            }

            TraceReadResult? terminal = CheckReadStateLocked();
            if (terminal is not null)
            {
                return Task.FromResult(terminal);
            }

            if (_inFlight is not null)
            {
                return Task.FromResult(TraceReadResult.Simple(
                    TraceReadStatus.Busy,
                    _offset,
                    _initialOffset,
                    "Another trace file read operation is already in progress."));
            }

            snapshot = new ReadSnapshot(
                _hasBoundFile,
                _boundIdentity,
                _offset,
                _initialOffset,
                _prefixLength,
                _prefixHash,
                _anchorOffset,
                _anchorLength,
                _anchorHash);

            operation = new PendingOperation();
            _inFlight = operation;
        }

        Task<TraceReadResult> workTask = Task.Factory.StartNew(
            () => ExecuteReadOnce(operation, snapshot, cancellationToken),
            CancellationToken.None,
            TaskCreationOptions.LongRunning,
            TaskScheduler.Default);
        operation.Completion = workTask;

        return WaitWithCancellationAsync(operation, workTask, cancellationToken, "Trace file read was canceled.");
    }

    public Task<TraceReadResult> DrainAsync(CancellationToken cancellationToken = default) =>
        DrainCoreAsync(onText: null, cancellationToken);

    public Task<TraceReadResult> DrainAsync(Action<string> onText, CancellationToken cancellationToken = default)
    {
        if (onText is null)
        {
            throw new ArgumentNullException(nameof(onText));
        }

        return DrainCoreAsync(onText, cancellationToken);
    }

    public void Dispose()
    {
        PendingOperation? active;
        StreamingSha256? hasher;
        lock (_gate)
        {
            if (_state == TraceReaderState.Disposed)
            {
                return;
            }

            _state = TraceReaderState.Disposed;
            active = _inFlight;
            hasher = _intervalHasher;
            _intervalHasher = null;
        }

        hasher?.Dispose();
        active?.TryAbandon(out _);
    }

    private async Task<TraceReadResult> DrainCoreAsync(
        Action<string>? onText,
        CancellationToken cancellationToken)
    {
        if (cancellationToken.IsCancellationRequested)
        {
            return TraceReadResult.Simple(
                TraceReadStatus.Canceled,
                CurrentOffset,
                InitialOffset,
                "Final drain was canceled.");
        }

        StringBuilder? collected = onText is null ? new StringBuilder() : null;
        long totalBytes = 0;
        int transientRetries = 0;

        while (true)
        {
            TraceReadResult step = await ReadOnceAsync(cancellationToken).ConfigureAwait(false);
            switch (step.Status)
            {
                case TraceReadStatus.Data:
                    transientRetries = 0;
                    totalBytes += step.BytesRead;
                    if (step.HasText)
                    {
                        if (onText is not null)
                        {
                            onText(step.Text);
                        }
                        else
                        {
                            collected!.Append(step.Text);
                        }
                    }

                    continue;

                case TraceReadStatus.NoNewData:
                case TraceReadStatus.WaitingForFile:
                    return FinalizeAndFlush(
                        step.Status == TraceReadStatus.WaitingForFile,
                        onText,
                        collected,
                        totalBytes,
                        cancellationToken);

                case TraceReadStatus.TransientError:
                    if (transientRetries < _options.MaxTransientRetries)
                    {
                        transientRetries++;
                        if (_options.TransientRetryDelay > TimeSpan.Zero)
                        {
                            try
                            {
                                await Task.Delay(_options.TransientRetryDelay, cancellationToken).ConfigureAwait(false);
                            }
                            catch (OperationCanceledException)
                            {
                                return TraceReadResult.Simple(
                                    TraceReadStatus.Canceled,
                                    CurrentOffset,
                                    InitialOffset,
                                    "Final drain was canceled during retry wait.",
                                    collected?.ToString(),
                                    totalBytes);
                            }
                        }

                        continue;
                    }

                    return TraceReadResult.Simple(
                        TraceReadStatus.TransientError,
                        step.Offset,
                        step.InitialOffset,
                        step.Message,
                        collected?.ToString(),
                        totalBytes);

                default:
                    return TraceReadResult.Simple(
                        step.Status,
                        step.Offset,
                        step.InitialOffset,
                        step.Message,
                        collected?.ToString(),
                        totalBytes);
            }
        }
    }

    private TraceReadResult FinalizeAndFlush(
        bool fileNeverCreated,
        Action<string>? onText,
        StringBuilder? collected,
        long totalBytes,
        CancellationToken cancellationToken)
    {
        string flushedText = string.Empty;
        long offset;
        long initialOffset;

        lock (_gate)
        {
            offset = _offset;
            initialOffset = _initialOffset;

            if (cancellationToken.IsCancellationRequested)
            {
                return TraceReadResult.Simple(
                    TraceReadStatus.Canceled,
                    offset,
                    initialOffset,
                    "Final drain was canceled.",
                    collected?.ToString(),
                    totalBytes);
            }

            if (_state == TraceReaderState.Disposed)
            {
                return TraceReadResult.Simple(
                    TraceReadStatus.Disposed,
                    offset,
                    initialOffset,
                    "The trace reader has been disposed.",
                    collected?.ToString(),
                    totalBytes);
            }

            if (_state == TraceReaderState.Finalized)
            {
                return TraceReadResult.Simple(
                    TraceReadStatus.AlreadyFinalized,
                    offset,
                    initialOffset,
                    "Final drain has already been completed.",
                    collected?.ToString(),
                    totalBytes);
            }

            if (_state != TraceReaderState.Active && _state != TraceReaderState.WaitingForFile)
            {
                TraceReadResult? terminal = CheckReadStateLocked();
                return terminal ?? TraceReadResult.Simple(
                    TraceReadStatus.Unavailable,
                    offset,
                    initialOffset,
                    "Cannot finalize trace reader in its current state.",
                    collected?.ToString(),
                    totalBytes);
            }

            if (_inFlight is not null)
            {
                return TraceReadResult.Simple(
                    TraceReadStatus.Busy,
                    offset,
                    initialOffset,
                    "Another trace file read operation is already in progress.",
                    collected?.ToString(),
                    totalBytes);
            }

            if (!TryFlushDecoderLocked(out flushedText, out string? decodeError))
            {
                return TraceReadResult.Simple(
                    TraceReadStatus.Unavailable,
                    offset,
                    initialOffset,
                    decodeError ?? "Failed to flush remaining trace text.",
                    collected?.ToString(),
                    totalBytes);
            }

            _wasNeverCreated = fileNeverCreated && !_hasBoundFile && _initialOffset == 0 && _offset == 0;
            _finalIntervalHash = _intervalHasher is not null
                ? _intervalHasher.CompleteAndGetHash()
                : StreamingSha256.GetEmptyHash();
            _intervalHasher?.Dispose();
            _intervalHasher = null;
            _state = TraceReaderState.Finalized;
        }

        if (flushedText.Length > 0)
        {
            if (onText is not null)
            {
                onText(flushedText);
            }
            else
            {
                collected!.Append(flushedText);
            }
        }

        string message = fileNeverCreated
            ? "Final drain completed; trace file was never created."
            : "Final drain completed and decoder flushed.";
        return TraceReadResult.Completed(
            collected?.ToString() ?? string.Empty,
            totalBytes,
            offset,
            initialOffset,
            message);
    }

    private TraceReadResult? CheckReadStateLocked()
    {
        return _state switch
        {
            TraceReaderState.Disposed => TraceReadResult.Simple(
                TraceReadStatus.Disposed,
                _offset,
                _initialOffset,
                "The trace reader has been disposed."),
            TraceReaderState.Uninitialized => TraceReadResult.Simple(
                TraceReadStatus.NotInitialized,
                _offset,
                _initialOffset,
                "Capture the baseline offset before reading appended data."),
            TraceReaderState.Finalized => TraceReadResult.Simple(
                TraceReadStatus.AlreadyFinalized,
                _offset,
                _initialOffset,
                "Final drain has already been completed for this reader."),
            TraceReaderState.Truncated => TraceReadResult.Simple(
                TraceReadStatus.Truncated,
                _offset,
                _initialOffset,
                "Trace file was truncated or overwritten. Reading stopped to avoid mixing or duplicating events."),
            TraceReaderState.Replaced => TraceReadResult.Simple(
                TraceReadStatus.Replaced,
                _offset,
                _initialOffset,
                "Trace file was replaced by a different file. Reading stopped to avoid mixing files."),
            TraceReaderState.Missing => TraceReadResult.Simple(
                TraceReadStatus.Missing,
                _offset,
                _initialOffset,
                "Trace file is no longer present at the resolved path. Reading stopped."),
            TraceReaderState.InvalidPath => TraceReadResult.Simple(
                TraceReadStatus.InvalidPath,
                _offset,
                _initialOffset,
                _pathValidationError ?? "The resolved trace file path is not valid."),
            _ => null
        };
    }

    private TraceReadResult ExecuteBaseline(PendingOperation operation, CancellationToken cancellationToken)
    {
        ITraceFileHandle? handle = null;
        try
        {
            if (cancellationToken.IsCancellationRequested)
            {
                return TraceReadResult.Simple(
                    TraceReadStatus.Canceled,
                    0,
                    0,
                    "Baseline capture was canceled.");
            }

            TraceFileOpenResult openResult = OpenSafely(cancellationToken);
            if (openResult.Status == TraceFileOpenStatus.FileNotYetCreated)
            {
                return CommitOrCanceled(
                    operation,
                    () => CommitWaitingBaselineLocked(),
                    "Baseline capture was canceled.");
            }

            if (openResult.Status != TraceFileOpenStatus.Opened || openResult.Handle is null)
            {
                return MapOpenFailure(openResult, 0, 0, hasBoundFile: false);
            }

            handle = openResult.Handle;
            if (!TrySnapshotBaseline(
                    handle,
                    cancellationToken,
                    out long baselineLength,
                    out TraceFileIdentity? identity,
                    out int prefixLength,
                    out byte[]? prefixHash,
                    out long anchorOffset,
                    out int anchorLength,
                    out byte[]? anchorHash,
                    out TraceReadResult? errorResult))
            {
                return errorResult!;
            }

            if (cancellationToken.IsCancellationRequested)
            {
                return TraceReadResult.Simple(
                    TraceReadStatus.Canceled,
                    0,
                    0,
                    "Baseline capture was canceled.");
            }

            return CommitOrCanceled(
                operation,
                () => CommitActiveBaselineLocked(
                    baselineLength,
                    identity,
                    prefixLength,
                    prefixHash,
                    anchorOffset,
                    anchorLength,
                    anchorHash),
                "Baseline capture was canceled.");
        }
        catch (OperationCanceledException)
        {
            return TraceReadResult.Simple(
                TraceReadStatus.Canceled,
                0,
                0,
                "Baseline capture was canceled.");
        }
        catch (Exception ex)
        {
            return MapRuntimeException(ex, 0, 0);
        }
        finally
        {
            DisposeHandleSafely(handle);
            ClearInFlight(operation);
        }
    }

    private bool TrySnapshotBaseline(
        ITraceFileHandle handle,
        CancellationToken cancellationToken,
        out long baselineLength,
        out TraceFileIdentity? identity,
        out int prefixLength,
        out byte[]? prefixHash,
        out long anchorOffset,
        out int anchorLength,
        out byte[]? anchorHash,
        out TraceReadResult? errorResult)
    {
        baselineLength = 0;
        identity = null;
        prefixLength = 0;
        prefixHash = null;
        anchorOffset = 0;
        anchorLength = 0;
        anchorHash = null;
        errorResult = null;

        for (int attempt = 0; attempt <= BaselineShrinkRetryCount; attempt++)
        {
            cancellationToken.ThrowIfCancellationRequested();

            long length = handle.Length;
            if (length < 0)
            {
                errorResult = TraceReadResult.Simple(
                    TraceReadStatus.Unavailable,
                    0,
                    0,
                    "Trace file reported an invalid length.");
                return false;
            }

            identity = handle.Identity;
            prefixLength = 0;
            prefixHash = null;
            anchorOffset = 0;
            anchorLength = 0;
            anchorHash = null;

            if (_options.VerifyFingerprints && length > 0)
            {
                int candidatePrefixLen = (int)Math.Min(length, PrefixFingerprintMaxBytes);
                if (handle.TryComputeRangeHash(0, candidatePrefixLen, out byte[]? computedPrefix))
                {
                    if (computedPrefix is null)
                    {
                        continue;
                    }

                    prefixLength = candidatePrefixLen;
                    prefixHash = computedPrefix;
                }

                if (length > PrefixFingerprintMaxBytes)
                {
                    long candidateAnchorOffset = length - TailAnchorBytes;
                    if (handle.TryComputeRangeHash(candidateAnchorOffset, TailAnchorBytes, out byte[]? computedAnchor))
                    {
                        if (computedAnchor is null)
                        {
                            continue;
                        }

                        anchorOffset = candidateAnchorOffset;
                        anchorLength = TailAnchorBytes;
                        anchorHash = computedAnchor;
                    }
                }
            }

            baselineLength = length;
            return true;
        }

        errorResult = TraceReadResult.Simple(
            TraceReadStatus.TransientError,
            0,
            0,
            "Trace file changed size while recording baseline offset. Retry baseline capture.");
        return false;
    }

    private TraceReadResult ExecuteReadOnce(
        PendingOperation operation,
        ReadSnapshot snapshot,
        CancellationToken cancellationToken)
    {
        ITraceFileHandle? handle = null;
        try
        {
            if (cancellationToken.IsCancellationRequested)
            {
                return TraceReadResult.Simple(
                    TraceReadStatus.Canceled,
                    snapshot.Offset,
                    snapshot.InitialOffset,
                    "Trace file read was canceled.");
            }

            TraceFileOpenResult openResult = OpenSafely(cancellationToken);
            if (openResult.Status == TraceFileOpenStatus.FileNotYetCreated)
            {
                if (!snapshot.HasBoundFile)
                {
                    return CommitOrCanceled(
                        operation,
                        () => CheckStillReadableOrReturnLocked(
                            TraceReadResult.WaitingForFile(snapshot.Offset, snapshot.InitialOffset)),
                        "Trace file read was canceled.",
                        snapshot.Offset,
                        snapshot.InitialOffset);
                }

                return CommitOrCanceled(
                    operation,
                    () => TransitionTerminalLocked(
                        TraceReaderState.Missing,
                        TraceReadStatus.Missing,
                        "Trace file is no longer present at the resolved path. Reading stopped."),
                    "Trace file read was canceled.",
                    snapshot.Offset,
                    snapshot.InitialOffset);
            }

            if (openResult.Status == TraceFileOpenStatus.Missing)
            {
                if (snapshot.HasBoundFile)
                {
                    return CommitOrCanceled(
                        operation,
                        () => TransitionTerminalLocked(
                            TraceReaderState.Missing,
                            TraceReadStatus.Missing,
                            "Trace file or directory is no longer present. Reading stopped."),
                        "Trace file read was canceled.",
                        snapshot.Offset,
                        snapshot.InitialOffset);
                }

                return TraceReadResult.Simple(
                    TraceReadStatus.Missing,
                    snapshot.Offset,
                    snapshot.InitialOffset,
                    openResult.Message);
            }

            if (openResult.Status == TraceFileOpenStatus.NotAFile && snapshot.HasBoundFile)
            {
                return CommitOrCanceled(
                    operation,
                    () => TransitionTerminalLocked(
                        TraceReaderState.Replaced,
                        TraceReadStatus.Replaced,
                        "Trace file path now points to a directory instead of the original file. Reading stopped."),
                    "Trace file read was canceled.",
                    snapshot.Offset,
                    snapshot.InitialOffset);
            }

            if (openResult.Status != TraceFileOpenStatus.Opened || openResult.Handle is null)
            {
                return MapOpenFailure(openResult, snapshot.Offset, snapshot.InitialOffset, snapshot.HasBoundFile);
            }

            handle = openResult.Handle;
            long length = handle.Length;
            if (length < 0)
            {
                return TraceReadResult.Simple(
                    TraceReadStatus.Unavailable,
                    snapshot.Offset,
                    snapshot.InitialOffset,
                    "Trace file reported an invalid length.");
            }

            TraceFileIdentity? currentIdentity = handle.Identity;

            if (snapshot.HasBoundFile)
            {
                if (IsIdentityMismatch(snapshot.BoundIdentity, currentIdentity))
                {
                    return CommitOrCanceled(
                        operation,
                        () => TransitionTerminalLocked(
                            TraceReaderState.Replaced,
                            TraceReadStatus.Replaced,
                            "Trace file was replaced by a different file. Reading stopped to avoid mixing files."),
                        "Trace file read was canceled.",
                        snapshot.Offset,
                        snapshot.InitialOffset);
                }

                if (length < snapshot.Offset)
                {
                    return CommitOrCanceled(
                        operation,
                        () => TransitionTerminalLocked(
                            TraceReaderState.Truncated,
                            TraceReadStatus.Truncated,
                            "Trace file was truncated. Reading stopped to avoid mixing or duplicating events."),
                        "Trace file read was canceled.",
                        snapshot.Offset,
                        snapshot.InitialOffset);
                }

                if (_options.VerifyFingerprints)
                {
                    TraceReadResult? integrityFailure = VerifyFingerprints(handle, snapshot);
                    if (integrityFailure is not null)
                    {
                        return CommitOrCanceled(
                            operation,
                            () => TransitionTerminalLocked(
                                TraceReaderState.Truncated,
                                TraceReadStatus.Truncated,
                                integrityFailure.Message),
                            "Trace file read was canceled.",
                            snapshot.Offset,
                            snapshot.InitialOffset);
                    }
                }

                if (length == snapshot.Offset)
                {
                    return CommitOrCanceled(
                        operation,
                        () => CheckStillReadableOrReturnLocked(
                            TraceReadResult.NoNewData(snapshot.Offset, snapshot.InitialOffset)),
                        "Trace file read was canceled.",
                        snapshot.Offset,
                        snapshot.InitialOffset);
                }
            }
            else if (length == 0)
            {
                return CommitOrCanceled(
                    operation,
                    () => BindEmptyFileLocked(currentIdentity),
                    "Trace file read was canceled.",
                    snapshot.Offset,
                    snapshot.InitialOffset);
            }

            byte[]? rawData;
            int totalBytesRead;
            bool truncatedDuringRead;
            TraceReadResult? readFailure;
            ReadAvailableBytes(
                handle,
                snapshot.Offset,
                snapshot.InitialOffset,
                cancellationToken,
                out rawData,
                out totalBytesRead,
                out truncatedDuringRead,
                out readFailure);

            if (totalBytesRead == 0)
            {
                if (truncatedDuringRead)
                {
                    return CommitOrCanceled(
                        operation,
                        () => TransitionTerminalLocked(
                            TraceReaderState.Truncated,
                            TraceReadStatus.Truncated,
                            "Trace file was truncated while reading. Reading stopped."),
                        "Trace file read was canceled.",
                        snapshot.Offset,
                        snapshot.InitialOffset);
                }

                if (readFailure is not null)
                {
                    if (snapshot.HasBoundFile && readFailure.Status == TraceReadStatus.Missing)
                    {
                        return CommitOrCanceled(
                            operation,
                            () => TransitionTerminalLocked(
                                TraceReaderState.Missing,
                                TraceReadStatus.Missing,
                                readFailure.Message),
                            "Trace file read was canceled.",
                            snapshot.Offset,
                            snapshot.InitialOffset);
                    }

                    return readFailure;
                }

                return CommitOrCanceled(
                    operation,
                    () => snapshot.HasBoundFile
                        ? CheckStillReadableOrReturnLocked(
                            TraceReadResult.NoNewData(snapshot.Offset, snapshot.InitialOffset))
                        : BindEmptyFileLocked(currentIdentity),
                    "Trace file read was canceled.",
                    snapshot.Offset,
                    snapshot.InitialOffset);
            }

            return CommitOrCanceled(
                operation,
                () => CommitReadBytesLocked(snapshot, currentIdentity, rawData!, totalBytesRead),
                "Trace file read was canceled.",
                snapshot.Offset,
                snapshot.InitialOffset);
        }
        catch (OperationCanceledException)
        {
            return TraceReadResult.Simple(
                TraceReadStatus.Canceled,
                snapshot.Offset,
                snapshot.InitialOffset,
                "Trace file read was canceled.");
        }
        catch (Exception ex)
        {
            return MapRuntimeException(ex, snapshot.Offset, snapshot.InitialOffset);
        }
        finally
        {
            DisposeHandleSafely(handle);
            ClearInFlight(operation);
        }
    }

    private TraceReadResult? VerifyFingerprints(ITraceFileHandle handle, ReadSnapshot snapshot)
    {
        if (snapshot.PrefixHash is not null && snapshot.PrefixLength > 0)
        {
            if (handle.TryComputeRangeHash(0, snapshot.PrefixLength, out byte[]? actualPrefix))
            {
                if (actualPrefix is null || !BytesEqual(snapshot.PrefixHash, actualPrefix))
                {
                    return TraceReadResult.Simple(
                        TraceReadStatus.Truncated,
                        snapshot.Offset,
                        snapshot.InitialOffset,
                        "Trace file header content changed since baseline. Reading stopped to avoid mixing files.");
                }
            }
        }

        if (snapshot.AnchorHash is not null && snapshot.AnchorLength > 0)
        {
            if (handle.TryComputeRangeHash(snapshot.AnchorOffset, snapshot.AnchorLength, out byte[]? actualAnchor))
            {
                if (actualAnchor is null || !BytesEqual(snapshot.AnchorHash, actualAnchor))
                {
                    return TraceReadResult.Simple(
                        TraceReadStatus.Truncated,
                        snapshot.Offset,
                        snapshot.InitialOffset,
                        "Previously read trace content changed. Reading stopped to avoid mixing or duplicating events.");
                }
            }
        }

        return null;
    }

    private void ReadAvailableBytes(
        ITraceFileHandle handle,
        long startOffset,
        long initialOffset,
        CancellationToken cancellationToken,
        out byte[]? rawData,
        out int totalBytesRead,
        out bool truncatedDuringRead,
        out TraceReadResult? failure)
    {
        int maxBytes = _options.MaxBytesPerRead;
        int chunkSize = Math.Min(_options.ReadBufferSize, maxBytes);
        byte[] buffer = new byte[chunkSize];
        MemoryStream? overflow = null;

        rawData = null;
        totalBytesRead = 0;
        truncatedDuringRead = false;
        failure = null;

        try
        {
            while (totalBytesRead < maxBytes)
            {
                if (cancellationToken.IsCancellationRequested)
                {
                    if (totalBytesRead == 0)
                    {
                        failure = TraceReadResult.Simple(
                            TraceReadStatus.Canceled,
                            startOffset,
                            initialOffset,
                            "Trace file read was canceled.");
                    }

                    break;
                }

                int remainingBudget = maxBytes - totalBytesRead;
                int toRead = Math.Min(buffer.Length, remainingBudget);

                int read;
                try
                {
                    read = handle.ReadAt(startOffset + totalBytesRead, buffer, 0, toRead, cancellationToken);
                }
                catch (OperationCanceledException)
                {
                    if (totalBytesRead == 0)
                    {
                        failure = TraceReadResult.Simple(
                            TraceReadStatus.Canceled,
                            startOffset,
                            initialOffset,
                            "Trace file read was canceled.");
                    }

                    break;
                }
                catch (Exception ex)
                {
                    if (totalBytesRead == 0)
                    {
                        failure = MapRuntimeException(ex, startOffset, initialOffset);
                    }

                    break;
                }

                if (read < 0 || read > toRead)
                {
                    if (totalBytesRead == 0)
                    {
                        failure = TraceReadResult.Simple(
                            TraceReadStatus.Unavailable,
                            startOffset,
                            initialOffset,
                            "Trace file source returned an invalid byte count.");
                    }

                    break;
                }

                if (read == 0)
                {
                    try
                    {
                        if (handle.Length < startOffset + totalBytesRead)
                        {
                            truncatedDuringRead = true;
                        }
                    }
                    catch (Exception ex)
                    {
                        if (totalBytesRead == 0)
                        {
                            failure = MapRuntimeException(ex, startOffset, initialOffset);
                        }
                    }

                    break;
                }

                if (totalBytesRead == 0)
                {
                    if (read == toRead && totalBytesRead + read < maxBytes)
                    {
                        overflow = new MemoryStream(Math.Min(maxBytes, Math.Max(read * 2, chunkSize)));
                        overflow.Write(buffer, 0, read);
                        totalBytesRead = read;
                    }
                    else
                    {
                        rawData = new byte[read];
                        Buffer.BlockCopy(buffer, 0, rawData, 0, read);
                        totalBytesRead = read;
                    }
                }
                else
                {
                    if (overflow is null)
                    {
                        overflow = new MemoryStream(Math.Min(maxBytes, Math.Max(totalBytesRead + read, chunkSize)));
                        overflow.Write(rawData!, 0, totalBytesRead);
                        rawData = null;
                    }

                    overflow.Write(buffer, 0, read);
                    totalBytesRead += read;
                }
            }

            if (overflow is not null)
            {
                rawData = overflow.ToArray();
            }
        }
        finally
        {
            overflow?.Dispose();
        }
    }

    private TraceReadResult CommitWaitingBaselineLocked()
    {
        if (_state == TraceReaderState.Disposed)
        {
            return TraceReadResult.Simple(TraceReadStatus.Disposed, _offset, _initialOffset, "The trace reader has been disposed.");
        }

        _state = TraceReaderState.WaitingForFile;
        _initialOffset = 0;
        _offset = 0;
        _hasBoundFile = false;
        _boundIdentity = null;
        _prefixLength = 0;
        _prefixHash = null;
        _anchorOffset = 0;
        _anchorLength = 0;
        _anchorHash = null;
        _checkLeadingUtf8Bom = _stripLeadingBomEnabled;
        _intervalHasher?.Dispose();
        _intervalHasher = new StreamingSha256();
        _finalIntervalHash = null;
        _wasNeverCreated = false;
        _hasDiscontinuity = false;
        _discontinuityReason = null;
        return TraceReadResult.WaitingForFile(0, 0);
    }

    private TraceReadResult CommitActiveBaselineLocked(
        long baselineLength,
        TraceFileIdentity? identity,
        int prefixLength,
        byte[]? prefixHash,
        long anchorOffset,
        int anchorLength,
        byte[]? anchorHash)
    {
        if (_state == TraceReaderState.Disposed)
        {
            return TraceReadResult.Simple(TraceReadStatus.Disposed, _offset, _initialOffset, "The trace reader has been disposed.");
        }

        _state = TraceReaderState.Active;
        _initialOffset = baselineLength;
        _offset = baselineLength;
        _hasBoundFile = true;
        _boundIdentity = identity;
        _prefixLength = prefixLength;
        _prefixHash = prefixHash;
        _anchorOffset = anchorOffset;
        _anchorLength = anchorLength;
        _anchorHash = anchorHash;
        _checkLeadingUtf8Bom = _stripLeadingBomEnabled && baselineLength == 0;
        _intervalHasher?.Dispose();
        _intervalHasher = new StreamingSha256();
        _finalIntervalHash = null;
        _wasNeverCreated = false;
        _hasDiscontinuity = false;
        _discontinuityReason = null;
        return TraceReadResult.BaselineRecorded(baselineLength);
    }

    private TraceReadResult BindEmptyFileLocked(TraceFileIdentity? identity)
    {
        if (_state == TraceReaderState.Disposed)
        {
            return TraceReadResult.Simple(TraceReadStatus.Disposed, _offset, _initialOffset, "The trace reader has been disposed.");
        }

        _hasBoundFile = true;
        _boundIdentity = identity;
        _state = TraceReaderState.Active;
        return TraceReadResult.NoNewData(_offset, _initialOffset);
    }

    private TraceReadResult CommitReadBytesLocked(
        ReadSnapshot snapshot,
        TraceFileIdentity? currentIdentity,
        byte[] rawData,
        int bytesRead)
    {
        if (_state == TraceReaderState.Disposed)
        {
            return TraceReadResult.Simple(TraceReadStatus.Disposed, _offset, _initialOffset, "The trace reader has been disposed.");
        }

        if (!TryDecodeBytesLocked(rawData, bytesRead, out string text, out string? decodeError))
        {
            return TraceReadResult.Simple(
                TraceReadStatus.Unavailable,
                _offset,
                _initialOffset,
                decodeError ?? "Failed to decode appended trace bytes.");
        }

        _offset = snapshot.Offset + bytesRead;
        _hasBoundFile = true;
        _boundIdentity = currentIdentity;
        _state = TraceReaderState.Active;
        _intervalHasher ??= new StreamingSha256();
        _intervalHasher.Append(rawData, 0, bytesRead);

        if (_options.VerifyFingerprints)
        {
            if (_prefixHash is null && snapshot.Offset == 0 && bytesRead > 0)
            {
                int prefixLen = Math.Min(bytesRead, PrefixFingerprintMaxBytes);
                _prefixLength = prefixLen;
                _prefixHash = ComputeSha256(rawData, 0, prefixLen);
            }

            if (bytesRead >= TailAnchorBytes)
            {
                _anchorOffset = _offset - TailAnchorBytes;
                _anchorLength = TailAnchorBytes;
                _anchorHash = ComputeSha256(rawData, bytesRead - TailAnchorBytes, TailAnchorBytes);
            }
        }

        return TraceReadResult.Data(text, bytesRead, _offset, _initialOffset);
    }

    private TraceReadResult TransitionTerminalLocked(
        TraceReaderState nextState,
        TraceReadStatus status,
        string message)
    {
        if (_state == TraceReaderState.Disposed)
        {
            return TraceReadResult.Simple(TraceReadStatus.Disposed, _offset, _initialOffset, "The trace reader has been disposed.");
        }

        _state = nextState;
        if (nextState == TraceReaderState.Truncated ||
            nextState == TraceReaderState.Replaced ||
            nextState == TraceReaderState.Missing)
        {
            _hasDiscontinuity = true;
            _discontinuityReason = message;
        }

        return TraceReadResult.Simple(status, _offset, _initialOffset, message);
    }

    private TraceReadResult CheckStillReadableOrReturnLocked(TraceReadResult result)
    {
        if (_state == TraceReaderState.Disposed)
        {
            return TraceReadResult.Simple(TraceReadStatus.Disposed, _offset, _initialOffset, "The trace reader has been disposed.");
        }

        return result;
    }

    private bool TryDecodeBytesLocked(byte[] bytes, int count, out string text, out string? error)
    {
        text = string.Empty;
        error = null;

        if (count <= 0)
        {
            return true;
        }

        int charBufferLength = Math.Max(16, _options.Encoding.GetMaxCharCount(Math.Min(count, 4096)) + 16);
        char[] charBuffer = new char[charBufferLength];
        var builder = new StringBuilder(Math.Min(count, 4096));

        int byteOffset = 0;
        int bytesRemaining = count;
        try
        {
            while (true)
            {
                _decoder.Convert(
                    bytes,
                    byteOffset,
                    bytesRemaining,
                    charBuffer,
                    0,
                    charBuffer.Length,
                    flush: false,
                    out int bytesUsed,
                    out int charsUsed,
                    out bool completed);

                byteOffset += bytesUsed;
                bytesRemaining -= bytesUsed;

                if (charsUsed > 0)
                {
                    AppendDecodedCharsLocked(builder, charBuffer, charsUsed);
                }

                if (bytesRemaining == 0 && completed)
                {
                    break;
                }

                if (bytesUsed == 0 && charsUsed == 0)
                {
                    break;
                }
            }

            text = builder.ToString();
            return true;
        }
        catch (DecoderFallbackException)
        {
            error = "Appended trace bytes could not be decoded with the configured text encoding.";
            return false;
        }
    }

    private bool TryFlushDecoderLocked(out string text, out string? error)
    {
        text = string.Empty;
        error = null;

        char[] charBuffer = new char[Math.Max(16, _options.Encoding.GetMaxCharCount(16))];
        var builder = new StringBuilder();

        try
        {
            while (true)
            {
                _decoder.Convert(
                    Array.Empty<byte>(),
                    0,
                    0,
                    charBuffer,
                    0,
                    charBuffer.Length,
                    flush: true,
                    out _,
                    out int charsUsed,
                    out bool completed);

                if (charsUsed > 0)
                {
                    AppendDecodedCharsLocked(builder, charBuffer, charsUsed);
                }

                if (completed || charsUsed == 0)
                {
                    break;
                }
            }

            text = builder.ToString();
            return true;
        }
        catch (DecoderFallbackException)
        {
            error = "Trailing trace bytes could not be decoded with the configured text encoding.";
            return false;
        }
    }

    private void AppendDecodedCharsLocked(StringBuilder builder, char[] charBuffer, int charsUsed)
    {
        int start = 0;
        if (_checkLeadingUtf8Bom && charsUsed > 0)
        {
            _checkLeadingUtf8Bom = false;
            if (charBuffer[0] == '\uFEFF')
            {
                start = 1;
            }
        }

        if (charsUsed > start)
        {
            builder.Append(charBuffer, start, charsUsed - start);
        }
    }

    private TraceReadResult CommitOrCanceled(
        PendingOperation operation,
        Func<TraceReadResult> commitAction,
        string canceledMessage,
        long fallbackOffset = 0,
        long fallbackInitialOffset = 0)
    {
        if (operation.TryCommit(
                () =>
                {
                    lock (_gate)
                    {
                        return commitAction();
                    }
                },
                out TraceReadResult? committed) &&
            committed is not null)
        {
            return committed;
        }

        return TraceReadResult.Simple(
            TraceReadStatus.Canceled,
            fallbackOffset,
            fallbackInitialOffset,
            canceledMessage);
    }

    private async Task<TraceReadResult> WaitWithCancellationAsync(
        PendingOperation operation,
        Task<TraceReadResult> workTask,
        CancellationToken cancellationToken,
        string canceledMessage)
    {
        if (!cancellationToken.CanBeCanceled)
        {
            return await workTask.ConfigureAwait(false);
        }

        using var delayCts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        Task delayTask = Task.Delay(Timeout.InfiniteTimeSpan, delayCts.Token);

        Task completed = await Task.WhenAny(workTask, delayTask).ConfigureAwait(false);
        if (ReferenceEquals(completed, workTask))
        {
            delayCts.Cancel();
            return await workTask.ConfigureAwait(false);
        }

        if (!operation.TryAbandon(out TraceReadResult? committed) && committed is not null)
        {
            return committed;
        }

        return TraceReadResult.Simple(
            TraceReadStatus.Canceled,
            CurrentOffset,
            InitialOffset,
            canceledMessage);
    }

    private void ClearInFlight(PendingOperation operation)
    {
        lock (_gate)
        {
            if (ReferenceEquals(_inFlight, operation))
            {
                _inFlight = null;
            }
        }
    }

    private TraceFileOpenResult OpenSafely(CancellationToken cancellationToken)
    {
        try
        {
            return _fileSource.OpenReadOnly(_canonicalPath, cancellationToken);
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (UnauthorizedAccessException)
        {
            return TraceFileOpenResult.AccessDenied();
        }
        catch (SecurityException)
        {
            return TraceFileOpenResult.AccessDenied();
        }
        catch (IOException ex)
        {
            return FileSystemTraceFileSource.MapIoException(_canonicalPath, ex, checkParentOnNotFound: true);
        }
        catch
        {
            return TraceFileOpenResult.Unavailable("Could not open the trace file due to an unexpected error.");
        }
    }

    private TraceReadResult MapOpenFailure(
        TraceFileOpenResult openResult,
        long offset,
        long initialOffset,
        bool hasBoundFile)
    {
        TraceReadStatus status = openResult.Status switch
        {
            TraceFileOpenStatus.Missing => TraceReadStatus.Missing,
            TraceFileOpenStatus.AccessDenied => TraceReadStatus.AccessDenied,
            TraceFileOpenStatus.NotAFile => hasBoundFile ? TraceReadStatus.Replaced : TraceReadStatus.InvalidPath,
            TraceFileOpenStatus.InvalidPath => TraceReadStatus.InvalidPath,
            TraceFileOpenStatus.TransientError => TraceReadStatus.TransientError,
            _ => TraceReadStatus.Unavailable
        };

        return TraceReadResult.Simple(status, offset, initialOffset, openResult.Message);
    }

    private TraceReadResult MapRuntimeException(Exception ex, long offset, long initialOffset)
    {
        if (ex is OperationCanceledException)
        {
            return TraceReadResult.Simple(
                TraceReadStatus.Canceled,
                offset,
                initialOffset,
                "Trace file operation was canceled.");
        }

        if (ex is UnauthorizedAccessException || ex is SecurityException)
        {
            return TraceReadResult.Simple(
                TraceReadStatus.AccessDenied,
                offset,
                initialOffset,
                "Access denied while reading the trace file.");
        }

        if (ex is FileNotFoundException || ex is DirectoryNotFoundException)
        {
            return TraceReadResult.Simple(
                TraceReadStatus.Missing,
                offset,
                initialOffset,
                "Trace file or directory was not found while reading.");
        }

        if (ex is IOException ioEx)
        {
            TraceFileOpenResult mapped = FileSystemTraceFileSource.MapIoException(
                _canonicalPath,
                ioEx,
                checkParentOnNotFound: false);
            return MapOpenFailure(mapped, offset, initialOffset, hasBoundFile: true);
        }

        return TraceReadResult.Simple(
            TraceReadStatus.Unavailable,
            offset,
            initialOffset,
            "Could not read the trace file due to an unexpected error.");
    }

    private static bool IsIdentityMismatch(TraceFileIdentity? bound, TraceFileIdentity? current)
    {
        if (!bound.HasValue && !current.HasValue)
        {
            return false;
        }

        if (bound.HasValue != current.HasValue)
        {
            return true;
        }

        return !bound!.Value.MatchesSameFile(current!.Value);
    }

    private static byte[] ComputeSha256(byte[] buffer, int offset, int count)
    {
        using var sha256 = SHA256.Create();
        return sha256.ComputeHash(buffer, offset, count);
    }

    private static bool BytesEqual(byte[] left, byte[] right)
    {
        if (left.Length != right.Length)
        {
            return false;
        }

        for (int i = 0; i < left.Length; i++)
        {
            if (left[i] != right[i])
            {
                return false;
            }
        }

        return true;
    }

    private static void DisposeHandleSafely(ITraceFileHandle? handle)
    {
        if (handle is null)
        {
            return;
        }

        try
        {
            handle.Dispose();
        }
        catch
        {
            // Swallow disposal exceptions to avoid hiding the read outcome or crashing background cleanup.
        }
    }

    private readonly struct ReadSnapshot
    {
        public ReadSnapshot(
            bool hasBoundFile,
            TraceFileIdentity? boundIdentity,
            long offset,
            long initialOffset,
            int prefixLength,
            byte[]? prefixHash,
            long anchorOffset,
            int anchorLength,
            byte[]? anchorHash)
        {
            HasBoundFile = hasBoundFile;
            BoundIdentity = boundIdentity;
            Offset = offset;
            InitialOffset = initialOffset;
            PrefixLength = prefixLength;
            PrefixHash = prefixHash;
            AnchorOffset = anchorOffset;
            AnchorLength = anchorLength;
            AnchorHash = anchorHash;
        }

        public bool HasBoundFile { get; }
        public TraceFileIdentity? BoundIdentity { get; }
        public long Offset { get; }
        public long InitialOffset { get; }
        public int PrefixLength { get; }
        public byte[]? PrefixHash { get; }
        public long AnchorOffset { get; }
        public int AnchorLength { get; }
        public byte[]? AnchorHash { get; }
    }

    private sealed class PendingOperation
    {
        private readonly object _stateLock = new();
        private int _state;
        private TraceReadResult? _committedResult;

        public Task<TraceReadResult> Completion { get; set; } = Task.FromResult(
            TraceReadResult.Simple(TraceReadStatus.Unavailable, 0, 0, "Pending operation did not start."));

        public bool TryCommit(Func<TraceReadResult> commitAction, out TraceReadResult? result)
        {
            lock (_stateLock)
            {
                if (_state != 0)
                {
                    result = null;
                    return false;
                }

                _committedResult = commitAction();
                _state = 1;
                result = _committedResult;
                return true;
            }
        }

        public bool TryAbandon(out TraceReadResult? committedResult)
        {
            lock (_stateLock)
            {
                if (_state == 1)
                {
                    committedResult = _committedResult;
                    return false;
                }

                _state = 2;
                committedResult = null;
                return true;
            }
        }
    }
}

using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.Threading;
using System.Threading.Tasks;
using OracleTracer.Features.Shared;
using OracleTracer.Parsing;
using OracleTracer.Reading;
using OracleTracer.Tracing;

namespace OracleTracer.Features.TraceControl;

public sealed class LiveTraceBatch
{
    public LiveTraceBatch(
        long captureId,
        IReadOnlyList<TraceEvent> events,
        LiveTraceStreamSnapshot snapshot)
    {
        CaptureId = captureId;
        Events = events ?? Array.Empty<TraceEvent>();
        Snapshot = snapshot ?? throw new ArgumentNullException(nameof(snapshot));
    }

    public long CaptureId { get; }
    public IReadOnlyList<TraceEvent> Events { get; }
    public LiveTraceStreamSnapshot Snapshot { get; }
}

internal sealed class LiveTraceEventStream
{
    public static readonly TimeSpan DefaultPollInterval = TimeSpan.FromMilliseconds(250);
    public static readonly TimeSpan DefaultErrorRetryInterval = TimeSpan.FromMilliseconds(750);
    public static readonly TimeSpan DefaultFinalDrainTimeout = TimeSpan.FromSeconds(2);
    public const int MaxEventsPerBatch = 200;
    private const int MaxConsecutiveUnavailableRetries = 3;

    private readonly long _captureId;
    private readonly LiveTraceBaseline _baseline;
    private readonly IncrementalTraceSession _session;
    private readonly DateTimeOffset _startedAtUtc;
    private readonly Action<LiveTraceBatch> _onBatch;
    private readonly Action<LiveTraceStreamSnapshot> _onStateChanged;
    private readonly Func<TimeSpan, CancellationToken, Task> _pollDelayAsync;
    private readonly TimeSpan _pollInterval;
    private readonly TimeSpan _errorRetryInterval;
    private readonly Func<DateTimeOffset> _utcNow;

    private readonly object _gate = new();
    private readonly object _parserGate = new();
    private readonly CancellationTokenSource _pollDelayCts = new();
    private readonly CancellationTokenSource _readCts = new();

    private LiveTraceStreamSnapshot _snapshot;
    private Task? _pollLoopTask;
    private Task<LiveTraceStreamSnapshot>? _drainTask;

    private long _bytesRead;
    private long _currentOffset;
    private int _eventsParsed;
    private int _truncatedEventCount;
    private int _consecutiveUnavailable;
    private string? _lastIssue;
    private bool _started;
    private bool _stopRequested;
    private bool _abandoned;
    private bool _disposed;
    private bool _terminalDiscontinuity;
    private bool _finalized;
    private bool _parserFlushed;
    private LiveTraceFileAccessState _fileAccessState;
    private DateTimeOffset? _stoppedAtUtc;

    public LiveTraceEventStream(
        long captureId,
        LiveTraceBaseline baseline,
        DateTimeOffset startedAtUtc,
        Action<LiveTraceBatch> onBatch,
        Action<LiveTraceStreamSnapshot> onStateChanged,
        Func<TimeSpan, CancellationToken, Task>? pollDelayAsync = null,
        TimeSpan? pollInterval = null,
        TimeSpan? errorRetryInterval = null,
        Func<DateTimeOffset>? utcNow = null)
    {
        _captureId = captureId;
        _baseline = baseline ?? throw new ArgumentNullException(nameof(baseline));
        _startedAtUtc = startedAtUtc;
        _onBatch = onBatch ?? throw new ArgumentNullException(nameof(onBatch));
        _onStateChanged = onStateChanged ?? throw new ArgumentNullException(nameof(onStateChanged));
        _pollDelayAsync = pollDelayAsync ?? Task.Delay;
        _pollInterval = pollInterval.HasValue && pollInterval.Value >= TimeSpan.Zero
            ? pollInterval.Value
            : DefaultPollInterval;
        _errorRetryInterval = errorRetryInterval.HasValue && errorRetryInterval.Value >= TimeSpan.Zero
            ? errorRetryInterval.Value
            : DefaultErrorRetryInterval;
        _utcNow = utcNow ?? (() => DateTimeOffset.UtcNow);

        // Reuse the exact pre-enable IncrementalTraceReader without recapturing baseline.
        var parser = new TraceParser(includeUnknownEvents: false, retainEvents: false);
        _session = new IncrementalTraceSession(_baseline.Reader, parser);

        _currentOffset = baseline.Reader.CurrentOffset;
        bool waitingForFile = baseline.Info.FileWasAbsent ||
                              baseline.Reader.State == TraceReaderState.WaitingForFile;
        _fileAccessState = waitingForFile
            ? LiveTraceFileAccessState.WaitingForFile
            : LiveTraceFileAccessState.Accessible;

        LiveTraceStreamStatus initialStatus = waitingForFile
            ? LiveTraceStreamStatus.WaitingForFile
            : LiveTraceStreamStatus.WaitingForEvents;
        string initialText = waitingForFile
            ? "Waiting for trace file to be created (baseline offset 0)."
            : "Waiting for live trace events from baseline offset " +
              ByteSizeFormatter.Format(baseline.Info.InitialOffset) + ".";

        _snapshot = BuildSnapshotLocked(
            initialStatus,
            isError: false,
            isWarning: false,
            isFinalized: false,
            initialText);
    }

    public long CaptureId => _captureId;

    public LiveTraceStreamSnapshot Snapshot
    {
        get
        {
            lock (_gate)
            {
                return _snapshot;
            }
        }
    }

    public bool IsFinished
    {
        get
        {
            lock (_gate)
            {
                return _finalized || _disposed;
            }
        }
    }

    public void Start()
    {
        lock (_gate)
        {
            if (_started || _stopRequested || _abandoned || _disposed || _finalized)
            {
                return;
            }

            _started = true;
            _pollLoopTask = Task.Run(RunPollLoopAsync);
        }
    }

    public Task<LiveTraceStreamSnapshot> StopAndDrainAsync(TimeSpan timeout, string? stopContext = null)
    {
        CancellationTokenSource? pollDelayCtsToCancel = null;
        Task? pollLoop;
        LiveTraceStreamSnapshot? drainingSnapshot = null;
        Task<LiveTraceStreamSnapshot> drainTask;

        lock (_gate)
        {
            if (_drainTask is not null)
            {
                return _drainTask;
            }

            _stopRequested = true;
            pollDelayCtsToCancel = _pollDelayCts;
            pollLoop = _pollLoopTask;

            if (!_finalized && !_disposed)
            {
                drainingSnapshot = BuildSnapshotLocked(
                    LiveTraceStreamStatus.Draining,
                    isError: false,
                    isWarning: false,
                    isFinalized: false,
                    "Draining remaining trace events and flushing parser…");
                _snapshot = drainingSnapshot;
            }

            drainTask = ExecuteStopAndDrainAsync(
                timeout < TimeSpan.Zero ? TimeSpan.Zero : timeout,
                stopContext,
                pollLoop);
            _drainTask = drainTask;
        }

        SafeCancel(pollDelayCtsToCancel);
        if (drainingSnapshot is not null)
        {
            RaiseStateChangedSafely(drainingSnapshot);
        }

        return drainTask;
    }

    public LiveTraceStreamSnapshot AbortAndFlushBuffered(string reason)
    {
        LiveTraceStreamSnapshot? finalSnapshot = null;
        bool shouldEmit = false;

        lock (_gate)
        {
            if (_finalized)
            {
                return _snapshot;
            }

            _stopRequested = true;
            _abandoned = true;
        }

        SafeCancel(_pollDelayCts);
        SafeCancel(_readCts);

        IReadOnlyList<TraceEvent> flushed = FlushParserOnce();
        if (flushed.Count > 0)
        {
            EmitEventsInBatches(
                flushed,
                LiveTraceStreamStatus.Incomplete,
                isError: true,
                isWarning: false,
                isFinalized: false,
                reason,
                allowWhenAbandoned: true);
        }

        lock (_gate)
        {
            if (!_finalized)
            {
                _finalized = true;
                _stoppedAtUtc ??= _utcNow();
                string message = BuildIncompleteSummary(reason, _eventsParsed, _truncatedEventCount);
                finalSnapshot = BuildSnapshotLocked(
                    LiveTraceStreamStatus.Incomplete,
                    isError: true,
                    isWarning: false,
                    isFinalized: true,
                    message);
                _snapshot = finalSnapshot;
                _drainTask ??= Task.FromResult(finalSnapshot);
                shouldEmit = !_disposed;
            }
            else
            {
                finalSnapshot = _snapshot;
            }
        }

        if (shouldEmit && finalSnapshot is not null)
        {
            RaiseStateChangedSafely(finalSnapshot);
        }

        return finalSnapshot!;
    }

    public void AbortForDispose()
    {
        lock (_gate)
        {
            _disposed = true;
            _stopRequested = true;
            _abandoned = true;
            _finalized = true;
            _stoppedAtUtc ??= _utcNow();
        }

        SafeCancel(_pollDelayCts);
        SafeCancel(_readCts);
    }

    private async Task RunPollLoopAsync()
    {
        TimeSpan nextDelay = _pollInterval;

        try
        {
            while (true)
            {
                if (ShouldExitLoop())
                {
                    return;
                }

                try
                {
                    await _pollDelayAsync(nextDelay, _pollDelayCts.Token).ConfigureAwait(false);
                }
                catch (OperationCanceledException)
                {
                    return;
                }
                catch (ObjectDisposedException)
                {
                    return;
                }

                if (ShouldExitLoop())
                {
                    return;
                }

                TraceReadResult read;
                try
                {
                    read = await _session.Reader.ReadOnceAsync(_readCts.Token).ConfigureAwait(false);
                }
                catch (OperationCanceledException)
                {
                    return;
                }
                catch (Exception)
                {
                    HandleTerminalPollFailure(
                        "Live trace reading stopped due to an unexpected error.",
                        isDiscontinuity: false);
                    return;
                }

                if (ShouldExitLoop())
                {
                    return;
                }

                if (!HandlePollReadResult(read, ref nextDelay))
                {
                    return;
                }
            }
        }
        catch (Exception)
        {
            HandleTerminalPollFailure(
                "Live trace reading stopped due to an unexpected error.",
                isDiscontinuity: false);
        }
    }

    private bool HandlePollReadResult(TraceReadResult read, ref TimeSpan nextDelay)
    {
        switch (read.Status)
        {
            case TraceReadStatus.Data:
            {
                nextDelay = read.BytesRead >= TraceFileReaderOptions.DefaultMaxBytesPerRead
                    ? TimeSpan.FromMilliseconds(10)
                    : _pollInterval;

                IReadOnlyList<TraceEvent> parsed = Array.Empty<TraceEvent>();
                if (read.HasText)
                {
                    if (!TryFeedParser(read.Text, out parsed))
                    {
                        if (ShouldExitLoop())
                        {
                            return false;
                        }

                        HandleTerminalPollFailure(
                            "Live trace parsing stopped due to an unexpected error.",
                            isDiscontinuity: false);
                        return false;
                    }
                }

                LiveTraceStreamSnapshot? stateUpdate = null;
                bool emitState = false;
                lock (_gate)
                {
                    if (_abandoned || _disposed || _finalized)
                    {
                        return false;
                    }

                    _consecutiveUnavailable = 0;
                    _lastIssue = null;
                    _fileAccessState = LiveTraceFileAccessState.Accessible;
                    _bytesRead += read.BytesRead;
                    _currentOffset = read.Offset;

                    if (parsed.Count == 0)
                    {
                        LiveTraceStreamStatus status = _eventsParsed == 0
                            ? LiveTraceStreamStatus.WaitingForEvents
                            : LiveTraceStreamStatus.Reading;
                        string message = _eventsParsed == 0
                            ? "Reading live trace data (waiting for complete SQL record)…"
                            : "Reading live trace events…";
                        if (_snapshot.Status != status ||
                            _snapshot.IsWarning ||
                            _snapshot.IsError ||
                            _snapshot.FileAccessState != _fileAccessState)
                        {
                            stateUpdate = BuildSnapshotLocked(status, isError: false, isWarning: false, isFinalized: false, message);
                            _snapshot = stateUpdate;
                            emitState = true;
                        }
                    }
                }

                if (parsed.Count > 0)
                {
                    EmitEventsInBatches(
                        parsed,
                        LiveTraceStreamStatus.Reading,
                        isError: false,
                        isWarning: false,
                        isFinalized: false,
                        "Reading live trace events from offset " + ByteSizeFormatter.Format(read.Offset) + ".");
                }
                else if (emitState && stateUpdate is not null)
                {
                    RaiseStateChangedSafely(stateUpdate);
                }

                return true;
            }

            case TraceReadStatus.WaitingForFile:
                nextDelay = _pollInterval;
                UpdatePollState(
                    LiveTraceStreamStatus.WaitingForFile,
                    LiveTraceFileAccessState.WaitingForFile,
                    read.Offset,
                    isError: false,
                    isWarning: false,
                    clearIssue: true,
                    "Waiting for trace file to be created (baseline offset 0).");
                return true;

            case TraceReadStatus.NoNewData:
                nextDelay = _pollInterval;
                UpdatePollNoNewData(read.Offset);
                return true;

            case TraceReadStatus.TransientError:
                nextDelay = _errorRetryInterval;
                UpdatePollRetryState(
                    read.Offset,
                    read.Message,
                    isAccessError: false,
                    LiveTraceFileAccessState.Unavailable);
                return true;

            case TraceReadStatus.AccessDenied:
                nextDelay = _errorRetryInterval;
                UpdatePollRetryState(
                    read.Offset,
                    read.Message,
                    isAccessError: true,
                    LiveTraceFileAccessState.AccessDenied);
                return true;

            case TraceReadStatus.Busy:
                nextDelay = _errorRetryInterval;
                return true;

            case TraceReadStatus.Unavailable:
            {
                int attempts;
                lock (_gate)
                {
                    _consecutiveUnavailable++;
                    attempts = _consecutiveUnavailable;
                    _lastIssue = read.Message;
                }

                if (attempts <= MaxConsecutiveUnavailableRetries)
                {
                    nextDelay = _errorRetryInterval;
                    UpdatePollRetryState(
                        read.Offset,
                        read.Message,
                        isAccessError: true,
                        LiveTraceFileAccessState.Unavailable);
                    return true;
                }

                HandleTerminalPollFailure(
                    read.Message,
                    isDiscontinuity: false,
                    LiveTraceFileAccessState.Unavailable);
                return false;
            }

            case TraceReadStatus.Missing:
                HandleTerminalPollFailure(
                    read.Message,
                    isDiscontinuity: true,
                    LiveTraceFileAccessState.Missing);
                return false;

            case TraceReadStatus.Truncated:
            case TraceReadStatus.Replaced:
            case TraceReadStatus.InvalidPath:
                HandleTerminalPollFailure(
                    read.Message,
                    isDiscontinuity: true,
                    LiveTraceFileAccessState.Unknown);
                return false;

            case TraceReadStatus.Canceled:
            case TraceReadStatus.Disposed:
            case TraceReadStatus.AlreadyFinalized:
            case TraceReadStatus.NotInitialized:
            default:
                return false;
        }
    }

    private void UpdatePollNoNewData(long offset)
    {
        LiveTraceStreamSnapshot? snapshot = null;
        lock (_gate)
        {
            if (_abandoned || _disposed || _finalized)
            {
                return;
            }

            _consecutiveUnavailable = 0;
            _lastIssue = null;
            _fileAccessState = LiveTraceFileAccessState.Accessible;
            _currentOffset = offset;

            LiveTraceStreamStatus desired = _eventsParsed == 0
                ? LiveTraceStreamStatus.WaitingForEvents
                : LiveTraceStreamStatus.Reading;
            string message = _eventsParsed == 0
                ? "Waiting for live trace events from baseline offset " +
                  ByteSizeFormatter.Format(_baseline.Info.InitialOffset) + "."
                : "Reading live trace events…";

            if (_snapshot.Status != desired ||
                _snapshot.IsWarning ||
                _snapshot.IsError ||
                _snapshot.FileAccessState != _fileAccessState)
            {
                snapshot = BuildSnapshotLocked(desired, isError: false, isWarning: false, isFinalized: false, message);
                _snapshot = snapshot;
            }
        }

        if (snapshot is not null)
        {
            RaiseStateChangedSafely(snapshot);
        }
    }

    private void UpdatePollState(
        LiveTraceStreamStatus status,
        LiveTraceFileAccessState fileAccessState,
        long offset,
        bool isError,
        bool isWarning,
        bool clearIssue,
        string message)
    {
        LiveTraceStreamSnapshot? snapshot = null;
        lock (_gate)
        {
            if (_abandoned || _disposed || _finalized)
            {
                return;
            }

            if (clearIssue)
            {
                _consecutiveUnavailable = 0;
                _lastIssue = null;
            }

            _fileAccessState = fileAccessState;
            _currentOffset = offset;
            if (_snapshot.Status != status ||
                _snapshot.FileAccessState != fileAccessState ||
                _snapshot.IsError != isError ||
                _snapshot.IsWarning != isWarning ||
                !string.Equals(_snapshot.StatusText, message, StringComparison.Ordinal))
            {
                snapshot = BuildSnapshotLocked(status, isError, isWarning, isFinalized: false, message);
                _snapshot = snapshot;
            }
        }

        if (snapshot is not null)
        {
            RaiseStateChangedSafely(snapshot);
        }
    }

    private void UpdatePollRetryState(
        long offset,
        string issue,
        bool isAccessError,
        LiveTraceFileAccessState fileAccessState)
    {
        string safeIssue = string.IsNullOrWhiteSpace(issue)
            ? "Temporary error while reading trace file."
            : issue.Trim();
        string message = safeIssue + " Retrying from offset " +
                         ByteSizeFormatter.Format(offset) +
                         ". Server tracing remains active.";

        LiveTraceStreamSnapshot? snapshot = null;
        lock (_gate)
        {
            if (_abandoned || _disposed || _finalized)
            {
                return;
            }

            _lastIssue = safeIssue;
            _fileAccessState = fileAccessState;
            _currentOffset = offset;
            if (_snapshot.Status != LiveTraceStreamStatus.RetryingRead ||
                _snapshot.FileAccessState != fileAccessState ||
                _snapshot.IsError != isAccessError ||
                !string.Equals(_snapshot.StatusText, message, StringComparison.Ordinal))
            {
                snapshot = BuildSnapshotLocked(
                    LiveTraceStreamStatus.RetryingRead,
                    isError: isAccessError,
                    isWarning: true,
                    isFinalized: false,
                    message);
                _snapshot = snapshot;
            }
        }

        if (snapshot is not null)
        {
            RaiseStateChangedSafely(snapshot);
        }
    }

    private void HandleTerminalPollFailure(
        string reason,
        bool isDiscontinuity,
        LiveTraceFileAccessState? fileAccessState = null)
    {
        string safeReason = string.IsNullOrWhiteSpace(reason)
            ? (isDiscontinuity
                ? "Trace file discontinuity stopped live reading."
                : "Live trace reading stopped unexpectedly.")
            : reason.Trim();

        lock (_gate)
        {
            if (_abandoned || _disposed || _finalized)
            {
                return;
            }

            _terminalDiscontinuity = true;
            _lastIssue = safeReason;
            if (fileAccessState.HasValue)
            {
                _fileAccessState = fileAccessState.Value;
            }
        }

        IReadOnlyList<TraceEvent> flushed = FlushParserOnce();
        if (flushed.Count > 0)
        {
            EmitEventsInBatches(
                flushed,
                LiveTraceStreamStatus.Incomplete,
                isError: true,
                isWarning: false,
                isFinalized: false,
                safeReason,
                allowWhenAbandoned: true);
        }

        LiveTraceStreamSnapshot? finalSnapshot = null;
        lock (_gate)
        {
            if (_disposed || _finalized)
            {
                return;
            }

            _finalized = true;
            _stoppedAtUtc ??= _utcNow();
            string message = safeReason + " " +
                             FormatRetainedCount(_eventsParsed, _truncatedEventCount) +
                             " (incomplete). Server tracing remains active; click Stop to disable.";
            finalSnapshot = BuildSnapshotLocked(
                LiveTraceStreamStatus.Incomplete,
                isError: true,
                isWarning: false,
                isFinalized: true,
                message);
            _snapshot = finalSnapshot;
        }

        RaiseStateChangedSafely(finalSnapshot);
    }

    private async Task<LiveTraceStreamSnapshot> ExecuteStopAndDrainAsync(
        TimeSpan timeout,
        string? stopContext,
        Task? pollLoop)
    {
        var stopwatch = Stopwatch.StartNew();

        // Step 1: Wait boundedly for any in-flight poll iteration to finish cleanly before draining.
        if (pollLoop is not null && !pollLoop.IsCompleted)
        {
            bool pollExited = await WaitWithTimeoutAsync(pollLoop, timeout).ConfigureAwait(false);
            if (!pollExited)
            {
                return FinalizeAbandonedOnTimeout(
                    "Final drain timed out while waiting for an active trace file read to finish.",
                    stopContext);
            }
        }

        // Step 2: If already finalized by an earlier terminal discontinuity or disposal, finalize wording and return.
        LiveTraceStreamSnapshot? alreadyDone = TryFinalizeAfterPollExit(stopContext);
        if (alreadyDone is not null)
        {
            return alreadyDone;
        }

        // Step 3: Run the single final drain + decoder flush + parser flush within remaining budget.
        TimeSpan remaining = timeout - stopwatch.Elapsed;
        if (remaining <= TimeSpan.Zero)
        {
            return FinalizeAbandonedOnTimeout(
                "Bounded cleanup timeout expired before final drain could run.",
                stopContext);
        }

        bool timedOut = false;
        TraceParserReadResult drained;
        using (var drainTimeoutCts = CancellationTokenSource.CreateLinkedTokenSource(_readCts.Token))
        {
            drainTimeoutCts.CancelAfter(remaining);
            try
            {
                drained = await _session.DrainAndFlushAsync(drainTimeoutCts.Token).ConfigureAwait(false);
                timedOut = drainTimeoutCts.IsCancellationRequested && !drained.ReadResult.IsFinalized;
            }
            catch (OperationCanceledException)
            {
                return FinalizeAbandonedOnTimeout(
                    "Final drain timed out before completing.",
                    stopContext);
            }
            catch (Exception)
            {
                return FinalizeIncompleteAfterDrainFailure(
                    "Final drain failed due to an unexpected error.",
                    stopContext,
                    Array.Empty<TraceEvent>());
            }
        }

        lock (_gate)
        {
            if (_disposed)
            {
                return _snapshot;
            }

            _bytesRead += drained.ReadResult.BytesRead;
            _currentOffset = drained.ReadResult.Offset;
        }

        if (drained.ReadResult.IsFinalized)
        {
            bool neverCreated =
                drained.ReadResult.Message.IndexOf("never created", StringComparison.OrdinalIgnoreCase) >= 0;
            lock (_gate)
            {
                if (!_disposed)
                {
                    _fileAccessState = neverCreated
                        ? LiveTraceFileAccessState.WaitingForFile
                        : LiveTraceFileAccessState.Accessible;
                }
            }

            lock (_parserGate)
            {
                _parserFlushed = true;
            }

            if (drained.Events.Count > 0)
            {
                EmitEventsInBatches(
                    drained.Events,
                    LiveTraceStreamStatus.Draining,
                    isError: false,
                    isWarning: false,
                    isFinalized: false,
                    "Draining final trace events…",
                    allowWhenAbandoned: true);
            }

            LiveTraceStreamSnapshot completedSnapshot;
            bool emit;
            lock (_gate)
            {
                _finalized = true;
                _stoppedAtUtc ??= _utcNow();
                string message = neverCreated
                    ? "Final drain completed; trace file was never created (0 events)."
                    : "Final drain completed; " + FormatRetainedCount(_eventsParsed, _truncatedEventCount) + " for inspection.";
                completedSnapshot = BuildSnapshotLocked(
                    LiveTraceStreamStatus.Completed,
                    isError: false,
                    isWarning: false,
                    isFinalized: true,
                    message);
                _snapshot = completedSnapshot;
                emit = !_disposed;
            }

            if (emit)
            {
                RaiseStateChangedSafely(completedSnapshot);
            }

            return completedSnapshot;
        }

        if (timedOut ||
            drained.ReadResult.Status == TraceReadStatus.Canceled ||
            drained.ReadResult.Status == TraceReadStatus.Busy)
        {
            lock (_gate)
            {
                _abandoned = true;
            }

            SafeCancel(_readCts);
        }

        LiveTraceFileAccessState? drainFailureAccessState = drained.ReadResult.Status switch
        {
            TraceReadStatus.Missing => LiveTraceFileAccessState.Missing,
            TraceReadStatus.AccessDenied => LiveTraceFileAccessState.AccessDenied,
            TraceReadStatus.Unavailable => LiveTraceFileAccessState.Unavailable,
            TraceReadStatus.TransientError => LiveTraceFileAccessState.Unavailable,
            TraceReadStatus.Truncated => LiveTraceFileAccessState.Unknown,
            TraceReadStatus.Replaced => LiveTraceFileAccessState.Unknown,
            TraceReadStatus.InvalidPath => LiveTraceFileAccessState.Unknown,
            _ => null
        };
        if (drainFailureAccessState.HasValue)
        {
            lock (_gate)
            {
                if (!_disposed)
                {
                    _fileAccessState = drainFailureAccessState.Value;
                }
            }
        }

        string failureReason = timedOut
            ? "Final drain timed out before completing."
            : (string.IsNullOrWhiteSpace(drained.ReadResult.Message)
                ? "Final drain did not complete."
                : drained.ReadResult.Message.Trim());

        return FinalizeIncompleteAfterDrainFailure(failureReason, stopContext, drained.Events);
    }

    private LiveTraceStreamSnapshot? TryFinalizeAfterPollExit(string? stopContext)
    {
        LiveTraceStreamSnapshot? updated = null;
        bool emit = false;

        lock (_gate)
        {
            if (!_finalized && !_disposed)
            {
                return null;
            }

            if (_terminalDiscontinuity && !_disposed)
            {
                string prefix = string.IsNullOrWhiteSpace(stopContext) ? "Trace stopped" : stopContext!.Trim();
                string issue = _lastIssue ?? "Trace file discontinuity stopped live reading.";
                string message = prefix + " (incomplete): " + issue + " " +
                                 FormatRetainedCount(_eventsParsed, _truncatedEventCount) + " for inspection.";
                updated = BuildSnapshotLocked(
                    LiveTraceStreamStatus.Incomplete,
                    isError: true,
                    isWarning: false,
                    isFinalized: true,
                    message);
                _snapshot = updated;
                emit = true;
            }
            else
            {
                updated = _snapshot;
            }
        }

        if (emit && updated is not null)
        {
            RaiseStateChangedSafely(updated);
        }

        return updated;
    }

    private LiveTraceStreamSnapshot FinalizeAbandonedOnTimeout(string reason, string? stopContext)
    {
        lock (_gate)
        {
            _abandoned = true;
        }

        SafeCancel(_readCts);
        return FinalizeIncompleteAfterDrainFailure(reason, stopContext, Array.Empty<TraceEvent>());
    }

    private LiveTraceStreamSnapshot FinalizeIncompleteAfterDrainFailure(
        string reason,
        string? stopContext,
        IReadOnlyList<TraceEvent> alreadyDrainedEvents)
    {
        if (alreadyDrainedEvents.Count > 0)
        {
            EmitEventsInBatches(
                alreadyDrainedEvents,
                LiveTraceStreamStatus.Draining,
                isError: true,
                isWarning: false,
                isFinalized: false,
                reason,
                allowWhenAbandoned: true);
        }

        IReadOnlyList<TraceEvent> flushed = FlushParserOnce();
        if (flushed.Count > 0)
        {
            EmitEventsInBatches(
                flushed,
                LiveTraceStreamStatus.Draining,
                isError: true,
                isWarning: false,
                isFinalized: false,
                reason,
                allowWhenAbandoned: true);
        }

        LiveTraceStreamSnapshot finalSnapshot;
        bool emit;
        lock (_gate)
        {
            _finalized = true;
            _stoppedAtUtc ??= _utcNow();
            string message = BuildIncompleteSummary(reason, _eventsParsed, _truncatedEventCount, stopContext);
            finalSnapshot = BuildSnapshotLocked(
                LiveTraceStreamStatus.Incomplete,
                isError: true,
                isWarning: false,
                isFinalized: true,
                message);
            _snapshot = finalSnapshot;
            emit = !_disposed;
        }

        if (emit)
        {
            RaiseStateChangedSafely(finalSnapshot);
        }

        return finalSnapshot;
    }

    private bool TryFeedParser(string text, out IReadOnlyList<TraceEvent> events)
    {
        events = Array.Empty<TraceEvent>();
        lock (_parserGate)
        {
            if (_parserFlushed || ShouldExitLoop())
            {
                return true;
            }

            try
            {
                events = _session.Parser.Feed(text);
                return true;
            }
            catch
            {
                return false;
            }
        }
    }

    private IReadOnlyList<TraceEvent> FlushParserOnce()
    {
        lock (_parserGate)
        {
            if (_parserFlushed)
            {
                return Array.Empty<TraceEvent>();
            }

            _parserFlushed = true;
            try
            {
                return _session.Parser.Flush();
            }
            catch
            {
                return Array.Empty<TraceEvent>();
            }
        }
    }

    private void EmitEventsInBatches(
        IReadOnlyList<TraceEvent> events,
        LiveTraceStreamStatus status,
        bool isError,
        bool isWarning,
        bool isFinalized,
        string statusText,
        bool allowWhenAbandoned = false)
    {
        if (events.Count == 0)
        {
            return;
        }

        int offset = 0;
        while (offset < events.Count)
        {
            int count = Math.Min(MaxEventsPerBatch, events.Count - offset);
            IReadOnlyList<TraceEvent> slice;
            if (offset == 0 && count == events.Count)
            {
                slice = events;
            }
            else
            {
                var array = new TraceEvent[count];
                for (int i = 0; i < count; i++)
                {
                    array[i] = events[offset + i];
                }

                slice = array;
            }

            int truncatedInBatch = 0;
            for (int i = 0; i < slice.Count; i++)
            {
                if (slice[i].IsTruncated)
                {
                    truncatedInBatch++;
                }
            }

            LiveTraceStreamSnapshot snapshot;
            bool emit;
            lock (_gate)
            {
                if (_disposed || _finalized || (!allowWhenAbandoned && _abandoned))
                {
                    return;
                }

                _eventsParsed += slice.Count;
                _truncatedEventCount += truncatedInBatch;
                snapshot = BuildSnapshotLocked(status, isError, isWarning, isFinalized, statusText);
                _snapshot = snapshot;
                emit = true;
            }

            if (emit)
            {
                try
                {
                    _onBatch(new LiveTraceBatch(_captureId, slice, snapshot));
                }
                catch
                {
                    // Never allow UI batch subscriber errors to tear down tracing or fault the background task.
                    return;
                }
            }

            offset += count;
        }
    }

    private bool ShouldExitLoop()
    {
        lock (_gate)
        {
            return _stopRequested || _abandoned || _disposed || _finalized;
        }
    }

    private LiveTraceStreamSnapshot BuildSnapshotLocked(
        LiveTraceStreamStatus status,
        bool isError,
        bool isWarning,
        bool isFinalized,
        string statusText)
    {
        TraceExportSourceMetadata? exportMetadata = isFinalized
            ? _baseline.CaptureExportMetadata(
                isComplete: status == LiveTraceStreamStatus.Completed,
                incompleteReason: status == LiveTraceStreamStatus.Completed ? null : statusText)
            : null;

        return new LiveTraceStreamSnapshot(
            _captureId,
            status,
            _baseline.Info.Target,
            _baseline.Info,
            _startedAtUtc,
            _stoppedAtUtc,
            _bytesRead,
            _currentOffset,
            _eventsParsed,
            _truncatedEventCount,
            isError,
            isWarning,
            isFinalized,
            statusText,
            exportMetadata,
            _fileAccessState);
    }

    private void RaiseStateChangedSafely(LiveTraceStreamSnapshot snapshot)
    {
        try
        {
            _onStateChanged(snapshot);
        }
        catch
        {
            // Keep server trace control isolated from live-display subscriber exceptions.
        }
    }

    private static async Task<bool> WaitWithTimeoutAsync(Task task, TimeSpan timeout)
    {
        if (timeout <= TimeSpan.Zero)
        {
            return task.IsCompleted;
        }

        using var delayCts = new CancellationTokenSource();
        Task delayTask = Task.Delay(timeout, delayCts.Token);
        Task completed = await Task.WhenAny(task, delayTask).ConfigureAwait(false);
        if (ReferenceEquals(completed, task))
        {
            delayCts.Cancel();
            return true;
        }

        return false;
    }

    private static string FormatRetainedCount(int eventsParsed, int truncatedEventCount)
    {
        string baseText = eventsParsed == 1
            ? "1 event retained"
            : eventsParsed.ToString(CultureInfo.InvariantCulture) + " events retained";
        if (truncatedEventCount > 0)
        {
            return baseText + " (" + truncatedEventCount.ToString(CultureInfo.InvariantCulture) + " truncated)";
        }

        return baseText;
    }

    private static string BuildIncompleteSummary(
        string reason,
        int eventsParsed,
        int truncatedEventCount,
        string? stopContext = null)
    {
        string prefix = string.IsNullOrWhiteSpace(stopContext) ? "Capture incomplete" : stopContext!.Trim() + " (incomplete)";
        return prefix + ": " + reason.Trim() + " " + FormatRetainedCount(eventsParsed, truncatedEventCount) + " for inspection.";
    }

    private static void SafeCancel(CancellationTokenSource? cts)
    {
        if (cts is null)
        {
            return;
        }

        try
        {
            cts.Cancel();
        }
        catch (ObjectDisposedException)
        {
        }
    }
}

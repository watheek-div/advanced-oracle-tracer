using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Threading;
using System.Threading.Tasks;
using OracleTracer.Connection;
using OracleTracer.Paths;
using OracleTracer.Reading;
using OracleTracer.Sessions;
using OracleTracer.Tracing;

namespace OracleTracer.Features.TraceControl;

public sealed class LiveTraceController : IDisposable
{
    public static readonly TimeSpan DefaultOperationTimeout =
        TimeSpan.FromSeconds(OracleConnectionSettings.DefaultConnectionTimeoutSeconds);

    public static readonly TimeSpan DefaultCloseCleanupTimeout = TimeSpan.FromSeconds(4);

    private const string UnconfirmedOwnershipNote =
        "Automatic stop is disabled because trace ownership could not be confirmed; verify manually with a DBA before disabling.";

    private readonly ConnectionCoordinator _coordinator;
    private readonly Func<TracePathAccessPolicy> _getPathPolicy;
    private readonly TracePathResolver _pathResolver;
    private readonly ITraceFileSource? _traceFileSource;
    private readonly Func<TimeSpan, CancellationToken, Task> _delayAsync;
    private readonly Func<TimeSpan, CancellationToken, Task>? _livePollDelayAsync;
    private readonly TimeSpan _operationTimeout;
    private readonly TimeSpan _closeCleanupTimeout;
    private readonly TimeSpan _livePollInterval;
    private readonly TimeSpan _finalDrainTimeout;
    private readonly Func<DateTimeOffset> _utcNow;
    private readonly object _gate = new();

    private TraceControlPhase _phase = TraceControlPhase.Idle;
    private TraceTargetPin? _activeTarget;
    private TraceStartOptions? _activeOptions;
    private LiveTraceBaseline? _retainedBaseline;
    private LiveTraceEventStream? _activeStream;
    private LiveTraceStreamSnapshot? _lastStreamSnapshot;
    private TraceControlStateSnapshot _snapshot = TraceControlStateSnapshot.Idle();

    private long _traceInstanceId;
    private long _sessionTraceStateSequence;
    private SessionTraceStateObservation? _latestSessionTraceState;
    private bool _enableInvocationStarted;
    private bool _enableConfirmed;
    private bool _allowDisable;
    private bool _stopRequested;
    private bool _pathFailureActive;
    private bool _isCleanupRunning;
    private bool _disposed;

    private CancellationTokenSource? _startCts;
    private CancellationTokenSource? _timerCts;
    private Task<TraceControlOperationResult>? _inFlightStartTask;
    private Task<TraceControlOperationResult>? _inFlightStopTask;

    public event EventHandler<TraceControlStateSnapshot>? StateChanged;
    public event EventHandler<LiveTraceStreamSnapshot>? LiveStreamStateChanged;
    public event EventHandler<LiveTraceBatch>? LiveEventsReceived;
    public event EventHandler<SessionTraceStateObservation>? SessionTraceStateObserved;

    public LiveTraceController(
        ConnectionCoordinator coordinator,
        Func<TracePathAccessPolicy> getPathPolicy,
        ITraceFileProbe? traceFileProbe = null,
        ITraceFileSource? traceFileSource = null,
        Func<TimeSpan, CancellationToken, Task>? delayAsync = null,
        TimeSpan? operationTimeout = null,
        TimeSpan? closeCleanupTimeout = null,
        Func<TimeSpan, CancellationToken, Task>? livePollDelayAsync = null,
        TimeSpan? livePollInterval = null,
        TimeSpan? finalDrainTimeout = null,
        Func<DateTimeOffset>? utcNow = null)
    {
        _coordinator = coordinator ?? throw new ArgumentNullException(nameof(coordinator));
        _getPathPolicy = getPathPolicy ?? throw new ArgumentNullException(nameof(getPathPolicy));
        _pathResolver = new TracePathResolver(traceFileProbe);
        _traceFileSource = traceFileSource;
        _delayAsync = delayAsync ?? Task.Delay;
        _livePollDelayAsync = livePollDelayAsync;
        _operationTimeout = operationTimeout.HasValue && operationTimeout.Value > TimeSpan.Zero
            ? operationTimeout.Value
            : DefaultOperationTimeout;
        _closeCleanupTimeout = closeCleanupTimeout.HasValue && closeCleanupTimeout.Value > TimeSpan.Zero
            ? closeCleanupTimeout.Value
            : DefaultCloseCleanupTimeout;
        _livePollInterval = livePollInterval.HasValue && livePollInterval.Value >= TimeSpan.Zero
            ? livePollInterval.Value
            : LiveTraceEventStream.DefaultPollInterval;
        _finalDrainTimeout = finalDrainTimeout.HasValue && finalDrainTimeout.Value > TimeSpan.Zero
            ? finalDrainTimeout.Value
            : LiveTraceEventStream.DefaultFinalDrainTimeout;
        _utcNow = utcNow ?? (() => DateTimeOffset.UtcNow);
    }

    public TraceControlStateSnapshot Snapshot
    {
        get
        {
            lock (_gate)
            {
                return _snapshot;
            }
        }
    }

    public TraceControlPhase Phase
    {
        get
        {
            lock (_gate)
            {
                return _phase;
            }
        }
    }

    public LiveTraceBaseline? RetainedBaseline
    {
        get
        {
            lock (_gate)
            {
                return _retainedBaseline;
            }
        }
    }

    public TimeSpan CloseCleanupTimeout => _closeCleanupTimeout;

    public TimeSpan FinalDrainTimeout => _finalDrainTimeout;

    public LiveTraceStreamSnapshot? LiveStreamSnapshot
    {
        get
        {
            lock (_gate)
            {
                return _lastStreamSnapshot;
            }
        }
    }

    public bool IsLiveStreamActiveOrDraining
    {
        get
        {
            lock (_gate)
            {
                return _phase == TraceControlPhase.Starting ||
                       _phase == TraceControlPhase.Tracing ||
                       _phase == TraceControlPhase.Stopping ||
                       (_activeStream is not null && !_activeStream.IsFinished);
            }
        }
    }

    public long TraceInstanceId
    {
        get
        {
            lock (_gate)
            {
                return _traceInstanceId;
            }
        }
    }

    public long SessionTraceStateSequence
    {
        get
        {
            lock (_gate)
            {
                return _sessionTraceStateSequence;
            }
        }
    }

    public SessionTraceStateObservation? LatestSessionTraceState
    {
        get
        {
            lock (_gate)
            {
                return _latestSessionTraceState;
            }
        }
    }

    public bool IsTransitioning
    {
        get
        {
            lock (_gate)
            {
                return _phase == TraceControlPhase.Starting ||
                       _phase == TraceControlPhase.Stopping ||
                       _isCleanupRunning;
            }
        }
    }

    public bool NeedsCloseCleanup
    {
        get
        {
            lock (_gate)
            {
                return _phase == TraceControlPhase.Starting ||
                       _phase == TraceControlPhase.Tracing ||
                       _phase == TraceControlPhase.Stopping;
            }
        }
    }

    public Task<TraceControlOperationResult> StartTraceAsync(
        TraceTargetPin? target,
        OracleSessionInfo? selectedSessionSnapshot,
        TraceStartOptions? options,
        CancellationToken externalCancellation = default)
    {
        TraceStartOptions effectiveOptions = options ?? new TraceStartOptions();
        LiveTraceEventStream? previousStreamToAbort = null;
        LiveTraceBaseline? previousBaselineToDispose = null;
        CancellationTokenSource startCts;
        long instanceId;
        TraceControlStateSnapshot startingSnapshot;

        lock (_gate)
        {
            if (_disposed)
            {
                return Task.FromResult(new TraceControlOperationResult(
                    TraceControlOperationStatus.Rejected,
                    TraceControlPhase.Idle,
                    "Trace control has been disposed."));
            }

            if (_phase == TraceControlPhase.Unconfirmed)
            {
                return Task.FromResult(new TraceControlOperationResult(
                    TraceControlOperationStatus.Rejected,
                    _phase,
                    "Resolve or clear the previous unconfirmed trace warning before starting a new trace.",
                    _activeTarget,
                    _retainedBaseline?.Info,
                    _snapshot.RecoveryGuidance));
            }

            if (_phase != TraceControlPhase.Idle)
            {
                return Task.FromResult(new TraceControlOperationResult(
                    TraceControlOperationStatus.Rejected,
                    _phase,
                    "A trace operation is already active or in progress.",
                    _activeTarget,
                    _retainedBaseline?.Info));
            }

            if (target is null || !target.HasValidIds)
            {
                return Task.FromResult(new TraceControlOperationResult(
                    TraceControlOperationStatus.Rejected,
                    TraceControlPhase.Idle,
                    "Select a valid dedicated user session before starting trace."));
            }

            if (!_coordinator.IsConnected || _coordinator.IsDisconnecting)
            {
                return Task.FromResult(new TraceControlOperationResult(
                    TraceControlOperationStatus.Rejected,
                    TraceControlPhase.Idle,
                    "Connect to an Oracle database before starting trace."));
            }

            if (_coordinator.ConnectionGeneration != target.ConnectionGeneration ||
                !target.MatchesIdentity(_coordinator.Identity))
            {
                return Task.FromResult(new TraceControlOperationResult(
                    TraceControlOperationStatus.Rejected,
                    TraceControlPhase.Idle,
                    "The selected session belongs to a stale connection or instance. Refresh sessions and try again.",
                    target));
            }

            if (_coordinator.IsOperationActive)
            {
                return Task.FromResult(new TraceControlOperationResult(
                    TraceControlOperationStatus.Rejected,
                    TraceControlPhase.Idle,
                    "Another database operation is already running on this connection. Wait for it to finish and try again.",
                    target));
            }

            if (selectedSessionSnapshot is not null)
            {
                string? clientRejection = ValidateClientSessionSnapshot(selectedSessionSnapshot);
                if (clientRejection is not null)
                {
                    return Task.FromResult(new TraceControlOperationResult(
                        TraceControlOperationStatus.Rejected,
                        TraceControlPhase.Idle,
                        clientRejection,
                        target));
                }
            }

            if (_activeStream is not null && !_activeStream.IsFinished)
            {
                return Task.FromResult(new TraceControlOperationResult(
                    TraceControlOperationStatus.Rejected,
                    _phase,
                    "Wait for the previous live trace stream to finish draining before starting a new trace.",
                    _activeTarget,
                    _retainedBaseline?.Info));
            }

            if (externalCancellation.IsCancellationRequested)
            {
                return Task.FromResult(new TraceControlOperationResult(
                    TraceControlOperationStatus.Canceled,
                    TraceControlPhase.Idle,
                    "Start trace was canceled before validation began.",
                    target));
            }

            previousStreamToAbort = _activeStream;
            _activeStream = null;
            previousBaselineToDispose = _retainedBaseline;
            _retainedBaseline = null;

            instanceId = ++_traceInstanceId;
            _phase = TraceControlPhase.Starting;
            _activeTarget = target;
            _activeOptions = effectiveOptions;
            _enableInvocationStarted = false;
            _enableConfirmed = false;
            _allowDisable = false;
            _stopRequested = false;
            _pathFailureActive = false;
            startCts = externalCancellation.CanBeCanceled
                ? CancellationTokenSource.CreateLinkedTokenSource(externalCancellation)
                : new CancellationTokenSource();
            _startCts = startCts;

            startingSnapshot = new TraceControlStateSnapshot(
                TraceControlPhase.Starting,
                "Validating " + target.DisplayLabel + " and capturing baseline before enabling…",
                null,
                target,
                effectiveOptions,
                null,
                canAttemptStop: true,
                canCheckStatus: false,
                canClearWarning: false,
                isError: false,
                isPending: true,
                autoStopDeadlineUtc: null);
            _snapshot = startingSnapshot;
        }

        previousStreamToAbort?.AbortForDispose();
        previousBaselineToDispose?.Dispose();
        RaiseStateChanged(startingSnapshot);

        Task<TraceControlOperationResult> startTask = ExecuteStartAsync(
            instanceId,
            target,
            effectiveOptions,
            startCts);

        lock (_gate)
        {
            if (_traceInstanceId == instanceId)
            {
                _inFlightStartTask = startTask;
            }
        }

        return startTask;
    }

    public Task<TraceControlOperationResult> StopTraceAsync(
        TraceStopReason reason = TraceStopReason.Manual,
        TimeSpan? timeoutOverride = null)
    {
        TimeSpan effectiveTimeout = timeoutOverride.HasValue && timeoutOverride.Value > TimeSpan.Zero
            ? timeoutOverride.Value
            : _operationTimeout;

        return StopCoreAsync(reason, effectiveTimeout, joinInFlightStop: false);
    }

    public Task<TraceControlOperationResult> StopForConnectionReleaseAsync(
        TraceStopReason reason,
        TimeSpan boundedTimeout)
    {
        TimeSpan effectiveTimeout = boundedTimeout > TimeSpan.Zero ? boundedTimeout : _closeCleanupTimeout;
        return StopCoreAsync(reason, effectiveTimeout, joinInFlightStop: true);
    }

    public async Task<TraceControlOperationResult> CheckStatusAsync(CancellationToken externalCancellation = default)
    {
        TraceTargetPin target;
        bool allowDisable;
        long instanceId;

        lock (_gate)
        {
            if (_disposed)
            {
                return new TraceControlOperationResult(
                    TraceControlOperationStatus.Rejected,
                    _phase,
                    "Trace control has been disposed.");
            }

            if (_phase != TraceControlPhase.Unconfirmed && _phase != TraceControlPhase.Tracing)
            {
                return new TraceControlOperationResult(
                    TraceControlOperationStatus.Rejected,
                    _phase,
                    "There is no active or unconfirmed trace session to check.");
            }

            if (_activeTarget is null)
            {
                return new TraceControlOperationResult(
                    TraceControlOperationStatus.Rejected,
                    _phase,
                    "No target session is pinned for status verification.");
            }

            if (!_coordinator.IsConnected || _coordinator.IsDisconnecting)
            {
                return new TraceControlOperationResult(
                    TraceControlOperationStatus.Rejected,
                    _phase,
                    "Cannot check trace status while disconnected from Oracle.",
                    _activeTarget,
                    _retainedBaseline?.Info,
                    _snapshot.RecoveryGuidance);
            }

            if (_coordinator.ConnectionGeneration != _activeTarget.ConnectionGeneration)
            {
                return new TraceControlOperationResult(
                    TraceControlOperationStatus.Rejected,
                    _phase,
                    "Cannot verify the pinned session on a different connection generation. Verify manually with a DBA.",
                    _activeTarget,
                    _retainedBaseline?.Info,
                    _snapshot.RecoveryGuidance);
            }

            if (_coordinator.IsOperationActive)
            {
                return new TraceControlOperationResult(
                    TraceControlOperationStatus.Rejected,
                    _phase,
                    "Another database operation is currently running on this connection. Try again when it completes.",
                    _activeTarget,
                    _retainedBaseline?.Info,
                    _snapshot.RecoveryGuidance);
            }

            target = _activeTarget;
            allowDisable = HasConfirmedOwnershipLocked();
            instanceId = _traceInstanceId;
        }

        OracleOperationResult<SessionServerSnapshot> queryResult =
            await _coordinator.RunExclusiveDatabaseOperationAsync(
                target.ConnectionGeneration,
                "trace status check",
                (conn, ct) => conn.QuerySessionStateAsync(target.Sid, ct),
                _operationTimeout,
                externalCancellation).ConfigureAwait(false);

        return await ApplyStatusCheckOutcomeAsync(instanceId, target, allowDisable, queryResult).ConfigureAwait(false);
    }

    public void ClearStalePathFailure()
    {
        TraceControlStateSnapshot? snapshot = null;
        lock (_gate)
        {
            if (_disposed || !_pathFailureActive || _phase != TraceControlPhase.Idle)
            {
                return;
            }

            _pathFailureActive = false;
            snapshot = TraceControlStateSnapshot.Idle();
            _snapshot = snapshot;
        }

        if (snapshot is not null)
        {
            RaiseStateChanged(snapshot);
        }
    }

    public TraceControlOperationResult ClearWarning()
    {
        TraceControlStateSnapshot snapshot;
        TraceTargetPin? previousTarget;
        TraceBaselineInfo? retainedInfo;
        LiveTraceEventStream? streamToAbort;

        lock (_gate)
        {
            if (_phase != TraceControlPhase.Unconfirmed)
            {
                return new TraceControlOperationResult(
                    TraceControlOperationStatus.Rejected,
                    _phase,
                    "There is no unconfirmed trace warning to clear.");
            }

            if (_isCleanupRunning)
            {
                return new TraceControlOperationResult(
                    TraceControlOperationStatus.Rejected,
                    _phase,
                    "Wait for the active cleanup attempt to finish before clearing the warning.");
            }

            previousTarget = _activeTarget;
            retainedInfo = _retainedBaseline?.Info;
            streamToAbort = _activeStream;
            CancelTimerLocked();
            _phase = TraceControlPhase.Idle;
            _activeTarget = null;
            _activeOptions = null;
            _enableInvocationStarted = false;
            _enableConfirmed = false;
            _allowDisable = false;
            _stopRequested = false;
            _traceInstanceId++;
            snapshot = TraceControlStateSnapshot.Idle(
                "Unconfirmed trace warning acknowledged and cleared by user. Verify on Oracle if unsure.",
                retainedInfo);
            _snapshot = snapshot;
        }

        streamToAbort?.AbortAndFlushBuffered("Warning cleared by user; live reading stopped.");
        RaiseStateChanged(snapshot);
        return new TraceControlOperationResult(
            TraceControlOperationStatus.Cleared,
            TraceControlPhase.Idle,
            snapshot.StatusText,
            previousTarget,
            retainedInfo);
    }

    public void ClearRetainedBaseline()
    {
        LiveTraceEventStream? streamToAbort = null;
        LiveTraceBaseline? toDispose = null;
        TraceControlStateSnapshot? snapshot = null;

        lock (_gate)
        {
            if (_phase != TraceControlPhase.Idle || (_activeStream is not null && !_activeStream.IsFinished))
            {
                return;
            }

            streamToAbort = _activeStream;
            _activeStream = null;
            _lastStreamSnapshot = null;
            toDispose = _retainedBaseline;
            _retainedBaseline = null;
            if (toDispose is not null)
            {
                snapshot = TraceControlStateSnapshot.Idle();
                _snapshot = snapshot;
            }
        }

        streamToAbort?.AbortForDispose();
        toDispose?.Dispose();
        if (snapshot is not null)
        {
            RaiseStateChanged(snapshot);
        }
    }

    public void NotifyConnectionLost(long connectionGeneration, string? safeReason = null)
    {
        TraceControlStateSnapshot? unconfirmedSnapshot = null;
        CancellationTokenSource? startCtsToCancel = null;
        long streamInstanceId = 0;
        bool drainStream = false;

        lock (_gate)
        {
            if (_disposed || _activeTarget is null)
            {
                return;
            }

            if (_activeTarget.ConnectionGeneration != connectionGeneration)
            {
                return;
            }

            if (_phase == TraceControlPhase.Idle)
            {
                return;
            }

            if (_phase == TraceControlPhase.Starting && !_enableInvocationStarted)
            {
                _stopRequested = true;
                startCtsToCancel = _startCts;
            }
            else if (_phase == TraceControlPhase.Tracing ||
                     _phase == TraceControlPhase.Stopping ||
                     (_phase == TraceControlPhase.Starting && _enableInvocationStarted))
            {
                CancelTimerLocked();
                _phase = TraceControlPhase.Unconfirmed;
                if (_activeStream is not null && !_activeStream.IsFinished)
                {
                    streamInstanceId = _activeStream.CaptureId;
                    drainStream = true;
                }

                string detail = string.IsNullOrWhiteSpace(safeReason)
                    ? "Connection lost while trace state was active."
                    : safeReason!.Trim();
                if (!HasConfirmedOwnershipLocked())
                {
                    detail = detail + " " + UnconfirmedOwnershipNote;
                }
                string guidance = TraceControlOperationResult.BuildRecoveryGuidance(_activeTarget);
                unconfirmedSnapshot = new TraceControlStateSnapshot(
                    TraceControlPhase.Unconfirmed,
                    "Unconfirmed trace on " + _activeTarget.DisplayLabel + ": " + detail,
                    guidance,
                    _activeTarget,
                    _activeOptions,
                    _retainedBaseline?.Info,
                    canAttemptStop: false,
                    canCheckStatus: false,
                    canClearWarning: true,
                    isError: true,
                    isPending: false,
                    autoStopDeadlineUtc: null);
                _snapshot = unconfirmedSnapshot;
            }
        }

        SafeCancel(startCtsToCancel);
        if (unconfirmedSnapshot is not null)
        {
            RaiseStateChanged(unconfirmedSnapshot);
        }

        if (drainStream)
        {
            _ = StopAndDrainStreamBackgroundAsync(streamInstanceId, _finalDrainTimeout, "Connection lost");
        }
    }

    public void NotifyDisconnected(long connectionGeneration)
    {
        TraceControlStateSnapshot? updatedSnapshot = null;
        LiveTraceEventStream? streamToAbort = null;
        lock (_gate)
        {
            if (_disposed || _activeTarget is null)
            {
                return;
            }

            if (_activeTarget.ConnectionGeneration != connectionGeneration)
            {
                return;
            }

            if (_phase != TraceControlPhase.Unconfirmed)
            {
                return;
            }

            if (_activeStream is not null && !_activeStream.IsFinished)
            {
                streamToAbort = _activeStream;
            }

            _enableConfirmed = false;
            _allowDisable = false;
            updatedSnapshot = new TraceControlStateSnapshot(
                TraceControlPhase.Unconfirmed,
                _snapshot.StatusText,
                _snapshot.RecoveryGuidance,
                _activeTarget,
                _activeOptions,
                _retainedBaseline?.Info,
                canAttemptStop: false,
                canCheckStatus: false,
                canClearWarning: !_isCleanupRunning,
                isError: true,
                isPending: false,
                autoStopDeadlineUtc: null);
            _snapshot = updatedSnapshot;
        }

        if (updatedSnapshot is not null)
        {
            RaiseStateChanged(updatedSnapshot);
        }

        streamToAbort?.AbortAndFlushBuffered("Disconnected before trace stop could be confirmed; live reading stopped.");
    }

    public async Task NotifySessionsRefreshedAsync(
        long connectionGeneration,
        DatabaseIdentity identity,
        IReadOnlyList<OracleSessionInfo> sessions)
    {
        TraceTargetPin target;
        lock (_gate)
        {
            if (_disposed || _phase != TraceControlPhase.Tracing || _activeTarget is null)
            {
                return;
            }

            if (!_activeTarget.MatchesIdentity(identity) ||
                _activeTarget.ConnectionGeneration != connectionGeneration)
            {
                return;
            }

            target = _activeTarget;
        }

        bool foundExact = false;
        if (sessions is not null)
        {
            for (int i = 0; i < sessions.Count; i++)
            {
                OracleSessionInfo session = sessions[i];
                if (session is not null &&
                    session.Sid == target.Sid &&
                    session.SerialNumber == target.SerialNumber)
                {
                    foundExact = true;
                    break;
                }
            }
        }

        if (foundExact)
        {
            return;
        }

        // Session disappeared or SID was reused in the refreshed list; confirm directly on server.
        await CheckStatusAsync().ConfigureAwait(false);
    }

    public void Dispose()
    {
        CancellationTokenSource? startCts;
        CancellationTokenSource? timerCts;
        LiveTraceEventStream? stream;
        LiveTraceBaseline? baseline;

        lock (_gate)
        {
            if (_disposed)
            {
                return;
            }

            _disposed = true;
            _stopRequested = true;
            _enableConfirmed = false;
            _allowDisable = false;
            _traceInstanceId++;
            startCts = _startCts;
            _startCts = null;
            timerCts = _timerCts;
            _timerCts = null;
            stream = _activeStream;
            _activeStream = null;
            baseline = _retainedBaseline;
            _retainedBaseline = null;
        }

        stream?.AbortForDispose();
        SafeCancel(startCts);
        SafeCancel(timerCts);
        baseline?.Dispose();
    }

    private async Task<TraceControlOperationResult> ExecuteStartAsync(
        long instanceId,
        TraceTargetPin target,
        TraceStartOptions options,
        CancellationTokenSource startCts)
    {
        LiveTraceBaseline? createdBaseline = null;
        bool retainBaseline = false;

        try
        {
            // Step 1: Initial server-side validation before touching the filesystem.
            OracleOperationResult<SessionServerSnapshot> initialQuery =
                await _coordinator.RunExclusiveDatabaseOperationAsync(
                    target.ConnectionGeneration,
                    "session validation",
                    (conn, ct) => conn.QuerySessionStateAsync(target.Sid, ct),
                    _operationTimeout,
                    startCts.Token).ConfigureAwait(false);

            if (!initialQuery.IsSuccess)
            {
                return FinishStartFailureBeforeEnable(
                    instanceId,
                    initialQuery.Status == OracleOperationStatus.Canceled
                        ? TraceControlOperationStatus.Canceled
                        : TraceControlOperationStatus.Failed,
                    initialQuery.Message,
                    target);
            }

            TryEmitObservedTraceStateFromSnapshot(instanceId, target, initialQuery.Value);

            string? initialRejection = ValidateServerSnapshotForEnable(
                target,
                initialQuery.Value,
                requireTraceFile: true,
                out OracleSessionStateRow? initialRow);
            if (initialRejection is not null || initialRow is null)
            {
                return FinishStartFailureBeforeEnable(
                    instanceId,
                    TraceControlOperationStatus.Rejected,
                    initialRejection ?? "Target session validation failed.",
                    target);
            }

            TraceTargetPin resolvedTarget = target.WithOriginalTraceFile(initialRow.TraceFile);
            if (IsStartCanceledOrStopped(instanceId, startCts))
            {
                return FinishStartFailureBeforeEnable(
                    instanceId,
                    TraceControlOperationStatus.Canceled,
                    "Start trace was canceled before resolving the trace path.",
                    resolvedTarget);
            }

            // Step 2: Resolve trace path using the existing authorized TracePathResolver.
            TracePathAccessPolicy policy = _getPathPolicy() ?? TracePathAccessPolicy.Disabled;
            TracePathResolutionResult pathResult = await _pathResolver
                .ResolveAsync(initialRow.ToSessionInfo(), policy, startCts.Token)
                .ConfigureAwait(false);

            if (IsStartCanceledOrStopped(instanceId, startCts))
            {
                return FinishStartFailureBeforeEnable(
                    instanceId,
                    TraceControlOperationStatus.Canceled,
                    "Start trace was canceled before baseline capture.",
                    resolvedTarget);
            }

            if ((pathResult.Status != TracePathResolutionStatus.Resolved &&
                 pathResult.Status != TracePathResolutionStatus.NotYetCreated) ||
                string.IsNullOrWhiteSpace(pathResult.ResolvedPath))
            {
                TraceControlOperationStatus status = pathResult.Status == TracePathResolutionStatus.Canceled
                    ? TraceControlOperationStatus.Canceled
                    : TraceControlOperationStatus.Rejected;
                string pathFailureMessage = pathResult.Status == TracePathResolutionStatus.NotConfigured
                    ? string.Empty
                    : pathResult.Message;
                return FinishStartPathFailureBeforeEnable(
                    instanceId,
                    status,
                    pathFailureMessage,
                    resolvedTarget);
            }

            // Step 3: Capture baseline offset (or WaitingForFile at offset 0) via IncrementalTraceReader BEFORE enable.
            var reader = new IncrementalTraceReader(pathResult.ResolvedPath!, null, _traceFileSource);
            TraceReadResult baselineRead = await reader.CaptureBaselineAsync(startCts.Token).ConfigureAwait(false);
            if (baselineRead.Status != TraceReadStatus.BaselineRecorded &&
                baselineRead.Status != TraceReadStatus.WaitingForFile)
            {
                reader.Dispose();
                TraceControlOperationStatus status = baselineRead.Status == TraceReadStatus.Canceled
                    ? TraceControlOperationStatus.Canceled
                    : TraceControlOperationStatus.Failed;
                return FinishStartFailureBeforeEnable(
                    instanceId,
                    status,
                    "Could not capture baseline trace offset before enabling: " + baselineRead.Message,
                    resolvedTarget);
            }

            bool fileWasAbsent = baselineRead.Status == TraceReadStatus.WaitingForFile;
            long initialOffset = fileWasAbsent ? 0 : baselineRead.InitialOffset;
            var baselineInfo = new TraceBaselineInfo(
                resolvedTarget,
                resolvedTarget.OriginalTraceFile,
                pathResult.ResolvedPath!,
                initialOffset,
                fileWasAbsent,
                pathResult.UsedDirectAccess,
                DateTimeOffset.UtcNow,
                reader.BoundIdentity?.ToString());
            createdBaseline = new LiveTraceBaseline(baselineInfo, reader, options.Binds);

            if (IsStartCanceledOrStopped(instanceId, startCts))
            {
                return FinishStartFailureBeforeEnable(
                    instanceId,
                    TraceControlOperationStatus.Canceled,
                    "Start trace was canceled after capturing baseline and before enabling.",
                    resolvedTarget);
            }

            // Step 4-6: Exclusive DB sequence — revalidate immediately before enable, invoke enable, verify state after.
            var sequence = new EnableSequenceOutcome();
            OracleOperationResult<EnableSequenceOutcome> sequenceResult =
                await _coordinator.RunExclusiveDatabaseOperationAsync(
                    resolvedTarget.ConnectionGeneration,
                    "start trace",
                    async (conn, ct) =>
                    {
                        sequence.PreSnapshot = await conn
                            .QuerySessionStateAsync(resolvedTarget.Sid, ct)
                            .ConfigureAwait(false);

                        string? revalidationError = ValidateServerSnapshotForEnable(
                            resolvedTarget,
                            sequence.PreSnapshot,
                            requireTraceFile: true,
                            out OracleSessionStateRow? preRow);
                        if (revalidationError is not null || preRow is null)
                        {
                            sequence.RejectionMessage = revalidationError ?? "Target session changed before enable.";
                            return sequence;
                        }

                        if (!string.Equals(preRow.TraceFile, resolvedTarget.OriginalTraceFile, StringComparison.Ordinal))
                        {
                            sequence.RejectionMessage =
                                "The target session trace file path changed during baseline capture. Retry Start trace.";
                            return sequence;
                        }

                        bool allowInvoke;
                        lock (_gate)
                        {
                            allowInvoke =
                                !_disposed &&
                                _traceInstanceId == instanceId &&
                                _phase == TraceControlPhase.Starting &&
                                !_stopRequested &&
                                !ct.IsCancellationRequested &&
                                !startCts.IsCancellationRequested;
                            if (allowInvoke)
                            {
                                _enableInvocationStarted = true;
                                _enableConfirmed = false;
                                _allowDisable = false;
                                _activeTarget = resolvedTarget;
                            }
                        }

                        if (!allowInvoke)
                        {
                            sequence.CanceledBeforeEnable = true;
                            return sequence;
                        }

                        sequence.EnableInvoked = true;
                        try
                        {
                            await conn.EnableSessionTraceAsync(
                                resolvedTarget.Sid,
                                resolvedTarget.SerialNumber,
                                options.Waits,
                                options.Binds,
                                ct).ConfigureAwait(false);
                            sequence.EnableSucceeded = true;
                        }
                        catch (Exception ex)
                        {
                            sequence.EnableException = ex;
                            if (OracleConnectionErrorMapper.IsSessionMissingError(ex))
                            {
                                return sequence;
                            }

                            if (!OracleConnectionErrorMapper.IsConnectionLossError(ex) &&
                                !ct.IsCancellationRequested)
                            {
                                try
                                {
                                    sequence.PostSnapshot = await conn
                                        .QuerySessionStateAsync(resolvedTarget.Sid, ct)
                                        .ConfigureAwait(false);
                                }
                                catch (Exception postEx)
                                {
                                    sequence.PostException = postEx;
                                }
                            }

                            return sequence;
                        }

                        try
                        {
                            sequence.PostSnapshot = await conn
                                .QuerySessionStateAsync(resolvedTarget.Sid, ct)
                                .ConfigureAwait(false);
                        }
                        catch (Exception postEx)
                        {
                            sequence.PostException = postEx;
                        }

                        return sequence;
                    },
                    _operationTimeout,
                    startCts.Token).ConfigureAwait(false);

            if (!sequence.EnableInvoked)
            {
                if (sequence.PreSnapshot is not null)
                {
                    TryEmitObservedTraceStateFromSnapshot(instanceId, resolvedTarget, sequence.PreSnapshot);
                }

                if (sequence.CanceledBeforeEnable)
                {
                    return FinishStartFailureBeforeEnable(
                        instanceId,
                        TraceControlOperationStatus.Canceled,
                        "Start trace was canceled before enabling on Oracle.",
                        resolvedTarget);
                }

                if (!string.IsNullOrEmpty(sequence.RejectionMessage))
                {
                    return FinishStartFailureBeforeEnable(
                        instanceId,
                        TraceControlOperationStatus.Rejected,
                        sequence.RejectionMessage!,
                        resolvedTarget);
                }

                // Wait: what if the outer coordinator returned TimedOut or Canceled while the delegate was between
                // checking allowInvoke and calling EnableSessionTraceAsync? Check _enableInvocationStarted under _gate!
                bool invokeStartedRace;
                lock (_gate)
                {
                    invokeStartedRace = _traceInstanceId == instanceId && _enableInvocationStarted;
                }

                if (!invokeStartedRace)
                {
                    TraceControlOperationStatus preStatus =
                        sequenceResult.Status == OracleOperationStatus.Canceled
                            ? TraceControlOperationStatus.Canceled
                            : TraceControlOperationStatus.Failed;
                    return FinishStartFailureBeforeEnable(
                        instanceId,
                        preStatus,
                        sequenceResult.Message,
                        resolvedTarget);
                }
            }

            // Enable was (or may have been) invoked on Oracle!
            if (!sequenceResult.IsSuccess)
            {
                retainBaseline = true;
                return EnterUnconfirmed(
                    instanceId,
                    resolvedTarget,
                    options,
                    createdBaseline,
                    allowDisable: false,
                    wasEnableInvoked: true,
                    observedEnabled: null,
                    "Enable trace outcome is uncertain (" + sequenceResult.Message + "). The trace may be active on Oracle. " +
                    UnconfirmedOwnershipNote);
            }

            if (sequence.EnableException is not null)
            {
                if (sequence.PostSnapshot is not null)
                {
                    TryEmitObservedTraceStateFromSnapshot(instanceId, resolvedTarget, sequence.PostSnapshot);
                }

                Exception enableEx = sequence.EnableException;
                string safeMessage = OracleConnectionErrorMapper.ToSafeTraceControlMessage(enableEx, "start trace");

                if (OracleConnectionErrorMapper.IsSessionMissingError(enableEx))
                {
                    return FinishStartSessionGone(
                        instanceId,
                        resolvedTarget,
                        "The target session exited before tracing could be enabled (ORA-00030).");
                }

                if (OracleConnectionErrorMapper.IsDefinitiveEnableRejection(enableEx))
                {
                    if (sequence.PostSnapshot is not null)
                    {
                        PostStateClassification postClass = ClassifyPostSnapshot(
                            resolvedTarget,
                            sequence.PostSnapshot,
                            out _);
                        if (postClass == PostStateClassification.SessionGone)
                        {
                            return FinishStartSessionGone(
                                instanceId,
                                resolvedTarget,
                                "The target session exited or its SID was reused during start trace.");
                        }

                        if (postClass == PostStateClassification.Enabled)
                        {
                            // Do NOT allow automatic disable: enable was rejected, so this trace may not be ours!
                            retainBaseline = true;
                            return EnterUnconfirmed(
                                instanceId,
                                resolvedTarget,
                                options,
                                createdBaseline,
                                allowDisable: false,
                                wasEnableInvoked: true,
                                observedEnabled: true,
                                safeMessage + " However, the session now reports SQL_TRACE = Enabled. " +
                                UnconfirmedOwnershipNote);
                        }
                    }

                    return FinishStartFailureBeforeEnable(
                        instanceId,
                        TraceControlOperationStatus.Failed,
                        safeMessage,
                        resolvedTarget);
                }

                // Uncertain enable exception (timeout, connection loss, unexpected error).
                bool? observedAfterError = null;
                if (sequence.PostSnapshot is not null)
                {
                    PostStateClassification postClass = ClassifyPostSnapshot(
                        resolvedTarget,
                        sequence.PostSnapshot,
                        out _);
                    if (postClass == PostStateClassification.SessionGone)
                    {
                        return FinishStartSessionGone(
                            instanceId,
                            resolvedTarget,
                            "The target session exited or its SID was reused before trace enable could be confirmed.");
                    }

                    if (postClass == PostStateClassification.Disabled)
                    {
                        return FinishStartFailureBeforeEnable(
                            instanceId,
                            TraceControlOperationStatus.Failed,
                            safeMessage + " Server confirmed SQL_TRACE remains Disabled.",
                            resolvedTarget);
                    }

                    if (postClass == PostStateClassification.Enabled)
                    {
                        observedAfterError = true;
                    }
                }

                retainBaseline = true;
                return EnterUnconfirmed(
                    instanceId,
                    resolvedTarget,
                    options,
                    createdBaseline,
                    allowDisable: false,
                    wasEnableInvoked: true,
                    observedEnabled: observedAfterError,
                    observedAfterError == true
                        ? safeMessage + " However, the session now reports SQL_TRACE = Enabled. " + UnconfirmedOwnershipNote
                        : safeMessage + " Trace enable outcome is uncertain. " + UnconfirmedOwnershipNote);
            }

            if (!sequence.EnableSucceeded)
            {
                retainBaseline = true;
                return EnterUnconfirmed(
                    instanceId,
                    resolvedTarget,
                    options,
                    createdBaseline,
                    allowDisable: false,
                    wasEnableInvoked: true,
                    observedEnabled: null,
                    "Enable command did not confirm completion. " + UnconfirmedOwnershipNote);
            }

            // Enable returned without error — inspect post-enable verification snapshot.
            if (sequence.PostException is not null || sequence.PostSnapshot is null)
            {
                string postMessage = sequence.PostException is not null
                    ? OracleConnectionErrorMapper.ToSafeTraceControlMessage(sequence.PostException, "post-enable check")
                    : "Post-enable verification returned no result.";
                retainBaseline = true;
                return EnterUnconfirmed(
                    instanceId,
                    resolvedTarget,
                    options,
                    createdBaseline,
                    allowDisable: false,
                    wasEnableInvoked: true,
                    observedEnabled: null,
                    "Enable command returned, but post-enable verification failed (" + postMessage + "). " +
                    UnconfirmedOwnershipNote);
            }

            PostStateClassification verified = ClassifyPostSnapshot(
                resolvedTarget,
                sequence.PostSnapshot,
                out OracleSessionStateRow? postRow);
            if (verified == PostStateClassification.Enabled)
            {
                RecordAndRaiseObservedTraceState(instanceId, resolvedTarget, isTraceEnabled: true);
            }
            else if (verified == PostStateClassification.Disabled)
            {
                RecordAndRaiseObservedTraceState(instanceId, resolvedTarget, isTraceEnabled: false);
            }

            switch (verified)
            {
                case PostStateClassification.Enabled:
                    TraceControlOperationResult enterResult = EnterTracing(
                        instanceId,
                        resolvedTarget,
                        options,
                        createdBaseline);
                    retainBaseline = enterResult.Phase == TraceControlPhase.Tracing;
                    return enterResult;

                case PostStateClassification.SessionGone:
                    return FinishStartSessionGone(
                        instanceId,
                        resolvedTarget,
                        "The target session exited or its SID was reused immediately after enabling trace.");

                case PostStateClassification.Disabled:
                    retainBaseline = true;
                    return EnterUnconfirmed(
                        instanceId,
                        resolvedTarget,
                        options,
                        createdBaseline,
                        allowDisable: false,
                        wasEnableInvoked: true,
                        observedEnabled: false,
                        "Enable command returned, but V$SESSION still reports SQL_TRACE = Disabled. " +
                        UnconfirmedOwnershipNote);

                case PostStateClassification.Unknown:
                    retainBaseline = true;
                    return EnterUnconfirmed(
                        instanceId,
                        resolvedTarget,
                        options,
                        createdBaseline,
                        allowDisable: false,
                        wasEnableInvoked: true,
                        observedEnabled: null,
                        "Enable command returned, but V$SESSION reported unrecognized SQL_TRACE state '" +
                        (postRow?.SqlTrace ?? OracleSessionInfo.UnknownValue) + "'. " +
                        UnconfirmedOwnershipNote);

                case PostStateClassification.Ambiguous:
                case PostStateClassification.IdentityMismatch:
                case PostStateClassification.TargetChanged:
                default:
                    retainBaseline = true;
                    return EnterUnconfirmed(
                        instanceId,
                        resolvedTarget,
                        options,
                        createdBaseline,
                        allowDisable: false,
                        wasEnableInvoked: true,
                        observedEnabled: null,
                        "Enable command returned, but post-enable verification could not confirm the exact target session. " +
                        UnconfirmedOwnershipNote);
            }
        }
        catch (OperationCanceledException)
        {
            bool invokeStarted;
            lock (_gate)
            {
                invokeStarted = _traceInstanceId == instanceId && _enableInvocationStarted;
            }

            if (!invokeStarted)
            {
                return FinishStartFailureBeforeEnable(
                    instanceId,
                    TraceControlOperationStatus.Canceled,
                    "Start trace was canceled before enabling on Oracle.",
                    target);
            }

            retainBaseline = true;
            return EnterUnconfirmed(
                instanceId,
                target,
                options,
                createdBaseline,
                allowDisable: false,
                wasEnableInvoked: true,
                observedEnabled: null,
                "Start trace was canceled while enable was in flight. " + UnconfirmedOwnershipNote);
        }
        catch (Exception)
        {
            bool invokeStarted;
            lock (_gate)
            {
                invokeStarted = _traceInstanceId == instanceId && _enableInvocationStarted;
            }

            if (!invokeStarted)
            {
                return FinishStartFailureBeforeEnable(
                    instanceId,
                    TraceControlOperationStatus.Failed,
                    "Start trace failed before enabling on Oracle due to an unexpected error.",
                    target);
            }

            retainBaseline = true;
            return EnterUnconfirmed(
                instanceId,
                target,
                options,
                createdBaseline,
                allowDisable: false,
                wasEnableInvoked: true,
                observedEnabled: null,
                "Start trace encountered an unexpected error after invoking enable. " + UnconfirmedOwnershipNote);
        }
        finally
        {
            if (!retainBaseline)
            {
                createdBaseline?.Dispose();
            }

            lock (_gate)
            {
                if (ReferenceEquals(_startCts, startCts))
                {
                    _startCts = null;
                }

                if (_traceInstanceId == instanceId)
                {
                    _inFlightStartTask = null;
                }
            }

            startCts.Dispose();
        }
    }

    private async Task<TraceControlOperationResult> StopCoreAsync(
        TraceStopReason reason,
        TimeSpan totalTimeout,
        bool joinInFlightStop)
    {
        var stopwatch = Stopwatch.StartNew();
        Task<TraceControlOperationResult>? pendingStartToWait = null;
        Task<TraceControlOperationResult>? pendingStopToJoin = null;
        CancellationTokenSource? startCtsToCancel = null;
        long startInstanceId = 0;
        long stopInstanceId = 0;

        lock (_gate)
        {
            if (_disposed)
            {
                return new TraceControlOperationResult(
                    TraceControlOperationStatus.Rejected,
                    _phase,
                    "Trace control has been disposed.");
            }

            if (_phase == TraceControlPhase.Idle)
            {
                return new TraceControlOperationResult(
                    TraceControlOperationStatus.Rejected,
                    TraceControlPhase.Idle,
                    "No trace session is currently active.");
            }

            if (_phase == TraceControlPhase.Stopping)
            {
                if (joinInFlightStop && _inFlightStopTask is not null)
                {
                    pendingStopToJoin = _inFlightStopTask;
                    stopInstanceId = _traceInstanceId;
                }
                else
                {
                    return new TraceControlOperationResult(
                        TraceControlOperationStatus.Rejected,
                        _phase,
                        "A stop trace operation is already in progress.",
                        _activeTarget,
                        _retainedBaseline?.Info);
                }
            }
            else if (_phase == TraceControlPhase.Starting)
            {
                _stopRequested = true;
                startCtsToCancel = _startCts;
                pendingStartToWait = _inFlightStartTask;
                startInstanceId = _traceInstanceId;
            }
            else if (_phase == TraceControlPhase.Unconfirmed && !HasConfirmedOwnershipLocked())
            {
                return new TraceControlOperationResult(
                    TraceControlOperationStatus.Rejected,
                    _phase,
                    UnconfirmedOwnershipNote,
                    _activeTarget,
                    _retainedBaseline?.Info,
                    _snapshot.RecoveryGuidance);
            }
        }

        if (pendingStopToJoin is not null)
        {
            Task completed = await Task.WhenAny(pendingStopToJoin, Task.Delay(totalTimeout)).ConfigureAwait(false);
            if (ReferenceEquals(completed, pendingStopToJoin))
            {
                return await pendingStopToJoin.ConfigureAwait(false);
            }

            return TransitionStuckToUnconfirmed(
                stopInstanceId,
                "Timed out waiting for the active stop trace operation to finish.");
        }

        if (pendingStartToWait is not null)
        {
            SafeCancel(startCtsToCancel);
            Task completed = await Task.WhenAny(pendingStartToWait, Task.Delay(totalTimeout)).ConfigureAwait(false);
            if (!ReferenceEquals(completed, pendingStartToWait))
            {
                bool enableStarted;
                TraceControlPhase currentPhase;
                TraceTargetPin? target;
                lock (_gate)
                {
                    enableStarted = _traceInstanceId == startInstanceId && _enableInvocationStarted;
                    currentPhase = _phase;
                    target = _activeTarget;
                }

                if (enableStarted && target is not null && currentPhase != TraceControlPhase.Idle)
                {
                    return TransitionStuckToUnconfirmed(
                        startInstanceId,
                        "Timed out waiting for an in-flight enable command to exit before stopping.");
                }

                if (currentPhase == TraceControlPhase.Idle)
                {
                    return new TraceControlOperationResult(
                        TraceControlOperationStatus.Canceled,
                        TraceControlPhase.Idle,
                        "Start trace ended before stop timeout completed.",
                        target);
                }

                return new TraceControlOperationResult(
                    TraceControlOperationStatus.Canceled,
                    TraceControlPhase.Starting,
                    "Start trace cancellation requested before enable; waiting for validation to exit.",
                    target);
            }

            TraceControlOperationResult startResult = await pendingStartToWait.ConfigureAwait(false);
            TraceControlPhase phaseAfterStart;
            bool allowDisableAfterStart;
            lock (_gate)
            {
                phaseAfterStart = _phase;
                allowDisableAfterStart = HasConfirmedOwnershipLocked();
            }

            if (phaseAfterStart == TraceControlPhase.Idle)
            {
                return startResult;
            }

            if (phaseAfterStart == TraceControlPhase.Unconfirmed && !allowDisableAfterStart)
            {
                return startResult;
            }
        }

        // Transition into Stopping and execute the single exclusive disable + verification flow.
        TraceTargetPin stopTarget;
        TraceStartOptions? stopOptions;
        bool enableConfirmed;
        long instanceId;
        TraceControlStateSnapshot stoppingSnapshot;
        var stopTaskSource = new TaskCompletionSource<TraceControlOperationResult>(
            TaskCreationOptions.RunContinuationsAsynchronously);

        lock (_gate)
        {
            if (_disposed)
            {
                return new TraceControlOperationResult(
                    TraceControlOperationStatus.Rejected,
                    _phase,
                    "Trace control has been disposed.");
            }

            if (_phase == TraceControlPhase.Idle)
            {
                return new TraceControlOperationResult(
                    TraceControlOperationStatus.Rejected,
                    TraceControlPhase.Idle,
                    "No trace session is currently active.");
            }

            if (_phase == TraceControlPhase.Stopping)
            {
                return new TraceControlOperationResult(
                    TraceControlOperationStatus.Rejected,
                    _phase,
                    "A stop trace operation is already in progress.",
                    _activeTarget,
                    _retainedBaseline?.Info);
            }

            if (!HasConfirmedOwnershipLocked())
            {
                return new TraceControlOperationResult(
                    TraceControlOperationStatus.Rejected,
                    _phase,
                    UnconfirmedOwnershipNote,
                    _activeTarget,
                    _retainedBaseline?.Info,
                    _snapshot.RecoveryGuidance);
            }

            if (_activeTarget is null)
            {
                return new TraceControlOperationResult(
                    TraceControlOperationStatus.Rejected,
                    _phase,
                    "No pinned target session exists to stop.");
            }

            CancelTimerLocked();
            _phase = TraceControlPhase.Stopping;
            _isCleanupRunning = true;
            _inFlightStopTask = stopTaskSource.Task;
            stopTarget = _activeTarget;
            stopOptions = _activeOptions;
            enableConfirmed = _enableConfirmed;
            instanceId = _traceInstanceId;

            string reasonLabel = FormatStopReason(reason);
            stoppingSnapshot = new TraceControlStateSnapshot(
                TraceControlPhase.Stopping,
                "Stopping trace (" + reasonLabel + ") on " + stopTarget.DisplayLabel + "…",
                null,
                stopTarget,
                stopOptions,
                _retainedBaseline?.Info,
                canAttemptStop: false,
                canCheckStatus: false,
                canClearWarning: false,
                isError: false,
                isPending: true,
                autoStopDeadlineUtc: null);
            _snapshot = stoppingSnapshot;
        }

        TraceControlOperationResult? finalResult = null;
        try
        {
            RaiseStateChanged(stoppingSnapshot);
            TimeSpan remaining = totalTimeout - stopwatch.Elapsed;
            if (remaining <= TimeSpan.Zero)
            {
                finalResult = FinishStopUnconfirmed(
                    instanceId,
                    stopTarget,
                    stopOptions,
                    wasDisableInvoked: false,
                    observedEnabled: null,
                    "Cleanup timeout expired before trace stop could run (" + FormatStopReason(reason) + ").");
            }
            else
            {
                finalResult = await ExecuteStopSequenceAsync(
                    instanceId,
                    stopTarget,
                    stopOptions,
                    enableConfirmed,
                    reason,
                    remaining).ConfigureAwait(false);
            }
        }
        catch (Exception)
        {
            finalResult = FinishStopUnconfirmed(
                instanceId,
                stopTarget,
                stopOptions,
                wasDisableInvoked: false,
                observedEnabled: null,
                "An unexpected error occurred while stopping trace on " + stopTarget.DisplayLabel + ".");
        }
        finally
        {
            TraceControlOperationResult completionResult;
            lock (_gate)
            {
                _isCleanupRunning = false;
                if (ReferenceEquals(_inFlightStopTask, stopTaskSource.Task))
                {
                    _inFlightStopTask = null;
                }

                completionResult = finalResult ?? EnsureUnconfirmedFallbackLocked(instanceId, stopTarget, stopOptions);
            }

            stopTaskSource.TrySetResult(completionResult);
        }

        return finalResult ?? BuildUnconfirmedFallbackResult(stopTarget, RetainedBaseline?.Info);
    }

    private async Task<TraceControlOperationResult> ExecuteStopSequenceAsync(
        long instanceId,
        TraceTargetPin target,
        TraceStartOptions? options,
        bool enableConfirmed,
        TraceStopReason reason,
        TimeSpan remainingTimeout)
    {
        var stopwatch = Stopwatch.StartNew();

        if (!enableConfirmed)
        {
            return FinishStopUnconfirmed(
                instanceId,
                target,
                options,
                wasDisableInvoked: false,
                observedEnabled: null,
                UnconfirmedOwnershipNote);
        }

        // Check connection generation before touching anything.
        if (!_coordinator.IsConnected || _coordinator.IsDisconnecting)
        {
            return FinishStopUnconfirmed(
                instanceId,
                target,
                options,
                wasDisableInvoked: false,
                observedEnabled: null,
                "Connection lost before trace stop could run (" + FormatStopReason(reason) + ").");
        }

        if (_coordinator.ConnectionGeneration != target.ConnectionGeneration)
        {
            return FinishStopUnconfirmed(
                instanceId,
                target,
                options,
                wasDisableInvoked: false,
                observedEnabled: null,
                "The original connection was replaced before trace stop could run. Refusing to stop on a different connection generation.");
        }

        // If another command (e.g., session refresh) is currently active on the same connection, cancel it and wait boundedly.
        if (_coordinator.IsOperationActive)
        {
            _coordinator.CancelSessionRefresh();
            bool slotFreed = await _coordinator.WaitForIdleSlotAsync(
                target.ConnectionGeneration,
                remainingTimeout,
                CancellationToken.None).ConfigureAwait(false);
            if (!slotFreed)
            {
                return FinishStopUnconfirmed(
                    instanceId,
                    target,
                    options,
                    wasDisableInvoked: false,
                    observedEnabled: null,
                    "Timed out waiting for another command on the connection to finish before stopping trace.");
            }
        }

        TimeSpan dbTimeout = remainingTimeout - stopwatch.Elapsed;
        if (dbTimeout <= TimeSpan.Zero)
        {
            return FinishStopUnconfirmed(
                instanceId,
                target,
                options,
                wasDisableInvoked: false,
                observedEnabled: null,
                "Cleanup timeout expired before stopping trace.");
        }

        var sequence = new DisableSequenceOutcome();
        OracleOperationResult<DisableSequenceOutcome> sequenceResult =
            await _coordinator.RunExclusiveDatabaseOperationAsync(
                target.ConnectionGeneration,
                "stop trace",
                async (conn, ct) =>
                {
                    sequence.PreSnapshot = await conn
                        .QuerySessionStateAsync(target.Sid, ct)
                        .ConfigureAwait(false);

                    PostStateClassification preClass = ClassifyPostSnapshot(
                        target,
                        sequence.PreSnapshot,
                        out OracleSessionStateRow? preRow);

                    if (preClass == PostStateClassification.SessionGone)
                    {
                        sequence.SessionAlreadyGone = true;
                        sequence.DetailMessage =
                            "Target session " + target.DisplayLabel + " exited or its SID was reused. No disable command was sent.";
                        return sequence;
                    }

                    if (preClass == PostStateClassification.Disabled)
                    {
                        sequence.AlreadyDisabled = true;
                        sequence.DetailMessage =
                            "Server confirmed SQL trace is already Disabled for " + target.DisplayLabel + ".";
                        return sequence;
                    }

                    if (preClass == PostStateClassification.Ambiguous)
                    {
                        sequence.AbortMessage =
                            "Multiple rows returned for SID " + target.Sid + ". Refusing to disable an ambiguous target.";
                        return sequence;
                    }

                    if (preClass == PostStateClassification.IdentityMismatch)
                    {
                        sequence.AbortMessage =
                            "Connected database/instance identity did not match pinned target. Refusing to disable trace.";
                        return sequence;
                    }

                    if (preClass == PostStateClassification.TargetChanged)
                    {
                        sequence.AbortMessage =
                            "Target session type or server mode changed unexpectedly. Refusing to disable trace.";
                        return sequence;
                    }

                    if (preClass == PostStateClassification.Unknown)
                    {
                        sequence.AbortMessage =
                            "Server reported unrecognized SQL_TRACE state '" +
                            (preRow?.SqlTrace ?? OracleSessionInfo.UnknownValue) +
                            "'. Refusing to disable blindly; verify trace state and follow recovery guidance.";
                        return sequence;
                    }

                    bool allowDisableNow;
                    lock (_gate)
                    {
                        allowDisableNow =
                            !_disposed &&
                            _traceInstanceId == instanceId &&
                            HasConfirmedOwnershipLocked();
                    }

                    if (!allowDisableNow)
                    {
                        sequence.AbortMessage = UnconfirmedOwnershipNote;
                        return sequence;
                    }

                    sequence.DisableInvoked = true;
                    try
                    {
                        await conn.DisableSessionTraceAsync(target.Sid, target.SerialNumber, ct).ConfigureAwait(false);
                        sequence.DisableSucceeded = true;
                    }
                    catch (Exception ex)
                    {
                        sequence.DisableException = ex;
                        if (OracleConnectionErrorMapper.IsSessionMissingError(ex))
                        {
                            sequence.SessionAlreadyGone = true;
                            sequence.DetailMessage =
                                "Target session " + target.DisplayLabel + " exited before disable completed (ORA-00030).";
                            return sequence;
                        }

                        if (!OracleConnectionErrorMapper.IsConnectionLossError(ex) &&
                            !ct.IsCancellationRequested)
                        {
                            try
                            {
                                sequence.PostSnapshot = await conn
                                    .QuerySessionStateAsync(target.Sid, ct)
                                    .ConfigureAwait(false);
                            }
                            catch (Exception postEx)
                            {
                                sequence.PostException = postEx;
                            }
                        }

                        return sequence;
                    }

                    try
                    {
                        sequence.PostSnapshot = await conn
                            .QuerySessionStateAsync(target.Sid, ct)
                            .ConfigureAwait(false);
                    }
                    catch (Exception postEx)
                    {
                        sequence.PostException = postEx;
                    }

                    return sequence;
                },
                dbTimeout,
                CancellationToken.None).ConfigureAwait(false);

        if (!sequenceResult.IsSuccess)
        {
            return FinishStopUnconfirmed(
                instanceId,
                target,
                options,
                sequence.DisableInvoked,
                observedEnabled: null,
                "Could not confirm trace stop (" + sequenceResult.Message + ").");
        }

        if (sequence.SessionAlreadyGone)
        {
            LiveTraceStreamSnapshot? drained = await StopAndDrainActiveStreamAsync(
                instanceId,
                ComputeDrainBudget(remainingTimeout, stopwatch),
                FormatStopReason(reason)).ConfigureAwait(false);
            return FinishStopClean(
                instanceId,
                TraceControlOperationStatus.SessionAlreadyGone,
                target,
                sequence.DetailMessage ?? ("Target session " + target.DisplayLabel + " is no longer present."),
                observedTraceEnabled: null,
                drainedStream: drained);
        }

        if (sequence.AlreadyDisabled)
        {
            RecordAndRaiseObservedTraceState(instanceId, target, isTraceEnabled: false);
            LiveTraceStreamSnapshot? drained = await StopAndDrainActiveStreamAsync(
                instanceId,
                ComputeDrainBudget(remainingTimeout, stopwatch),
                FormatStopReason(reason)).ConfigureAwait(false);
            return FinishStopClean(
                instanceId,
                TraceControlOperationStatus.Stopped,
                target,
                sequence.DetailMessage ?? ("SQL trace is already Disabled for " + target.DisplayLabel + "."),
                drainedStream: drained);
        }

        if (!string.IsNullOrEmpty(sequence.AbortMessage))
        {
            return FinishStopUnconfirmed(
                instanceId,
                target,
                options,
                wasDisableInvoked: false,
                observedEnabled: null,
                sequence.AbortMessage!);
        }

        if (sequence.DisableException is not null)
        {
            string safeError = OracleConnectionErrorMapper.ToSafeTraceControlMessage(sequence.DisableException, "stop trace");
            bool? observedAfterDisableError = null;
            if (sequence.PostSnapshot is not null)
            {
                PostStateClassification postClass = ClassifyPostSnapshot(target, sequence.PostSnapshot, out _);
                if (postClass == PostStateClassification.SessionGone)
                {
                    LiveTraceStreamSnapshot? drained = await StopAndDrainActiveStreamAsync(
                        instanceId,
                        ComputeDrainBudget(remainingTimeout, stopwatch),
                        FormatStopReason(reason)).ConfigureAwait(false);
                    return FinishStopClean(
                        instanceId,
                        TraceControlOperationStatus.SessionAlreadyGone,
                        target,
                        "Target session " + target.DisplayLabel + " exited or its SID was reused during stop.",
                        observedTraceEnabled: null,
                        drainedStream: drained);
                }

                if (postClass == PostStateClassification.Disabled)
                {
                    RecordAndRaiseObservedTraceState(instanceId, target, isTraceEnabled: false);
                    LiveTraceStreamSnapshot? drained = await StopAndDrainActiveStreamAsync(
                        instanceId,
                        ComputeDrainBudget(remainingTimeout, stopwatch),
                        FormatStopReason(reason)).ConfigureAwait(false);
                    return FinishStopClean(
                        instanceId,
                        TraceControlOperationStatus.Stopped,
                        target,
                        "Server confirmed SQL trace is Disabled for " + target.DisplayLabel + ".",
                        drainedStream: drained);
                }

                if (postClass == PostStateClassification.Enabled)
                {
                    observedAfterDisableError = true;
                    RecordAndRaiseObservedTraceState(instanceId, target, isTraceEnabled: true);
                }
            }

            return FinishStopUnconfirmed(
                instanceId,
                target,
                options,
                sequence.DisableInvoked,
                observedEnabled: observedAfterDisableError,
                safeError + " Trace stop could not be confirmed.");
        }

        if (sequence.PostException is not null || sequence.PostSnapshot is null)
        {
            string postError = sequence.PostException is not null
                ? OracleConnectionErrorMapper.ToSafeTraceControlMessage(sequence.PostException, "post-disable check")
                : "Post-disable check returned no result.";
            return FinishStopUnconfirmed(
                instanceId,
                target,
                options,
                wasDisableInvoked: true,
                observedEnabled: null,
                "Disable command returned, but post-disable verification failed (" + postError + ").");
        }

        PostStateClassification finalClass = ClassifyPostSnapshot(
            target,
            sequence.PostSnapshot,
            out OracleSessionStateRow? postRow);

        switch (finalClass)
        {
            case PostStateClassification.Disabled:
            {
                RecordAndRaiseObservedTraceState(instanceId, target, isTraceEnabled: false);
                LiveTraceStreamSnapshot? drained = await StopAndDrainActiveStreamAsync(
                    instanceId,
                    ComputeDrainBudget(remainingTimeout, stopwatch),
                    FormatStopReason(reason)).ConfigureAwait(false);
                return FinishStopClean(
                    instanceId,
                    TraceControlOperationStatus.Stopped,
                    target,
                    "Trace stopped (" + FormatStopReason(reason) + ") and confirmed Disabled on " + target.DisplayLabel + ".",
                    drainedStream: drained);
            }

            case PostStateClassification.SessionGone:
            {
                LiveTraceStreamSnapshot? drained = await StopAndDrainActiveStreamAsync(
                    instanceId,
                    ComputeDrainBudget(remainingTimeout, stopwatch),
                    FormatStopReason(reason)).ConfigureAwait(false);
                return FinishStopClean(
                    instanceId,
                    TraceControlOperationStatus.SessionAlreadyGone,
                    target,
                    "Target session " + target.DisplayLabel + " exited or its SID was reused after disable.",
                    observedTraceEnabled: null,
                    drainedStream: drained);
            }

            case PostStateClassification.Enabled:
                RecordAndRaiseObservedTraceState(instanceId, target, isTraceEnabled: true);
                return FinishStopUnconfirmed(
                    instanceId,
                    target,
                    options,
                    wasDisableInvoked: true,
                    observedEnabled: true,
                    "Disable command returned, but V$SESSION still reports SQL_TRACE = Enabled on " + target.DisplayLabel + ".");

            case PostStateClassification.Unknown:
                return FinishStopUnconfirmed(
                    instanceId,
                    target,
                    options,
                    wasDisableInvoked: true,
                    observedEnabled: null,
                    "Disable command returned, but V$SESSION reported unrecognized SQL_TRACE state '" +
                    (postRow?.SqlTrace ?? OracleSessionInfo.UnknownValue) + "'.");

            default:
                return FinishStopUnconfirmed(
                    instanceId,
                    target,
                    options,
                    wasDisableInvoked: true,
                    observedEnabled: null,
                    "Disable command returned, but post-disable verification could not confirm the target session state.");
        }
    }

    private async Task<TraceControlOperationResult> ApplyStatusCheckOutcomeAsync(
        long instanceId,
        TraceTargetPin target,
        bool allowDisable,
        OracleOperationResult<SessionServerSnapshot> queryResult)
    {
        if (!queryResult.IsSuccess)
        {
            if (queryResult.IsConnectionLoss ||
                queryResult.Status == OracleOperationStatus.NotConnected ||
                queryResult.Status == OracleOperationStatus.StaleConnection)
            {
                TraceStartOptions? currentOptions;
                lock (_gate)
                {
                    currentOptions = _activeOptions;
                }

                return EnterUnconfirmed(
                    instanceId,
                    target,
                    currentOptions,
                    null,
                    allowDisable: false,
                    wasEnableInvoked: true,
                    observedEnabled: null,
                    "Status check failed because the connection was lost or changed (" + queryResult.Message + ").");
            }

            return new TraceControlOperationResult(
                TraceControlOperationStatus.Unconfirmed,
                Phase,
                "Status check did not complete: " + queryResult.Message,
                target,
                _retainedBaseline?.Info,
                _snapshot.RecoveryGuidance);
        }

        PostStateClassification classification = ClassifyPostSnapshot(
            target,
            queryResult.Value,
            out OracleSessionStateRow? row);

        switch (classification)
        {
            case PostStateClassification.SessionGone:
            {
                LiveTraceStreamSnapshot? drained = await StopAndDrainActiveStreamAsync(
                    instanceId,
                    _finalDrainTimeout,
                    "session exited").ConfigureAwait(false);
                return FinishStopClean(
                    instanceId,
                    TraceControlOperationStatus.SessionAlreadyGone,
                    target,
                    "Target session " + target.DisplayLabel + " exited or its SID was reused. No active trace remains for that target.",
                    observedTraceEnabled: null,
                    drainedStream: drained);
            }

            case PostStateClassification.Disabled:
            {
                RecordAndRaiseObservedTraceState(instanceId, target, isTraceEnabled: false);
                LiveTraceStreamSnapshot? drained = await StopAndDrainActiveStreamAsync(
                    instanceId,
                    _finalDrainTimeout,
                    "trace confirmed disabled").ConfigureAwait(false);
                return FinishStopClean(
                    instanceId,
                    TraceControlOperationStatus.StatusConfirmed,
                    target,
                    "Server confirmed SQL_TRACE is Disabled for " + target.DisplayLabel + ".",
                    observedTraceEnabled: false,
                    drainedStream: drained);
            }

            case PostStateClassification.Enabled:
                RecordAndRaiseObservedTraceState(instanceId, target, isTraceEnabled: true);
                bool confirmedOwnedOnEnabled;
                TraceStartOptions? optionsOnEnabled;
                lock (_gate)
                {
                    if (_traceInstanceId == instanceId && _phase == TraceControlPhase.Tracing)
                    {
                        return new TraceControlOperationResult(
                            TraceControlOperationStatus.StatusConfirmed,
                            TraceControlPhase.Tracing,
                            "Server confirmed SQL_TRACE is Enabled for " + target.DisplayLabel + ".",
                            target,
                            _retainedBaseline?.Info,
                            observedTraceEnabled: true);
                    }

                    confirmedOwnedOnEnabled = allowDisable && HasConfirmedOwnershipLocked();
                    optionsOnEnabled = _activeOptions;
                }

                return EnterUnconfirmed(
                    instanceId,
                    target,
                    optionsOnEnabled,
                    null,
                    confirmedOwnedOnEnabled,
                    wasEnableInvoked: true,
                    observedEnabled: true,
                    confirmedOwnedOnEnabled
                        ? "Server confirmed SQL_TRACE is still Enabled for " + target.DisplayLabel + "."
                        : "Server reports SQL_TRACE is Enabled for " + target.DisplayLabel + ". " + UnconfirmedOwnershipNote);

            case PostStateClassification.Ambiguous:
                bool confirmedOwnedOnAmbiguous;
                TraceStartOptions? optionsOnAmbiguous;
                lock (_gate)
                {
                    confirmedOwnedOnAmbiguous = allowDisable && HasConfirmedOwnershipLocked();
                    optionsOnAmbiguous = _activeOptions;
                }

                return EnterUnconfirmed(
                    instanceId,
                    target,
                    optionsOnAmbiguous,
                    null,
                    confirmedOwnedOnAmbiguous,
                    wasEnableInvoked: true,
                    observedEnabled: null,
                    confirmedOwnedOnAmbiguous
                        ? "Multiple rows returned for SID " + target.Sid + "; trace state remains ambiguous."
                        : "Multiple rows returned for SID " + target.Sid + "; trace state remains ambiguous. " + UnconfirmedOwnershipNote);

            default:
                bool confirmedOwnedOnOther;
                TraceStartOptions? optionsOnOther;
                lock (_gate)
                {
                    confirmedOwnedOnOther = allowDisable && HasConfirmedOwnershipLocked();
                    optionsOnOther = _activeOptions;
                }

                return EnterUnconfirmed(
                    instanceId,
                    target,
                    optionsOnOther,
                    null,
                    confirmedOwnedOnOther,
                    wasEnableInvoked: true,
                    observedEnabled: null,
                    confirmedOwnedOnOther
                        ? "Server returned state '" + (row?.SqlTrace ?? OracleSessionInfo.UnknownValue) +
                          "' for " + target.DisplayLabel + "; trace state remains unconfirmed."
                        : "Server returned state '" + (row?.SqlTrace ?? OracleSessionInfo.UnknownValue) +
                          "' for " + target.DisplayLabel + "; trace state remains unconfirmed. " + UnconfirmedOwnershipNote);
        }
    }

    private TraceControlOperationResult FinishStartFailureBeforeEnable(
        long instanceId,
        TraceControlOperationStatus status,
        string safeMessage,
        TraceTargetPin target) =>
        FinishStartFailureBeforeEnable(instanceId, status, safeMessage, target, isPathFailure: false);

    private TraceControlOperationResult FinishStartPathFailureBeforeEnable(
        long instanceId,
        TraceControlOperationStatus status,
        string safeMessage,
        TraceTargetPin target) =>
        FinishStartFailureBeforeEnable(instanceId, status, safeMessage, target, isPathFailure: true);

    private TraceControlOperationResult FinishStartFailureBeforeEnable(
        long instanceId,
        TraceControlOperationStatus status,
        string safeMessage,
        TraceTargetPin target,
        bool isPathFailure)
    {
        TraceControlStateSnapshot snapshot;
        string message = safeMessage ?? string.Empty;
        bool suppressStatusText = isPathFailure && string.IsNullOrWhiteSpace(message);
        lock (_gate)
        {
            if (_traceInstanceId != instanceId)
            {
                return new TraceControlOperationResult(status, _phase, message, target);
            }

            CancelTimerLocked();
            _phase = TraceControlPhase.Idle;
            _activeTarget = null;
            _activeOptions = null;
            _enableInvocationStarted = false;
            _enableConfirmed = false;
            _allowDisable = false;
            _stopRequested = false;
            _pathFailureActive = isPathFailure;
            snapshot = suppressStatusText
                ? TraceControlStateSnapshot.Idle()
                : new TraceControlStateSnapshot(
                    TraceControlPhase.Idle,
                    message,
                    null,
                    null,
                    null,
                    null,
                    canAttemptStop: false,
                    canCheckStatus: false,
                    canClearWarning: false,
                    isError: status == TraceControlOperationStatus.Failed || status == TraceControlOperationStatus.Rejected,
                    isPending: false,
                    autoStopDeadlineUtc: null);
            _snapshot = snapshot;
        }

        RaiseStateChanged(snapshot);
        return new TraceControlOperationResult(
            status,
            TraceControlPhase.Idle,
            message,
            target,
            wasEnableInvoked: false,
            observedTraceEnabled: null);
    }

    private TraceControlOperationResult FinishStartSessionGone(
        long instanceId,
        TraceTargetPin target,
        string message)
    {
        TraceControlStateSnapshot snapshot;
        lock (_gate)
        {
            if (_traceInstanceId != instanceId)
            {
                return new TraceControlOperationResult(
                    TraceControlOperationStatus.SessionAlreadyGone,
                    _phase,
                    message,
                    target);
            }

            CancelTimerLocked();
            _phase = TraceControlPhase.Idle;
            _activeTarget = null;
            _activeOptions = null;
            _enableInvocationStarted = false;
            _enableConfirmed = false;
            _allowDisable = false;
            _stopRequested = false;
            snapshot = TraceControlStateSnapshot.Idle(message);
            _snapshot = snapshot;
        }

        RaiseStateChanged(snapshot);
        return new TraceControlOperationResult(
            TraceControlOperationStatus.SessionAlreadyGone,
            TraceControlPhase.Idle,
            message,
            target,
            wasEnableInvoked: true,
            observedTraceEnabled: null);
    }

    private TraceControlOperationResult EnterTracing(
        long instanceId,
        TraceTargetPin target,
        TraceStartOptions options,
        LiveTraceBaseline baseline)
    {
        CancellationTokenSource? timerCts = null;
        DateTimeOffset? deadlineUtc = null;
        TraceControlStateSnapshot snapshot;
        bool shouldStartTimer = false;

        LiveTraceEventStream stream;
        lock (_gate)
        {
            if (_disposed || _traceInstanceId != instanceId || _phase != TraceControlPhase.Starting)
            {
                return new TraceControlOperationResult(
                    TraceControlOperationStatus.Unconfirmed,
                    _phase,
                    "Trace enabled, but controller state changed concurrently. " + UnconfirmedOwnershipNote,
                    target,
                    baseline.Info,
                    TraceControlOperationResult.BuildRecoveryGuidance(target),
                    wasEnableInvoked: true,
                    observedTraceEnabled: true);
            }

            _retainedBaseline = baseline;
            _phase = TraceControlPhase.Tracing;
            _activeTarget = target;
            _activeOptions = options;
            _enableInvocationStarted = true;
            _enableConfirmed = true;
            _allowDisable = true;

            stream = new LiveTraceEventStream(
                instanceId,
                baseline,
                _utcNow(),
                batch => OnStreamBatch(instanceId, batch),
                streamSnapshot => OnStreamStateChanged(instanceId, streamSnapshot),
                _livePollDelayAsync,
                _livePollInterval,
                null,
                _utcNow);
            _activeStream = stream;
            _lastStreamSnapshot = stream.Snapshot;

            if (options.TimeLimit.HasValue && !_stopRequested)
            {
                timerCts = new CancellationTokenSource();
                _timerCts = timerCts;
                deadlineUtc = _utcNow() + options.TimeLimit.Value;
                shouldStartTimer = true;
            }

            string limitSuffix = deadlineUtc.HasValue
                ? " · Auto-stop timer active (client-only; lost on crash/exit)."
                : " · No time limit.";
            string statusText =
                "Tracing " + target.DisplayLabel +
                " (" + options.SummaryText + ", " + baseline.Info.DisplaySummary + ")" +
                limitSuffix;

            snapshot = new TraceControlStateSnapshot(
                TraceControlPhase.Tracing,
                statusText,
                null,
                target,
                options,
                baseline.Info,
                canAttemptStop: true,
                canCheckStatus: true,
                canClearWarning: false,
                isError: false,
                isPending: false,
                autoStopDeadlineUtc: deadlineUtc);
            _snapshot = snapshot;
        }

        RaiseStateChanged(snapshot);
        RaiseLiveStreamStateChangedSafely(stream.Snapshot);
        stream.Start();

        if (shouldStartTimer && timerCts is not null && options.TimeLimit.HasValue)
        {
            _ = RunAutoStopTimerAsync(instanceId, options.TimeLimit.Value, timerCts);
        }

        return new TraceControlOperationResult(
            TraceControlOperationStatus.Started,
            TraceControlPhase.Tracing,
            snapshot.StatusText,
            target,
            baseline.Info,
            wasEnableInvoked: true,
            observedTraceEnabled: true);
    }

    private TraceControlOperationResult EnterUnconfirmed(
        long instanceId,
        TraceTargetPin target,
        TraceStartOptions? options,
        LiveTraceBaseline? baseline,
        bool allowDisable,
        bool wasEnableInvoked,
        bool? observedEnabled,
        string message)
    {
        TraceControlStateSnapshot snapshot;
        string guidance = TraceControlOperationResult.BuildRecoveryGuidance(target);
        bool canCheck;

        lock (_gate)
        {
            if (_disposed || _traceInstanceId != instanceId || _phase == TraceControlPhase.Idle)
            {
                return new TraceControlOperationResult(
                    TraceControlOperationStatus.Unconfirmed,
                    _phase,
                    message,
                    target,
                    baseline?.Info ?? _retainedBaseline?.Info,
                    guidance,
                    wasEnableInvoked: wasEnableInvoked,
                    observedTraceEnabled: observedEnabled);
            }

            CancelTimerLocked();
            if (baseline is not null)
            {
                _retainedBaseline = baseline;
            }

            bool effectiveAllowDisable = allowDisable && _enableConfirmed;
            _phase = TraceControlPhase.Unconfirmed;
            _activeTarget = target;
            _activeOptions = options;
            _allowDisable = effectiveAllowDisable;
            canCheck = _coordinator.IsConnected &&
                       !_coordinator.IsDisconnecting &&
                       _coordinator.ConnectionGeneration == target.ConnectionGeneration;

            snapshot = new TraceControlStateSnapshot(
                TraceControlPhase.Unconfirmed,
                "Unconfirmed trace on " + target.DisplayLabel + ": " + message,
                guidance,
                target,
                options,
                _retainedBaseline?.Info,
                canAttemptStop: effectiveAllowDisable && canCheck,
                canCheckStatus: canCheck,
                canClearWarning: true,
                isError: true,
                isPending: false,
                autoStopDeadlineUtc: null);
            _snapshot = snapshot;
        }

        RaiseStateChanged(snapshot);
        return new TraceControlOperationResult(
            TraceControlOperationStatus.Unconfirmed,
            TraceControlPhase.Unconfirmed,
            snapshot.StatusText,
            target,
            _retainedBaseline?.Info,
            guidance,
            wasEnableInvoked: wasEnableInvoked,
            observedTraceEnabled: observedEnabled);
    }

    private TraceControlOperationResult FinishStopUnconfirmed(
        long instanceId,
        TraceTargetPin target,
        TraceStartOptions? options,
        bool wasDisableInvoked,
        bool? observedEnabled,
        string message)
    {
        TraceControlStateSnapshot snapshot;
        string guidance = TraceControlOperationResult.BuildRecoveryGuidance(target);
        bool canCheck;

        lock (_gate)
        {
            if (_traceInstanceId != instanceId)
            {
                return new TraceControlOperationResult(
                    TraceControlOperationStatus.Unconfirmed,
                    _phase,
                    message,
                    target,
                    _retainedBaseline?.Info,
                    guidance,
                    wasDisableInvoked: wasDisableInvoked,
                    observedTraceEnabled: observedEnabled);
            }

            CancelTimerLocked();
            _phase = TraceControlPhase.Unconfirmed;
            bool allowDisable = HasConfirmedOwnershipLocked();
            _allowDisable = allowDisable;
            canCheck = _coordinator.IsConnected &&
                       !_coordinator.IsDisconnecting &&
                       _coordinator.ConnectionGeneration == target.ConnectionGeneration;

            snapshot = new TraceControlStateSnapshot(
                TraceControlPhase.Unconfirmed,
                "Unconfirmed stop on " + target.DisplayLabel + ": " + message,
                guidance,
                target,
                options,
                _retainedBaseline?.Info,
                canAttemptStop: allowDisable && canCheck,
                canCheckStatus: canCheck,
                canClearWarning: true,
                isError: true,
                isPending: false,
                autoStopDeadlineUtc: null);
            _snapshot = snapshot;
        }

        RaiseStateChanged(snapshot);
        return new TraceControlOperationResult(
            TraceControlOperationStatus.Unconfirmed,
            TraceControlPhase.Unconfirmed,
            snapshot.StatusText,
            target,
            _retainedBaseline?.Info,
            guidance,
            wasDisableInvoked: wasDisableInvoked,
            observedTraceEnabled: observedEnabled);
    }

    private TraceControlOperationResult FinishStopClean(
        long instanceId,
        TraceControlOperationStatus status,
        TraceTargetPin target,
        string message,
        bool? observedTraceEnabled = false,
        LiveTraceStreamSnapshot? drainedStream = null)
    {
        TraceControlStateSnapshot snapshot;
        TraceBaselineInfo? retainedInfo;

        lock (_gate)
        {
            if (_traceInstanceId != instanceId || _phase == TraceControlPhase.Idle)
            {
                return new TraceControlOperationResult(status, _phase, message, target);
            }

            CancelTimerLocked();
            retainedInfo = _retainedBaseline?.Info;
            _phase = TraceControlPhase.Idle;
            _activeTarget = null;
            _activeOptions = null;
            _enableInvocationStarted = false;
            _enableConfirmed = false;
            _allowDisable = false;
            _stopRequested = false;

            string displayText = retainedInfo is not null
                ? message + " Retained " + retainedInfo.DisplaySummary + "."
                : message;
            if (drainedStream is { IsIncomplete: true })
            {
                displayText = displayText + " Live capture is incomplete; retained events are available for inspection.";
            }

            snapshot = TraceControlStateSnapshot.Idle(displayText, retainedInfo);
            _snapshot = snapshot;
        }

        RaiseStateChanged(snapshot);
        return new TraceControlOperationResult(
            status,
            TraceControlPhase.Idle,
            snapshot.StatusText,
            target,
            retainedInfo,
            wasDisableInvoked: status == TraceControlOperationStatus.Stopped,
            observedTraceEnabled: observedTraceEnabled);
    }

    private TraceControlOperationResult EnsureUnconfirmedFallbackLocked(
        long instanceId,
        TraceTargetPin target,
        TraceStartOptions? options)
    {
        TraceBaselineInfo? retainedInfo = _retainedBaseline?.Info;
        TraceControlOperationResult fallback = BuildUnconfirmedFallbackResult(target, retainedInfo);

        if (_traceInstanceId == instanceId && _phase == TraceControlPhase.Stopping)
        {
            CancelTimerLocked();
            _phase = TraceControlPhase.Unconfirmed;
            bool allowDisable = HasConfirmedOwnershipLocked();
            _allowDisable = allowDisable;
            bool canCheck = _coordinator.IsConnected &&
                            !_coordinator.IsDisconnecting &&
                            _coordinator.ConnectionGeneration == target.ConnectionGeneration;
            _snapshot = new TraceControlStateSnapshot(
                TraceControlPhase.Unconfirmed,
                fallback.Message,
                fallback.RecoveryGuidance,
                target,
                options,
                retainedInfo,
                canAttemptStop: allowDisable && canCheck,
                canCheckStatus: canCheck,
                canClearWarning: true,
                isError: true,
                isPending: false,
                autoStopDeadlineUtc: null);
        }

        return fallback;
    }

    private static TraceControlOperationResult BuildUnconfirmedFallbackResult(
        TraceTargetPin target,
        TraceBaselineInfo? retainedInfo)
    {
        string message =
            "Unconfirmed stop on " + target.DisplayLabel +
            ": Trace stop ended unexpectedly before completion could be confirmed.";
        string guidance = TraceControlOperationResult.BuildRecoveryGuidance(target);
        return new TraceControlOperationResult(
            TraceControlOperationStatus.Unconfirmed,
            TraceControlPhase.Unconfirmed,
            message,
            target,
            retainedInfo,
            guidance,
            wasDisableInvoked: false,
            observedTraceEnabled: null);
    }

    private TraceControlOperationResult TransitionStuckToUnconfirmed(long expectedInstanceId, string message)
    {
        TraceControlStateSnapshot snapshot;
        TraceTargetPin? target;
        TraceBaselineInfo? retainedInfo;
        string guidance;

        lock (_gate)
        {
            TraceControlPhase currentPhase = _phase;
            target = _activeTarget;
            retainedInfo = _retainedBaseline?.Info;

            if (_disposed ||
                _traceInstanceId != expectedInstanceId ||
                currentPhase == TraceControlPhase.Idle ||
                target is null)
            {
                return new TraceControlOperationResult(
                    TraceControlOperationStatus.Unconfirmed,
                    currentPhase,
                    message,
                    target,
                    retainedInfo,
                    target is not null ? TraceControlOperationResult.BuildRecoveryGuidance(target) : null);
            }

            if (currentPhase == TraceControlPhase.Unconfirmed)
            {
                return new TraceControlOperationResult(
                    TraceControlOperationStatus.Unconfirmed,
                    TraceControlPhase.Unconfirmed,
                    _snapshot.StatusText,
                    target,
                    retainedInfo,
                    _snapshot.RecoveryGuidance,
                    wasEnableInvoked: true,
                    observedTraceEnabled: null);
            }

            CancelTimerLocked();
            bool allowDisable = HasConfirmedOwnershipLocked();
            _phase = TraceControlPhase.Unconfirmed;
            _allowDisable = allowDisable;
            guidance = TraceControlOperationResult.BuildRecoveryGuidance(target);
            bool canCheck = _coordinator.IsConnected &&
                            !_coordinator.IsDisconnecting &&
                            _coordinator.ConnectionGeneration == target.ConnectionGeneration;
            string detail = allowDisable ? message : message + " " + UnconfirmedOwnershipNote;

            snapshot = new TraceControlStateSnapshot(
                TraceControlPhase.Unconfirmed,
                "Unconfirmed trace on " + target.DisplayLabel + ": " + detail,
                guidance,
                target,
                _activeOptions,
                retainedInfo,
                canAttemptStop: allowDisable && canCheck,
                canCheckStatus: canCheck,
                canClearWarning: true,
                isError: true,
                isPending: false,
                autoStopDeadlineUtc: null);
            _snapshot = snapshot;
        }

        RaiseStateChanged(snapshot);
        return new TraceControlOperationResult(
            TraceControlOperationStatus.Unconfirmed,
            TraceControlPhase.Unconfirmed,
            snapshot.StatusText,
            target,
            retainedInfo,
            guidance,
            wasEnableInvoked: true,
            observedTraceEnabled: null);
    }

    private bool HasConfirmedOwnershipLocked() => _enableConfirmed && _allowDisable;

    private async Task RunAutoStopTimerAsync(
        long instanceId,
        TimeSpan duration,
        CancellationTokenSource timerCts)
    {
        try
        {
            await _delayAsync(duration, timerCts.Token).ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
            return;
        }
        catch
        {
            return;
        }
        finally
        {
            lock (_gate)
            {
                if (ReferenceEquals(_timerCts, timerCts))
                {
                    _timerCts = null;
                }
            }

            timerCts.Dispose();
        }

        bool shouldStop;
        lock (_gate)
        {
            shouldStop =
                !_disposed &&
                _traceInstanceId == instanceId &&
                _phase == TraceControlPhase.Tracing;
        }

        if (shouldStop)
        {
            await StopTraceAsync(TraceStopReason.Timeout).ConfigureAwait(false);
        }
    }

    private bool IsStartCanceledOrStopped(long instanceId, CancellationTokenSource startCts)
    {
        lock (_gate)
        {
            return _disposed || _traceInstanceId != instanceId || _stopRequested || startCts.IsCancellationRequested;
        }
    }

    private void CancelTimerLocked()
    {
        CancellationTokenSource? timer = _timerCts;
        _timerCts = null;
        SafeCancel(timer);
    }

    private void TryEmitObservedTraceStateFromSnapshot(
        long instanceId,
        TraceTargetPin target,
        SessionServerSnapshot? snapshot)
    {
        if (snapshot is null)
        {
            return;
        }

        PostStateClassification classification = ClassifyPostSnapshot(target, snapshot, out _);
        if (classification == PostStateClassification.Enabled)
        {
            RecordAndRaiseObservedTraceState(instanceId, target, isTraceEnabled: true);
        }
        else if (classification == PostStateClassification.Disabled)
        {
            RecordAndRaiseObservedTraceState(instanceId, target, isTraceEnabled: false);
        }
    }

    private void RecordAndRaiseObservedTraceState(long instanceId, TraceTargetPin target, bool isTraceEnabled)
    {
        SessionTraceStateObservation? observation;
        lock (_gate)
        {
            if (_disposed ||
                _traceInstanceId != instanceId ||
                _coordinator.ConnectionGeneration != target.ConnectionGeneration)
            {
                return;
            }

            long sequence = ++_sessionTraceStateSequence;
            observation = new SessionTraceStateObservation(sequence, target, isTraceEnabled);
            _latestSessionTraceState = observation;
        }

        try
        {
            SessionTraceStateObserved?.Invoke(this, observation);
        }
        catch
        {
            // Keep server trace control isolated from UI subscriber errors.
        }
    }

    private void RaiseStateChanged(TraceControlStateSnapshot snapshot) =>
        StateChanged?.Invoke(this, snapshot);

    private TimeSpan ComputeDrainBudget(TimeSpan remainingTimeout, Stopwatch stopwatch)
    {
        TimeSpan remaining = remainingTimeout - stopwatch.Elapsed;
        if (remaining <= TimeSpan.Zero)
        {
            return TimeSpan.Zero;
        }

        return remaining < _finalDrainTimeout ? remaining : _finalDrainTimeout;
    }

    private async Task<LiveTraceStreamSnapshot?> StopAndDrainActiveStreamAsync(
        long instanceId,
        TimeSpan timeout,
        string stopContext)
    {
        LiveTraceEventStream? stream;
        lock (_gate)
        {
            if (_disposed || _activeStream is null || _activeStream.CaptureId != instanceId)
            {
                return null;
            }

            stream = _activeStream;
        }

        try
        {
            return await stream.StopAndDrainAsync(timeout, stopContext).ConfigureAwait(false);
        }
        catch
        {
            return stream.Snapshot;
        }
    }

    private async Task StopAndDrainStreamBackgroundAsync(
        long instanceId,
        TimeSpan timeout,
        string stopContext)
    {
        _ = await StopAndDrainActiveStreamAsync(instanceId, timeout, stopContext).ConfigureAwait(false);
    }

    private void OnStreamBatch(long instanceId, LiveTraceBatch batch)
    {
        lock (_gate)
        {
            if (_disposed || _activeStream is null || _activeStream.CaptureId != instanceId || batch.CaptureId != instanceId)
            {
                return;
            }

            _lastStreamSnapshot = batch.Snapshot;
        }

        try
        {
            LiveEventsReceived?.Invoke(this, batch);
        }
        catch
        {
            // Keep live reader and server trace control isolated from UI subscriber errors.
        }
    }

    private void OnStreamStateChanged(long instanceId, LiveTraceStreamSnapshot streamSnapshot)
    {
        lock (_gate)
        {
            if (_disposed || _activeStream is null || _activeStream.CaptureId != instanceId || streamSnapshot.CaptureId != instanceId)
            {
                return;
            }

            _lastStreamSnapshot = streamSnapshot;
        }

        RaiseLiveStreamStateChangedSafely(streamSnapshot);
    }

    private void RaiseLiveStreamStateChangedSafely(LiveTraceStreamSnapshot snapshot)
    {
        try
        {
            LiveStreamStateChanged?.Invoke(this, snapshot);
        }
        catch
        {
            // Keep live reader and server trace control isolated from UI subscriber errors.
        }
    }

    private static string? ValidateClientSessionSnapshot(OracleSessionInfo session)
    {
        if (session.Sid <= 0 || session.SerialNumber <= 0)
        {
            return "Select a valid dedicated user session before starting trace.";
        }

        if (!string.Equals(session.Server, OracleSessionStateRow.DedicatedServerMode, StringComparison.OrdinalIgnoreCase))
        {
            return "Trace control supports dedicated Oracle sessions only (selected session mode: " + session.Server + ").";
        }

        if (string.Equals(session.Status, "Killed", StringComparison.OrdinalIgnoreCase) ||
            string.Equals(session.Status, "Sniped", StringComparison.OrdinalIgnoreCase))
        {
            return "The selected session is " + session.Status + " and cannot be traced.";
        }

        if (string.Equals(session.SqlTrace, "Enabled", StringComparison.OrdinalIgnoreCase))
        {
            return "SQL trace is already enabled for this session. Existing traces are protected and will not be modified or disabled.";
        }

        if (!string.Equals(session.SqlTrace, "Disabled", StringComparison.OrdinalIgnoreCase))
        {
            return "SQL trace state is unknown for the selected session. Refresh sessions and verify tracing is disabled before starting.";
        }

        return null;
    }

    private static string? ValidateServerSnapshotForEnable(
        TraceTargetPin target,
        SessionServerSnapshot? snapshot,
        bool requireTraceFile,
        out OracleSessionStateRow? matchedRow)
    {
        matchedRow = null;
        if (snapshot is null)
        {
            return "Server validation returned no session snapshot.";
        }

        if (snapshot.Rows.Count == 0)
        {
            return "Target session " + target.DisplayLabel + " is no longer present on the server.";
        }

        if (snapshot.Rows.Count > 1)
        {
            return "Multiple rows returned for SID " + target.Sid + ". Refusing to trace an ambiguous target.";
        }

        if (!target.MatchesIdentity(snapshot.Identity) ||
            string.Equals(snapshot.Identity.DatabaseName, DatabaseIdentity.Unknown, StringComparison.OrdinalIgnoreCase) ||
            string.Equals(snapshot.Identity.InstanceName, DatabaseIdentity.Unknown, StringComparison.OrdinalIgnoreCase))
        {
            return "Connected database/instance identity did not match the pinned target session.";
        }

        OracleSessionStateRow row = snapshot.Rows[0];
        if (row.Sid != target.Sid)
        {
            return "Server returned an unexpected SID. Refusing to enable trace.";
        }

        if (row.SerialNumber != target.SerialNumber)
        {
            return "SID " + target.Sid + " was reused with Serial# " + row.SerialNumber +
                   " (expected " + target.SerialNumber + "). Refresh sessions and select the intended session.";
        }

        if (!row.IsUserSession)
        {
            return "Trace control supports USER sessions only (server reported TYPE = " + row.SessionType + ").";
        }

        if (!row.IsDedicatedServer)
        {
            return "Trace control supports DEDICATED sessions only (server reported SERVER = " + row.Server + ").";
        }

        if (row.IsKilledOrSniped)
        {
            return "The target session is " + row.Status + " and cannot be traced.";
        }

        if (row.IsTraceEnabled)
        {
            return "SQL trace is already enabled for " + target.DisplayLabel +
                   ". Existing traces are protected and will not be modified or disabled.";
        }

        if (!row.IsTraceDisabled)
        {
            return "Server reported unknown SQL_TRACE state '" + row.SqlTrace +
                   "'. Cannot confirm the session is untraced.";
        }

        if (requireTraceFile && string.IsNullOrWhiteSpace(row.TraceFile))
        {
            return "No process trace file path is available for " + target.DisplayLabel +
                   " (V$PROCESS row or TRACEFILE is missing).";
        }

        matchedRow = row;
        return null;
    }

    private static PostStateClassification ClassifyPostSnapshot(
        TraceTargetPin target,
        SessionServerSnapshot snapshot,
        out OracleSessionStateRow? row)
    {
        row = null;
        if (snapshot.Rows.Count == 0)
        {
            return PostStateClassification.SessionGone;
        }

        if (snapshot.Rows.Count > 1)
        {
            return PostStateClassification.Ambiguous;
        }

        if (!target.MatchesIdentity(snapshot.Identity))
        {
            return PostStateClassification.IdentityMismatch;
        }

        OracleSessionStateRow candidate = snapshot.Rows[0];
        if (candidate.Sid != target.Sid || candidate.SerialNumber != target.SerialNumber)
        {
            return PostStateClassification.SessionGone;
        }

        row = candidate;
        if (!candidate.IsUserSession || !candidate.IsDedicatedServer)
        {
            return PostStateClassification.TargetChanged;
        }

        if (candidate.IsTraceEnabled)
        {
            return PostStateClassification.Enabled;
        }

        if (candidate.IsTraceDisabled)
        {
            return PostStateClassification.Disabled;
        }

        return PostStateClassification.Unknown;
    }

    private static string FormatStopReason(TraceStopReason reason) => reason switch
    {
        TraceStopReason.Manual => "manual stop",
        TraceStopReason.Timeout => "time limit reached",
        TraceStopReason.Disconnect => "disconnect cleanup",
        TraceStopReason.ApplicationClose => "application close cleanup",
        TraceStopReason.SessionExited => "session exited",
        _ => "stop"
    };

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

    private enum PostStateClassification
    {
        Enabled,
        Disabled,
        SessionGone,
        Ambiguous,
        IdentityMismatch,
        TargetChanged,
        Unknown
    }

    private sealed class EnableSequenceOutcome
    {
        public SessionServerSnapshot? PreSnapshot { get; set; }
        public string? RejectionMessage { get; set; }
        public bool CanceledBeforeEnable { get; set; }
        public bool EnableInvoked { get; set; }
        public bool EnableSucceeded { get; set; }
        public Exception? EnableException { get; set; }
        public SessionServerSnapshot? PostSnapshot { get; set; }
        public Exception? PostException { get; set; }
    }

    private sealed class DisableSequenceOutcome
    {
        public SessionServerSnapshot? PreSnapshot { get; set; }
        public bool SessionAlreadyGone { get; set; }
        public bool AlreadyDisabled { get; set; }
        public string? AbortMessage { get; set; }
        public string? DetailMessage { get; set; }
        public bool DisableInvoked { get; set; }
        public bool DisableSucceeded { get; set; }
        public Exception? DisableException { get; set; }
        public SessionServerSnapshot? PostSnapshot { get; set; }
        public Exception? PostException { get; set; }
    }
}

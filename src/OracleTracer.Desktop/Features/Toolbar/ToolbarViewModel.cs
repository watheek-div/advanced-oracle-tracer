using System;
using System.Globalization;
using OracleTracer.Connection;
using OracleTracer.Features.Shared;
using OracleTracer.Tracing;

namespace OracleTracer.Features.Toolbar;

public sealed class ToolbarViewModel : ObservableObject
{
    private bool _isConnected;
    private bool _isConnectionBusy;
    private bool _isDisconnecting;
    private bool _isRefreshingSessions;
    private DatabaseIdentity? _identity;
    private global::OracleTracer.TraceOptions _traceOptions = new global::OracleTracer.TraceOptions();
    private TraceControlPhase _tracePhase = TraceControlPhase.Idle;
    private bool _traceCanAttemptStop;
    private bool _isLiveStreamActiveOrDraining;
    private bool _isOfflineFileLoading;
    private bool _selectedSessionEligibleForTrace;
    private string _selectedSessionTraceReason = "Select a dedicated user session to start tracing.";

    public bool IsConnected => _isConnected;
    public bool IsConnectionBusy => _isConnectionBusy;
    public bool IsDisconnecting => _isDisconnecting;
    public bool IsRefreshingSessions => _isRefreshingSessions;
    public bool IsTracing => _tracePhase == TraceControlPhase.Tracing;
    public bool IsTraceTransitioning =>
        _tracePhase == TraceControlPhase.Starting || _tracePhase == TraceControlPhase.Stopping;
    public bool IsLiveCaptureBusy =>
        _tracePhase == TraceControlPhase.Starting ||
        _tracePhase == TraceControlPhase.Tracing ||
        _tracePhase == TraceControlPhase.Stopping ||
        _isLiveStreamActiveOrDraining;

    public bool CanConnect => !_isDisconnecting && !IsTraceTransitioning;
    public bool CanRefresh => _isConnected && !_isConnectionBusy && !_isDisconnecting && !_isRefreshingSessions && !IsTraceTransitioning;
    public bool CanStartTrace =>
        _isConnected &&
        !_isConnectionBusy &&
        !_isDisconnecting &&
        !_isRefreshingSessions &&
        !_isOfflineFileLoading &&
        !_isLiveStreamActiveOrDraining &&
        _tracePhase == TraceControlPhase.Idle &&
        _selectedSessionEligibleForTrace;
    public bool CanStopTrace =>
        _tracePhase == TraceControlPhase.Tracing ||
        _tracePhase == TraceControlPhase.Starting ||
        (_tracePhase == TraceControlPhase.Unconfirmed && _traceCanAttemptStop);
    public bool CanConfigureTraceOptions => _tracePhase == TraceControlPhase.Idle && !_isLiveStreamActiveOrDraining;
    public bool CanOpenTraceFile => !IsLiveCaptureBusy;
    public bool CanExport => false;

    public string OpenTraceFileToolTip => IsLiveCaptureBusy
        ? "Stop the active live trace before opening an offline .trc file."
        : "Open .trc — open and parse a local trace file offline (Ctrl+O).";

    public string RefreshButtonToolTip => IsTraceTransitioning
        ? "Wait for the trace control operation to finish."
        : (_isRefreshingSessions
            ? "Refreshing Oracle sessions…"
            : (_isConnected && !_isConnectionBusy && !_isDisconnecting
                ? "Refresh Oracle sessions (F5)."
                : "Connect to Oracle to refresh sessions."));

    public string StartTraceToolTip
    {
        get
        {
            if (!_isConnected)
            {
                return "Connect to Oracle and select a dedicated user session to start tracing.";
            }

            if (_isConnectionBusy || _isDisconnecting)
            {
                return "Wait for the connection state change to finish.";
            }

            if (_isRefreshingSessions)
            {
                return "Wait for session refresh to finish before starting a trace.";
            }

            if (_isOfflineFileLoading)
            {
                return "Wait for the offline trace file load to finish or cancel it before starting a live trace.";
            }

            if (_isLiveStreamActiveOrDraining)
            {
                return "Wait for the previous live trace stream to finish draining before starting a new trace.";
            }

            if (_tracePhase == TraceControlPhase.Unconfirmed)
            {
                return "Resolve or clear the unconfirmed trace warning before starting a new trace.";
            }

            if (_tracePhase != TraceControlPhase.Idle)
            {
                return "A live trace operation is already active or in progress.";
            }

            return _selectedSessionEligibleForTrace
                ? "Start SQL trace on the selected dedicated session via DBMS_MONITOR.SESSION_TRACE_ENABLE."
                : _selectedSessionTraceReason;
        }
    }

    public string StopTraceToolTip
    {
        get
        {
            return _tracePhase switch
            {
                TraceControlPhase.Starting => "Cancel starting trace or stop safely if enable was already sent.",
                TraceControlPhase.Tracing => "Stop SQL trace via DBMS_MONITOR.SESSION_TRACE_DISABLE and verify state.",
                TraceControlPhase.Stopping => "Stopping SQL trace and verifying server state…",
                TraceControlPhase.Unconfirmed when _traceCanAttemptStop =>
                    "Attempt to stop and verify the unconfirmed trace session.",
                TraceControlPhase.Unconfirmed =>
                    "Automatic stop is unavailable because ownership or the original connection could not be confirmed. Verify manually with a DBA.",
                _ => "No active live trace is currently running."
            };
        }
    }

    public string ConnectionStatusText
    {
        get
        {
            if (IsConnectionBusy)
            {
                return "Connecting…";
            }

            if (IsDisconnecting)
            {
                return "Disconnecting…";
            }

            return IsConnected && _identity is not null
                ? "Connected: " + _identity.DisplayText
                : "Disconnected";
        }
    }

    public string ConnectButtonText => IsConnectionBusy
        ? "Cancel"
        : (IsDisconnecting
            ? "Disconnecting…"
            : (IsConnected ? "Disconnect" : "Connect"));

    public string ConnectButtonToolTip => IsConnectionBusy
        ? "Cancel the connection attempt."
        : (IsDisconnecting
            ? "Disconnecting from the current Oracle database."
            : (IsConnected
                ? (IsTracing
                    ? "Stop the active trace (bounded cleanup) and disconnect from Oracle."
                    : "Disconnect from the current Oracle database.")
                : "Connect to an Oracle 11g R2 database."));

    public string EnvironmentBadgeText => "Oracle 11g R2";

    public string TraceOptionsToolTip
    {
        get
        {
            string limitText = _traceOptions.EnableTimeLimit
                ? _traceOptions.AutoStopMinutes.ToString(CultureInfo.InvariantCulture) + " min (client-only)"
                : "None";
            return "Trace options (DBMS_MONITOR.SESSION_TRACE_ENABLE)" + Environment.NewLine +
                   "Capture waits: " + (_traceOptions.CaptureWaits ? "On" : "Off") + Environment.NewLine +
                   "Capture bind values: " + (_traceOptions.CaptureBindValues ? "On (sensitive)" : "Off") + Environment.NewLine +
                   "Time limit: " + limitText;
        }
    }

    public void UpdateConnectionState(
        bool isConnected,
        bool isConnectionBusy,
        bool isDisconnecting,
        DatabaseIdentity? identity)
    {
        _isConnected = isConnected;
        _isConnectionBusy = isConnectionBusy;
        _isDisconnecting = isDisconnecting;
        _identity = identity;
        if (!isConnected || isConnectionBusy || isDisconnecting)
        {
            _isRefreshingSessions = false;
        }

        NotifyAllActionStates();
        OnPropertyChanged(nameof(ConnectionStatusText));
        OnPropertyChanged(nameof(ConnectButtonText));
        OnPropertyChanged(nameof(ConnectButtonToolTip));
    }

    public void UpdateRefreshState(bool isRefreshingSessions)
    {
        bool effective = isRefreshingSessions && _isConnected && !_isConnectionBusy && !_isDisconnecting;
        if (SetProperty(ref _isRefreshingSessions, effective, nameof(IsRefreshingSessions)))
        {
            NotifyAllActionStates();
        }
    }

    public void UpdateTraceControlState(TraceControlStateSnapshot snapshot)
    {
        if (snapshot is null)
        {
            return;
        }

        _tracePhase = snapshot.Phase;
        _traceCanAttemptStop = snapshot.CanAttemptStop;
        NotifyAllActionStates();
        OnPropertyChanged(nameof(IsTracing));
        OnPropertyChanged(nameof(IsTraceTransitioning));
        OnPropertyChanged(nameof(IsLiveCaptureBusy));
        OnPropertyChanged(nameof(ConnectButtonToolTip));
    }

    public void UpdateLiveStreamActive(bool isActiveOrDraining)
    {
        if (SetProperty(ref _isLiveStreamActiveOrDraining, isActiveOrDraining, nameof(IsLiveCaptureBusy)))
        {
            NotifyAllActionStates();
        }
    }

    public void UpdateOfflineFileLoading(bool isLoading)
    {
        if (SetProperty(ref _isOfflineFileLoading, isLoading))
        {
            OnPropertyChanged(nameof(CanStartTrace));
            OnPropertyChanged(nameof(StartTraceToolTip));
        }
    }

    public void UpdateTraceOptions(global::OracleTracer.TraceOptions options)
    {
        if (options is null)
        {
            return;
        }

        _traceOptions = options.Clone();
        OnPropertyChanged(nameof(TraceOptionsToolTip));
    }

    public void UpdateSelectedSessionEligibility(bool eligible, string? blockedReason = null)
    {
        _selectedSessionEligibleForTrace = eligible;
        _selectedSessionTraceReason = string.IsNullOrWhiteSpace(blockedReason)
            ? "Select a dedicated user session to start tracing."
            : blockedReason!.Trim();
        OnPropertyChanged(nameof(CanStartTrace));
        OnPropertyChanged(nameof(StartTraceToolTip));
    }

    public void NotifySelectedSessionChanged()
    {
        OnPropertyChanged(nameof(CanStartTrace));
        OnPropertyChanged(nameof(StartTraceToolTip));
    }

    private void NotifyAllActionStates()
    {
        OnPropertyChanged(nameof(IsConnected));
        OnPropertyChanged(nameof(IsConnectionBusy));
        OnPropertyChanged(nameof(IsDisconnecting));
        OnPropertyChanged(nameof(IsRefreshingSessions));
        OnPropertyChanged(nameof(CanConnect));
        OnPropertyChanged(nameof(CanRefresh));
        OnPropertyChanged(nameof(RefreshButtonToolTip));
        OnPropertyChanged(nameof(CanStartTrace));
        OnPropertyChanged(nameof(StartTraceToolTip));
        OnPropertyChanged(nameof(CanStopTrace));
        OnPropertyChanged(nameof(StopTraceToolTip));
        OnPropertyChanged(nameof(CanConfigureTraceOptions));
        OnPropertyChanged(nameof(CanOpenTraceFile));
        OnPropertyChanged(nameof(OpenTraceFileToolTip));
        OnPropertyChanged(nameof(IsLiveCaptureBusy));
    }
}

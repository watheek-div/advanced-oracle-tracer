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
    private bool _isExporting;
    private bool _hasExportSource;
    private bool _canExportRawTraceSource;
    private bool _exportSourceIncomplete;
    private string _exportRawUnavailableReason = "No completed trace file or live capture is available.";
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
        !_isExporting &&
        !_isLiveStreamActiveOrDraining &&
        _tracePhase == TraceControlPhase.Idle &&
        _selectedSessionEligibleForTrace;
    public bool CanStopTrace =>
        _tracePhase == TraceControlPhase.Tracing ||
        _tracePhase == TraceControlPhase.Starting ||
        (_tracePhase == TraceControlPhase.Unconfirmed && _traceCanAttemptStop);
    public bool CanConfigureTraceOptions => _tracePhase == TraceControlPhase.Idle && !_isLiveStreamActiveOrDraining && !_isExporting;
    public bool CanOpenTraceFile => !IsLiveCaptureBusy && !_isExporting;
    public bool IsExporting => _isExporting;
    public bool CanExport => _hasExportSource && !_isOfflineFileLoading && !IsLiveCaptureBusy && !_isExporting;
    public bool CanExportTraceFile => CanExport && _canExportRawTraceSource;
    public bool CanExportCsv => CanExport;
    public bool CanExportSql => CanExport;

    public string ExportToolTip
    {
        get
        {
            if (_isExporting)
            {
                return "An export is currently in progress. Cancel or wait for it to finish.";
            }

            if (IsLiveCaptureBusy)
            {
                return "Stop the active live trace before exporting.";
            }

            if (_isOfflineFileLoading)
            {
                return "Wait for the offline trace file load to finish or cancel it before exporting.";
            }

            if (!_hasExportSource)
            {
                return "Open an offline .trc file or stop a live trace capture to enable export.";
            }

            return _exportSourceIncomplete
                ? "Export retained filtered events (.csv/.sql). Exact .trc export is unavailable because capture did not complete cleanly."
                : "Export original/captured .trc bytes, filtered events (.csv), or original SQL statements (.sql).";
        }
    }

    public string ExportTraceFileToolTip => !CanExport
        ? ExportToolTip
        : (_canExportRawTraceSource
            ? "Export the original .trc file byte-for-byte, or the exact live captured byte interval only."
            : _exportRawUnavailableReason);

    public string ExportCsvToolTip => !CanExport
        ? ExportToolTip
        : (_exportSourceIncomplete
            ? "Export currently filtered retained events in original source order to UTF-8 CSV (incomplete capture)."
            : "Export currently filtered events in original source order to UTF-8 CSV with spreadsheet formula protection.");

    public string ExportSqlToolTip => !CanExport
        ? ExportToolTip
        : (_exportSourceIncomplete
            ? "Export original SQL statements from currently filtered retained events (incomplete capture, no bind substitution)."
            : "Export original SQL statements from currently filtered events in original source order (no bind substitution).");

    public string OpenTraceFileToolTip => _isExporting
        ? "Wait for the active export to finish or cancel it before opening another trace file."
        : (IsLiveCaptureBusy
            ? "Stop the active live trace before opening an offline .trc file."
            : "Open .trc — open and parse a local trace file offline (Ctrl+O).");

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

            if (_isExporting)
            {
                return "Wait for the active export to finish or cancel it before starting a live trace.";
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
                : "Connect to an Oracle database."));

    public string ServerVersionText =>
        IsConnected && !IsConnectionBusy && !IsDisconnecting && _identity?.ServerVersion is { Length: > 0 } version
            ? version
            : string.Empty;

    public bool HasServerVersion => !string.IsNullOrEmpty(ServerVersionText);

    public string? ServerVersionToolTip => HasServerVersion
        ? "Database server version: " + ServerVersionText
        : null;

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
        _identity = isConnected && !isConnectionBusy && !isDisconnecting ? identity : null;
        if (!isConnected || isConnectionBusy || isDisconnecting)
        {
            _isRefreshingSessions = false;
        }

        NotifyAllActionStates();
        OnPropertyChanged(nameof(ConnectionStatusText));
        OnPropertyChanged(nameof(ServerVersionText));
        OnPropertyChanged(nameof(HasServerVersion));
        OnPropertyChanged(nameof(ServerVersionToolTip));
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
            NotifyAllActionStates();
        }
    }

    public void UpdateExportingState(bool isExporting)
    {
        if (SetProperty(ref _isExporting, isExporting, nameof(IsExporting)))
        {
            NotifyAllActionStates();
        }
    }

    public void UpdateExportSourceState(
        bool hasExportSource,
        bool canExportRawTrace,
        bool isIncomplete,
        string? rawUnavailableReason = null)
    {
        _hasExportSource = hasExportSource;
        _canExportRawTraceSource = hasExportSource && canExportRawTrace;
        _exportSourceIncomplete = hasExportSource && isIncomplete;
        _exportRawUnavailableReason = string.IsNullOrWhiteSpace(rawUnavailableReason)
            ? "Exact .trc export is unavailable because the source capture did not complete cleanly."
            : rawUnavailableReason!.Trim();
        NotifyExportStates();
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
        NotifyExportStates();
    }

    private void NotifyExportStates()
    {
        OnPropertyChanged(nameof(IsExporting));
        OnPropertyChanged(nameof(CanExport));
        OnPropertyChanged(nameof(CanExportTraceFile));
        OnPropertyChanged(nameof(CanExportCsv));
        OnPropertyChanged(nameof(CanExportSql));
        OnPropertyChanged(nameof(ExportToolTip));
        OnPropertyChanged(nameof(ExportTraceFileToolTip));
        OnPropertyChanged(nameof(ExportCsvToolTip));
        OnPropertyChanged(nameof(ExportSqlToolTip));
    }
}

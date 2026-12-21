using System;
using System.Globalization;
using OracleTracer.Connection;
using OracleTracer.Features.Shared;

namespace OracleTracer.Features.Toolbar;

public sealed class ToolbarViewModel : ObservableObject
{
    private bool _isConnected;
    private bool _isConnectionBusy;
    private bool _isDisconnecting;
    private bool _isRefreshingSessions;
    private DatabaseIdentity? _identity;
    private global::OracleTracer.TraceOptions _traceOptions = new global::OracleTracer.TraceOptions();

    public bool IsConnected => _isConnected;
    public bool IsConnectionBusy => _isConnectionBusy;
    public bool IsDisconnecting => _isDisconnecting;
    public bool IsRefreshingSessions => _isRefreshingSessions;
    public bool IsTracing => false;

    public bool CanConnect => !IsTracing && !IsDisconnecting;
    public bool CanRefresh => _isConnected && !_isConnectionBusy && !_isDisconnecting && !_isRefreshingSessions;
    public bool CanStartTrace => false;
    public bool CanStopTrace => IsTracing;
    public bool CanConfigureTraceOptions => !IsTracing;
    public bool CanOpenTraceFile => !IsTracing;
    public bool CanExport => false;

    public string RefreshButtonToolTip => _isRefreshingSessions
        ? "Refreshing Oracle sessions…"
        : (_isConnected && !_isConnectionBusy && !_isDisconnecting
            ? "Refresh Oracle sessions (F5)."
            : "Connect to Oracle to refresh sessions.");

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
                ? "Disconnect from the current Oracle database."
                : "Connect to an Oracle 11g R2 database."));

    public string EnvironmentBadgeText => "Oracle 11g R2";

    public string TraceOptionsToolTip =>
        "Trace options (saved for future live tracing)" + Environment.NewLine +
        "Capture waits: " + (_traceOptions.CaptureWaits ? "On" : "Off") + Environment.NewLine +
        "Capture bind values: " + (_traceOptions.CaptureBindValues ? "On" : "Off") + Environment.NewLine +
        "Auto stop: " + _traceOptions.AutoStopMinutes.ToString(CultureInfo.InvariantCulture) + " min";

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

        OnPropertyChanged(nameof(IsConnected));
        OnPropertyChanged(nameof(IsConnectionBusy));
        OnPropertyChanged(nameof(IsDisconnecting));
        OnPropertyChanged(nameof(IsRefreshingSessions));
        OnPropertyChanged(nameof(CanConnect));
        OnPropertyChanged(nameof(CanRefresh));
        OnPropertyChanged(nameof(RefreshButtonToolTip));
        OnPropertyChanged(nameof(CanStartTrace));
        OnPropertyChanged(nameof(CanConfigureTraceOptions));
        OnPropertyChanged(nameof(CanOpenTraceFile));
        OnPropertyChanged(nameof(ConnectionStatusText));
        OnPropertyChanged(nameof(ConnectButtonText));
        OnPropertyChanged(nameof(ConnectButtonToolTip));
    }

    public void UpdateRefreshState(bool isRefreshingSessions)
    {
        bool effective = isRefreshingSessions && _isConnected && !_isConnectionBusy && !_isDisconnecting;
        if (SetProperty(ref _isRefreshingSessions, effective, nameof(IsRefreshingSessions)))
        {
            OnPropertyChanged(nameof(CanRefresh));
            OnPropertyChanged(nameof(RefreshButtonToolTip));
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

    public void NotifySelectedSessionChanged() =>
        OnPropertyChanged(nameof(CanStartTrace));
}

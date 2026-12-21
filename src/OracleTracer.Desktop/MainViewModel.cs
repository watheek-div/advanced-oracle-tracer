using System;
using System.Collections.ObjectModel;
using System.Globalization;
using System.Threading;
using System.Threading.Tasks;
using OracleTracer.Connection;
using OracleTracer.Features.EventDetails;
using OracleTracer.Features.Sessions;
using OracleTracer.Features.Shared;
using OracleTracer.Features.Toolbar;
using OracleTracer.Features.TraceEvents;

namespace OracleTracer;

public sealed class MainViewModel : ObservableObject, IDisposable
{
    private readonly ConnectionCoordinator _connectionCoordinator;
    private TraceOptions _traceOptions = new TraceOptions();

    public MainViewModel(IOracleConnector? connector = null)
    {
        _connectionCoordinator = new ConnectionCoordinator(connector ?? new OracleConnector());

        Toolbar = new ToolbarViewModel();
        SessionsPanel = new SessionsViewModel();
        TraceEventsPanel = new TraceEventsViewModel();
        EventDetailsPanel = new EventDetailsViewModel();

        SessionsPanel.SelectedSessionChanged += (_, _) =>
        {
            Toolbar.NotifySelectedSessionChanged();
            OnPropertyChanged(nameof(FooterSessionText));
        };

        TraceEventsPanel.SelectedEventChanged += (_, _) =>
        {
            EventDetailsPanel.SelectedEvent = TraceEventsPanel.SelectedEvent;
        };

        TraceEventsPanel.DerivedStateChanged += (_, _) =>
        {
            OnPropertyChanged(nameof(CanFilterEvents));
            OnPropertyChanged(nameof(FooterMetricsText));
        };

        TraceEventsPanel.TraceFileStateChanged += (_, _) =>
        {
            EventDetailsPanel.UpdateTraceFileState(
                TraceEventsPanel.SelectedTraceFileName,
                TraceEventsPanel.SelectedTraceFileSizeBytes);
            OnPropertyChanged(nameof(SelectedTraceFileName));
            OnPropertyChanged(nameof(SelectedTraceFileTooltip));
            OnPropertyChanged(nameof(FooterSourceText));
        };

        EventDetailsPanel.RawTraceTextChanged += (_, _) =>
        {
            OnPropertyChanged(nameof(FooterMetricsText));
        };
    }

    public ToolbarViewModel Toolbar { get; }
    public SessionsViewModel SessionsPanel { get; }
    public TraceEventsViewModel TraceEventsPanel { get; }
    public EventDetailsViewModel EventDetailsPanel { get; }

    public ObservableCollection<SessionRow> Sessions => SessionsPanel.Sessions;
    public ObservableCollection<TraceEventRow> TraceEvents => TraceEventsPanel.TraceEvents;

    public bool IsConnected => _connectionCoordinator.IsConnected;
    public bool IsConnectionBusy => _connectionCoordinator.IsConnecting;
    public bool IsDisconnecting => _connectionCoordinator.IsDisconnecting;

    public bool CanConfigureTraceOptions => Toolbar.CanConfigureTraceOptions;
    public bool CanOpenTraceFile => Toolbar.CanOpenTraceFile;
    public bool CanFilterSessions => SessionsPanel.CanFilterSessions;
    public bool CanFilterEvents => TraceEventsPanel.CanFilterEvents;

    public string ConnectionStatusText => Toolbar.ConnectionStatusText;
    public string SelectedTraceFileName => TraceEventsPanel.SelectedTraceFileName;
    public string SelectedTraceFileTooltip => TraceEventsPanel.SelectedTraceFileTooltip;
    public int DetailsTabIndex => EventDetailsPanel.DetailsTabIndex;
    public TraceOptions TraceOptions => _traceOptions;

    public string FooterSessionText => SessionsPanel.SelectedSession is not null
        ? "Selected SID " + SessionsPanel.SelectedSession.Sid.ToString(CultureInfo.InvariantCulture)
        : "No session selected";

    public string FooterSourceText => TraceEventsPanel.HasSelectedTraceFile
        ? TraceEventsPanel.SelectedTraceFileName + " · Parser pending"
        : "No trace loaded";

    public string FooterMetricsText
    {
        get
        {
            if (TraceEventsPanel.HasSelectedTraceFile && TraceEvents.Count == 0)
            {
                return TraceEventsPanel.SelectedTraceFileSizeBytes.HasValue
                    ? "Not parsed · " + ByteSizeFormatter.Format(TraceEventsPanel.SelectedTraceFileSizeBytes.Value)
                    : "Not parsed";
            }

            return TraceEventsPanel.VisibleEventCount.ToString(CultureInfo.InvariantCulture) + " events · " +
                   ByteSizeFormatter.Format(EventDetailsPanel.RawTraceText.Length);
        }
    }

    public async Task<ConnectionAttemptResult> ConnectAsync(
        OracleConnectionSettings settings,
        TimeSpan timeout)
    {
        Task<ConnectionAttemptResult> connectTask =
            _connectionCoordinator.ConnectAsync(settings, timeout, CancellationToken.None);
        NotifyConnectionState();

        ConnectionAttemptResult result = await connectTask;
        NotifyConnectionState();
        return result;
    }

    public void CancelConnect()
    {
        _connectionCoordinator.Cancel();
        NotifyConnectionState();
    }

    public async Task DisconnectAsync()
    {
        Task disconnectTask = _connectionCoordinator.DisconnectAsync();
        NotifyConnectionState();
        await disconnectTask;
        NotifyConnectionState();
    }

    public void Dispose()
    {
        _connectionCoordinator.Dispose();
    }

    public void SetSelectedTraceFile(string filePath)
    {
        if (!TraceEventsPanel.SetSelectedTraceFile(filePath))
        {
            return;
        }

        EventDetailsPanel.ResetForTraceFileSelection(
            TraceEventsPanel.SelectedTraceFileName,
            TraceEventsPanel.SelectedTraceFileSizeBytes);
    }

    public void ClearSelectedTraceFile()
    {
        if (!TraceEventsPanel.ClearSelectedTraceFile())
        {
            return;
        }

        EventDetailsPanel.ResetForTraceFileCleared();
    }

    public void ApplyTraceOptions(TraceOptions options)
    {
        if (options is null)
        {
            return;
        }

        _traceOptions = options.Clone();
        Toolbar.UpdateTraceOptions(_traceOptions);
        OnPropertyChanged(nameof(TraceOptions));
    }

    public string GetCopyText() => EventDetailsPanel.GetCopyText();

    public static string FormatBytes(long bytes) => ByteSizeFormatter.Format(bytes);

    private void NotifyConnectionState()
    {
        bool isConnected = _connectionCoordinator.IsConnected;
        bool isConnecting = _connectionCoordinator.IsConnecting;
        bool isDisconnecting = _connectionCoordinator.IsDisconnecting;

        Toolbar.UpdateConnectionState(
            isConnected,
            isConnecting,
            isDisconnecting,
            _connectionCoordinator.Identity);
        SessionsPanel.UpdateConnectionState(isConnected, isConnecting, isDisconnecting);

        OnPropertyChanged(nameof(IsConnected));
        OnPropertyChanged(nameof(IsConnectionBusy));
        OnPropertyChanged(nameof(IsDisconnecting));
        OnPropertyChanged(nameof(CanConfigureTraceOptions));
        OnPropertyChanged(nameof(CanOpenTraceFile));
        OnPropertyChanged(nameof(CanFilterSessions));
        OnPropertyChanged(nameof(ConnectionStatusText));
    }
}

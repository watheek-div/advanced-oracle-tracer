using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Runtime.CompilerServices;
using System.Security;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Data;
using OracleTracer.Connection;

namespace OracleTracer;

public sealed class MainViewModel : INotifyPropertyChanged, IDisposable
{
    private const string AllStatusesOption = "All statuses";
    private const string AllEventsOption = "All events";

    private readonly ICollectionView _sessionsView;
    private readonly ICollectionView _traceEventsView;
    private readonly ConnectionCoordinator _connectionCoordinator;

    private string _sessionSearchText = string.Empty;
    private string _selectedSessionStatus = AllStatusesOption;
    private SessionRow? _selectedSession;

    private string _eventSearchText = string.Empty;
    private string _selectedEventKind = AllEventsOption;
    private TraceEventRow? _selectedEvent;

    private int _detailsTabIndex;
    private string _rawTraceText = string.Empty;

    private string? _selectedTraceFilePath;
    private string _selectedTraceFileName = string.Empty;
    private long? _selectedTraceFileSizeBytes;

    private TraceOptions _traceOptions = new TraceOptions();

    public event PropertyChangedEventHandler? PropertyChanged;

    public MainViewModel(IOracleConnector? connector = null)
    {
        _connectionCoordinator = new ConnectionCoordinator(connector ?? new OracleConnector());

        SessionStatusFilters = new[] { AllStatusesOption, "Active", "Inactive", "Blocked" };
        EventKindFilters = new[] { AllEventsOption, "SQL", "WAIT", "ERROR" };

        Sessions = new ObservableCollection<SessionRow>();
        TraceEvents = new ObservableCollection<TraceEventRow>();

        _sessionsView = CollectionViewSource.GetDefaultView(Sessions);
        _sessionsView.Filter = FilterSession;

        _traceEventsView = CollectionViewSource.GetDefaultView(TraceEvents);
        _traceEventsView.Filter = FilterTraceEvent;
    }

    public IReadOnlyList<string> SessionStatusFilters { get; }
    public IReadOnlyList<string> EventKindFilters { get; }

    public ObservableCollection<SessionRow> Sessions { get; }
    public ObservableCollection<TraceEventRow> TraceEvents { get; }

    public ICollectionView SessionsView => _sessionsView;
    public ICollectionView TraceEventsView => _traceEventsView;

    public bool IsConnected => _connectionCoordinator.IsConnected;
    public bool IsConnectionBusy => _connectionCoordinator.IsConnecting;
    public bool IsDisconnecting => _connectionCoordinator.IsDisconnecting;
    public bool IsTracing => false;

    public bool CanConnect => !IsTracing && !IsDisconnecting;
    public bool CanRefresh => false;
    public bool CanStartTrace => false;
    public bool CanStopTrace => IsTracing;
    public bool CanConfigureTraceOptions => !IsTracing;
    public bool CanOpenTraceFile => !IsTracing;
    public bool CanExport => false;

    public bool CanFilterSessions => false;
    public bool CanFilterEvents => TraceEvents.Count > 0;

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

            DatabaseIdentity? identity = _connectionCoordinator.Identity;
            return IsConnected && identity is not null
                ? "Connected: " + identity.DisplayText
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

    public string SessionSearchText
    {
        get => _sessionSearchText;
        set
        {
            if (SetProperty(ref _sessionSearchText, value ?? string.Empty))
            {
                _sessionsView.Refresh();
                NotifySessionDerivedState();
            }
        }
    }

    public string SelectedSessionStatus
    {
        get => _selectedSessionStatus;
        set
        {
            if (SetProperty(ref _selectedSessionStatus, string.IsNullOrEmpty(value) ? AllStatusesOption : value))
            {
                _sessionsView.Refresh();
                NotifySessionDerivedState();
            }
        }
    }

    public SessionRow? SelectedSession
    {
        get => _selectedSession;
        set
        {
            if (SetProperty(ref _selectedSession, value))
            {
                OnPropertyChanged(nameof(CanStartTrace));
                OnPropertyChanged(nameof(FooterSessionText));
            }
        }
    }

    public int VisibleSessionCount => _sessionsView.Cast<object>().Count();
    public bool HasVisibleSessions => VisibleSessionCount > 0;

    public string SessionsEmptyTitle => IsConnectionBusy
        ? "Connecting…"
        : (IsDisconnecting
            ? "Disconnecting…"
            : (IsConnected ? "Sessions not loaded" : "Disconnected"));

    public string SessionsEmptyDescription => IsConnectionBusy
        ? "Waiting for Oracle to accept the connection or report an error. Use Cancel to stop."
        : (IsDisconnecting
            ? "Releasing the Oracle connection before returning to the disconnected state."
            : (IsConnected
                ? "The database connection is active. Session listing is not yet implemented."
                : "Connect to an Oracle 11g R2 database, or select a local .trc file offline using Open .trc."));

    public string EventSearchText
    {
        get => _eventSearchText;
        set
        {
            if (SetProperty(ref _eventSearchText, value ?? string.Empty))
            {
                _traceEventsView.Refresh();
                NotifyEventDerivedState();
            }
        }
    }

    public string SelectedEventKind
    {
        get => _selectedEventKind;
        set
        {
            if (SetProperty(ref _selectedEventKind, string.IsNullOrEmpty(value) ? AllEventsOption : value))
            {
                _traceEventsView.Refresh();
                NotifyEventDerivedState();
            }
        }
    }

    public TraceEventRow? SelectedEvent
    {
        get => _selectedEvent;
        set
        {
            if (SetProperty(ref _selectedEvent, value))
            {
                OnPropertyChanged(nameof(HasSelectedEvent));
                OnPropertyChanged(nameof(SelectedEventHeading));
                OnPropertyChanged(nameof(SelectedEventElapsedDisplay));
                OnPropertyChanged(nameof(SelectedEventRowsDisplay));
                OnPropertyChanged(nameof(SelectedEventHasBinds));
                OnPropertyChanged(nameof(CanCopy));
                OnPropertyChanged(nameof(CopyToolTip));
            }
        }
    }

    public bool HasSelectedEvent => SelectedEvent is not null;
    public bool SelectedEventHasBinds => SelectedEvent?.HasBindVariables ?? false;

    public string SelectedEventHeading => SelectedEvent is not null
        ? (SelectedEvent.IsSqlEvent
            ? "SQL statement #" + SelectedEvent.Number.ToString(CultureInfo.InvariantCulture)
            : "Event #" + SelectedEvent.Number.ToString(CultureInfo.InvariantCulture))
        : "No event selected";

    public string SelectedEventElapsedDisplay => SelectedEvent?.ElapsedDetailDisplay ?? "—";
    public string SelectedEventRowsDisplay => SelectedEvent?.RowsDisplay ?? "—";

    public int VisibleEventCount => _traceEventsView.Cast<object>().Count();
    public bool HasVisibleEvents => VisibleEventCount > 0;

    public string EventsEmptyTitle
    {
        get
        {
            if (TraceEvents.Count > 0)
            {
                return "No matching events";
            }

            return HasSelectedTraceFile
                ? SelectedTraceFileName
                : "No trace loaded";
        }
    }

    public string EventsEmptyDescription
    {
        get
        {
            if (TraceEvents.Count > 0)
            {
                return "Try adjusting or clearing your trace search and event type filter.";
            }

            if (HasSelectedTraceFile)
            {
                string sizeSuffix = SelectedTraceFileSizeBytes.HasValue
                    ? " (" + FormatBytes(SelectedTraceFileSizeBytes.Value) + ")"
                    : string.Empty;
                return "Selected offline" + sizeSuffix + " — trace parsing is not yet implemented. File contents have not been read.";
            }

            return "Select a local .trc file offline with Open .trc, or wait for live capture once database connectivity is implemented.";
        }
    }

    public int DetailsTabIndex
    {
        get => _detailsTabIndex;
        set
        {
            if (SetProperty(ref _detailsTabIndex, value))
            {
                OnPropertyChanged(nameof(CanCopy));
                OnPropertyChanged(nameof(CopyToolTip));
            }
        }
    }

    public string RawTraceText
    {
        get => _rawTraceText;
        private set
        {
            if (SetProperty(ref _rawTraceText, value))
            {
                OnPropertyChanged(nameof(HasRawTraceText));
                OnPropertyChanged(nameof(CanCopy));
                OnPropertyChanged(nameof(CopyToolTip));
            }
        }
    }

    public bool HasRawTraceText => !string.IsNullOrEmpty(RawTraceText);

    public string RawTraceEmptyMessage => HasSelectedTraceFile
        ? "Selected file: " + SelectedTraceFileName + Environment.NewLine +
          "Raw trace display is not available yet because trace file parsing has not been implemented."
        : "No raw trace loaded.";

    public string DetailsOfflineNote => HasSelectedTraceFile
        ? "Selected file: " + SelectedTraceFileName +
          (SelectedTraceFileSizeBytes.HasValue ? " · " + FormatBytes(SelectedTraceFileSizeBytes.Value) : string.Empty) +
          " (parser pending — contents not read)"
        : "Select a trace event once parsing or live tracing is implemented to inspect SQL, bind variables, metrics, and raw trace text.";

    public bool HasSelectedTraceFile => !string.IsNullOrEmpty(_selectedTraceFileName);
    public string? SelectedTraceFilePath => _selectedTraceFilePath;
    public string SelectedTraceFileName => _selectedTraceFileName;
    public long? SelectedTraceFileSizeBytes => _selectedTraceFileSizeBytes;

    public string SelectedTraceFileTooltip => HasSelectedTraceFile
        ? (_selectedTraceFilePath ?? _selectedTraceFileName) + Environment.NewLine + "Selected offline — parser pending (contents not read)."
        : "No trace file selected.";

    public string SelectedTraceFileSizeDisplay => SelectedTraceFileSizeBytes.HasValue
        ? FormatBytes(SelectedTraceFileSizeBytes.Value)
        : string.Empty;

    public string FooterSessionText => SelectedSession is not null
        ? "Selected SID " + SelectedSession.Sid.ToString(CultureInfo.InvariantCulture)
        : "No session selected";

    public string FooterSourceText => HasSelectedTraceFile
        ? SelectedTraceFileName + " · Parser pending"
        : "No trace loaded";

    public string FooterMetricsText
    {
        get
        {
            if (HasSelectedTraceFile && TraceEvents.Count == 0)
            {
                return SelectedTraceFileSizeBytes.HasValue
                    ? "Not parsed · " + FormatBytes(SelectedTraceFileSizeBytes.Value)
                    : "Not parsed";
            }

            return VisibleEventCount.ToString(CultureInfo.InvariantCulture) + " events · " +
                   FormatBytes(RawTraceText.Length);
        }
    }

    public TraceOptions TraceOptions => _traceOptions;

    public string TraceOptionsToolTip =>
        "Trace options (saved for future live tracing)" + Environment.NewLine +
        "Capture waits: " + (_traceOptions.CaptureWaits ? "On" : "Off") + Environment.NewLine +
        "Capture bind values: " + (_traceOptions.CaptureBindValues ? "On" : "Off") + Environment.NewLine +
        "Auto stop: " + _traceOptions.AutoStopMinutes.ToString(CultureInfo.InvariantCulture) + " min";

    public bool CanCopy => !string.IsNullOrEmpty(GetCopyText());

    public string CopyToolTip => CanCopy
        ? (DetailsTabIndex == 1 ? "Copy raw trace block to clipboard." : "Copy selected SQL or event text to clipboard.")
        : "Select a trace event with text to enable copying.";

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
        if (string.IsNullOrWhiteSpace(filePath))
        {
            return;
        }

        string fileName = Path.GetFileName(filePath);
        if (string.IsNullOrEmpty(fileName))
        {
            fileName = filePath;
        }

        long? fileSize = TryGetFileSize(filePath);

        _selectedTraceFilePath = filePath;
        _selectedTraceFileName = fileName;
        _selectedTraceFileSizeBytes = fileSize;

        // Offline selection only: do not read or parse the file contents in issue #4.
        RawTraceText = string.Empty;
        SelectedEvent = null;
        DetailsTabIndex = 0;

        NotifyTraceFileState();
        NotifyEventDerivedState();
    }

    public void ClearSelectedTraceFile()
    {
        if (!HasSelectedTraceFile)
        {
            return;
        }

        _selectedTraceFilePath = null;
        _selectedTraceFileName = string.Empty;
        _selectedTraceFileSizeBytes = null;

        RawTraceText = string.Empty;
        SelectedEvent = null;

        NotifyTraceFileState();
        NotifyEventDerivedState();
    }

    public void ApplyTraceOptions(TraceOptions options)
    {
        if (options is null)
        {
            return;
        }

        _traceOptions = options.Clone();
        OnPropertyChanged(nameof(TraceOptions));
        OnPropertyChanged(nameof(TraceOptionsToolTip));
    }

    public string GetCopyText()
    {
        if (SelectedEvent is null)
        {
            return string.Empty;
        }

        return DetailsTabIndex == 1
            ? (SelectedEvent.RawBlock ?? string.Empty)
            : (SelectedEvent.Statement ?? string.Empty);
    }

    private bool FilterSession(object obj)
    {
        if (obj is not SessionRow row)
        {
            return false;
        }

        if (!string.Equals(_selectedSessionStatus, AllStatusesOption, StringComparison.OrdinalIgnoreCase) &&
            !string.Equals(row.Status, _selectedSessionStatus, StringComparison.OrdinalIgnoreCase))
        {
            return false;
        }

        string query = _sessionSearchText.Trim();
        if (query.Length == 0)
        {
            return true;
        }

        return ContainsIgnoreCase(row.Sid.ToString(CultureInfo.InvariantCulture), query)
               || ContainsIgnoreCase(row.SerialNumber.ToString(CultureInfo.InvariantCulture), query)
               || ContainsIgnoreCase(row.Username, query)
               || ContainsIgnoreCase(row.Machine, query)
               || ContainsIgnoreCase(row.Program, query)
               || ContainsIgnoreCase(row.Status, query)
               || ContainsIgnoreCase(row.SqlId, query)
               || ContainsIgnoreCase(row.TraceFile, query);
    }

    private bool FilterTraceEvent(object obj)
    {
        if (obj is not TraceEventRow row)
        {
            return false;
        }

        if (string.Equals(_selectedEventKind, "SQL", StringComparison.OrdinalIgnoreCase))
        {
            if (!row.IsSqlEvent)
            {
                return false;
            }
        }
        else if (!string.Equals(_selectedEventKind, AllEventsOption, StringComparison.OrdinalIgnoreCase))
        {
            if (!string.Equals(row.Kind, _selectedEventKind, StringComparison.OrdinalIgnoreCase))
            {
                return false;
            }
        }

        string query = _eventSearchText.Trim();
        if (query.Length == 0)
        {
            return true;
        }

        return ContainsIgnoreCase(row.Statement, query)
               || ContainsIgnoreCase(row.Summary, query)
               || ContainsIgnoreCase(row.Kind, query);
    }

    private static bool ContainsIgnoreCase(string? source, string value)
    {
        if (string.IsNullOrEmpty(source))
        {
            return false;
        }

        return source!.IndexOf(value, StringComparison.OrdinalIgnoreCase) >= 0;
    }

    private static long? TryGetFileSize(string filePath)
    {
        try
        {
            var info = new FileInfo(filePath);
            return info.Exists ? info.Length : (long?)null;
        }
        catch (Exception ex) when (
            ex is IOException ||
            ex is UnauthorizedAccessException ||
            ex is SecurityException ||
            ex is NotSupportedException ||
            ex is ArgumentException)
        {
            return null;
        }
    }

    public static string FormatBytes(long bytes)
    {
        if (bytes < 0)
        {
            return "0 B";
        }

        double kb = bytes / 1024.0;
        if (kb < 1024.0)
        {
            return kb.ToString("0.0", CultureInfo.InvariantCulture) + " KB";
        }

        double mb = kb / 1024.0;
        return mb.ToString("0.0", CultureInfo.InvariantCulture) + " MB";
    }

    private void NotifyConnectionState()
    {
        OnPropertyChanged(nameof(IsConnected));
        OnPropertyChanged(nameof(IsConnectionBusy));
        OnPropertyChanged(nameof(IsDisconnecting));
        OnPropertyChanged(nameof(CanConnect));
        OnPropertyChanged(nameof(CanRefresh));
        OnPropertyChanged(nameof(CanStartTrace));
        OnPropertyChanged(nameof(CanConfigureTraceOptions));
        OnPropertyChanged(nameof(CanOpenTraceFile));
        OnPropertyChanged(nameof(CanFilterSessions));
        OnPropertyChanged(nameof(ConnectionStatusText));
        OnPropertyChanged(nameof(ConnectButtonText));
        OnPropertyChanged(nameof(ConnectButtonToolTip));
        OnPropertyChanged(nameof(SessionsEmptyTitle));
        OnPropertyChanged(nameof(SessionsEmptyDescription));
    }

    private void NotifySessionDerivedState()
    {
        OnPropertyChanged(nameof(VisibleSessionCount));
        OnPropertyChanged(nameof(HasVisibleSessions));
        OnPropertyChanged(nameof(SessionsEmptyTitle));
        OnPropertyChanged(nameof(SessionsEmptyDescription));
        OnPropertyChanged(nameof(CanFilterSessions));
    }

    private void NotifyEventDerivedState()
    {
        OnPropertyChanged(nameof(VisibleEventCount));
        OnPropertyChanged(nameof(HasVisibleEvents));
        OnPropertyChanged(nameof(CanFilterEvents));
        OnPropertyChanged(nameof(EventsEmptyTitle));
        OnPropertyChanged(nameof(EventsEmptyDescription));
        OnPropertyChanged(nameof(FooterMetricsText));
        OnPropertyChanged(nameof(DetailsOfflineNote));
        OnPropertyChanged(nameof(RawTraceEmptyMessage));
    }

    private void NotifyTraceFileState()
    {
        OnPropertyChanged(nameof(HasSelectedTraceFile));
        OnPropertyChanged(nameof(SelectedTraceFilePath));
        OnPropertyChanged(nameof(SelectedTraceFileName));
        OnPropertyChanged(nameof(SelectedTraceFileSizeBytes));
        OnPropertyChanged(nameof(SelectedTraceFileSizeDisplay));
        OnPropertyChanged(nameof(SelectedTraceFileTooltip));
        OnPropertyChanged(nameof(FooterSourceText));
    }

    private bool SetProperty<T>(ref T storage, T value, [CallerMemberName] string? propertyName = null)
    {
        if (EqualityComparer<T>.Default.Equals(storage, value))
        {
            return false;
        }

        storage = value;
        OnPropertyChanged(propertyName);
        return true;
    }

    private void OnPropertyChanged([CallerMemberName] string? propertyName = null) =>
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(propertyName));
}

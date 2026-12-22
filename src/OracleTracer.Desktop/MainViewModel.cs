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
using OracleTracer.Paths;
using OracleTracer.Reading;
using OracleTracer.Sessions;

namespace OracleTracer;

public sealed class MainViewModel : ObservableObject, IDisposable
{
    private readonly ConnectionCoordinator _connectionCoordinator;
    private readonly SynchronizationContext? _uiContext;
    private readonly object _stateGate = new();

    private TraceOptions _traceOptions = new TraceOptions();
    private Task<SessionQueryResult> _lastRefreshTask = Task.FromResult(SessionQueryResult.NotConnected());
    private long _sessionRequestVersion;
    private bool _isRefreshingSessions;
    private bool _disposed;

    public event EventHandler<SessionQueryResult>? SessionRefreshCompleted;

    public MainViewModel(
        IOracleConnector? connector = null,
        ITraceFileProbe? traceFileProbe = null,
        ITraceFileSource? traceFileSource = null)
    {
        _uiContext = SynchronizationContext.Current;
        _connectionCoordinator = new ConnectionCoordinator(connector ?? new OracleConnector());
        _connectionCoordinator.RefreshStateChanged += OnCoordinatorRefreshStateChanged;

        Toolbar = new ToolbarViewModel();
        SessionsPanel = new SessionsViewModel(traceFileProbe);
        TraceEventsPanel = new TraceEventsViewModel(traceFileSource);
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
                TraceEventsPanel.SelectedTraceFileSizeBytes,
                TraceEventsPanel.TraceFileStatusText);
            OnPropertyChanged(nameof(SelectedTraceFileName));
            OnPropertyChanged(nameof(SelectedTraceFileTooltip));
            OnPropertyChanged(nameof(FooterSourceText));
            OnPropertyChanged(nameof(FooterMetricsText));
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
    public bool IsRefreshingSessions
    {
        get
        {
            lock (_stateGate)
            {
                return !_disposed && (_isRefreshingSessions || _connectionCoordinator.IsRefreshingSessions);
            }
        }
    }

    public bool CanRefreshSessions => Toolbar.CanRefresh;
    public bool CanConfigureTraceOptions => Toolbar.CanConfigureTraceOptions;
    public bool CanOpenTraceFile => Toolbar.CanOpenTraceFile;
    public bool CanFilterSessions => SessionsPanel.CanFilterSessions;
    public bool CanFilterEvents => TraceEventsPanel.CanFilterEvents;

    public string ConnectionStatusText => Toolbar.ConnectionStatusText;
    public string SelectedTraceFileName => TraceEventsPanel.SelectedTraceFileName;
    public string SelectedTraceFileTooltip => TraceEventsPanel.SelectedTraceFileTooltip;
    public int DetailsTabIndex => EventDetailsPanel.DetailsTabIndex;
    public TraceOptions TraceOptions => _traceOptions;
    public TracePathAccessPolicy TracePathPolicy => SessionsPanel.TracePathPanel.Policy;
    public Task<SessionQueryResult> LastRefreshTask => Volatile.Read(ref _lastRefreshTask);

    public string FooterSessionText => SessionsPanel.SelectedSession is not null
        ? "Selected SID " +
          SessionsPanel.SelectedSession.Sid.ToString(CultureInfo.InvariantCulture) +
          ", Serial# " +
          SessionsPanel.SelectedSession.SerialNumber.ToString(CultureInfo.InvariantCulture)
        : "No session selected";

    public string FooterSourceText => TraceEventsPanel.HasSelectedTraceFile
        ? TraceEventsPanel.SelectedTraceFileName + " · " + TraceEventsPanel.FooterStatusLabel
        : "No trace loaded";

    public string FooterMetricsText
    {
        get
        {
            int visibleCount = TraceEventsPanel.VisibleEventCount;
            int totalCount = TraceEvents.Count;
            string countText = visibleCount == totalCount
                ? totalCount.ToString(CultureInfo.InvariantCulture) + " events"
                : visibleCount.ToString(CultureInfo.InvariantCulture) + " / " +
                  totalCount.ToString(CultureInfo.InvariantCulture) + " events";

            long? sizeBytes = TraceEventsPanel.SelectedTraceFileSizeBytes
                ?? (EventDetailsPanel.RawTraceText.Length > 0 ? EventDetailsPanel.RawTraceText.Length : (long?)null);
            return sizeBytes.HasValue
                ? countText + " · " + ByteSizeFormatter.Format(sizeBytes.Value)
                : countText;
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

        if (result.IsSuccess && _connectionCoordinator.IsConnected && !IsDisposed)
        {
            _ = RefreshSessionsAsync(timeout);
        }

        return result;
    }

    public Task<SessionQueryResult> RefreshSessionsAsync() =>
        RefreshSessionsAsync(TimeSpan.FromSeconds(OracleConnectionSettings.DefaultConnectionTimeoutSeconds));

    public Task<SessionQueryResult> RefreshSessionsAsync(
        TimeSpan timeout,
        CancellationToken cancellationToken = default)
    {
        long requestVersion;
        long generation;
        lock (_stateGate)
        {
            if (_disposed)
            {
                return Task.FromResult(SessionQueryResult.Stale(0));
            }

            if (!_connectionCoordinator.IsConnected || _connectionCoordinator.IsDisconnecting)
            {
                return Task.FromResult(SessionQueryResult.NotConnected());
            }

            if (_isRefreshingSessions || _connectionCoordinator.IsRefreshingSessions)
            {
                return Task.FromResult(SessionQueryResult.Busy(_connectionCoordinator.ConnectionGeneration));
            }

            _isRefreshingSessions = true;
            requestVersion = ++_sessionRequestVersion;
            generation = _connectionCoordinator.ConnectionGeneration;
        }

        Task<SessionQueryResult> task = ExecuteRefreshSessionsAsync(
            requestVersion,
            generation,
            timeout,
            cancellationToken);
        Volatile.Write(ref _lastRefreshTask, task);
        return task;
    }

    public void CancelSessionRefresh()
    {
        _connectionCoordinator.CancelSessionRefresh();
    }

    public void CancelConnect()
    {
        _connectionCoordinator.Cancel();
        NotifyConnectionState();
    }

    public async Task DisconnectAsync()
    {
        lock (_stateGate)
        {
            _sessionRequestVersion++;
            _isRefreshingSessions = false;
        }

        Task disconnectTask = _connectionCoordinator.DisconnectAsync();
        NotifyConnectionState();
        await disconnectTask;
        NotifyConnectionState();
    }

    public void Dispose()
    {
        lock (_stateGate)
        {
            if (_disposed)
            {
                return;
            }

            _disposed = true;
            _sessionRequestVersion++;
            _isRefreshingSessions = false;
        }

        _connectionCoordinator.RefreshStateChanged -= OnCoordinatorRefreshStateChanged;
        TraceEventsPanel.Dispose();
        SessionsPanel.TracePathPanel.Dispose();
        _connectionCoordinator.Dispose();
    }

    public string GetSelectedOriginalTracePath() =>
        SessionsPanel.TracePathPanel.OriginalPath;

    public void CancelTracePathResolution() =>
        SessionsPanel.TracePathPanel.CancelActive();

    public Task<TracePathResolutionResult> RetrySessionTracePathAsync(
        CancellationToken cancellationToken = default) =>
        SessionsPanel.TracePathPanel.RetryAsync(cancellationToken);

    public Task<TracePathResolutionResult> ApplyTracePathPolicyAsync(
        TracePathAccessPolicy policy,
        CancellationToken cancellationToken = default) =>
        SessionsPanel.TracePathPanel.ApplyPolicyAsync(policy, cancellationToken);

    public void SetSelectedTraceFile(string filePath)
    {
        if (string.IsNullOrWhiteSpace(filePath))
        {
            return;
        }

        _ = OpenTraceFileAsync(filePath);
    }

    public Task<OfflineTraceLoadResult> OpenTraceFileAsync(
        string filePath,
        CancellationToken cancellationToken = default)
    {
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

        Task<OfflineTraceLoadResult> loadTask = TraceEventsPanel.OpenTraceFileAsync(filePath, cancellationToken);
        EventDetailsPanel.ResetForTraceFileSelection(
            TraceEventsPanel.SelectedTraceFileName,
            TraceEventsPanel.SelectedTraceFileSizeBytes);
        EventDetailsPanel.UpdateTraceFileState(
            TraceEventsPanel.SelectedTraceFileName,
            TraceEventsPanel.SelectedTraceFileSizeBytes,
            TraceEventsPanel.TraceFileStatusText);
        return loadTask;
    }

    public bool CancelTraceFileLoad() => TraceEventsPanel.CancelLoad();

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

    private bool IsDisposed
    {
        get
        {
            lock (_stateGate)
            {
                return _disposed;
            }
        }
    }

    private async Task<SessionQueryResult> ExecuteRefreshSessionsAsync(
        long requestVersion,
        long generation,
        TimeSpan timeout,
        CancellationToken cancellationToken)
    {
        UpdateRefreshState(true);

        SessionQueryResult result;
        try
        {
            result = await _connectionCoordinator.RefreshSessionsAsync(timeout, cancellationToken);
        }
        catch (Exception exception)
        {
            result = SessionQueryResult.Failed(
                OracleConnectionErrorMapper.ToSafeSessionQueryMessage(exception),
                generation);
        }

        bool applyResult;
        bool isCurrentConnection;
        lock (_stateGate)
        {
            isCurrentConnection =
                !_disposed &&
                requestVersion == _sessionRequestVersion &&
                _connectionCoordinator.IsConnected &&
                !_connectionCoordinator.IsDisconnecting &&
                _connectionCoordinator.ConnectionGeneration == generation;

            if (requestVersion == _sessionRequestVersion)
            {
                _isRefreshingSessions = false;
            }

            applyResult = isCurrentConnection && result.ConnectionGeneration == generation;
        }

        if (result.Status == SessionQueryStatus.Busy || result.Status == SessionQueryStatus.NotConnected)
        {
            if (!IsDisposed)
            {
                if (!_connectionCoordinator.IsConnected)
                {
                    NotifyConnectionState();
                }
                else
                {
                    UpdateRefreshState(IsRefreshingSessions);
                }
            }

            return result;
        }

        if (!applyResult)
        {
            if (!IsDisposed)
            {
                if (!_connectionCoordinator.IsConnected)
                {
                    NotifyConnectionState();
                }
                else
                {
                    UpdateRefreshState(IsRefreshingSessions);
                }
            }

            return result.Status == SessionQueryStatus.Canceled && isCurrentConnection
                ? result
                : SessionQueryResult.Stale(generation);
        }

        UpdateRefreshState(_connectionCoordinator.IsRefreshingSessions);

        switch (result.Status)
        {
            case SessionQueryStatus.Success:
                DatabaseIdentity identity =
                    result.Identity ?? _connectionCoordinator.Identity ?? new DatabaseIdentity(null, null);
                SessionsPanel.ApplySessions(identity, result.Sessions);
                OnPropertyChanged(nameof(CanFilterSessions));
                OnPropertyChanged(nameof(FooterSessionText));
                break;
            case SessionQueryStatus.Failed:
            case SessionQueryStatus.TimedOut:
                SessionsPanel.SetError(result.Message);
                break;
            case SessionQueryStatus.Canceled:
                break;
            case SessionQueryStatus.Stale:
                return result;
        }

        SessionRefreshCompleted?.Invoke(this, result);
        return result;
    }

    private void OnCoordinatorRefreshStateChanged(object? sender, EventArgs e)
    {
        if (IsDisposed)
        {
            return;
        }

        if (_uiContext is not null)
        {
            _uiContext.Post(
                static state => ((MainViewModel)state!).SyncRefreshStateFromCoordinator(),
                this);
        }
        else
        {
            SyncRefreshStateFromCoordinator();
        }
    }

    private void SyncRefreshStateFromCoordinator()
    {
        if (IsDisposed)
        {
            return;
        }

        UpdateRefreshState(IsRefreshingSessions);
    }

    private void UpdateRefreshState(bool isRefreshing)
    {
        if (IsDisposed)
        {
            return;
        }

        bool effective = isRefreshing && _connectionCoordinator.IsConnected && !_connectionCoordinator.IsDisconnecting;
        Toolbar.UpdateRefreshState(effective);
        SessionsPanel.SetRefreshing(effective);
        OnPropertyChanged(nameof(IsRefreshingSessions));
        OnPropertyChanged(nameof(CanRefreshSessions));
        OnPropertyChanged(nameof(CanFilterSessions));
    }

    private void NotifyConnectionState()
    {
        if (IsDisposed)
        {
            return;
        }

        bool isConnected = _connectionCoordinator.IsConnected;
        bool isConnecting = _connectionCoordinator.IsConnecting;
        bool isDisconnecting = _connectionCoordinator.IsDisconnecting;
        bool isRefreshing = isConnected && !isDisconnecting && IsRefreshingSessions;
        DatabaseIdentity? identity = _connectionCoordinator.Identity;

        Toolbar.UpdateConnectionState(
            isConnected,
            isConnecting,
            isDisconnecting,
            identity);
        Toolbar.UpdateRefreshState(isRefreshing);
        SessionsPanel.UpdateConnectionState(isConnected, isConnecting, isDisconnecting, identity);
        SessionsPanel.SetRefreshing(isRefreshing);

        OnPropertyChanged(nameof(IsConnected));
        OnPropertyChanged(nameof(IsConnectionBusy));
        OnPropertyChanged(nameof(IsDisconnecting));
        OnPropertyChanged(nameof(IsRefreshingSessions));
        OnPropertyChanged(nameof(CanRefreshSessions));
        OnPropertyChanged(nameof(CanConfigureTraceOptions));
        OnPropertyChanged(nameof(CanOpenTraceFile));
        OnPropertyChanged(nameof(CanFilterSessions));
        OnPropertyChanged(nameof(ConnectionStatusText));
        OnPropertyChanged(nameof(FooterSessionText));
    }
}

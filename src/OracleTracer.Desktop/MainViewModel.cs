using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Globalization;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Threading;
using OracleTracer.Connection;
using OracleTracer.Export;
using OracleTracer.Features.Connection;
using OracleTracer.Features.EventDetails;
using OracleTracer.Features.Sessions;
using OracleTracer.Features.Shared;
using OracleTracer.Features.Toolbar;
using OracleTracer.Features.TraceControl;
using OracleTracer.Features.TraceEvents;
using OracleTracer.Features.TracePaths;
using OracleTracer.Paths;
using OracleTracer.Reading;
using OracleTracer.Sessions;
using OracleTracer.Tracing;

namespace OracleTracer;

public sealed class MainViewModel : ObservableObject, IDisposable
{
    private readonly ConnectionCoordinator _connectionCoordinator;
    private readonly LiveTraceController _traceController;
    private readonly TraceExporter _traceExporter;
    private readonly ILastConnectionProfileStore _lastConnectionProfileStore;
    private readonly IThemePreferenceStore _themePreferenceStore;
    private readonly SynchronizationContext? _uiContext;
    private readonly object _stateGate = new();

    private TraceOptions _traceOptions = new TraceOptions();
    private string _themeSaveWarning = string.Empty;
    private TracePathConnectionEndpoint? _activeEndpoint;
    private Task<SessionQueryResult> _lastRefreshTask = Task.FromResult(SessionQueryResult.NotConnected());
    private TraceControlOperationResult? _lastDisconnectTraceResult;
    private CancellationTokenSource? _activeExportCts;
    private DispatcherTimer? _liveElapsedTimer;
    private long _sessionRequestVersion;
    private long _lastAppliedSessionTraceSequence;
    private long _lastQueuedReconcileCaptureId;
    private LiveTraceFileAccessState _lastQueuedReconcileAccessState;
    private LiveCapturePathGuard? _activeLivePathGuard;
    private bool _isRefreshingSessions;
    private bool _disposed;

    public event EventHandler<SessionQueryResult>? SessionRefreshCompleted;

    public MainViewModel(
        IOracleConnector? connector = null,
        ITraceFileProbe? traceFileProbe = null,
        ITraceFileSource? traceFileSource = null,
        Func<TimeSpan, CancellationToken, Task>? traceDelayAsync = null,
        TimeSpan? traceOperationTimeout = null,
        TimeSpan? traceCloseCleanupTimeout = null,
        Func<TimeSpan, CancellationToken, Task>? livePollDelayAsync = null,
        ITracePathAccessStore? tracePathAccessStore = null,
        TimeSpan? livePollInterval = null,
        TimeSpan? finalDrainTimeout = null,
        Func<DateTimeOffset>? traceUtcNow = null,
        ITraceExportFileSystem? exportFileSystem = null,
        ILastConnectionProfileStore? lastConnectionProfileStore = null,
        IThemePreferenceStore? themePreferenceStore = null)
    {
        _uiContext = SynchronizationContext.Current;
        _connectionCoordinator = new ConnectionCoordinator(connector ?? new OracleConnector());
        _connectionCoordinator.RefreshStateChanged += OnCoordinatorRefreshStateChanged;
        _traceExporter = new TraceExporter(traceFileSource, exportFileSystem);
        _lastConnectionProfileStore = lastConnectionProfileStore ?? new InMemoryLastConnectionProfileStore();
        _themePreferenceStore = themePreferenceStore ?? new InMemoryThemePreferenceStore();

        TraceControlPanel = new TraceControlViewModel(_uiContext);
        Toolbar = new ToolbarViewModel();
        SessionsPanel = new SessionsViewModel(traceFileProbe, TraceControlPanel, tracePathAccessStore);
        TraceEventsPanel = new TraceEventsViewModel(traceFileSource, OfflineTraceFileLoader.DefaultReadBufferSize, traceUtcNow);
        EventDetailsPanel = new EventDetailsViewModel();

        _traceController = new LiveTraceController(
            _connectionCoordinator,
            () => SessionsPanel.TracePathPanel.Policy,
            traceFileProbe,
            traceFileSource,
            traceDelayAsync,
            traceOperationTimeout,
            traceCloseCleanupTimeout,
            livePollDelayAsync,
            livePollInterval,
            finalDrainTimeout,
            traceUtcNow);
        _traceController.StateChanged += OnTraceControlStateChanged;
        _traceController.LiveStreamStateChanged += OnLiveStreamStateChanged;
        _traceController.LiveEventsReceived += OnLiveEventsReceived;
        _traceController.SessionTraceStateObserved += OnSessionTraceStateObserved;
        SessionsPanel.TracePathPanel.PolicyChanged += OnTracePathChanged;
        SessionsPanel.TracePathPanel.ResolutionCompleted += OnTracePathChanged;

        SessionsPanel.SelectedSessionChanged += (_, _) =>
        {
            _traceController.ClearStalePathFailure();
            UpdateToolbarSelectedSessionEligibility();
            OnPropertyChanged(nameof(FooterSessionText));
            OnPropertyChanged(nameof(CanStartTrace));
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
            Toolbar.UpdateOfflineFileLoading(TraceEventsPanel.IsLoadingTraceFile);
            SyncExportSourceToToolbar();
            EventDetailsPanel.UpdateTraceFileState(
                TraceEventsPanel.SelectedTraceFileName,
                TraceEventsPanel.SelectedTraceFileSizeBytes,
                TraceEventsPanel.TraceFileStatusText);
            OnPropertyChanged(nameof(CanStartTrace));
            OnPropertyChanged(nameof(CanExport));
            OnPropertyChanged(nameof(CanExportTraceFile));
            OnPropertyChanged(nameof(SelectedTraceFileName));
            OnPropertyChanged(nameof(SelectedTraceFileTooltip));
            OnPropertyChanged(nameof(FooterSourceText));
            OnPropertyChanged(nameof(FooterMetricsText));
        };

        TraceEventsPanel.LiveCaptureStateChanged += (_, snapshot) =>
        {
            SyncExportSourceToToolbar();
            EventDetailsPanel.UpdateLiveCaptureState(snapshot);
            OnPropertyChanged(nameof(CanOpenTraceFile));
            OnPropertyChanged(nameof(CanStartTrace));
            OnPropertyChanged(nameof(CanExport));
            OnPropertyChanged(nameof(CanExportTraceFile));
            OnPropertyChanged(nameof(FooterSourceText));
            OnPropertyChanged(nameof(FooterMetricsText));
        };

        TraceEventsPanel.ExportStateChanged += (_, _) =>
        {
            Toolbar.UpdateExportingState(TraceEventsPanel.IsExporting);
            OnPropertyChanged(nameof(IsExporting));
            OnPropertyChanged(nameof(CanExport));
            OnPropertyChanged(nameof(CanExportTraceFile));
            OnPropertyChanged(nameof(CanExportCsv));
            OnPropertyChanged(nameof(CanExportSql));
            OnPropertyChanged(nameof(CanOpenTraceFile));
            OnPropertyChanged(nameof(CanStartTrace));
            OnPropertyChanged(nameof(CanConfigureTraceOptions));
        };

        TraceEventsPanel.LiveCaptureSwitched += (_, snapshot) =>
        {
            EventDetailsPanel.ResetForLiveCaptureSwitch(snapshot);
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
    public TraceControlViewModel TraceControlPanel { get; }
    public LiveTraceController TraceController => _traceController;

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
    public bool CanStartTrace => Toolbar.CanStartTrace;
    public bool CanStopTrace => Toolbar.CanStopTrace;
    public bool CanConfigureTraceOptions => Toolbar.CanConfigureTraceOptions;
    public bool CanOpenTraceFile => Toolbar.CanOpenTraceFile;
    public bool IsExporting => TraceEventsPanel.IsExporting;
    public bool CanExport => Toolbar.CanExport;
    public bool CanExportTraceFile => Toolbar.CanExportTraceFile;
    public bool CanExportCsv => Toolbar.CanExportCsv;
    public bool CanExportSql => Toolbar.CanExportSql;
    public bool CanFilterSessions => SessionsPanel.CanFilterSessions;
    public bool CanFilterEvents => TraceEventsPanel.CanFilterEvents;
    public bool NeedsCloseCleanup => _traceController.NeedsCloseCleanup;
    public LiveTraceBaseline? RetainedTraceBaseline => _traceController.RetainedBaseline;
    public LiveTraceStreamSnapshot? LiveStreamSnapshot => _traceController.LiveStreamSnapshot;
    public TraceControlOperationResult? LastDisconnectTraceResult => _lastDisconnectTraceResult;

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

    public string FooterSourceText => TraceEventsPanel.IsDisplayingLiveCapture
        ? TraceEventsPanel.LiveFooterSourceText
        : (TraceEventsPanel.HasSelectedTraceFile
            ? TraceEventsPanel.SelectedTraceFileName + " · " + TraceEventsPanel.FooterStatusLabel
            : "No trace loaded");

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

            long? sizeBytes = TraceEventsPanel.IsDisplayingLiveCapture
                ? TraceEventsPanel.LiveBytesRead
                : (TraceEventsPanel.SelectedTraceFileSizeBytes
                    ?? (EventDetailsPanel.RawTraceText.Length > 0 ? EventDetailsPanel.RawTraceText.Length : (long?)null));
            return sizeBytes.HasValue
                ? countText + " · " + ByteSizeFormatter.Format(sizeBytes.Value)
                : countText;
        }
    }

    public async Task<ConnectionAttemptResult> ConnectAsync(
        OracleConnectionSettings settings,
        TimeSpan timeout)
    {
        if (settings is null)
        {
            throw new ArgumentNullException(nameof(settings));
        }

        TracePathConnectionEndpoint endpoint = TracePathConnectionEndpoint.FromConnectionSettings(settings);
        lock (_stateGate)
        {
            _activeEndpoint = null;
        }

        Task<ConnectionAttemptResult> connectTask =
            _connectionCoordinator.ConnectAsync(settings, timeout, CancellationToken.None);
        NotifyConnectionState();

        ConnectionAttemptResult result = await connectTask;
        bool connected =
            result.IsSuccess &&
            _connectionCoordinator.IsConnected &&
            !_connectionCoordinator.IsDisconnecting &&
            !_disposed;
        lock (_stateGate)
        {
            _activeEndpoint = connected ? endpoint : null;
        }

        if (connected)
        {
            SaveLastConnectionProfile(settings);
        }

        NotifyConnectionState();

        if (result.IsSuccess && _connectionCoordinator.IsConnected && !IsDisposed)
        {
            _ = RefreshSessionsAsync(timeout);
        }

        return result;
    }

    public string ThemeSaveWarning
    {
        get => _themeSaveWarning;
        private set
        {
            if (SetProperty(ref _themeSaveWarning, value))
            {
                OnPropertyChanged(nameof(HasThemeSaveWarning));
            }
        }
    }

    public bool HasThemeSaveWarning => !string.IsNullOrEmpty(_themeSaveWarning);

    public AppTheme LoadThemePreference()
    {
        try
        {
            AppTheme loaded = _themePreferenceStore.Load();
            return InMemoryThemePreferenceStore.IsSupportedTheme(loaded) ? loaded : AppTheme.Light;
        }
        catch (Exception)
        {
            return AppTheme.Light;
        }
    }

    public AppTheme ToggleTheme()
    {
        AppTheme next = ThemeManager.CurrentTheme == AppTheme.Dark
            ? AppTheme.Light
            : AppTheme.Dark;
        return SetTheme(next);
    }

    public AppTheme SetTheme(AppTheme theme)
    {
        AppTheme effective = InMemoryThemePreferenceStore.IsSupportedTheme(theme) ? theme : AppTheme.Light;
        ThemeManager.Apply(effective);
        bool saved;
        try
        {
            saved = _themePreferenceStore.TrySave(effective);
        }
        catch (Exception)
        {
            saved = false;
        }

        ThemeSaveWarning = saved
            ? string.Empty
            : "Could not save theme preference. The theme change applies for this session only.";
        return effective;
    }

    public LastConnectionProfile? LoadLastConnectionProfile()
    {
        try
        {
            return _lastConnectionProfileStore.Load();
        }
        catch (Exception)
        {
            return null;
        }
    }

    private void SaveLastConnectionProfile(OracleConnectionSettings settings)
    {
        try
        {
            _lastConnectionProfileStore.TrySave(LastConnectionProfile.FromConnectionSettings(settings));
        }
        catch (Exception)
        {
        }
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

            if (_isRefreshingSessions || _connectionCoordinator.IsRefreshingSessions || _traceController.IsTransitioning)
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

    public Task<TraceControlOperationResult> StartTraceAsync(
        TraceStartOptions? optionsOverride = null,
        CancellationToken cancellationToken = default)
    {
        if (IsDisposed)
        {
            return Task.FromResult(new TraceControlOperationResult(
                TraceControlOperationStatus.Rejected,
                _traceController.Phase,
                "The application is closing."));
        }

        if (TraceEventsPanel.IsLoadingTraceFile)
        {
            return Task.FromResult(new TraceControlOperationResult(
                TraceControlOperationStatus.Rejected,
                _traceController.Phase,
                "Wait for the offline trace file load to finish or cancel it before starting a live trace."));
        }

        if (TraceEventsPanel.IsExporting)
        {
            return Task.FromResult(new TraceControlOperationResult(
                TraceControlOperationStatus.Rejected,
                _traceController.Phase,
                "Wait for the active export to finish or cancel it before starting a live trace."));
        }

        SessionRow? selected = SessionsPanel.SelectedSession;
        DatabaseIdentity? identity = _connectionCoordinator.Identity;
        long generation = _connectionCoordinator.ConnectionGeneration;

        if (!_connectionCoordinator.IsConnected || _connectionCoordinator.IsDisconnecting || identity is null)
        {
            return Task.FromResult(new TraceControlOperationResult(
                TraceControlOperationStatus.Rejected,
                _traceController.Phase,
                "Connect to an Oracle database before starting trace."));
        }

        if (selected is null)
        {
            return Task.FromResult(new TraceControlOperationResult(
                TraceControlOperationStatus.Rejected,
                _traceController.Phase,
                "Select a dedicated user session before starting trace."));
        }

        var target = new TraceTargetPin(
            generation,
            identity,
            selected.Sid,
            selected.SerialNumber,
            selected.TraceFile);
        var sessionSnapshot = new OracleSessionInfo(
            selected.Sid,
            selected.SerialNumber,
            selected.Username,
            selected.Machine,
            selected.Program,
            selected.Status,
            selected.SqlId,
            selected.RefreshedSqlTrace,
            selected.TraceFile,
            selected.Server,
            selected.Module);
        LiveCapturePathGuard? pathGuard = null;
        long policyVersion = SessionsPanel.TracePathPanel.PolicyVersion;
        lock (_stateGate)
        {
            if (_activeEndpoint is not null && _traceController.Phase == TraceControlPhase.Idle)
            {
                pathGuard = new LiveCapturePathGuard(
                    generation,
                    target.SelectionKey,
                    _activeEndpoint,
                    policyVersion);
            }
        }

        TraceStartOptions startOptions = optionsOverride ?? _traceOptions.ToTraceStartOptions();
        return StartTraceAndSyncAsync(target, sessionSnapshot, startOptions, pathGuard, cancellationToken);
    }

    private async Task<TraceControlOperationResult> StartTraceAndSyncAsync(
        TraceTargetPin target,
        OracleSessionInfo sessionSnapshot,
        TraceStartOptions startOptions,
        LiveCapturePathGuard? pathGuard,
        CancellationToken cancellationToken)
    {
        if (pathGuard is not null)
        {
            lock (_stateGate)
            {
                if (!_disposed && _traceController.Phase == TraceControlPhase.Idle)
                {
                    _activeLivePathGuard = pathGuard;
                    _lastQueuedReconcileCaptureId = 0;
                    _lastQueuedReconcileAccessState = LiveTraceFileAccessState.Unknown;
                }
                else
                {
                    pathGuard = null;
                }
            }
        }

        TraceControlOperationResult result = await _traceController.StartTraceAsync(
            target,
            sessionSnapshot,
            startOptions,
            cancellationToken);
        if (pathGuard is not null &&
            result.Status != TraceControlOperationStatus.Started &&
            _traceController.Phase != TraceControlPhase.Tracing &&
            _traceController.LiveStreamSnapshot is null)
        {
            lock (_stateGate)
            {
                if (ReferenceEquals(_activeLivePathGuard, pathGuard))
                {
                    _activeLivePathGuard = null;
                }
            }
        }

        SyncLiveStreamNowIfOnUi();
        return result;
    }

    public async Task<TraceControlOperationResult> StopTraceAsync(
        TraceStopReason reason = TraceStopReason.Manual,
        TimeSpan? timeoutOverride = null)
    {
        TraceControlOperationResult result = await _traceController.StopTraceAsync(reason, timeoutOverride);
        SyncLiveStreamNowIfOnUi();
        return result;
    }

    public async Task<TraceControlOperationResult> StopTraceForCloseAsync(TimeSpan? timeoutOverride = null)
    {
        TraceControlOperationResult result = await _traceController.StopForConnectionReleaseAsync(
            TraceStopReason.ApplicationClose,
            timeoutOverride ?? _traceController.CloseCleanupTimeout);
        SyncLiveStreamNowIfOnUi();
        return result;
    }

    public async Task<TraceControlOperationResult> CheckTraceStatusAsync(CancellationToken cancellationToken = default)
    {
        TraceControlOperationResult result = await _traceController.CheckStatusAsync(cancellationToken);
        SyncLiveStreamNowIfOnUi();
        return result;
    }

    public TraceControlOperationResult ClearTraceWarning()
    {
        TraceControlOperationResult result = _traceController.ClearWarning();
        if (result.Status == TraceControlOperationStatus.Cleared)
        {
            lock (_stateGate)
            {
                _activeLivePathGuard = null;
                _lastQueuedReconcileCaptureId = 0;
                _lastQueuedReconcileAccessState = LiveTraceFileAccessState.Unknown;
            }
        }

        SyncLiveStreamNowIfOnUi();
        return result;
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
        long previousGeneration = _connectionCoordinator.ConnectionGeneration;
        _lastDisconnectTraceResult = null;

        if (_traceController.NeedsCloseCleanup || _traceController.Phase == TraceControlPhase.Unconfirmed)
        {
            _lastDisconnectTraceResult = await _traceController.StopForConnectionReleaseAsync(
                TraceStopReason.Disconnect,
                _traceController.CloseCleanupTimeout);
        }

        long controllerSeq = _traceController.SessionTraceStateSequence;
        lock (_stateGate)
        {
            _activeEndpoint = null;
            _activeLivePathGuard = null;
            _lastQueuedReconcileCaptureId = 0;
            _lastQueuedReconcileAccessState = LiveTraceFileAccessState.Unknown;
            if (controllerSeq > _lastAppliedSessionTraceSequence)
            {
                _lastAppliedSessionTraceSequence = controllerSeq;
            }

            _sessionRequestVersion++;
            _isRefreshingSessions = false;
        }

        Task disconnectTask = _connectionCoordinator.DisconnectAsync();
        NotifyConnectionState();
        await disconnectTask;
        _traceController.NotifyDisconnected(previousGeneration);
        SyncLiveStreamNowIfOnUi();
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
            _activeEndpoint = null;
            _activeLivePathGuard = null;
            _lastQueuedReconcileCaptureId = 0;
            _lastQueuedReconcileAccessState = LiveTraceFileAccessState.Unknown;
            _sessionRequestVersion++;
            _isRefreshingSessions = false;
        }

        StopLiveElapsedTimer();
        CancelExport();
        _connectionCoordinator.RefreshStateChanged -= OnCoordinatorRefreshStateChanged;
        _traceController.StateChanged -= OnTraceControlStateChanged;
        _traceController.LiveStreamStateChanged -= OnLiveStreamStateChanged;
        _traceController.LiveEventsReceived -= OnLiveEventsReceived;
        _traceController.SessionTraceStateObserved -= OnSessionTraceStateObserved;
        SessionsPanel.TracePathPanel.PolicyChanged -= OnTracePathChanged;
        SessionsPanel.TracePathPanel.ResolutionCompleted -= OnTracePathChanged;
        _traceController.Dispose();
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

    public Task<TracePathResolutionResult> SelectTraceAccessModeAsync(
        TracePathAccessMode mode,
        CancellationToken cancellationToken = default) =>
        SessionsPanel.TracePathPanel.SelectAccessModeAsync(mode, cancellationToken);

    public Task<TracePathResolutionResult> ApplyTracePathMappingsAsync(
        IEnumerable<TracePathMapping>? mappings,
        CancellationToken cancellationToken = default) =>
        SessionsPanel.TracePathPanel.ApplyMappingsAsync(mappings, cancellationToken);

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

        if (_traceController.IsLiveStreamActiveOrDraining || TraceEventsPanel.IsLiveCaptureActiveOrDraining)
        {
            return Task.FromResult(OfflineTraceLoadResult.Create(
                OfflineTraceLoadStatus.Unavailable,
                "Cannot open an offline trace file while a live trace capture is active or draining.",
                0,
                null,
                0,
                0));
        }

        if (TraceEventsPanel.IsExporting)
        {
            return Task.FromResult(OfflineTraceLoadResult.Create(
                OfflineTraceLoadStatus.Unavailable,
                "Wait for the active export to finish or cancel it before opening another trace file.",
                0,
                null,
                0,
                0));
        }

        _traceController.ClearRetainedBaseline();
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

        _traceController.ClearRetainedBaseline();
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

    public TraceExportRequest BuildExportRequest(
        TraceExportKind kind,
        string destinationPath,
        bool allowOverwrite = false)
    {
        TraceExportSourceMetadata? metadata = TraceEventsPanel.ActiveExportSourceMetadata;
        IReadOnlyList<TraceExportEventRecord> events = kind == TraceExportKind.RawTrace
            ? Array.Empty<TraceExportEventRecord>()
            : TraceEventsPanel.BuildExportEventSnapshot();
        return new TraceExportRequest(
            kind,
            destinationPath,
            metadata,
            events,
            allowOverwrite,
            TraceEventsPanel.IsExportSourceIncomplete);
    }

    public async Task<TraceExportResult> ExportAsync(
        TraceExportKind kind,
        string destinationPath,
        bool allowOverwrite = false,
        CancellationToken externalCancellation = default)
    {
        if (IsDisposed)
        {
            return TraceExportResult.Create(
                TraceExportStatus.Canceled,
                "The application is closing.",
                destinationPath);
        }

        if (_traceController.IsLiveStreamActiveOrDraining || TraceEventsPanel.IsLiveCaptureActiveOrDraining)
        {
            return TraceExportResult.Create(
                TraceExportStatus.Unavailable,
                "Stop the active live trace before exporting.",
                destinationPath);
        }

        if (TraceEventsPanel.IsLoadingTraceFile)
        {
            return TraceExportResult.Create(
                TraceExportStatus.Unavailable,
                "Wait for the offline trace file load to finish or cancel it before exporting.",
                destinationPath);
        }

        if (!TraceEventsPanel.HasExportSource)
        {
            return TraceExportResult.Create(
                TraceExportStatus.SourceUnsafe,
                "Open an offline .trc file or stop a live trace capture before exporting.",
                destinationPath);
        }

        string initialLabel = kind switch
        {
            TraceExportKind.RawTrace => "Exporting trace file (.trc)…",
            TraceExportKind.CsvEvents => "Exporting filtered events (.csv)…",
            TraceExportKind.SqlStatements => "Exporting original SQL statements (.sql)…",
            _ => "Exporting…"
        };

        if (!TraceEventsPanel.TryBeginExport(initialLabel))
        {
            return TraceExportResult.Create(
                TraceExportStatus.Unavailable,
                "Another export or trace operation is already in progress.",
                destinationPath);
        }

        CancellationTokenSource cts = externalCancellation.CanBeCanceled
            ? CancellationTokenSource.CreateLinkedTokenSource(externalCancellation)
            : new CancellationTokenSource();
        lock (_stateGate)
        {
            _activeExportCts = cts;
        }

        TraceExportRequest request = BuildExportRequest(kind, destinationPath, allowOverwrite);
        SynchronizationContext? uiContext = SynchronizationContext.Current ?? _uiContext;

        try
        {
            return await _traceExporter.ExportAsync(
                request,
                progress => PostExportProgress(kind, progress, uiContext),
                cts.Token);
        }
        catch (Exception)
        {
            return TraceExportResult.Create(
                TraceExportStatus.WriteFailed,
                "Export failed due to an unexpected error. Any existing destination file was left unchanged.",
                destinationPath);
        }
        finally
        {
            lock (_stateGate)
            {
                if (ReferenceEquals(_activeExportCts, cts))
                {
                    _activeExportCts = null;
                }
            }

            cts.Dispose();
            TraceEventsPanel.EndExport();
        }
    }

    public bool CancelExport()
    {
        CancellationTokenSource? cts;
        lock (_stateGate)
        {
            cts = _activeExportCts;
        }

        if (cts is null)
        {
            return false;
        }

        try
        {
            cts.Cancel();
            return true;
        }
        catch (ObjectDisposedException)
        {
            return false;
        }
    }

    private void PostExportProgress(
        TraceExportKind kind,
        TraceExportProgress progress,
        SynchronizationContext? uiContext)
    {
        if (IsDisposed)
        {
            return;
        }

        string status = kind == TraceExportKind.RawTrace
            ? (progress.TotalBytes.HasValue && progress.TotalBytes.Value > 0
                ? "Exporting trace file… " + ByteSizeFormatter.Format(progress.BytesWritten) +
                  " / " + ByteSizeFormatter.Format(progress.TotalBytes.Value)
                : "Exporting trace file… " + ByteSizeFormatter.Format(progress.BytesWritten))
            : (kind == TraceExportKind.CsvEvents
                ? "Exporting CSV… " + progress.ItemsWritten.ToString(CultureInfo.InvariantCulture) + " events"
                : "Exporting SQL… " + progress.ItemsWritten.ToString(CultureInfo.InvariantCulture) + " statements");

        if (uiContext is not null && SynchronizationContext.Current != uiContext)
        {
            uiContext.Post(
                static state =>
                {
                    var tuple = (Tuple<MainViewModel, string>)state!;
                    if (!tuple.Item1.IsDisposed)
                    {
                        tuple.Item1.TraceEventsPanel.UpdateExportStatus(tuple.Item2);
                    }
                },
                Tuple.Create(this, status));
        }
        else
        {
            TraceEventsPanel.UpdateExportStatus(status);
        }
    }

    private void SyncExportSourceToToolbar()
    {
        Toolbar.UpdateExportSourceState(
            TraceEventsPanel.HasExportSource,
            TraceEventsPanel.CanExportRawTrace || (TraceEventsPanel.HasExportSource && TraceEventsPanel.ActiveExportSourceMetadata is { CanExportRawTrace: true }),
            TraceEventsPanel.IsExportSourceIncomplete,
            TraceEventsPanel.ExportRawUnavailableReason);
    }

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
        long sequenceBeforeRefresh = _traceController.SessionTraceStateSequence;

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
                ReapplyNewerObservedTraceStateAfterRefresh(sequenceBeforeRefresh);
                UpdateToolbarSelectedSessionEligibility();
                OnPropertyChanged(nameof(CanFilterSessions));
                OnPropertyChanged(nameof(CanStartTrace));
                OnPropertyChanged(nameof(FooterSessionText));
                if (_traceController.Phase == TraceControlPhase.Tracing)
                {
                    _ = _traceController.NotifySessionsRefreshedAsync(generation, identity, result.Sessions);
                }

                break;
            case SessionQueryStatus.Failed:
            case SessionQueryStatus.TimedOut:
                SessionsPanel.SetError(result.Message);
                if (OracleConnectionErrorMapper.IsConnectionLossSafeMessage(result.Message) &&
                    _traceController.NeedsCloseCleanup)
                {
                    _traceController.NotifyConnectionLost(generation, result.Message);
                }

                break;
            case SessionQueryStatus.Canceled:
                break;
            case SessionQueryStatus.Stale:
                return result;
        }

        SessionRefreshCompleted?.Invoke(this, result);
        return result;
    }

    private void OnTracePathChanged(object? sender, EventArgs e)
    {
        if (IsDisposed)
        {
            return;
        }

        _traceController.ClearStalePathFailure();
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

    private void OnTraceControlStateChanged(object? sender, TraceControlStateSnapshot snapshot)
    {
        if (IsDisposed)
        {
            return;
        }

        if (_uiContext is not null && SynchronizationContext.Current != _uiContext)
        {
            _uiContext.Post(
                static state =>
                {
                    var tuple = (Tuple<MainViewModel, TraceControlStateSnapshot>)state!;
                    tuple.Item1.ApplyTraceControlSnapshot(tuple.Item2);
                },
                Tuple.Create(this, snapshot));
            return;
        }

        ApplyTraceControlSnapshot(snapshot);
    }

    private void ApplyTraceControlSnapshot(TraceControlStateSnapshot snapshot)
    {
        if (IsDisposed)
        {
            return;
        }

        TraceControlPanel.ApplySnapshot(snapshot, marshalToUi: false);
        Toolbar.UpdateTraceControlState(snapshot);
        Toolbar.UpdateLiveStreamActive(_traceController.IsLiveStreamActiveOrDraining);
        OnPropertyChanged(nameof(CanRefreshSessions));
        OnPropertyChanged(nameof(CanStartTrace));
        OnPropertyChanged(nameof(CanStopTrace));
        OnPropertyChanged(nameof(CanConfigureTraceOptions));
        OnPropertyChanged(nameof(CanOpenTraceFile));
        OnPropertyChanged(nameof(NeedsCloseCleanup));
    }

    private void OnLiveStreamStateChanged(object? sender, LiveTraceStreamSnapshot snapshot)
    {
        if (IsDisposed)
        {
            return;
        }

        MaybePostTracePathReconciliation(snapshot);
        TraceEventsPanel.ApplyLiveStreamState(snapshot);

        if (_uiContext is not null && SynchronizationContext.Current != _uiContext)
        {
            _uiContext.Post(
                static state =>
                {
                    var tuple = (Tuple<MainViewModel, LiveTraceStreamSnapshot>)state!;
                    tuple.Item1.ApplyLiveStreamUiState(tuple.Item2);
                },
                Tuple.Create(this, snapshot));
            return;
        }

        ApplyLiveStreamUiState(snapshot);
    }

    private void OnLiveEventsReceived(object? sender, LiveTraceBatch batch)
    {
        if (IsDisposed)
        {
            return;
        }

        MaybePostTracePathReconciliation(batch.Snapshot);
        TraceEventsPanel.EnqueueLiveBatch(batch);
    }

    private void OnSessionTraceStateObserved(object? sender, SessionTraceStateObservation observation)
    {
        if (IsDisposed || observation is null)
        {
            return;
        }

        if (_uiContext is not null && SynchronizationContext.Current != _uiContext)
        {
            _uiContext.Post(
                static state =>
                {
                    var tuple = (Tuple<MainViewModel, SessionTraceStateObservation>)state!;
                    tuple.Item1.ApplyObservedSessionTraceState(tuple.Item2);
                },
                Tuple.Create(this, observation));
            return;
        }

        ApplyObservedSessionTraceState(observation);
    }

    private void ApplyObservedSessionTraceState(SessionTraceStateObservation observation)
    {
        if (observation is null)
        {
            return;
        }

        lock (_stateGate)
        {
            if (_disposed ||
                !_connectionCoordinator.IsConnected ||
                _connectionCoordinator.IsDisconnecting ||
                _connectionCoordinator.ConnectionGeneration != observation.Target.ConnectionGeneration ||
                observation.Sequence <= _lastAppliedSessionTraceSequence)
            {
                return;
            }

            _lastAppliedSessionTraceSequence = observation.Sequence;
        }

        if (SessionsPanel.ApplyAuthoritativeSqlTrace(observation.Target.SelectionKey, observation.SqlTraceDisplay) &&
            SessionsPanel.SelectedSession is not null &&
            SessionsPanel.SelectedSession.SelectionKey.Equals(observation.Target.SelectionKey))
        {
            UpdateToolbarSelectedSessionEligibility();
            OnPropertyChanged(nameof(CanStartTrace));
        }
    }

    private void ReapplyNewerObservedTraceStateAfterRefresh(long sequenceBeforeRefresh)
    {
        SessionTraceStateObservation? newerObservation = null;
        SessionTraceStateObservation? latest = _traceController.LatestSessionTraceState;
        lock (_stateGate)
        {
            if (sequenceBeforeRefresh > _lastAppliedSessionTraceSequence)
            {
                _lastAppliedSessionTraceSequence = sequenceBeforeRefresh;
            }

            if (!_disposed &&
                latest is not null &&
                latest.Sequence > sequenceBeforeRefresh &&
                _connectionCoordinator.IsConnected &&
                !_connectionCoordinator.IsDisconnecting &&
                _connectionCoordinator.ConnectionGeneration == latest.Target.ConnectionGeneration)
            {
                newerObservation = latest;
                if (latest.Sequence > _lastAppliedSessionTraceSequence)
                {
                    _lastAppliedSessionTraceSequence = latest.Sequence;
                }
            }
        }

        if (newerObservation is not null)
        {
            SessionsPanel.ApplyAuthoritativeSqlTrace(
                newerObservation.Target.SelectionKey,
                newerObservation.SqlTraceDisplay);
        }
    }

    private void MaybePostTracePathReconciliation(LiveTraceStreamSnapshot snapshot)
    {
        if (snapshot is null || IsDisposed)
        {
            return;
        }

        LiveTraceFileAccessState accessState = snapshot.FileAccessState;
        if (accessState != LiveTraceFileAccessState.Accessible &&
            accessState != LiveTraceFileAccessState.AccessDenied &&
            accessState != LiveTraceFileAccessState.Missing)
        {
            return;
        }

        lock (_stateGate)
        {
            if (_disposed ||
                (snapshot.CaptureId == _lastQueuedReconcileCaptureId &&
                 accessState == _lastQueuedReconcileAccessState))
            {
                return;
            }

            _lastQueuedReconcileCaptureId = snapshot.CaptureId;
            _lastQueuedReconcileAccessState = accessState;
        }

        if (_uiContext is not null && SynchronizationContext.Current != _uiContext)
        {
            _uiContext.Post(
                static state =>
                {
                    var tuple = (Tuple<MainViewModel, LiveTraceStreamSnapshot>)state!;
                    tuple.Item1.ReconcileTracePathFromLiveStream(tuple.Item2);
                },
                Tuple.Create(this, snapshot));
            return;
        }

        ReconcileTracePathFromLiveStream(snapshot);
    }

    private void ReconcileTracePathFromLiveStream(LiveTraceStreamSnapshot snapshot)
    {
        if (snapshot is null)
        {
            return;
        }

        LiveCapturePathGuard? guard;
        long activeTraceInstanceId = _traceController.TraceInstanceId;
        lock (_stateGate)
        {
            if (_disposed ||
                !_connectionCoordinator.IsConnected ||
                _connectionCoordinator.IsDisconnecting ||
                _connectionCoordinator.ConnectionGeneration != snapshot.Target.ConnectionGeneration ||
                snapshot.CaptureId != activeTraceInstanceId)
            {
                return;
            }

            guard = _activeLivePathGuard;
        }

        if (guard is null || !guard.Matches(snapshot))
        {
            return;
        }

        long? fileSizeBytes = snapshot.CurrentOffset >= 0 ? snapshot.CurrentOffset : (long?)null;
        SessionsPanel.TracePathPanel.TryReconcileLiveFileAccess(
            guard.Endpoint,
            guard.PolicyVersion,
            snapshot.Target.SelectionKey,
            snapshot.Baseline.OriginalTracePath,
            snapshot.Baseline.ResolvedTracePath,
            snapshot.Baseline.UsedDirectAccess,
            snapshot.FileAccessState,
            fileSizeBytes);
    }

    private void ApplyLiveStreamUiState(LiveTraceStreamSnapshot snapshot)
    {
        if (IsDisposed)
        {
            return;
        }

        bool isActive = _traceController.IsLiveStreamActiveOrDraining;
        Toolbar.UpdateLiveStreamActive(isActive);
        if (snapshot.IsActive)
        {
            EnsureLiveElapsedTimerStarted();
        }
        else
        {
            StopLiveElapsedTimer();
        }

        OnPropertyChanged(nameof(CanStartTrace));
        OnPropertyChanged(nameof(CanConfigureTraceOptions));
        OnPropertyChanged(nameof(CanOpenTraceFile));
        OnPropertyChanged(nameof(LiveStreamSnapshot));
        OnPropertyChanged(nameof(FooterSourceText));
        OnPropertyChanged(nameof(FooterMetricsText));
    }

    private void SyncLiveStreamNowIfOnUi()
    {
        if (IsDisposed || (_uiContext is not null && SynchronizationContext.Current != _uiContext))
        {
            return;
        }

        SessionTraceStateObservation? latestTraceState = _traceController.LatestSessionTraceState;
        if (latestTraceState is not null)
        {
            ApplyObservedSessionTraceState(latestTraceState);
        }

        TraceEventsPanel.FlushPendingLiveNowIfOnUi();
        LiveTraceStreamSnapshot? latest = _traceController.LiveStreamSnapshot;
        if (latest is not null)
        {
            ReconcileTracePathFromLiveStream(latest);
            TraceEventsPanel.ApplyLiveStreamState(latest);
            ApplyLiveStreamUiState(latest);
        }
    }

    private sealed class LiveCapturePathGuard
    {
        public LiveCapturePathGuard(
            long connectionGeneration,
            SessionSelectionKey targetKey,
            TracePathConnectionEndpoint endpoint,
            long policyVersion)
        {
            ConnectionGeneration = connectionGeneration;
            TargetKey = targetKey;
            Endpoint = endpoint;
            PolicyVersion = policyVersion;
        }

        public long ConnectionGeneration { get; }
        public SessionSelectionKey TargetKey { get; }
        public TracePathConnectionEndpoint Endpoint { get; }
        public long PolicyVersion { get; }

        public bool Matches(LiveTraceStreamSnapshot snapshot) =>
            snapshot.Target.ConnectionGeneration == ConnectionGeneration &&
            TargetKey.Equals(snapshot.Target.SelectionKey);
    }

    private void EnsureLiveElapsedTimerStarted()
    {
        Dispatcher? dispatcher = Application.Current?.Dispatcher;
        if (dispatcher is null || !dispatcher.CheckAccess() ||
            dispatcher.HasShutdownStarted || dispatcher.HasShutdownFinished)
        {
            return;
        }

        if (_liveElapsedTimer is null)
        {
            _liveElapsedTimer = new DispatcherTimer(DispatcherPriority.Background, dispatcher)
            {
                Interval = TimeSpan.FromSeconds(1)
            };
            _liveElapsedTimer.Tick += (_, _) =>
            {
                if (IsDisposed || !TraceEventsPanel.IsLiveCaptureActiveOrDraining)
                {
                    StopLiveElapsedTimer();
                    return;
                }

                TraceEventsPanel.RefreshLiveElapsed();
            };
        }

        if (!_liveElapsedTimer.IsEnabled)
        {
            _liveElapsedTimer.Start();
        }
    }

    private void StopLiveElapsedTimer()
    {
        DispatcherTimer? timer = _liveElapsedTimer;
        _liveElapsedTimer = null;
        if (timer is null)
        {
            return;
        }

        try
        {
            timer.Stop();
        }
        catch (InvalidOperationException)
        {
        }
    }

    private void UpdateToolbarSelectedSessionEligibility()
    {
        SessionRow? selected = SessionsPanel.SelectedSession;
        if (selected is null)
        {
            Toolbar.UpdateSelectedSessionEligibility(false, "Select a dedicated user session to start tracing.");
            return;
        }

        if (selected.Sid <= 0 || selected.SerialNumber <= 0)
        {
            Toolbar.UpdateSelectedSessionEligibility(false, "Selected session does not have valid SID and SERIAL# values.");
            return;
        }

        if (!string.Equals(selected.Server, OracleSessionStateRow.DedicatedServerMode, StringComparison.OrdinalIgnoreCase))
        {
            Toolbar.UpdateSelectedSessionEligibility(
                false,
                "Trace control supports Dedicated Oracle sessions only (selected mode: " + selected.Server + ").");
            return;
        }

        if (string.Equals(selected.Status, "Killed", StringComparison.OrdinalIgnoreCase) ||
            string.Equals(selected.Status, "Sniped", StringComparison.OrdinalIgnoreCase))
        {
            Toolbar.UpdateSelectedSessionEligibility(
                false,
                "The selected session is " + selected.Status + " and cannot be traced.");
            return;
        }

        if (string.Equals(selected.SqlTrace, "Enabled", StringComparison.OrdinalIgnoreCase))
        {
            Toolbar.UpdateSelectedSessionEligibility(
                false,
                "SQL trace is already enabled for this session. Existing traces are protected.");
            return;
        }

        if (!string.Equals(selected.SqlTrace, "Disabled", StringComparison.OrdinalIgnoreCase))
        {
            Toolbar.UpdateSelectedSessionEligibility(
                false,
                "SQL trace state is unknown. Refresh sessions to confirm tracing is disabled.");
            return;
        }

        Toolbar.UpdateSelectedSessionEligibility(true);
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
        OnPropertyChanged(nameof(CanStartTrace));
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
        TracePathConnectionEndpoint? activeEndpoint;
        lock (_stateGate)
        {
            activeEndpoint = isConnected && !isConnecting && !isDisconnecting ? _activeEndpoint : null;
        }

        Toolbar.UpdateConnectionState(
            isConnected,
            isConnecting,
            isDisconnecting,
            identity);
        Toolbar.UpdateRefreshState(isRefreshing);
        Toolbar.UpdateTraceControlState(_traceController.Snapshot);
        Toolbar.UpdateLiveStreamActive(_traceController.IsLiveStreamActiveOrDraining);
        Toolbar.UpdateOfflineFileLoading(TraceEventsPanel.IsLoadingTraceFile);
        Toolbar.UpdateExportingState(TraceEventsPanel.IsExporting);
        SyncExportSourceToToolbar();
        SessionsPanel.UpdateConnectionState(isConnected, isConnecting, isDisconnecting, identity, activeEndpoint);
        SessionsPanel.SetRefreshing(isRefreshing);
        UpdateToolbarSelectedSessionEligibility();

        OnPropertyChanged(nameof(IsConnected));
        OnPropertyChanged(nameof(IsConnectionBusy));
        OnPropertyChanged(nameof(IsDisconnecting));
        OnPropertyChanged(nameof(IsRefreshingSessions));
        OnPropertyChanged(nameof(CanRefreshSessions));
        OnPropertyChanged(nameof(CanStartTrace));
        OnPropertyChanged(nameof(CanStopTrace));
        OnPropertyChanged(nameof(CanConfigureTraceOptions));
        OnPropertyChanged(nameof(CanOpenTraceFile));
        OnPropertyChanged(nameof(CanExport));
        OnPropertyChanged(nameof(CanExportTraceFile));
        OnPropertyChanged(nameof(CanExportCsv));
        OnPropertyChanged(nameof(CanExportSql));
        OnPropertyChanged(nameof(CanFilterSessions));
        OnPropertyChanged(nameof(ConnectionStatusText));
        OnPropertyChanged(nameof(FooterSessionText));
        OnPropertyChanged(nameof(NeedsCloseCleanup));
    }
}

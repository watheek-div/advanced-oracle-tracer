using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Data;
using OracleTracer.Export;
using OracleTracer.Features.Shared;
using OracleTracer.Features.TraceControl;
using OracleTracer.Parsing;
using OracleTracer.Reading;
using OracleTracer.Tracing;

namespace OracleTracer.Features.TraceEvents;

public sealed class TraceEventsViewModel : ObservableObject, IDisposable
{
    public const int MaxLiveRowsPerUiFlush = 200;
    private const string AllEventsOption = "All events";

    private readonly OfflineTraceFileLoader _loader;
    private readonly SynchronizationContext? _uiContext;
    private readonly Func<DateTimeOffset> _utcNow;
    private readonly ICollectionView _traceEventsView;
    private readonly object _gate = new();
    private readonly List<TraceEventRow> _pendingRows = new();
    private readonly Queue<TraceEventRow> _pendingLiveRows = new();

    private CancellationTokenSource? _activeCancellation;
    private OfflineTraceProgress? _pendingProgress;
    private Task<OfflineTraceLoadResult> _lastLoadTask = Task.FromResult(
        OfflineTraceLoadResult.Create(
            OfflineTraceLoadStatus.Canceled,
            "No trace file loaded.",
            0,
            null,
            0,
            0));
    private long _loadVersion;
    private bool _uiFlushScheduled;
    private long _activeLiveCaptureId;
    private long _appliedLiveCaptureId;
    private bool _liveCaptureCleared;
    private bool _isDisplayingLiveCapture;
    private bool _liveUiFlushScheduled;
    private LiveTraceStreamSnapshot? _liveSnapshot;
    private LiveTraceStreamSnapshot? _pendingLiveSnapshot;
    private bool _disposed;

    private string _eventSearchText = string.Empty;
    private string _selectedEventKind = AllEventsOption;
    private TraceEventRow? _selectedEvent;

    private string? _selectedTraceFilePath;
    private string _selectedTraceFileName = string.Empty;
    private long? _selectedTraceFileSizeBytes;
    private TraceExportSourceMetadata? _offlineExportMetadata;
    private bool _isExporting;
    private string _exportStatusText = string.Empty;

    private bool _isLoading;
    private bool _isCanceled;
    private bool _isEmptyFile;
    private bool _hasNoRecognizedRecords;
    private bool _containsNullBytes;
    private bool _hasCompletedLoad;
    private string _loadErrorMessage = string.Empty;
    private long _bytesRead;
    private long? _totalBytes;
    private int _parsedEventCount;
    private int _truncatedEventCount;

    public event EventHandler? SelectedEventChanged;
    public event EventHandler? DerivedStateChanged;
    public event EventHandler? TraceFileStateChanged;
    public event EventHandler<OfflineTraceLoadResult>? TraceFileLoadCompleted;
    public event EventHandler<LiveTraceStreamSnapshot?>? LiveCaptureStateChanged;
    public event EventHandler<LiveTraceStreamSnapshot>? LiveCaptureSwitched;
    public event EventHandler? ExportStateChanged;

    public TraceEventsViewModel()
        : this(null, OfflineTraceFileLoader.DefaultReadBufferSize, null)
    {
    }

    public TraceEventsViewModel(
        ITraceFileSource? traceFileSource,
        int readBufferSize = OfflineTraceFileLoader.DefaultReadBufferSize,
        Func<DateTimeOffset>? utcNow = null)
    {
        _loader = new OfflineTraceFileLoader(traceFileSource, readBufferSize);
        _uiContext = SynchronizationContext.Current;
        _utcNow = utcNow ?? (() => DateTimeOffset.UtcNow);

        EventKindFilters = new[]
        {
            AllEventsOption,
            "SQL",
            "PARSING IN CURSOR",
            "END OF STMT",
            "PARSE",
            "EXEC",
            "FETCH",
            "WAIT",
            "ERROR",
            "STAT",
            "CLOSE",
            "XCTEND"
        };
        TraceEvents = new ObservableCollection<TraceEventRow>();

        _traceEventsView = CollectionViewSource.GetDefaultView(TraceEvents);
        _traceEventsView.Filter = FilterTraceEvent;
    }

    public IReadOnlyList<string> EventKindFilters { get; }
    public ObservableCollection<TraceEventRow> TraceEvents { get; }
    public ICollectionView TraceEventsView => _traceEventsView;

    public bool CanFilterEvents => TraceEvents.Count > 0;
    public Task<OfflineTraceLoadResult> LastLoadTask => Volatile.Read(ref _lastLoadTask);

    public bool IsLoadingTraceFile
    {
        get
        {
            lock (_gate)
            {
                return _isLoading;
            }
        }
    }

    public bool IsTraceFileError => !IsLoadingTraceFile && !string.IsNullOrEmpty(_loadErrorMessage);
    public bool IsTraceFilePending =>
        IsLoadingTraceFile || (!IsTraceFileError && (_isCanceled || _isEmptyFile || _hasNoRecognizedRecords));

    public bool IsEmptyErrorState =>
        (IsTraceFileError || (IsDisplayingLiveCapture && IsLiveCaptureError)) && TraceEvents.Count == 0;

    public bool HasLiveCapture => _liveSnapshot is not null;
    public bool IsDisplayingLiveCapture => _isDisplayingLiveCapture;
    public bool IsLiveCaptureActiveOrDraining => _liveSnapshot is { IsActive: true };
    public bool IsLiveCaptureError => _liveSnapshot is { IsError: true };
    public bool IsLiveCapturePending =>
        _liveSnapshot is not null &&
        !_liveSnapshot.IsError &&
        (_liveSnapshot.IsWaiting || _liveSnapshot.IsDraining || _liveSnapshot.IsWarning || _liveSnapshot.IsIncomplete);
    public LiveTraceStreamSnapshot? LiveSnapshot => _liveSnapshot;
    public long LiveBytesRead => _liveSnapshot?.BytesRead ?? 0;

    public bool HasHeaderSource => HasSelectedTraceFile || IsDisplayingLiveCapture;
    public string HeaderSourceDisplayName => IsDisplayingLiveCapture
        ? (_liveSnapshot?.SourceFileName ?? string.Empty)
        : SelectedTraceFileName;
    public string HeaderSourceToolTip => IsDisplayingLiveCapture && _liveSnapshot is not null
        ? _liveSnapshot.BuildToolTipText(_utcNow())
        : SelectedTraceFileTooltip;

    public bool CanClearTrace =>
        !IsLoadingTraceFile && !IsLiveCaptureActiveOrDraining && !IsExporting && (HasSelectedTraceFile || HasLiveCapture);

    public bool IsExporting
    {
        get
        {
            lock (_gate)
            {
                return _isExporting;
            }
        }
    }

    public string ExportStatusText => _exportStatusText;

    public TraceExportSourceMetadata? ActiveExportSourceMetadata => IsDisplayingLiveCapture
        ? _liveSnapshot?.ExportMetadata
        : _offlineExportMetadata;

    public bool HasExportSource =>
        !IsLoadingTraceFile &&
        !IsLiveCaptureActiveOrDraining &&
        (IsDisplayingLiveCapture
            ? _liveSnapshot is { IsFinalized: true }
            : (_hasCompletedLoad && _offlineExportMetadata is not null));

    public bool CanExport => HasExportSource && !IsExporting;

    public bool CanExportRawTrace => CanExport && ActiveExportSourceMetadata is { CanExportRawTrace: true };

    public bool IsExportSourceIncomplete =>
        HasExportSource &&
        IsDisplayingLiveCapture &&
        (_liveSnapshot is { IsIncomplete: true } || ActiveExportSourceMetadata is { IsComplete: false });

    public string ExportRawUnavailableReason
    {
        get
        {
            if (IsDisplayingLiveCapture && _liveSnapshot is not null)
            {
                string? reason = _liveSnapshot.ExportMetadata?.IncompleteReason;
                if (!string.IsNullOrWhiteSpace(reason))
                {
                    return "Exact .trc export unavailable: " + reason;
                }

                if (_liveSnapshot.IsIncomplete || _liveSnapshot.ExportMetadata is not { CanExportRawTrace: true })
                {
                    return "Exact .trc export is unavailable because the live capture did not complete cleanly.";
                }
            }

            return "Open an offline .trc file or stop a live trace capture cleanly to export .trc.";
        }
    }

    public string ClearTraceToolTip => IsExporting
        ? "Cancel the active export before clearing events."
        : (IsLiveCaptureActiveOrDraining
            ? "Stop the active live trace before clearing events."
            : (IsLoadingTraceFile
                ? "Cancel the active file load before clearing."
                : (IsDisplayingLiveCapture
                    ? "Clear retained live trace events."
                    : "Clear loaded trace file and events")));

    public string LiveCaptureSummaryText => _liveSnapshot is not null
        ? _liveSnapshot.BuildSummaryText(_utcNow())
        : string.Empty;

    public string LiveCaptureStatusText
    {
        get
        {
            LiveTraceStreamSnapshot? snapshot = _liveSnapshot;
            if (snapshot is null)
            {
                return string.Empty;
            }

            string text = snapshot.StatusText;
            if (!_isDisplayingLiveCapture && HasSelectedTraceFile)
            {
                string offlineNote = "Grid currently shows offline file " + SelectedTraceFileName +
                                     " until live events arrive.";
                return string.IsNullOrEmpty(text) ? offlineNote : text + " · " + offlineNote;
            }

            return text;
        }
    }

    public string? LiveCaptureToolTip => _liveSnapshot is not null
        ? _liveSnapshot.BuildToolTipText(_utcNow())
        : null;

    public string LiveFooterSourceText => _liveSnapshot is not null
        ? "Live: " + _liveSnapshot.SourceFileName + " · " + _liveSnapshot.StateLabel
        : "No trace loaded";

    public string EventSearchText
    {
        get => _eventSearchText;
        set
        {
            if (SetProperty(ref _eventSearchText, value ?? string.Empty))
            {
                _traceEventsView.Refresh();
                ClearSelectionIfFilteredOut();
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
                ClearSelectionIfFilteredOut();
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
                SelectedEventChanged?.Invoke(this, EventArgs.Empty);
            }
        }
    }

    public int VisibleEventCount => _traceEventsView is ListCollectionView listView
        ? listView.Count
        : _traceEventsView.Cast<object>().Count();

    public bool HasVisibleEvents => VisibleEventCount > 0;

    public string EventsEmptyTitle
    {
        get
        {
            if (TraceEvents.Count > 0)
            {
                return "No matching events";
            }

            if (IsDisplayingLiveCapture && _liveSnapshot is not null)
            {
                return _liveSnapshot.Status switch
                {
                    LiveTraceStreamStatus.WaitingForFile => "Waiting for trace file",
                    LiveTraceStreamStatus.WaitingForEvents => "Waiting for live trace events",
                    LiveTraceStreamStatus.Reading => "Reading live trace data",
                    LiveTraceStreamStatus.RetryingRead => "Unable to read live trace file",
                    LiveTraceStreamStatus.Draining => "Draining final trace events…",
                    LiveTraceStreamStatus.Completed => "No live trace events captured",
                    LiveTraceStreamStatus.Incomplete => "Live trace capture incomplete",
                    _ => "No trace loaded"
                };
            }

            if (IsLoadingTraceFile)
            {
                return "Loading trace file…";
            }

            if (IsTraceFileError)
            {
                return "Unable to read trace file";
            }

            if (_isCanceled)
            {
                return "Loading canceled";
            }

            if (_isEmptyFile)
            {
                return "Empty trace file";
            }

            if (_hasNoRecognizedRecords)
            {
                return "No recognized trace records";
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

            if (IsDisplayingLiveCapture && _liveSnapshot is not null)
            {
                return _liveSnapshot.Target.DisplayLabel + " — " + _liveSnapshot.StatusText;
            }

            if (IsLoadingTraceFile)
            {
                return BuildProgressText();
            }

            if (IsTraceFileError)
            {
                return _loadErrorMessage;
            }

            if (_isCanceled)
            {
                return "Loading of " + SelectedTraceFileName + " was canceled. Use Open .trc to open a trace file.";
            }

            if (_isEmptyFile)
            {
                return SelectedTraceFileName + " is empty (0.0 KB). No trace events were found.";
            }

            if (_hasNoRecognizedRecords)
            {
                return _containsNullBytes
                    ? SelectedTraceFileName + " contains no recognized Oracle trace records and may contain binary or invalid text data."
                    : SelectedTraceFileName + " contains no recognized Oracle trace records.";
            }

            return "Open a local .trc file offline with Open .trc (Ctrl+O), or start a live trace on a dedicated user session.";
        }
    }

    public bool HasSelectedTraceFile => !string.IsNullOrEmpty(_selectedTraceFileName);
    public string? SelectedTraceFilePath => _selectedTraceFilePath;
    public string SelectedTraceFileName => _selectedTraceFileName;
    public long? SelectedTraceFileSizeBytes => _selectedTraceFileSizeBytes;

    public string TraceFileStatusText
    {
        get
        {
            if (!HasSelectedTraceFile)
            {
                return string.Empty;
            }

            if (IsLoadingTraceFile)
            {
                return BuildProgressText();
            }

            if (IsTraceFileError)
            {
                return _loadErrorMessage;
            }

            if (_isCanceled)
            {
                return "Canceled";
            }

            if (_isEmptyFile)
            {
                return "Empty file (0.0 KB)";
            }

            if (_hasNoRecognizedRecords)
            {
                return _containsNullBytes
                    ? "No recognized trace records (binary or invalid text data)"
                    : "No recognized trace records";
            }

            if (_hasCompletedLoad)
            {
                string sizeText = (_totalBytes ?? _bytesRead) >= 0
                    ? " · " + ByteSizeFormatter.Format(_totalBytes ?? _bytesRead)
                    : string.Empty;
                string truncatedText = _truncatedEventCount > 0
                    ? " · " + _truncatedEventCount.ToString(CultureInfo.InvariantCulture) + " truncated"
                    : string.Empty;
                return "Loaded " + _parsedEventCount.ToString(CultureInfo.InvariantCulture) +
                       " events" + sizeText + truncatedText;
            }

            return SelectedTraceFileSizeBytes.HasValue
                ? ByteSizeFormatter.Format(SelectedTraceFileSizeBytes.Value)
                : string.Empty;
        }
    }

    public string? TraceFileStatusToolTip
    {
        get
        {
            string status = TraceFileStatusText;
            return string.IsNullOrEmpty(status) ? null : status;
        }
    }

    public string FooterStatusLabel
    {
        get
        {
            if (IsLoadingTraceFile)
            {
                return "Loading…";
            }

            if (IsTraceFileError)
            {
                return "Unable to read";
            }

            if (_isCanceled)
            {
                return "Canceled";
            }

            if (_isEmptyFile)
            {
                return "Empty file";
            }

            if (_hasNoRecognizedRecords)
            {
                return "No trace records";
            }

            if (_hasCompletedLoad)
            {
                return "Loaded";
            }

            return "Ready";
        }
    }

    public string SelectedTraceFileTooltip
    {
        get
        {
            if (!HasSelectedTraceFile)
            {
                return "No trace file selected.";
            }

            string baseText = _selectedTraceFilePath ?? _selectedTraceFileName;
            string status = TraceFileStatusText;
            return string.IsNullOrEmpty(status)
                ? baseText
                : baseText + Environment.NewLine + status;
        }
    }

    public string SelectedTraceFileSizeDisplay => SelectedTraceFileSizeBytes.HasValue
        ? ByteSizeFormatter.Format(SelectedTraceFileSizeBytes.Value)
        : string.Empty;

    public bool SetSelectedTraceFile(string filePath)
    {
        if (string.IsNullOrWhiteSpace(filePath))
        {
            return false;
        }

        _ = OpenTraceFileAsync(filePath);
        return true;
    }

    public Task<OfflineTraceLoadResult> OpenTraceFileAsync(
        string filePath,
        CancellationToken externalCancellation = default)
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

        string fileName = Path.GetFileName(filePath);
        if (string.IsNullOrEmpty(fileName))
        {
            fileName = filePath;
        }

        SynchronizationContext? uiContext = SynchronizationContext.Current ?? _uiContext;

        long version;
        CancellationTokenSource? previousCts;
        CancellationTokenSource cts;

        lock (_gate)
        {
            if (_disposed)
            {
                return Task.FromResult(OfflineTraceLoadResult.Create(
                    OfflineTraceLoadStatus.Canceled,
                    "Trace file loading was canceled.",
                    0,
                    null,
                    0,
                    0));
            }

            if (_isExporting)
            {
                return Task.FromResult(OfflineTraceLoadResult.Create(
                    OfflineTraceLoadStatus.Unavailable,
                    "Wait for the active export to finish or cancel it before opening another trace file.",
                    0,
                    null,
                    0,
                    0));
            }

            if (_liveSnapshot is { IsActive: true })
            {
                return Task.FromResult(OfflineTraceLoadResult.Create(
                    OfflineTraceLoadStatus.Unavailable,
                    "Cannot open an offline trace file while a live trace capture is active or draining.",
                    0,
                    null,
                    0,
                    0));
            }

            version = ++_loadVersion;
            previousCts = _activeCancellation;
            cts = externalCancellation.CanBeCanceled
                ? CancellationTokenSource.CreateLinkedTokenSource(externalCancellation)
                : new CancellationTokenSource();
            _activeCancellation = cts;
            _pendingRows.Clear();
            _pendingProgress = null;
            _uiFlushScheduled = false;
            _pendingLiveRows.Clear();
            _pendingLiveSnapshot = null;
            _liveUiFlushScheduled = false;
            _liveCaptureCleared = true;
            _isLoading = true;
            _isCanceled = false;
            _isEmptyFile = false;
            _hasNoRecognizedRecords = false;
            _containsNullBytes = false;
            _hasCompletedLoad = false;
            _loadErrorMessage = string.Empty;
            _bytesRead = 0;
            _totalBytes = null;
            _parsedEventCount = 0;
            _truncatedEventCount = 0;
        }

        SafeCancel(previousCts);

        _liveSnapshot = null;
        _isDisplayingLiveCapture = false;
        _offlineExportMetadata = null;
        _selectedTraceFilePath = filePath;
        _selectedTraceFileName = fileName;
        _selectedTraceFileSizeBytes = null;

        ResetFiltersCore();
        TraceEvents.Clear();
        SelectedEvent = null;

        NotifyLiveState();
        NotifyTraceFileState();
        NotifyEventDerivedState();

        Task<OfflineTraceLoadResult> loadTask = ExecuteLoadAsync(version, filePath, cts, uiContext);
        Volatile.Write(ref _lastLoadTask, loadTask);
        return loadTask;
    }

    public bool CancelLoad()
    {
        CancellationTokenSource? previousCts;
        bool wasLoading;

        lock (_gate)
        {
            if (_disposed || !_isLoading)
            {
                return false;
            }

            wasLoading = true;
            _loadVersion++;
            previousCts = _activeCancellation;
            _activeCancellation = null;
            _pendingRows.Clear();
            _pendingProgress = null;
            _uiFlushScheduled = false;
            _isLoading = false;
            _isCanceled = true;
            _isEmptyFile = false;
            _hasNoRecognizedRecords = false;
            _containsNullBytes = false;
            _hasCompletedLoad = false;
            _loadErrorMessage = string.Empty;
            _bytesRead = 0;
            _parsedEventCount = 0;
            _truncatedEventCount = 0;
        }

        SafeCancel(previousCts);

        if (wasLoading)
        {
            TraceEvents.Clear();
            SelectedEvent = null;
            NotifyTraceFileState();
            NotifyEventDerivedState();
        }

        return wasLoading;
    }

    public bool ClearSelectedTraceFile()
    {
        CancellationTokenSource? previousCts;
        bool hadState;

        lock (_gate)
        {
            if (_disposed || _isLoading || _isExporting || _liveSnapshot is { IsActive: true })
            {
                return false;
            }

            hadState = HasSelectedTraceFile || _liveSnapshot is not null || TraceEvents.Count > 0;
            if (!hadState)
            {
                return false;
            }

            _loadVersion++;
            previousCts = _activeCancellation;
            _activeCancellation = null;
            _pendingRows.Clear();
            _pendingProgress = null;
            _uiFlushScheduled = false;
            _pendingLiveRows.Clear();
            _pendingLiveSnapshot = null;
            _liveUiFlushScheduled = false;
            _liveCaptureCleared = true;
            _isLoading = false;
            _isCanceled = false;
            _isEmptyFile = false;
            _hasNoRecognizedRecords = false;
            _containsNullBytes = false;
            _hasCompletedLoad = false;
            _loadErrorMessage = string.Empty;
            _bytesRead = 0;
            _totalBytes = null;
            _parsedEventCount = 0;
            _truncatedEventCount = 0;
        }

        SafeCancel(previousCts);

        _liveSnapshot = null;
        _isDisplayingLiveCapture = false;
        _offlineExportMetadata = null;
        _selectedTraceFilePath = null;
        _selectedTraceFileName = string.Empty;
        _selectedTraceFileSizeBytes = null;

        ResetFiltersCore();
        TraceEvents.Clear();
        SelectedEvent = null;

        NotifyLiveState();
        NotifyTraceFileState();
        NotifyEventDerivedState();
        return true;
    }

    public void ApplyLiveStreamState(LiveTraceStreamSnapshot snapshot)
    {
        if (snapshot is null)
        {
            return;
        }

        SynchronizationContext? uiContext = _uiContext;

        lock (_gate)
        {
            if (_disposed || snapshot.CaptureId < _activeLiveCaptureId)
            {
                return;
            }

            if (snapshot.CaptureId == _activeLiveCaptureId && _liveCaptureCleared)
            {
                return;
            }

            if (snapshot.CaptureId > _activeLiveCaptureId)
            {
                _activeLiveCaptureId = snapshot.CaptureId;
                _liveCaptureCleared = false;
                _pendingLiveRows.Clear();
                _pendingLiveSnapshot = null;
                _liveUiFlushScheduled = false;
            }
        }

        if (uiContext is not null && SynchronizationContext.Current != uiContext)
        {
            uiContext.Post(
                static state =>
                {
                    var tuple = (Tuple<TraceEventsViewModel, LiveTraceStreamSnapshot>)state!;
                    tuple.Item1.ApplyLiveStreamStateCore(tuple.Item2);
                },
                Tuple.Create(this, snapshot));
            return;
        }

        ApplyLiveStreamStateCore(snapshot);
    }

    public void EnqueueLiveBatch(LiveTraceBatch batch)
    {
        if (batch is null || batch.Events.Count == 0)
        {
            return;
        }

        var rows = new TraceEventRow[batch.Events.Count];
        for (int i = 0; i < batch.Events.Count; i++)
        {
            rows[i] = TraceEventRow.FromTraceEvent(batch.Events[i]);
        }

        SynchronizationContext? uiContext = _uiContext;
        bool scheduleFlush = false;

        lock (_gate)
        {
            if (_disposed || batch.CaptureId != _activeLiveCaptureId || _liveCaptureCleared)
            {
                return;
            }

            for (int i = 0; i < rows.Length; i++)
            {
                _pendingLiveRows.Enqueue(rows[i]);
            }

            if (_liveSnapshot is not { IsFinalized: true } ||
                _liveSnapshot.CaptureId != batch.CaptureId ||
                batch.Snapshot.IsFinalized)
            {
                _pendingLiveSnapshot = batch.Snapshot;
            }

            if (!_liveUiFlushScheduled && uiContext is not null)
            {
                _liveUiFlushScheduled = true;
                scheduleFlush = true;
            }
        }

        if (scheduleFlush)
        {
            uiContext!.Post(
                static state =>
                {
                    var tuple = (Tuple<TraceEventsViewModel, long>)state!;
                    tuple.Item1.FlushPendingLiveToUi(tuple.Item2, allowRepost: true);
                },
                Tuple.Create(this, batch.CaptureId));
        }
        else if (uiContext is null)
        {
            FlushPendingLiveNowIfOnUi();
        }
    }

    public void FlushPendingLiveNowIfOnUi()
    {
        if (_uiContext is not null && SynchronizationContext.Current != _uiContext)
        {
            return;
        }

        long captureId;
        lock (_gate)
        {
            if (_disposed || _liveCaptureCleared || _activeLiveCaptureId == 0)
            {
                return;
            }

            captureId = _activeLiveCaptureId;
        }

        while (FlushPendingLiveToUiCore(captureId, allowRepost: false))
        {
        }
    }

    public void RefreshLiveElapsed()
    {
        if (_liveSnapshot is not { IsActive: true })
        {
            return;
        }

        OnPropertyChanged(nameof(LiveCaptureSummaryText));
        OnPropertyChanged(nameof(LiveCaptureToolTip));
        OnPropertyChanged(nameof(HeaderSourceToolTip));
    }

    public bool TryBeginExport(string statusText)
    {
        lock (_gate)
        {
            if (_disposed || _isExporting || _isLoading || _liveSnapshot is { IsActive: true })
            {
                return false;
            }

            _isExporting = true;
            _exportStatusText = string.IsNullOrWhiteSpace(statusText) ? "Exporting…" : statusText.Trim();
        }

        NotifyExportState();
        return true;
    }

    public void UpdateExportStatus(string statusText)
    {
        lock (_gate)
        {
            if (_disposed || !_isExporting)
            {
                return;
            }

            _exportStatusText = string.IsNullOrWhiteSpace(statusText) ? "Exporting…" : statusText.Trim();
        }

        OnPropertyChanged(nameof(ExportStatusText));
    }

    public void EndExport()
    {
        lock (_gate)
        {
            if (!_isExporting && _exportStatusText.Length == 0)
            {
                return;
            }

            _isExporting = false;
            _exportStatusText = string.Empty;
        }

        NotifyExportState();
    }

    public IReadOnlyList<TraceExportEventRecord> BuildExportEventSnapshot()
    {
        if (TraceEvents.Count == 0)
        {
            return Array.Empty<TraceExportEventRecord>();
        }

        var filtered = new List<TraceEventRow>(TraceEvents.Count);
        for (int i = 0; i < TraceEvents.Count; i++)
        {
            TraceEventRow row = TraceEvents[i];
            if (FilterTraceEvent(row))
            {
                filtered.Add(row);
            }
        }

        if (filtered.Count == 0)
        {
            return Array.Empty<TraceExportEventRecord>();
        }

        // Preserve original source order independent of any DataGrid UI sort descriptions.
        List<TraceEventRow> ordered = filtered.Count > 1
            ? filtered.OrderBy(static r => r.Sequence).ToList()
            : filtered;

        var records = new TraceExportEventRecord[ordered.Count];
        for (int i = 0; i < ordered.Count; i++)
        {
            TraceEventRow row = ordered[i];
            IReadOnlyList<TraceExportBindRecord> binds;
            if (row.BindVariables is not null && row.BindVariables.Count > 0)
            {
                var bindRecords = new TraceExportBindRecord[row.BindVariables.Count];
                for (int b = 0; b < row.BindVariables.Count; b++)
                {
                    BindVariableRow bind = row.BindVariables[b];
                    TraceBindValueState valueState;
                    if (bind.IsMissing || bind.ValueState == TraceBindValueState.Missing)
                    {
                        valueState = TraceBindValueState.Missing;
                    }
                    else if (bind.IsNull || bind.ValueState == TraceBindValueState.Null)
                    {
                        valueState = TraceBindValueState.Null;
                    }
                    else if (bind.IsEmpty || bind.ValueState == TraceBindValueState.Empty)
                    {
                        valueState = TraceBindValueState.Empty;
                    }
                    else
                    {
                        valueState = TraceBindValueState.Value;
                    }

                    string typeDisplay = string.Equals(bind.TypeDisplay, "—", StringComparison.Ordinal)
                        ? string.Empty
                        : bind.TypeDisplay;
                    bindRecords[b] = new TraceExportBindRecord(
                        bind.Position,
                        bind.Name,
                        typeDisplay,
                        bind.Value,
                        valueState,
                        bind.IsTruncated);
                }

                binds = bindRecords;
            }
            else
            {
                binds = Array.Empty<TraceExportBindRecord>();
            }

            records[i] = new TraceExportEventRecord(
                row.Sequence,
                row.Number,
                row.Kind,
                row.IsSqlEvent,
                row.IsTruncated,
                row.CursorId,
                row.SqlId,
                row.SqlText,
                row.Statement,
                row.WaitName,
                row.ErrorText,
                row.ElapsedMicroseconds,
                row.CpuMicroseconds,
                row.Rows,
                row.RawBlock,
                binds);
        }

        return records;
    }

    public void Dispose()
    {
        CancellationTokenSource? previousCts;
        lock (_gate)
        {
            if (_disposed)
            {
                return;
            }

            _disposed = true;
            _loadVersion++;
            previousCts = _activeCancellation;
            _activeCancellation = null;
            _pendingRows.Clear();
            _pendingProgress = null;
            _uiFlushScheduled = false;
            _pendingLiveRows.Clear();
            _pendingLiveSnapshot = null;
            _liveUiFlushScheduled = false;
            _isLoading = false;
        }

        SafeCancel(previousCts);
    }

    private async Task<OfflineTraceLoadResult> ExecuteLoadAsync(
        long version,
        string filePath,
        CancellationTokenSource cts,
        SynchronizationContext? uiContext)
    {
        OfflineTraceLoadResult result;
        try
        {
            result = await _loader.LoadAsync(
                filePath,
                (batch, progress) => EnqueueBatch(version, batch, progress, uiContext),
                progress => EnqueueProgress(version, progress, uiContext),
                cts.Token);
        }
        catch (Exception)
        {
            result = OfflineTraceLoadResult.Create(
                OfflineTraceLoadStatus.Unavailable,
                "Could not read the trace file due to an unexpected error.",
                0,
                null,
                0,
                0);
        }
        finally
        {
            lock (_gate)
            {
                if (ReferenceEquals(_activeCancellation, cts))
                {
                    _activeCancellation = null;
                }
            }

            cts.Dispose();
        }

        List<TraceEventRow>? remainingRows = null;
        bool isCurrent;
        lock (_gate)
        {
            isCurrent = !_disposed && version == _loadVersion;
            if (!isCurrent)
            {
                return OfflineTraceLoadResult.Create(
                    OfflineTraceLoadStatus.Canceled,
                    "Trace file loading was canceled.",
                    0,
                    null,
                    0,
                    0);
            }

            _uiFlushScheduled = false;
            _pendingProgress = null;
            _isLoading = false;

            if (result.Status == OfflineTraceLoadStatus.Completed)
            {
                if (_pendingRows.Count > 0)
                {
                    remainingRows = new List<TraceEventRow>(_pendingRows);
                    _pendingRows.Clear();
                }

                _hasCompletedLoad = true;
                _isCanceled = false;
                _loadErrorMessage = string.Empty;
                _bytesRead = result.BytesRead;
                _totalBytes = result.TotalBytes ?? _totalBytes;
                _parsedEventCount = result.EventCount;
                _truncatedEventCount = result.TruncatedEventCount;
                _isEmptyFile = result.IsEmptyFile;
                _hasNoRecognizedRecords = result.HasNoRecognizedRecords;
                _containsNullBytes = result.ContainsNullBytes;
            }
            else if (result.Status == OfflineTraceLoadStatus.Canceled)
            {
                _pendingRows.Clear();
                _isCanceled = true;
                _hasCompletedLoad = false;
                _isEmptyFile = false;
                _hasNoRecognizedRecords = false;
                _containsNullBytes = false;
                _loadErrorMessage = string.Empty;
                _bytesRead = 0;
                _parsedEventCount = 0;
                _truncatedEventCount = 0;
            }
            else
            {
                _pendingRows.Clear();
                _isCanceled = false;
                _hasCompletedLoad = false;
                _isEmptyFile = false;
                _hasNoRecognizedRecords = false;
                _containsNullBytes = false;
                _loadErrorMessage = result.Message;
                _bytesRead = result.BytesRead;
                _totalBytes = result.TotalBytes ?? _totalBytes;
                _parsedEventCount = 0;
                _truncatedEventCount = 0;
            }
        }

        if (result.Status == OfflineTraceLoadStatus.Completed)
        {
            _offlineExportMetadata = result.ExportMetadata;
            if (result.TotalBytes.HasValue)
            {
                _selectedTraceFileSizeBytes = result.TotalBytes.Value;
            }

            if (remainingRows is not null)
            {
                for (int i = 0; i < remainingRows.Count; i++)
                {
                    TraceEvents.Add(remainingRows[i]);
                }
            }

            if (result.EventCount == 0 && TraceEvents.Count > 0)
            {
                TraceEvents.Clear();
                SelectedEvent = null;
            }
        }
        else
        {
            _offlineExportMetadata = null;
            TraceEvents.Clear();
            SelectedEvent = null;
        }

        NotifyTraceFileState();
        NotifyEventDerivedState();
        TraceFileLoadCompleted?.Invoke(this, result);
        return result;
    }

    private void EnqueueBatch(
        long version,
        IReadOnlyList<TraceEvent> events,
        OfflineTraceProgress progress,
        SynchronizationContext? uiContext)
    {
        if (events.Count == 0)
        {
            EnqueueProgress(version, progress, uiContext);
            return;
        }

        bool scheduleFlush = false;
        lock (_gate)
        {
            if (_disposed || version != _loadVersion || !_isLoading)
            {
                return;
            }

            for (int i = 0; i < events.Count; i++)
            {
                _pendingRows.Add(TraceEventRow.FromTraceEvent(events[i]));
            }

            _pendingProgress = progress;
            if (!_uiFlushScheduled && uiContext is not null)
            {
                _uiFlushScheduled = true;
                scheduleFlush = true;
            }
        }

        if (scheduleFlush)
        {
            uiContext!.Post(
                static state =>
                {
                    var tuple = (Tuple<TraceEventsViewModel, long>)state!;
                    tuple.Item1.FlushPendingToUi(tuple.Item2);
                },
                Tuple.Create(this, version));
        }
    }

    private void EnqueueProgress(
        long version,
        OfflineTraceProgress progress,
        SynchronizationContext? uiContext)
    {
        bool scheduleFlush = false;
        lock (_gate)
        {
            if (_disposed || version != _loadVersion || !_isLoading)
            {
                return;
            }

            _pendingProgress = progress;
            if (!_uiFlushScheduled && uiContext is not null)
            {
                _uiFlushScheduled = true;
                scheduleFlush = true;
            }
        }

        if (scheduleFlush)
        {
            uiContext!.Post(
                static state =>
                {
                    var tuple = (Tuple<TraceEventsViewModel, long>)state!;
                    tuple.Item1.FlushPendingToUi(tuple.Item2);
                },
                Tuple.Create(this, version));
        }
    }

    private void FlushPendingToUi(long version)
    {
        List<TraceEventRow>? rows = null;
        OfflineTraceProgress? progress = null;

        lock (_gate)
        {
            if (_disposed || version != _loadVersion || !_isLoading)
            {
                return;
            }

            _uiFlushScheduled = false;
            if (_pendingRows.Count > 0)
            {
                rows = new List<TraceEventRow>(_pendingRows);
                _pendingRows.Clear();
            }

            progress = _pendingProgress;
            _pendingProgress = null;

            if (progress is not null)
            {
                _bytesRead = progress.BytesRead;
                if (progress.TotalBytes.HasValue)
                {
                    _totalBytes = progress.TotalBytes.Value;
                }

                _parsedEventCount = progress.EventsParsed;
                _truncatedEventCount = progress.TruncatedEventCount;
            }
        }

        if (rows is not null)
        {
            for (int i = 0; i < rows.Count; i++)
            {
                TraceEvents.Add(rows[i]);
            }

            NotifyEventDerivedState();
        }

        if (progress is not null)
        {
            if (progress.TotalBytes.HasValue)
            {
                _selectedTraceFileSizeBytes = progress.TotalBytes.Value;
            }

            NotifyTraceFileState();
            if (rows is null)
            {
                OnPropertyChanged(nameof(EventsEmptyDescription));
            }
        }
    }

    private string BuildProgressText()
    {
        string bytesText = ByteSizeFormatter.Format(_bytesRead);
        string sizePart;
        if (_totalBytes.HasValue && _totalBytes.Value > 0)
        {
            int percent = (int)Math.Min(100, (_bytesRead * 100) / _totalBytes.Value);
            sizePart = bytesText + " / " + ByteSizeFormatter.Format(_totalBytes.Value) +
                       " (" + percent.ToString(CultureInfo.InvariantCulture) + "%)";
        }
        else
        {
            sizePart = bytesText;
        }

        return "Reading… " + sizePart + " · " +
               _parsedEventCount.ToString(CultureInfo.InvariantCulture) + " events";
    }

    private void ResetFiltersCore()
    {
        bool searchChanged = _eventSearchText.Length > 0;
        bool kindChanged = !string.Equals(_selectedEventKind, AllEventsOption, StringComparison.Ordinal);

        _eventSearchText = string.Empty;
        _selectedEventKind = AllEventsOption;

        if (searchChanged)
        {
            OnPropertyChanged(nameof(EventSearchText));
        }

        if (kindChanged)
        {
            OnPropertyChanged(nameof(SelectedEventKind));
        }

        if (searchChanged || kindChanged)
        {
            _traceEventsView.Refresh();
        }
    }

    private void ClearSelectionIfFilteredOut()
    {
        if (_selectedEvent is not null && !FilterTraceEvent(_selectedEvent))
        {
            SelectedEvent = null;
        }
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

        if (ContainsIgnoreCase(row.Statement, query)
            || ContainsIgnoreCase(row.Summary, query)
            || ContainsIgnoreCase(row.Kind, query)
            || ContainsIgnoreCase(row.SqlId, query)
            || ContainsIgnoreCase(row.CursorId, query)
            || ContainsIgnoreCase(row.WaitName, query)
            || ContainsIgnoreCase(row.ErrorText, query)
            || ContainsIgnoreCase(row.RawBlock, query))
        {
            return true;
        }

        for (int i = 0; i < row.BindVariables.Count; i++)
        {
            BindVariableRow bind = row.BindVariables[i];
            if (ContainsIgnoreCase(bind.Name, query)
                || ContainsIgnoreCase(bind.Type, query)
                || ContainsIgnoreCase(bind.Value, query)
                || ContainsIgnoreCase(bind.StateDisplay, query))
            {
                return true;
            }
        }

        return false;
    }

    private static bool ContainsIgnoreCase(string? source, string value)
    {
        if (string.IsNullOrEmpty(source))
        {
            return false;
        }

        return source!.IndexOf(value, StringComparison.OrdinalIgnoreCase) >= 0;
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

    private void ApplyLiveStreamStateCore(LiveTraceStreamSnapshot snapshot)
    {
        bool isNewOnUi;
        lock (_gate)
        {
            if (_disposed || snapshot.CaptureId != _activeLiveCaptureId || _liveCaptureCleared)
            {
                return;
            }

            if (snapshot.CaptureId < _appliedLiveCaptureId)
            {
                return;
            }

            isNewOnUi = snapshot.CaptureId > _appliedLiveCaptureId;
            if (!isNewOnUi &&
                _liveSnapshot is { IsFinalized: true } existing &&
                existing.CaptureId == snapshot.CaptureId &&
                !snapshot.IsFinalized)
            {
                return;
            }

            _appliedLiveCaptureId = snapshot.CaptureId;
        }

        _liveSnapshot = snapshot;

        if (isNewOnUi && !HasSelectedTraceFile)
        {
            _isDisplayingLiveCapture = true;
            ResetFiltersCore();
            TraceEvents.Clear();
            SelectedEvent = null;
            LiveCaptureSwitched?.Invoke(this, snapshot);
            NotifyTraceFileState();
            NotifyEventDerivedState();
        }
        else if (IsDisplayingLiveCapture && TraceEvents.Count == 0)
        {
            NotifyEventDerivedState();
        }

        NotifyLiveState();
    }

    private void FlushPendingLiveToUi(long captureId, bool allowRepost)
    {
        FlushPendingLiveToUiCore(captureId, allowRepost);
    }

    private bool FlushPendingLiveToUiCore(long captureId, bool allowRepost)
    {
        List<TraceEventRow>? batch = null;
        LiveTraceStreamSnapshot? snapshotUpdate = null;
        bool hasMore = false;

        lock (_gate)
        {
            if (_disposed || captureId != _activeLiveCaptureId || _liveCaptureCleared)
            {
                _liveUiFlushScheduled = false;
                return false;
            }

            if (_pendingLiveRows.Count > 0)
            {
                int take = Math.Min(MaxLiveRowsPerUiFlush, _pendingLiveRows.Count);
                batch = new List<TraceEventRow>(take);
                for (int i = 0; i < take; i++)
                {
                    batch.Add(_pendingLiveRows.Dequeue());
                }
            }

            if (_pendingLiveSnapshot is not null && _pendingLiveSnapshot.CaptureId == captureId)
            {
                snapshotUpdate = _pendingLiveSnapshot;
                _pendingLiveSnapshot = null;
            }

            hasMore = _pendingLiveRows.Count > 0;
            _liveUiFlushScheduled = allowRepost && hasMore;
        }

        if (snapshotUpdate is not null)
        {
            if (!(_liveSnapshot is { IsFinalized: true } existing &&
                  existing.CaptureId == snapshotUpdate.CaptureId &&
                  !snapshotUpdate.IsFinalized))
            {
                _liveSnapshot = snapshotUpdate;
            }
        }

        if (batch is not null && batch.Count > 0)
        {
            bool captureAdvancedOnUi;
            lock (_gate)
            {
                captureAdvancedOnUi = captureId > _appliedLiveCaptureId;
                if (captureAdvancedOnUi)
                {
                    _appliedLiveCaptureId = captureId;
                }
            }

            if (!_isDisplayingLiveCapture || (captureAdvancedOnUi && !HasSelectedTraceFile))
            {
                ClearOfflineFieldsCore();
                _isDisplayingLiveCapture = true;
                ResetFiltersCore();
                TraceEvents.Clear();
                SelectedEvent = null;
                if (_liveSnapshot is not null)
                {
                    LiveCaptureSwitched?.Invoke(this, _liveSnapshot);
                }

                NotifyTraceFileState();
            }

            // Append without calling Refresh() so selected row, details, filters, and scroll position stay intact.
            for (int i = 0; i < batch.Count; i++)
            {
                TraceEvents.Add(batch[i]);
            }

            NotifyEventDerivedState();
        }

        if (batch is not null || snapshotUpdate is not null)
        {
            NotifyLiveState();
        }

        if (allowRepost && hasMore && _uiContext is not null)
        {
            _uiContext.Post(
                static state =>
                {
                    var tuple = (Tuple<TraceEventsViewModel, long>)state!;
                    tuple.Item1.FlushPendingLiveToUi(tuple.Item2, allowRepost: true);
                },
                Tuple.Create(this, captureId));
        }

        return hasMore;
    }

    private void ClearOfflineFieldsCore()
    {
        lock (_gate)
        {
            _loadVersion++;
            _pendingRows.Clear();
            _pendingProgress = null;
            _uiFlushScheduled = false;
            _isLoading = false;
            _isCanceled = false;
            _isEmptyFile = false;
            _hasNoRecognizedRecords = false;
            _containsNullBytes = false;
            _hasCompletedLoad = false;
            _loadErrorMessage = string.Empty;
            _bytesRead = 0;
            _totalBytes = null;
            _parsedEventCount = 0;
            _truncatedEventCount = 0;
        }

        _selectedTraceFilePath = null;
        _selectedTraceFileName = string.Empty;
        _selectedTraceFileSizeBytes = null;
        _offlineExportMetadata = null;
    }

    private void NotifyExportState()
    {
        OnPropertyChanged(nameof(IsExporting));
        OnPropertyChanged(nameof(ExportStatusText));
        OnPropertyChanged(nameof(HasExportSource));
        OnPropertyChanged(nameof(CanExport));
        OnPropertyChanged(nameof(CanExportRawTrace));
        OnPropertyChanged(nameof(IsExportSourceIncomplete));
        OnPropertyChanged(nameof(ExportRawUnavailableReason));
        OnPropertyChanged(nameof(CanClearTrace));
        OnPropertyChanged(nameof(ClearTraceToolTip));
        ExportStateChanged?.Invoke(this, EventArgs.Empty);
    }

    private void NotifyLiveState()
    {
        OnPropertyChanged(nameof(HasLiveCapture));
        OnPropertyChanged(nameof(IsDisplayingLiveCapture));
        OnPropertyChanged(nameof(IsLiveCaptureActiveOrDraining));
        OnPropertyChanged(nameof(IsLiveCaptureError));
        OnPropertyChanged(nameof(IsLiveCapturePending));
        OnPropertyChanged(nameof(IsEmptyErrorState));
        OnPropertyChanged(nameof(LiveSnapshot));
        OnPropertyChanged(nameof(LiveBytesRead));
        OnPropertyChanged(nameof(LiveCaptureSummaryText));
        OnPropertyChanged(nameof(LiveCaptureStatusText));
        OnPropertyChanged(nameof(LiveCaptureToolTip));
        OnPropertyChanged(nameof(LiveFooterSourceText));
        OnPropertyChanged(nameof(HasHeaderSource));
        OnPropertyChanged(nameof(HeaderSourceDisplayName));
        OnPropertyChanged(nameof(HeaderSourceToolTip));
        OnPropertyChanged(nameof(CanClearTrace));
        OnPropertyChanged(nameof(ClearTraceToolTip));
        OnPropertyChanged(nameof(HasExportSource));
        OnPropertyChanged(nameof(CanExport));
        OnPropertyChanged(nameof(CanExportRawTrace));
        OnPropertyChanged(nameof(IsExportSourceIncomplete));
        OnPropertyChanged(nameof(ExportRawUnavailableReason));
        LiveCaptureStateChanged?.Invoke(this, _liveSnapshot);
    }

    private void NotifyEventDerivedState()
    {
        OnPropertyChanged(nameof(VisibleEventCount));
        OnPropertyChanged(nameof(HasVisibleEvents));
        OnPropertyChanged(nameof(CanFilterEvents));
        OnPropertyChanged(nameof(IsEmptyErrorState));
        OnPropertyChanged(nameof(EventsEmptyTitle));
        OnPropertyChanged(nameof(EventsEmptyDescription));
        DerivedStateChanged?.Invoke(this, EventArgs.Empty);
    }

    private void NotifyTraceFileState()
    {
        OnPropertyChanged(nameof(HasSelectedTraceFile));
        OnPropertyChanged(nameof(HasHeaderSource));
        OnPropertyChanged(nameof(HeaderSourceDisplayName));
        OnPropertyChanged(nameof(HeaderSourceToolTip));
        OnPropertyChanged(nameof(CanClearTrace));
        OnPropertyChanged(nameof(ClearTraceToolTip));
        OnPropertyChanged(nameof(SelectedTraceFilePath));
        OnPropertyChanged(nameof(SelectedTraceFileName));
        OnPropertyChanged(nameof(SelectedTraceFileSizeBytes));
        OnPropertyChanged(nameof(SelectedTraceFileSizeDisplay));
        OnPropertyChanged(nameof(SelectedTraceFileTooltip));
        OnPropertyChanged(nameof(IsLoadingTraceFile));
        OnPropertyChanged(nameof(IsTraceFileError));
        OnPropertyChanged(nameof(IsTraceFilePending));
        OnPropertyChanged(nameof(IsEmptyErrorState));
        OnPropertyChanged(nameof(TraceFileStatusText));
        OnPropertyChanged(nameof(TraceFileStatusToolTip));
        OnPropertyChanged(nameof(LiveCaptureStatusText));
        OnPropertyChanged(nameof(FooterStatusLabel));
        OnPropertyChanged(nameof(HasExportSource));
        OnPropertyChanged(nameof(CanExport));
        OnPropertyChanged(nameof(CanExportRawTrace));
        OnPropertyChanged(nameof(IsExportSourceIncomplete));
        OnPropertyChanged(nameof(ExportRawUnavailableReason));
        TraceFileStateChanged?.Invoke(this, EventArgs.Empty);
    }
}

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
using OracleTracer.Features.Shared;
using OracleTracer.Parsing;
using OracleTracer.Reading;

namespace OracleTracer.Features.TraceEvents;

public sealed class TraceEventsViewModel : ObservableObject, IDisposable
{
    private const string AllEventsOption = "All events";

    private readonly OfflineTraceFileLoader _loader;
    private readonly SynchronizationContext? _uiContext;
    private readonly ICollectionView _traceEventsView;
    private readonly object _gate = new();
    private readonly List<TraceEventRow> _pendingRows = new();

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
    private bool _disposed;

    private string _eventSearchText = string.Empty;
    private string _selectedEventKind = AllEventsOption;
    private TraceEventRow? _selectedEvent;

    private string? _selectedTraceFilePath;
    private string _selectedTraceFileName = string.Empty;
    private long? _selectedTraceFileSizeBytes;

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

    public TraceEventsViewModel()
        : this(null)
    {
    }

    public TraceEventsViewModel(ITraceFileSource? traceFileSource, int readBufferSize = OfflineTraceFileLoader.DefaultReadBufferSize)
    {
        _loader = new OfflineTraceFileLoader(traceFileSource, readBufferSize);
        _uiContext = SynchronizationContext.Current;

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

    public bool IsEmptyErrorState => IsTraceFileError && TraceEvents.Count == 0;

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

            return "Open a local .trc file offline with Open .trc (Ctrl+O) without connecting to Oracle.";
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

            version = ++_loadVersion;
            previousCts = _activeCancellation;
            cts = externalCancellation.CanBeCanceled
                ? CancellationTokenSource.CreateLinkedTokenSource(externalCancellation)
                : new CancellationTokenSource();
            _activeCancellation = cts;
            _pendingRows.Clear();
            _pendingProgress = null;
            _uiFlushScheduled = false;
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

        _selectedTraceFilePath = filePath;
        _selectedTraceFileName = fileName;
        _selectedTraceFileSizeBytes = null;

        ResetFiltersCore();
        TraceEvents.Clear();
        SelectedEvent = null;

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
            if (_disposed)
            {
                return false;
            }

            hadState = HasSelectedTraceFile || _isLoading || TraceEvents.Count > 0;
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

        _selectedTraceFilePath = null;
        _selectedTraceFileName = string.Empty;
        _selectedTraceFileSizeBytes = null;

        ResetFiltersCore();
        TraceEvents.Clear();
        SelectedEvent = null;

        NotifyTraceFileState();
        NotifyEventDerivedState();
        return true;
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
        OnPropertyChanged(nameof(FooterStatusLabel));
        TraceFileStateChanged?.Invoke(this, EventArgs.Empty);
    }
}

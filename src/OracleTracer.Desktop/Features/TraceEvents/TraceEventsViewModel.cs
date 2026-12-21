using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.ComponentModel;
using System.IO;
using System.Linq;
using System.Security;
using System.Windows.Data;
using OracleTracer.Features.Shared;

namespace OracleTracer.Features.TraceEvents;

public sealed class TraceEventsViewModel : ObservableObject
{
    private const string AllEventsOption = "All events";

    private readonly ICollectionView _traceEventsView;

    private string _eventSearchText = string.Empty;
    private string _selectedEventKind = AllEventsOption;
    private TraceEventRow? _selectedEvent;

    private string? _selectedTraceFilePath;
    private string _selectedTraceFileName = string.Empty;
    private long? _selectedTraceFileSizeBytes;

    public event EventHandler? SelectedEventChanged;
    public event EventHandler? DerivedStateChanged;
    public event EventHandler? TraceFileStateChanged;

    public TraceEventsViewModel()
    {
        EventKindFilters = new[] { AllEventsOption, "SQL", "WAIT", "ERROR" };
        TraceEvents = new ObservableCollection<TraceEventRow>();

        _traceEventsView = CollectionViewSource.GetDefaultView(TraceEvents);
        _traceEventsView.Filter = FilterTraceEvent;
    }

    public IReadOnlyList<string> EventKindFilters { get; }
    public ObservableCollection<TraceEventRow> TraceEvents { get; }
    public ICollectionView TraceEventsView => _traceEventsView;

    public bool CanFilterEvents => TraceEvents.Count > 0;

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
                SelectedEventChanged?.Invoke(this, EventArgs.Empty);
            }
        }
    }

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
                    ? " (" + ByteSizeFormatter.Format(SelectedTraceFileSizeBytes.Value) + ")"
                    : string.Empty;
                return "Selected offline" + sizeSuffix + " — trace parsing is not yet implemented. File contents have not been read.";
            }

            return "Select a local .trc file offline with Open .trc, or wait for live capture once database connectivity is implemented.";
        }
    }

    public bool HasSelectedTraceFile => !string.IsNullOrEmpty(_selectedTraceFileName);
    public string? SelectedTraceFilePath => _selectedTraceFilePath;
    public string SelectedTraceFileName => _selectedTraceFileName;
    public long? SelectedTraceFileSizeBytes => _selectedTraceFileSizeBytes;

    public string SelectedTraceFileTooltip => HasSelectedTraceFile
        ? (_selectedTraceFilePath ?? _selectedTraceFileName) + Environment.NewLine + "Selected offline — parser pending (contents not read)."
        : "No trace file selected.";

    public string SelectedTraceFileSizeDisplay => SelectedTraceFileSizeBytes.HasValue
        ? ByteSizeFormatter.Format(SelectedTraceFileSizeBytes.Value)
        : string.Empty;

    public bool SetSelectedTraceFile(string filePath)
    {
        if (string.IsNullOrWhiteSpace(filePath))
        {
            return false;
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

        // Offline selection only: do not read or parse the file contents.
        SelectedEvent = null;

        NotifyTraceFileState();
        NotifyEventDerivedState();
        return true;
    }

    public bool ClearSelectedTraceFile()
    {
        if (!HasSelectedTraceFile)
        {
            return false;
        }

        _selectedTraceFilePath = null;
        _selectedTraceFileName = string.Empty;
        _selectedTraceFileSizeBytes = null;

        SelectedEvent = null;

        NotifyTraceFileState();
        NotifyEventDerivedState();
        return true;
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

    private void NotifyEventDerivedState()
    {
        OnPropertyChanged(nameof(VisibleEventCount));
        OnPropertyChanged(nameof(HasVisibleEvents));
        OnPropertyChanged(nameof(CanFilterEvents));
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
        TraceFileStateChanged?.Invoke(this, EventArgs.Empty);
    }
}

using System;
using System.Globalization;
using OracleTracer.Features.Shared;

namespace OracleTracer.Features.EventDetails;

public sealed class EventDetailsViewModel : ObservableObject
{
    private TraceEventRow? _selectedEvent;
    private int _detailsTabIndex;
    private string _rawTraceText = string.Empty;
    private string _selectedTraceFileName = string.Empty;
    private long? _selectedTraceFileSizeBytes;

    public event EventHandler? RawTraceTextChanged;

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
        internal set
        {
            if (SetProperty(ref _rawTraceText, value))
            {
                OnPropertyChanged(nameof(HasRawTraceText));
                OnPropertyChanged(nameof(CanCopy));
                OnPropertyChanged(nameof(CopyToolTip));
                RawTraceTextChanged?.Invoke(this, EventArgs.Empty);
            }
        }
    }

    public bool HasRawTraceText => !string.IsNullOrEmpty(RawTraceText);

    public string RawTraceEmptyMessage => HasSelectedTraceFile
        ? "Selected file: " + _selectedTraceFileName + Environment.NewLine +
          "Raw trace display is not available yet because trace file parsing has not been implemented."
        : "No raw trace loaded.";

    public string DetailsOfflineNote => HasSelectedTraceFile
        ? "Selected file: " + _selectedTraceFileName +
          (_selectedTraceFileSizeBytes.HasValue ? " · " + ByteSizeFormatter.Format(_selectedTraceFileSizeBytes.Value) : string.Empty) +
          " (parser pending — contents not read)"
        : "Select a trace event once parsing or live tracing is implemented to inspect SQL, bind variables, metrics, and raw trace text.";

    public bool CanCopy => !string.IsNullOrEmpty(GetCopyText());

    public string CopyToolTip => CanCopy
        ? (DetailsTabIndex == 1 ? "Copy raw trace block to clipboard." : "Copy selected SQL or event text to clipboard.")
        : "Select a trace event with text to enable copying.";

    private bool HasSelectedTraceFile => !string.IsNullOrEmpty(_selectedTraceFileName);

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

    public void UpdateTraceFileState(string selectedTraceFileName, long? selectedTraceFileSizeBytes)
    {
        _selectedTraceFileName = selectedTraceFileName ?? string.Empty;
        _selectedTraceFileSizeBytes = selectedTraceFileSizeBytes;
        OnPropertyChanged(nameof(DetailsOfflineNote));
        OnPropertyChanged(nameof(RawTraceEmptyMessage));
    }

    public void ResetForTraceFileSelection(string selectedTraceFileName, long? selectedTraceFileSizeBytes)
    {
        RawTraceText = string.Empty;
        SelectedEvent = null;
        DetailsTabIndex = 0;
        UpdateTraceFileState(selectedTraceFileName, selectedTraceFileSizeBytes);
    }

    public void ResetForTraceFileCleared()
    {
        RawTraceText = string.Empty;
        SelectedEvent = null;
        UpdateTraceFileState(string.Empty, null);
    }
}

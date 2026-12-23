using System;
using System.Globalization;
using System.Text;
using OracleTracer.Features.Shared;
using OracleTracer.Tracing;

namespace OracleTracer.Features.EventDetails;

public sealed class EventDetailsViewModel : ObservableObject
{
    private TraceEventRow? _selectedEvent;
    private int _detailsTabIndex;
    private string _rawTraceText = string.Empty;
    private string _selectedTraceFileName = string.Empty;
    private long? _selectedTraceFileSizeBytes;
    private string _traceFileStatusText = string.Empty;
    private LiveTraceStreamSnapshot? _liveSnapshot;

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
                OnPropertyChanged(nameof(SelectedEventKind));
                OnPropertyChanged(nameof(SelectedEventIsTruncated));
                OnPropertyChanged(nameof(SelectedEventIsWaitEvent));
                OnPropertyChanged(nameof(SelectedEventIsErrorEvent));
                OnPropertyChanged(nameof(SelectedEventShowSqlSection));
                OnPropertyChanged(nameof(SelectedEventHasSqlText));
                OnPropertyChanged(nameof(SelectedEventShowRecordSection));
                OnPropertyChanged(nameof(SelectedEventShowBindsSection));
                OnPropertyChanged(nameof(SelectedEventHasBinds));
                OnPropertyChanged(nameof(SelectedEventBindHeading));
                OnPropertyChanged(nameof(SelectedEventSqlDisplay));
                OnPropertyChanged(nameof(SelectedEventWaitDisplay));
                OnPropertyChanged(nameof(SelectedEventErrorDisplay));
                OnPropertyChanged(nameof(SelectedEventRawBlock));
                OnPropertyChanged(nameof(SelectedEventBindRawBlock));
                OnPropertyChanged(nameof(SelectedEventSequenceDisplay));
                OnPropertyChanged(nameof(SelectedEventCursorIdDisplay));
                OnPropertyChanged(nameof(SelectedEventSqlIdDisplay));
                OnPropertyChanged(nameof(SelectedEventElapsedDisplay));
                OnPropertyChanged(nameof(SelectedEventCpuDisplay));
                OnPropertyChanged(nameof(SelectedEventRowsDisplay));
                OnPropertyChanged(nameof(SelectedEventRecordStateDisplay));
                OnPropertyChanged(nameof(CanCopy));
                OnPropertyChanged(nameof(CopyToolTip));
            }
        }
    }

    public bool HasSelectedEvent => SelectedEvent is not null;
    public string SelectedEventKind => SelectedEvent?.Kind ?? string.Empty;
    public bool SelectedEventIsTruncated => SelectedEvent?.IsTruncated ?? false;
    public bool SelectedEventIsWaitEvent => SelectedEvent?.IsWaitEvent ?? false;
    public bool SelectedEventIsErrorEvent => SelectedEvent?.IsErrorEvent ?? false;
    public bool SelectedEventHasSqlText => SelectedEvent?.HasSqlText ?? false;
    public bool SelectedEventShowSqlSection =>
        SelectedEvent is not null && (SelectedEvent.IsSqlEvent || SelectedEvent.HasSqlText);
    public bool SelectedEventShowRecordSection => SelectedEvent?.ShowRecordSection ?? false;
    public bool SelectedEventShowBindsSection => SelectedEvent?.ShowBindsSection ?? false;
    public bool SelectedEventHasBinds => SelectedEvent?.HasBindVariables ?? false;

    public string SelectedEventBindHeading => SelectedEventHasBinds
        ? "Bind variables (" + SelectedEvent!.BindVariables.Count.ToString(CultureInfo.InvariantCulture) + ")"
        : "Bind variables (0)";

    public string SelectedEventHeading => SelectedEvent is not null
        ? (SelectedEvent.IsSqlEvent
            ? "SQL statement #" + SelectedEvent.Number.ToString(CultureInfo.InvariantCulture)
            : "Event #" + SelectedEvent.Number.ToString(CultureInfo.InvariantCulture))
        : "No event selected";

    public string SelectedEventSqlDisplay => SelectedEvent?.SqlText ?? string.Empty;
    public string SelectedEventWaitDisplay => SelectedEvent?.WaitDisplay ?? "—";
    public string SelectedEventErrorDisplay => SelectedEvent?.ErrorDisplay ?? string.Empty;
    public string SelectedEventRawBlock => SelectedEvent?.RawBlock ?? string.Empty;
    public string SelectedEventBindRawBlock => SelectedEvent?.BindRawBlock ?? string.Empty;

    public string SelectedEventSequenceDisplay => SelectedEvent is not null
        ? "#" + SelectedEvent.Number.ToString(CultureInfo.InvariantCulture)
        : "—";

    public string SelectedEventCursorIdDisplay => SelectedEvent?.CursorIdDisplay ?? "—";
    public string SelectedEventSqlIdDisplay => SelectedEvent?.SqlIdDisplay ?? "—";
    public string SelectedEventElapsedDisplay => SelectedEvent?.ElapsedDetailDisplay ?? "—";
    public string SelectedEventCpuDisplay => SelectedEvent?.CpuDetailDisplay ?? "—";
    public string SelectedEventRowsDisplay => SelectedEvent?.RowsDisplay ?? "—";
    public string SelectedEventRecordStateDisplay => SelectedEvent?.RecordStateDisplay ?? "—";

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

    public string RawTraceEmptyMessage
    {
        get
        {
            if (!HasSelectedTraceFile && _liveSnapshot is not null)
            {
                return "Live capture: " + _liveSnapshot.SourceFileName +
                       " (" + _liveSnapshot.Target.DisplayLabel + ")" + Environment.NewLine +
                       _liveSnapshot.StatusText + Environment.NewLine +
                       "Select a trace event to inspect its raw record.";
            }

            if (!HasSelectedTraceFile)
            {
                return "No raw trace loaded.";
            }

            if (!string.IsNullOrEmpty(_traceFileStatusText))
            {
                return "Selected file: " + _selectedTraceFileName + Environment.NewLine +
                       _traceFileStatusText + Environment.NewLine +
                       "Select a trace event to inspect its raw record.";
            }

            return "Selected file: " + _selectedTraceFileName + Environment.NewLine +
                   "Select a trace event to inspect its raw record.";
        }
    }

    public string DetailsOfflineNote
    {
        get
        {
            if (!HasSelectedTraceFile && _liveSnapshot is not null)
            {
                return "Live capture (" + _liveSnapshot.StateLabel + "): " +
                       _liveSnapshot.SourceFileName + " · " +
                       _liveSnapshot.Target.DisplayLabel + " — " +
                       _liveSnapshot.StatusText;
            }

            if (!HasSelectedTraceFile)
            {
                return "Open a local .trc file offline with Open .trc (Ctrl+O), or start a live session trace, then select an event to inspect SQL, bind variables, waits, errors, metrics, and raw trace text.";
            }

            string sizeText = _selectedTraceFileSizeBytes.HasValue
                ? " · " + ByteSizeFormatter.Format(_selectedTraceFileSizeBytes.Value)
                : string.Empty;
            string statusText = !string.IsNullOrEmpty(_traceFileStatusText)
                ? " — " + _traceFileStatusText
                : string.Empty;
            return "File: " + _selectedTraceFileName + sizeText + statusText;
        }
    }

    public bool CanCopy => !string.IsNullOrEmpty(GetCopyText());

    public string CopyToolTip => CanCopy
        ? (DetailsTabIndex == 1
            ? "Copy selected text or raw trace record to clipboard."
            : "Copy selected text or event details to clipboard.")
        : "Select a trace event with text to enable copying.";

    private bool HasSelectedTraceFile => !string.IsNullOrEmpty(_selectedTraceFileName);

    public string GetCopyText()
    {
        if (SelectedEvent is null)
        {
            return string.Empty;
        }

        if (DetailsTabIndex == 1)
        {
            if (SelectedEvent.HasBindVariables && !string.IsNullOrEmpty(SelectedEvent.BindRawBlock))
            {
                return SelectedEvent.RawBlock + Environment.NewLine + Environment.NewLine + SelectedEvent.BindRawBlock;
            }

            return SelectedEvent.RawBlock ?? string.Empty;
        }

        var builder = new StringBuilder();
        if (SelectedEvent.IsWaitEvent)
        {
            builder.Append(SelectedEvent.WaitDisplay);
            if (SelectedEvent.HasSqlText)
            {
                builder.AppendLine();
                builder.Append(SelectedEvent.SqlText);
            }

            return builder.ToString();
        }

        if (SelectedEvent.IsErrorEvent)
        {
            builder.Append(SelectedEvent.ErrorDisplay);
            if (SelectedEvent.HasSqlText)
            {
                builder.AppendLine();
                builder.Append(SelectedEvent.SqlText);
            }

            return builder.ToString();
        }

        return SelectedEvent.Statement ?? string.Empty;
    }

    public void UpdateTraceFileState(
        string selectedTraceFileName,
        long? selectedTraceFileSizeBytes,
        string? traceFileStatusText = null)
    {
        _selectedTraceFileName = selectedTraceFileName ?? string.Empty;
        _selectedTraceFileSizeBytes = selectedTraceFileSizeBytes;
        _traceFileStatusText = traceFileStatusText ?? string.Empty;
        OnPropertyChanged(nameof(DetailsOfflineNote));
        OnPropertyChanged(nameof(RawTraceEmptyMessage));
    }

    public void UpdateLiveCaptureState(LiveTraceStreamSnapshot? snapshot)
    {
        _liveSnapshot = snapshot;
        OnPropertyChanged(nameof(DetailsOfflineNote));
        OnPropertyChanged(nameof(RawTraceEmptyMessage));
    }

    public void ResetForTraceFileSelection(string selectedTraceFileName, long? selectedTraceFileSizeBytes)
    {
        _liveSnapshot = null;
        RawTraceText = string.Empty;
        SelectedEvent = null;
        DetailsTabIndex = 0;
        UpdateTraceFileState(selectedTraceFileName, selectedTraceFileSizeBytes, string.Empty);
    }

    public void ResetForTraceFileCleared()
    {
        _liveSnapshot = null;
        RawTraceText = string.Empty;
        SelectedEvent = null;
        UpdateTraceFileState(string.Empty, null, string.Empty);
    }

    public void ResetForLiveCaptureSwitch(LiveTraceStreamSnapshot snapshot)
    {
        _liveSnapshot = snapshot;
        RawTraceText = string.Empty;
        SelectedEvent = null;
        DetailsTabIndex = 0;
        UpdateTraceFileState(string.Empty, null, string.Empty);
    }
}

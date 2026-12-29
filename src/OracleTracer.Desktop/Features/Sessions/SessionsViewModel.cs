using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Globalization;
using System.Linq;
using System.Windows.Data;
using OracleTracer.Connection;
using OracleTracer.Features.Shared;
using OracleTracer.Features.TraceControl;
using OracleTracer.Features.TracePaths;
using OracleTracer.Paths;
using OracleTracer.Sessions;

namespace OracleTracer.Features.Sessions;

public sealed class SessionsViewModel : ObservableObject
{
    private const string AllStatusesOption = "All statuses";

    private readonly ICollectionView _sessionsView;

    private bool _isConnected;
    private bool _isConnectionBusy;
    private bool _isDisconnecting;
    private bool _isRefreshing;
    private bool _hasLoadedOnce;
    private bool _isApplyingSessions;
    private DatabaseIdentity? _connectedIdentity;
    private string _errorMessage = string.Empty;

    private string _sessionSearchText = string.Empty;
    private string _selectedSessionStatus = AllStatusesOption;
    private SessionRow? _selectedSession;

    public event EventHandler? SelectedSessionChanged;

    public SessionsViewModel()
        : this(null, null)
    {
    }

    public SessionsViewModel(ITraceFileProbe? traceFileProbe)
        : this(traceFileProbe, null)
    {
    }

    public SessionsViewModel(
        ITraceFileProbe? traceFileProbe,
        TraceControlViewModel? traceControlPanel,
        ITracePathAccessStore? tracePathAccessStore = null)
    {
        TracePathPanel = new SessionTracePathViewModel(traceFileProbe, tracePathAccessStore);
        TraceControlPanel = traceControlPanel ?? new TraceControlViewModel();
        SessionStatusFilters = new[] { AllStatusesOption, "Active", "Inactive", "Killed", "Cached", "Sniped" };
        Sessions = new ObservableCollection<SessionRow>();

        _sessionsView = CollectionViewSource.GetDefaultView(Sessions);
        _sessionsView.Filter = FilterSession;
    }

    public SessionTracePathViewModel TracePathPanel { get; }
    public TraceControlViewModel TraceControlPanel { get; }
    public IReadOnlyList<string> SessionStatusFilters { get; }
    public ObservableCollection<SessionRow> Sessions { get; }
    public ICollectionView SessionsView => _sessionsView;

    public bool IsRefreshing => _isRefreshing;
    public bool HasError => !string.IsNullOrEmpty(_errorMessage);
    public string ErrorMessage => _errorMessage;

    public string HeaderStatusText => _isRefreshing
        ? "Refreshing…"
        : (HasError ? _errorMessage : string.Empty);

    public bool IsHeaderStatusError => !_isRefreshing && HasError;

    public bool IsEmptyErrorState =>
        !_isConnectionBusy && !_isDisconnecting && _isConnected && !_isRefreshing && HasError && Sessions.Count == 0;

    public bool CanFilterSessions =>
        _isConnected && !_isConnectionBusy && !_isDisconnecting && (Sessions.Count > 0 || HasActiveFilter);

    public string SessionSearchText
    {
        get => _sessionSearchText;
        set
        {
            if (SetProperty(ref _sessionSearchText, value ?? string.Empty))
            {
                _sessionsView.Refresh();
                ClearSelectionIfFilteredOut();
                NotifyDerivedState();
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
                ClearSelectionIfFilteredOut();
                NotifyDerivedState();
            }
        }
    }

    public SessionRow? SelectedSession
    {
        get => _selectedSession;
        set
        {
            if (_isApplyingSessions)
            {
                return;
            }

            SetSelectedSessionCore(value, notifyChanged: true);
        }
    }

    public int VisibleSessionCount => _sessionsView.Cast<object>().Count();
    public bool HasVisibleSessions => VisibleSessionCount > 0;

    public string SessionsEmptyTitle
    {
        get
        {
            if (_isConnectionBusy)
            {
                return "Connecting…";
            }

            if (_isDisconnecting)
            {
                return "Disconnecting…";
            }

            if (!_isConnected)
            {
                return "Disconnected";
            }

            if (Sessions.Count > 0)
            {
                return "No matching sessions";
            }

            if (_isRefreshing && !_hasLoadedOnce && !HasError)
            {
                return "Loading sessions…";
            }

            if (HasError)
            {
                return "Unable to load sessions";
            }

            return _hasLoadedOnce ? "No user sessions" : "Sessions not loaded";
        }
    }

    public string SessionsEmptyDescription
    {
        get
        {
            if (_isConnectionBusy)
            {
                return "Waiting for Oracle to accept the connection or report an error. Use Cancel to stop.";
            }

            if (_isDisconnecting)
            {
                return "Releasing the Oracle connection before returning to the disconnected state.";
            }

            if (!_isConnected)
            {
                return "Connect to an Oracle database, or open a local .trc file offline using Open .trc.";
            }

            if (Sessions.Count > 0)
            {
                return "Try adjusting or clearing your session search and status filter.";
            }

            if (_isRefreshing && !_hasLoadedOnce && !HasError)
            {
                return "Querying V$SESSION and V$PROCESS on the connected instance.";
            }

            if (HasError)
            {
                return _errorMessage;
            }

            return _hasLoadedOnce
                ? "The query returned no user sessions on the connected instance. Use Refresh to check again."
                : "Use Refresh to query V$SESSION and V$PROCESS on the connected instance.";
        }
    }

    private bool HasActiveFilter =>
        !string.IsNullOrWhiteSpace(_sessionSearchText) ||
        !string.Equals(_selectedSessionStatus, AllStatusesOption, StringComparison.OrdinalIgnoreCase);

    public void UpdateConnectionState(
        bool isConnected,
        bool isConnectionBusy,
        bool isDisconnecting,
        DatabaseIdentity? connectedIdentity = null,
        TracePathConnectionEndpoint? connectionEndpoint = null)
    {
        _isConnected = isConnected;
        _isConnectionBusy = isConnectionBusy;
        _isDisconnecting = isDisconnecting;

        if (!isConnected || isDisconnecting || isConnectionBusy)
        {
            ClearSessionsAndState();
            TracePathPanel.SetConnectionEndpoint(null);
        }
        else
        {
            bool identityChanged =
                _connectedIdentity is not null &&
                connectedIdentity is not null &&
                (!string.Equals(_connectedIdentity.DatabaseName, connectedIdentity.DatabaseName, StringComparison.OrdinalIgnoreCase) ||
                 !string.Equals(_connectedIdentity.InstanceName, connectedIdentity.InstanceName, StringComparison.OrdinalIgnoreCase));

            bool endpointChanged =
                connectionEndpoint is not null &&
                !Equals(TracePathPanel.ActiveEndpoint, connectionEndpoint);

            if (identityChanged || endpointChanged)
            {
                ClearSessionsAndState();
            }

            if (connectionEndpoint is not null)
            {
                TracePathPanel.SetConnectionEndpoint(connectionEndpoint);
            }
            else if (identityChanged)
            {
                TracePathPanel.SetConnectionEndpoint(null);
            }

            if (connectedIdentity is not null)
            {
                _connectedIdentity = connectedIdentity;
            }
        }

        NotifyDerivedState();
    }

    public void SetRefreshing(bool isRefreshing)
    {
        if (SetProperty(ref _isRefreshing, isRefreshing))
        {
            NotifyDerivedState();
        }
    }

    public void SetError(string safeMessage)
    {
        _errorMessage = string.IsNullOrWhiteSpace(safeMessage)
            ? "Could not load Oracle sessions. Check database privileges and connection state, then try refreshing."
            : safeMessage.Trim();
        OnPropertyChanged(nameof(ErrorMessage));
        OnPropertyChanged(nameof(HasError));
        NotifyDerivedState();
    }

    public void ApplySessions(DatabaseIdentity identity, IReadOnlyList<OracleSessionInfo>? sessions)
    {
        if (identity is null)
        {
            throw new ArgumentNullException(nameof(identity));
        }

        IReadOnlyList<OracleSessionInfo> items = sessions ?? Array.Empty<OracleSessionInfo>();

        // Capture the latest user selection at refresh completion, keyed by instance + SID + serial#.
        SessionSelectionKey? targetKey = _selectedSession?.SelectionKey;
        bool hadSelection = _selectedSession is not null;

        _connectedIdentity = identity;
        _hasLoadedOnce = true;
        _errorMessage = string.Empty;

        SessionRow? matchedRow = null;

        _isApplyingSessions = true;
        try
        {
            Sessions.Clear();
            foreach (OracleSessionInfo info in items)
            {
                if (info is null)
                {
                    continue;
                }

                var row = SessionRow.FromOracleSession(identity, info);
                Sessions.Add(row);

                if (targetKey is not null && row.SelectionKey.Equals(targetKey))
                {
                    matchedRow = row;
                }
            }

            _sessionsView.Refresh();
        }
        finally
        {
            _isApplyingSessions = false;
        }

        SessionRow? restored = matchedRow is not null && FilterSession(matchedRow)
            ? matchedRow
            : null;
        SetSelectedSessionCore(restored, notifyChanged: restored is not null || hadSelection);

        OnPropertyChanged(nameof(ErrorMessage));
        OnPropertyChanged(nameof(HasError));
        NotifyDerivedState();
    }

    public bool ApplyAuthoritativeSqlTrace(SessionSelectionKey targetKey, string sqlTrace)
    {
        if (targetKey is null || string.IsNullOrWhiteSpace(sqlTrace))
        {
            return false;
        }

        bool updated = false;
        for (int i = 0; i < Sessions.Count; i++)
        {
            SessionRow row = Sessions[i];
            if (row is not null && row.SelectionKey.Equals(targetKey))
            {
                if (row.ApplyAuthoritativeSqlTrace(sqlTrace))
                {
                    updated = true;
                }
            }
        }

        return updated;
    }

    public void ClearForDisconnect()
    {
        ClearSessionsAndState();
        NotifyDerivedState();
    }

    private void ClearSessionsAndState()
    {
        _isRefreshing = false;
        _hasLoadedOnce = false;
        _connectedIdentity = null;
        _errorMessage = string.Empty;

        bool hadSelection = _selectedSession is not null;

        _isApplyingSessions = true;
        try
        {
            Sessions.Clear();
            _sessionsView.Refresh();
        }
        finally
        {
            _isApplyingSessions = false;
        }

        SetSelectedSessionCore(null, notifyChanged: hadSelection);
        TracePathPanel.Clear();
        OnPropertyChanged(nameof(IsRefreshing));
        OnPropertyChanged(nameof(ErrorMessage));
        OnPropertyChanged(nameof(HasError));
    }

    private void ClearSelectionIfFilteredOut()
    {
        if (_selectedSession is not null && !FilterSession(_selectedSession))
        {
            SetSelectedSessionCore(null, notifyChanged: true);
        }
    }

    private void SetSelectedSessionCore(SessionRow? value, bool notifyChanged)
    {
        bool changed = !ReferenceEquals(_selectedSession, value);
        _selectedSession = value;
        if (changed)
        {
            if (value is null)
            {
                TracePathPanel.Clear();
            }
            else
            {
                _ = TracePathPanel.UpdateSelectedSessionAsync(value);
            }

            OnPropertyChanged(nameof(SelectedSession));
            if (notifyChanged)
            {
                SelectedSessionChanged?.Invoke(this, EventArgs.Empty);
            }
        }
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
               || ContainsIgnoreCase(row.Module, query)
               || ContainsIgnoreCase(row.Status, query)
               || ContainsIgnoreCase(row.SqlId, query)
               || ContainsIgnoreCase(row.SqlTrace, query)
               || ContainsIgnoreCase(row.TraceFile, query);
    }

    private static bool ContainsIgnoreCase(string? source, string value)
    {
        if (string.IsNullOrEmpty(source))
        {
            return false;
        }

        return source!.IndexOf(value, StringComparison.OrdinalIgnoreCase) >= 0;
    }

    private void NotifyDerivedState()
    {
        OnPropertyChanged(nameof(VisibleSessionCount));
        OnPropertyChanged(nameof(HasVisibleSessions));
        OnPropertyChanged(nameof(SessionsEmptyTitle));
        OnPropertyChanged(nameof(SessionsEmptyDescription));
        OnPropertyChanged(nameof(HeaderStatusText));
        OnPropertyChanged(nameof(IsHeaderStatusError));
        OnPropertyChanged(nameof(IsEmptyErrorState));
        OnPropertyChanged(nameof(CanFilterSessions));
    }
}

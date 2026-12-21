using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Globalization;
using System.Linq;
using System.Windows.Data;
using OracleTracer.Features.Shared;

namespace OracleTracer.Features.Sessions;

public sealed class SessionsViewModel : ObservableObject
{
    private const string AllStatusesOption = "All statuses";

    private readonly ICollectionView _sessionsView;

    private bool _isConnected;
    private bool _isConnectionBusy;
    private bool _isDisconnecting;

    private string _sessionSearchText = string.Empty;
    private string _selectedSessionStatus = AllStatusesOption;
    private SessionRow? _selectedSession;

    public event EventHandler? SelectedSessionChanged;

    public SessionsViewModel()
    {
        SessionStatusFilters = new[] { AllStatusesOption, "Active", "Inactive", "Blocked" };
        Sessions = new ObservableCollection<SessionRow>();

        _sessionsView = CollectionViewSource.GetDefaultView(Sessions);
        _sessionsView.Filter = FilterSession;
    }

    public IReadOnlyList<string> SessionStatusFilters { get; }
    public ObservableCollection<SessionRow> Sessions { get; }
    public ICollectionView SessionsView => _sessionsView;

    public bool CanFilterSessions => false;

    public string SessionSearchText
    {
        get => _sessionSearchText;
        set
        {
            if (SetProperty(ref _sessionSearchText, value ?? string.Empty))
            {
                _sessionsView.Refresh();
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
                NotifyDerivedState();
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
                SelectedSessionChanged?.Invoke(this, EventArgs.Empty);
            }
        }
    }

    public int VisibleSessionCount => _sessionsView.Cast<object>().Count();
    public bool HasVisibleSessions => VisibleSessionCount > 0;

    public string SessionsEmptyTitle => _isConnectionBusy
        ? "Connecting…"
        : (_isDisconnecting
            ? "Disconnecting…"
            : (_isConnected ? "Sessions not loaded" : "Disconnected"));

    public string SessionsEmptyDescription => _isConnectionBusy
        ? "Waiting for Oracle to accept the connection or report an error. Use Cancel to stop."
        : (_isDisconnecting
            ? "Releasing the Oracle connection before returning to the disconnected state."
            : (_isConnected
                ? "The database connection is active. Session listing is not yet implemented."
                : "Connect to an Oracle 11g R2 database, or select a local .trc file offline using Open .trc."));

    public void UpdateConnectionState(bool isConnected, bool isConnectionBusy, bool isDisconnecting)
    {
        _isConnected = isConnected;
        _isConnectionBusy = isConnectionBusy;
        _isDisconnecting = isDisconnecting;

        OnPropertyChanged(nameof(CanFilterSessions));
        OnPropertyChanged(nameof(SessionsEmptyTitle));
        OnPropertyChanged(nameof(SessionsEmptyDescription));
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
        OnPropertyChanged(nameof(CanFilterSessions));
    }
}

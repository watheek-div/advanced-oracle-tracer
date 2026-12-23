using System;
using System.Threading;
using OracleTracer.Features.Shared;
using OracleTracer.Tracing;

namespace OracleTracer.Features.TraceControl;

public sealed class TraceControlViewModel : ObservableObject
{
    private readonly SynchronizationContext? _uiContext;
    private TraceControlStateSnapshot _snapshot = TraceControlStateSnapshot.Idle();

    public TraceControlViewModel(SynchronizationContext? uiContext = null)
    {
        _uiContext = uiContext;
    }

    public TraceControlStateSnapshot Snapshot => _snapshot;
    public TraceControlPhase Phase => _snapshot.Phase;
    public string StatusText => _snapshot.StatusText;
    public string? StatusToolTip => string.IsNullOrEmpty(_snapshot.StatusText) ? null : _snapshot.StatusText;
    public string RecoveryGuidance => _snapshot.RecoveryGuidance ?? string.Empty;
    public bool HasRecoveryGuidance => !string.IsNullOrEmpty(_snapshot.RecoveryGuidance);
    public bool IsStatusError => _snapshot.IsError;
    public bool IsStatusPending => _snapshot.IsPending;
    public bool IsStatusActive => _snapshot.Phase == TraceControlPhase.Tracing;
    public bool CanCheckStatus => _snapshot.CanCheckStatus;
    public bool CanClearWarning => _snapshot.CanClearWarning;

    public string CheckStatusToolTip => CanCheckStatus
        ? "Re-query V$SESSION.SQL_TRACE on the pinned connection for this session."
        : "Status check is available only while connected to the pinned session's connection.";

    public string ClearWarningToolTip => CanClearWarning
        ? "Dismiss this unconfirmed trace warning after verifying session state."
        : "No unconfirmed trace warning to dismiss.";

    public void ApplySnapshot(TraceControlStateSnapshot snapshot, bool marshalToUi = true)
    {
        if (snapshot is null)
        {
            return;
        }

        if (marshalToUi && _uiContext is not null && SynchronizationContext.Current != _uiContext)
        {
            _uiContext.Post(
                static state =>
                {
                    var tuple = (Tuple<TraceControlViewModel, TraceControlStateSnapshot>)state!;
                    tuple.Item1.ApplySnapshotCore(tuple.Item2);
                },
                Tuple.Create(this, snapshot));
            return;
        }

        ApplySnapshotCore(snapshot);
    }

    private void ApplySnapshotCore(TraceControlStateSnapshot snapshot)
    {
        _snapshot = snapshot;
        OnPropertyChanged(nameof(Snapshot));
        OnPropertyChanged(nameof(Phase));
        OnPropertyChanged(nameof(StatusText));
        OnPropertyChanged(nameof(StatusToolTip));
        OnPropertyChanged(nameof(RecoveryGuidance));
        OnPropertyChanged(nameof(HasRecoveryGuidance));
        OnPropertyChanged(nameof(IsStatusError));
        OnPropertyChanged(nameof(IsStatusPending));
        OnPropertyChanged(nameof(IsStatusActive));
        OnPropertyChanged(nameof(CanCheckStatus));
        OnPropertyChanged(nameof(CanClearWarning));
        OnPropertyChanged(nameof(CheckStatusToolTip));
        OnPropertyChanged(nameof(ClearWarningToolTip));
    }
}

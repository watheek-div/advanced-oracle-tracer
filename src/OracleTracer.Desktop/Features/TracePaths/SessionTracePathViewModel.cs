using System;
using System.Threading;
using System.Threading.Tasks;
using OracleTracer.Features.Shared;
using OracleTracer.Paths;
using OracleTracer.Sessions;

namespace OracleTracer.Features.TracePaths;

public sealed class SessionTracePathViewModel : ObservableObject, IDisposable
{
    private const string DefaultLoadWarning =
        "Could not read the saved direct local access setting. Direct local access is off until you enable it again.";

    private const string DefaultSaveWarning =
        "Could not save the direct local access setting. This change applies only for this session and may not persist after restart.";

    private readonly TracePathResolver _resolver;
    private readonly ITracePathLocalAccessStore _localAccessStore;
    private readonly object _gate = new();

    private TracePathAccessPolicy _policy = TracePathAccessPolicy.Disabled;
    private SessionRow? _currentSession;
    private TracePathResolutionResult _result = TracePathResolutionResult.NoSessionSelected();
    private CancellationTokenSource? _activeCancellation;
    private Task<TracePathResolutionResult> _lastResolutionTask =
        Task.FromResult(TracePathResolutionResult.NoSessionSelected());
    private Task<TracePathResolutionResult> _lastPreferenceChangeTask =
        Task.FromResult(TracePathResolutionResult.NoSessionSelected());
    private long _requestVersion;
    private bool _isResolving;
    private string _pendingOriginalPath = string.Empty;
    private TraceServerMode _pendingServerMode = TraceServerMode.Unknown;
    private string _accessPreferenceWarning = string.Empty;
    private bool _disposed;

    public event EventHandler? ResolutionCompleted;
    public event EventHandler? PolicyChanged;

    public SessionTracePathViewModel(
        ITraceFileProbe? traceFileProbe = null,
        ITracePathLocalAccessStore? localAccessStore = null)
    {
        _resolver = new TracePathResolver(traceFileProbe);
        _localAccessStore = localAccessStore ?? new InMemoryTracePathLocalAccessStore();

        bool loaded;
        bool savedAllowDirectLocalAccess = false;
        string? loadWarning = null;
        try
        {
            loaded = _localAccessStore.TryLoad(out savedAllowDirectLocalAccess, out loadWarning);
        }
        catch (Exception)
        {
            loaded = false;
        }

        if (loaded)
        {
            _policy = new TracePathAccessPolicy(savedAllowDirectLocalAccess, mappings: null);
        }
        else
        {
            _policy = TracePathAccessPolicy.Disabled;
            _accessPreferenceWarning = string.IsNullOrWhiteSpace(loadWarning)
                ? DefaultLoadWarning
                : loadWarning!.Trim();
        }
    }

    public TracePathAccessPolicy Policy
    {
        get
        {
            lock (_gate)
            {
                return _policy;
            }
        }
    }

    public bool AllowDirectLocalAccess
    {
        get
        {
            lock (_gate)
            {
                return _policy.AllowDirectLocalAccess;
            }
        }
        set
        {
            bool current;
            lock (_gate)
            {
                if (_disposed)
                {
                    return;
                }

                current = _policy.AllowDirectLocalAccess;
            }

            if (current == value)
            {
                return;
            }

            _ = SetDirectLocalAccessAsync(value);
        }
    }

    public Task<TracePathResolutionResult> LastPreferenceChangeTask =>
        Volatile.Read(ref _lastPreferenceChangeTask);

    public string AccessPreferenceWarning
    {
        get
        {
            lock (_gate)
            {
                return _accessPreferenceWarning;
            }
        }
    }

    public bool HasAccessPreferenceWarning => !string.IsNullOrEmpty(AccessPreferenceWarning);

    public string? AccessPreferenceWarningToolTip => HasAccessPreferenceWarning ? AccessPreferenceWarning : null;

    public TracePathResolutionResult CurrentResult
    {
        get
        {
            lock (_gate)
            {
                return _result;
            }
        }
    }

    public bool IsResolving
    {
        get
        {
            lock (_gate)
            {
                return _isResolving;
            }
        }
    }

    public Task<TracePathResolutionResult> LastResolutionTask => Volatile.Read(ref _lastResolutionTask);

    public string OriginalPath
    {
        get
        {
            lock (_gate)
            {
                return _isResolving ? _pendingOriginalPath : _result.OriginalPath;
            }
        }
    }

    public bool HasOriginalPath => !string.IsNullOrEmpty(OriginalPath);

    public string OriginalPathDisplay => HasOriginalPath ? OriginalPath : "—";

    public string? OriginalPathToolTip => HasOriginalPath ? OriginalPath : null;

    public string ServerModeDisplay
    {
        get
        {
            lock (_gate)
            {
                if (_currentSession is null)
                {
                    return string.Empty;
                }

                TraceServerMode mode = _isResolving ? _pendingServerMode : _result.ServerMode;
                return mode.ToString();
            }
        }
    }

    public string? ResolvedPath
    {
        get
        {
            lock (_gate)
            {
                return _isResolving ? null : _result.ResolvedPath;
            }
        }
    }

    public string StatusText
    {
        get
        {
            bool isResolving;
            bool hasSession;
            TraceServerMode pendingMode;
            TracePathResolutionResult result;
            lock (_gate)
            {
                isResolving = _isResolving;
                hasSession = _currentSession is not null;
                pendingMode = _pendingServerMode;
                result = _result;
            }

            if (!hasSession && !isResolving)
            {
                return result.Message;
            }

            if (isResolving)
            {
                return "Server: " + pendingMode + " · Checking trace file path (read-only)…";
            }

            if (result.Status == TracePathResolutionStatus.Resolved)
            {
                string accessLabel = result.UsedDirectAccess ? "Direct" : "Mapped";
                string sizeSuffix = result.FileSizeBytes.HasValue
                    ? " (" + ByteSizeFormatter.Format(result.FileSizeBytes.Value) + ")"
                    : string.Empty;
                return "Server: " + result.ServerMode +
                       " · Resolved (" + accessLabel + "): " +
                       (result.ResolvedPath ?? string.Empty) +
                       sizeSuffix;
            }

            string targetSuffix = !string.IsNullOrEmpty(result.ResolvedPath)
                ? " Target: " + result.ResolvedPath
                : string.Empty;
            return "Server: " + result.ServerMode + " · " + result.Message + targetSuffix;
        }
    }

    public string? StatusToolTip
    {
        get
        {
            string text = StatusText;
            return string.IsNullOrEmpty(text) ? null : text;
        }
    }

    public bool IsStatusResolved
    {
        get
        {
            lock (_gate)
            {
                return !_isResolving && _result.IsAccessible;
            }
        }
    }

    public bool IsStatusError
    {
        get
        {
            lock (_gate)
            {
                if (_isResolving)
                {
                    return false;
                }

                return _result.Status == TracePathResolutionStatus.InvalidSourcePath ||
                       _result.Status == TracePathResolutionStatus.UntrustedUncRejected ||
                       _result.Status == TracePathResolutionStatus.AmbiguousMapping ||
                       _result.Status == TracePathResolutionStatus.PathBoundaryViolation ||
                       _result.Status == TracePathResolutionStatus.AccessDenied ||
                       _result.Status == TracePathResolutionStatus.Unavailable;
            }
        }
    }

    public bool IsStatusPending
    {
        get
        {
            lock (_gate)
            {
                if (_isResolving)
                {
                    return false;
                }

                return _result.Status == TracePathResolutionStatus.ServerModeUnknown ||
                       _result.Status == TracePathResolutionStatus.NonDedicatedSession ||
                       _result.Status == TracePathResolutionStatus.MissingProcessTracePath ||
                       _result.Status == TracePathResolutionStatus.NotConfigured ||
                       _result.Status == TracePathResolutionStatus.MappingRequired ||
                       _result.Status == TracePathResolutionStatus.NotYetCreated ||
                       _result.Status == TracePathResolutionStatus.Missing ||
                       _result.Status == TracePathResolutionStatus.Canceled;
            }
        }
    }

    public bool CanCopyOriginalPath => HasOriginalPath;

    public bool CanRetry
    {
        get
        {
            lock (_gate)
            {
                return !_disposed && !_isResolving && _currentSession is not null && _result.CanRetry;
            }
        }
    }

    public string RetryToolTip
    {
        get
        {
            if (IsResolving)
            {
                return "Trace file check is currently in progress.";
            }

            return CanRetry
                ? "Re-check the resolved trace file path (read-only)."
                : "Retry is available after a path resolves to a local or mapped file.";
        }
    }

    public string CopyPathToolTip => HasOriginalPath
        ? "Copy the original V$PROCESS.TRACEFILE path to the clipboard."
        : "No original trace file path is available for the selected session.";

    public Task<TracePathResolutionResult> UpdateSelectedSessionAsync(
        SessionRow? session,
        CancellationToken externalCancellation = default)
    {
        if (session is null)
        {
            Clear();
            return LastResolutionTask;
        }

        TracePathAccessPolicy policySnapshot;
        lock (_gate)
        {
            if (_disposed)
            {
                return Task.FromResult(TracePathResolutionResult.Canceled(
                    TracePathValidator.ClassifyServerMode(session.Server),
                    session.TraceFile ?? string.Empty,
                    null,
                    null,
                    false));
            }

            if (IsSameSessionTraceIdentity(_currentSession, session))
            {
                return _lastResolutionTask;
            }

            policySnapshot = _policy;
        }

        return StartResolution(session, policySnapshot, externalCancellation);
    }

    public Task<TracePathResolutionResult> RetryAsync(CancellationToken externalCancellation = default)
    {
        SessionRow? sessionSnapshot;
        TracePathAccessPolicy policySnapshot;
        lock (_gate)
        {
            if (_disposed)
            {
                return Task.FromResult(TracePathResolutionResult.NoSessionSelected());
            }

            sessionSnapshot = _currentSession;
            policySnapshot = _policy;
        }

        if (sessionSnapshot is null)
        {
            return Task.FromResult(TracePathResolutionResult.NoSessionSelected());
        }

        return StartResolution(sessionSnapshot, policySnapshot, externalCancellation);
    }

    public Task<TracePathResolutionResult> SetDirectLocalAccessAsync(
        bool allowDirectLocalAccess,
        CancellationToken externalCancellation = default)
    {
        TracePathAccessPolicy policySnapshot;
        lock (_gate)
        {
            if (_disposed)
            {
                return Task.FromResult(TracePathResolutionResult.NoSessionSelected());
            }

            policySnapshot = new TracePathAccessPolicy(allowDirectLocalAccess, _policy.Mappings);
        }

        Task<TracePathResolutionResult> task = ApplyPolicyAsync(policySnapshot, externalCancellation);
        Volatile.Write(ref _lastPreferenceChangeTask, task);
        return task;
    }

    public Task<TracePathResolutionResult> ApplyPolicyAsync(
        TracePathAccessPolicy? policy,
        CancellationToken externalCancellation = default)
    {
        SessionRow? sessionSnapshot;
        TracePathAccessPolicy effectivePolicy = policy ?? TracePathAccessPolicy.Disabled;
        lock (_gate)
        {
            if (_disposed)
            {
                return Task.FromResult(TracePathResolutionResult.NoSessionSelected());
            }

            _policy = effectivePolicy;
            sessionSnapshot = _currentSession;
        }

        bool saved = TrySavePreference(effectivePolicy.AllowDirectLocalAccess, out string preferenceWarning);
        lock (_gate)
        {
            if (_disposed)
            {
                return Task.FromResult(TracePathResolutionResult.NoSessionSelected());
            }

            _accessPreferenceWarning = saved ? string.Empty : preferenceWarning;
        }

        OnPropertyChanged(nameof(Policy));
        OnPropertyChanged(nameof(AllowDirectLocalAccess));
        OnPropertyChanged(nameof(AccessPreferenceWarning));
        OnPropertyChanged(nameof(HasAccessPreferenceWarning));
        OnPropertyChanged(nameof(AccessPreferenceWarningToolTip));
        PolicyChanged?.Invoke(this, EventArgs.Empty);

        if (sessionSnapshot is null)
        {
            return Task.FromResult(TracePathResolutionResult.NoSessionSelected());
        }

        return StartResolution(sessionSnapshot, effectivePolicy, externalCancellation);
    }

    private bool TrySavePreference(bool allowDirectLocalAccess, out string warning)
    {
        string? storeWarning = null;
        try
        {
            if (_localAccessStore.TrySave(allowDirectLocalAccess, out storeWarning) &&
                string.IsNullOrWhiteSpace(storeWarning))
            {
                warning = string.Empty;
                return true;
            }
        }
        catch (Exception)
        {
            storeWarning = null;
        }

        warning = string.IsNullOrWhiteSpace(storeWarning)
            ? DefaultSaveWarning
            : storeWarning!.Trim();
        return false;
    }

    public void Clear()
    {
        CancellationTokenSource? previousCts;
        bool changed;
        TracePathResolutionResult cleared = TracePathResolutionResult.NoSessionSelected();

        lock (_gate)
        {
            previousCts = _activeCancellation;
            _activeCancellation = null;
            _requestVersion++;
            changed = _isResolving ||
                      _currentSession is not null ||
                      _result.Status != TracePathResolutionStatus.NoSessionSelected;
            _isResolving = false;
            _currentSession = null;
            _pendingOriginalPath = string.Empty;
            _pendingServerMode = TraceServerMode.Unknown;
            _result = cleared;
            Volatile.Write(ref _lastResolutionTask, Task.FromResult(cleared));
        }

        SafeCancel(previousCts);

        if (changed)
        {
            NotifyStateChanged();
        }
    }

    public void CancelActive()
    {
        CancellationTokenSource? active;
        lock (_gate)
        {
            active = _activeCancellation;
        }

        SafeCancel(active);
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
            _requestVersion++;
            _isResolving = false;
            _currentSession = null;
            previousCts = _activeCancellation;
            _activeCancellation = null;
        }

        SafeCancel(previousCts);
    }

    private Task<TracePathResolutionResult> StartResolution(
        SessionRow session,
        TracePathAccessPolicy policy,
        CancellationToken externalCancellation)
    {
        long version;
        CancellationTokenSource? previousCts;
        CancellationTokenSource cts;
        OracleSessionInfo sessionInfo = ToOracleSessionInfo(session);
        TraceServerMode serverMode = TracePathValidator.ClassifyServerMode(sessionInfo.Server);

        lock (_gate)
        {
            if (_disposed)
            {
                return Task.FromResult(TracePathResolutionResult.Canceled(
                    serverMode,
                    sessionInfo.TraceFile,
                    null,
                    null,
                    false));
            }

            version = ++_requestVersion;
            previousCts = _activeCancellation;
            cts = externalCancellation.CanBeCanceled
                ? CancellationTokenSource.CreateLinkedTokenSource(externalCancellation)
                : new CancellationTokenSource();
            _activeCancellation = cts;
            _currentSession = session;
        }

        SafeCancel(previousCts);

        Task<TracePathResolutionResult> resolveTask;
        try
        {
            resolveTask = _resolver.ResolveAsync(sessionInfo, policy, cts.Token);
        }
        catch
        {
            resolveTask = Task.FromResult(TracePathResolutionResult.FromProbe(
                serverMode,
                sessionInfo.TraceFile,
                string.Empty,
                null,
                false,
                TraceFileProbeResult.Unavailable("Could not start trace file check. Try Retry again.")));
        }

        if (resolveTask.IsCompleted)
        {
            TracePathResolutionResult immediate = SafeExtractResult(resolveTask, serverMode, sessionInfo.TraceFile);
            bool applied = TryApplyResult(version, cts, immediate);
            cts.Dispose();
            Task<TracePathResolutionResult> completedTask = Task.FromResult(
                applied
                    ? immediate
                    : TracePathResolutionResult.Canceled(serverMode, sessionInfo.TraceFile, null, null, false));
            Volatile.Write(ref _lastResolutionTask, completedTask);
            if (applied)
            {
                NotifyStateChanged();
                ResolutionCompleted?.Invoke(this, EventArgs.Empty);
            }

            return completedTask;
        }

        bool markedPending = false;
        lock (_gate)
        {
            if (!_disposed && version == _requestVersion)
            {
                _isResolving = true;
                _pendingOriginalPath = sessionInfo.TraceFile;
                _pendingServerMode = serverMode;
                markedPending = true;
            }
        }

        if (markedPending)
        {
            NotifyStateChanged();
        }

        Task<TracePathResolutionResult> tracked = CompleteResolutionAsync(
            version,
            cts,
            resolveTask,
            serverMode,
            sessionInfo.TraceFile);
        Volatile.Write(ref _lastResolutionTask, tracked);
        return tracked;
    }

    private async Task<TracePathResolutionResult> CompleteResolutionAsync(
        long version,
        CancellationTokenSource cts,
        Task<TracePathResolutionResult> resolveTask,
        TraceServerMode serverMode,
        string originalPath)
    {
        TracePathResolutionResult result;
        try
        {
            result = await resolveTask;
        }
        catch
        {
            result = TracePathResolutionResult.Canceled(serverMode, originalPath, null, null, false);
        }
        finally
        {
            cts.Dispose();
        }

        bool applied = TryApplyResult(version, cts, result);
        if (!applied)
        {
            return TracePathResolutionResult.Canceled(serverMode, originalPath, null, null, false);
        }

        NotifyStateChanged();
        ResolutionCompleted?.Invoke(this, EventArgs.Empty);
        return result;
    }

    private bool TryApplyResult(
        long version,
        CancellationTokenSource cts,
        TracePathResolutionResult result)
    {
        lock (_gate)
        {
            if (ReferenceEquals(_activeCancellation, cts))
            {
                _activeCancellation = null;
            }

            if (_disposed || version != _requestVersion)
            {
                return false;
            }

            _isResolving = false;
            _result = result;
            _pendingOriginalPath = result.OriginalPath;
            _pendingServerMode = result.ServerMode;
            return true;
        }
    }

    private static TracePathResolutionResult SafeExtractResult(
        Task<TracePathResolutionResult> completedTask,
        TraceServerMode serverMode,
        string originalPath)
    {
        try
        {
            return completedTask.GetAwaiter().GetResult();
        }
        catch
        {
            return TracePathResolutionResult.Canceled(serverMode, originalPath, null, null, false);
        }
    }

    private static OracleSessionInfo ToOracleSessionInfo(SessionRow session) =>
        new(
            session.Sid,
            session.SerialNumber,
            session.Username,
            session.Machine,
            session.Program,
            session.Status,
            session.SqlId,
            session.SqlTrace,
            session.TraceFile,
            session.Server);

    private static bool IsSameSessionTraceIdentity(SessionRow? current, SessionRow candidate) =>
        current is not null &&
        current.SelectionKey.Equals(candidate.SelectionKey) &&
        string.Equals(current.Server, candidate.Server, StringComparison.Ordinal) &&
        string.Equals(current.TraceFile, candidate.TraceFile, StringComparison.Ordinal);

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

    private void NotifyStateChanged()
    {
        OnPropertyChanged(nameof(CurrentResult));
        OnPropertyChanged(nameof(IsResolving));
        OnPropertyChanged(nameof(OriginalPath));
        OnPropertyChanged(nameof(HasOriginalPath));
        OnPropertyChanged(nameof(OriginalPathDisplay));
        OnPropertyChanged(nameof(OriginalPathToolTip));
        OnPropertyChanged(nameof(ServerModeDisplay));
        OnPropertyChanged(nameof(ResolvedPath));
        OnPropertyChanged(nameof(StatusText));
        OnPropertyChanged(nameof(StatusToolTip));
        OnPropertyChanged(nameof(IsStatusResolved));
        OnPropertyChanged(nameof(IsStatusError));
        OnPropertyChanged(nameof(IsStatusPending));
        OnPropertyChanged(nameof(CanCopyOriginalPath));
        OnPropertyChanged(nameof(CanRetry));
        OnPropertyChanged(nameof(RetryToolTip));
        OnPropertyChanged(nameof(CopyPathToolTip));
    }
}

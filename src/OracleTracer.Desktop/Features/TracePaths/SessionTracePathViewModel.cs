using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Threading;
using System.Threading.Tasks;
using OracleTracer.Features.Shared;
using OracleTracer.Paths;
using OracleTracer.Sessions;
using OracleTracer.Tracing;

namespace OracleTracer.Features.TracePaths;

public sealed class TraceAccessModeOption
{
    public TraceAccessModeOption(TracePathAccessMode mode, string label)
    {
        Mode = mode;
        Label = label ?? string.Empty;
    }

    public TracePathAccessMode Mode { get; }
    public string Label { get; }

    public override string ToString() => Label;
}

public sealed class SessionTracePathViewModel : ObservableObject, IDisposable
{
    private const string DefaultLoadWarning =
        "Could not read saved trace access settings for this connection. Select Local access or Path mapping before accessing trace files.";

    private const string DefaultSaveWarning =
        "Could not save trace access settings for this connection. This change applies only for this session and may not persist after restart.";

    private static readonly TraceAccessModeOption LocalAccessOption =
        new(TracePathAccessMode.LocalAccess, "Local access");

    private static readonly TraceAccessModeOption PathMappingOption =
        new(TracePathAccessMode.PathMapping, "Path mapping");

    private static readonly IReadOnlyList<TracePathMapping> EmptyMappings =
        Array.Empty<TracePathMapping>();

    private readonly TracePathResolver _resolver;
    private readonly ITracePathAccessStore _accessStore;
    private readonly object _gate = new();

    private TracePathConnectionEndpoint? _activeEndpoint;
    private TracePathAccessMode _mode = TracePathAccessMode.Unselected;
    private IReadOnlyList<TracePathMapping> _configuredMappings = EmptyMappings;
    private TracePathAccessPolicy _policy = TracePathAccessPolicy.Disabled;
    private SessionRow? _currentSession;
    private TracePathResolutionResult _result = TracePathResolutionResult.NoSessionSelected();
    private CancellationTokenSource? _activeCancellation;
    private Task<TracePathResolutionResult> _lastResolutionTask =
        Task.FromResult(TracePathResolutionResult.NoSessionSelected());
    private Task<TracePathResolutionResult> _lastPreferenceChangeTask =
        Task.FromResult(TracePathResolutionResult.NoSessionSelected());
    private long _requestVersion;
    private long _policyVersion;
    private bool _isResolving;
    private bool _liveOverrideWasAccessDenied;
    private string _pendingOriginalPath = string.Empty;
    private TraceServerMode _pendingServerMode = TraceServerMode.Unknown;
    private string _accessPreferenceWarning = string.Empty;
    private bool _disposed;

    public event EventHandler? ResolutionCompleted;
    public event EventHandler? PolicyChanged;

    public SessionTracePathViewModel(
        ITraceFileProbe? traceFileProbe = null,
        ITracePathAccessStore? accessStore = null)
    {
        _resolver = new TracePathResolver(traceFileProbe);
        _accessStore = accessStore ?? new InMemoryTracePathAccessStore();
        TraceAccessOptions = new[] { LocalAccessOption, PathMappingOption };
    }

    public IReadOnlyList<TraceAccessModeOption> TraceAccessOptions { get; }

    public TracePathConnectionEndpoint? ActiveEndpoint
    {
        get
        {
            lock (_gate)
            {
                return _activeEndpoint;
            }
        }
    }

    public bool HasActiveEndpoint => ActiveEndpoint is not null;

    public TracePathAccessMode AccessMode
    {
        get
        {
            lock (_gate)
            {
                return _mode;
            }
        }
    }

    public TraceAccessModeOption? SelectedTraceAccessOption
    {
        get
        {
            return AccessMode switch
            {
                TracePathAccessMode.LocalAccess => LocalAccessOption,
                TracePathAccessMode.PathMapping => PathMappingOption,
                _ => null
            };
        }
        set
        {
            if (value is null)
            {
                return;
            }

            bool shouldUpdate;
            lock (_gate)
            {
                shouldUpdate = !_disposed && _activeEndpoint is not null && _mode != value.Mode;
            }

            if (!shouldUpdate)
            {
                return;
            }

            _ = SelectAccessModeAsync(value.Mode);
        }
    }

    public bool IsLocalAccessMode => AccessMode == TracePathAccessMode.LocalAccess;

    public bool IsPathMappingMode => AccessMode == TracePathAccessMode.PathMapping;

    public bool CanChangeTraceAccess
    {
        get
        {
            lock (_gate)
            {
                return !_disposed && _activeEndpoint is not null;
            }
        }
    }

    public bool CanConfigureMappings
    {
        get
        {
            lock (_gate)
            {
                return !_disposed && _activeEndpoint is not null && _mode == TracePathAccessMode.PathMapping;
            }
        }
    }

    public IReadOnlyList<TracePathMapping> ConfiguredMappings
    {
        get
        {
            lock (_gate)
            {
                return CopyMappings(_configuredMappings);
            }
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

    public long PolicyVersion
    {
        get
        {
            lock (_gate)
            {
                return _policyVersion;
            }
        }
    }

    public string TraceAccessToolTip
    {
        get
        {
            TracePathConnectionEndpoint? endpoint;
            TracePathAccessMode mode;
            lock (_gate)
            {
                endpoint = _activeEndpoint;
                mode = _mode;
            }

            if (endpoint is null)
            {
                return "Connect to an Oracle database to choose trace access for that endpoint.";
            }

            return mode switch
            {
                TracePathAccessMode.LocalAccess =>
                    "Local access: direct read-only access to local Windows drive paths only (no UNC or Linux paths). Saved for " + endpoint.DisplayLabel + ".",
                TracePathAccessMode.PathMapping =>
                    "Path mapping: uses only explicitly configured directory mappings with no fallback to local access. Click Configure to edit mappings for " + endpoint.DisplayLabel + ".",
                _ =>
                    "Select Local access (direct local Windows paths only, no UNC) or Path mapping (explicit mappings only, no local fallback) for " + endpoint.DisplayLabel + "."
            };
        }
    }

    public string ConfigureMappingsToolTip => CanConfigureMappings
        ? "Configure explicit read-only directory mappings for this connection endpoint."
        : "Select Path mapping while connected to configure directory mappings.";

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

    public void SetConnectionEndpoint(TracePathConnectionEndpoint? endpoint)
    {
        CancellationTokenSource? previousCts;
        bool hadState;
        long endpointVersion;
        TracePathResolutionResult cleared = TracePathResolutionResult.NoSessionSelected();

        lock (_gate)
        {
            if (_disposed)
            {
                return;
            }

            if (endpoint is not null && Equals(_activeEndpoint, endpoint))
            {
                return;
            }

            hadState = _activeEndpoint is not null ||
                       _mode != TracePathAccessMode.Unselected ||
                       _configuredMappings.Count > 0 ||
                       !string.IsNullOrEmpty(_accessPreferenceWarning) ||
                       _isResolving ||
                       _currentSession is not null ||
                       _result.Status != TracePathResolutionStatus.NoSessionSelected;

            if (endpoint is null && !hadState)
            {
                return;
            }

            previousCts = _activeCancellation;
            _activeCancellation = null;
            endpointVersion = ++_requestVersion;
            _policyVersion++;
            _isResolving = false;
            _liveOverrideWasAccessDenied = false;
            _currentSession = null;
            _pendingOriginalPath = string.Empty;
            _pendingServerMode = TraceServerMode.Unknown;
            _result = cleared;
            Volatile.Write(ref _lastResolutionTask, Task.FromResult(cleared));
            Volatile.Write(ref _lastPreferenceChangeTask, Task.FromResult(cleared));

            _activeEndpoint = endpoint;
            _mode = TracePathAccessMode.Unselected;
            _configuredMappings = EmptyMappings;
            _policy = TracePathAccessPolicy.Disabled;
            _accessPreferenceWarning = string.Empty;
        }

        SafeCancel(previousCts);

        if (endpoint is not null)
        {
            bool loaded;
            TracePathEndpointSettings loadedSettings = TracePathEndpointSettings.Unselected;
            string? loadWarning = null;
            try
            {
                loaded = _accessStore.TryLoad(endpoint, out loadedSettings, out loadWarning);
            }
            catch (Exception)
            {
                loaded = false;
            }

            lock (_gate)
            {
                if (!_disposed && _requestVersion == endpointVersion && Equals(_activeEndpoint, endpoint))
                {
                    if (loaded && loadedSettings is not null)
                    {
                        _mode = loadedSettings.Mode;
                        _configuredMappings = CopyMappings(loadedSettings.Mappings);
                        _policy = loadedSettings.ToPolicy();
                        _accessPreferenceWarning = string.Empty;
                    }
                    else
                    {
                        _mode = TracePathAccessMode.Unselected;
                        _configuredMappings = EmptyMappings;
                        _policy = TracePathAccessPolicy.Disabled;
                        _accessPreferenceWarning = string.IsNullOrWhiteSpace(loadWarning)
                            ? DefaultLoadWarning
                            : loadWarning!.Trim();
                    }
                }
            }
        }

        NotifyAccessSettingsChanged();
        NotifyStateChanged();
        PolicyChanged?.Invoke(this, EventArgs.Empty);
    }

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

    public Task<TracePathResolutionResult> SelectAccessModeAsync(
        TracePathAccessMode mode,
        CancellationToken externalCancellation = default)
    {
        if (mode != TracePathAccessMode.Unselected &&
            mode != TracePathAccessMode.LocalAccess &&
            mode != TracePathAccessMode.PathMapping)
        {
            throw new ArgumentOutOfRangeException(nameof(mode), "Unsupported trace access mode.");
        }

        return ApplyAccessStateAsync(
            mode,
            replaceMappings: false,
            mappings: null,
            externalCancellation);
    }

    public Task<TracePathResolutionResult> ApplyMappingsAsync(
        IEnumerable<TracePathMapping>? mappings,
        CancellationToken externalCancellation = default)
    {
        return ApplyAccessStateAsync(
            TracePathAccessMode.PathMapping,
            replaceMappings: true,
            mappings: mappings,
            externalCancellation);
    }

    public Task<TracePathResolutionResult> ApplyPolicyAsync(
        TracePathAccessPolicy? policy,
        CancellationToken externalCancellation = default)
    {
        TracePathAccessPolicy effectivePolicy = policy ?? TracePathAccessPolicy.Disabled;
        return effectivePolicy.Mode switch
        {
            TracePathAccessMode.LocalAccess => ApplyAccessStateAsync(
                TracePathAccessMode.LocalAccess,
                replaceMappings: false,
                mappings: null,
                externalCancellation),
            TracePathAccessMode.PathMapping => ApplyAccessStateAsync(
                TracePathAccessMode.PathMapping,
                replaceMappings: true,
                mappings: effectivePolicy.Mappings,
                externalCancellation),
            _ => ApplyAccessStateAsync(
                TracePathAccessMode.Unselected,
                replaceMappings: true,
                mappings: EmptyMappings,
                externalCancellation)
        };
    }

    private Task<TracePathResolutionResult> ApplyAccessStateAsync(
        TracePathAccessMode mode,
        bool replaceMappings,
        IEnumerable<TracePathMapping>? mappings,
        CancellationToken externalCancellation)
    {
        CancellationTokenSource? previousCts;
        TracePathConnectionEndpoint? endpointSnapshot;
        TracePathEndpointSettings settingsSnapshot;
        TracePathAccessPolicy effectivePolicy;
        SessionRow? sessionSnapshot;
        long changeVersion;
        TracePathResolutionResult cleared = TracePathResolutionResult.NoSessionSelected();

        lock (_gate)
        {
            if (_disposed)
            {
                return Task.FromResult(cleared);
            }

            IReadOnlyList<TracePathMapping> nextMappings = replaceMappings
                ? new TracePathEndpointSettings(mode, mappings).Mappings
                : _configuredMappings;

            settingsSnapshot = new TracePathEndpointSettings(mode, nextMappings);
            effectivePolicy = settingsSnapshot.ToPolicy();

            previousCts = _activeCancellation;
            _activeCancellation = null;
            changeVersion = ++_requestVersion;
            _policyVersion++;
            _isResolving = false;
            _liveOverrideWasAccessDenied = false;
            _pendingOriginalPath = string.Empty;
            _pendingServerMode = TraceServerMode.Unknown;
            _result = cleared;
            Volatile.Write(ref _lastResolutionTask, Task.FromResult(cleared));

            _mode = mode;
            _configuredMappings = settingsSnapshot.Mappings;
            _policy = effectivePolicy;
            endpointSnapshot = _activeEndpoint;
            sessionSnapshot = _currentSession;
        }

        SafeCancel(previousCts);

        string nextWarning = string.Empty;
        if (endpointSnapshot is not null)
        {
            if (!TrySaveSettings(endpointSnapshot, settingsSnapshot, out string saveWarning))
            {
                nextWarning = saveWarning;
            }
        }

        lock (_gate)
        {
            if (!_disposed && _requestVersion == changeVersion)
            {
                _accessPreferenceWarning = nextWarning;
            }
        }

        NotifyAccessSettingsChanged();
        NotifyStateChanged();
        PolicyChanged?.Invoke(this, EventArgs.Empty);

        Task<TracePathResolutionResult> task = sessionSnapshot is null
            ? Task.FromResult(cleared)
            : StartResolution(sessionSnapshot, effectivePolicy, externalCancellation);
        Volatile.Write(ref _lastPreferenceChangeTask, task);
        return task;
    }

    private bool TrySaveSettings(
        TracePathConnectionEndpoint endpoint,
        TracePathEndpointSettings settings,
        out string warning)
    {
        string? storeWarning = null;
        try
        {
            if (_accessStore.TrySave(endpoint, settings, out storeWarning) &&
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
            _liveOverrideWasAccessDenied = false;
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

    public bool TryReconcileLiveFileAccess(
        TracePathConnectionEndpoint expectedEndpoint,
        long expectedPolicyVersion,
        SessionSelectionKey targetSessionKey,
        string originalTracePath,
        string resolvedTracePath,
        bool usedDirectAccess,
        LiveTraceFileAccessState accessState,
        long? fileSizeBytes)
    {
        if (expectedEndpoint is null ||
            targetSessionKey is null ||
            string.IsNullOrWhiteSpace(originalTracePath) ||
            string.IsNullOrWhiteSpace(resolvedTracePath))
        {
            return false;
        }

        TracePathResolutionResult? updated = null;
        lock (_gate)
        {
            if (_disposed ||
                _isResolving ||
                _currentSession is null ||
                !Equals(_activeEndpoint, expectedEndpoint) ||
                _policyVersion != expectedPolicyVersion ||
                !_currentSession.SelectionKey.Equals(targetSessionKey) ||
                !string.Equals(_currentSession.TraceFile, originalTracePath, StringComparison.Ordinal) ||
                !string.Equals(_result.OriginalPath, originalTracePath, StringComparison.Ordinal) ||
                string.IsNullOrWhiteSpace(_result.ResolvedPath) ||
                !string.Equals(_result.ResolvedPath, resolvedTracePath, StringComparison.OrdinalIgnoreCase) ||
                _result.UsedDirectAccess != usedDirectAccess)
            {
                return false;
            }

            switch (accessState)
            {
                case LiveTraceFileAccessState.Accessible:
                    if (_result.Status == TracePathResolutionStatus.NotYetCreated ||
                        _result.Status == TracePathResolutionStatus.Missing ||
                        (_result.Status == TracePathResolutionStatus.AccessDenied && _liveOverrideWasAccessDenied))
                    {
                        _liveOverrideWasAccessDenied = false;
                        updated = TracePathResolutionResult.FromProbe(
                            _result.ServerMode,
                            _result.OriginalPath,
                            _result.ResolvedPath!,
                            _result.MatchedMapping,
                            _result.UsedDirectAccess,
                            TraceFileProbeResult.Accessible(fileSizeBytes));
                    }

                    break;

                case LiveTraceFileAccessState.AccessDenied:
                    if (_result.Status == TracePathResolutionStatus.Resolved ||
                        _result.Status == TracePathResolutionStatus.NotYetCreated ||
                        _result.Status == TracePathResolutionStatus.Missing)
                    {
                        _liveOverrideWasAccessDenied = true;
                        updated = TracePathResolutionResult.FromProbe(
                            _result.ServerMode,
                            _result.OriginalPath,
                            _result.ResolvedPath!,
                            _result.MatchedMapping,
                            _result.UsedDirectAccess,
                            TraceFileProbeResult.AccessDenied(
                                "Access denied while reading the live trace file. Verify directory and file permissions, then try Retry."));
                    }

                    break;

                case LiveTraceFileAccessState.Missing:
                    if (_result.Status == TracePathResolutionStatus.Resolved ||
                        _result.Status == TracePathResolutionStatus.NotYetCreated ||
                        (_result.Status == TracePathResolutionStatus.AccessDenied && _liveOverrideWasAccessDenied))
                    {
                        _liveOverrideWasAccessDenied = false;
                        updated = TracePathResolutionResult.FromProbe(
                            _result.ServerMode,
                            _result.OriginalPath,
                            _result.ResolvedPath!,
                            _result.MatchedMapping,
                            _result.UsedDirectAccess,
                            TraceFileProbeResult.Missing(
                                "Trace file is no longer present at the resolved path. Verify access and try Retry."));
                    }

                    break;
            }

            if (updated is null)
            {
                return false;
            }

            _result = updated;
            _pendingOriginalPath = updated.OriginalPath;
            _pendingServerMode = updated.ServerMode;
            Volatile.Write(ref _lastResolutionTask, Task.FromResult(updated));
        }

        NotifyStateChanged();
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
            _requestVersion++;
            _policyVersion++;
            _isResolving = false;
            _liveOverrideWasAccessDenied = false;
            _currentSession = null;
            _activeEndpoint = null;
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
            _liveOverrideWasAccessDenied = false;
            _result = result;
            _pendingOriginalPath = result.OriginalPath;
            _pendingServerMode = result.ServerMode;
            return true;
        }
    }

    private static IReadOnlyList<TracePathMapping> CopyMappings(IReadOnlyList<TracePathMapping>? mappings)
    {
        if (mappings is null || mappings.Count == 0)
        {
            return EmptyMappings;
        }

        var copy = new List<TracePathMapping>(mappings.Count);
        for (int i = 0; i < mappings.Count; i++)
        {
            if (mappings[i] is not null)
            {
                copy.Add(mappings[i]);
            }
        }

        return copy.Count == 0 ? EmptyMappings : new ReadOnlyCollection<TracePathMapping>(copy);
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

    private void NotifyAccessSettingsChanged()
    {
        OnPropertyChanged(nameof(ActiveEndpoint));
        OnPropertyChanged(nameof(HasActiveEndpoint));
        OnPropertyChanged(nameof(AccessMode));
        OnPropertyChanged(nameof(SelectedTraceAccessOption));
        OnPropertyChanged(nameof(IsLocalAccessMode));
        OnPropertyChanged(nameof(IsPathMappingMode));
        OnPropertyChanged(nameof(CanChangeTraceAccess));
        OnPropertyChanged(nameof(CanConfigureMappings));
        OnPropertyChanged(nameof(ConfiguredMappings));
        OnPropertyChanged(nameof(Policy));
        OnPropertyChanged(nameof(TraceAccessToolTip));
        OnPropertyChanged(nameof(ConfigureMappingsToolTip));
        OnPropertyChanged(nameof(AccessPreferenceWarning));
        OnPropertyChanged(nameof(HasAccessPreferenceWarning));
        OnPropertyChanged(nameof(AccessPreferenceWarningToolTip));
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

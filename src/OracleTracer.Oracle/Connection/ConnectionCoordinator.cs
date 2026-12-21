using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using OracleTracer.Sessions;

namespace OracleTracer.Connection;

public sealed class ConnectionCoordinator : IDisposable
{
    private readonly IOracleConnector _connector;
    private readonly object _gate = new();

    private ConnectionLease? _lease;
    private DatabaseIdentity? _identity;
    private CancellationTokenSource? _activeCancellation;
    private Task _pendingCleanup = Task.CompletedTask;
    private Task _disconnectTask = Task.CompletedTask;
    private long _connectionGeneration;
    private bool _isConnecting;
    private bool _isDisconnecting;
    private bool _disconnectRequested;
    private bool _disposed;

    public event EventHandler? RefreshStateChanged;

    public ConnectionCoordinator(IOracleConnector connector)
    {
        _connector = connector ?? throw new ArgumentNullException(nameof(connector));
    }

    public bool IsConnecting
    {
        get
        {
            lock (_gate)
            {
                return _isConnecting;
            }
        }
    }

    public bool IsConnected
    {
        get
        {
            lock (_gate)
            {
                return _lease is not null;
            }
        }
    }

    public bool IsDisconnecting
    {
        get
        {
            lock (_gate)
            {
                return _isDisconnecting;
            }
        }
    }

    public bool IsRefreshingSessions
    {
        get
        {
            lock (_gate)
            {
                return _lease?.IsRefreshing == true;
            }
        }
    }

    public long ConnectionGeneration
    {
        get
        {
            lock (_gate)
            {
                return _connectionGeneration;
            }
        }
    }

    public DatabaseIdentity? Identity
    {
        get
        {
            lock (_gate)
            {
                return _identity;
            }
        }
    }

    public Task PendingCleanup
    {
        get
        {
            lock (_gate)
            {
                return _pendingCleanup;
            }
        }
    }

    public async Task<ConnectionAttemptResult> ConnectAsync(
        OracleConnectionSettings settings,
        TimeSpan timeout,
        CancellationToken cancellationToken)
    {
        if (settings is null)
        {
            throw new ArgumentNullException(nameof(settings));
        }

        CancellationTokenSource cancellation;
        lock (_gate)
        {
            if (_disposed)
            {
                return ConnectionAttemptResult.Failed("The connection coordinator has been disposed.");
            }

            if (_isConnecting || _isDisconnecting)
            {
                return ConnectionAttemptResult.Busy();
            }

            if (_lease is not null)
            {
                return ConnectionAttemptResult.AlreadyConnected(_identity ?? new DatabaseIdentity(null, null));
            }

            _isConnecting = true;
            _disconnectRequested = false;
            cancellation = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            _activeCancellation = cancellation;
        }

        bool deferCancellationDispose = false;
        try
        {
            Task cancelTask = Task.Delay(Timeout.InfiniteTimeSpan, cancellation.Token);
            Task timeoutTask = timeout > TimeSpan.Zero
                ? Task.Delay(timeout)
                : Task.Delay(Timeout.InfiniteTimeSpan);

            Task<IOracleDatabaseConnection> openTask;
            try
            {
                Func<Task<IOracleDatabaseConnection>> openInvocation =
                    () => _connector.OpenAsync(settings, cancellation.Token);

                Task<Task<IOracleDatabaseConnection>> invocation = Task.Factory.StartNew(
                    openInvocation,
                    CancellationToken.None,
                    TaskCreationOptions.LongRunning,
                    TaskScheduler.Default);

                openTask = invocation.Unwrap();
                if (openTask is null)
                {
                    return ConnectionAttemptResult.Failed("Could not start the connection attempt.");
                }
            }
            catch (Exception exception)
            {
                return ConnectionAttemptResult.Failed(OracleConnectionErrorMapper.ToSafeMessage(exception));
            }

            Task completedTask = await Task.WhenAny(openTask, cancelTask, timeoutTask).ConfigureAwait(false);

            if (completedTask == openTask)
            {
                IOracleDatabaseConnection connection;
                try
                {
                    connection = await openTask.ConfigureAwait(false);
                }
                catch (OperationCanceledException)
                {
                    return ConnectionAttemptResult.Canceled();
                }
                catch (Exception exception)
                {
                    return ConnectionAttemptResult.Failed(OracleConnectionErrorMapper.ToSafeMessage(exception));
                }

                bool discard;
                lock (_gate)
                {
                    discard = _disposed || _disconnectRequested || cancellation.IsCancellationRequested;
                    if (!discard)
                    {
                        _connectionGeneration++;
                        _lease = new ConnectionLease(connection);
                        _identity = connection.Identity;
                    }
                }

                if (discard)
                {
                    SafeDispose(connection);
                    return ConnectionAttemptResult.Canceled();
                }

                return ConnectionAttemptResult.Success(connection.Identity);
            }

            deferCancellationDispose = true;
            SafeCancel(cancellation);

            Task cleanup = DisposeWhenCompleteAsync(openTask, cancellation);
            lock (_gate)
            {
                TrackCleanupLocked(cleanup);
            }

            bool timedOut = completedTask == timeoutTask && !cancellationToken.IsCancellationRequested;
            return timedOut ? ConnectionAttemptResult.TimedOut() : ConnectionAttemptResult.Canceled();
        }
        finally
        {
            lock (_gate)
            {
                if (ReferenceEquals(_activeCancellation, cancellation))
                {
                    _activeCancellation = null;
                }

                _isConnecting = false;
            }

            if (!deferCancellationDispose)
            {
                SafeCancel(cancellation);
                cancellation.Dispose();
            }
        }
    }

    public async Task<SessionQueryResult> RefreshSessionsAsync(
        TimeSpan timeout,
        CancellationToken cancellationToken)
    {
        ConnectionLease lease;
        DatabaseIdentity identity;
        long generation;
        CancellationTokenSource cancellation;

        lock (_gate)
        {
            if (_disposed)
            {
                return SessionQueryResult.Failed("The connection coordinator has been disposed.", _connectionGeneration);
            }

            if (_isDisconnecting || _lease is null)
            {
                return SessionQueryResult.NotConnected();
            }

            if (_lease.IsRefreshing)
            {
                return SessionQueryResult.Busy(_connectionGeneration);
            }

            lease = _lease;
            identity = _identity ?? lease.Connection.Identity;
            generation = _connectionGeneration;
            cancellation = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);

            if (!lease.TryBeginRefresh(cancellation))
            {
                cancellation.Dispose();
                return SessionQueryResult.NotConnected();
            }
        }

        WorkerCancellationBridge? driverCancellation = null;
        bool deferCleanup = false;
        try
        {
            if (cancellation.IsCancellationRequested)
            {
                bool staleBeforeStart;
                lock (_gate)
                {
                    staleBeforeStart = IsRefreshStaleLocked(lease, generation);
                }

                return staleBeforeStart
                    ? SessionQueryResult.Stale(generation)
                    : SessionQueryResult.Canceled(generation);
            }

            driverCancellation = new WorkerCancellationBridge();
            driverCancellation.Start(cancellation.Token);

            Task cancelTask = Task.Delay(Timeout.InfiniteTimeSpan, cancellation.Token);
            Task timeoutTask = timeout > TimeSpan.Zero
                ? Task.Delay(timeout)
                : Task.Delay(Timeout.InfiniteTimeSpan);

            Task<IReadOnlyList<OracleSessionInfo>> queryTask;
            try
            {
                CancellationToken driverToken = driverCancellation.DriverToken;
                Func<Task<IReadOnlyList<OracleSessionInfo>>> queryInvocation =
                    () => lease.Connection.ListSessionsAsync(driverToken);

                Task<Task<IReadOnlyList<OracleSessionInfo>>> invocation = Task.Factory.StartNew(
                    queryInvocation,
                    CancellationToken.None,
                    TaskCreationOptions.LongRunning,
                    TaskScheduler.Default);

                queryTask = invocation.Unwrap();
                if (queryTask is null)
                {
                    return SessionQueryResult.Failed("Could not start the session query.", generation);
                }
            }
            catch (Exception exception)
            {
                return SessionQueryResult.Failed(
                    OracleConnectionErrorMapper.ToSafeSessionQueryMessage(exception),
                    generation);
            }

            Task completedTask = await Task.WhenAny(queryTask, cancelTask, timeoutTask).ConfigureAwait(false);

            if (completedTask == queryTask)
            {
                IReadOnlyList<OracleSessionInfo> sessions;
                try
                {
                    sessions = await queryTask.ConfigureAwait(false);
                }
                catch (OperationCanceledException)
                {
                    bool staleOnCancel;
                    lock (_gate)
                    {
                        staleOnCancel = IsRefreshStaleLocked(lease, generation);
                    }

                    return staleOnCancel
                        ? SessionQueryResult.Stale(generation)
                        : SessionQueryResult.Canceled(generation);
                }
                catch (Exception exception)
                {
                    bool staleOnError;
                    lock (_gate)
                    {
                        staleOnError = IsRefreshStaleLocked(lease, generation);
                    }

                    return staleOnError
                        ? SessionQueryResult.Stale(generation)
                        : SessionQueryResult.Failed(
                            OracleConnectionErrorMapper.ToSafeSessionQueryMessage(exception),
                            generation);
                }

                bool staleOnSuccess;
                lock (_gate)
                {
                    staleOnSuccess = IsRefreshStaleLocked(lease, generation);
                }

                if (staleOnSuccess)
                {
                    return SessionQueryResult.Stale(generation);
                }

                if (cancellation.IsCancellationRequested)
                {
                    return SessionQueryResult.Canceled(generation);
                }

                return SessionQueryResult.Success(identity, generation, sessions);
            }

            deferCleanup = true;
            SafeCancel(cancellation);

            Task? pendingDriverCancel = driverCancellation.BeginComplete();
            Task cleanup = CompleteRefreshWhenFinishedAsync(
                queryTask,
                pendingDriverCancel,
                lease,
                cancellation,
                driverCancellation);
            bool staleOnAbort;
            lock (_gate)
            {
                TrackCleanupLocked(cleanup);
                staleOnAbort = IsRefreshStaleLocked(lease, generation);
            }

            if (staleOnAbort)
            {
                return SessionQueryResult.Stale(generation);
            }

            bool timedOut = completedTask == timeoutTask && !cancellationToken.IsCancellationRequested;
            return timedOut ? SessionQueryResult.TimedOut(generation) : SessionQueryResult.Canceled(generation);
        }
        finally
        {
            if (!deferCleanup)
            {
                Task? pendingDriverCancel = driverCancellation?.BeginComplete();
                if (pendingDriverCancel is not null && !pendingDriverCancel.IsCompleted)
                {
                    Task cleanup = CompleteRefreshWhenFinishedAsync(
                        Task.CompletedTask,
                        pendingDriverCancel,
                        lease,
                        cancellation,
                        driverCancellation!);
                    lock (_gate)
                    {
                        TrackCleanupLocked(cleanup);
                    }
                }
                else
                {
                    FinishRefresh(lease, cancellation);
                    driverCancellation?.Dispose();
                    SafeCancel(cancellation);
                    cancellation.Dispose();
                }
            }
        }
    }

    public void Cancel()
    {
        CancellationTokenSource? cancellation;
        lock (_gate)
        {
            cancellation = _activeCancellation;
        }

        SafeCancel(cancellation);
    }

    public void CancelSessionRefresh()
    {
        CancellationTokenSource? cancellation;
        lock (_gate)
        {
            cancellation = _lease?.TakeRefreshCancellation();
        }

        SafeCancel(cancellation);
    }

    public async Task DisconnectAsync()
    {
        CancellationTokenSource? cancellation;
        CancellationTokenSource? refreshCancellation = null;
        Task cleanupTask;
        bool owner;
        lock (_gate)
        {
            _disconnectRequested = true;
            _connectionGeneration++;
            cancellation = _activeCancellation;

            if (_isDisconnecting)
            {
                cleanupTask = _disconnectTask;
                owner = false;
            }
            else
            {
                ConnectionLease? lease = _lease;
                _lease = null;
                _identity = null;

                if (lease is not null)
                {
                    refreshCancellation = lease.TakeRefreshCancellation();
                    if (lease.RequestDispose())
                    {
                        _isDisconnecting = true;
                        cleanupTask = StartBackgroundDispose(lease);
                        _disconnectTask = cleanupTask;
                        TrackCleanupLocked(cleanupTask);
                        owner = true;
                    }
                    else
                    {
                        // Defer closing/disposing until the in-flight query exits to avoid driver races.
                        TrackCleanupLocked(lease.DisposedTask);
                        cleanupTask = Task.CompletedTask;
                        owner = false;
                    }
                }
                else
                {
                    cleanupTask = Task.CompletedTask;
                    owner = false;
                }
            }
        }

        SafeCancel(cancellation);
        SafeCancel(refreshCancellation);

        try
        {
            await cleanupTask.ConfigureAwait(false);
        }
        finally
        {
            if (owner)
            {
                ClearDisconnecting(cleanupTask);
            }
        }
    }

    public void Dispose()
    {
        CancellationTokenSource? cancellation;
        CancellationTokenSource? refreshCancellation = null;
        lock (_gate)
        {
            if (_disposed)
            {
                return;
            }

            _disposed = true;
            _disconnectRequested = true;
            _connectionGeneration++;
            cancellation = _activeCancellation;
            _activeCancellation = null;

            ConnectionLease? lease = _lease;
            _lease = null;
            _identity = null;

            if (lease is not null)
            {
                refreshCancellation = lease.TakeRefreshCancellation();
                if (lease.RequestDispose())
                {
                    _isDisconnecting = true;
                    Task cleanup = StartBackgroundDispose(lease);
                    _disconnectTask = cleanup;
                    TrackCleanupLocked(cleanup);
                    _ = ClearDisconnectingWhenCompleteAsync(cleanup);
                }
                else
                {
                    // Defer closing/disposing until the in-flight query exits to avoid driver races.
                    TrackCleanupLocked(lease.DisposedTask);
                }
            }
        }

        SafeCancel(cancellation);
        SafeCancel(refreshCancellation);
    }

    private bool IsRefreshStaleLocked(ConnectionLease lease, long generation) =>
        _disposed ||
        _disconnectRequested ||
        _connectionGeneration != generation ||
        !ReferenceEquals(_lease, lease);

    private void FinishRefresh(ConnectionLease lease, CancellationTokenSource cancellation)
    {
        bool notify;
        lock (_gate)
        {
            bool wasActiveLease = ReferenceEquals(_lease, lease);
            lease.CompleteRefresh(cancellation);
            notify = wasActiveLease && !_disposed;
        }

        if (lease.Release())
        {
            Task disposeTask = StartBackgroundDispose(lease);
            lock (_gate)
            {
                TrackCleanupLocked(disposeTask);
            }
        }

        if (notify)
        {
            RefreshStateChanged?.Invoke(this, EventArgs.Empty);
        }
    }

    private async Task CompleteRefreshWhenFinishedAsync(
        Task queryTask,
        Task? pendingDriverCancel,
        ConnectionLease lease,
        CancellationTokenSource cancellation,
        WorkerCancellationBridge driverCancellation)
    {
        try
        {
            await queryTask.ConfigureAwait(false);
        }
        catch
        {
        }

        if (pendingDriverCancel is not null)
        {
            try
            {
                await pendingDriverCancel.ConfigureAwait(false);
            }
            catch
            {
            }
        }

        bool notify;
        lock (_gate)
        {
            bool wasActiveLease = ReferenceEquals(_lease, lease);
            lease.CompleteRefresh(cancellation);
            notify = wasActiveLease && !_disposed;
        }

        driverCancellation.Dispose();
        cancellation.Dispose();

        if (lease.Release())
        {
            await StartBackgroundDispose(lease).ConfigureAwait(false);
        }

        if (notify)
        {
            RefreshStateChanged?.Invoke(this, EventArgs.Empty);
        }
    }

    private static Task StartBackgroundDispose(ConnectionLease lease) =>
        Task.Factory.StartNew(
            () =>
            {
                try
                {
                    SafeDispose(lease.Connection);
                }
                finally
                {
                    lease.MarkDisposed();
                }
            },
            CancellationToken.None,
            TaskCreationOptions.LongRunning,
            TaskScheduler.Default);

    private void TrackCleanupLocked(Task cleanup)
    {
        _pendingCleanup = _pendingCleanup.IsCompleted
            ? cleanup
            : Task.WhenAll(_pendingCleanup, cleanup);
    }

    private void ClearDisconnecting(Task cleanupTask)
    {
        lock (_gate)
        {
            if (ReferenceEquals(_disconnectTask, cleanupTask))
            {
                _isDisconnecting = false;
            }
        }
    }

    private async Task ClearDisconnectingWhenCompleteAsync(Task cleanupTask)
    {
        try
        {
            await cleanupTask.ConfigureAwait(false);
        }
        catch
        {
        }

        ClearDisconnecting(cleanupTask);
    }

    private static async Task DisposeWhenCompleteAsync(
        Task<IOracleDatabaseConnection> openTask,
        CancellationTokenSource cancellation)
    {
        try
        {
            IOracleDatabaseConnection connection = await openTask.ConfigureAwait(false);
            SafeDispose(connection);
        }
        catch
        {
        }
        finally
        {
            cancellation.Dispose();
        }
    }

    private static void SafeCancel(CancellationTokenSource? cancellation)
    {
        if (cancellation is null)
        {
            return;
        }

        try
        {
            cancellation.Cancel();
        }
        catch (ObjectDisposedException)
        {
        }
    }

    private static void SafeDispose(IOracleDatabaseConnection connection)
    {
        try
        {
            connection.Close();
        }
        catch
        {
        }

        try
        {
            connection.Dispose();
        }
        catch
        {
        }
    }

    private sealed class ConnectionLease
    {
        private readonly object _sync = new();
        private readonly TaskCompletionSource<object?> _disposedTcs =
            new(TaskCreationOptions.RunContinuationsAsynchronously);

        private int _activeOps;
        private bool _isRefreshing;
        private CancellationTokenSource? _activeRefreshCancellation;
        private bool _disposeRequested;
        private bool _disposed;

        public ConnectionLease(IOracleDatabaseConnection connection)
        {
            Connection = connection;
        }

        public IOracleDatabaseConnection Connection { get; }

        public Task DisposedTask => _disposedTcs.Task;

        public bool IsRefreshing
        {
            get
            {
                lock (_sync)
                {
                    return _isRefreshing;
                }
            }
        }

        public bool TryBeginRefresh(CancellationTokenSource cancellation)
        {
            lock (_sync)
            {
                if (_disposeRequested || _disposed || _isRefreshing)
                {
                    return false;
                }

                _activeOps++;
                _isRefreshing = true;
                _activeRefreshCancellation = cancellation;
                return true;
            }
        }

        public CancellationTokenSource? TakeRefreshCancellation()
        {
            lock (_sync)
            {
                return _activeRefreshCancellation;
            }
        }

        public void CompleteRefresh(CancellationTokenSource cancellation)
        {
            lock (_sync)
            {
                if (ReferenceEquals(_activeRefreshCancellation, cancellation))
                {
                    _activeRefreshCancellation = null;
                }

                _isRefreshing = false;
            }
        }

        public bool Release()
        {
            lock (_sync)
            {
                _activeOps--;
                if (_activeOps == 0 && _disposeRequested && !_disposed)
                {
                    _disposed = true;
                    return true;
                }

                return false;
            }
        }

        public bool RequestDispose()
        {
            lock (_sync)
            {
                if (_disposed)
                {
                    return false;
                }

                _disposeRequested = true;
                if (_activeOps == 0)
                {
                    _disposed = true;
                    return true;
                }

                return false;
            }
        }

        public void MarkDisposed() =>
            _disposedTcs.TrySetResult(null);
    }
}

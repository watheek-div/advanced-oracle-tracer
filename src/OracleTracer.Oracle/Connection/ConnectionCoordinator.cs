using System;
using System.Threading;
using System.Threading.Tasks;

namespace OracleTracer.Connection;

public sealed class ConnectionCoordinator : IDisposable
{
    private readonly IOracleConnector _connector;
    private readonly object _gate = new();

    private IOracleDatabaseConnection? _connection;
    private DatabaseIdentity? _identity;
    private CancellationTokenSource? _activeCancellation;
    private Task _pendingCleanup = Task.CompletedTask;
    private Task _disconnectTask = Task.CompletedTask;
    private bool _isConnecting;
    private bool _isDisconnecting;
    private bool _disconnectRequested;
    private bool _disposed;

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
                return _connection is not null;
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

            if (_connection is not null)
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
                        _connection = connection;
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
            try
            {
                cancellation.Cancel();
            }
            catch (ObjectDisposedException)
            {
            }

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
                try
                {
                    cancellation.Cancel();
                }
                catch (ObjectDisposedException)
                {
                }

                cancellation.Dispose();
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

    public async Task DisconnectAsync()
    {
        CancellationTokenSource? cancellation;
        Task cleanupTask;
        bool owner;
        lock (_gate)
        {
            _disconnectRequested = true;
            cancellation = _activeCancellation;

            if (_isDisconnecting)
            {
                cleanupTask = _disconnectTask;
                owner = false;
            }
            else
            {
                IOracleDatabaseConnection? connection = _connection;
                _connection = null;
                _identity = null;

                if (connection is not null)
                {
                    _isDisconnecting = true;
                    cleanupTask = StartBackgroundDispose(connection);
                    _disconnectTask = cleanupTask;
                    TrackCleanupLocked(cleanupTask);
                    owner = true;
                }
                else
                {
                    cleanupTask = Task.CompletedTask;
                    owner = false;
                }
            }
        }

        if (cancellation is not null)
        {
            try
            {
                cancellation.Cancel();
            }
            catch (ObjectDisposedException)
            {
            }
        }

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
        IOracleDatabaseConnection? connection;
        lock (_gate)
        {
            if (_disposed)
            {
                return;
            }

            _disposed = true;
            _disconnectRequested = true;
            cancellation = _activeCancellation;
            _activeCancellation = null;
            connection = _connection;
            _connection = null;
            _identity = null;

            if (connection is not null)
            {
                _isDisconnecting = true;
                Task cleanup = StartBackgroundDispose(connection);
                _disconnectTask = cleanup;
                TrackCleanupLocked(cleanup);
                _ = ClearDisconnectingWhenCompleteAsync(cleanup);
            }
        }

        if (cancellation is not null)
        {
            try
            {
                cancellation.Cancel();
            }
            catch (ObjectDisposedException)
            {
            }
        }
    }

    private static Task StartBackgroundDispose(IOracleDatabaseConnection connection) =>
        Task.Factory.StartNew(
            () => SafeDispose(connection),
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
}

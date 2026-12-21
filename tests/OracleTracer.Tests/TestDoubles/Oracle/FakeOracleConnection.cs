using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using OracleTracer.Connection;
using OracleTracer.Sessions;

namespace OracleTracer.Tests.TestDoubles.Oracle;

internal sealed class FakeOracleConnection : IOracleDatabaseConnection
{
    private readonly Func<CancellationToken, Task<IReadOnlyList<OracleSessionInfo>>>? _listSessionsHandler;
    private int _closeCount;
    private int _disposeCount;
    private int _isOpen = 1;
    private int _listSessionsCallCount;
    private int _activeListSessionsCount;
    private int _disposedDuringListSessions;

    public FakeOracleConnection(
        DatabaseIdentity identity,
        Func<CancellationToken, Task<IReadOnlyList<OracleSessionInfo>>>? listSessionsHandler = null)
    {
        Identity = identity;
        _listSessionsHandler = listSessionsHandler;
    }

    public DatabaseIdentity Identity { get; }
    public bool IsOpen => Volatile.Read(ref _isOpen) == 1;
    public int CloseCount => Volatile.Read(ref _closeCount);
    public int DisposeCount => Volatile.Read(ref _disposeCount);
    public int ListSessionsCallCount => Volatile.Read(ref _listSessionsCallCount);
    public bool DisposedDuringListSessions => Volatile.Read(ref _disposedDuringListSessions) == 1;

    public async Task<IReadOnlyList<OracleSessionInfo>> ListSessionsAsync(CancellationToken cancellationToken)
    {
        Interlocked.Increment(ref _listSessionsCallCount);
        Interlocked.Increment(ref _activeListSessionsCount);
        try
        {
            if (_listSessionsHandler is not null)
            {
                return await _listSessionsHandler(cancellationToken).ConfigureAwait(false);
            }

            cancellationToken.ThrowIfCancellationRequested();
            return Array.Empty<OracleSessionInfo>();
        }
        finally
        {
            Interlocked.Decrement(ref _activeListSessionsCount);
        }
    }

    public void Close()
    {
        if (Volatile.Read(ref _activeListSessionsCount) > 0)
        {
            Interlocked.Exchange(ref _disposedDuringListSessions, 1);
        }

        Interlocked.Increment(ref _closeCount);
        Interlocked.Exchange(ref _isOpen, 0);
    }

    public void Dispose()
    {
        if (Volatile.Read(ref _activeListSessionsCount) > 0)
        {
            Interlocked.Exchange(ref _disposedDuringListSessions, 1);
        }

        Interlocked.Increment(ref _disposeCount);
        Interlocked.Exchange(ref _isOpen, 0);
    }
}

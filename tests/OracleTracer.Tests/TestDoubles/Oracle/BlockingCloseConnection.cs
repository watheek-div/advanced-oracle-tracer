using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using OracleTracer.Connection;
using OracleTracer.Sessions;

namespace OracleTracer.Tests.TestDoubles.Oracle;

internal sealed class BlockingCloseConnection : IOracleDatabaseConnection
{
    private readonly ManualResetEventSlim _releaseClose;
    private readonly int _boundedWaitMilliseconds;
    private int _closeCount;
    private int _disposeCount;
    private int _isOpen = 1;

    public BlockingCloseConnection(
        DatabaseIdentity identity,
        ManualResetEventSlim releaseClose,
        int boundedWaitMilliseconds)
    {
        Identity = identity;
        _releaseClose = releaseClose;
        _boundedWaitMilliseconds = boundedWaitMilliseconds;
    }

    public DatabaseIdentity Identity { get; }
    public bool IsOpen => Volatile.Read(ref _isOpen) == 1;
    public int CloseCount => Volatile.Read(ref _closeCount);
    public int DisposeCount => Volatile.Read(ref _disposeCount);

    public Task<IReadOnlyList<OracleSessionInfo>> ListSessionsAsync(CancellationToken cancellationToken) =>
        Task.FromResult<IReadOnlyList<OracleSessionInfo>>(Array.Empty<OracleSessionInfo>());

    public Task<SessionServerSnapshot> QuerySessionStateAsync(int sid, CancellationToken cancellationToken) =>
        Task.FromResult(new SessionServerSnapshot(Identity, Array.Empty<OracleSessionStateRow>()));

    public Task EnableSessionTraceAsync(int sid, int serialNumber, bool waits, bool binds, CancellationToken cancellationToken) =>
        Task.CompletedTask;

    public Task DisableSessionTraceAsync(int sid, int serialNumber, CancellationToken cancellationToken) =>
        Task.CompletedTask;

    public void Close()
    {
        Interlocked.Increment(ref _closeCount);
        _releaseClose.Wait(_boundedWaitMilliseconds);
        Interlocked.Exchange(ref _isOpen, 0);
    }

    public void Dispose()
    {
        Interlocked.Increment(ref _disposeCount);
        Interlocked.Exchange(ref _isOpen, 0);
    }
}

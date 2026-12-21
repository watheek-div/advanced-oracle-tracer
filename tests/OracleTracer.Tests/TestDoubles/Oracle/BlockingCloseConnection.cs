using System.Threading;
using OracleTracer.Connection;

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

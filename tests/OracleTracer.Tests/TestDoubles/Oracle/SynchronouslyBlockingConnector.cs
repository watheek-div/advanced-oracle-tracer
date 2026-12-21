using System.Threading;
using System.Threading.Tasks;
using OracleTracer.Connection;

namespace OracleTracer.Tests.TestDoubles.Oracle;

internal sealed class SynchronouslyBlockingConnector : IOracleConnector
{
    private readonly IOracleDatabaseConnection _connection;
    private readonly ManualResetEventSlim _release;
    private readonly ManualResetEventSlim _started = new(false);
    private readonly int _boundedWaitMilliseconds;
    private int _openCallCount;

    public SynchronouslyBlockingConnector(
        IOracleDatabaseConnection connection,
        ManualResetEventSlim release,
        int boundedWaitMilliseconds)
    {
        _connection = connection;
        _release = release;
        _boundedWaitMilliseconds = boundedWaitMilliseconds;
    }

    public int OpenCallCount => Volatile.Read(ref _openCallCount);

    public bool WaitForOpenStart(int milliseconds) => _started.Wait(milliseconds);

    public Task<IOracleDatabaseConnection> OpenAsync(
        OracleConnectionSettings settings,
        CancellationToken cancellationToken)
    {
        Interlocked.Increment(ref _openCallCount);
        _started.Set();
        _release.Wait(_boundedWaitMilliseconds);
        return Task.FromResult(_connection);
    }
}

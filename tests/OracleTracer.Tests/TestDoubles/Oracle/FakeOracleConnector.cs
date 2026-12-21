using System;
using System.Threading;
using System.Threading.Tasks;
using OracleTracer.Connection;

namespace OracleTracer.Tests.TestDoubles.Oracle;

internal sealed class FakeOracleConnector : IOracleConnector
{
    private readonly Func<OracleConnectionSettings, CancellationToken, Task<IOracleDatabaseConnection>> _handler;

    public FakeOracleConnector(Func<OracleConnectionSettings, CancellationToken, Task<IOracleDatabaseConnection>> handler)
    {
        _handler = handler;
    }

    public Task<IOracleDatabaseConnection> OpenAsync(OracleConnectionSettings settings, CancellationToken cancellationToken) =>
        _handler(settings, cancellationToken);
}

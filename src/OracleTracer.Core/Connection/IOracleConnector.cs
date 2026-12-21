using System;
using System.Threading;
using System.Threading.Tasks;

namespace OracleTracer.Connection;

public interface IOracleDatabaseConnection : IDisposable
{
    DatabaseIdentity Identity { get; }
    bool IsOpen { get; }
    void Close();
}

public interface IOracleConnector
{
    Task<IOracleDatabaseConnection> OpenAsync(OracleConnectionSettings settings, CancellationToken cancellationToken);
}

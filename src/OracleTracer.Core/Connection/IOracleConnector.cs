using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using OracleTracer.Sessions;

namespace OracleTracer.Connection;

public interface IOracleDatabaseConnection : IDisposable
{
    DatabaseIdentity Identity { get; }
    bool IsOpen { get; }
    Task<IReadOnlyList<OracleSessionInfo>> ListSessionsAsync(CancellationToken cancellationToken);
    void Close();
}

public interface IOracleConnector
{
    Task<IOracleDatabaseConnection> OpenAsync(OracleConnectionSettings settings, CancellationToken cancellationToken);
}

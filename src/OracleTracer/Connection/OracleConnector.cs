using System;
using System.Data.Common;
using System.Threading;
using System.Threading.Tasks;
using Oracle.ManagedDataAccess.Client;

namespace OracleTracer.Connection;

public sealed class OracleConnector : IOracleConnector
{
    private const string IdentityQuery =
        "SELECT SYS_CONTEXT('USERENV','DB_NAME'), SYS_CONTEXT('USERENV','INSTANCE_NAME') FROM DUAL";

    public async Task<IOracleDatabaseConnection> OpenAsync(
        OracleConnectionSettings settings,
        CancellationToken cancellationToken)
    {
        if (settings is null)
        {
            throw new ArgumentNullException(nameof(settings));
        }

        var connection = new OracleConnection(settings.BuildConnectionString());
        try
        {
            await connection.OpenAsync(cancellationToken).ConfigureAwait(false);
            DatabaseIdentity identity = await ReadIdentityAsync(connection, cancellationToken).ConfigureAwait(false);
            return new OracleDatabaseConnection(connection, identity);
        }
        catch
        {
            connection.Dispose();
            throw;
        }
    }

    private static async Task<DatabaseIdentity> ReadIdentityAsync(
        OracleConnection connection,
        CancellationToken cancellationToken)
    {
        using OracleCommand command = connection.CreateCommand();
        command.CommandText = IdentityQuery;
        command.CommandTimeout = OracleConnectionSettings.DefaultConnectionTimeoutSeconds;

        using DbDataReader reader = await command.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
        if (await reader.ReadAsync(cancellationToken).ConfigureAwait(false))
        {
            string? databaseName = reader.IsDBNull(0) ? null : reader.GetString(0);
            string? instanceName = reader.IsDBNull(1) ? null : reader.GetString(1);
            return new DatabaseIdentity(databaseName, instanceName);
        }

        return new DatabaseIdentity(null, null);
    }

    private sealed class OracleDatabaseConnection : IOracleDatabaseConnection
    {
        private readonly OracleConnection _connection;
        private bool _disposed;

        public OracleDatabaseConnection(OracleConnection connection, DatabaseIdentity identity)
        {
            _connection = connection;
            Identity = identity;
        }

        public DatabaseIdentity Identity { get; }

        public bool IsOpen => !_disposed && _connection.State == System.Data.ConnectionState.Open;

        public void Close()
        {
            if (_disposed)
            {
                return;
            }

            _connection.Close();
        }

        public void Dispose()
        {
            if (_disposed)
            {
                return;
            }

            _disposed = true;
            _connection.Dispose();
        }
    }
}

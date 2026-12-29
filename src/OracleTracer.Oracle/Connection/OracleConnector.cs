using System;
using System.Collections.Generic;
using System.Data.Common;
using System.Globalization;
using System.Threading;
using System.Threading.Tasks;
using Oracle.ManagedDataAccess.Client;
using OracleTracer.Sessions;

namespace OracleTracer.Connection;

public sealed class OracleConnector : IOracleConnector
{
    private const string IdentityQuery =
        "SELECT SYS_CONTEXT('USERENV','DB_NAME'), SYS_CONTEXT('USERENV','INSTANCE_NAME') FROM DUAL";

    // Oracle 11g R2 compatible read-only local-instance query for user sessions only.
    // LEFT JOIN keeps sessions whose V$PROCESS row or TRACEFILE is missing.
    // Keep s.MODULE appended at ordinal 10 to preserve existing reader ordinals 0..9.
    public const string SessionsQuery =
        "SELECT s.SID, s.SERIAL#, s.USERNAME, s.MACHINE, s.PROGRAM, s.STATUS, s.SQL_ID, s.SQL_TRACE, p.TRACEFILE, s.SERVER, s.MODULE " +
        "FROM V$SESSION s " +
        "LEFT JOIN V$PROCESS p ON s.PADDR = p.ADDR " +
        "WHERE s.TYPE = 'USER' " +
        "ORDER BY s.SID, s.SERIAL#";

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

        string? databaseName = null;
        string? instanceName = null;
        using (DbDataReader reader = await command.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false))
        {
            if (await reader.ReadAsync(cancellationToken).ConfigureAwait(false))
            {
                databaseName = reader.IsDBNull(0) ? null : reader.GetString(0);
                instanceName = reader.IsDBNull(1) ? null : reader.GetString(1);
            }
        }

        string? serverVersion = TryReadServerVersion(connection);
        return new DatabaseIdentity(databaseName, instanceName, serverVersion);
    }

    private static string? TryReadServerVersion(OracleConnection connection)
    {
        try
        {
            return connection.ServerVersion;
        }
        catch (Exception)
        {
            return null;
        }
    }

    public static OracleSessionInfo ReadSessionRow(DbDataReader reader)
    {
        if (reader is null)
        {
            throw new ArgumentNullException(nameof(reader));
        }

        return new OracleSessionInfo(
            ReadInt32(reader, 0),
            ReadInt32(reader, 1),
            ReadNullableString(reader, 2),
            ReadNullableString(reader, 3),
            ReadNullableString(reader, 4),
            ReadNullableString(reader, 5),
            ReadNullableString(reader, 6),
            ReadNullableString(reader, 7),
            ReadNullableString(reader, 8),
            ReadNullableString(reader, 9),
            ReadNullableString(reader, 10));
    }

    private static int ReadInt32(DbDataReader reader, int ordinal)
    {
        if (reader.IsDBNull(ordinal))
        {
            return 0;
        }

        object value = reader.GetValue(ordinal);
        return Convert.ToInt32(value, CultureInfo.InvariantCulture);
    }

    private static string? ReadNullableString(DbDataReader reader, int ordinal)
    {
        if (reader.IsDBNull(ordinal))
        {
            return null;
        }

        object value = reader.GetValue(ordinal);
        return value as string ?? Convert.ToString(value, CultureInfo.InvariantCulture);
    }

    private sealed class OracleDatabaseConnection : IOracleDatabaseConnection
    {
        private readonly object _operationGate = new();
        private readonly OracleConnection _connection;
        private WorkerCancellationBridge? _activeCancellation;
        private bool _disposed;

        public OracleDatabaseConnection(OracleConnection connection, DatabaseIdentity identity)
        {
            _connection = connection;
            Identity = identity;
        }

        public DatabaseIdentity Identity { get; }

        public bool IsOpen
        {
            get
            {
                lock (_operationGate)
                {
                    return !_disposed && _connection.State == System.Data.ConnectionState.Open;
                }
            }
        }

        public async Task<IReadOnlyList<OracleSessionInfo>> ListSessionsAsync(CancellationToken cancellationToken)
        {
            cancellationToken.ThrowIfCancellationRequested();

            BeginCommand(
                command =>
                {
                    command.CommandText = SessionsQuery;
                    command.BindByName = true;
                },
                out OracleCommand command,
                out WorkerCancellationBridge cancellationBridge,
                out CancellationTokenRegistration commandRegistration);

            DbDataReader? reader = null;
            try
            {
                cancellationBridge.Start(cancellationToken);
                CancellationToken driverToken = cancellationBridge.DriverToken;
                cancellationToken.ThrowIfCancellationRequested();

                reader = await command.ExecuteReaderAsync(driverToken).ConfigureAwait(false);
                var sessions = new List<OracleSessionInfo>();
                while (await reader.ReadAsync(driverToken).ConfigureAwait(false))
                {
                    cancellationToken.ThrowIfCancellationRequested();
                    sessions.Add(ReadSessionRow(reader));
                }

                return sessions;
            }
            finally
            {
                await EndCommandAsync(command, reader, cancellationBridge, commandRegistration).ConfigureAwait(false);
            }
        }

        public async Task<SessionServerSnapshot> QuerySessionStateAsync(int sid, CancellationToken cancellationToken)
        {
            TraceCommandSpec spec = OracleTraceCommands.CreateSessionStateSpec(sid);
            cancellationToken.ThrowIfCancellationRequested();

            BeginCommand(
                command => OracleTraceCommands.ApplyToCommand(command, spec),
                out OracleCommand command,
                out WorkerCancellationBridge cancellationBridge,
                out CancellationTokenRegistration commandRegistration);

            DbDataReader? reader = null;
            try
            {
                cancellationBridge.Start(cancellationToken);
                CancellationToken driverToken = cancellationBridge.DriverToken;
                cancellationToken.ThrowIfCancellationRequested();

                reader = await command.ExecuteReaderAsync(driverToken).ConfigureAwait(false);
                var rows = new List<OracleSessionStateRow>();
                DatabaseIdentity snapshotIdentity = Identity;
                while (await reader.ReadAsync(driverToken).ConfigureAwait(false))
                {
                    cancellationToken.ThrowIfCancellationRequested();
                    rows.Add(ReadSessionStateRow(reader));

                    string? dbName = ReadNullableString(reader, 11);
                    string? instanceName = ReadNullableString(reader, 12);
                    snapshotIdentity = new DatabaseIdentity(dbName, instanceName);
                }

                return new SessionServerSnapshot(snapshotIdentity, rows);
            }
            finally
            {
                await EndCommandAsync(command, reader, cancellationBridge, commandRegistration).ConfigureAwait(false);
            }
        }

        public Task EnableSessionTraceAsync(
            int sid,
            int serialNumber,
            bool waits,
            bool binds,
            CancellationToken cancellationToken)
        {
            TraceCommandSpec spec = OracleTraceCommands.CreateEnableSpec(sid, serialNumber, waits, binds);
            return ExecuteNonQueryCommandAsync(spec, cancellationToken);
        }

        public Task DisableSessionTraceAsync(
            int sid,
            int serialNumber,
            CancellationToken cancellationToken)
        {
            TraceCommandSpec spec = OracleTraceCommands.CreateDisableSpec(sid, serialNumber);
            return ExecuteNonQueryCommandAsync(spec, cancellationToken);
        }

        private async Task ExecuteNonQueryCommandAsync(TraceCommandSpec spec, CancellationToken cancellationToken)
        {
            cancellationToken.ThrowIfCancellationRequested();

            BeginCommand(
                command => OracleTraceCommands.ApplyToCommand(command, spec),
                out OracleCommand command,
                out WorkerCancellationBridge cancellationBridge,
                out CancellationTokenRegistration commandRegistration);

            try
            {
                cancellationBridge.Start(cancellationToken);
                CancellationToken driverToken = cancellationBridge.DriverToken;
                cancellationToken.ThrowIfCancellationRequested();

                await command.ExecuteNonQueryAsync(driverToken).ConfigureAwait(false);
            }
            finally
            {
                await EndCommandAsync(command, null, cancellationBridge, commandRegistration).ConfigureAwait(false);
            }
        }

        private void BeginCommand(
            Action<OracleCommand> configure,
            out OracleCommand command,
            out WorkerCancellationBridge cancellationBridge,
            out CancellationTokenRegistration commandRegistration)
        {
            lock (_operationGate)
            {
                if (_disposed || _connection.State != System.Data.ConnectionState.Open)
                {
                    throw new InvalidOperationException("The Oracle connection is not open.");
                }

                if (_activeCancellation is not null)
                {
                    throw new InvalidOperationException("Another Oracle command is already active on this connection.");
                }

                command = _connection.CreateCommand();
                WorkerCancellationBridge? createdBridge = null;
                try
                {
                    command.CommandTimeout = OracleConnectionSettings.DefaultConnectionTimeoutSeconds;
                    configure(command);
                    createdBridge = new WorkerCancellationBridge();
                    commandRegistration = createdBridge.DriverToken.Register(CancelCommand, command);
                    cancellationBridge = createdBridge;
                    _activeCancellation = cancellationBridge;
                }
                catch
                {
                    createdBridge?.Dispose();
                    command.Dispose();
                    throw;
                }
            }
        }

        private async Task EndCommandAsync(
            OracleCommand command,
            DbDataReader? reader,
            WorkerCancellationBridge cancellationBridge,
            CancellationTokenRegistration commandRegistration)
        {
            try
            {
                await cancellationBridge.CompleteAndWaitAsync().ConfigureAwait(false);
                reader?.Dispose();
            }
            finally
            {
                lock (_operationGate)
                {
                    if (ReferenceEquals(_activeCancellation, cancellationBridge))
                    {
                        _activeCancellation = null;
                    }
                }

                commandRegistration.Dispose();
                cancellationBridge.Dispose();
                command.Dispose();
            }
        }

        public void Close()
        {
            WorkerCancellationBridge? cancellation;
            lock (_operationGate)
            {
                if (_disposed)
                {
                    return;
                }

                cancellation = _activeCancellation;
            }

            cancellation?.RequestCancel();

            lock (_operationGate)
            {
                if (_disposed)
                {
                    return;
                }

                _connection.Close();
            }
        }

        public void Dispose()
        {
            WorkerCancellationBridge? cancellation;
            lock (_operationGate)
            {
                if (_disposed)
                {
                    return;
                }

                _disposed = true;
                cancellation = _activeCancellation;
                _activeCancellation = null;
            }

            cancellation?.RequestCancel();
            _connection.Dispose();
        }

        private static OracleSessionStateRow ReadSessionStateRow(DbDataReader reader) =>
            new(
                ReadInt32(reader, 0),
                ReadInt32(reader, 1),
                ReadNullableString(reader, 2),
                ReadNullableString(reader, 3),
                ReadNullableString(reader, 4),
                ReadNullableString(reader, 5),
                ReadNullableString(reader, 6),
                ReadNullableString(reader, 7),
                ReadNullableString(reader, 8),
                ReadNullableString(reader, 9),
                ReadNullableString(reader, 10));

        private static void CancelCommand(object? state)
        {
            if (state is not OracleCommand command)
            {
                return;
            }

            try
            {
                command.Cancel();
            }
            catch
            {
            }
        }
    }
}

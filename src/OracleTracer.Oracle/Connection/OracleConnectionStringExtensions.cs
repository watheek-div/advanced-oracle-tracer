using System;
using Oracle.ManagedDataAccess.Client;

namespace OracleTracer.Connection;

public static class OracleConnectionStringExtensions
{
    public static string BuildConnectionString(this OracleConnectionSettings settings)
    {
        if (settings is null)
        {
            throw new ArgumentNullException(nameof(settings));
        }

        var builder = new OracleConnectionStringBuilder
        {
            UserID = settings.Username,
            Password = settings.Password,
            DataSource = OracleDataSourceBuilder.Build(
                settings.IdentifierKind,
                settings.Host,
                settings.Port,
                settings.DatabaseName),
            Pooling = false,
            ConnectionTimeout = OracleConnectionSettings.DefaultConnectionTimeoutSeconds,
            PersistSecurityInfo = false
        };

        return builder.ConnectionString;
    }
}

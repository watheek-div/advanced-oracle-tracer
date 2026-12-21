using System;
using System.Globalization;

namespace OracleTracer.Connection;

public static class OracleDataSourceBuilder
{
    public static string Build(OracleIdentifierKind identifierKind, string host, int port, string databaseName)
    {
        string? hostError = OracleInputValidator.ValidateHost(host);
        if (hostError is not null)
        {
            throw new ArgumentException(hostError, nameof(host));
        }

        string? portError = OracleInputValidator.ValidatePort(port);
        if (portError is not null)
        {
            throw new ArgumentOutOfRangeException(nameof(port), portError);
        }

        string? databaseError = OracleInputValidator.ValidateDatabaseName(databaseName);
        if (databaseError is not null)
        {
            throw new ArgumentException(databaseError, nameof(databaseName));
        }

        string identifierKey = identifierKind == OracleIdentifierKind.Sid ? "SID" : "SERVICE_NAME";
        string cleanHost = host.Trim();
        string cleanDatabaseName = databaseName.Trim();

        return "(DESCRIPTION=(ADDRESS=(PROTOCOL=TCP)(HOST=" + cleanHost +
               ")(PORT=" + port.ToString(CultureInfo.InvariantCulture) + "))(CONNECT_DATA=(" +
               identifierKey + "=" + cleanDatabaseName + ")))";
    }
}

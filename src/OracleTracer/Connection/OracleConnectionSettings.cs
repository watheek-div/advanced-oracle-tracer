using System;
using Oracle.ManagedDataAccess.Client;

namespace OracleTracer.Connection;

public sealed class OracleConnectionSettings
{
    public const int DefaultConnectionTimeoutSeconds = 15;

    public OracleConnectionSettings(
        string host,
        int port,
        OracleIdentifierKind identifierKind,
        string databaseName,
        string username,
        string password)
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

        string? usernameError = OracleInputValidator.ValidateUsername(username);
        if (usernameError is not null)
        {
            throw new ArgumentException(usernameError, nameof(username));
        }

        Host = host.Trim();
        Port = port;
        IdentifierKind = identifierKind;
        DatabaseName = databaseName.Trim();
        Username = username.Trim();
        Password = password ?? string.Empty;
    }

    public string Host { get; }
    public int Port { get; }
    public OracleIdentifierKind IdentifierKind { get; }
    public string DatabaseName { get; }
    public string Username { get; }
    public string Password { get; }

    public string BuildConnectionString()
    {
        var builder = new OracleConnectionStringBuilder
        {
            UserID = Username,
            Password = Password,
            DataSource = OracleDataSourceBuilder.Build(IdentifierKind, Host, Port, DatabaseName),
            Pooling = false,
            ConnectionTimeout = DefaultConnectionTimeoutSeconds,
            PersistSecurityInfo = false
        };

        return builder.ConnectionString;
    }

    public override string ToString()
    {
        string identifier = IdentifierKind == OracleIdentifierKind.Sid ? "SID" : "Service name";
        return "OracleConnectionSettings { Host = " + Host +
               ", Port = " + Port +
               ", " + identifier + " = " + DatabaseName +
               ", Username = " + Username + " }";
    }
}

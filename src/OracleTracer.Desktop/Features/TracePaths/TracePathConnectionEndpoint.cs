using System;
using System.Globalization;
using OracleTracer.Connection;

namespace OracleTracer.Features.TracePaths;

public sealed class TracePathConnectionEndpoint : IEquatable<TracePathConnectionEndpoint>
{
    public TracePathConnectionEndpoint(
        string host,
        int port,
        OracleIdentifierKind identifierKind,
        string databaseName)
    {
        if (!TryCreate(host, port, identifierKind, databaseName, out TracePathConnectionEndpoint? endpoint, out string? error))
        {
            throw new ArgumentException(error ?? "A valid connection endpoint is required.");
        }

        Host = endpoint!.Host;
        Port = endpoint.Port;
        IdentifierKind = endpoint.IdentifierKind;
        DatabaseName = endpoint.DatabaseName;
        CanonicalKey = endpoint.CanonicalKey;
    }

    private TracePathConnectionEndpoint(
        string host,
        int port,
        OracleIdentifierKind identifierKind,
        string databaseName,
        string canonicalKey)
    {
        Host = host;
        Port = port;
        IdentifierKind = identifierKind;
        DatabaseName = databaseName;
        CanonicalKey = canonicalKey;
    }

    public string Host { get; }
    public int Port { get; }
    public OracleIdentifierKind IdentifierKind { get; }
    public string DatabaseName { get; }
    public string CanonicalKey { get; }

    public string DisplayLabel =>
        IdentifierKind == OracleIdentifierKind.Sid
            ? Host + ":" + Port.ToString(CultureInfo.InvariantCulture) + ":" + DatabaseName + " (SID)"
            : Host + ":" + Port.ToString(CultureInfo.InvariantCulture) + "/" + DatabaseName + " (Service name)";

    public static TracePathConnectionEndpoint FromConnectionSettings(OracleConnectionSettings settings)
    {
        if (settings is null)
        {
            throw new ArgumentNullException(nameof(settings));
        }

        return new TracePathConnectionEndpoint(
            settings.Host,
            settings.Port,
            settings.IdentifierKind,
            settings.DatabaseName);
    }

    public static bool TryCreate(
        string? host,
        int port,
        OracleIdentifierKind identifierKind,
        string? databaseName,
        out TracePathConnectionEndpoint? endpoint,
        out string? error)
    {
        endpoint = null;
        error = OracleInputValidator.ValidateHost(host);
        if (error is not null)
        {
            return false;
        }

        error = OracleInputValidator.ValidatePort(port);
        if (error is not null)
        {
            return false;
        }

        if (identifierKind != OracleIdentifierKind.ServiceName &&
            identifierKind != OracleIdentifierKind.Sid)
        {
            error = "Select a valid Oracle identifier type.";
            return false;
        }

        error = OracleInputValidator.ValidateDatabaseName(databaseName);
        if (error is not null)
        {
            return false;
        }

        string normalizedHost = host!.Trim().ToLowerInvariant();
        string normalizedDatabase = databaseName!.Trim().ToLowerInvariant();
        string kindToken = identifierKind == OracleIdentifierKind.Sid ? "sid" : "service_name";
        string key = kindToken + "|" + normalizedHost + "|" +
                     port.ToString(CultureInfo.InvariantCulture) + "|" + normalizedDatabase;

        endpoint = new TracePathConnectionEndpoint(
            normalizedHost,
            port,
            identifierKind,
            normalizedDatabase,
            key);
        return true;
    }

    public bool Equals(TracePathConnectionEndpoint? other) =>
        other is not null && string.Equals(CanonicalKey, other.CanonicalKey, StringComparison.Ordinal);

    public override bool Equals(object? obj) => Equals(obj as TracePathConnectionEndpoint);

    public override int GetHashCode() => StringComparer.Ordinal.GetHashCode(CanonicalKey);

    public override string ToString()
    {
        string identifier = IdentifierKind == OracleIdentifierKind.Sid ? "SID" : "ServiceName";
        return "TracePathConnectionEndpoint { Host = " + Host +
               ", Port = " + Port.ToString(CultureInfo.InvariantCulture) +
               ", " + identifier + " = " + DatabaseName + " }";
    }
}

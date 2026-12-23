using System;
using System.Collections.Generic;
using OracleTracer.Connection;

namespace OracleTracer.Sessions;

public sealed class OracleSessionStateRow
{
    public const string UserSessionType = "User";
    public const string DedicatedServerMode = "Dedicated";

    public OracleSessionStateRow(
        int sid,
        int serialNumber,
        string? sessionType,
        string? server,
        string? username,
        string? machine,
        string? program,
        string? status,
        string? sqlId,
        string? sqlTrace,
        string? traceFile)
    {
        Sid = sid;
        SerialNumber = serialNumber;
        SessionType = NormalizeSessionType(sessionType);
        Server = NormalizeServerMode(server);
        Username = NormalizeOptional(username);
        Machine = NormalizeOptional(machine);
        Program = NormalizeOptional(program);
        Status = NormalizeStatus(status);
        SqlId = NormalizeOptional(sqlId);
        SqlTrace = NormalizeTraceState(sqlTrace);
        TraceFile = NormalizeOptional(traceFile);
    }

    public int Sid { get; }
    public int SerialNumber { get; }
    public string SessionType { get; }
    public string Server { get; }
    public string Username { get; }
    public string Machine { get; }
    public string Program { get; }
    public string Status { get; }
    public string SqlId { get; }
    public string SqlTrace { get; }
    public string TraceFile { get; }

    public bool IsUserSession =>
        string.Equals(SessionType, UserSessionType, StringComparison.OrdinalIgnoreCase);

    public bool IsDedicatedServer =>
        string.Equals(Server, DedicatedServerMode, StringComparison.OrdinalIgnoreCase);

    public bool IsTraceEnabled =>
        string.Equals(SqlTrace, "Enabled", StringComparison.OrdinalIgnoreCase);

    public bool IsTraceDisabled =>
        string.Equals(SqlTrace, "Disabled", StringComparison.OrdinalIgnoreCase);

    public bool IsKilledOrSniped =>
        string.Equals(Status, "Killed", StringComparison.OrdinalIgnoreCase) ||
        string.Equals(Status, "Sniped", StringComparison.OrdinalIgnoreCase);

    public OracleSessionInfo ToSessionInfo() =>
        new(
            Sid,
            SerialNumber,
            Username,
            Machine,
            Program,
            Status,
            SqlId,
            SqlTrace,
            TraceFile,
            Server);

    private static string NormalizeOptional(string? value) =>
        string.IsNullOrWhiteSpace(value) ? string.Empty : value!.Trim();

    private static string NormalizeSessionType(string? value)
    {
        if (string.IsNullOrWhiteSpace(value))
        {
            return OracleSessionInfo.UnknownValue;
        }

        string trimmed = value!.Trim();
        return trimmed.ToUpperInvariant() switch
        {
            "USER" => UserSessionType,
            "BACKGROUND" => "Background",
            _ => trimmed
        };
    }

    private static string NormalizeServerMode(string? value)
    {
        if (string.IsNullOrWhiteSpace(value))
        {
            return OracleSessionInfo.UnknownValue;
        }

        string trimmed = value!.Trim();
        return trimmed.ToUpperInvariant() switch
        {
            "DEDICATED" => DedicatedServerMode,
            "SHARED" => "Shared",
            "POOLED" => "Pooled",
            "PSEUDO" => "Pseudo",
            "NONE" => "None",
            _ => trimmed
        };
    }

    private static string NormalizeStatus(string? value)
    {
        if (string.IsNullOrWhiteSpace(value))
        {
            return OracleSessionInfo.UnknownValue;
        }

        string trimmed = value!.Trim();
        return trimmed.ToUpperInvariant() switch
        {
            "ACTIVE" => "Active",
            "INACTIVE" => "Inactive",
            "KILLED" => "Killed",
            "CACHED" => "Cached",
            "SNIPED" => "Sniped",
            _ => trimmed
        };
    }

    private static string NormalizeTraceState(string? value)
    {
        if (string.IsNullOrWhiteSpace(value))
        {
            return OracleSessionInfo.UnknownValue;
        }

        string trimmed = value!.Trim();
        return trimmed.ToUpperInvariant() switch
        {
            "ENABLED" => "Enabled",
            "DISABLED" => "Disabled",
            _ => trimmed
        };
    }
}

public sealed class SessionServerSnapshot
{
    public SessionServerSnapshot(DatabaseIdentity identity, IReadOnlyList<OracleSessionStateRow>? rows)
    {
        Identity = identity ?? throw new ArgumentNullException(nameof(identity));
        Rows = rows ?? Array.Empty<OracleSessionStateRow>();
    }

    public DatabaseIdentity Identity { get; }
    public IReadOnlyList<OracleSessionStateRow> Rows { get; }
}

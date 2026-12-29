namespace OracleTracer.Sessions;

public sealed class OracleSessionInfo
{
    public const string UnknownValue = "Unknown";

    public OracleSessionInfo(
        int sid,
        int serialNumber,
        string? username,
        string? machine,
        string? program,
        string? status,
        string? sqlId,
        string? sqlTrace,
        string? traceFile)
        : this(sid, serialNumber, username, machine, program, status, sqlId, sqlTrace, traceFile, null, null)
    {
    }

    public OracleSessionInfo(
        int sid,
        int serialNumber,
        string? username,
        string? machine,
        string? program,
        string? status,
        string? sqlId,
        string? sqlTrace,
        string? traceFile,
        string? server)
        : this(sid, serialNumber, username, machine, program, status, sqlId, sqlTrace, traceFile, server, null)
    {
    }

    public OracleSessionInfo(
        int sid,
        int serialNumber,
        string? username,
        string? machine,
        string? program,
        string? status,
        string? sqlId,
        string? sqlTrace,
        string? traceFile,
        string? server,
        string? module)
    {
        Sid = sid;
        SerialNumber = serialNumber;
        Username = NormalizeOptional(username);
        Machine = NormalizeOptional(machine);
        Program = NormalizeOptional(program);
        Status = NormalizeStatus(status);
        SqlId = NormalizeOptional(sqlId);
        SqlTrace = NormalizeTraceState(sqlTrace);
        TraceFile = NormalizeOptional(traceFile);
        Server = NormalizeServerMode(server);
        Module = NormalizeOptional(module);
    }

    public int Sid { get; }
    public int SerialNumber { get; }
    public string Username { get; }
    public string Machine { get; }
    public string Program { get; }
    public string Status { get; }
    public string SqlId { get; }
    public string SqlTrace { get; }
    public string TraceFile { get; }
    public string Server { get; }
    public string Module { get; }

    private static string NormalizeOptional(string? value) =>
        string.IsNullOrWhiteSpace(value) ? string.Empty : value!.Trim();

    private static string NormalizeStatus(string? value)
    {
        if (string.IsNullOrWhiteSpace(value))
        {
            return UnknownValue;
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
            return UnknownValue;
        }

        string trimmed = value!.Trim();
        return trimmed.ToUpperInvariant() switch
        {
            "ENABLED" => "Enabled",
            "DISABLED" => "Disabled",
            _ => trimmed
        };
    }

    private static string NormalizeServerMode(string? value)
    {
        if (string.IsNullOrWhiteSpace(value))
        {
            return UnknownValue;
        }

        string trimmed = value!.Trim();
        return trimmed.ToUpperInvariant() switch
        {
            "DEDICATED" => "Dedicated",
            "SHARED" => "Shared",
            "POOLED" => "Pooled",
            "PSEUDO" => "Pseudo",
            "NONE" => "None",
            _ => trimmed
        };
    }
}

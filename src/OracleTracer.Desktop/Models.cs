using System;
using System.Collections.Generic;
using System.Globalization;
using OracleTracer.Connection;
using OracleTracer.Sessions;

namespace OracleTracer;

public sealed class SessionRow
{
    public string DatabaseName { get; set; } = string.Empty;
    public string InstanceName { get; set; } = string.Empty;
    public int Sid { get; set; }
    public int SerialNumber { get; set; }
    public string Username { get; set; } = string.Empty;
    public string Machine { get; set; } = string.Empty;
    public string Program { get; set; } = string.Empty;
    public string Status { get; set; } = string.Empty;
    public string SqlId { get; set; } = string.Empty;
    public string SqlTrace { get; set; } = string.Empty;
    public string TraceFile { get; set; } = string.Empty;
    public string Server { get; set; } = OracleSessionInfo.UnknownValue;

    public SessionSelectionKey SelectionKey =>
        new(DatabaseName, InstanceName, Sid, SerialNumber);

    public string TraceFileDisplay => string.IsNullOrEmpty(TraceFile) ? "—" : TraceFile;
    public string? TraceFileToolTip => string.IsNullOrEmpty(TraceFile) ? null : TraceFile;
    public string? UsernameToolTip => string.IsNullOrEmpty(Username) ? null : Username;
    public string? MachineToolTip => string.IsNullOrEmpty(Machine) ? null : Machine;
    public string? ProgramToolTip => string.IsNullOrEmpty(Program) ? null : Program;
    public string? SqlIdToolTip => string.IsNullOrEmpty(SqlId) ? null : SqlId;

    public static SessionRow FromOracleSession(DatabaseIdentity identity, OracleSessionInfo session)
    {
        if (identity is null)
        {
            throw new ArgumentNullException(nameof(identity));
        }

        if (session is null)
        {
            throw new ArgumentNullException(nameof(session));
        }

        return new SessionRow
        {
            DatabaseName = identity.DatabaseName,
            InstanceName = identity.InstanceName,
            Sid = session.Sid,
            SerialNumber = session.SerialNumber,
            Username = session.Username,
            Machine = session.Machine,
            Program = session.Program,
            Status = session.Status,
            SqlId = session.SqlId,
            SqlTrace = session.SqlTrace,
            TraceFile = session.TraceFile,
            Server = session.Server
        };
    }
}

public sealed class BindVariableRow
{
    public string Name { get; set; } = string.Empty;
    public string Type { get; set; } = string.Empty;
    public string Value { get; set; } = string.Empty;
}

public sealed class TraceEventRow
{
    public int Number { get; set; }
    public string Kind { get; set; } = string.Empty;
    public string Statement { get; set; } = string.Empty;
    public string Summary { get; set; } = string.Empty;
    public double? ElapsedMs { get; set; }
    public long? Rows { get; set; }
    public string RawBlock { get; set; } = string.Empty;
    public IReadOnlyList<BindVariableRow> BindVariables { get; set; } = System.Array.Empty<BindVariableRow>();

    public bool IsSqlEvent => Kind != "WAIT" && Kind != "ERROR";
    public bool HasBindVariables => BindVariables.Count > 0;

    public string ElapsedDisplay => ElapsedMs.HasValue
        ? ElapsedMs.Value.ToString("0.000", CultureInfo.InvariantCulture)
        : "—";

    public string ElapsedDetailDisplay => ElapsedMs.HasValue
        ? ElapsedMs.Value.ToString("0.000", CultureInfo.InvariantCulture) + " ms"
        : "—";

    public string RowsDisplay => Rows.HasValue
        ? Rows.Value.ToString(CultureInfo.InvariantCulture)
        : "—";
}

public sealed class TraceOptions
{
    public const int MinAutoStopMinutes = 1;
    public const int MaxAutoStopMinutes = 60;

    public bool CaptureWaits { get; set; } = true;
    public bool CaptureBindValues { get; set; } = true;
    public int AutoStopMinutes { get; set; } = 5;

    public TraceOptions Clone() => new TraceOptions
    {
        CaptureWaits = CaptureWaits,
        CaptureBindValues = CaptureBindValues,
        AutoStopMinutes = AutoStopMinutes
    };
}

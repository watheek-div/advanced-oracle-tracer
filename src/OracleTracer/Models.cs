using System.Collections.Generic;
using System.Globalization;

namespace OracleTracer;

public sealed class SessionRow
{
    public int Sid { get; set; }
    public int SerialNumber { get; set; }
    public string Username { get; set; } = string.Empty;
    public string Machine { get; set; } = string.Empty;
    public string Program { get; set; } = string.Empty;
    public string Status { get; set; } = string.Empty;
    public string SqlId { get; set; } = string.Empty;
    public string TraceFile { get; set; } = string.Empty;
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

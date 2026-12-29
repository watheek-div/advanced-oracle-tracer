using System;
using System.Collections.Generic;
using System.Globalization;
using System.Text;
using OracleTracer.Connection;
using OracleTracer.Features.Shared;
using OracleTracer.Parsing;
using OracleTracer.Sessions;
using OracleTracer.Tracing;

namespace OracleTracer;

public sealed class SessionRow : ObservableObject
{
    private string _sqlTrace = string.Empty;
    private string _refreshedSqlTrace = string.Empty;

    public string DatabaseName { get; set; } = string.Empty;
    public string InstanceName { get; set; } = string.Empty;
    public int Sid { get; set; }
    public int SerialNumber { get; set; }
    public string Username { get; set; } = string.Empty;
    public string Machine { get; set; } = string.Empty;
    public string Program { get; set; } = string.Empty;
    public string Module { get; set; } = string.Empty;
    public string Status { get; set; } = string.Empty;
    public string SqlId { get; set; } = string.Empty;

    public string SqlTrace
    {
        get => _sqlTrace;
        set
        {
            string normalized = value ?? string.Empty;
            _refreshedSqlTrace = normalized;
            SetProperty(ref _sqlTrace, normalized);
        }
    }

    public string TraceFile { get; set; } = string.Empty;
    public string Server { get; set; } = OracleSessionInfo.UnknownValue;

    internal string RefreshedSqlTrace => _refreshedSqlTrace;

    public bool ApplyAuthoritativeSqlTrace(string sqlTrace)
    {
        string normalized = sqlTrace ?? string.Empty;
        if (string.Equals(normalized, "Disabled", StringComparison.OrdinalIgnoreCase))
        {
            _refreshedSqlTrace = normalized;
        }

        return SetProperty(ref _sqlTrace, normalized, nameof(SqlTrace));
    }

    public SessionSelectionKey SelectionKey =>
        new(DatabaseName, InstanceName, Sid, SerialNumber);

    public string TraceFileDisplay => string.IsNullOrEmpty(TraceFile) ? "—" : TraceFile;
    public string? TraceFileToolTip => string.IsNullOrEmpty(TraceFile) ? null : TraceFile;
    public string? UsernameToolTip => string.IsNullOrEmpty(Username) ? null : Username;
    public string? MachineToolTip => string.IsNullOrEmpty(Machine) ? null : Machine;
    public string? ProgramToolTip => string.IsNullOrEmpty(Program) ? null : Program;
    public string? ModuleToolTip => string.IsNullOrEmpty(Module) ? null : Module;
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
            Module = session.Module,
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
    public int Position { get; set; }
    public string Name { get; set; } = string.Empty;
    public string Type { get; set; } = string.Empty;
    public int? TypeCode { get; set; }
    public string Value { get; set; } = string.Empty;
    public bool IsNull { get; set; }
    public bool IsMissing { get; set; }
    public bool IsEmpty { get; set; }
    public bool IsTruncated { get; set; }
    public TraceBindValueState ValueState { get; set; } = TraceBindValueState.Value;
    public string RawRecord { get; set; } = string.Empty;

    public string NameDisplay => string.IsNullOrEmpty(Name) ? "—" : Name;

    public string TypeDisplay
    {
        get
        {
            if (!string.IsNullOrEmpty(Type) && TypeCode.HasValue)
            {
                string codeText = TypeCode.Value.ToString(CultureInfo.InvariantCulture);
                return string.Equals(Type, codeText, StringComparison.Ordinal)
                    ? Type
                    : Type + " (" + codeText + ")";
            }

            if (!string.IsNullOrEmpty(Type))
            {
                return Type;
            }

            return TypeCode.HasValue
                ? "dty=" + TypeCode.Value.ToString(CultureInfo.InvariantCulture)
                : "—";
        }
    }

    public string StateDisplay
    {
        get
        {
            string baseState;
            if (IsMissing || ValueState == TraceBindValueState.Missing)
            {
                baseState = "Missing";
            }
            else if (IsNull || ValueState == TraceBindValueState.Null)
            {
                baseState = "Null";
            }
            else if (IsEmpty || ValueState == TraceBindValueState.Empty)
            {
                baseState = "Empty";
            }
            else
            {
                baseState = "Value";
            }

            return IsTruncated ? baseState + " (truncated)" : baseState;
        }
    }

    public string ValueDisplay
    {
        get
        {
            if (IsMissing || IsNull || ValueState == TraceBindValueState.Missing || ValueState == TraceBindValueState.Null)
            {
                return "—";
            }

            if (IsEmpty || ValueState == TraceBindValueState.Empty)
            {
                return "\"\"";
            }

            return Value;
        }
    }

    public string ValueToolTip
    {
        get
        {
            if (IsMissing || ValueState == TraceBindValueState.Missing)
            {
                return IsTruncated
                    ? "Bind value missing (record truncated)."
                    : "Bind value not present in trace record.";
            }

            if (IsNull || ValueState == TraceBindValueState.Null)
            {
                return IsTruncated
                    ? "SQL NULL (record truncated)."
                    : "SQL NULL.";
            }

            if (IsEmpty || ValueState == TraceBindValueState.Empty)
            {
                return IsTruncated
                    ? "Empty string \"\" (record truncated)."
                    : "Empty string (\"\").";
            }

            return IsTruncated
                ? Value + Environment.NewLine + "(Truncated value)"
                : Value;
        }
    }

    public static BindVariableRow FromTraceBind(TraceBind bind)
    {
        if (bind is null)
        {
            throw new ArgumentNullException(nameof(bind));
        }

        return new BindVariableRow
        {
            Position = bind.Position,
            Name = bind.Name ?? string.Empty,
            Type = bind.OracleType ?? string.Empty,
            TypeCode = bind.OracleTypeCode,
            Value = bind.Value ?? string.Empty,
            IsNull = bind.IsNull,
            IsMissing = bind.IsMissing,
            IsEmpty = bind.IsEmpty,
            IsTruncated = bind.IsTruncated,
            ValueState = bind.ValueState,
            RawRecord = bind.RawText ?? string.Empty
        };
    }
}

public sealed class TraceEventRow
{
    private const int MaxSummaryLength = 240;

    public long Sequence { get; set; }
    public int Number { get; set; }
    public string Kind { get; set; } = string.Empty;
    public bool IsTruncated { get; set; }
    public string CursorId { get; set; } = string.Empty;
    public string SqlId { get; set; } = string.Empty;
    public string SqlText { get; set; } = string.Empty;
    public string Statement { get; set; } = string.Empty;
    public string Summary { get; set; } = string.Empty;
    public string? WaitName { get; set; }
    public string ErrorText { get; set; } = string.Empty;
    public long? ElapsedMicroseconds { get; set; }
    public double? ElapsedMs { get; set; }
    public long? CpuMicroseconds { get; set; }
    public long? Rows { get; set; }
    public string RawBlock { get; set; } = string.Empty;
    public string BindRawBlock { get; set; } = string.Empty;
    public IReadOnlyList<BindVariableRow> BindVariables { get; set; } = Array.Empty<BindVariableRow>();

    public bool IsSqlEvent =>
        Kind != "WAIT" &&
        Kind != "ERROR" &&
        Kind != "STAT" &&
        Kind != "XCTEND" &&
        Kind != "UNKNOWN" &&
        Kind != "END OF STMT" &&
        Kind != "CLOSE";

    public bool IsWaitEvent => string.Equals(Kind, "WAIT", StringComparison.OrdinalIgnoreCase);
    public bool IsErrorEvent => string.Equals(Kind, "ERROR", StringComparison.OrdinalIgnoreCase);
    public bool HasSqlText => !string.IsNullOrEmpty(SqlText);
    public bool HasBindVariables => BindVariables.Count > 0;
    public bool ShowBindsSection => IsSqlEvent || HasBindVariables;
    public bool ShowRecordSection => !IsSqlEvent && !IsWaitEvent && !IsErrorEvent && !HasSqlText;

    public string CursorIdDisplay => string.IsNullOrEmpty(CursorId) ? "—" : CursorId;
    public string SqlIdDisplay => string.IsNullOrEmpty(SqlId) ? "—" : SqlId;
    public string WaitDisplay => WaitName is null ? "—" : (WaitName.Length == 0 ? "(empty wait name)" : WaitName);
    public string ErrorDisplay => !string.IsNullOrEmpty(ErrorText) ? ErrorText : RawBlock;
    public string RecordStateDisplay => IsTruncated ? "Truncated" : "Complete";

    public string ElapsedDisplay
    {
        get
        {
            if (ElapsedMicroseconds.HasValue)
            {
                return (ElapsedMicroseconds.Value / 1000.0).ToString("0.000", CultureInfo.InvariantCulture) + " ms";
            }

            if (ElapsedMs.HasValue)
            {
                return ElapsedMs.Value.ToString("0.000", CultureInfo.InvariantCulture) + " ms";
            }

            return "—";
        }
    }

    public string ElapsedDetailDisplay
    {
        get
        {
            if (ElapsedMicroseconds.HasValue)
            {
                return (ElapsedMicroseconds.Value / 1000.0).ToString("0.000", CultureInfo.InvariantCulture) +
                       " ms (" + ElapsedMicroseconds.Value.ToString(CultureInfo.InvariantCulture) + " µs)";
            }

            if (ElapsedMs.HasValue)
            {
                return ElapsedMs.Value.ToString("0.000", CultureInfo.InvariantCulture) + " ms";
            }

            return "—";
        }
    }

    public string CpuDetailDisplay => CpuMicroseconds.HasValue
        ? (CpuMicroseconds.Value / 1000.0).ToString("0.000", CultureInfo.InvariantCulture) +
          " ms (" + CpuMicroseconds.Value.ToString(CultureInfo.InvariantCulture) + " µs)"
        : "—";

    public string RowsDisplay => Rows.HasValue
        ? Rows.Value.ToString(CultureInfo.InvariantCulture)
        : "—";

    public string ElapsedToolTip
    {
        get
        {
            if (ElapsedMicroseconds.HasValue)
            {
                return ElapsedMicroseconds.Value.ToString(CultureInfo.InvariantCulture) + " µs";
            }

            if (ElapsedMs.HasValue)
            {
                return ElapsedDetailDisplay;
            }

            return "Elapsed time not recorded.";
        }
    }

    public string RowsToolTip => Rows.HasValue
        ? Rows.Value.ToString(CultureInfo.InvariantCulture) + " rows"
        : "Row count not recorded.";

    public string SummaryToolTip
    {
        get
        {
            string body = HasSqlText
                ? SqlText
                : (IsWaitEvent
                    ? WaitDisplay
                    : (IsErrorEvent ? ErrorDisplay : RawBlock));

            if (IsTruncated)
            {
                return string.IsNullOrEmpty(body)
                    ? "(Truncated record)"
                    : body + Environment.NewLine + "(Truncated record)";
            }

            return body;
        }
    }

    public static TraceEventRow FromTraceEvent(TraceEvent traceEvent)
    {
        if (traceEvent is null)
        {
            throw new ArgumentNullException(nameof(traceEvent));
        }

        string kind = FormatKind(traceEvent.Kind);
        string raw = traceEvent.RawText ?? string.Empty;
        string sqlText = traceEvent.SqlText ?? string.Empty;
        string errorText = traceEvent.Kind == TraceEventKind.Error ? ExtractErrorText(raw) : string.Empty;

        string summary;
        switch (traceEvent.Kind)
        {
            case TraceEventKind.ParsingInCursor:
            case TraceEventKind.Parse:
            case TraceEventKind.Exec:
            case TraceEventKind.Fetch:
            case TraceEventKind.Close:
                summary = !string.IsNullOrEmpty(sqlText) ? BuildPreview(sqlText) : BuildPreview(raw);
                break;
            case TraceEventKind.EndOfStmt:
                summary = !string.IsNullOrEmpty(sqlText) ? BuildPreview(sqlText) : "END OF STMT";
                break;
            case TraceEventKind.Wait:
                summary = traceEvent.WaitName is null
                    ? BuildPreview(raw)
                    : (traceEvent.WaitName.Length == 0 ? "(empty wait name)" : BuildPreview(traceEvent.WaitName));
                break;
            case TraceEventKind.Error:
                summary = BuildPreview(!string.IsNullOrEmpty(errorText) ? errorText : raw);
                break;
            default:
                summary = BuildPreview(raw);
                break;
        }

        string statement = !string.IsNullOrEmpty(sqlText)
            ? sqlText
            : (traceEvent.Kind == TraceEventKind.Error && !string.IsNullOrEmpty(errorText)
                ? errorText
                : (traceEvent.Kind == TraceEventKind.Wait && traceEvent.WaitName is not null
                    ? (traceEvent.WaitName.Length == 0 ? "(empty wait name)" : traceEvent.WaitName)
                    : raw));

        IReadOnlyList<BindVariableRow> binds;
        string bindRawBlock;
        if (traceEvent.Binds is not null && traceEvent.Binds.Count > 0)
        {
            var bindRows = new BindVariableRow[traceEvent.Binds.Count];
            var rawBuilder = new StringBuilder();
            for (int i = 0; i < traceEvent.Binds.Count; i++)
            {
                TraceBind bind = traceEvent.Binds[i];
                bindRows[i] = BindVariableRow.FromTraceBind(bind);
                if (i > 0)
                {
                    rawBuilder.AppendLine();
                }

                rawBuilder.Append(bind.RawText ?? string.Empty);
            }

            binds = bindRows;
            bindRawBlock = rawBuilder.ToString();
        }
        else
        {
            binds = Array.Empty<BindVariableRow>();
            bindRawBlock = string.Empty;
        }

        long displayNumber = traceEvent.Sequence >= int.MaxValue ? int.MaxValue : traceEvent.Sequence + 1;
        double? elapsedMs = traceEvent.ElapsedMicroseconds.HasValue
            ? traceEvent.ElapsedMicroseconds.Value / 1000.0
            : (double?)null;

        return new TraceEventRow
        {
            Sequence = traceEvent.Sequence,
            Number = (int)Math.Max(1, displayNumber),
            Kind = kind,
            IsTruncated = traceEvent.IsTruncated,
            CursorId = traceEvent.CursorId ?? string.Empty,
            SqlId = traceEvent.SqlId ?? string.Empty,
            SqlText = sqlText,
            Statement = statement,
            Summary = summary,
            WaitName = traceEvent.WaitName,
            ErrorText = errorText,
            ElapsedMicroseconds = traceEvent.ElapsedMicroseconds,
            ElapsedMs = elapsedMs,
            CpuMicroseconds = traceEvent.CpuMicroseconds,
            Rows = traceEvent.Rows,
            RawBlock = raw,
            BindRawBlock = bindRawBlock,
            BindVariables = binds
        };
    }

    public static string FormatKind(TraceEventKind kind) => kind switch
    {
        TraceEventKind.ParsingInCursor => "PARSING IN CURSOR",
        TraceEventKind.EndOfStmt => "END OF STMT",
        TraceEventKind.Parse => "PARSE",
        TraceEventKind.Exec => "EXEC",
        TraceEventKind.Fetch => "FETCH",
        TraceEventKind.Wait => "WAIT",
        TraceEventKind.Error => "ERROR",
        TraceEventKind.Stat => "STAT",
        TraceEventKind.Close => "CLOSE",
        TraceEventKind.Xctend => "XCTEND",
        _ => "UNKNOWN"
    };

    private static string ExtractErrorText(string raw)
    {
        if (string.IsNullOrEmpty(raw))
        {
            return string.Empty;
        }

        int colonIndex = raw.IndexOf(':');
        if (colonIndex < 0 || colonIndex + 1 >= raw.Length)
        {
            return raw.Trim();
        }

        string remainder = raw.Substring(colonIndex + 1).Trim();
        return remainder.Length > 0 ? remainder : raw.Trim();
    }

    private static string BuildPreview(string text)
    {
        if (string.IsNullOrEmpty(text))
        {
            return string.Empty;
        }

        var builder = new StringBuilder(Math.Min(text.Length, MaxSummaryLength + 1));
        bool inWhitespace = true;
        bool truncated = false;

        for (int i = 0; i < text.Length; i++)
        {
            char ch = text[i];
            if (char.IsWhiteSpace(ch))
            {
                if (!inWhitespace)
                {
                    if (builder.Length >= MaxSummaryLength)
                    {
                        truncated = true;
                        break;
                    }

                    builder.Append(' ');
                    inWhitespace = true;
                }
            }
            else
            {
                if (builder.Length >= MaxSummaryLength)
                {
                    truncated = true;
                    break;
                }

                builder.Append(ch);
                inWhitespace = false;
            }
        }

        while (builder.Length > 0 && builder[builder.Length - 1] == ' ')
        {
            builder.Length--;
        }

        if (truncated)
        {
            builder.Append('…');
        }

        return builder.ToString();
    }
}

public sealed class TraceOptions
{
    public const int MinAutoStopMinutes = 1;
    public const int MaxAutoStopMinutes = 60;

    public bool CaptureWaits { get; set; } = true;
    public bool CaptureBindValues { get; set; } = false;
    public bool EnableTimeLimit { get; set; } = false;
    public int AutoStopMinutes { get; set; } = 5;

    public TimeSpan? EffectiveTimeLimit =>
        EnableTimeLimit && AutoStopMinutes >= MinAutoStopMinutes
            ? TimeSpan.FromMinutes(AutoStopMinutes)
            : null;

    public TraceStartOptions ToTraceStartOptions() =>
        new(CaptureWaits, CaptureBindValues, EffectiveTimeLimit);

    public TraceOptions Clone() => new TraceOptions
    {
        CaptureWaits = CaptureWaits,
        CaptureBindValues = CaptureBindValues,
        EnableTimeLimit = EnableTimeLimit,
        AutoStopMinutes = AutoStopMinutes
    };
}

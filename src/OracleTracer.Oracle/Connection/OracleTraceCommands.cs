using System;
using System.Collections.Generic;
using System.Data;
using Oracle.ManagedDataAccess.Client;

namespace OracleTracer.Connection;

public sealed class TraceBindParameterSpec
{
    public TraceBindParameterSpec(string name, int value)
    {
        if (string.IsNullOrWhiteSpace(name))
        {
            throw new ArgumentException("Parameter name is required.", nameof(name));
        }

        Name = name;
        Value = value;
    }

    public string Name { get; }
    public int Value { get; }
    public bool UsesInt32DbType => true;
    public bool UsesBooleanDbType => false;
}

public sealed class TraceCommandSpec
{
    public TraceCommandSpec(string commandText, bool bindByName, IReadOnlyList<TraceBindParameterSpec> parameters)
    {
        CommandText = commandText ?? throw new ArgumentNullException(nameof(commandText));
        BindByName = bindByName;
        Parameters = parameters ?? Array.Empty<TraceBindParameterSpec>();
    }

    public string CommandText { get; }
    public bool BindByName { get; }
    public IReadOnlyList<TraceBindParameterSpec> Parameters { get; }
}

public static class OracleTraceCommands
{
    // Oracle 11g R2 compatible bound single-session state query for revalidation and post-op verification.
    // Filters by SID only (not TYPE or SERIAL#) so missing, ambiguous, reused-SID, and non-dedicated
    // targets are distinguished explicitly and rejected before touching DBMS_MONITOR.
    public const string SessionStateQuery =
        "SELECT s.SID, s.SERIAL#, s.TYPE, s.SERVER, s.USERNAME, s.MACHINE, s.PROGRAM, s.STATUS, s.SQL_ID, s.SQL_TRACE, p.TRACEFILE, " +
        "SYS_CONTEXT('USERENV','DB_NAME'), SYS_CONTEXT('USERENV','INSTANCE_NAME') " +
        "FROM V$SESSION s " +
        "LEFT JOIN V$PROCESS p ON s.PADDR = p.ADDR " +
        "WHERE s.SID = :p_sid";

    // Oracle 11g R2 compatible PL/SQL block using numeric bind parameters converted to PL/SQL BOOLEAN.
    // Avoids binding OracleDbType.Boolean directly (incompatible with Oracle 11g R2) and avoids string interpolation.
    public const string EnableSessionTraceBlock =
        "DECLARE " +
        "  l_waits BOOLEAN := FALSE; " +
        "  l_binds BOOLEAN := FALSE; " +
        "BEGIN " +
        "  IF :p_waits = 1 THEN l_waits := TRUE; END IF; " +
        "  IF :p_binds = 1 THEN l_binds := TRUE; END IF; " +
        "  DBMS_MONITOR.SESSION_TRACE_ENABLE(" +
        "    session_id => :p_sid, " +
        "    serial_num => :p_serial, " +
        "    waits => l_waits, " +
        "    binds => l_binds" +
        "  ); " +
        "END;";

    public const string DisableSessionTraceBlock =
        "BEGIN " +
        "  DBMS_MONITOR.SESSION_TRACE_DISABLE(" +
        "    session_id => :p_sid, " +
        "    serial_num => :p_serial" +
        "  ); " +
        "END;";

    public static TraceCommandSpec CreateSessionStateSpec(int sid)
    {
        if (sid <= 0)
        {
            throw new ArgumentOutOfRangeException(nameof(sid), "SID must be positive.");
        }

        return new TraceCommandSpec(
            SessionStateQuery,
            bindByName: true,
            new[]
            {
                new TraceBindParameterSpec("p_sid", sid)
            });
    }

    public static TraceCommandSpec CreateEnableSpec(int sid, int serialNumber, bool waits, bool binds)
    {
        ValidateTargetIds(sid, serialNumber);

        return new TraceCommandSpec(
            EnableSessionTraceBlock,
            bindByName: true,
            new[]
            {
                new TraceBindParameterSpec("p_sid", sid),
                new TraceBindParameterSpec("p_serial", serialNumber),
                new TraceBindParameterSpec("p_waits", waits ? 1 : 0),
                new TraceBindParameterSpec("p_binds", binds ? 1 : 0)
            });
    }

    public static TraceCommandSpec CreateDisableSpec(int sid, int serialNumber)
    {
        ValidateTargetIds(sid, serialNumber);

        return new TraceCommandSpec(
            DisableSessionTraceBlock,
            bindByName: true,
            new[]
            {
                new TraceBindParameterSpec("p_sid", sid),
                new TraceBindParameterSpec("p_serial", serialNumber)
            });
    }

    internal static void ApplyToCommand(OracleCommand command, TraceCommandSpec spec)
    {
        if (command is null)
        {
            throw new ArgumentNullException(nameof(command));
        }

        if (spec is null)
        {
            throw new ArgumentNullException(nameof(spec));
        }

        command.CommandType = CommandType.Text;
        command.CommandText = spec.CommandText;
        command.BindByName = spec.BindByName;

        for (int i = 0; i < spec.Parameters.Count; i++)
        {
            TraceBindParameterSpec parameterSpec = spec.Parameters[i];
            var parameter = new OracleParameter(parameterSpec.Name, OracleDbType.Int32)
            {
                Direction = ParameterDirection.Input,
                Value = parameterSpec.Value
            };
            command.Parameters.Add(parameter);
        }
    }

    private static void ValidateTargetIds(int sid, int serialNumber)
    {
        if (sid <= 0)
        {
            throw new ArgumentOutOfRangeException(nameof(sid), "SID must be positive.");
        }

        if (serialNumber <= 0)
        {
            throw new ArgumentOutOfRangeException(nameof(serialNumber), "SERIAL# must be positive.");
        }
    }
}

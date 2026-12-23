using System;
using System.Globalization;
using System.IO;
using System.Net.Sockets;
using Oracle.ManagedDataAccess.Client;

namespace OracleTracer.Connection;

public static class OracleConnectionErrorMapper
{
    public static string ToSafeMessage(Exception exception)
    {
        Exception current = Unwrap(exception);

        if (current is OperationCanceledException)
        {
            return "The connection attempt was canceled.";
        }

        if (current is TimeoutException)
        {
            return "The connection attempt timed out.";
        }

        if (current is OracleException oracleException)
        {
            return MapOracleNumber(oracleException.Number);
        }

        if (current is SocketException || current is IOException)
        {
            return "Could not reach the database host. Verify the host, port, and network access.";
        }

        return "Could not connect to Oracle. Verify the connection details and try again.";
    }

    public static string ToSafeSessionQueryMessage(Exception exception)
    {
        Exception current = Unwrap(exception);

        if (current is OperationCanceledException)
        {
            return "The session refresh was canceled.";
        }

        if (current is TimeoutException)
        {
            return "The session query timed out.";
        }

        if (current is OracleException oracleException)
        {
            return MapSessionQueryOracleNumber(oracleException.Number);
        }

        if (current is SocketException || current is IOException)
        {
            return "Could not reach the database while listing sessions. Check the connection and try refreshing.";
        }

        return "Could not load Oracle sessions. Check database privileges and connection state, then try refreshing.";
    }

    public static string MapSessionQueryOracleNumber(int number)
    {
        return number switch
        {
            904 => "The connected database does not expose the expected session columns (ORA-00904).",
            942 => "Insufficient privileges to read V$SESSION or V$PROCESS (ORA-00942). Ask a DBA to grant SELECT on SYS.V_$SESSION and SYS.V_$PROCESS (or SELECT_CATALOG_ROLE).",
            1012 => "The Oracle session is no longer logged on (ORA-01012).",
            1013 => "The session refresh was canceled (ORA-01013).",
            1031 => "Insufficient privileges to list Oracle sessions (ORA-01031). Ask a DBA to grant SELECT on SYS.V_$SESSION and SYS.V_$PROCESS (or SELECT_CATALOG_ROLE).",
            1034 => "Oracle is not available (ORA-01034).",
            3113 => "The Oracle connection was lost while listing sessions (ORA-03113).",
            3114 => "Not connected to Oracle (ORA-03114).",
            3135 => "The Oracle connection lost contact while listing sessions (ORA-03135).",
            12170 => "The session query timed out (ORA-12170).",
            12203 or 12541 or 12543 or 12545 or 12560 => MapOracleNumber(number),
            _ => "Oracle reported an error while listing sessions (ORA-" + number.ToString("D5", CultureInfo.InvariantCulture) + ")."
        };
    }

    public static string MapTraceControlOracleNumber(int number, string operationLabel)
    {
        string action = string.IsNullOrWhiteSpace(operationLabel) ? "trace control" : operationLabel.Trim();
        return number switch
        {
            30 => "The target Oracle session does not exist or has exited (ORA-00030).",
            31 => "The target Oracle session is marked for kill and cannot be traced (ORA-00031).",
            904 => "The connected database does not expose the expected session columns (ORA-00904).",
            942 => "Insufficient privileges to read V$SESSION or V$PROCESS (ORA-00942). Ask a DBA to grant SELECT on SYS.V_$SESSION and SYS.V_$PROCESS (or SELECT_CATALOG_ROLE).",
            1012 => "The Oracle session is no longer logged on (ORA-01012).",
            1013 => "The " + action + " operation was canceled (ORA-01013).",
            1031 => "Insufficient privileges for " + action + " (ORA-01031). Ask a DBA to grant EXECUTE on SYS.DBMS_MONITOR and SELECT on SYS.V_$SESSION and SYS.V_$PROCESS.",
            1034 => "Oracle is not available (ORA-01034).",
            3113 => "The Oracle connection was lost during " + action + " (ORA-03113).",
            3114 => "Not connected to Oracle during " + action + " (ORA-03114).",
            3135 => "The Oracle connection lost contact during " + action + " (ORA-03135).",
            6550 => "Oracle could not execute DBMS_MONITOR during " + action + " (ORA-06550). Verify Oracle 11g R2 compatibility and that EXECUTE on SYS.DBMS_MONITOR is granted.",
            12170 => "The " + action + " operation timed out (ORA-12170).",
            12203 or 12541 or 12543 or 12545 or 12560 => MapOracleNumber(number),
            _ => "Oracle reported an error during " + action + " (ORA-" + number.ToString("D5", CultureInfo.InvariantCulture) + ")."
        };
    }

    public static string ToSafeTraceControlMessage(Exception exception, string operationLabel)
    {
        string action = string.IsNullOrWhiteSpace(operationLabel) ? "trace control" : operationLabel.Trim();
        Exception current = Unwrap(exception);

        if (current is OperationCanceledException)
        {
            return "The " + action + " operation was canceled.";
        }

        if (current is TimeoutException)
        {
            return "The " + action + " operation timed out.";
        }

        if (current is OracleException oracleException)
        {
            return MapTraceControlOracleNumber(oracleException.Number, action);
        }

        if (current is SocketException || current is IOException)
        {
            return "Could not reach the database during " + action + ". The connection may have been lost.";
        }

        return "The " + action + " operation failed due to an unexpected error. Check session trace state and database privileges.";
    }

    public static bool IsConnectionLossError(Exception exception)
    {
        Exception current = Unwrap(exception);
        if (current is SocketException || current is IOException)
        {
            return true;
        }

        return current is OracleException oracleException && IsConnectionLossNumber(oracleException.Number);
    }

    public static bool IsConnectionLossNumber(int number) =>
        number switch
        {
            1012 or 1034 or 1089 or 3113 or 3114 or 3135 or
            12170 or 12203 or 12541 or 12543 or 12545 or 12560 or
            12570 or 12571 => true,
            _ => false
        };

    public static bool IsConnectionLossSafeMessage(string? message)
    {
        if (string.IsNullOrEmpty(message))
        {
            return false;
        }

        string text = message!;
        return text.IndexOf("ORA-03113", StringComparison.OrdinalIgnoreCase) >= 0 ||
               text.IndexOf("ORA-03114", StringComparison.OrdinalIgnoreCase) >= 0 ||
               text.IndexOf("ORA-03135", StringComparison.OrdinalIgnoreCase) >= 0 ||
               text.IndexOf("ORA-01012", StringComparison.OrdinalIgnoreCase) >= 0 ||
               text.IndexOf("ORA-01034", StringComparison.OrdinalIgnoreCase) >= 0 ||
               text.IndexOf("ORA-12170", StringComparison.OrdinalIgnoreCase) >= 0 ||
               text.IndexOf("ORA-12203", StringComparison.OrdinalIgnoreCase) >= 0 ||
               text.IndexOf("ORA-12541", StringComparison.OrdinalIgnoreCase) >= 0 ||
               text.IndexOf("ORA-12543", StringComparison.OrdinalIgnoreCase) >= 0 ||
               text.IndexOf("ORA-12545", StringComparison.OrdinalIgnoreCase) >= 0 ||
               text.IndexOf("ORA-12560", StringComparison.OrdinalIgnoreCase) >= 0 ||
               text.IndexOf("Could not reach the database", StringComparison.OrdinalIgnoreCase) >= 0;
    }

    public static bool IsSessionMissingError(Exception exception)
    {
        Exception current = Unwrap(exception);
        return current is OracleException oracleException && IsSessionMissingNumber(oracleException.Number);
    }

    public static bool IsSessionMissingNumber(int number) => number == 30;

    public static bool IsDefinitiveEnableRejection(Exception exception)
    {
        Exception current = Unwrap(exception);
        return current is OracleException oracleException && IsDefinitiveEnableRejectionNumber(oracleException.Number);
    }

    public static bool IsDefinitiveEnableRejectionNumber(int number) =>
        number switch
        {
            30 or 31 or 904 or 942 or 1017 or 1031 or 6550 => true,
            _ => false
        };

    public static string MapOracleNumber(int number)
    {
        return number switch
        {
            1017 => "Oracle rejected the user name or password (ORA-01017).",
            1031 => "The user has insufficient privileges (ORA-01031).",
            1034 => "Oracle is not available (ORA-01034).",
            1045 => "The user does not have the CREATE SESSION privilege (ORA-01045).",
            12154 => "Oracle could not resolve the connect identifier (ORA-12154).",
            12170 => "The connection timed out (ORA-12170).",
            12203 => "Could not reach the database listener (ORA-12203).",
            12505 => "The listener does not know the requested SID (ORA-12505).",
            12514 => "The listener does not know the requested service name (ORA-12514).",
            12541 => "No listener is running at the specified host and port (ORA-12541).",
            12543 => "The database host is unreachable (ORA-12543).",
            12545 => "The database host is unreachable (ORA-12545).",
            12560 => "The Oracle protocol adapter reported an error (ORA-12560).",
            28000 => "The database account is locked (ORA-28000).",
            28001 => "The database password has expired (ORA-28001).",
            28002 => "The database password is in its grace period (ORA-28002).",
            28003 => "The password verification function rejected the password (ORA-28003).",
            _ => "Oracle reported a connection error (ORA-" + number.ToString("D5", CultureInfo.InvariantCulture) + ")."
        };
    }

    private static Exception Unwrap(Exception exception)
    {
        while (exception is AggregateException aggregate &&
               aggregate.InnerExceptions.Count == 1)
        {
            exception = aggregate.InnerExceptions[0];
        }

        return exception;
    }
}

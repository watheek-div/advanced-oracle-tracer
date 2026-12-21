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

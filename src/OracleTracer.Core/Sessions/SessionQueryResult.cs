using System;
using System.Collections.Generic;
using System.Globalization;
using OracleTracer.Connection;

namespace OracleTracer.Sessions;

public enum SessionQueryStatus
{
    Success,
    NotConnected,
    Busy,
    Canceled,
    Stale,
    TimedOut,
    Failed
}

public sealed class SessionQueryResult
{
    private SessionQueryResult(
        SessionQueryStatus status,
        string message,
        DatabaseIdentity? identity,
        long connectionGeneration,
        IReadOnlyList<OracleSessionInfo> sessions)
    {
        Status = status;
        Message = message;
        Identity = identity;
        ConnectionGeneration = connectionGeneration;
        Sessions = sessions;
    }

    public SessionQueryStatus Status { get; }
    public string Message { get; }
    public DatabaseIdentity? Identity { get; }
    public long ConnectionGeneration { get; }
    public IReadOnlyList<OracleSessionInfo> Sessions { get; }

    public bool IsSuccess => Status == SessionQueryStatus.Success;

    public static SessionQueryResult Success(
        DatabaseIdentity identity,
        long connectionGeneration,
        IReadOnlyList<OracleSessionInfo>? sessions)
    {
        if (identity is null)
        {
            throw new ArgumentNullException(nameof(identity));
        }

        IReadOnlyList<OracleSessionInfo> items = sessions ?? Array.Empty<OracleSessionInfo>();
        string message = "Loaded " +
                         items.Count.ToString(CultureInfo.InvariantCulture) +
                         (items.Count == 1 ? " session." : " sessions.");
        return new SessionQueryResult(
            SessionQueryStatus.Success,
            message,
            identity,
            connectionGeneration,
            items);
    }

    public static SessionQueryResult NotConnected() =>
        new(
            SessionQueryStatus.NotConnected,
            "Not connected to an Oracle database.",
            null,
            0,
            Array.Empty<OracleSessionInfo>());

    public static SessionQueryResult Busy(long connectionGeneration = 0) =>
        new(
            SessionQueryStatus.Busy,
            "A session refresh is already in progress.",
            null,
            connectionGeneration,
            Array.Empty<OracleSessionInfo>());

    public static SessionQueryResult Canceled(long connectionGeneration) =>
        new(
            SessionQueryStatus.Canceled,
            "The session refresh was canceled.",
            null,
            connectionGeneration,
            Array.Empty<OracleSessionInfo>());

    public static SessionQueryResult Stale(long connectionGeneration) =>
        new(
            SessionQueryStatus.Stale,
            "The session refresh was discarded because the connection changed.",
            null,
            connectionGeneration,
            Array.Empty<OracleSessionInfo>());

    public static SessionQueryResult TimedOut(long connectionGeneration) =>
        new(
            SessionQueryStatus.TimedOut,
            "The session query timed out.",
            null,
            connectionGeneration,
            Array.Empty<OracleSessionInfo>());

    public static SessionQueryResult Failed(string safeMessage, long connectionGeneration) =>
        new(
            SessionQueryStatus.Failed,
            safeMessage,
            null,
            connectionGeneration,
            Array.Empty<OracleSessionInfo>());
}

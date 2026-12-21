namespace OracleTracer.Connection;

public enum ConnectionAttemptStatus
{
    Success,
    Canceled,
    TimedOut,
    Failed,
    Busy,
    AlreadyConnected
}

public sealed class ConnectionAttemptResult
{
    private ConnectionAttemptResult(ConnectionAttemptStatus status, string message, DatabaseIdentity? identity)
    {
        Status = status;
        Message = message;
        Identity = identity;
    }

    public ConnectionAttemptStatus Status { get; }
    public string Message { get; }
    public DatabaseIdentity? Identity { get; }

    public bool IsSuccess => Status == ConnectionAttemptStatus.Success;

    public static ConnectionAttemptResult Success(DatabaseIdentity identity) =>
        new(ConnectionAttemptStatus.Success, "Connected to " + identity.DisplayText + ".", identity);

    public static ConnectionAttemptResult Canceled() =>
        new(ConnectionAttemptStatus.Canceled, "The connection attempt was canceled.", null);

    public static ConnectionAttemptResult TimedOut() =>
        new(ConnectionAttemptStatus.TimedOut, "The connection attempt timed out.", null);

    public static ConnectionAttemptResult Failed(string safeMessage) =>
        new(ConnectionAttemptStatus.Failed, safeMessage, null);

    public static ConnectionAttemptResult Busy() =>
        new(ConnectionAttemptStatus.Busy, "A connection attempt is already in progress.", null);

    public static ConnectionAttemptResult AlreadyConnected(DatabaseIdentity identity) =>
        new(ConnectionAttemptStatus.AlreadyConnected, "Already connected to " + identity.DisplayText + ".", identity);
}

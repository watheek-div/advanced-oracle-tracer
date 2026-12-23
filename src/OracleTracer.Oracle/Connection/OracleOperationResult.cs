using System;

namespace OracleTracer.Connection;

public enum OracleOperationStatus
{
    Success = 0,
    NotConnected = 1,
    StaleConnection = 2,
    Busy = 3,
    Canceled = 4,
    TimedOut = 5,
    Failed = 6
}

public sealed class OracleOperationResult<T>
{
    private OracleOperationResult(
        OracleOperationStatus status,
        string message,
        long connectionGeneration,
        T value,
        bool isConnectionLoss,
        bool isSessionMissing,
        bool isDefinitiveEnableRejection)
    {
        Status = status;
        Message = message;
        ConnectionGeneration = connectionGeneration;
        Value = value;
        IsConnectionLoss = isConnectionLoss;
        IsSessionMissing = isSessionMissing;
        IsDefinitiveEnableRejection = isDefinitiveEnableRejection;
    }

    public OracleOperationStatus Status { get; }
    public string Message { get; }
    public long ConnectionGeneration { get; }
    public T Value { get; }
    public bool IsConnectionLoss { get; }
    public bool IsSessionMissing { get; }
    public bool IsDefinitiveEnableRejection { get; }

    public bool IsSuccess => Status == OracleOperationStatus.Success;

    public static OracleOperationResult<T> Success(long connectionGeneration, T value, string message = "") =>
        new(OracleOperationStatus.Success, message, connectionGeneration, value, false, false, false);

    public static OracleOperationResult<T> NotConnected() =>
        new(OracleOperationStatus.NotConnected, "Not connected to an Oracle database.", 0, default!, true, false, false);

    public static OracleOperationResult<T> StaleConnection(long connectionGeneration) =>
        new(OracleOperationStatus.StaleConnection, "The Oracle connection changed before the operation completed.", connectionGeneration, default!, true, false, false);

    public static OracleOperationResult<T> Busy(long connectionGeneration) =>
        new(OracleOperationStatus.Busy, "Another database operation is already running on this connection.", connectionGeneration, default!, false, false, false);

    public static OracleOperationResult<T> Canceled(long connectionGeneration, string message) =>
        new(OracleOperationStatus.Canceled, message, connectionGeneration, default!, false, false, false);

    public static OracleOperationResult<T> TimedOut(long connectionGeneration, string message) =>
        new(OracleOperationStatus.TimedOut, message, connectionGeneration, default!, false, false, false);

    public static OracleOperationResult<T> Failed(
        long connectionGeneration,
        string safeMessage,
        bool isConnectionLoss = false,
        bool isSessionMissing = false,
        bool isDefinitiveEnableRejection = false) =>
        new(
            OracleOperationStatus.Failed,
            safeMessage,
            connectionGeneration,
            default!,
            isConnectionLoss,
            isSessionMissing,
            isDefinitiveEnableRejection);
}

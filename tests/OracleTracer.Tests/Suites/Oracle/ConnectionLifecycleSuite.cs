using System;
using System.Diagnostics;
using System.Threading;
using System.Threading.Tasks;
using OracleTracer.Connection;
using OracleTracer.Tests.Support;
using OracleTracer.Tests.TestDoubles.Oracle;

namespace OracleTracer.Tests.Suites.Oracle;

internal static class ConnectionLifecycleSuite
{
    public static async Task TestConnectSuccess()
    {
        var connection = new FakeOracleConnection(new DatabaseIdentity("TESTDB", "TESTINST"));
        var connector = new FakeOracleConnector((_, _) => Task.FromResult<IOracleDatabaseConnection>(connection));
        using var coordinator = new ConnectionCoordinator(connector);

        ConnectionAttemptResult result = await TestWait.WithTimeout(
            coordinator.ConnectAsync(SyntheticConnectionData.CreateSettings(), TimeSpan.FromSeconds(2), CancellationToken.None),
            2000);

        TestAssert.Equal(ConnectionAttemptStatus.Success, result.Status);
        TestAssert.True(coordinator.IsConnected, "Coordinator should be connected.");
        TestAssert.Equal("TESTDB", coordinator.Identity!.DatabaseName);
        TestAssert.Equal("TESTINST", coordinator.Identity!.InstanceName);

        await TestWait.WithTimeout(coordinator.DisconnectAsync(), 2000);

        TestAssert.True(!coordinator.IsConnected, "Coordinator should be disconnected.");
        TestAssert.Equal(1, connection.DisposeCount);
        TestAssert.Equal(1, connection.CloseCount);
    }

    public static async Task TestConnectionFailure()
    {
        var connector = new FakeOracleConnector((_, _) =>
            Task.FromException<IOracleDatabaseConnection>(new InvalidOperationException(
                "login failed for tester with password=S3cret!Value on db.example.test")));
        using var coordinator = new ConnectionCoordinator(connector);

        ConnectionAttemptResult result = await TestWait.WithTimeout(
            coordinator.ConnectAsync(SyntheticConnectionData.CreateSettings(), TimeSpan.FromSeconds(2), CancellationToken.None),
            2000);

        TestAssert.Equal(ConnectionAttemptStatus.Failed, result.Status);
        TestAssert.True(!result.Message.Contains("S3cret"), "Failure message must not include a password.");
        TestAssert.True(!result.Message.Contains("db.example.test"), "Failure message must not include raw endpoint details.");
        TestAssert.True(!coordinator.IsConnected, "Coordinator should remain disconnected.");
    }

    public static async Task TestCancelDuringPendingOpen()
    {
        var source = new TaskCompletionSource<IOracleDatabaseConnection>(TaskCreationOptions.RunContinuationsAsynchronously);
        var connector = new FakeOracleConnector((_, _) => source.Task);
        using var coordinator = new ConnectionCoordinator(connector);
        using var cancellation = new CancellationTokenSource();

        Task<ConnectionAttemptResult> connectTask = coordinator.ConnectAsync(
            SyntheticConnectionData.CreateSettings(),
            TimeSpan.FromSeconds(10),
            cancellation.Token);

        await Task.Delay(30);
        TestAssert.True(coordinator.IsConnecting, "Coordinator should be connecting.");

        cancellation.Cancel();
        ConnectionAttemptResult result = await TestWait.WithTimeout(connectTask, 2000);

        TestAssert.Equal(ConnectionAttemptStatus.Canceled, result.Status);
        TestAssert.True(!coordinator.IsConnected, "Cancelled attempt must not connect.");

        var lateConnection = new FakeOracleConnection(new DatabaseIdentity("LATE", "LATEINST"));
        source.SetResult(lateConnection);
        await TestWait.WithTimeout(coordinator.PendingCleanup, 2000);

        TestAssert.Equal(1, lateConnection.DisposeCount);
        TestAssert.True(!coordinator.IsConnected, "Late completion must not leave a connection open.");
    }

    public static async Task TestTimeoutDuringPendingOpen()
    {
        var source = new TaskCompletionSource<IOracleDatabaseConnection>(TaskCreationOptions.RunContinuationsAsynchronously);
        var connector = new FakeOracleConnector((_, _) => source.Task);
        using var coordinator = new ConnectionCoordinator(connector);

        ConnectionAttemptResult result = await TestWait.WithTimeout(
            coordinator.ConnectAsync(SyntheticConnectionData.CreateSettings(), TimeSpan.FromMilliseconds(70), CancellationToken.None),
            2000);

        TestAssert.Equal(ConnectionAttemptStatus.TimedOut, result.Status);
        TestAssert.True(!coordinator.IsConnected, "Timed out attempt must not connect.");

        var lateConnection = new FakeOracleConnection(new DatabaseIdentity("LATE", "LATEINST"));
        source.SetResult(lateConnection);
        await TestWait.WithTimeout(coordinator.PendingCleanup, 2000);

        TestAssert.Equal(1, lateConnection.DisposeCount);
        TestAssert.True(!coordinator.IsConnected, "Late completion after timeout must not leak.");
    }

    public static async Task TestDisconnectDuringPendingOpen()
    {
        var source = new TaskCompletionSource<IOracleDatabaseConnection>(TaskCreationOptions.RunContinuationsAsynchronously);
        var connector = new FakeOracleConnector((_, _) => source.Task);
        using var coordinator = new ConnectionCoordinator(connector);

        Task<ConnectionAttemptResult> connectTask = coordinator.ConnectAsync(
            SyntheticConnectionData.CreateSettings(),
            TimeSpan.FromSeconds(10),
            CancellationToken.None);

        await Task.Delay(30);
        await TestWait.WithTimeout(coordinator.DisconnectAsync(), 2000);

        ConnectionAttemptResult result = await TestWait.WithTimeout(connectTask, 2000);
        TestAssert.Equal(ConnectionAttemptStatus.Canceled, result.Status);

        var lateConnection = new FakeOracleConnection(new DatabaseIdentity("LATE", "LATEINST"));
        source.SetResult(lateConnection);
        await TestWait.WithTimeout(coordinator.PendingCleanup, 2000);

        TestAssert.Equal(1, lateConnection.DisposeCount);
        TestAssert.True(!coordinator.IsConnected, "Disconnect must prevent late connection use.");
    }

    public static async Task TestConcurrentConnect()
    {
        var source = new TaskCompletionSource<IOracleDatabaseConnection>(TaskCreationOptions.RunContinuationsAsynchronously);
        var connector = new FakeOracleConnector((_, _) => source.Task);
        using var coordinator = new ConnectionCoordinator(connector);

        Task<ConnectionAttemptResult> firstTask = coordinator.ConnectAsync(
            SyntheticConnectionData.CreateSettings(),
            TimeSpan.FromSeconds(10),
            CancellationToken.None);

        await Task.Delay(30);
        ConnectionAttemptResult secondResult = await coordinator.ConnectAsync(
            SyntheticConnectionData.CreateSettings(),
            TimeSpan.FromSeconds(10),
            CancellationToken.None);

        TestAssert.Equal(ConnectionAttemptStatus.Busy, secondResult.Status);

        coordinator.Cancel();
        ConnectionAttemptResult firstResult = await TestWait.WithTimeout(firstTask, 2000);
        TestAssert.Equal(ConnectionAttemptStatus.Canceled, firstResult.Status);

        source.TrySetCanceled();
        await TestWait.WithTimeout(coordinator.PendingCleanup, 2000);
    }

    public static async Task TestDisposeWhileConnected()
    {
        var connection = new FakeOracleConnection(new DatabaseIdentity("TESTDB", "TESTINST"));
        var connector = new FakeOracleConnector((_, _) => Task.FromResult<IOracleDatabaseConnection>(connection));
        var coordinator = new ConnectionCoordinator(connector);

        ConnectionAttemptResult result = await TestWait.WithTimeout(
            coordinator.ConnectAsync(SyntheticConnectionData.CreateSettings(), TimeSpan.FromSeconds(2), CancellationToken.None),
            2000);
        TestAssert.Equal(ConnectionAttemptStatus.Success, result.Status);

        coordinator.Dispose();

        TestAssert.True(!coordinator.IsConnected, "Disposed coordinator must not report connected.");
        await TestWait.WithTimeout(coordinator.PendingCleanup, 2000);

        TestAssert.Equal(1, connection.DisposeCount);
    }

    public static async Task TestSynchronousBlockingOpenTimesOut()
    {
        using var release = new ManualResetEventSlim(false);
        var lateConnection = new FakeOracleConnection(new DatabaseIdentity("LATE", "LATEINST"));
        var connector = new SynchronouslyBlockingConnector(lateConnection, release, 5000);
        using var coordinator = new ConnectionCoordinator(connector);

        var stopwatch = Stopwatch.StartNew();
        ConnectionAttemptResult result = await TestWait.WithTimeout(
            coordinator.ConnectAsync(
                SyntheticConnectionData.CreateSettings(),
                TimeSpan.FromMilliseconds(120),
                CancellationToken.None),
            2000);
        stopwatch.Stop();

        TestAssert.Equal(ConnectionAttemptStatus.TimedOut, result.Status);
        TestAssert.True(stopwatch.ElapsedMilliseconds < 1500, "ConnectAsync must not block on a synchronous open.");
        TestAssert.True(connector.WaitForOpenStart(2000), "OpenAsync should start on a background thread.");
        TestAssert.True(!coordinator.IsConnected, "Timed out attempt must not connect.");

        release.Set();
        await TestWait.WithTimeout(coordinator.PendingCleanup, 3000);

        TestAssert.Equal(1, connector.OpenCallCount);
        TestAssert.Equal(1, lateConnection.DisposeCount);
        TestAssert.True(!coordinator.IsConnected, "Late completion after timeout must not leak.");
    }

    public static async Task TestCancelDuringSynchronousBlockingOpen()
    {
        using var release = new ManualResetEventSlim(false);
        var lateConnection = new FakeOracleConnection(new DatabaseIdentity("LATE", "LATEINST"));
        var connector = new SynchronouslyBlockingConnector(lateConnection, release, 5000);
        using var coordinator = new ConnectionCoordinator(connector);
        using var cancellation = new CancellationTokenSource();

        var stopwatch = Stopwatch.StartNew();
        Task<ConnectionAttemptResult> connectTask = coordinator.ConnectAsync(
            SyntheticConnectionData.CreateSettings(),
            TimeSpan.FromSeconds(10),
            cancellation.Token);

        TestAssert.True(connector.WaitForOpenStart(2000), "OpenAsync should start on a background thread.");
        cancellation.Cancel();

        ConnectionAttemptResult result = await TestWait.WithTimeout(connectTask, 2000);
        stopwatch.Stop();

        TestAssert.Equal(ConnectionAttemptStatus.Canceled, result.Status);
        TestAssert.True(stopwatch.ElapsedMilliseconds < 1500, "Cancel must return while the open call is synchronously blocked.");
        TestAssert.True(!coordinator.IsConnected, "Cancelled attempt must not connect.");

        release.Set();
        await TestWait.WithTimeout(coordinator.PendingCleanup, 3000);

        TestAssert.Equal(1, lateConnection.DisposeCount);
        TestAssert.True(!coordinator.IsConnected, "Late completion after cancel must not leak.");
    }

    public static async Task TestPreCanceledToken()
    {
        using var cancellation = new CancellationTokenSource();
        cancellation.Cancel();

        var connection = new FakeOracleConnection(new DatabaseIdentity("LATE", "LATEINST"));
        var connector = new FakeOracleConnector((_, _) => Task.FromResult<IOracleDatabaseConnection>(connection));
        using var coordinator = new ConnectionCoordinator(connector);

        ConnectionAttemptResult result = await TestWait.WithTimeout(
            coordinator.ConnectAsync(
                SyntheticConnectionData.CreateSettings(),
                TimeSpan.FromMilliseconds(50),
                cancellation.Token),
            2000);

        TestAssert.Equal(ConnectionAttemptStatus.Canceled, result.Status);
        TestAssert.True(!coordinator.IsConnected, "Pre-canceled attempt must not connect.");

        await TestWait.WithTimeout(coordinator.PendingCleanup, 2000);
        TestAssert.Equal(1, connection.DisposeCount);
    }

    public static async Task TestDisposeDoesNotBlockOnSynchronousClose()
    {
        using var releaseClose = new ManualResetEventSlim(false);
        var connection = new BlockingCloseConnection(
            new DatabaseIdentity("TESTDB", "TESTINST"),
            releaseClose,
            5000);
        var connector = new FakeOracleConnector((_, _) => Task.FromResult<IOracleDatabaseConnection>(connection));
        var coordinator = new ConnectionCoordinator(connector);

        ConnectionAttemptResult result = await TestWait.WithTimeout(
            coordinator.ConnectAsync(SyntheticConnectionData.CreateSettings(), TimeSpan.FromSeconds(2), CancellationToken.None),
            2000);
        TestAssert.Equal(ConnectionAttemptStatus.Success, result.Status);

        var stopwatch = Stopwatch.StartNew();
        coordinator.Dispose();
        stopwatch.Stop();

        TestAssert.True(stopwatch.ElapsedMilliseconds < 1500, "Dispose must not synchronously close the database connection.");
        TestAssert.True(!coordinator.IsConnected, "Disposed coordinator must not report connected.");

        releaseClose.Set();
        await TestWait.WithTimeout(coordinator.PendingCleanup, 3000);

        TestAssert.Equal(1, connection.CloseCount);
        TestAssert.Equal(1, connection.DisposeCount);
    }

    public static async Task TestConnectRejectedWhileDisconnecting()
    {
        using var releaseClose = new ManualResetEventSlim(false);
        var connection = new BlockingCloseConnection(
            new DatabaseIdentity("TESTDB", "TESTINST"),
            releaseClose,
            5000);
        var connector = new FakeOracleConnector((_, _) => Task.FromResult<IOracleDatabaseConnection>(connection));
        using var coordinator = new ConnectionCoordinator(connector);

        ConnectionAttemptResult result = await TestWait.WithTimeout(
            coordinator.ConnectAsync(SyntheticConnectionData.CreateSettings(), TimeSpan.FromSeconds(2), CancellationToken.None),
            2000);
        TestAssert.Equal(ConnectionAttemptStatus.Success, result.Status);

        Task firstDisconnect = coordinator.DisconnectAsync();
        TestAssert.True(coordinator.IsDisconnecting, "Disconnect should be marked in progress.");
        TestAssert.True(!coordinator.IsConnected, "Disconnecting coordinator must not report connected.");

        ConnectionAttemptResult connectResult = await TestWait.WithTimeout(
            coordinator.ConnectAsync(SyntheticConnectionData.CreateSettings(), TimeSpan.FromSeconds(2), CancellationToken.None),
            2000);
        TestAssert.Equal(ConnectionAttemptStatus.Busy, connectResult.Status);

        Task secondDisconnect = coordinator.DisconnectAsync();
        releaseClose.Set();

        await TestWait.WithTimeout(firstDisconnect, 3000);
        await TestWait.WithTimeout(secondDisconnect, 3000);

        TestAssert.True(!coordinator.IsDisconnecting, "Disconnecting state should clear after close completes.");
        TestAssert.Equal(1, connection.DisposeCount);
    }
}

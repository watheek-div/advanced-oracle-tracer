using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using OracleTracer.Connection;
using OracleTracer.Sessions;
using OracleTracer.Tests.Support;
using OracleTracer.Tests.TestDoubles.Oracle;

namespace OracleTracer.Tests.Suites.Oracle;

internal static class SessionQuerySuite
{
    public static void TestSessionQueryErrorMapping()
    {
        string ora942 = OracleConnectionErrorMapper.MapSessionQueryOracleNumber(942);
        TestAssert.True(ora942.Contains("ORA-00942"), "ORA-00942 privilege mapping missing.");
        TestAssert.True(ora942.Contains("V_$SESSION"), "ORA-00942 should explain required V_$SESSION grant.");

        string ora1031 = OracleConnectionErrorMapper.MapSessionQueryOracleNumber(1031);
        TestAssert.True(ora1031.Contains("ORA-01031"), "ORA-01031 privilege mapping missing.");
        TestAssert.True(ora1031.Contains("V_$PROCESS"), "ORA-01031 should explain required V_$PROCESS grant.");

        TestAssert.True(OracleConnectionErrorMapper.MapSessionQueryOracleNumber(904).Contains("ORA-00904"), "ORA-00904 mapping missing.");
        TestAssert.True(OracleConnectionErrorMapper.MapSessionQueryOracleNumber(1012).Contains("ORA-01012"), "ORA-01012 mapping missing.");
        TestAssert.True(OracleConnectionErrorMapper.MapSessionQueryOracleNumber(3113).Contains("ORA-03113"), "ORA-03113 mapping missing.");
        TestAssert.True(OracleConnectionErrorMapper.MapSessionQueryOracleNumber(3114).Contains("ORA-03114"), "ORA-03114 mapping missing.");
        TestAssert.True(OracleConnectionErrorMapper.MapSessionQueryOracleNumber(3135).Contains("ORA-03135"), "ORA-03135 mapping missing.");
        TestAssert.True(OracleConnectionErrorMapper.MapSessionQueryOracleNumber(99999).Contains("ORA-99999"), "Fallback session ORA mapping missing.");

        const string rawMessage = "password=S3cret!Value host=db.example.test user=tester";
        string mapped = OracleConnectionErrorMapper.ToSafeSessionQueryMessage(new InvalidOperationException(rawMessage));
        TestAssert.True(!mapped.Contains("S3cret"), "Session error must not include a password.");
        TestAssert.True(!mapped.Contains("db.example.test"), "Session error must not include raw host details.");

        string networkMapped = OracleConnectionErrorMapper.ToSafeSessionQueryMessage(new IOException(rawMessage));
        TestAssert.True(!networkMapped.Contains("S3cret"), "Session network error must not include a password.");
    }

    public static async Task TestSessionRefreshSuccessAndMissingProcessData()
    {
        var sessions = new[]
        {
            new OracleSessionInfo(12, 345, "APP_USER", "workstation-1", "app.exe", "ACTIVE", "abc123def4567", "ENABLED", "/u01/trace/inst_ora_1234.trc"),
            new OracleSessionInfo(15, 678, "REPORT_USER", "workstation-2", "report.exe", "INACTIVE", null, "DISABLED", null)
        };

        var connection = new FakeOracleConnection(
            new DatabaseIdentity("TESTDB", "TESTINST"),
            _ => Task.FromResult<IReadOnlyList<OracleSessionInfo>>(sessions));
        var connector = new FakeOracleConnector((_, _) => Task.FromResult<IOracleDatabaseConnection>(connection));
        using var coordinator = new ConnectionCoordinator(connector);

        ConnectionAttemptResult connect = await TestWait.WithTimeout(
            coordinator.ConnectAsync(SyntheticConnectionData.CreateSettings(), TimeSpan.FromSeconds(2), CancellationToken.None),
            2000);
        TestAssert.Equal(ConnectionAttemptStatus.Success, connect.Status);

        SessionQueryResult result = await TestWait.WithTimeout(
            coordinator.RefreshSessionsAsync(TimeSpan.FromSeconds(2), CancellationToken.None),
            2000);

        TestAssert.Equal(SessionQueryStatus.Success, result.Status);
        TestAssert.Equal(2, result.Sessions.Count);
        TestAssert.Equal("Active", result.Sessions[0].Status);
        TestAssert.Equal("Enabled", result.Sessions[0].SqlTrace);
        TestAssert.Equal("/u01/trace/inst_ora_1234.trc", result.Sessions[0].TraceFile);
        TestAssert.Equal("Inactive", result.Sessions[1].Status);
        TestAssert.Equal("Disabled", result.Sessions[1].SqlTrace);
        TestAssert.Equal(string.Empty, result.Sessions[1].TraceFile);
        TestAssert.Equal(string.Empty, result.Sessions[1].SqlId);
    }

    public static async Task TestSessionRefreshFailureIsSafe()
    {
        var connection = new FakeOracleConnection(
            new DatabaseIdentity("TESTDB", "TESTINST"),
            _ => Task.FromException<IReadOnlyList<OracleSessionInfo>>(
                new InvalidOperationException("ORA-00942 password=S3cret!Value host=db.example.test")));
        var connector = new FakeOracleConnector((_, _) => Task.FromResult<IOracleDatabaseConnection>(connection));
        using var coordinator = new ConnectionCoordinator(connector);

        await TestWait.WithTimeout(
            coordinator.ConnectAsync(SyntheticConnectionData.CreateSettings(), TimeSpan.FromSeconds(2), CancellationToken.None),
            2000);

        SessionQueryResult result = await TestWait.WithTimeout(
            coordinator.RefreshSessionsAsync(TimeSpan.FromSeconds(2), CancellationToken.None),
            2000);

        TestAssert.Equal(SessionQueryStatus.Failed, result.Status);
        TestAssert.True(!result.Message.Contains("S3cret"), "Refresh failure must not leak passwords.");
        TestAssert.True(!result.Message.Contains("db.example.test"), "Refresh failure must not leak host details.");
    }

    public static async Task TestOverlappingSessionRefreshReportsBusy()
    {
        using var started = new ManualResetEventSlim(false);
        var source = new TaskCompletionSource<IReadOnlyList<OracleSessionInfo>>(TaskCreationOptions.RunContinuationsAsynchronously);
        var connection = new FakeOracleConnection(
            new DatabaseIdentity("TESTDB", "TESTINST"),
            _ =>
            {
                started.Set();
                return source.Task;
            });
        var connector = new FakeOracleConnector((_, _) => Task.FromResult<IOracleDatabaseConnection>(connection));
        using var coordinator = new ConnectionCoordinator(connector);

        await TestWait.WithTimeout(
            coordinator.ConnectAsync(SyntheticConnectionData.CreateSettings(), TimeSpan.FromSeconds(2), CancellationToken.None),
            2000);

        Task<SessionQueryResult> firstTask = coordinator.RefreshSessionsAsync(TimeSpan.FromSeconds(5), CancellationToken.None);
        TestAssert.True(started.Wait(2000), "First refresh should start.");

        SessionQueryResult secondResult = await TestWait.WithTimeout(
            coordinator.RefreshSessionsAsync(TimeSpan.FromSeconds(5), CancellationToken.None),
            2000);
        TestAssert.Equal(SessionQueryStatus.Busy, secondResult.Status);
        TestAssert.Equal(1, connection.ListSessionsCallCount);

        source.SetResult(Array.Empty<OracleSessionInfo>());
        SessionQueryResult firstResult = await TestWait.WithTimeout(firstTask, 2000);
        TestAssert.Equal(SessionQueryStatus.Success, firstResult.Status);
        TestAssert.True(!coordinator.IsRefreshingSessions, "Refresh flag should clear after completion.");
    }

    public static async Task TestSynchronousBlockingSessionQueryTimesOutWithoutBlocking()
    {
        using var started = new ManualResetEventSlim(false);
        using var release = new ManualResetEventSlim(false);
        using var stateCleared = new ManualResetEventSlim(false);

        var connection = new FakeOracleConnection(
            new DatabaseIdentity("TESTDB", "TESTINST"),
            _ =>
            {
                started.Set();
                release.Wait(5000);
                return Task.FromResult<IReadOnlyList<OracleSessionInfo>>(Array.Empty<OracleSessionInfo>());
            });
        var connector = new FakeOracleConnector((_, _) => Task.FromResult<IOracleDatabaseConnection>(connection));
        using var coordinator = new ConnectionCoordinator(connector);
        coordinator.RefreshStateChanged += (_, _) =>
        {
            if (!coordinator.IsRefreshingSessions)
            {
                stateCleared.Set();
            }
        };

        await TestWait.WithTimeout(
            coordinator.ConnectAsync(SyntheticConnectionData.CreateSettings(), TimeSpan.FromSeconds(2), CancellationToken.None),
            2000);

        var stopwatch = Stopwatch.StartNew();
        SessionQueryResult result = await TestWait.WithTimeout(
            coordinator.RefreshSessionsAsync(TimeSpan.FromMilliseconds(120), CancellationToken.None),
            2000);
        stopwatch.Stop();

        TestAssert.Equal(SessionQueryStatus.TimedOut, result.Status);
        TestAssert.True(stopwatch.ElapsedMilliseconds < 1500, "Refresh must not block caller on synchronous provider.");
        TestAssert.True(started.Wait(2000), "Query should start on background thread.");
        TestAssert.True(coordinator.IsRefreshingSessions, "Connection should remain marked busy while timed-out query finishes.");

        SessionQueryResult overlapping = await TestWait.WithTimeout(
            coordinator.RefreshSessionsAsync(TimeSpan.FromSeconds(2), CancellationToken.None),
            2000);
        TestAssert.Equal(SessionQueryStatus.Busy, overlapping.Status);
        TestAssert.Equal(1, connection.ListSessionsCallCount);

        release.Set();
        await TestWait.WithTimeout(coordinator.PendingCleanup, 3000);
        TestAssert.True(stateCleared.Wait(2000), "Coordinator should notify when the timed-out query finishes.");
        TestAssert.True(!coordinator.IsRefreshingSessions, "Refresh flag should clear once background query exits.");
        TestAssert.Equal(0, connection.DisposeCount);
    }

    public static async Task TestDisconnectDuringBlockingSessionQueryDefersDispose()
    {
        using var started = new ManualResetEventSlim(false);
        using var release = new ManualResetEventSlim(false);

        var connection = new FakeOracleConnection(
            new DatabaseIdentity("TESTDB", "TESTINST"),
            _ =>
            {
                started.Set();
                release.Wait(5000);
                return Task.FromResult<IReadOnlyList<OracleSessionInfo>>(new[]
                {
                    new OracleSessionInfo(1, 1, "STALE", "host", "prog", "ACTIVE", null, "DISABLED", null)
                });
            });
        var connector = new FakeOracleConnector((_, _) => Task.FromResult<IOracleDatabaseConnection>(connection));
        using var coordinator = new ConnectionCoordinator(connector);

        await TestWait.WithTimeout(
            coordinator.ConnectAsync(SyntheticConnectionData.CreateSettings(), TimeSpan.FromSeconds(2), CancellationToken.None),
            2000);

        Task<SessionQueryResult> refreshTask = coordinator.RefreshSessionsAsync(TimeSpan.FromSeconds(10), CancellationToken.None);
        TestAssert.True(started.Wait(2000), "Session query should start.");

        var stopwatch = Stopwatch.StartNew();
        await TestWait.WithTimeout(coordinator.DisconnectAsync(), 2000);
        stopwatch.Stop();

        TestAssert.True(stopwatch.ElapsedMilliseconds < 1500, "Disconnect must not hang on a blocked session query.");
        TestAssert.True(!coordinator.IsConnected, "Coordinator should report disconnected immediately.");
        TestAssert.Equal(0, connection.DisposeCount);

        SessionQueryResult refreshResult = await TestWait.WithTimeout(refreshTask, 2000);
        TestAssert.Equal(SessionQueryStatus.Stale, refreshResult.Status);

        release.Set();
        await TestWait.WithTimeout(coordinator.PendingCleanup, 3000);

        TestAssert.True(!connection.DisposedDuringListSessions, "Connection must not be closed or disposed while query executes.");
        TestAssert.Equal(1, connection.CloseCount);
        TestAssert.Equal(1, connection.DisposeCount);
    }

    public static async Task TestStaleRefreshAfterReconnectIsRejected()
    {
        using var started1 = new ManualResetEventSlim(false);
        var staleSource = new TaskCompletionSource<IReadOnlyList<OracleSessionInfo>>(TaskCreationOptions.RunContinuationsAsynchronously);

        var conn1 = new FakeOracleConnection(
            new DatabaseIdentity("TESTDB", "TESTINST"),
            _ =>
            {
                started1.Set();
                return staleSource.Task;
            });

        var conn2 = new FakeOracleConnection(
            new DatabaseIdentity("TESTDB", "TESTINST"),
            _ => Task.FromResult<IReadOnlyList<OracleSessionInfo>>(new[]
            {
                new OracleSessionInfo(99, 10, "NEW_USER", "ws-new", "app.exe", "ACTIVE", null, "ENABLED", null)
            }));

        int openCount = 0;
        var connector = new FakeOracleConnector((_, _) =>
        {
            int call = Interlocked.Increment(ref openCount);
            return Task.FromResult<IOracleDatabaseConnection>(call == 1 ? conn1 : conn2);
        });

        using var coordinator = new ConnectionCoordinator(connector);

        await TestWait.WithTimeout(
            coordinator.ConnectAsync(SyntheticConnectionData.CreateSettings(), TimeSpan.FromSeconds(2), CancellationToken.None),
            2000);
        long firstGeneration = coordinator.ConnectionGeneration;

        Task<SessionQueryResult> staleRefresh = coordinator.RefreshSessionsAsync(TimeSpan.FromSeconds(10), CancellationToken.None);
        TestAssert.True(started1.Wait(2000), "First connection refresh should start.");

        await TestWait.WithTimeout(coordinator.DisconnectAsync(), 2000);

        ConnectionAttemptResult reconnect = await TestWait.WithTimeout(
            coordinator.ConnectAsync(SyntheticConnectionData.CreateSettings(), TimeSpan.FromSeconds(2), CancellationToken.None),
            2000);
        TestAssert.Equal(ConnectionAttemptStatus.Success, reconnect.Status);
        TestAssert.True(coordinator.ConnectionGeneration != firstGeneration, "Reconnect must advance connection generation.");

        SessionQueryResult freshResult = await TestWait.WithTimeout(
            coordinator.RefreshSessionsAsync(TimeSpan.FromSeconds(2), CancellationToken.None),
            2000);
        TestAssert.Equal(SessionQueryStatus.Success, freshResult.Status);
        TestAssert.Equal(1, freshResult.Sessions.Count);
        TestAssert.Equal(99, freshResult.Sessions[0].Sid);

        staleSource.SetResult(new[]
        {
            new OracleSessionInfo(1, 1, "OLD_USER", "ws-old", "old.exe", "ACTIVE", null, "DISABLED", null)
        });
        SessionQueryResult staleResult = await TestWait.WithTimeout(staleRefresh, 2000);
        TestAssert.Equal(SessionQueryStatus.Stale, staleResult.Status);

        await TestWait.WithTimeout(coordinator.PendingCleanup, 3000);
        TestAssert.True(!conn1.DisposedDuringListSessions, "Old connection must not be disposed while old query executes.");
        TestAssert.Equal(1, conn1.DisposeCount);
        TestAssert.Equal(0, conn2.DisposeCount);
        TestAssert.True(coordinator.IsConnected, "Reconnect connection must stay active.");
    }

    public static async Task TestDisposeDuringBlockingSessionQueryDoesNotBlockOrRace()
    {
        using var started = new ManualResetEventSlim(false);
        using var release = new ManualResetEventSlim(false);

        var connection = new FakeOracleConnection(
            new DatabaseIdentity("TESTDB", "TESTINST"),
            _ =>
            {
                started.Set();
                release.Wait(5000);
                return Task.FromResult<IReadOnlyList<OracleSessionInfo>>(Array.Empty<OracleSessionInfo>());
            });
        var connector = new FakeOracleConnector((_, _) => Task.FromResult<IOracleDatabaseConnection>(connection));
        var coordinator = new ConnectionCoordinator(connector);

        await TestWait.WithTimeout(
            coordinator.ConnectAsync(SyntheticConnectionData.CreateSettings(), TimeSpan.FromSeconds(2), CancellationToken.None),
            2000);

        Task<SessionQueryResult> refreshTask = coordinator.RefreshSessionsAsync(TimeSpan.FromSeconds(10), CancellationToken.None);
        TestAssert.True(started.Wait(2000), "Session query should start.");

        var stopwatch = Stopwatch.StartNew();
        coordinator.Dispose();
        stopwatch.Stop();

        TestAssert.True(stopwatch.ElapsedMilliseconds < 1500, "Dispose must not synchronously wait on a blocked session query.");
        TestAssert.True(!coordinator.IsConnected, "Disposed coordinator must report disconnected.");
        TestAssert.Equal(0, connection.DisposeCount);

        SessionQueryResult result = await TestWait.WithTimeout(refreshTask, 2000);
        TestAssert.Equal(SessionQueryStatus.Stale, result.Status);

        release.Set();
        await TestWait.WithTimeout(coordinator.PendingCleanup, 3000);

        TestAssert.True(!connection.DisposedDuringListSessions, "Dispose must wait until query exits before disposing connection.");
        TestAssert.Equal(1, connection.CloseCount);
        TestAssert.Equal(1, connection.DisposeCount);
    }

    public static async Task TestPreCanceledSessionRefreshCancelsWithoutQuery()
    {
        var connection = new FakeOracleConnection(new DatabaseIdentity("TESTDB", "TESTINST"));
        var connector = new FakeOracleConnector((_, _) => Task.FromResult<IOracleDatabaseConnection>(connection));
        using var coordinator = new ConnectionCoordinator(connector);
        using var cancellation = new CancellationTokenSource();
        cancellation.Cancel();

        await TestWait.WithTimeout(
            coordinator.ConnectAsync(SyntheticConnectionData.CreateSettings(), TimeSpan.FromSeconds(2), CancellationToken.None),
            2000);

        SessionQueryResult result = await TestWait.WithTimeout(
            coordinator.RefreshSessionsAsync(TimeSpan.FromSeconds(2), cancellation.Token),
            2000);

        TestAssert.Equal(SessionQueryStatus.Canceled, result.Status);
        TestAssert.Equal(0, connection.ListSessionsCallCount);
        TestAssert.Equal(0, connection.DisposeCount);
    }

    public static async Task TestSessionRefreshWhenDisconnectedReturnsNotConnected()
    {
        var connector = new FakeOracleConnector((_, _) =>
            Task.FromException<IOracleDatabaseConnection>(new InvalidOperationException("Should not connect")));
        using var coordinator = new ConnectionCoordinator(connector);

        SessionQueryResult result = await TestWait.WithTimeout(
            coordinator.RefreshSessionsAsync(TimeSpan.FromSeconds(2), CancellationToken.None),
            2000);

        TestAssert.Equal(SessionQueryStatus.NotConnected, result.Status);
    }

    public static void TestBlockingCancellationCallbackDoesNotBlockDisconnectOrRaceDispose()
    {
        SingleThreadTestContext.Run(async () =>
        {
            using var queryStarted = new ManualResetEventSlim(false);
            using var queryExited = new ManualResetEventSlim(false);
            using var cancelStarted = new ManualResetEventSlim(false);
            using var releaseCancel = new ManualResetEventSlim(false);
            var regGate = new object();
            CancellationTokenRegistration registration = default;
            int callerThreadId = Thread.CurrentThread.ManagedThreadId;
            int cancelThreadId = 0;
            int disposedDuringCancel = 0;

            FakeOracleConnection? connection = null;
            connection = new FakeOracleConnection(
                new DatabaseIdentity("TESTDB", "TESTINST"),
                ct =>
                {
                    CancellationTokenRegistration reg = ct.Register(() =>
                    {
                        Volatile.Write(ref cancelThreadId, Thread.CurrentThread.ManagedThreadId);
                        cancelStarted.Set();
                        releaseCancel.Wait(5000);
                        if (Volatile.Read(ref connection) is { } current &&
                            (current.CloseCount > 0 || current.DisposeCount > 0))
                        {
                            Volatile.Write(ref disposedDuringCancel, 1);
                        }
                    });
                    lock (regGate)
                    {
                        registration = reg;
                    }

                    queryStarted.Set();
                    cancelStarted.Wait(5000);
                    queryExited.Set();
                    return Task.FromResult<IReadOnlyList<OracleSessionInfo>>(Array.Empty<OracleSessionInfo>());
                });

            var connector = new FakeOracleConnector((_, _) => Task.FromResult<IOracleDatabaseConnection>(connection));
            using var coordinator = new ConnectionCoordinator(connector);
            try
            {
                await TestWait.WithTimeout(
                    coordinator.ConnectAsync(SyntheticConnectionData.CreateSettings(), TimeSpan.FromSeconds(2), CancellationToken.None),
                    2000);

                Task<SessionQueryResult> refreshTask = coordinator.RefreshSessionsAsync(TimeSpan.FromSeconds(10), CancellationToken.None);
                TestAssert.True(queryStarted.Wait(2000), "Session query should start.");

                var stopwatch = Stopwatch.StartNew();
                await TestWait.WithTimeout(coordinator.DisconnectAsync(), 2000);
                stopwatch.Stop();

                TestAssert.True(stopwatch.ElapsedMilliseconds < 1500, "Disconnect must not block on cancellation callbacks.");
                TestAssert.True(!coordinator.IsConnected, "Coordinator should report disconnected immediately.");
                TestAssert.True(cancelStarted.Wait(2000), "Cancellation callback should start on a worker thread.");
                TestAssert.True(Volatile.Read(ref cancelThreadId) != callerThreadId, "Cancellation callback must not run on caller thread.");

                SessionQueryResult refreshResult = await TestWait.WithTimeout(refreshTask, 2000);
                TestAssert.Equal(SessionQueryStatus.Stale, refreshResult.Status);
                TestAssert.True(queryExited.Wait(2000), "Session query should exit after cancellation starts.");

                await Task.Delay(30);
                TestAssert.Equal(0, connection.CloseCount);
                TestAssert.Equal(0, connection.DisposeCount);

                releaseCancel.Set();
                await TestWait.WithTimeout(coordinator.PendingCleanup, 3000);

                TestAssert.Equal(0, Volatile.Read(ref disposedDuringCancel));
                TestAssert.True(!connection.DisposedDuringListSessions, "Connection must not be disposed while query executes.");
                TestAssert.Equal(1, connection.CloseCount);
                TestAssert.Equal(1, connection.DisposeCount);
            }
            finally
            {
                cancelStarted.Set();
                releaseCancel.Set();
                lock (regGate)
                {
                    registration.Dispose();
                }
            }
        });
    }

    public static void TestBlockingCancellationCallbackDoesNotBlockCancelOrRaceSubsequentQuery()
    {
        SingleThreadTestContext.Run(async () =>
        {
            using var query1Started = new ManualResetEventSlim(false);
            using var query1Exited = new ManualResetEventSlim(false);
            using var cancelStarted = new ManualResetEventSlim(false);
            using var releaseCancel = new ManualResetEventSlim(false);
            using var stateCleared = new ManualResetEventSlim(false);
            var regGate = new object();
            CancellationTokenRegistration registration = default;
            int callerThreadId = Thread.CurrentThread.ManagedThreadId;
            int cancelThreadId = 0;
            int callCount = 0;

            var connection = new FakeOracleConnection(
                new DatabaseIdentity("TESTDB", "TESTINST"),
                ct =>
                {
                    int call = Interlocked.Increment(ref callCount);
                    if (call == 1)
                    {
                        CancellationTokenRegistration reg = ct.Register(() =>
                        {
                            Volatile.Write(ref cancelThreadId, Thread.CurrentThread.ManagedThreadId);
                            cancelStarted.Set();
                            releaseCancel.Wait(5000);
                        });
                        lock (regGate)
                        {
                            registration = reg;
                        }

                        query1Started.Set();
                        cancelStarted.Wait(5000);
                        query1Exited.Set();
                        return Task.FromResult<IReadOnlyList<OracleSessionInfo>>(Array.Empty<OracleSessionInfo>());
                    }

                    return Task.FromResult<IReadOnlyList<OracleSessionInfo>>(new[]
                    {
                        new OracleSessionInfo(7, 70, "AFTER_CANCEL", "ws-next", "app.exe", "ACTIVE", null, "DISABLED", null)
                    });
                });

            var connector = new FakeOracleConnector((_, _) => Task.FromResult<IOracleDatabaseConnection>(connection));
            using var coordinator = new ConnectionCoordinator(connector);
            coordinator.RefreshStateChanged += (_, _) =>
            {
                if (!coordinator.IsRefreshingSessions)
                {
                    stateCleared.Set();
                }
            };

            try
            {
                await TestWait.WithTimeout(
                    coordinator.ConnectAsync(SyntheticConnectionData.CreateSettings(), TimeSpan.FromSeconds(2), CancellationToken.None),
                    2000);

                Task<SessionQueryResult> firstRefresh = coordinator.RefreshSessionsAsync(TimeSpan.FromSeconds(10), CancellationToken.None);
                TestAssert.True(query1Started.Wait(2000), "First session query should start.");

                var stopwatch = Stopwatch.StartNew();
                coordinator.CancelSessionRefresh();
                stopwatch.Stop();

                TestAssert.True(stopwatch.ElapsedMilliseconds < 1500, "CancelSessionRefresh must not block on cancellation callbacks.");
                TestAssert.True(cancelStarted.Wait(2000), "Cancellation callback should start on a worker thread.");
                TestAssert.True(Volatile.Read(ref cancelThreadId) != callerThreadId, "Cancellation callback must not run on caller thread.");

                SessionQueryResult firstResult = await TestWait.WithTimeout(firstRefresh, 2000);
                TestAssert.Equal(SessionQueryStatus.Canceled, firstResult.Status);
                TestAssert.True(query1Exited.Wait(2000), "First session query should exit after cancellation starts.");

                SessionQueryResult overlapping = await TestWait.WithTimeout(
                    coordinator.RefreshSessionsAsync(TimeSpan.FromSeconds(2), CancellationToken.None),
                    2000);
                TestAssert.Equal(SessionQueryStatus.Busy, overlapping.Status);
                TestAssert.Equal(1, connection.ListSessionsCallCount);

                releaseCancel.Set();
                await TestWait.WithTimeout(coordinator.PendingCleanup, 3000);
                TestAssert.True(stateCleared.Wait(2000), "Coordinator should notify once cancellation cleanup finishes.");
                TestAssert.True(!coordinator.IsRefreshingSessions, "Refresh flag should clear after cancellation cleanup.");

                SessionQueryResult secondResult = await TestWait.WithTimeout(
                    coordinator.RefreshSessionsAsync(TimeSpan.FromSeconds(2), CancellationToken.None),
                    2000);
                TestAssert.Equal(SessionQueryStatus.Success, secondResult.Status);
                TestAssert.Equal(1, secondResult.Sessions.Count);
                TestAssert.Equal(7, secondResult.Sessions[0].Sid);
                TestAssert.Equal(2, connection.ListSessionsCallCount);
            }
            finally
            {
                cancelStarted.Set();
                releaseCancel.Set();
                lock (regGate)
                {
                    registration.Dispose();
                }
            }
        });
    }

    public static void TestBlockingCancellationCallbackDoesNotBlockDispose()
    {
        SingleThreadTestContext.Run(async () =>
        {
            using var queryStarted = new ManualResetEventSlim(false);
            using var queryExited = new ManualResetEventSlim(false);
            using var cancelStarted = new ManualResetEventSlim(false);
            using var releaseCancel = new ManualResetEventSlim(false);
            var regGate = new object();
            CancellationTokenRegistration registration = default;
            int callerThreadId = Thread.CurrentThread.ManagedThreadId;
            int cancelThreadId = 0;
            int disposedDuringCancel = 0;

            FakeOracleConnection? connection = null;
            connection = new FakeOracleConnection(
                new DatabaseIdentity("TESTDB", "TESTINST"),
                ct =>
                {
                    CancellationTokenRegistration reg = ct.Register(() =>
                    {
                        Volatile.Write(ref cancelThreadId, Thread.CurrentThread.ManagedThreadId);
                        cancelStarted.Set();
                        releaseCancel.Wait(5000);
                        if (Volatile.Read(ref connection) is { } current &&
                            (current.CloseCount > 0 || current.DisposeCount > 0))
                        {
                            Volatile.Write(ref disposedDuringCancel, 1);
                        }
                    });
                    lock (regGate)
                    {
                        registration = reg;
                    }

                    queryStarted.Set();
                    cancelStarted.Wait(5000);
                    queryExited.Set();
                    return Task.FromResult<IReadOnlyList<OracleSessionInfo>>(Array.Empty<OracleSessionInfo>());
                });

            var connector = new FakeOracleConnector((_, _) => Task.FromResult<IOracleDatabaseConnection>(connection));
            var coordinator = new ConnectionCoordinator(connector);
            try
            {
                await TestWait.WithTimeout(
                    coordinator.ConnectAsync(SyntheticConnectionData.CreateSettings(), TimeSpan.FromSeconds(2), CancellationToken.None),
                    2000);

                Task<SessionQueryResult> refreshTask = coordinator.RefreshSessionsAsync(TimeSpan.FromSeconds(10), CancellationToken.None);
                TestAssert.True(queryStarted.Wait(2000), "Session query should start.");

                var stopwatch = Stopwatch.StartNew();
                coordinator.Dispose();
                stopwatch.Stop();

                TestAssert.True(stopwatch.ElapsedMilliseconds < 1500, "Dispose must not block on cancellation callbacks.");
                TestAssert.True(!coordinator.IsConnected, "Disposed coordinator must report disconnected.");
                TestAssert.True(cancelStarted.Wait(2000), "Cancellation callback should start on a worker thread.");
                TestAssert.True(Volatile.Read(ref cancelThreadId) != callerThreadId, "Cancellation callback must not run on caller thread.");

                SessionQueryResult refreshResult = await TestWait.WithTimeout(refreshTask, 2000);
                TestAssert.Equal(SessionQueryStatus.Stale, refreshResult.Status);
                TestAssert.True(queryExited.Wait(2000), "Session query should exit after cancellation starts.");

                await Task.Delay(30);
                TestAssert.Equal(0, connection.CloseCount);
                TestAssert.Equal(0, connection.DisposeCount);

                releaseCancel.Set();
                await TestWait.WithTimeout(coordinator.PendingCleanup, 3000);

                TestAssert.Equal(0, Volatile.Read(ref disposedDuringCancel));
                TestAssert.True(!connection.DisposedDuringListSessions, "Connection must not be disposed while query executes.");
                TestAssert.Equal(1, connection.CloseCount);
                TestAssert.Equal(1, connection.DisposeCount);
            }
            finally
            {
                cancelStarted.Set();
                releaseCancel.Set();
                coordinator.Dispose();
                lock (regGate)
                {
                    registration.Dispose();
                }
            }
        });
    }
}

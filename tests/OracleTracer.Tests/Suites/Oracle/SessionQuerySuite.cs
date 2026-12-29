using System;
using System.Collections;
using System.Collections.Generic;
using System.Data;
using System.Data.Common;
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
        TestAssert.Equal(string.Empty, result.Sessions[0].Module);
        TestAssert.Equal(string.Empty, result.Sessions[1].Module);
    }

    public static async Task TestSessionListQueryAndReaderOrdinalsWithModule()
    {
        string query = OracleConnector.SessionsQuery;
        TestAssert.True(!query.Contains(";"), "Session list query must remain a single read-only statement.");
        TestAssert.True(query.IndexOf("FROM V$SESSION s", StringComparison.Ordinal) >= 0, "Session list query must read V$SESSION s.");
        TestAssert.True(query.IndexOf("LEFT JOIN V$PROCESS p ON s.PADDR = p.ADDR", StringComparison.Ordinal) >= 0,
            "Session list query must preserve LEFT JOIN V$PROCESS.");
        TestAssert.True(query.IndexOf("WHERE s.TYPE = 'USER'", StringComparison.Ordinal) >= 0,
            "Session list query must preserve user-session filter.");
        TestAssert.True(query.IndexOf("ORDER BY s.SID, s.SERIAL#", StringComparison.Ordinal) >= 0,
            "Session list query must preserve default ordering.");

        int selectStart = query.IndexOf("SELECT ", StringComparison.Ordinal);
        int fromStart = query.IndexOf(" FROM ", StringComparison.Ordinal);
        TestAssert.True(selectStart == 0 && fromStart > selectStart, "Session list query must start with SELECT ... FROM.");
        string[] selectedColumns = query.Substring(7, fromStart - 7).Split(',');
        for (int i = 0; i < selectedColumns.Length; i++)
        {
            selectedColumns[i] = selectedColumns[i].Trim();
        }

        string[] expectedColumns =
        {
            "s.SID",
            "s.SERIAL#",
            "s.USERNAME",
            "s.MACHINE",
            "s.PROGRAM",
            "s.STATUS",
            "s.SQL_ID",
            "s.SQL_TRACE",
            "p.TRACEFILE",
            "s.SERVER",
            "s.MODULE"
        };
        TestAssert.Equal(expectedColumns.Length, selectedColumns.Length);
        for (int i = 0; i < expectedColumns.Length; i++)
        {
            TestAssert.Equal(expectedColumns[i], selectedColumns[i]);
        }

        TestAssert.Throws<ArgumentNullException>(() => OracleConnector.ReadSessionRow(null!));

        const string longModule = "SyntheticEnterpriseReportingModule_LongIdentifier_0123456789ABCD";
        object?[][] rows =
        {
            new object?[] { 101, 2001, "APP_USER", "ws-1", "app.exe", "ACTIVE", "sql101", "ENABLED", "/diag/ora_101.trc", "DEDICATED", "  Billing.Batch  " },
            new object?[] { 102, 2002, DBNull.Value, DBNull.Value, DBNull.Value, "INACTIVE", DBNull.Value, DBNull.Value, DBNull.Value, DBNull.Value, DBNull.Value },
            new object?[] { 103, 2003, "OPS_USER", "ws-3", "sqlplus.exe", "ACTIVE", "sql103", "DISABLED", "/diag/ora_103.trc", "SHARED", "   " },
            new object?[] { 104, 2004, "REPORT_USER", "ws-4", "report.exe", "ACTIVE", "sql104", "DISABLED", "/diag/ora_104.trc", "DEDICATED", string.Empty },
            new object?[] { 105, 2005, "BATCH_USER", "ws-5", "worker.exe", "ACTIVE", "sql105", "DISABLED", "/diag/ora_105.trc", "DEDICATED", longModule }
        };

        var parsed = new List<OracleSessionInfo>();
        using (var reader = new SyntheticSessionDataReader(rows))
        {
            while (reader.Read())
            {
                parsed.Add(OracleConnector.ReadSessionRow(reader));
            }
        }

        TestAssert.Equal(5, parsed.Count);
        TestAssert.Equal(101, parsed[0].Sid);
        TestAssert.Equal(2001, parsed[0].SerialNumber);
        TestAssert.Equal("APP_USER", parsed[0].Username);
        TestAssert.Equal("ws-1", parsed[0].Machine);
        TestAssert.Equal("app.exe", parsed[0].Program);
        TestAssert.Equal("Active", parsed[0].Status);
        TestAssert.Equal("sql101", parsed[0].SqlId);
        TestAssert.Equal("Enabled", parsed[0].SqlTrace);
        TestAssert.Equal("/diag/ora_101.trc", parsed[0].TraceFile);
        TestAssert.Equal("Dedicated", parsed[0].Server);
        TestAssert.Equal("Billing.Batch", parsed[0].Module);

        TestAssert.Equal(102, parsed[1].Sid);
        TestAssert.Equal(2002, parsed[1].SerialNumber);
        TestAssert.Equal(string.Empty, parsed[1].Username);
        TestAssert.Equal(string.Empty, parsed[1].Machine);
        TestAssert.Equal(string.Empty, parsed[1].Program);
        TestAssert.Equal("Inactive", parsed[1].Status);
        TestAssert.Equal(string.Empty, parsed[1].SqlId);
        TestAssert.Equal("Unknown", parsed[1].SqlTrace);
        TestAssert.Equal(string.Empty, parsed[1].TraceFile);
        TestAssert.Equal("Unknown", parsed[1].Server);
        TestAssert.Equal(string.Empty, parsed[1].Module);

        TestAssert.Equal("Shared", parsed[2].Server);
        TestAssert.Equal(string.Empty, parsed[2].Module);
        TestAssert.Equal(string.Empty, parsed[3].Module);
        TestAssert.Equal(longModule, parsed[4].Module);

        // Verify backward-compatible constructors default Module cleanly.
        var ctor9 = new OracleSessionInfo(1, 2, "U", "M", "P", "ACTIVE", "S", "DISABLED", null);
        var ctor10 = new OracleSessionInfo(1, 2, "U", "M", "P", "ACTIVE", "S", "DISABLED", null, "DEDICATED");
        TestAssert.Equal(string.Empty, ctor9.Module);
        TestAssert.Equal(string.Empty, ctor10.Module);

        // Verify refresh preserves Module values alongside identity, server mode, and trace fields.
        var connection = new FakeOracleConnection(
            new DatabaseIdentity("TESTDB", "TESTINST"),
            _ => Task.FromResult<IReadOnlyList<OracleSessionInfo>>(parsed));
        var connector = new FakeOracleConnector((_, _) => Task.FromResult<IOracleDatabaseConnection>(connection));
        using var coordinator = new ConnectionCoordinator(connector);

        ConnectionAttemptResult connect = await TestWait.WithTimeout(
            coordinator.ConnectAsync(SyntheticConnectionData.CreateSettings(), TimeSpan.FromSeconds(2), CancellationToken.None),
            2000);
        TestAssert.Equal(ConnectionAttemptStatus.Success, connect.Status);

        SessionQueryResult refresh = await TestWait.WithTimeout(
            coordinator.RefreshSessionsAsync(TimeSpan.FromSeconds(2), CancellationToken.None),
            2000);
        TestAssert.Equal(SessionQueryStatus.Success, refresh.Status);
        TestAssert.Equal(5, refresh.Sessions.Count);
        TestAssert.Equal("Billing.Batch", refresh.Sessions[0].Module);
        TestAssert.Equal(string.Empty, refresh.Sessions[1].Module);
        TestAssert.Equal(longModule, refresh.Sessions[4].Module);
        TestAssert.Equal("Dedicated", refresh.Sessions[4].Server);
        TestAssert.Equal("/diag/ora_105.trc", refresh.Sessions[4].TraceFile);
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

    private sealed class SyntheticSessionDataReader : DbDataReader
    {
        private static readonly string[] ColumnNames =
        {
            "SID", "SERIAL#", "USERNAME", "MACHINE", "PROGRAM", "STATUS",
            "SQL_ID", "SQL_TRACE", "TRACEFILE", "SERVER", "MODULE"
        };

        private readonly object?[][] _rows;
        private int _index = -1;
        private bool _closed;

        public SyntheticSessionDataReader(object?[][] rows)
        {
            _rows = rows;
        }

        public override object this[int ordinal] => GetValue(ordinal);
        public override object this[string name] => GetValue(GetOrdinal(name));
        public override int Depth => 0;
        public override int FieldCount => ColumnNames.Length;
        public override bool HasRows => _rows.Length > 0;
        public override bool IsClosed => _closed;
        public override int RecordsAffected => 0;

        public override void Close() => _closed = true;
        public override DataTable GetSchemaTable() => throw new NotSupportedException();
        public override bool NextResult() => false;

        public override bool Read()
        {
            if (_closed || _index + 1 >= _rows.Length)
            {
                return false;
            }

            _index++;
            return true;
        }

        public override bool IsDBNull(int ordinal)
        {
            object? value = _rows[_index][ordinal];
            return value is null || value is DBNull;
        }

        public override object GetValue(int ordinal) => _rows[_index][ordinal] ?? DBNull.Value;

        public override int GetValues(object[] values)
        {
            int count = Math.Min(values.Length, FieldCount);
            for (int i = 0; i < count; i++)
            {
                values[i] = GetValue(i);
            }

            return count;
        }

        public override string GetName(int ordinal) => ColumnNames[ordinal];

        public override int GetOrdinal(string name)
        {
            for (int i = 0; i < ColumnNames.Length; i++)
            {
                if (string.Equals(ColumnNames[i], name, StringComparison.OrdinalIgnoreCase))
                {
                    return i;
                }
            }

            throw new IndexOutOfRangeException("Unknown column: " + name);
        }

        public override Type GetFieldType(int ordinal) => ordinal <= 1 ? typeof(int) : typeof(string);
        public override string GetDataTypeName(int ordinal) => ordinal <= 1 ? "NUMBER" : "VARCHAR2";
        public override int GetInt32(int ordinal) => Convert.ToInt32(GetValue(ordinal), System.Globalization.CultureInfo.InvariantCulture);
        public override string GetString(int ordinal) => (string)GetValue(ordinal);
        public override bool GetBoolean(int ordinal) => throw new NotSupportedException();
        public override byte GetByte(int ordinal) => throw new NotSupportedException();
        public override long GetBytes(int ordinal, long dataOffset, byte[] buffer, int bufferOffset, int length) => throw new NotSupportedException();
        public override char GetChar(int ordinal) => throw new NotSupportedException();
        public override long GetChars(int ordinal, long dataOffset, char[] buffer, int bufferOffset, int length) => throw new NotSupportedException();
        public override DateTime GetDateTime(int ordinal) => throw new NotSupportedException();
        public override decimal GetDecimal(int ordinal) => throw new NotSupportedException();
        public override double GetDouble(int ordinal) => throw new NotSupportedException();
        public override IEnumerator GetEnumerator() => new DbEnumerator(this);
        public override float GetFloat(int ordinal) => throw new NotSupportedException();
        public override Guid GetGuid(int ordinal) => throw new NotSupportedException();
        public override short GetInt16(int ordinal) => throw new NotSupportedException();
        public override long GetInt64(int ordinal) => throw new NotSupportedException();
    }
}

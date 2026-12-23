using System;
using System.Collections.Generic;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using OracleTracer.Connection;
using OracleTracer.Sessions;
using OracleTracer.Tests.Support;
using OracleTracer.Tests.TestDoubles.Oracle;

namespace OracleTracer.Tests.Suites.Oracle;

internal static class TraceCommandSuite
{
    public static void TestBoundCommandSpecsAndNoInterpolation()
    {
        TraceCommandSpec stateSpec = OracleTraceCommands.CreateSessionStateSpec(42);
        TestAssert.True(stateSpec.BindByName, "Session state query must use BindByName.");
        TestAssert.Equal(1, stateSpec.Parameters.Count);
        TestAssert.Equal("p_sid", stateSpec.Parameters[0].Name);
        TestAssert.Equal(42, stateSpec.Parameters[0].Value);
        TestAssert.True(stateSpec.Parameters[0].UsesInt32DbType && !stateSpec.Parameters[0].UsesBooleanDbType,
            "Session state bind parameter must use Int32, never Boolean.");
        TestAssert.True(stateSpec.CommandText.IndexOf("42", StringComparison.Ordinal) < 0,
            "Session state SQL must not interpolate SID.");
        TestAssert.True(stateSpec.CommandText.IndexOf(":p_sid", StringComparison.Ordinal) >= 0,
            "Session state SQL must bind :p_sid.");

        TraceCommandSpec enable1 = OracleTraceCommands.CreateEnableSpec(123, 4567, waits: true, binds: false);
        TraceCommandSpec enable2 = OracleTraceCommands.CreateEnableSpec(987, 6543, waits: false, binds: true);

        TestAssert.Equal(enable1.CommandText, enable2.CommandText);
        TestAssert.True(enable1.BindByName && enable2.BindByName, "Enable block must use BindByName.");
        TestAssert.True(enable1.CommandText.IndexOf("123", StringComparison.Ordinal) < 0 &&
                        enable1.CommandText.IndexOf("4567", StringComparison.Ordinal) < 0,
            "Enable PL/SQL block must not interpolate SID or SERIAL#.");
        TestAssert.True(enable1.CommandText.IndexOf("DBMS_MONITOR.SESSION_TRACE_ENABLE", StringComparison.Ordinal) >= 0,
            "Enable block must call DBMS_MONITOR.SESSION_TRACE_ENABLE.");
        TestAssert.True(enable1.CommandText.IndexOf("l_waits BOOLEAN", StringComparison.Ordinal) >= 0 &&
                        enable1.CommandText.IndexOf("l_binds BOOLEAN", StringComparison.Ordinal) >= 0,
            "Enable block must convert numeric binds to PL/SQL BOOLEAN for Oracle 11g R2 compatibility.");

        TestAssert.Equal(4, enable1.Parameters.Count);
        AssertIntParam(enable1.Parameters[0], "p_sid", 123);
        AssertIntParam(enable1.Parameters[1], "p_serial", 4567);
        AssertIntParam(enable1.Parameters[2], "p_waits", 1);
        AssertIntParam(enable1.Parameters[3], "p_binds", 0);
        AssertIntParam(enable2.Parameters[2], "p_waits", 0);
        AssertIntParam(enable2.Parameters[3], "p_binds", 1);

        TraceCommandSpec disable1 = OracleTraceCommands.CreateDisableSpec(123, 4567);
        TraceCommandSpec disable2 = OracleTraceCommands.CreateDisableSpec(555, 8888);
        TestAssert.Equal(disable1.CommandText, disable2.CommandText);
        TestAssert.True(disable1.BindByName, "Disable block must use BindByName.");
        TestAssert.True(disable1.CommandText.IndexOf("123", StringComparison.Ordinal) < 0 &&
                        disable1.CommandText.IndexOf("4567", StringComparison.Ordinal) < 0,
            "Disable PL/SQL block must not interpolate SID or SERIAL#.");
        TestAssert.True(disable1.CommandText.IndexOf("DBMS_MONITOR.SESSION_TRACE_DISABLE", StringComparison.Ordinal) >= 0,
            "Disable block must call DBMS_MONITOR.SESSION_TRACE_DISABLE.");
        TestAssert.Equal(2, disable1.Parameters.Count);
        AssertIntParam(disable1.Parameters[0], "p_sid", 123);
        AssertIntParam(disable1.Parameters[1], "p_serial", 4567);

        TestAssert.Throws<ArgumentOutOfRangeException>(() => OracleTraceCommands.CreateSessionStateSpec(0));
        TestAssert.Throws<ArgumentOutOfRangeException>(() => OracleTraceCommands.CreateSessionStateSpec(-1));
        TestAssert.Throws<ArgumentOutOfRangeException>(() => OracleTraceCommands.CreateEnableSpec(0, 10, true, false));
        TestAssert.Throws<ArgumentOutOfRangeException>(() => OracleTraceCommands.CreateEnableSpec(10, 0, true, false));
        TestAssert.Throws<ArgumentOutOfRangeException>(() => OracleTraceCommands.CreateDisableSpec(-5, 10));
        TestAssert.Throws<ArgumentOutOfRangeException>(() => OracleTraceCommands.CreateDisableSpec(10, -2));
    }

    public static void TestTraceControlErrorMappingAndClassifiers()
    {
        string ora30 = OracleConnectionErrorMapper.MapTraceControlOracleNumber(30, "start trace");
        TestAssert.True(ora30.Contains("ORA-00030"), "ORA-00030 mapping missing.");
        string ora31 = OracleConnectionErrorMapper.MapTraceControlOracleNumber(31, "start trace");
        TestAssert.True(ora31.Contains("ORA-00031"), "ORA-00031 mapping missing.");
        string ora942 = OracleConnectionErrorMapper.MapTraceControlOracleNumber(942, "start trace");
        TestAssert.True(ora942.Contains("ORA-00942") && ora942.Contains("V_$SESSION"), "ORA-00942 mapping missing.");
        string ora1031 = OracleConnectionErrorMapper.MapTraceControlOracleNumber(1031, "start trace");
        TestAssert.True(ora1031.Contains("ORA-01031") && ora1031.Contains("DBMS_MONITOR"), "ORA-01031 mapping should mention DBMS_MONITOR.");
        string ora6550 = OracleConnectionErrorMapper.MapTraceControlOracleNumber(6550, "start trace");
        TestAssert.True(ora6550.Contains("ORA-06550") && ora6550.Contains("DBMS_MONITOR"), "ORA-06550 mapping should mention DBMS_MONITOR.");
        string ora3113 = OracleConnectionErrorMapper.MapTraceControlOracleNumber(3113, "stop trace");
        TestAssert.True(ora3113.Contains("ORA-03113"), "ORA-03113 mapping missing.");
        TestAssert.True(OracleConnectionErrorMapper.MapTraceControlOracleNumber(3114, "stop trace").Contains("ORA-03114"), "ORA-03114 mapping missing.");
        TestAssert.True(OracleConnectionErrorMapper.MapTraceControlOracleNumber(3135, "stop trace").Contains("ORA-03135"), "ORA-03135 mapping missing.");
        TestAssert.True(OracleConnectionErrorMapper.MapTraceControlOracleNumber(12170, "stop trace").Contains("ORA-12170"), "ORA-12170 mapping missing.");
        TestAssert.True(OracleConnectionErrorMapper.MapTraceControlOracleNumber(99999, "start trace").Contains("ORA-99999"), "Fallback ORA mapping missing.");

        const string secret = "password=S3cret!Value host=db.example.test user=tester";
        string unexpected = OracleConnectionErrorMapper.ToSafeTraceControlMessage(new InvalidOperationException(secret), "start trace");
        TestAssert.True(!unexpected.Contains("S3cret") && !unexpected.Contains("db.example.test"),
            "Unexpected trace control error must not leak credentials or host details.");

        string io = OracleConnectionErrorMapper.ToSafeTraceControlMessage(new IOException(secret), "stop trace");
        TestAssert.True(!io.Contains("S3cret") && !io.Contains("db.example.test"),
            "I/O trace control error must not leak credentials or host details.");

        TestAssert.True(OracleConnectionErrorMapper.IsSessionMissingNumber(30), "ORA-00030 must be session missing.");
        TestAssert.True(!OracleConnectionErrorMapper.IsSessionMissingNumber(1031), "ORA-01031 must not be session missing.");

        TestAssert.True(OracleConnectionErrorMapper.IsDefinitiveEnableRejectionNumber(1031), "ORA-01031 must be definitive enable rejection.");
        TestAssert.True(OracleConnectionErrorMapper.IsDefinitiveEnableRejectionNumber(942), "ORA-00942 must be definitive enable rejection.");
        TestAssert.True(OracleConnectionErrorMapper.IsDefinitiveEnableRejectionNumber(6550), "ORA-06550 must be definitive enable rejection.");
        TestAssert.True(OracleConnectionErrorMapper.IsDefinitiveEnableRejectionNumber(30), "ORA-00030 must be definitive enable rejection.");
        TestAssert.True(!OracleConnectionErrorMapper.IsDefinitiveEnableRejectionNumber(3113), "ORA-03113 must be uncertain, not definitive rejection.");
        TestAssert.True(!OracleConnectionErrorMapper.IsDefinitiveEnableRejectionNumber(12170), "ORA-12170 must be uncertain, not definitive rejection.");

        TestAssert.True(OracleConnectionErrorMapper.IsConnectionLossNumber(3113), "ORA-03113 must be connection loss.");
        TestAssert.True(OracleConnectionErrorMapper.IsConnectionLossNumber(3114), "ORA-03114 must be connection loss.");
        TestAssert.True(OracleConnectionErrorMapper.IsConnectionLossNumber(3135), "ORA-03135 must be connection loss.");
        TestAssert.True(OracleConnectionErrorMapper.IsConnectionLossError(new IOException("lost")), "IOException must be connection loss.");
        TestAssert.True(OracleConnectionErrorMapper.IsConnectionLossSafeMessage(ora3113), "Safe ORA-03113 message must be detected as connection loss.");
        TestAssert.True(!OracleConnectionErrorMapper.IsConnectionLossSafeMessage(ora942), "ORA-00942 must not be detected as connection loss.");
    }

    public static async Task TestExclusiveDatabaseOperationSerializesWithRefreshAndStaleGeneration()
    {
        using var opStarted = new ManualResetEventSlim(false);
        using var releaseOp = new ManualResetEventSlim(false);
        var connection = new FakeOracleConnection(
            new DatabaseIdentity("TESTDB", "INST1"),
            _ => Task.FromResult<IReadOnlyList<OracleSessionInfo>>(Array.Empty<OracleSessionInfo>()));
        var connector = new FakeOracleConnector((_, _) => Task.FromResult<IOracleDatabaseConnection>(connection));
        using var coordinator = new ConnectionCoordinator(connector);

        ConnectionAttemptResult connected = await TestWait.WithTimeout(
            coordinator.ConnectAsync(SyntheticConnectionData.CreateSettings(), TimeSpan.FromSeconds(2), CancellationToken.None),
            2000);
        TestAssert.Equal(ConnectionAttemptStatus.Success, connected.Status);
        long gen1 = coordinator.ConnectionGeneration;

        Task<OracleOperationResult<int>> exclusiveTask = coordinator.RunExclusiveDatabaseOperationAsync(
            gen1,
            "test op",
            (conn, ct) =>
            {
                opStarted.Set();
                releaseOp.Wait(5000);
                return Task.FromResult(7);
            },
            TimeSpan.FromSeconds(5),
            CancellationToken.None);

        TestAssert.True(opStarted.Wait(2000), "Exclusive operation should start.");
        TestAssert.True(coordinator.IsOperationActive, "Coordinator should report operation active.");

        SessionQueryResult busyRefresh = await TestWait.WithTimeout(
            coordinator.RefreshSessionsAsync(TimeSpan.FromSeconds(2), CancellationToken.None),
            2000);
        TestAssert.Equal(SessionQueryStatus.Busy, busyRefresh.Status);
        TestAssert.Equal(0, connection.ListSessionsCallCount);

        OracleOperationResult<int> staleOp = await TestWait.WithTimeout(
            coordinator.RunExclusiveDatabaseOperationAsync(
                gen1 + 99,
                "stale op",
                (_, _) => Task.FromResult(1),
                TimeSpan.FromSeconds(2),
                CancellationToken.None),
            2000);
        TestAssert.Equal(OracleOperationStatus.StaleConnection, staleOp.Status);

        releaseOp.Set();
        OracleOperationResult<int> done = await TestWait.WithTimeout(exclusiveTask, 2000);
        TestAssert.Equal(OracleOperationStatus.Success, done.Status);
        TestAssert.Equal(7, done.Value);
        TestAssert.True(!coordinator.IsOperationActive, "Operation active flag should clear.");
    }

    private static void AssertIntParam(TraceBindParameterSpec param, string name, int value)
    {
        TestAssert.Equal(name, param.Name);
        TestAssert.Equal(value, param.Value);
        TestAssert.True(param.UsesInt32DbType, "Parameter must use Int32 DbType.");
        TestAssert.True(!param.UsesBooleanDbType, "Parameter must never use Boolean DbType.");
    }
}

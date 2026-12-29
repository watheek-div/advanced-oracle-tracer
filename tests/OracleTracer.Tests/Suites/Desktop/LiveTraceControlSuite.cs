using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;
using System.Windows.Threading;
using OracleTracer.Connection;
using OracleTracer.Features.Sessions;
using OracleTracer.Features.Toolbar;
using OracleTracer.Features.TraceControl;
using OracleTracer.Features.TraceOptions;
using OracleTracer.Paths;
using OracleTracer.Reading;
using OracleTracer.Sessions;
using OracleTracer.Tests.Suites.TraceEngine;
using OracleTracer.Tests.Support;
using OracleTracer.Tests.TestDoubles.Desktop;
using OracleTracer.Tests.TestDoubles.Oracle;
using OracleTracer.Tests.TestDoubles.Paths;
using OracleTracer.Tracing;

namespace OracleTracer.Tests.Suites.Desktop;

internal static class LiveTraceControlSuite
{
    private const string ServerTracePath = "/u01/trace/inst1_ora_42.trc";
    private const string MappedTracePath = @"Z:\trace\inst1_ora_42.trc";
    private static readonly DatabaseIdentity TestIdentity = new("TESTDB", "INST1");
    private static readonly TracePathAccessPolicy MappedPolicy = new(
        allowDirectLocalAccess: false,
        mappings: new[] { TracePathMapping.Create("/u01/trace", @"Z:\trace") });

    private static OracleSessionInfo MakeSession(
        int sid = 42,
        int serial = 1001,
        string status = "ACTIVE",
        string sqlTrace = "DISABLED",
        string? traceFile = ServerTracePath,
        string server = "DEDICATED") =>
        new(sid, serial, "APP_USER", "ws-1", "app.exe", status, "sql42", sqlTrace, traceFile, server);

    private static OracleSessionStateRow MakeStateRow(
        int sid = 42,
        int serial = 1001,
        string sessionType = "USER",
        string server = "DEDICATED",
        string status = "ACTIVE",
        string sqlTrace = "DISABLED",
        string? traceFile = ServerTracePath) =>
        new(sid, serial, sessionType, server, "APP_USER", "ws-1", "app.exe", status, "sql42", sqlTrace, traceFile);

    private static SessionServerSnapshot MakeSnapshot(
        DatabaseIdentity? identity = null,
        params OracleSessionStateRow[] rows) =>
        new(identity ?? TestIdentity, rows);

    public static void TestStartAndStopSuccessWithBaselineOrderAndRetainedReader()
    {
        SingleThreadTestContext.Run(async () =>
        {
            byte[] existingBytes = Encoding.UTF8.GetBytes("EXISTING TRACE HEADER\r\n");
            bool serverTraceEnabled = false;
            FakeOracleConnection? connRef = null;

            var source = new FakeTraceFileSource();
            source.SetOpenHandler((_, _) =>
            {
                connRef?.RecordExternalEvent("BaselineOpen");
                return TraceFileOpenResult.Opened(
                    source.CreateHandle(existingBytes, new TraceFileIdentity(1, 5001)));
            });

            var probe = new FakeTraceFileProbe((_, _) =>
            {
                connRef?.RecordExternalEvent("ResolveProbe");
                return TraceFileProbeResult.Accessible(existingBytes.Length);
            });

            var connection = new FakeOracleConnection(
                TestIdentity,
                _ => Task.FromResult<IReadOnlyList<OracleSessionInfo>>(new[]
                {
                    MakeSession(sqlTrace: serverTraceEnabled ? "ENABLED" : "DISABLED")
                }),
                (_, _) => Task.FromResult(MakeSnapshot(
                    TestIdentity,
                    MakeStateRow(sqlTrace: serverTraceEnabled ? "ENABLED" : "DISABLED"))),
                (_, _, waits, binds, _) =>
                {
                    TestAssert.True(waits, "Default waits option should be true.");
                    TestAssert.True(!binds, "Default binds option should be false.");
                    serverTraceEnabled = true;
                    return Task.CompletedTask;
                },
                (_, _, _) =>
                {
                    serverTraceEnabled = false;
                    return Task.CompletedTask;
                });
            connRef = connection;

            var connector = new FakeOracleConnector((_, _) => Task.FromResult<IOracleDatabaseConnection>(connection));
            using var vm = new MainViewModel(connector, probe, source);

            await TestWait.WithTimeout(vm.ConnectAsync(SyntheticConnectionData.CreateSettings(), TimeSpan.FromSeconds(2)), 2000);
            await TestWait.WithTimeout(vm.ApplyTracePathPolicyAsync(MappedPolicy), 2000);
            await TestWait.WithTimeout(vm.LastRefreshTask, 2000);
            vm.SessionsPanel.SelectedSession = vm.Sessions[0];
            await TestWait.WithTimeout(vm.SessionsPanel.TracePathPanel.LastResolutionTask, 2000);

            TestAssert.True(vm.CanStartTrace, "Start trace should enable for dedicated disabled session.");
            TestAssert.True(!vm.CanStopTrace, "Stop trace should be disabled while idle.");

            TraceControlOperationResult started = await TestWait.WithTimeout(vm.StartTraceAsync(), 2000);
            TestAssert.Equal(TraceControlOperationStatus.Started, started.Status);
            TestAssert.Equal(TraceControlPhase.Tracing, started.Phase);
            TestAssert.True(vm.CanStopTrace, "Stop trace should enable while tracing.");
            TestAssert.True(!vm.CanStartTrace, "Start trace should disable while tracing.");
            TestAssert.True(!vm.CanConfigureTraceOptions, "Trace options should disable while tracing.");
            TestAssert.True(vm.RetainedTraceBaseline is not null, "Baseline must be retained for future #13.");
            TestAssert.Equal((long)existingBytes.Length, vm.RetainedTraceBaseline!.Info.InitialOffset);
            TestAssert.True(!vm.RetainedTraceBaseline.Info.FileWasAbsent, "Existing file must not be marked absent.");
            TestAssert.Equal(TraceReaderState.Active, vm.RetainedTraceBaseline.Reader.State);
            TestAssert.Equal(0, source.ActiveHandleCount);

            // Verify exact sequence: initial query -> probe -> baseline -> revalidate -> enable -> post-enable verify.
            IReadOnlyList<string> logAfterStart = connection.CallLog;
            int idxFirstQuery = FindIndex(logAfterStart, "QueryState:42", 0);
            int idxProbe = FindIndex(logAfterStart, "ResolveProbe", idxFirstQuery + 1);
            int idxBaseline = FindIndex(logAfterStart, "BaselineOpen", idxProbe + 1);
            int idxRevalidate = FindIndex(logAfterStart, "QueryState:42", idxBaseline + 1);
            int idxEnable = FindIndex(logAfterStart, "Enable:42:1001:1:0", idxRevalidate + 1);
            int idxPostEnable = FindIndex(logAfterStart, "QueryState:42", idxEnable + 1);
            TestAssert.True(
                idxFirstQuery >= 0 && idxProbe > idxFirstQuery && idxBaseline > idxProbe &&
                idxRevalidate > idxBaseline && idxEnable > idxRevalidate && idxPostEnable > idxEnable,
                "Expected order: QueryState -> Probe -> Baseline -> Revalidate -> Enable -> PostEnable. Actual: " +
                string.Join(", ", logAfterStart));

            // Stop trace cleanly and confirm post-disable verification.
            TraceControlOperationResult stopped = await TestWait.WithTimeout(vm.StopTraceAsync(), 2000);
            TestAssert.Equal(TraceControlOperationStatus.Stopped, stopped.Status);
            TestAssert.Equal(TraceControlPhase.Idle, stopped.Phase);
            TestAssert.Equal(1, connection.EnableCallCount);
            TestAssert.Equal(1, connection.DisableCallCount);
            TestAssert.Equal(1, connection.MaxConcurrentCommands);
            TestAssert.True(vm.RetainedTraceBaseline is not null, "Retained baseline stays available for #13 until cleared or disposed.");
            TestAssert.True(vm.CanStartTrace, "Start trace should re-enable after clean stop.");
        });
    }

    public static void TestAbsentFileBeforeEnableUsesWaitingBaseline()
    {
        SingleThreadTestContext.Run(async () =>
        {
            bool serverTraceEnabled = false;
            var source = new FakeTraceFileSource((_, _) => TraceFileOpenResult.FileNotYetCreated());
            var probe = new FakeTraceFileProbe((_, _) => TraceFileProbeResult.NotYetCreated());
            var connection = new FakeOracleConnection(
                TestIdentity,
                _ => Task.FromResult<IReadOnlyList<OracleSessionInfo>>(new[] { MakeSession() }),
                (_, _) => Task.FromResult(MakeSnapshot(TestIdentity, MakeStateRow(sqlTrace: serverTraceEnabled ? "ENABLED" : "DISABLED"))),
                (_, _, waits, binds, _) =>
                {
                    TestAssert.True(!waits && binds, "Custom waits=false, binds=true should be forwarded.");
                    serverTraceEnabled = true;
                    return Task.CompletedTask;
                },
                (_, _, _) =>
                {
                    serverTraceEnabled = false;
                    return Task.CompletedTask;
                });

            var connector = new FakeOracleConnector((_, _) => Task.FromResult<IOracleDatabaseConnection>(connection));
            using var vm = new MainViewModel(connector, probe, source);
            await TestWait.WithTimeout(vm.ConnectAsync(SyntheticConnectionData.CreateSettings(), TimeSpan.FromSeconds(2)), 2000);
            await TestWait.WithTimeout(vm.ApplyTracePathPolicyAsync(MappedPolicy), 2000);
            await TestWait.WithTimeout(vm.LastRefreshTask, 2000);
            vm.SessionsPanel.SelectedSession = vm.Sessions[0];

            TraceControlOperationResult started = await TestWait.WithTimeout(
                vm.StartTraceAsync(new TraceStartOptions(waits: false, binds: true, timeLimit: null)),
                2000);

            TestAssert.Equal(TraceControlOperationStatus.Started, started.Status);
            TestAssert.True(vm.RetainedTraceBaseline is not null, "Baseline must be retained when file is initially absent.");
            TestAssert.True(vm.RetainedTraceBaseline!.Info.FileWasAbsent, "Absent file must be flagged FileWasAbsent.");
            TestAssert.Equal(0L, vm.RetainedTraceBaseline.Info.InitialOffset);
            TestAssert.Equal(TraceReaderState.WaitingForFile, vm.RetainedTraceBaseline.Reader.State);
            TestAssert.Equal(1, connection.EnableCallCount);
            TestAssert.Equal(0, source.ActiveHandleCount);

            await TestWait.WithTimeout(vm.StopTraceAsync(), 2000);
        });
    }

    public static void TestPreExistingTraceAndUnknownStateAreProtected()
    {
        SingleThreadTestContext.Run(async () =>
        {
            var probe = new FakeTraceFileProbe((_, _) => TraceFileProbeResult.Accessible(100));
            var source = new FakeTraceFileSource((_, _) =>
                TraceFileOpenResult.Opened(new FakeTraceFileSource().CreateHandle(new byte[10], new TraceFileIdentity(1, 1))));

            // Case 1: Grid says Enabled -> rejected client-side.
            var conn1 = new FakeOracleConnection(
                TestIdentity,
                _ => Task.FromResult<IReadOnlyList<OracleSessionInfo>>(new[] { MakeSession(sqlTrace: "ENABLED") }),
                (_, _) => Task.FromResult(MakeSnapshot(TestIdentity, MakeStateRow(sqlTrace: "ENABLED"))));
            var connector1 = new FakeOracleConnector((_, _) => Task.FromResult<IOracleDatabaseConnection>(conn1));
            using (var vm1 = new MainViewModel(connector1, probe, source))
            {
                await TestWait.WithTimeout(vm1.ConnectAsync(SyntheticConnectionData.CreateSettings(), TimeSpan.FromSeconds(2)), 2000);
                await TestWait.WithTimeout(vm1.ApplyTracePathPolicyAsync(MappedPolicy), 2000);
                await TestWait.WithTimeout(vm1.LastRefreshTask, 2000);
                vm1.SessionsPanel.SelectedSession = vm1.Sessions[0];
                TestAssert.True(!vm1.CanStartTrace, "Start trace must be disabled for already-traced session.");

                TraceControlOperationResult rejected = await TestWait.WithTimeout(vm1.StartTraceAsync(), 2000);
                TestAssert.Equal(TraceControlOperationStatus.Rejected, rejected.Status);
                TestAssert.Equal(0, conn1.EnableCallCount);
                TestAssert.Equal(0, conn1.DisableCallCount);
            }

            // Case 2: Grid was stale (Disabled), server reveals Enabled -> rejected server-side!
            var conn2 = new FakeOracleConnection(
                TestIdentity,
                _ => Task.FromResult<IReadOnlyList<OracleSessionInfo>>(new[] { MakeSession(sqlTrace: "DISABLED") }),
                (_, _) => Task.FromResult(MakeSnapshot(TestIdentity, MakeStateRow(sqlTrace: "ENABLED"))));
            var connector2 = new FakeOracleConnector((_, _) => Task.FromResult<IOracleDatabaseConnection>(conn2));
            using (var vm2 = new MainViewModel(connector2, probe, source))
            {
                await TestWait.WithTimeout(vm2.ConnectAsync(SyntheticConnectionData.CreateSettings(), TimeSpan.FromSeconds(2)), 2000);
                await TestWait.WithTimeout(vm2.ApplyTracePathPolicyAsync(MappedPolicy), 2000);
                await TestWait.WithTimeout(vm2.LastRefreshTask, 2000);
                vm2.SessionsPanel.SelectedSession = vm2.Sessions[0];

                TraceControlOperationResult rejected = await TestWait.WithTimeout(vm2.StartTraceAsync(), 2000);
                TestAssert.Equal(TraceControlOperationStatus.Rejected, rejected.Status);
                TestAssert.Equal(TraceControlPhase.Idle, rejected.Phase);
                TestAssert.True(rejected.Message.IndexOf("already enabled", StringComparison.OrdinalIgnoreCase) >= 0,
                    "Message should explain existing trace protection.");
                TestAssert.Equal(0, conn2.EnableCallCount);
                TestAssert.Equal(0, conn2.DisableCallCount);
            }

            // Case 3: Server reports unknown SQL_TRACE -> rejected server-side!
            var conn3 = new FakeOracleConnection(
                TestIdentity,
                _ => Task.FromResult<IReadOnlyList<OracleSessionInfo>>(new[] { MakeSession(sqlTrace: "DISABLED") }),
                (_, _) => Task.FromResult(MakeSnapshot(TestIdentity, MakeStateRow(sqlTrace: "MAYBE"))));
            var connector3 = new FakeOracleConnector((_, _) => Task.FromResult<IOracleDatabaseConnection>(conn3));
            using (var vm3 = new MainViewModel(connector3, probe, source))
            {
                await TestWait.WithTimeout(vm3.ConnectAsync(SyntheticConnectionData.CreateSettings(), TimeSpan.FromSeconds(2)), 2000);
                await TestWait.WithTimeout(vm3.ApplyTracePathPolicyAsync(MappedPolicy), 2000);
                await TestWait.WithTimeout(vm3.LastRefreshTask, 2000);
                vm3.SessionsPanel.SelectedSession = vm3.Sessions[0];

                TraceControlOperationResult rejected = await TestWait.WithTimeout(vm3.StartTraceAsync(), 2000);
                TestAssert.Equal(TraceControlOperationStatus.Rejected, rejected.Status);
                TestAssert.Equal(0, conn3.EnableCallCount);
                TestAssert.Equal(0, conn3.DisableCallCount);
            }
        });
    }

    public static void TestRejectsUnsupportedStaleReusedMissingAndAmbiguousTargets()
    {
        SingleThreadTestContext.Run(async () =>
        {
            var probe = new FakeTraceFileProbe((_, _) => TraceFileProbeResult.Accessible(128));
            var source = new FakeTraceFileSource();
            source.SetOpenHandler((_, _) =>
                TraceFileOpenResult.Opened(source.CreateHandle(new byte[16], new TraceFileIdentity(1, 77))));

            SessionServerSnapshot[] badSnapshots =
            {
                MakeSnapshot(TestIdentity), // missing (0 rows)
                MakeSnapshot(TestIdentity, MakeStateRow(), MakeStateRow(serial: 1002)), // ambiguous (2 rows)
                MakeSnapshot(new DatabaseIdentity("OTHERDB", "INST1"), MakeStateRow()), // cross-instance
                MakeSnapshot(new DatabaseIdentity(null, null), MakeStateRow()), // unknown identity
                MakeSnapshot(TestIdentity, MakeStateRow(serial: 9999)), // reused SID
                MakeSnapshot(TestIdentity, MakeStateRow(sessionType: "BACKGROUND")), // non-USER
                MakeSnapshot(TestIdentity, MakeStateRow(server: "SHARED")), // non-DEDICATED
                MakeSnapshot(TestIdentity, MakeStateRow(server: "POOLED")), // non-DEDICATED
                MakeSnapshot(TestIdentity, MakeStateRow(status: "KILLED")), // killed
                MakeSnapshot(TestIdentity, MakeStateRow(traceFile: null)) // missing TRACEFILE
            };

            foreach (SessionServerSnapshot bad in badSnapshots)
            {
                var conn = new FakeOracleConnection(
                    TestIdentity,
                    _ => Task.FromResult<IReadOnlyList<OracleSessionInfo>>(new[] { MakeSession() }),
                    (_, _) => Task.FromResult(bad));
                var connector = new FakeOracleConnector((_, _) => Task.FromResult<IOracleDatabaseConnection>(conn));
                using var vm = new MainViewModel(connector, probe, source);
                await TestWait.WithTimeout(vm.ConnectAsync(SyntheticConnectionData.CreateSettings(), TimeSpan.FromSeconds(2)), 2000);
                await TestWait.WithTimeout(vm.ApplyTracePathPolicyAsync(MappedPolicy), 2000);
                await TestWait.WithTimeout(vm.LastRefreshTask, 2000);
                vm.SessionsPanel.SelectedSession = vm.Sessions[0];

                TraceControlOperationResult res = await TestWait.WithTimeout(vm.StartTraceAsync(), 2000);
                TestAssert.Equal(TraceControlOperationStatus.Rejected, res.Status);
                TestAssert.Equal(TraceControlPhase.Idle, res.Phase);
                TestAssert.Equal(0, conn.EnableCallCount);
                TestAssert.Equal(0, conn.DisableCallCount);
                TestAssert.True(vm.RetainedTraceBaseline is null, "Failed pre-check must not retain a baseline.");
            }

            // Unauthorized path (direct access disabled and no mapping) must reject before enable.
            var connUnauth = new FakeOracleConnection(
                TestIdentity,
                _ => Task.FromResult<IReadOnlyList<OracleSessionInfo>>(new[] { MakeSession() }),
                (_, _) => Task.FromResult(MakeSnapshot(TestIdentity, MakeStateRow())));
            using (var vmUnauth = new MainViewModel(
                       new FakeOracleConnector((_, _) => Task.FromResult<IOracleDatabaseConnection>(connUnauth)),
                       probe,
                       source))
            {
                await TestWait.WithTimeout(vmUnauth.ConnectAsync(SyntheticConnectionData.CreateSettings(), TimeSpan.FromSeconds(2)), 2000);
                await TestWait.WithTimeout(vmUnauth.LastRefreshTask, 2000);
                vmUnauth.SessionsPanel.SelectedSession = vmUnauth.Sessions[0];

                TraceControlOperationResult res = await TestWait.WithTimeout(vmUnauth.StartTraceAsync(), 2000);
                TestAssert.Equal(TraceControlOperationStatus.Rejected, res.Status);
                TestAssert.Equal(0, connUnauth.EnableCallCount);
            }

            // Untrusted UNC path must reject before enable.
            var connUnc = new FakeOracleConnection(
                TestIdentity,
                _ => Task.FromResult<IReadOnlyList<OracleSessionInfo>>(new[] { MakeSession(traceFile: @"\\untrusted\share\ora_42.trc") }),
                (_, _) => Task.FromResult(MakeSnapshot(TestIdentity, MakeStateRow(traceFile: @"\\untrusted\share\ora_42.trc"))));
            using (var vmUnc = new MainViewModel(
                       new FakeOracleConnector((_, _) => Task.FromResult<IOracleDatabaseConnection>(connUnc)),
                       probe,
                       new FakeTraceFileSource()))
            {
                await TestWait.WithTimeout(vmUnc.ConnectAsync(SyntheticConnectionData.CreateSettings(), TimeSpan.FromSeconds(2)), 2000);
                await TestWait.WithTimeout(vmUnc.ApplyTracePathPolicyAsync(new TracePathAccessPolicy(true, null)), 2000);
                await TestWait.WithTimeout(vmUnc.LastRefreshTask, 2000);
                vmUnc.SessionsPanel.SelectedSession = vmUnc.Sessions[0];

                TraceControlOperationResult res = await TestWait.WithTimeout(vmUnc.StartTraceAsync(), 2000);
                TestAssert.Equal(TraceControlOperationStatus.Rejected, res.Status);
                TestAssert.Equal(0, connUnc.EnableCallCount);
            }

            // Baseline AccessDenied must fail before enable.
            var deniedSource = new FakeTraceFileSource((_, _) => TraceFileOpenResult.AccessDenied());
            var connDenied = new FakeOracleConnection(
                TestIdentity,
                _ => Task.FromResult<IReadOnlyList<OracleSessionInfo>>(new[] { MakeSession() }),
                (_, _) => Task.FromResult(MakeSnapshot(TestIdentity, MakeStateRow())));
            using (var vmDenied = new MainViewModel(
                       new FakeOracleConnector((_, _) => Task.FromResult<IOracleDatabaseConnection>(connDenied)),
                       probe,
                       deniedSource))
            {
                await TestWait.WithTimeout(vmDenied.ConnectAsync(SyntheticConnectionData.CreateSettings(), TimeSpan.FromSeconds(2)), 2000);
                await TestWait.WithTimeout(vmDenied.ApplyTracePathPolicyAsync(MappedPolicy), 2000);
                await TestWait.WithTimeout(vmDenied.LastRefreshTask, 2000);
                vmDenied.SessionsPanel.SelectedSession = vmDenied.Sessions[0];

                TraceControlOperationResult res = await TestWait.WithTimeout(vmDenied.StartTraceAsync(), 2000);
                TestAssert.Equal(TraceControlOperationStatus.Failed, res.Status);
                TestAssert.Equal(0, connDenied.EnableCallCount);
                TestAssert.True(vmDenied.RetainedTraceBaseline is null, "Failed baseline must not be retained.");
            }
        });
    }

    public static void TestRaceDuringBaselineCapturePreventsEnable()
    {
        SingleThreadTestContext.Run(async () =>
        {
            var probe = new FakeTraceFileProbe((_, _) => TraceFileProbeResult.Accessible(16));

            // Case A: session becomes Enabled during baseline capture.
            int queryCountA = 0;
            var sourceA = new FakeTraceFileSource();
            sourceA.SetOpenHandler((_, _) =>
                TraceFileOpenResult.Opened(sourceA.CreateHandle(new byte[16], new TraceFileIdentity(1, 10))));
            var connA = new FakeOracleConnection(
                TestIdentity,
                _ => Task.FromResult<IReadOnlyList<OracleSessionInfo>>(new[] { MakeSession() }),
                (_, _) =>
                {
                    int n = Interlocked.Increment(ref queryCountA);
                    return Task.FromResult(MakeSnapshot(
                        TestIdentity,
                        MakeStateRow(sqlTrace: n == 1 ? "DISABLED" : "ENABLED")));
                });
            using (var vmA = new MainViewModel(
                       new FakeOracleConnector((_, _) => Task.FromResult<IOracleDatabaseConnection>(connA)),
                       probe,
                       sourceA))
            {
                await TestWait.WithTimeout(vmA.ConnectAsync(SyntheticConnectionData.CreateSettings(), TimeSpan.FromSeconds(2)), 2000);
                await TestWait.WithTimeout(vmA.ApplyTracePathPolicyAsync(MappedPolicy), 2000);
                await TestWait.WithTimeout(vmA.LastRefreshTask, 2000);
                vmA.SessionsPanel.SelectedSession = vmA.Sessions[0];

                TraceControlOperationResult res = await TestWait.WithTimeout(vmA.StartTraceAsync(), 2000);
                TestAssert.Equal(TraceControlOperationStatus.Rejected, res.Status);
                TestAssert.Equal(0, connA.EnableCallCount);
                TestAssert.True(vmA.RetainedTraceBaseline is null, "Aborted baseline must be disposed and cleared.");
                TestAssert.Equal(0, sourceA.ActiveHandleCount);
            }

            // Case B: TRACEFILE changes during baseline capture.
            int queryCountB = 0;
            var connB = new FakeOracleConnection(
                TestIdentity,
                _ => Task.FromResult<IReadOnlyList<OracleSessionInfo>>(new[] { MakeSession() }),
                (_, _) =>
                {
                    int n = Interlocked.Increment(ref queryCountB);
                    return Task.FromResult(MakeSnapshot(
                        TestIdentity,
                        MakeStateRow(traceFile: n == 1 ? ServerTracePath : "/u01/trace/other_42.trc")));
                });
            using (var vmB = new MainViewModel(
                       new FakeOracleConnector((_, _) => Task.FromResult<IOracleDatabaseConnection>(connB)),
                       probe,
                       sourceA))
            {
                await TestWait.WithTimeout(vmB.ConnectAsync(SyntheticConnectionData.CreateSettings(), TimeSpan.FromSeconds(2)), 2000);
                await TestWait.WithTimeout(vmB.ApplyTracePathPolicyAsync(MappedPolicy), 2000);
                await TestWait.WithTimeout(vmB.LastRefreshTask, 2000);
                vmB.SessionsPanel.SelectedSession = vmB.Sessions[0];

                TraceControlOperationResult res = await TestWait.WithTimeout(vmB.StartTraceAsync(), 2000);
                TestAssert.Equal(TraceControlOperationStatus.Rejected, res.Status);
                TestAssert.Equal(0, connB.EnableCallCount);
                TestAssert.True(vmB.RetainedTraceBaseline is null, "Stale baseline must be discarded.");
            }
        });
    }

    public static void TestStartFailuresAndUncertainEnableRecovery()
    {
        SingleThreadTestContext.Run(async () =>
        {
            var probe = new FakeTraceFileProbe((_, _) => TraceFileProbeResult.Accessible(32));
            var source = new FakeTraceFileSource();
            source.SetOpenHandler((_, _) =>
                TraceFileOpenResult.Opened(source.CreateHandle(new byte[32], new TraceFileIdentity(1, 20))));

            // Case 1: Enable throws uncertain error (IOException) -> Unconfirmed with recovery SQL and CanAttemptStop=false.
            var connUncertain = new FakeOracleConnection(
                TestIdentity,
                _ => Task.FromResult<IReadOnlyList<OracleSessionInfo>>(new[] { MakeSession() }),
                (_, _) => Task.FromResult(MakeSnapshot(TestIdentity, MakeStateRow(sqlTrace: "DISABLED"))),
                (_, _, _, _, _) => Task.FromException(new IOException("password=S3cret!Value")));
            using (var vm1 = new MainViewModel(
                       new FakeOracleConnector((_, _) => Task.FromResult<IOracleDatabaseConnection>(connUncertain)),
                       probe,
                       source))
            {
                await TestWait.WithTimeout(vm1.ConnectAsync(SyntheticConnectionData.CreateSettings(), TimeSpan.FromSeconds(2)), 2000);
                await TestWait.WithTimeout(vm1.ApplyTracePathPolicyAsync(MappedPolicy), 2000);
                await TestWait.WithTimeout(vm1.LastRefreshTask, 2000);
                vm1.SessionsPanel.SelectedSession = vm1.Sessions[0];

                TraceControlOperationResult res = await TestWait.WithTimeout(vm1.StartTraceAsync(), 2000);
                TestAssert.Equal(TraceControlOperationStatus.Unconfirmed, res.Status);
                TestAssert.Equal(TraceControlPhase.Unconfirmed, res.Phase);
                TestAssert.True(!res.Message.Contains("S3cret"), "Error must not leak credentials.");
                TestAssert.True(res.Message.IndexOf("DBA", StringComparison.OrdinalIgnoreCase) >= 0,
                    "Uncertain enable warning must instruct manual DBA verification before disabling.");
                TestAssert.True(res.RecoveryGuidance is not null &&
                                res.RecoveryGuidance.Contains("SESSION_TRACE_DISABLE") &&
                                res.RecoveryGuidance.Contains("42") &&
                                res.RecoveryGuidance.Contains("1001"),
                    "Recovery guidance must include manual disable SQL with pinned SID and SERIAL#.");
                TestAssert.True(!vm1.CanStopTrace, "Stop must remain disabled when enable ownership is unconfirmed.");
                TestAssert.True(vm1.TraceControlPanel.CanCheckStatus, "Check status should be enabled on live connection.");
                TestAssert.True(vm1.TraceControlPanel.CanClearWarning, "Clear warning should be enabled.");
                TestAssert.True(!vm1.CanStartTrace, "New start must be blocked while Unconfirmed.");
            }

            // Case 2: Enable returns normally, post-enable query still reports Disabled -> Unconfirmed.
            var connStillOff = new FakeOracleConnection(
                TestIdentity,
                _ => Task.FromResult<IReadOnlyList<OracleSessionInfo>>(new[] { MakeSession() }),
                (_, _) => Task.FromResult(MakeSnapshot(TestIdentity, MakeStateRow(sqlTrace: "DISABLED"))),
                (_, _, _, _, _) => Task.CompletedTask);
            using (var vm2 = new MainViewModel(
                       new FakeOracleConnector((_, _) => Task.FromResult<IOracleDatabaseConnection>(connStillOff)),
                       probe,
                       source))
            {
                await TestWait.WithTimeout(vm2.ConnectAsync(SyntheticConnectionData.CreateSettings(), TimeSpan.FromSeconds(2)), 2000);
                await TestWait.WithTimeout(vm2.ApplyTracePathPolicyAsync(MappedPolicy), 2000);
                await TestWait.WithTimeout(vm2.LastRefreshTask, 2000);
                vm2.SessionsPanel.SelectedSession = vm2.Sessions[0];

                TraceControlOperationResult res = await TestWait.WithTimeout(vm2.StartTraceAsync(), 2000);
                TestAssert.Equal(TraceControlOperationStatus.Unconfirmed, res.Status);
                TestAssert.Equal(false, res.ObservedTraceEnabled);
                TestAssert.True(!vm2.CanStopTrace, "Stop must remain disabled when post-enable reports Disabled.");
                TestAssert.True(res.RecoveryGuidance is not null, "Recovery guidance required.");
            }

            // Case 3: Enable returns normally, post-enable check fails -> Unconfirmed without automatic stop authority.
            int qCount3 = 0;
            var connPostFail = new FakeOracleConnection(
                TestIdentity,
                _ => Task.FromResult<IReadOnlyList<OracleSessionInfo>>(new[] { MakeSession() }),
                (_, _) =>
                {
                    int n = Interlocked.Increment(ref qCount3);
                    if (n <= 2)
                    {
                        return Task.FromResult(MakeSnapshot(TestIdentity, MakeStateRow(sqlTrace: "DISABLED")));
                    }

                    return Task.FromException<SessionServerSnapshot>(new InvalidOperationException("transient post-check failure"));
                },
                (_, _, _, _, _) => Task.CompletedTask);
            using (var vm3 = new MainViewModel(
                       new FakeOracleConnector((_, _) => Task.FromResult<IOracleDatabaseConnection>(connPostFail)),
                       probe,
                       source))
            {
                await TestWait.WithTimeout(vm3.ConnectAsync(SyntheticConnectionData.CreateSettings(), TimeSpan.FromSeconds(2)), 2000);
                await TestWait.WithTimeout(vm3.ApplyTracePathPolicyAsync(MappedPolicy), 2000);
                await TestWait.WithTimeout(vm3.LastRefreshTask, 2000);
                vm3.SessionsPanel.SelectedSession = vm3.Sessions[0];

                TraceControlOperationResult res = await TestWait.WithTimeout(vm3.StartTraceAsync(), 2000);
                TestAssert.Equal(TraceControlOperationStatus.Unconfirmed, res.Status);
                TestAssert.True(!vm3.CanStopTrace,
                    "Stop must remain disabled when post-enable verification failed and ownership is unconfirmed.");
                TestAssert.True(
                    res.Message.IndexOf("DBA", StringComparison.OrdinalIgnoreCase) >= 0 &&
                    res.RecoveryGuidance is not null &&
                    res.RecoveryGuidance.Contains("SESSION_TRACE_DISABLE"),
                    "Unconfirmed post-enable failure must require manual DBA verification with recovery SQL.");
                TraceControlOperationResult stopAttempt = await TestWait.WithTimeout(vm3.StopTraceAsync(), 2000);
                TestAssert.Equal(TraceControlOperationStatus.Rejected, stopAttempt.Status);
                TestAssert.Equal(0, connPostFail.DisableCallCount);
            }
        });
    }

    public static void TestStopFailuresSidReuseSessionExitAndRecovery()
    {
        SingleThreadTestContext.Run(async () =>
        {
            var probe = new FakeTraceFileProbe((_, _) => TraceFileProbeResult.Accessible(32));
            var source = new FakeTraceFileSource();
            source.SetOpenHandler((_, _) =>
                TraceFileOpenResult.Opened(source.CreateHandle(new byte[32], new TraceFileIdentity(1, 30))));

            // Case 1: SID reused before stop -> SessionAlreadyGone, Disable MUST NOT be called!
            bool enabled1 = false;
            bool reused = false;
            var connReused = new FakeOracleConnection(
                TestIdentity,
                _ => Task.FromResult<IReadOnlyList<OracleSessionInfo>>(new[] { MakeSession() }),
                (_, _) => Task.FromResult(MakeSnapshot(
                    TestIdentity,
                    reused
                        ? MakeStateRow(serial: 2222, sqlTrace: "ENABLED")
                        : MakeStateRow(sqlTrace: enabled1 ? "ENABLED" : "DISABLED"))),
                (_, _, _, _, _) =>
                {
                    enabled1 = true;
                    return Task.CompletedTask;
                });
            using (var vm1 = new MainViewModel(
                       new FakeOracleConnector((_, _) => Task.FromResult<IOracleDatabaseConnection>(connReused)),
                       probe,
                       source))
            {
                await TestWait.WithTimeout(vm1.ConnectAsync(SyntheticConnectionData.CreateSettings(), TimeSpan.FromSeconds(2)), 2000);
                await TestWait.WithTimeout(vm1.ApplyTracePathPolicyAsync(MappedPolicy), 2000);
                await TestWait.WithTimeout(vm1.LastRefreshTask, 2000);
                vm1.SessionsPanel.SelectedSession = vm1.Sessions[0];
                await TestWait.WithTimeout(vm1.StartTraceAsync(), 2000);

                reused = true;
                TraceControlOperationResult stopped = await TestWait.WithTimeout(vm1.StopTraceAsync(), 2000);
                TestAssert.Equal(TraceControlOperationStatus.SessionAlreadyGone, stopped.Status);
                TestAssert.Equal(TraceControlPhase.Idle, stopped.Phase);
                TestAssert.Equal(0, connReused.DisableCallCount);
            }

            // Case 2: Post-disable still Enabled -> Unconfirmed, then CheckStatus confirms Disabled -> Idle!
            bool enabled2 = false;
            bool stickEnabled = true;
            var connRecover = new FakeOracleConnection(
                TestIdentity,
                _ => Task.FromResult<IReadOnlyList<OracleSessionInfo>>(new[] { MakeSession() }),
                (_, _) => Task.FromResult(MakeSnapshot(TestIdentity, MakeStateRow(sqlTrace: enabled2 ? "ENABLED" : "DISABLED"))),
                (_, _, _, _, _) =>
                {
                    enabled2 = true;
                    return Task.CompletedTask;
                },
                (_, _, _) =>
                {
                    if (!stickEnabled)
                    {
                        enabled2 = false;
                    }

                    return Task.CompletedTask;
                });
            using (var vm2 = new MainViewModel(
                       new FakeOracleConnector((_, _) => Task.FromResult<IOracleDatabaseConnection>(connRecover)),
                       probe,
                       source))
            {
                await TestWait.WithTimeout(vm2.ConnectAsync(SyntheticConnectionData.CreateSettings(), TimeSpan.FromSeconds(2)), 2000);
                await TestWait.WithTimeout(vm2.ApplyTracePathPolicyAsync(MappedPolicy), 2000);
                await TestWait.WithTimeout(vm2.LastRefreshTask, 2000);
                vm2.SessionsPanel.SelectedSession = vm2.Sessions[0];
                await TestWait.WithTimeout(vm2.StartTraceAsync(), 2000);

                TraceControlOperationResult unconfirmedStop = await TestWait.WithTimeout(vm2.StopTraceAsync(), 2000);
                TestAssert.Equal(TraceControlOperationStatus.Unconfirmed, unconfirmedStop.Status);
                TestAssert.Equal(true, unconfirmedStop.ObservedTraceEnabled);
                TestAssert.True(!vm2.CanStartTrace, "Start must stay blocked while Unconfirmed.");

                // Manual retry of status while still enabled stays Unconfirmed.
                TraceControlOperationResult stillOn = await TestWait.WithTimeout(vm2.CheckTraceStatusAsync(), 2000);
                TestAssert.Equal(TraceControlOperationStatus.Unconfirmed, stillOn.Status);
                TestAssert.Equal(true, stillOn.ObservedTraceEnabled);

                // DBA disables externally; CheckStatus confirms Disabled and returns Idle.
                enabled2 = false;
                TraceControlOperationResult confirmed = await TestWait.WithTimeout(vm2.CheckTraceStatusAsync(), 2000);
                TestAssert.Equal(TraceControlOperationStatus.StatusConfirmed, confirmed.Status);
                TestAssert.Equal(TraceControlPhase.Idle, confirmed.Phase);
                TestAssert.Equal(false, confirmed.ObservedTraceEnabled);

                // Verify explicit ClearWarning flow as well.
                stickEnabled = true;
                await TestWait.WithTimeout(vm2.StartTraceAsync(), 2000);
                await TestWait.WithTimeout(vm2.StopTraceAsync(), 2000);
                TestAssert.Equal(TraceControlPhase.Unconfirmed, vm2.TraceController.Phase);
                TraceControlOperationResult cleared = vm2.ClearTraceWarning();
                TestAssert.Equal(TraceControlOperationStatus.Cleared, cleared.Status);
                TestAssert.Equal(TraceControlPhase.Idle, cleared.Phase);
            }
        });
    }

    public static void TestAutoStopTimeoutSessionExitAndConnectionLoss()
    {
        SingleThreadTestContext.Run(async () =>
        {
            var probe = new FakeTraceFileProbe((_, _) => TraceFileProbeResult.Accessible(32));
            var source = new FakeTraceFileSource();
            source.SetOpenHandler((_, _) =>
                TraceFileOpenResult.Opened(source.CreateHandle(new byte[32], new TraceFileIdentity(1, 40))));

            var timerGate = new TaskCompletionSource<object?>(TaskCreationOptions.RunContinuationsAsynchronously);
            var timerStarted = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
            var stopFinished = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);

            bool enabled = false;
            bool dropRefresh = false;
            bool sessionGone = false;

            var connection = new FakeOracleConnection(
                TestIdentity,
                _ =>
                {
                    if (dropRefresh)
                    {
                        return Task.FromException<IReadOnlyList<OracleSessionInfo>>(new IOException("connection dropped"));
                    }

                    return Task.FromResult<IReadOnlyList<OracleSessionInfo>>(
                        sessionGone ? Array.Empty<OracleSessionInfo>() : new[] { MakeSession() });
                },
                (_, _) => Task.FromResult(sessionGone
                    ? MakeSnapshot(TestIdentity)
                    : MakeSnapshot(TestIdentity, MakeStateRow(sqlTrace: enabled ? "ENABLED" : "DISABLED"))),
                (_, _, _, _, _) =>
                {
                    enabled = true;
                    return Task.CompletedTask;
                },
                (_, _, _) =>
                {
                    enabled = false;
                    return Task.CompletedTask;
                });

            using var vm = new MainViewModel(
                new FakeOracleConnector((_, _) => Task.FromResult<IOracleDatabaseConnection>(connection)),
                probe,
                source,
                traceDelayAsync: (_, ct) =>
                {
                    timerStarted.TrySetResult(true);
                    var tcs = new TaskCompletionSource<object?>(TaskCreationOptions.RunContinuationsAsynchronously);
                    ct.Register(() => tcs.TrySetCanceled(ct));
                    timerGate.Task.ContinueWith(_ => tcs.TrySetResult(null), TaskScheduler.Default);
                    return tcs.Task;
                });

            vm.TraceController.StateChanged += (_, s) =>
            {
                if (s.Phase == TraceControlPhase.Idle && connection.DisableCallCount > 0)
                {
                    stopFinished.TrySetResult(true);
                }
            };

            await TestWait.WithTimeout(vm.ConnectAsync(SyntheticConnectionData.CreateSettings(), TimeSpan.FromSeconds(2)), 2000);
            await TestWait.WithTimeout(vm.ApplyTracePathPolicyAsync(MappedPolicy), 2000);
            await TestWait.WithTimeout(vm.LastRefreshTask, 2000);
            vm.SessionsPanel.SelectedSession = vm.Sessions[0];

            TraceControlOperationResult started = await TestWait.WithTimeout(
                vm.StartTraceAsync(new TraceStartOptions(waits: true, binds: false, timeLimit: TimeSpan.FromMinutes(1))),
                2000);
            TestAssert.Equal(TraceControlOperationStatus.Started, started.Status);
            await TestWait.WithTimeout(timerStarted.Task, 2000);

            // Trigger deterministic timeout.
            timerGate.SetResult(null);
            await TestWait.WithTimeout(stopFinished.Task, 3000);
            TestAssert.Equal(TraceControlPhase.Idle, vm.TraceController.Phase);
            TestAssert.Equal(1, connection.DisableCallCount);
            TestAssert.True(!enabled, "Server trace flag should be disabled after timeout.");

            // Session exit detected via refresh triggers verification and transitions cleanly to Idle.
            await TestWait.WithTimeout(vm.StartTraceAsync(new TraceStartOptions(true, false, null)), 2000);
            TestAssert.Equal(TraceControlPhase.Tracing, vm.TraceController.Phase);
            sessionGone = true;
            await TestWait.WithTimeout(vm.RefreshSessionsAsync(), 2000);
            DateTime deadline = DateTime.UtcNow.AddSeconds(2);
            while (vm.TraceController.Phase != TraceControlPhase.Idle && DateTime.UtcNow < deadline)
            {
                await Task.Delay(10);
            }

            TestAssert.Equal(TraceControlPhase.Idle, vm.TraceController.Phase);

            // Connection loss detected during refresh transitions active trace to Unconfirmed with recovery guidance!
            sessionGone = false;
            enabled = false;
            await TestWait.WithTimeout(vm.RefreshSessionsAsync(), 2000);
            vm.SessionsPanel.SelectedSession = vm.Sessions[0];
            await TestWait.WithTimeout(vm.StartTraceAsync(new TraceStartOptions(true, false, null)), 2000);
            TestAssert.Equal(TraceControlPhase.Tracing, vm.TraceController.Phase);

            dropRefresh = true;
            SessionQueryResult lostRefresh = await TestWait.WithTimeout(vm.RefreshSessionsAsync(), 2000);
            TestAssert.Equal(SessionQueryStatus.Failed, lostRefresh.Status);
            TestAssert.Equal(TraceControlPhase.Unconfirmed, vm.TraceController.Phase);
            TestAssert.True(vm.TraceControlPanel.HasRecoveryGuidance, "Connection loss must display recovery guidance.");
        });
    }

    public static void TestDisconnectDuringTracingSlowRefreshAndCloseCleanup()
    {
        SingleThreadTestContext.Run(async () =>
        {
            var probe = new FakeTraceFileProbe((_, _) => TraceFileProbeResult.Accessible(32));
            var source = new FakeTraceFileSource();
            source.SetOpenHandler((_, _) =>
                TraceFileOpenResult.Opened(source.CreateHandle(new byte[32], new TraceFileIdentity(1, 50))));

            // Case 1: Disconnect while Tracing AND a slow refresh is running!
            // Must cancel refresh, wait boundedly, stop trace BEFORE closing connection, zero concurrent commands!
            using var refreshStarted = new ManualResetEventSlim(false);
            using var refreshExited = new ManualResetEventSlim(false);
            bool enabled1 = false;
            int listCall1 = 0;

            var conn1 = new FakeOracleConnection(
                TestIdentity,
                async ct =>
                {
                    int n = Interlocked.Increment(ref listCall1);
                    if (n == 1)
                    {
                        return new[] { MakeSession() };
                    }

                    refreshStarted.Set();
                    try
                    {
                        await Task.Delay(5000, ct);
                    }
                    catch (OperationCanceledException)
                    {
                    }
                    finally
                    {
                        refreshExited.Set();
                    }

                    return new[] { MakeSession() };
                },
                (_, _) => Task.FromResult(MakeSnapshot(TestIdentity, MakeStateRow(sqlTrace: enabled1 ? "ENABLED" : "DISABLED"))),
                (_, _, _, _, _) =>
                {
                    enabled1 = true;
                    return Task.CompletedTask;
                },
                (_, _, _) =>
                {
                    enabled1 = false;
                    return Task.CompletedTask;
                });

            using (var vm1 = new MainViewModel(
                       new FakeOracleConnector((_, _) => Task.FromResult<IOracleDatabaseConnection>(conn1)),
                       probe,
                       source,
                       traceCloseCleanupTimeout: TimeSpan.FromSeconds(3)))
            {
                await TestWait.WithTimeout(vm1.ConnectAsync(SyntheticConnectionData.CreateSettings(), TimeSpan.FromSeconds(2)), 2000);
                await TestWait.WithTimeout(vm1.ApplyTracePathPolicyAsync(MappedPolicy), 2000);
                await TestWait.WithTimeout(vm1.LastRefreshTask, 2000);
                vm1.SessionsPanel.SelectedSession = vm1.Sessions[0];
                await TestWait.WithTimeout(vm1.StartTraceAsync(), 2000);

                Task<SessionQueryResult> slowRefresh = vm1.RefreshSessionsAsync(TimeSpan.FromSeconds(10));
                TestAssert.True(refreshStarted.Wait(2000), "Slow refresh should start.");

                await TestWait.WithTimeout(vm1.DisconnectAsync(), 4000);
                TestAssert.True(refreshExited.Wait(2000), "Slow refresh should be canceled and exit.");
                TestAssert.Equal(TraceControlOperationStatus.Stopped, vm1.LastDisconnectTraceResult!.Status);
                TestAssert.Equal(TraceControlPhase.Idle, vm1.TraceController.Phase);
                TestAssert.Equal(1, conn1.DisableCallCount);
                TestAssert.Equal(1, conn1.MaxConcurrentCommands);
                TestAssert.True(!conn1.DisposedDuringCommand, "Connection must not be disposed while trace stop executes.");
                TestAssert.True(!vm1.IsConnected, "Should be disconnected after cleanup.");
                await TestWait.WithTimeout(slowRefresh, 2000);
            }

            // Case 2: Application close bounded timeout when Disable blocks -> Unconfirmed promptly, never hangs!
            using var releaseDisable = new ManualResetEventSlim(false);
            bool enabled2 = false;
            var connStuck = new FakeOracleConnection(
                TestIdentity,
                _ => Task.FromResult<IReadOnlyList<OracleSessionInfo>>(new[] { MakeSession() }),
                (_, _) => Task.FromResult(MakeSnapshot(TestIdentity, MakeStateRow(sqlTrace: enabled2 ? "ENABLED" : "DISABLED"))),
                (_, _, _, _, _) =>
                {
                    enabled2 = true;
                    return Task.CompletedTask;
                },
                (_, _, _) =>
                {
                    releaseDisable.Wait(5000);
                    return Task.CompletedTask;
                });

            using (var vm2 = new MainViewModel(
                       new FakeOracleConnector((_, _) => Task.FromResult<IOracleDatabaseConnection>(connStuck)),
                       probe,
                       source,
                       traceCloseCleanupTimeout: TimeSpan.FromMilliseconds(150)))
            {
                try
                {
                    await TestWait.WithTimeout(vm2.ConnectAsync(SyntheticConnectionData.CreateSettings(), TimeSpan.FromSeconds(2)), 2000);
                    await TestWait.WithTimeout(vm2.ApplyTracePathPolicyAsync(MappedPolicy), 2000);
                    await TestWait.WithTimeout(vm2.LastRefreshTask, 2000);
                    vm2.SessionsPanel.SelectedSession = vm2.Sessions[0];
                    await TestWait.WithTimeout(vm2.StartTraceAsync(), 2000);

                    var sw = Stopwatch.StartNew();
                    TraceControlOperationResult closeResult = await TestWait.WithTimeout(vm2.StopTraceForCloseAsync(), 2000);
                    sw.Stop();

                    TestAssert.True(sw.ElapsedMilliseconds < 1500, "Close cleanup must stay bounded and responsive.");
                    TestAssert.Equal(TraceControlOperationStatus.Unconfirmed, closeResult.Status);
                    TestAssert.Equal(TraceControlPhase.Unconfirmed, vm2.TraceController.Phase);
                    TestAssert.True(vm2.TraceControlPanel.HasRecoveryGuidance, "Unconfirmed close must show recovery guidance.");

                    // Now disconnect releases connection and preserves warning while disabling server-dependent buttons.
                    await TestWait.WithTimeout(vm2.DisconnectAsync(), 2000);
                    TestAssert.Equal(TraceControlPhase.Unconfirmed, vm2.TraceController.Phase);
                    TestAssert.True(!vm2.TraceControlPanel.CanCheckStatus, "Check status must disable once disconnected.");
                    TestAssert.True(!vm2.CanStopTrace, "Stop must disable once disconnected.");
                    TestAssert.True(vm2.TraceControlPanel.CanClearWarning, "Clear warning remains enabled.");
                }
                finally
                {
                    releaseDisable.Set();
                }
            }
        });
    }

    public static void TestConflictingActionsAndDisconnectDuringStartingBeforeEnable()
    {
        SingleThreadTestContext.Run(async () =>
        {
            var probe = new FakeTraceFileProbe((_, _) => TraceFileProbeResult.Accessible(32));
            using var baselineStarted = new ManualResetEventSlim(false);
            using var releaseBaseline = new ManualResetEventSlim(false);

            var source = new FakeTraceFileSource();
            source.SetOpenHandler((_, _) =>
            {
                baselineStarted.Set();
                releaseBaseline.Wait(5000);
                return TraceFileOpenResult.Opened(source.CreateHandle(new byte[32], new TraceFileIdentity(1, 60)));
            });

            var conn = new FakeOracleConnection(
                TestIdentity,
                _ => Task.FromResult<IReadOnlyList<OracleSessionInfo>>(new[] { MakeSession() }),
                (_, _) => Task.FromResult(MakeSnapshot(TestIdentity, MakeStateRow(sqlTrace: "DISABLED"))));

            using var vm = new MainViewModel(
                new FakeOracleConnector((_, _) => Task.FromResult<IOracleDatabaseConnection>(conn)),
                probe,
                source,
                traceCloseCleanupTimeout: TimeSpan.FromSeconds(2));

            await TestWait.WithTimeout(vm.ConnectAsync(SyntheticConnectionData.CreateSettings(), TimeSpan.FromSeconds(2)), 2000);
            await TestWait.WithTimeout(vm.ApplyTracePathPolicyAsync(MappedPolicy), 2000);
            await TestWait.WithTimeout(vm.LastRefreshTask, 2000);
            vm.SessionsPanel.SelectedSession = vm.Sessions[0];

            // Start trace and pause inside baseline capture (before enable).
            Task<TraceControlOperationResult> startTask = vm.StartTraceAsync();
            TestAssert.True(baselineStarted.Wait(2000), "Baseline capture should begin.");

            // Conflicting actions during Starting must be rejected cleanly.
            TraceControlOperationResult overlapStart = await TestWait.WithTimeout(vm.StartTraceAsync(), 2000);
            TestAssert.Equal(TraceControlOperationStatus.Rejected, overlapStart.Status);
            SessionQueryResult overlapRefresh = await TestWait.WithTimeout(vm.RefreshSessionsAsync(), 2000);
            TestAssert.Equal(SessionQueryStatus.Busy, overlapRefresh.Status);

            // Disconnect cancels before enable is invoked!
            Task disconnectTask = vm.DisconnectAsync();
            releaseBaseline.Set();

            TraceControlOperationResult startResult = await TestWait.WithTimeout(startTask, 2000);
            await TestWait.WithTimeout(disconnectTask, 2000);

            TestAssert.Equal(TraceControlOperationStatus.Canceled, startResult.Status);
            TestAssert.Equal(0, conn.EnableCallCount);
            TestAssert.Equal(0, conn.DisableCallCount);
            TestAssert.Equal(TraceControlPhase.Idle, vm.TraceController.Phase);
            TestAssert.True(!vm.IsConnected, "Should be disconnected.");
        });
    }

    public static void TestTraceOptionsDefaultsValidationAndOfflinePreservation()
    {
        var defaults = new global::OracleTracer.TraceOptions();
        TestAssert.True(defaults.CaptureWaits, "Waits should default to on.");
        TestAssert.True(!defaults.CaptureBindValues, "Binds must default to off.");
        TestAssert.True(!defaults.EnableTimeLimit, "Time limit should be optional and off by default.");
        TestAssert.True(defaults.EffectiveTimeLimit is null, "EffectiveTimeLimit should be null when disabled.");

        var vm = new TraceOptionsDialogViewModel(defaults);
        TestAssert.True(!vm.TrySave(true, false, true, "0"), "Zero time limit must be rejected.");
        TestAssert.True(!vm.TrySave(true, false, true, "-5"), "Negative time limit must be rejected.");
        TestAssert.True(!vm.TrySave(true, false, true, "abc"), "Non-numeric time limit must be rejected.");
        TestAssert.True(!vm.TrySave(true, false, true, "61"), "Above-max time limit must be rejected.");
        TestAssert.True(vm.TrySave(true, true, false, ""), "Empty minutes must be accepted when time limit is off.");
        TestAssert.True(vm.ResultOptions.EffectiveTimeLimit is null, "Disabled time limit yields null TimeSpan.");
        TestAssert.True(vm.TrySave(false, true, true, "10"), "Positive whole minute limit should succeed.");
        TestAssert.Equal(TimeSpan.FromMinutes(10), vm.ResultOptions.EffectiveTimeLimit);

        // Verify offline .trc loading remains completely preserved during live trace start/stop/disconnect.
        SingleThreadTestContext.Run(async () =>
        {
            byte[] offlineContent = Encoding.UTF8.GetBytes("EXEC #1:c=1,e=10,r=1\r\n");
            byte[] liveContent = Encoding.UTF8.GetBytes("HEADER\r\n");
            bool enabled = false;

            var source = new FakeTraceFileSource();
            source.SetOpenHandler((path, _) =>
            {
                byte[] bytes = path.IndexOf("offline_keep", StringComparison.OrdinalIgnoreCase) >= 0
                    ? offlineContent
                    : liveContent;
                return TraceFileOpenResult.Opened(source.CreateHandle(bytes, new TraceFileIdentity(1, 90)));
            });
            var probe = new FakeTraceFileProbe((_, _) => TraceFileProbeResult.Accessible(liveContent.Length));
            var conn = new FakeOracleConnection(
                TestIdentity,
                _ => Task.FromResult<IReadOnlyList<OracleSessionInfo>>(new[] { MakeSession() }),
                (_, _) => Task.FromResult(MakeSnapshot(TestIdentity, MakeStateRow(sqlTrace: enabled ? "ENABLED" : "DISABLED"))),
                (_, _, _, _, _) => { enabled = true; return Task.CompletedTask; },
                (_, _, _) => { enabled = false; return Task.CompletedTask; });

            using var main = new MainViewModel(
                new FakeOracleConnector((_, _) => Task.FromResult<IOracleDatabaseConnection>(conn)),
                probe,
                source);

            await TestWait.WithTimeout(main.OpenTraceFileAsync(@"C:\synthetic\offline_keep.trc"), 2000);
            TestAssert.Equal("offline_keep.trc", main.SelectedTraceFileName);
            TestAssert.Equal(1, main.TraceEvents.Count);

            await TestWait.WithTimeout(main.ConnectAsync(SyntheticConnectionData.CreateSettings(), TimeSpan.FromSeconds(2)), 2000);
            await TestWait.WithTimeout(main.ApplyTracePathPolicyAsync(MappedPolicy), 2000);
            await TestWait.WithTimeout(main.LastRefreshTask, 2000);
            main.SessionsPanel.SelectedSession = main.Sessions[0];
            await TestWait.WithTimeout(main.StartTraceAsync(), 2000);
            TestAssert.Equal("offline_keep.trc", main.SelectedTraceFileName);
            TestAssert.Equal(1, main.TraceEvents.Count);

            await TestWait.WithTimeout(main.DisconnectAsync(), 2000);
            TestAssert.Equal("offline_keep.trc", main.SelectedTraceFileName);
            TestAssert.Equal(1, main.TraceEvents.Count);
            TestAssert.True(main.CanOpenTraceFile, "Open .trc must remain enabled.");
        });
    }

    public static void TestTraceControlToolbarSessionsStripAndOptionsDialogOnSta()
    {
        WpfStaHost.EnsureApplication();
        SynchronizationContext? previous = SynchronizationContext.Current;
        SynchronizationContext.SetSynchronizationContext(
            new DispatcherSynchronizationContext(Dispatcher.CurrentDispatcher));
        try
        {
            var probe = new FakeTraceFileProbe((_, _) => TraceFileProbeResult.Accessible(10));
            var source = new FakeTraceFileSource();
            source.SetOpenHandler((_, _) =>
                TraceFileOpenResult.Opened(source.CreateHandle(new byte[10], new TraceFileIdentity(1, 99))));
            var conn = new FakeOracleConnection(
                TestIdentity,
                _ => Task.FromResult<IReadOnlyList<OracleSessionInfo>>(new[] { MakeSession() }),
                (_, _) => Task.FromResult(MakeSnapshot(TestIdentity, MakeStateRow(sqlTrace: "DISABLED"))));

            using var vm = new MainViewModel(
                new FakeOracleConnector((_, _) => Task.FromResult<IOracleDatabaseConnection>(conn)),
                probe,
                source);

            var toolbar = new ToolbarView { DataContext = vm.Toolbar };
            var sessionsView = new SessionsView { DataContext = vm.SessionsPanel };
            WpfStaHost.PumpDispatcher();

            Button startBtn = WpfStaHost.RequireControl<Button>(toolbar, "StartTraceButton");
            Button stopBtn = WpfStaHost.RequireControl<Button>(toolbar, "StopTraceButton");
            Button optionsBtn = WpfStaHost.RequireControl<Button>(toolbar, "TraceOptionsButton");
            DataGrid grid = WpfStaHost.RequireControl<DataGrid>(sessionsView, "SessionsDataGrid");
            TextBox statusBox = WpfStaHost.RequireControl<TextBox>(sessionsView, "TraceControlStatusTextBox");
            TextBox recoveryBox = WpfStaHost.RequireControl<TextBox>(sessionsView, "TraceControlRecoveryTextBox");
            Button checkBtn = WpfStaHost.RequireControl<Button>(sessionsView, "CheckTraceStatusButton");
            Button clearBtn = WpfStaHost.RequireControl<Button>(sessionsView, "ClearTraceWarningButton");

            TestAssert.Equal(10, grid.Columns.Count);
            TestAssert.True(statusBox.IsReadOnly && recoveryBox.IsReadOnly, "Trace control status and recovery text must be read-only selectable.");
            TestAssert.True(!startBtn.IsEnabled && !stopBtn.IsEnabled, "Start/Stop should start disabled while disconnected.");
            TestAssert.Equal(Visibility.Collapsed, recoveryBox.Visibility);
            TestAssert.True(optionsBtn.IsEnabled, "Trace options should be enabled while idle.");

            BindingExpression? startBinding = BindingOperations.GetBindingExpression(startBtn, UIElement.IsEnabledProperty);
            BindingExpression? stopBinding = BindingOperations.GetBindingExpression(stopBtn, UIElement.IsEnabledProperty);
            TestAssert.True(startBinding is not null && startBinding.Status == BindingStatus.Active, "Start IsEnabled binding must be active.");
            TestAssert.True(stopBinding is not null && stopBinding.Status == BindingStatus.Active, "Stop IsEnabled binding must be active.");

            // Simulate unconfirmed state -> recovery box and buttons become visible with plain text.
            var pin = new TraceTargetPin(1, TestIdentity, 42, 1001, ServerTracePath);
            string guidance = TraceControlOperationResult.BuildRecoveryGuidance(pin);
            vm.TraceControlPanel.ApplySnapshot(new TraceControlStateSnapshot(
                TraceControlPhase.Unconfirmed,
                "Unconfirmed trace on SID 42",
                guidance,
                pin,
                null,
                null,
                canAttemptStop: true,
                canCheckStatus: true,
                canClearWarning: true,
                isError: true,
                isPending: false,
                autoStopDeadlineUtc: null));
            WpfStaHost.PumpDispatcher();
            TestAssert.Equal(Visibility.Visible, recoveryBox.Visibility);
            TestAssert.True(recoveryBox.Text.Contains("SESSION_TRACE_DISABLE"), "Recovery box must show manual disable guidance.");
            TestAssert.True(checkBtn.IsEnabled && clearBtn.IsEnabled, "Check status and Clear warning buttons should enable.");

            // TraceOptionsDialog defaults, warning, disclaimer, and validation on STA.
            var dialog = new TraceOptionsDialog(new global::OracleTracer.TraceOptions());
            try
            {
                CheckBox waitsBox = WpfStaHost.RequireControl<CheckBox>(dialog, "CaptureWaitsCheckBox");
                CheckBox bindsBox = WpfStaHost.RequireControl<CheckBox>(dialog, "CaptureBindsCheckBox");
                TextBlock bindsWarn = WpfStaHost.RequireControl<TextBlock>(dialog, "BindsWarningTextBlock");
                CheckBox limitBox = WpfStaHost.RequireControl<CheckBox>(dialog, "EnableTimeLimitCheckBox");
                TextBox minutesBox = WpfStaHost.RequireControl<TextBox>(dialog, "AutoStopMinutesTextBox");
                TextBlock disclaimer = WpfStaHost.RequireControl<TextBlock>(dialog, "ClientTimerDisclaimerTextBlock");
                TextBlock errorBlock = WpfStaHost.RequireControl<TextBlock>(dialog, "ValidationErrorTextBlock");
                Button saveBtn = WpfStaHost.RequireControl<Button>(dialog, "SaveButton");

                TestAssert.True(waitsBox.IsChecked == true, "Waits checkbox should default checked.");
                TestAssert.True(bindsBox.IsChecked == false, "Binds checkbox must default unchecked.");
                TestAssert.True(bindsWarn.Text.IndexOf("sensitive", StringComparison.OrdinalIgnoreCase) >= 0,
                    "Sensitive data warning must be shown.");
                TestAssert.True(limitBox.IsChecked == false, "Time limit checkbox should default unchecked.");
                TestAssert.True(!minutesBox.IsEnabled, "Minutes textbox should disable when time limit is off.");
                TestAssert.True(disclaimer.Text.IndexOf("crash", StringComparison.OrdinalIgnoreCase) >= 0,
                    "Timer disclaimer must state it does not survive client crash.");

                limitBox.IsChecked = true;
                WpfStaHost.PumpDispatcher();
                TestAssert.True(minutesBox.IsEnabled, "Minutes textbox should enable when time limit is checked.");
                minutesBox.Text = "0";
                saveBtn.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                TestAssert.Equal(Visibility.Visible, errorBlock.Visibility);
            }
            finally
            {
                dialog.Close();
            }

            // MainWindow minimum-size layout check.
            var window = new MainWindow();
            try
            {
                window.Measure(new Size(760, 460));
                window.Arrange(new Rect(0, 0, 760, 460));
                window.UpdateLayout();
            }
            finally
            {
                window.Close();
            }
        }
        finally
        {
            SynchronizationContext.SetSynchronizationContext(previous);
        }
    }

    public static void TestStopRejectsUnknownSqlTraceEvenAfterConfirmedEnable()
    {
        SingleThreadTestContext.Run(async () =>
        {
            var probe = new FakeTraceFileProbe((_, _) => TraceFileProbeResult.Accessible(32));
            var source = new FakeTraceFileSource();
            source.SetOpenHandler((_, _) =>
                TraceFileOpenResult.Opened(source.CreateHandle(new byte[32], new TraceFileIdentity(1, 701))));

            string serverSqlTrace = "DISABLED";
            var connection = new FakeOracleConnection(
                TestIdentity,
                _ => Task.FromResult<IReadOnlyList<OracleSessionInfo>>(new[] { MakeSession(sqlTrace: "DISABLED") }),
                (_, _) => Task.FromResult(MakeSnapshot(TestIdentity, MakeStateRow(sqlTrace: serverSqlTrace))),
                (_, _, _, _, _) =>
                {
                    serverSqlTrace = "ENABLED";
                    return Task.CompletedTask;
                });

            using var vm = new MainViewModel(
                new FakeOracleConnector((_, _) => Task.FromResult<IOracleDatabaseConnection>(connection)),
                probe,
                source);

            await TestWait.WithTimeout(vm.ConnectAsync(SyntheticConnectionData.CreateSettings(), TimeSpan.FromSeconds(2)), 2000);
            await TestWait.WithTimeout(vm.ApplyTracePathPolicyAsync(MappedPolicy), 2000);
            await TestWait.WithTimeout(vm.LastRefreshTask, 2000);
            vm.SessionsPanel.SelectedSession = vm.Sessions[0];

            // Confirm enable succeeds first (enableConfirmed == true).
            TraceControlOperationResult started = await TestWait.WithTimeout(vm.StartTraceAsync(), 2000);
            TestAssert.Equal(TraceControlOperationStatus.Started, started.Status);
            TestAssert.Equal(TraceControlPhase.Tracing, vm.TraceController.Phase);

            // Server now reports unrecognized SQL_TRACE -> manual stop must refuse blind disable and return recovery guidance.
            serverSqlTrace = "MAYBE";
            TraceControlOperationResult manualStop = await TestWait.WithTimeout(vm.StopTraceAsync(), 2000);
            TestAssert.Equal(TraceControlOperationStatus.Unconfirmed, manualStop.Status);
            TestAssert.Equal(TraceControlPhase.Unconfirmed, manualStop.Phase);
            TestAssert.True(!manualStop.IsSuccess, "Unknown SQL_TRACE stop must not report success.");
            TestAssert.True(!manualStop.WasDisableInvoked, "Unknown SQL_TRACE stop must not invoke disable.");
            TestAssert.True(manualStop.ObservedTraceEnabled is null, "ObservedTraceEnabled must stay null for unknown SQL_TRACE.");
            TestAssert.Equal(0, connection.DisableCallCount);
            TestAssert.True(
                manualStop.RecoveryGuidance is not null &&
                manualStop.RecoveryGuidance.Contains("SESSION_TRACE_DISABLE") &&
                manualStop.RecoveryGuidance.Contains("42") &&
                manualStop.RecoveryGuidance.Contains("1001"),
                "Recovery guidance must include manual disable SQL with pinned SID and SERIAL#.");

            // Disconnect/close cleanup must also refuse blind disable when SQL_TRACE is empty/unknown after confirmed enable.
            TestAssert.Equal(TraceControlOperationStatus.Cleared, vm.ClearTraceWarning().Status);
            serverSqlTrace = "DISABLED";
            TraceControlOperationResult restarted = await TestWait.WithTimeout(vm.StartTraceAsync(), 2000);
            TestAssert.Equal(TraceControlOperationStatus.Started, restarted.Status);

            serverSqlTrace = string.Empty;
            TraceControlOperationResult closeStop = await TestWait.WithTimeout(vm.StopTraceForCloseAsync(), 2000);
            TestAssert.Equal(TraceControlOperationStatus.Unconfirmed, closeStop.Status);
            TestAssert.Equal(TraceControlPhase.Unconfirmed, closeStop.Phase);
            TestAssert.True(!closeStop.WasDisableInvoked, "Empty/unknown SQL_TRACE close cleanup must not invoke disable.");
            TestAssert.Equal(0, connection.DisableCallCount);
            TestAssert.True(
                closeStop.RecoveryGuidance is not null &&
                closeStop.RecoveryGuidance.Contains("SESSION_TRACE_DISABLE") &&
                closeStop.RecoveryGuidance.Contains("42") &&
                closeStop.RecoveryGuidance.Contains("1001"),
                "Close cleanup recovery guidance must include manual disable SQL with pinned SID and SERIAL#.");
        });
    }

    public static void TestStopFailureAndThrowingSubscriberCompleteJoinedCallersWithoutFalseSuccess()
    {
        SingleThreadTestContext.Run(async () =>
        {
            var probe = new FakeTraceFileProbe((_, _) => TraceFileProbeResult.Accessible(32));
            var source = new FakeTraceFileSource();
            source.SetOpenHandler((_, _) =>
                TraceFileOpenResult.Opened(source.CreateHandle(new byte[32], new TraceFileIdentity(1, 702))));

            // Case 1: StateChanged throws only on Idle (during FinishStopClean) -> catch transitions to Unconfirmed and joined caller receives Unconfirmed.
            using (var disableStarted1 = new ManualResetEventSlim(false))
            using (var releaseDisable1 = new ManualResetEventSlim(false))
            {
                bool enabled1 = false;
                bool throwOnIdle1 = false;
                var conn1 = new FakeOracleConnection(
                    TestIdentity,
                    _ => Task.FromResult<IReadOnlyList<OracleSessionInfo>>(new[] { MakeSession() }),
                    (_, _) => Task.FromResult(MakeSnapshot(TestIdentity, MakeStateRow(sqlTrace: enabled1 ? "ENABLED" : "DISABLED"))),
                    (_, _, _, _, _) =>
                    {
                        enabled1 = true;
                        return Task.CompletedTask;
                    },
                    (_, _, _) =>
                    {
                        disableStarted1.Set();
                        releaseDisable1.Wait(5000);
                        enabled1 = false;
                        return Task.CompletedTask;
                    });

                using var coordinator1 = new ConnectionCoordinator(
                    new FakeOracleConnector((_, _) => Task.FromResult<IOracleDatabaseConnection>(conn1)));
                using var controller1 = new LiveTraceController(
                    coordinator1,
                    () => MappedPolicy,
                    probe,
                    source,
                    closeCleanupTimeout: TimeSpan.FromSeconds(2));
                controller1.StateChanged += (_, s) =>
                {
                    if (throwOnIdle1 && s.Phase == TraceControlPhase.Idle)
                    {
                        throw new InvalidOperationException("synthetic idle subscriber failure");
                    }
                };

                try
                {
                    await TestWait.WithTimeout(
                        coordinator1.ConnectAsync(SyntheticConnectionData.CreateSettings(), TimeSpan.FromSeconds(2), CancellationToken.None),
                        2000);
                    var target1 = new TraceTargetPin(coordinator1.ConnectionGeneration, TestIdentity, 42, 1001, ServerTracePath);
                    TraceControlOperationResult started1 = await TestWait.WithTimeout(
                        controller1.StartTraceAsync(target1, MakeSession(), new TraceStartOptions(true, false, null)),
                        2000);
                    TestAssert.Equal(TraceControlOperationStatus.Started, started1.Status);

                    Task<TraceControlOperationResult> stop1 = controller1.StopTraceAsync(TraceStopReason.Manual);
                    TestAssert.True(disableStarted1.Wait(2000), "Stop should invoke disable.");
                    Task<TraceControlOperationResult> joined1 = controller1.StopForConnectionReleaseAsync(
                        TraceStopReason.Disconnect,
                        TimeSpan.FromSeconds(2));

                    throwOnIdle1 = true;
                    releaseDisable1.Set();

                    TraceControlOperationResult result1 = await TestWait.WithTimeout(stop1, 2000);
                    TraceControlOperationResult joinedResult1 = await TestWait.WithTimeout(joined1, 2000);
                    TestAssert.Equal(TraceControlOperationStatus.Unconfirmed, result1.Status);
                    TestAssert.Equal(TraceControlPhase.Unconfirmed, result1.Phase);
                    TestAssert.True(!result1.IsSuccess, "Failed stop transition must not report success.");
                    TestAssert.Equal(TraceControlOperationStatus.Unconfirmed, joinedResult1.Status);
                    TestAssert.Equal(TraceControlPhase.Unconfirmed, joinedResult1.Phase);
                    TestAssert.True(
                        joinedResult1.RecoveryGuidance is not null &&
                        joinedResult1.RecoveryGuidance.Contains("SESSION_TRACE_DISABLE") &&
                        joinedResult1.RecoveryGuidance.Contains("42") &&
                        joinedResult1.RecoveryGuidance.Contains("1001"),
                        "Joined caller must receive recovery guidance on unconfirmed fallback.");
                    TestAssert.Equal(TraceControlPhase.Unconfirmed, controller1.Phase);
                    TestAssert.True(!controller1.IsTransitioning, "Controller must clear transitioning state in finally.");
                }
                finally
                {
                    throwOnIdle1 = false;
                    releaseDisable1.Set();
                }
            }

            // Case 2: StateChanged throws on all post-Stopping transitions (both Idle and Unconfirmed),
            // so finally runs with finalResult == null; failure propagates without swallowing and joined caller gets Unconfirmed fallback.
            using (var disableStarted2 = new ManualResetEventSlim(false))
            using (var releaseDisable2 = new ManualResetEventSlim(false))
            {
                bool enabled2 = false;
                bool throwPostStopping2 = false;
                var conn2 = new FakeOracleConnection(
                    TestIdentity,
                    _ => Task.FromResult<IReadOnlyList<OracleSessionInfo>>(new[] { MakeSession() }),
                    (_, _) => Task.FromResult(MakeSnapshot(TestIdentity, MakeStateRow(sqlTrace: enabled2 ? "ENABLED" : "DISABLED"))),
                    (_, _, _, _, _) =>
                    {
                        enabled2 = true;
                        return Task.CompletedTask;
                    },
                    (_, _, _) =>
                    {
                        disableStarted2.Set();
                        releaseDisable2.Wait(5000);
                        enabled2 = false;
                        return Task.CompletedTask;
                    });

                using var coordinator2 = new ConnectionCoordinator(
                    new FakeOracleConnector((_, _) => Task.FromResult<IOracleDatabaseConnection>(conn2)));
                using var controller2 = new LiveTraceController(
                    coordinator2,
                    () => MappedPolicy,
                    probe,
                    source,
                    closeCleanupTimeout: TimeSpan.FromSeconds(2));
                controller2.StateChanged += (_, s) =>
                {
                    if (throwPostStopping2 && s.Phase != TraceControlPhase.Stopping)
                    {
                        throw new InvalidOperationException("synthetic subscriber failure");
                    }
                };

                try
                {
                    await TestWait.WithTimeout(
                        coordinator2.ConnectAsync(SyntheticConnectionData.CreateSettings(), TimeSpan.FromSeconds(2), CancellationToken.None),
                        2000);
                    var target2 = new TraceTargetPin(coordinator2.ConnectionGeneration, TestIdentity, 42, 1001, ServerTracePath);
                    TraceControlOperationResult started2 = await TestWait.WithTimeout(
                        controller2.StartTraceAsync(target2, MakeSession(), new TraceStartOptions(true, false, null)),
                        2000);
                    TestAssert.Equal(TraceControlOperationStatus.Started, started2.Status);

                    Task<TraceControlOperationResult> stop2 = controller2.StopTraceAsync(TraceStopReason.Manual);
                    TestAssert.True(disableStarted2.Wait(2000), "Stop should invoke disable.");
                    Task<TraceControlOperationResult> joined2 = controller2.StopForConnectionReleaseAsync(
                        TraceStopReason.Disconnect,
                        TimeSpan.FromSeconds(2));

                    throwPostStopping2 = true;
                    releaseDisable2.Set();

                    bool stop2Threw = false;
                    try
                    {
                        await TestWait.WithTimeout(stop2, 2000);
                    }
                    catch (InvalidOperationException)
                    {
                        stop2Threw = true;
                    }

                    TestAssert.True(stop2Threw, "Initiating stop caller must observe failure rather than swallowing it.");
                    TraceControlOperationResult joinedResult2 = await TestWait.WithTimeout(joined2, 2000);
                    TestAssert.Equal(TraceControlOperationStatus.Unconfirmed, joinedResult2.Status);
                    TestAssert.Equal(TraceControlPhase.Unconfirmed, joinedResult2.Phase);
                    TestAssert.True(!joinedResult2.IsSuccess, "Fallback result must not report success.");
                    TestAssert.True(!joinedResult2.WasDisableInvoked, "Fallback result must not claim confirmed disable.");
                    TestAssert.True(joinedResult2.ObservedTraceEnabled is null, "Fallback result must leave observed state null.");
                    TestAssert.True(
                        joinedResult2.RecoveryGuidance is not null &&
                        joinedResult2.RecoveryGuidance.Contains("SESSION_TRACE_DISABLE") &&
                        joinedResult2.RecoveryGuidance.Contains("42") &&
                        joinedResult2.RecoveryGuidance.Contains("1001"),
                        "Fallback result must include recovery guidance.");
                    TestAssert.Equal(TraceControlPhase.Unconfirmed, controller2.Phase);
                    TestAssert.True(!controller2.IsTransitioning, "Controller must clear transitioning state in finally.");
                }
                finally
                {
                    throwPostStopping2 = false;
                    releaseDisable2.Set();
                }
            }

            // Case 3: StateChanged throws on Stopping before disable runs -> failure propagates and controller moves out of Stopping to Unconfirmed.
            {
                bool enabled3 = false;
                bool throwOnStopping3 = false;
                var conn3 = new FakeOracleConnection(
                    TestIdentity,
                    _ => Task.FromResult<IReadOnlyList<OracleSessionInfo>>(new[] { MakeSession() }),
                    (_, _) => Task.FromResult(MakeSnapshot(TestIdentity, MakeStateRow(sqlTrace: enabled3 ? "ENABLED" : "DISABLED"))),
                    (_, _, _, _, _) =>
                    {
                        enabled3 = true;
                        return Task.CompletedTask;
                    });

                using var coordinator3 = new ConnectionCoordinator(
                    new FakeOracleConnector((_, _) => Task.FromResult<IOracleDatabaseConnection>(conn3)));
                using var controller3 = new LiveTraceController(
                    coordinator3,
                    () => MappedPolicy,
                    probe,
                    source,
                    closeCleanupTimeout: TimeSpan.FromSeconds(2));
                controller3.StateChanged += (_, s) =>
                {
                    if (throwOnStopping3 && (s.Phase == TraceControlPhase.Stopping || s.Phase == TraceControlPhase.Unconfirmed))
                    {
                        throw new InvalidOperationException("synthetic stopping subscriber failure");
                    }
                };

                await TestWait.WithTimeout(
                    coordinator3.ConnectAsync(SyntheticConnectionData.CreateSettings(), TimeSpan.FromSeconds(2), CancellationToken.None),
                    2000);
                var target3 = new TraceTargetPin(coordinator3.ConnectionGeneration, TestIdentity, 42, 1001, ServerTracePath);
                await TestWait.WithTimeout(
                    controller3.StartTraceAsync(target3, MakeSession(), new TraceStartOptions(true, false, null)),
                    2000);

                throwOnStopping3 = true;
                bool stop3Threw = false;
                try
                {
                    await TestWait.WithTimeout(controller3.StopTraceAsync(TraceStopReason.Manual), 2000);
                }
                catch (InvalidOperationException)
                {
                    stop3Threw = true;
                }
                finally
                {
                    throwOnStopping3 = false;
                }

                TestAssert.True(stop3Threw, "Throwing Stopping subscriber must propagate failure.");
                TestAssert.Equal(0, conn3.DisableCallCount);
                TestAssert.Equal(TraceControlPhase.Unconfirmed, controller3.Phase);
                TestAssert.True(!controller3.IsTransitioning, "Controller must not remain stuck in Stopping.");
                TestAssert.True(
                    controller3.Snapshot.RecoveryGuidance is not null &&
                    controller3.Snapshot.RecoveryGuidance.Contains("SESSION_TRACE_DISABLE"),
                    "Unconfirmed fallback snapshot must contain recovery guidance.");
            }
        });
    }

    public static void TestMainWindowCloseCleanupAcknowledgmentScopedToFailedAttemptOnSta()
    {
        WpfStaHost.EnsureApplication();
        SynchronizationContext? previous = SynchronizationContext.Current;
        SynchronizationContext.SetSynchronizationContext(
            new DispatcherSynchronizationContext(Dispatcher.CurrentDispatcher));
        try
        {
            var probe = new FakeTraceFileProbe((_, _) => TraceFileProbeResult.Accessible(32));
            var source = new FakeTraceFileSource();
            source.SetOpenHandler((_, _) =>
                TraceFileOpenResult.Opened(source.CreateHandle(new byte[32], new TraceFileIdentity(1, 703))));

            // Case 1: Failed close cleanup on trace 1 keeps window open once; closing again on that same failed Unconfirmed attempt closes without re-calling disable.
            {
                bool enabled1 = false;
                var conn1 = new FakeOracleConnection(
                    TestIdentity,
                    _ => Task.FromResult<IReadOnlyList<OracleSessionInfo>>(new[] { MakeSession() }),
                    (_, _) => Task.FromResult(MakeSnapshot(TestIdentity, MakeStateRow(sqlTrace: enabled1 ? "ENABLED" : "DISABLED"))),
                    (_, _, _, _, _) =>
                    {
                        enabled1 = true;
                        return Task.CompletedTask;
                    },
                    (_, _, _) => Task.FromException(new IOException("synthetic disable failure")));

                using var vm1 = new MainViewModel(
                    new FakeOracleConnector((_, _) => Task.FromResult<IOracleDatabaseConnection>(conn1)),
                    probe,
                    source,
                    traceCloseCleanupTimeout: TimeSpan.FromSeconds(1));
                var window1 = new MainWindow(vm1);
                bool closed1 = false;
                window1.Closed += (_, _) => closed1 = true;
                TextBlock notice1 = WpfStaHost.RequireControl<TextBlock>(window1, "NoticeTextBlock");

                try
                {
                    WaitOnDispatcher(vm1.ConnectAsync(SyntheticConnectionData.CreateSettings(), TimeSpan.FromSeconds(2)));
                    WaitOnDispatcher(vm1.ApplyTracePathPolicyAsync(MappedPolicy));
                    WaitOnDispatcher(vm1.LastRefreshTask);
                    vm1.SessionsPanel.SelectedSession = vm1.Sessions[0];
                    WaitOnDispatcher(vm1.StartTraceAsync());

                    window1.Close();
                    TestAssert.True(!closed1, "First close on active trace must be canceled to attempt cleanup.");
                    PumpUntil(
                        () => vm1.TraceController.Phase == TraceControlPhase.Unconfirmed &&
                              notice1.Text.IndexOf("could not be confirmed", StringComparison.OrdinalIgnoreCase) >= 0,
                        3000,
                        "Expected close cleanup to fail into Unconfirmed with recovery notice.");
                    TestAssert.True(!closed1, "Window must remain open once after failed cleanup.");
                    TestAssert.Equal(1, conn1.DisableCallCount);

                    window1.Close();
                    TestAssert.True(closed1, "Second close on the same acknowledged failed Unconfirmed attempt should close.");
                    TestAssert.Equal(1, conn1.DisableCallCount);
                }
                finally
                {
                    if (!closed1)
                    {
                        window1.Close();
                    }
                }
            }

            // Case 2: Failed cleanup on trace 1 must NOT let a later trace 2 close without stopping!
            {
                bool enabled2 = false;
                int disableCount2 = 0;
                var conn2 = new FakeOracleConnection(
                    TestIdentity,
                    _ => Task.FromResult<IReadOnlyList<OracleSessionInfo>>(new[] { MakeSession() }),
                    (_, _) => Task.FromResult(MakeSnapshot(TestIdentity, MakeStateRow(sqlTrace: enabled2 ? "ENABLED" : "DISABLED"))),
                    (_, _, _, _, _) =>
                    {
                        enabled2 = true;
                        return Task.CompletedTask;
                    },
                    (_, _, _) =>
                    {
                        int n = Interlocked.Increment(ref disableCount2);
                        if (n == 1)
                        {
                            return Task.FromException(new IOException("synthetic first disable failure"));
                        }

                        enabled2 = false;
                        return Task.CompletedTask;
                    });

                using var vm2 = new MainViewModel(
                    new FakeOracleConnector((_, _) => Task.FromResult<IOracleDatabaseConnection>(conn2)),
                    probe,
                    source,
                    traceCloseCleanupTimeout: TimeSpan.FromSeconds(1));
                var window2 = new MainWindow(vm2);
                bool closed2 = false;
                window2.Closed += (_, _) => closed2 = true;
                TextBlock notice2 = WpfStaHost.RequireControl<TextBlock>(window2, "NoticeTextBlock");

                try
                {
                    WaitOnDispatcher(vm2.ConnectAsync(SyntheticConnectionData.CreateSettings(), TimeSpan.FromSeconds(2)));
                    WaitOnDispatcher(vm2.ApplyTracePathPolicyAsync(MappedPolicy));
                    WaitOnDispatcher(vm2.LastRefreshTask);
                    vm2.SessionsPanel.SelectedSession = vm2.Sessions[0];
                    WaitOnDispatcher(vm2.StartTraceAsync());
                    long trace1Id = vm2.TraceController.TraceInstanceId;

                    window2.Close();
                    PumpUntil(
                        () => vm2.TraceController.Phase == TraceControlPhase.Unconfirmed &&
                              notice2.Text.IndexOf("could not be confirmed", StringComparison.OrdinalIgnoreCase) >= 0,
                        3000,
                        "Trace 1 close cleanup should fail into Unconfirmed.");
                    TestAssert.True(!closed2, "Window must stay open after failed trace 1 cleanup.");
                    TestAssert.Equal(1, conn2.DisableCallCount);

                    // Clear warning, reset server state, and start trace 2.
                    TestAssert.Equal(TraceControlOperationStatus.Cleared, vm2.ClearTraceWarning().Status);
                    enabled2 = false;
                    TraceControlOperationResult started2 = WaitOnDispatcher(vm2.StartTraceAsync());
                    TestAssert.Equal(TraceControlOperationStatus.Started, started2.Status);
                    TestAssert.True(vm2.TraceController.TraceInstanceId != trace1Id, "Trace 2 must have a new trace instance ID.");

                    window2.Close();
                    TestAssert.True(!closed2, "Close during trace 2 must NOT bypass stop cleanup.");
                    PumpUntil(() => closed2, 3000, "Window should close after trace 2 stops cleanly.");
                    TestAssert.Equal(2, conn2.DisableCallCount);
                    TestAssert.Equal(TraceControlPhase.Idle, vm2.TraceController.Phase);
                    TestAssert.True(!enabled2, "Trace 2 must be disabled before closing.");
                }
                finally
                {
                    if (!closed2)
                    {
                        window2.Close();
                    }
                }
            }

            // Case 2b: Failed cleanup on trace 1 must NOT let a later Starting trace 2 bypass cleanup.
            using (var baselineStarted2b = new ManualResetEventSlim(false))
            using (var releaseBaseline2b = new ManualResetEventSlim(false))
            using (var baselineExited2b = new ManualResetEventSlim(false))
            {
                bool enabled2b = false;
                int blockOpen2b = 0;
                var source2b = new FakeTraceFileSource();
                source2b.SetOpenHandler((_, _) =>
                {
                    if (Volatile.Read(ref blockOpen2b) == 0)
                    {
                        return TraceFileOpenResult.Opened(source2b.CreateHandle(new byte[32], new TraceFileIdentity(1, 706)));
                    }

                    baselineStarted2b.Set();
                    try
                    {
                        releaseBaseline2b.Wait(5000);
                        return TraceFileOpenResult.Opened(source2b.CreateHandle(new byte[32], new TraceFileIdentity(1, 707)));
                    }
                    finally
                    {
                        baselineExited2b.Set();
                    }
                });

                var conn2b = new FakeOracleConnection(
                    TestIdentity,
                    _ => Task.FromResult<IReadOnlyList<OracleSessionInfo>>(new[] { MakeSession() }),
                    (_, _) => Task.FromResult(MakeSnapshot(TestIdentity, MakeStateRow(sqlTrace: enabled2b ? "ENABLED" : "DISABLED"))),
                    (_, _, _, _, _) =>
                    {
                        enabled2b = true;
                        return Task.CompletedTask;
                    },
                    (_, _, _) => Task.FromException(new IOException("synthetic disable failure")));

                using var vm2b = new MainViewModel(
                    new FakeOracleConnector((_, _) => Task.FromResult<IOracleDatabaseConnection>(conn2b)),
                    probe,
                    source2b,
                    traceCloseCleanupTimeout: TimeSpan.FromSeconds(1));
                var window2b = new MainWindow(vm2b);
                bool closed2b = false;
                window2b.Closed += (_, _) => closed2b = true;
                TextBlock notice2b = WpfStaHost.RequireControl<TextBlock>(window2b, "NoticeTextBlock");

                try
                {
                    WaitOnDispatcher(vm2b.ConnectAsync(SyntheticConnectionData.CreateSettings(), TimeSpan.FromSeconds(2)));
                    WaitOnDispatcher(vm2b.ApplyTracePathPolicyAsync(MappedPolicy));
                    WaitOnDispatcher(vm2b.LastRefreshTask);
                    vm2b.SessionsPanel.SelectedSession = vm2b.Sessions[0];
                    WaitOnDispatcher(vm2b.StartTraceAsync());
                    long trace1Id2b = vm2b.TraceController.TraceInstanceId;

                    window2b.Close();
                    PumpUntil(
                        () => vm2b.TraceController.Phase == TraceControlPhase.Unconfirmed &&
                              notice2b.Text.IndexOf("could not be confirmed", StringComparison.OrdinalIgnoreCase) >= 0,
                        3000,
                        "Trace 1 close cleanup should fail into Unconfirmed.");
                    TestAssert.True(!closed2b, "Window must stay open after failed trace 1 cleanup.");
                    TestAssert.Equal(1, conn2b.EnableCallCount);
                    TestAssert.Equal(1, conn2b.DisableCallCount);

                    // Clear warning, reset server state, and begin trace 2 paused in baseline capture before enable.
                    TestAssert.Equal(TraceControlOperationStatus.Cleared, vm2b.ClearTraceWarning().Status);
                    enabled2b = false;
                    Volatile.Write(ref blockOpen2b, 1);

                    Task<TraceControlOperationResult> startTask2b = vm2b.StartTraceAsync();
                    TestAssert.True(baselineStarted2b.Wait(2000), "Trace 2 baseline capture should begin.");
                    TestAssert.Equal(TraceControlPhase.Starting, vm2b.TraceController.Phase);
                    TestAssert.True(vm2b.TraceController.TraceInstanceId != trace1Id2b, "Trace 2 must have a new trace instance ID.");
                    TestAssert.True(vm2b.NeedsCloseCleanup, "Starting trace 2 must require close cleanup.");

                    window2b.Close();
                    TestAssert.True(
                        notice2b.Text.IndexOf("Stopping active trace", StringComparison.OrdinalIgnoreCase) >= 0,
                        "Close during Starting trace 2 after failed trace 1 cleanup must NOT bypass close cleanup.");

                    TraceControlOperationResult startResult2b = WaitOnDispatcher(startTask2b);
                    TestAssert.Equal(TraceControlOperationStatus.Canceled, startResult2b.Status);
                    TestAssert.True(!startResult2b.WasEnableInvoked, "Canceled trace 2 must not invoke enable.");
                    PumpUntil(() => closed2b, 3000, "Window should close safely once Starting trace 2 cancels before enable.");
                    TestAssert.True(!baselineExited2b.IsSet, "Fake I/O should still be blocked when trace 2 cancels and window closes.");
                    TestAssert.Equal(1, conn2b.EnableCallCount);
                    TestAssert.Equal(1, conn2b.DisableCallCount);
                    TestAssert.Equal(TraceControlPhase.Idle, vm2b.TraceController.Phase);
                    TestAssert.True(!vm2b.NeedsCloseCleanup, "Canceled trace 2 must not leave pending close cleanup.");

                    releaseBaseline2b.Set();
                    TestAssert.True(baselineExited2b.Wait(2000), "Blocked fake I/O should exit once released.");
                    PumpUntil(() => source2b.ActiveHandleCount == 0, 2000, "Late opened handle after cancellation must be disposed.");
                }
                finally
                {
                    releaseBaseline2b.Set();
                    if (!closed2b)
                    {
                        window2b.Close();
                    }
                }
            }

            // Case 3: Closing during Starting cancels promptly before enable with no enable/disable and closes safely even while fake I/O is blocked.
            using (var baselineStarted = new ManualResetEventSlim(false))
            using (var releaseBaseline = new ManualResetEventSlim(false))
            using (var baselineExited = new ManualResetEventSlim(false))
            {
                var blockingSource = new FakeTraceFileSource();
                blockingSource.SetOpenHandler((_, _) =>
                {
                    baselineStarted.Set();
                    try
                    {
                        releaseBaseline.Wait(5000);
                        return TraceFileOpenResult.Opened(blockingSource.CreateHandle(new byte[32], new TraceFileIdentity(1, 704)));
                    }
                    finally
                    {
                        baselineExited.Set();
                    }
                });

                var conn3 = new FakeOracleConnection(
                    TestIdentity,
                    _ => Task.FromResult<IReadOnlyList<OracleSessionInfo>>(new[] { MakeSession() }),
                    (_, _) => Task.FromResult(MakeSnapshot(TestIdentity, MakeStateRow(sqlTrace: "DISABLED"))));

                using var vm3 = new MainViewModel(
                    new FakeOracleConnector((_, _) => Task.FromResult<IOracleDatabaseConnection>(conn3)),
                    probe,
                    blockingSource,
                    traceCloseCleanupTimeout: TimeSpan.FromSeconds(1));
                var window3 = new MainWindow(vm3);
                bool closed3 = false;
                window3.Closed += (_, _) => closed3 = true;
                TextBlock notice3 = WpfStaHost.RequireControl<TextBlock>(window3, "NoticeTextBlock");

                try
                {
                    WaitOnDispatcher(vm3.ConnectAsync(SyntheticConnectionData.CreateSettings(), TimeSpan.FromSeconds(2)));
                    WaitOnDispatcher(vm3.ApplyTracePathPolicyAsync(MappedPolicy));
                    WaitOnDispatcher(vm3.LastRefreshTask);
                    vm3.SessionsPanel.SelectedSession = vm3.Sessions[0];

                    Task<TraceControlOperationResult> startTask3 = vm3.StartTraceAsync();
                    TestAssert.True(baselineStarted.Wait(2000), "Baseline capture should begin.");
                    TestAssert.Equal(TraceControlPhase.Starting, vm3.TraceController.Phase);
                    TestAssert.True(vm3.NeedsCloseCleanup, "Starting trace must require close cleanup.");

                    window3.Close();
                    TestAssert.True(
                        notice3.Text.IndexOf("Stopping active trace", StringComparison.OrdinalIgnoreCase) >= 0,
                        "First close during Starting must enter close cleanup.");

                    TraceControlOperationResult startResult3 = WaitOnDispatcher(startTask3);
                    TestAssert.Equal(TraceControlOperationStatus.Canceled, startResult3.Status);
                    TestAssert.True(!startResult3.WasEnableInvoked, "Canceled start before enable must not invoke enable.");
                    PumpUntil(() => closed3, 3000, "Window should close safely after cancellation before enable even while fake I/O is blocked.");
                    TestAssert.True(!baselineExited.IsSet, "Fake I/O should still be blocked when cancellation and close complete.");
                    TestAssert.Equal(0, conn3.EnableCallCount);
                    TestAssert.Equal(0, conn3.DisableCallCount);
                    TestAssert.Equal(TraceControlPhase.Idle, vm3.TraceController.Phase);
                    TestAssert.True(!vm3.NeedsCloseCleanup, "Canceled start must not leave pending close cleanup.");

                    releaseBaseline.Set();
                    TestAssert.True(baselineExited.Wait(2000), "Blocked fake I/O should exit once released.");
                    PumpUntil(() => blockingSource.ActiveHandleCount == 0, 2000, "Late opened handle after cancellation must be disposed.");
                }
                finally
                {
                    releaseBaseline.Set();
                    if (!closed3)
                    {
                        window3.Close();
                    }
                }
            }

            // Case 4: Close cleanup throwing after entering Unconfirmed stays open once and resets before a new trace.
            {
                bool enabled4 = false;
                bool throwOnPostStopping4 = false;
                int disableCount4 = 0;
                var conn4 = new FakeOracleConnection(
                    TestIdentity,
                    _ => Task.FromResult<IReadOnlyList<OracleSessionInfo>>(new[] { MakeSession() }),
                    (_, _) => Task.FromResult(MakeSnapshot(TestIdentity, MakeStateRow(sqlTrace: enabled4 ? "ENABLED" : "DISABLED"))),
                    (_, _, _, _, _) =>
                    {
                        enabled4 = true;
                        return Task.CompletedTask;
                    },
                    (_, _, _) =>
                    {
                        Interlocked.Increment(ref disableCount4);
                        enabled4 = false;
                        return Task.CompletedTask;
                    });

                using var vm4 = new MainViewModel(
                    new FakeOracleConnector((_, _) => Task.FromResult<IOracleDatabaseConnection>(conn4)),
                    probe,
                    source,
                    traceCloseCleanupTimeout: TimeSpan.FromSeconds(1));
                vm4.TraceController.StateChanged += (_, s) =>
                {
                    if (throwOnPostStopping4 && s.Phase != TraceControlPhase.Stopping)
                    {
                        throw new InvalidOperationException("synthetic close subscriber failure");
                    }
                };
                var window4 = new MainWindow(vm4);
                bool closed4 = false;
                window4.Closed += (_, _) => closed4 = true;
                TextBlock notice4 = WpfStaHost.RequireControl<TextBlock>(window4, "NoticeTextBlock");

                try
                {
                    WaitOnDispatcher(vm4.ConnectAsync(SyntheticConnectionData.CreateSettings(), TimeSpan.FromSeconds(2)));
                    WaitOnDispatcher(vm4.ApplyTracePathPolicyAsync(MappedPolicy));
                    WaitOnDispatcher(vm4.LastRefreshTask);
                    vm4.SessionsPanel.SelectedSession = vm4.Sessions[0];
                    WaitOnDispatcher(vm4.StartTraceAsync());

                    throwOnPostStopping4 = true;
                    window4.Close();
                    PumpUntil(
                        () => vm4.TraceController.Phase == TraceControlPhase.Unconfirmed &&
                              notice4.Text.IndexOf("cleanup failed", StringComparison.OrdinalIgnoreCase) >= 0,
                        3000,
                        "Throwing close cleanup should keep window open with failure notice.");
                    TestAssert.True(!closed4, "Window must remain open once after throwing close cleanup.");

                    throwOnPostStopping4 = false;
                    TestAssert.Equal(TraceControlOperationStatus.Cleared, vm4.ClearTraceWarning().Status);
                    enabled4 = false;
                    WaitOnDispatcher(vm4.StartTraceAsync());

                    window4.Close();
                    TestAssert.True(!closed4, "Close during new trace after throwing cleanup must NOT bypass stop.");
                    PumpUntil(() => closed4, 3000, "Window should close after stopping new trace.");
                    TestAssert.Equal(2, disableCount4);
                    TestAssert.Equal(TraceControlPhase.Idle, vm4.TraceController.Phase);
                }
                finally
                {
                    throwOnPostStopping4 = false;
                    if (!closed4)
                    {
                        window4.Close();
                    }
                }
            }
        }
        finally
        {
            SynchronizationContext.SetSynchronizationContext(previous);
        }
    }

    public static void TestPendingStartCleanupStaysStartingAndCancelsBeforeEnable()
    {
        SingleThreadTestContext.Run(async () =>
        {
            using var policyGateEntered = new ManualResetEventSlim(false);
            using var releasePolicyGate = new ManualResetEventSlim(false);
            var probe = new FakeTraceFileProbe((_, _) => TraceFileProbeResult.Accessible(32));
            var source = new FakeTraceFileSource();
            source.SetOpenHandler((_, _) =>
                TraceFileOpenResult.Opened(source.CreateHandle(new byte[32], new TraceFileIdentity(1, 705))));
            var conn = new FakeOracleConnection(
                TestIdentity,
                _ => Task.FromResult<IReadOnlyList<OracleSessionInfo>>(new[] { MakeSession() }),
                (_, _) => Task.FromResult(MakeSnapshot(TestIdentity, MakeStateRow(sqlTrace: "DISABLED"))));

            using var coordinator = new ConnectionCoordinator(
                new FakeOracleConnector((_, _) => Task.FromResult<IOracleDatabaseConnection>(conn)));
            using var controller = new LiveTraceController(
                coordinator,
                () =>
                {
                    policyGateEntered.Set();
                    releasePolicyGate.Wait(5000);
                    return MappedPolicy;
                },
                probe,
                source,
                closeCleanupTimeout: TimeSpan.FromMilliseconds(80));

            try
            {
                await TestWait.WithTimeout(
                    coordinator.ConnectAsync(SyntheticConnectionData.CreateSettings(), TimeSpan.FromSeconds(2), CancellationToken.None),
                    2000);
                var target = new TraceTargetPin(coordinator.ConnectionGeneration, TestIdentity, 42, 1001, ServerTracePath);

                Task<TraceControlOperationResult> startTask = controller.StartTraceAsync(
                    target,
                    MakeSession(),
                    new TraceStartOptions(waits: true, binds: false, timeLimit: null));
                TestAssert.True(policyGateEntered.Wait(2000), "Start validation should reach trace path policy lookup.");
                TestAssert.Equal(TraceControlPhase.Starting, controller.Phase);
                TestAssert.True(controller.NeedsCloseCleanup, "Starting trace must require close cleanup.");

                TraceControlOperationResult firstCleanup = await TestWait.WithTimeout(
                    controller.StopForConnectionReleaseAsync(TraceStopReason.ApplicationClose, TimeSpan.FromMilliseconds(80)),
                    2000);
                TestAssert.Equal(TraceControlOperationStatus.Canceled, firstCleanup.Status);
                TestAssert.Equal(TraceControlPhase.Starting, firstCleanup.Phase);
                TestAssert.Equal(TraceControlPhase.Starting, controller.Phase);
                TestAssert.True(controller.NeedsCloseCleanup, "Timed-out pre-enable cleanup must keep NeedsCloseCleanup true.");
                TestAssert.Equal(0, conn.EnableCallCount);
                TestAssert.Equal(0, conn.DisableCallCount);

                TraceControlOperationResult secondCleanup = await TestWait.WithTimeout(
                    controller.StopForConnectionReleaseAsync(TraceStopReason.ApplicationClose, TimeSpan.FromMilliseconds(80)),
                    2000);
                TestAssert.Equal(TraceControlOperationStatus.Canceled, secondCleanup.Status);
                TestAssert.Equal(TraceControlPhase.Starting, secondCleanup.Phase);
                TestAssert.Equal(TraceControlPhase.Starting, controller.Phase);
                TestAssert.True(controller.NeedsCloseCleanup, "Repeated cleanup while pending must remain guarded.");
                TestAssert.Equal(0, conn.EnableCallCount);
                TestAssert.Equal(0, conn.DisableCallCount);

                releasePolicyGate.Set();
                TraceControlOperationResult startResult = await TestWait.WithTimeout(startTask, 2000);
                TestAssert.Equal(TraceControlOperationStatus.Canceled, startResult.Status);
                TestAssert.Equal(TraceControlPhase.Idle, startResult.Phase);
                TestAssert.True(!startResult.WasEnableInvoked, "Canceled start must not invoke enable.");
                TestAssert.Equal(TraceControlPhase.Idle, controller.Phase);
                TestAssert.True(!controller.NeedsCloseCleanup, "Canceled start must clear NeedsCloseCleanup.");
                TestAssert.Equal(0, probe.CallCount);
                TestAssert.Equal(0, conn.EnableCallCount);
                TestAssert.Equal(0, conn.DisableCallCount);
            }
            finally
            {
                releasePolicyGate.Set();
            }
        });
    }

    public static void TestThrowingEnableThenExternallyEnabledNeverDisables()
    {
        SingleThreadTestContext.Run(async () =>
        {
            var probe = new FakeTraceFileProbe((_, _) => TraceFileProbeResult.Accessible(32));
            var source = new FakeTraceFileSource();
            source.SetOpenHandler((_, _) =>
                TraceFileOpenResult.Opened(source.CreateHandle(new byte[32], new TraceFileIdentity(1, 801))));

            // Case A: Enable throws connection-loss error (IOException), then a third party enables trace on the same SID/SERIAL#.
            string serverSqlTraceA = "DISABLED";
            var connA = new FakeOracleConnection(
                TestIdentity,
                _ => Task.FromResult<IReadOnlyList<OracleSessionInfo>>(new[] { MakeSession(sqlTrace: "DISABLED") }),
                (_, _) => Task.FromResult(MakeSnapshot(TestIdentity, MakeStateRow(sqlTrace: serverSqlTraceA))),
                (_, _, _, _, _) => Task.FromException(new IOException("synthetic enable transport error")));

            using (var vmA = new MainViewModel(
                       new FakeOracleConnector((_, _) => Task.FromResult<IOracleDatabaseConnection>(connA)),
                       probe,
                       source))
            {
                await TestWait.WithTimeout(vmA.ConnectAsync(SyntheticConnectionData.CreateSettings(), TimeSpan.FromSeconds(2)), 2000);
                await TestWait.WithTimeout(vmA.ApplyTracePathPolicyAsync(MappedPolicy), 2000);
                await TestWait.WithTimeout(vmA.LastRefreshTask, 2000);
                vmA.SessionsPanel.SelectedSession = vmA.Sessions[0];

                TraceControlOperationResult started = await TestWait.WithTimeout(vmA.StartTraceAsync(), 2000);
                TestAssert.Equal(TraceControlOperationStatus.Unconfirmed, started.Status);
                TestAssert.Equal(TraceControlPhase.Unconfirmed, started.Phase);
                TestAssert.True(!vmA.CanStopTrace, "Stop must stay disabled after throwing enable.");
                TestAssert.True(!vmA.NeedsCloseCleanup, "Unconfirmed enable must not schedule close disable cleanup.");
                TestAssert.True(
                    started.Message.IndexOf("ownership", StringComparison.OrdinalIgnoreCase) >= 0 &&
                    started.Message.IndexOf("DBA", StringComparison.OrdinalIgnoreCase) >= 0 &&
                    started.RecoveryGuidance is not null &&
                    started.RecoveryGuidance.Contains("SESSION_TRACE_DISABLE") &&
                    started.RecoveryGuidance.Contains("42") &&
                    started.RecoveryGuidance.Contains("1001"),
                    "Unconfirmed throwing enable must warn about unconfirmed ownership and manual DBA verification.");

                // Third party enables tracing later for the exact same SID/SERIAL#.
                serverSqlTraceA = "ENABLED";

                TraceControlOperationResult checkedStatus = await TestWait.WithTimeout(vmA.CheckTraceStatusAsync(), 2000);
                TestAssert.Equal(TraceControlOperationStatus.Unconfirmed, checkedStatus.Status);
                TestAssert.Equal(true, checkedStatus.ObservedTraceEnabled);
                TestAssert.True(!vmA.CanStopTrace, "Later Enabled status must never infer trace ownership.");
                TestAssert.True(
                    checkedStatus.Message.IndexOf("ownership", StringComparison.OrdinalIgnoreCase) >= 0 &&
                    checkedStatus.Message.IndexOf("DBA", StringComparison.OrdinalIgnoreCase) >= 0,
                    "Status check observing external Enabled trace must preserve ownership warning.");

                TestAssert.Equal(TraceControlOperationStatus.Rejected, (await TestWait.WithTimeout(vmA.StopTraceAsync(), 2000)).Status);
                TestAssert.Equal(TraceControlOperationStatus.Rejected, (await TestWait.WithTimeout(vmA.StopTraceForCloseAsync(), 2000)).Status);
                await TestWait.WithTimeout(vmA.DisconnectAsync(), 2000);

                TestAssert.True(vmA.LastDisconnectTraceResult is not null &&
                                vmA.LastDisconnectTraceResult.Status == TraceControlOperationStatus.Rejected &&
                                vmA.LastDisconnectTraceResult.Phase == TraceControlPhase.Unconfirmed,
                    "Disconnect must reject automatic disable for unconfirmed throwing enable.");
                TestAssert.Equal(0, connA.DisableCallCount);
                TestAssert.Equal(TraceControlPhase.Unconfirmed, vmA.TraceController.Phase);
                TestAssert.True(!vmA.CanStopTrace && !vmA.TraceControlPanel.CanCheckStatus && vmA.TraceControlPanel.CanClearWarning,
                    "Disconnected unconfirmed state must keep Clear warning while disabling Stop/Check status.");
                TestAssert.True(vmA.TraceControlPanel.HasRecoveryGuidance, "Recovery guidance must remain visible after disconnect.");
            }

            // Case B: Enable throws non-connection-loss exception and immediate post-check observes externally Enabled trace.
            string serverSqlTraceB = "DISABLED";
            var connB = new FakeOracleConnection(
                TestIdentity,
                _ => Task.FromResult<IReadOnlyList<OracleSessionInfo>>(new[] { MakeSession(sqlTrace: "DISABLED") }),
                (_, _) => Task.FromResult(MakeSnapshot(TestIdentity, MakeStateRow(sqlTrace: serverSqlTraceB))),
                (_, _, _, _, _) =>
                {
                    serverSqlTraceB = "ENABLED";
                    return Task.FromException(new InvalidOperationException("synthetic non-transport enable failure"));
                });

            using (var vmB = new MainViewModel(
                       new FakeOracleConnector((_, _) => Task.FromResult<IOracleDatabaseConnection>(connB)),
                       probe,
                       source))
            {
                await TestWait.WithTimeout(vmB.ConnectAsync(SyntheticConnectionData.CreateSettings(), TimeSpan.FromSeconds(2)), 2000);
                await TestWait.WithTimeout(vmB.ApplyTracePathPolicyAsync(MappedPolicy), 2000);
                await TestWait.WithTimeout(vmB.LastRefreshTask, 2000);
                vmB.SessionsPanel.SelectedSession = vmB.Sessions[0];

                TraceControlOperationResult started = await TestWait.WithTimeout(vmB.StartTraceAsync(), 2000);
                TestAssert.Equal(TraceControlOperationStatus.Unconfirmed, started.Status);
                TestAssert.Equal(true, started.ObservedTraceEnabled);
                TestAssert.True(!vmB.CanStopTrace, "Stop must stay disabled when enable threw and post-check saw Enabled.");
                TestAssert.True(
                    started.Message.IndexOf("ownership", StringComparison.OrdinalIgnoreCase) >= 0 &&
                    started.Message.IndexOf("DBA", StringComparison.OrdinalIgnoreCase) >= 0,
                    "Warning must explain unconfirmed ownership and manual DBA verification.");

                TestAssert.Equal(TraceControlOperationStatus.Unconfirmed, (await TestWait.WithTimeout(vmB.CheckTraceStatusAsync(), 2000)).Status);
                TestAssert.True(!vmB.CanStopTrace, "Status check must never grant ownership.");
                TestAssert.Equal(TraceControlOperationStatus.Rejected, (await TestWait.WithTimeout(vmB.StopTraceAsync(), 2000)).Status);
                TestAssert.Equal(TraceControlOperationStatus.Rejected, (await TestWait.WithTimeout(vmB.StopTraceForCloseAsync(), 2000)).Status);
                await TestWait.WithTimeout(vmB.DisconnectAsync(), 2000);
                TestAssert.Equal(0, connB.DisableCallCount);
            }

            // Case C: Enable throws non-connection-loss exception and server confirms Disabled, then a third party enables trace later.
            string serverSqlTraceC = "DISABLED";
            var connC = new FakeOracleConnection(
                TestIdentity,
                _ => Task.FromResult<IReadOnlyList<OracleSessionInfo>>(new[] { MakeSession(sqlTrace: "DISABLED") }),
                (_, _) => Task.FromResult(MakeSnapshot(TestIdentity, MakeStateRow(sqlTrace: serverSqlTraceC))),
                (_, _, _, _, _) => Task.FromException(new InvalidOperationException("synthetic enable failure")));

            using (var vmC = new MainViewModel(
                       new FakeOracleConnector((_, _) => Task.FromResult<IOracleDatabaseConnection>(connC)),
                       probe,
                       source))
            {
                await TestWait.WithTimeout(vmC.ConnectAsync(SyntheticConnectionData.CreateSettings(), TimeSpan.FromSeconds(2)), 2000);
                await TestWait.WithTimeout(vmC.ApplyTracePathPolicyAsync(MappedPolicy), 2000);
                await TestWait.WithTimeout(vmC.LastRefreshTask, 2000);
                vmC.SessionsPanel.SelectedSession = vmC.Sessions[0];

                TraceControlOperationResult started = await TestWait.WithTimeout(vmC.StartTraceAsync(), 2000);
                TestAssert.Equal(TraceControlOperationStatus.Failed, started.Status);
                TestAssert.Equal(TraceControlPhase.Idle, started.Phase);
                TestAssert.True(!vmC.CanStopTrace, "Stop must remain disabled after failed enable.");

                serverSqlTraceC = "ENABLED";
                TestAssert.Equal(TraceControlOperationStatus.Rejected, (await TestWait.WithTimeout(vmC.StopTraceAsync(), 2000)).Status);
                TestAssert.Equal(TraceControlOperationStatus.Rejected, (await TestWait.WithTimeout(vmC.StopTraceForCloseAsync(), 2000)).Status);
                await TestWait.WithTimeout(vmC.DisconnectAsync(), 2000);
                TestAssert.Equal(0, connC.DisableCallCount);
            }
        });
    }

    public static void TestPostEnableDisabledThenExternallyEnabledNeverDisables()
    {
        SingleThreadTestContext.Run(async () =>
        {
            var probe = new FakeTraceFileProbe((_, _) => TraceFileProbeResult.Accessible(32));
            var source = new FakeTraceFileSource();
            source.SetOpenHandler((_, _) =>
                TraceFileOpenResult.Opened(source.CreateHandle(new byte[32], new TraceFileIdentity(1, 802))));

            // Case A: Enable returns normally, post-enable reports Disabled, then a third party enables trace later.
            string serverSqlTraceA = "DISABLED";
            var connA = new FakeOracleConnection(
                TestIdentity,
                _ => Task.FromResult<IReadOnlyList<OracleSessionInfo>>(new[] { MakeSession(sqlTrace: "DISABLED") }),
                (_, _) => Task.FromResult(MakeSnapshot(TestIdentity, MakeStateRow(sqlTrace: serverSqlTraceA))),
                (_, _, _, _, _) => Task.CompletedTask);

            using (var vmA = new MainViewModel(
                       new FakeOracleConnector((_, _) => Task.FromResult<IOracleDatabaseConnection>(connA)),
                       probe,
                       source))
            {
                await TestWait.WithTimeout(vmA.ConnectAsync(SyntheticConnectionData.CreateSettings(), TimeSpan.FromSeconds(2)), 2000);
                await TestWait.WithTimeout(vmA.ApplyTracePathPolicyAsync(MappedPolicy), 2000);
                await TestWait.WithTimeout(vmA.LastRefreshTask, 2000);
                vmA.SessionsPanel.SelectedSession = vmA.Sessions[0];

                TraceControlOperationResult started = await TestWait.WithTimeout(vmA.StartTraceAsync(), 2000);
                TestAssert.Equal(TraceControlOperationStatus.Unconfirmed, started.Status);
                TestAssert.Equal(TraceControlPhase.Unconfirmed, started.Phase);
                TestAssert.Equal(false, started.ObservedTraceEnabled);
                TestAssert.True(!vmA.CanStopTrace, "Stop must stay disabled when post-enable reports Disabled.");
                TestAssert.True(!vmA.NeedsCloseCleanup, "Post-enable Disabled must not schedule close disable cleanup.");
                TestAssert.True(
                    started.Message.IndexOf("ownership", StringComparison.OrdinalIgnoreCase) >= 0 &&
                    started.Message.IndexOf("DBA", StringComparison.OrdinalIgnoreCase) >= 0 &&
                    started.RecoveryGuidance is not null &&
                    started.RecoveryGuidance.Contains("SESSION_TRACE_DISABLE") &&
                    started.RecoveryGuidance.Contains("42") &&
                    started.RecoveryGuidance.Contains("1001"),
                    "Post-enable Disabled warning must explain unconfirmed ownership and manual DBA verification.");

                // Third party enables trace on the exact same SID/SERIAL#.
                serverSqlTraceA = "ENABLED";

                TraceControlOperationResult checkedStatus = await TestWait.WithTimeout(vmA.CheckTraceStatusAsync(), 2000);
                TestAssert.Equal(TraceControlOperationStatus.Unconfirmed, checkedStatus.Status);
                TestAssert.Equal(true, checkedStatus.ObservedTraceEnabled);
                TestAssert.True(!vmA.CanStopTrace, "Later Enabled status must never infer ownership after post-enable Disabled.");
                TestAssert.True(
                    checkedStatus.Message.IndexOf("ownership", StringComparison.OrdinalIgnoreCase) >= 0 &&
                    checkedStatus.Message.IndexOf("DBA", StringComparison.OrdinalIgnoreCase) >= 0,
                    "Status check must preserve unconfirmed ownership warning.");

                TestAssert.Equal(TraceControlOperationStatus.Rejected, (await TestWait.WithTimeout(vmA.StopTraceAsync(), 2000)).Status);
                TestAssert.Equal(TraceControlOperationStatus.Rejected, (await TestWait.WithTimeout(vmA.StopTraceForCloseAsync(), 2000)).Status);
                await TestWait.WithTimeout(vmA.DisconnectAsync(), 2000);

                TestAssert.True(vmA.LastDisconnectTraceResult is not null &&
                                vmA.LastDisconnectTraceResult.Status == TraceControlOperationStatus.Rejected &&
                                vmA.LastDisconnectTraceResult.Phase == TraceControlPhase.Unconfirmed,
                    "Disconnect must reject automatic disable after post-enable Disabled.");
                TestAssert.Equal(0, connA.DisableCallCount);
                TestAssert.Equal(TraceControlPhase.Unconfirmed, vmA.TraceController.Phase);
                TestAssert.True(!vmA.CanStopTrace && !vmA.TraceControlPanel.CanCheckStatus && vmA.TraceControlPanel.CanClearWarning,
                    "Disconnected unconfirmed state must keep Clear warning while disabling Stop/Check status.");
                TestAssert.True(vmA.TraceControlPanel.HasRecoveryGuidance, "Recovery guidance must remain visible after disconnect.");
            }

            // Case B: Enable returns normally, post-enable reports unrecognized SQL_TRACE, then third party enables trace later.
            string serverSqlTraceB = "DISABLED";
            var connB = new FakeOracleConnection(
                TestIdentity,
                _ => Task.FromResult<IReadOnlyList<OracleSessionInfo>>(new[] { MakeSession(sqlTrace: "DISABLED") }),
                (_, _) => Task.FromResult(MakeSnapshot(TestIdentity, MakeStateRow(sqlTrace: serverSqlTraceB))),
                (_, _, _, _, _) =>
                {
                    serverSqlTraceB = "MAYBE";
                    return Task.CompletedTask;
                });

            using (var vmB = new MainViewModel(
                       new FakeOracleConnector((_, _) => Task.FromResult<IOracleDatabaseConnection>(connB)),
                       probe,
                       source))
            {
                await TestWait.WithTimeout(vmB.ConnectAsync(SyntheticConnectionData.CreateSettings(), TimeSpan.FromSeconds(2)), 2000);
                await TestWait.WithTimeout(vmB.ApplyTracePathPolicyAsync(MappedPolicy), 2000);
                await TestWait.WithTimeout(vmB.LastRefreshTask, 2000);
                vmB.SessionsPanel.SelectedSession = vmB.Sessions[0];

                TraceControlOperationResult started = await TestWait.WithTimeout(vmB.StartTraceAsync(), 2000);
                TestAssert.Equal(TraceControlOperationStatus.Unconfirmed, started.Status);
                TestAssert.True(!vmB.CanStopTrace, "Stop must stay disabled when post-enable SQL_TRACE is unrecognized.");

                serverSqlTraceB = "ENABLED";
                TestAssert.Equal(TraceControlOperationStatus.Unconfirmed, (await TestWait.WithTimeout(vmB.CheckTraceStatusAsync(), 2000)).Status);
                TestAssert.True(!vmB.CanStopTrace, "Later Enabled status must never grant ownership after unknown post-enable state.");
                TestAssert.Equal(TraceControlOperationStatus.Rejected, (await TestWait.WithTimeout(vmB.StopTraceAsync(), 2000)).Status);
                TestAssert.Equal(TraceControlOperationStatus.Rejected, (await TestWait.WithTimeout(vmB.StopTraceForCloseAsync(), 2000)).Status);
                await TestWait.WithTimeout(vmB.DisconnectAsync(), 2000);
                TestAssert.Equal(0, connB.DisableCallCount);
            }
        });
    }

    public static void TestStuckEnableLateCompletionNeverDisablesAndConfirmedStopRetryWorksUntilRevoked()
    {
        SingleThreadTestContext.Run(async () =>
        {
            var probe = new FakeTraceFileProbe((_, _) => TraceFileProbeResult.Accessible(32));
            var source = new FakeTraceFileSource();
            source.SetOpenHandler((_, _) =>
                TraceFileOpenResult.Opened(source.CreateHandle(new byte[32], new TraceFileIdentity(1, 803))));

            // Case A1: Stuck in-flight enable times out on close cleanup (TransitionStuckToUnconfirmed) and completes late with Enabled.
            using (var enableStarted1 = new ManualResetEventSlim(false))
            using (var releaseEnable1 = new ManualResetEventSlim(false))
            {
                string sqlTrace1 = "DISABLED";
                var conn1 = new FakeOracleConnection(
                    TestIdentity,
                    _ => Task.FromResult<IReadOnlyList<OracleSessionInfo>>(new[] { MakeSession() }),
                    (_, _) => Task.FromResult(MakeSnapshot(TestIdentity, MakeStateRow(sqlTrace: sqlTrace1))),
                    (_, _, _, _, _) =>
                    {
                        enableStarted1.Set();
                        releaseEnable1.Wait(5000);
                        sqlTrace1 = "ENABLED";
                        return Task.CompletedTask;
                    });

                using var coordinator1 = new ConnectionCoordinator(
                    new FakeOracleConnector((_, _) => Task.FromResult<IOracleDatabaseConnection>(conn1)));
                using var controller1 = new LiveTraceController(
                    coordinator1,
                    () => MappedPolicy,
                    probe,
                    source,
                    operationTimeout: TimeSpan.FromSeconds(5),
                    closeCleanupTimeout: TimeSpan.FromMilliseconds(80));

                try
                {
                    await TestWait.WithTimeout(
                        coordinator1.ConnectAsync(SyntheticConnectionData.CreateSettings(), TimeSpan.FromSeconds(2), CancellationToken.None),
                        2000);
                    var target1 = new TraceTargetPin(coordinator1.ConnectionGeneration, TestIdentity, 42, 1001, ServerTracePath);

                    Task<TraceControlOperationResult> startTask1 = controller1.StartTraceAsync(
                        target1,
                        MakeSession(),
                        new TraceStartOptions(true, false, null));
                    TestAssert.True(enableStarted1.Wait(2000), "Enable call should start.");

                    TraceControlOperationResult stuckResult = await TestWait.WithTimeout(
                        controller1.StopForConnectionReleaseAsync(TraceStopReason.ApplicationClose, TimeSpan.FromMilliseconds(80)),
                        2000);
                    TestAssert.Equal(TraceControlOperationStatus.Unconfirmed, stuckResult.Status);
                    TestAssert.Equal(TraceControlPhase.Unconfirmed, controller1.Phase);
                    TestAssert.True(!controller1.Snapshot.CanAttemptStop, "Stuck in-flight enable timeout must not grant stop authority.");
                    TestAssert.True(
                        stuckResult.Message.IndexOf("ownership", StringComparison.OrdinalIgnoreCase) >= 0 &&
                        stuckResult.Message.IndexOf("DBA", StringComparison.OrdinalIgnoreCase) >= 0 &&
                        stuckResult.RecoveryGuidance is not null &&
                        stuckResult.RecoveryGuidance.Contains("SESSION_TRACE_DISABLE"),
                        "Stuck enable timeout must warn about ownership and manual DBA verification.");

                    releaseEnable1.Set();
                    TraceControlOperationResult lateStart1 = await TestWait.WithTimeout(startTask1, 2000);
                    TestAssert.Equal(TraceControlOperationStatus.Unconfirmed, lateStart1.Status);
                    TestAssert.Equal(TraceControlPhase.Unconfirmed, controller1.Phase);
                    TestAssert.True(!controller1.Snapshot.CanAttemptStop, "Late completion after stuck timeout must not grant stop authority.");

                    DateTime idleDeadline1 = DateTime.UtcNow.AddSeconds(2);
                    while (coordinator1.IsOperationActive && DateTime.UtcNow < idleDeadline1)
                    {
                        await Task.Delay(5);
                    }
                    TestAssert.True(!coordinator1.IsOperationActive, "Released in-flight enable should vacate the coordinator slot.");

                    TraceControlOperationResult checked1 = await TestWait.WithTimeout(controller1.CheckStatusAsync(), 2000);
                    TestAssert.Equal(TraceControlOperationStatus.Unconfirmed, checked1.Status);
                    TestAssert.True(!controller1.Snapshot.CanAttemptStop, "Status check seeing Enabled must never infer ownership.");
                    TestAssert.Equal(TraceControlOperationStatus.Rejected, (await TestWait.WithTimeout(controller1.StopTraceAsync(), 2000)).Status);
                    TestAssert.Equal(
                        TraceControlOperationStatus.Rejected,
                        (await TestWait.WithTimeout(controller1.StopForConnectionReleaseAsync(TraceStopReason.Disconnect, TimeSpan.FromSeconds(1)), 2000)).Status);
                    TestAssert.Equal(0, conn1.DisableCallCount);
                    TestAssert.Equal(0, source.ActiveHandleCount);
                    TestAssert.Equal(TraceControlOperationStatus.Cleared, controller1.ClearWarning().Status);
                }
                finally
                {
                    releaseEnable1.Set();
                }
            }

            // Case A2: NotifyConnectionLost fires during in-flight enable, then late completion succeeds and verifies Enabled without cancellation.
            using (var enableStarted2 = new ManualResetEventSlim(false))
            using (var releaseEnable2 = new ManualResetEventSlim(false))
            {
                string sqlTrace2 = "DISABLED";
                var conn2 = new FakeOracleConnection(
                    TestIdentity,
                    _ => Task.FromResult<IReadOnlyList<OracleSessionInfo>>(new[] { MakeSession() }),
                    (_, _) => Task.FromResult(MakeSnapshot(TestIdentity, MakeStateRow(sqlTrace: sqlTrace2))),
                    (_, _, _, _, _) =>
                    {
                        enableStarted2.Set();
                        releaseEnable2.Wait(5000);
                        sqlTrace2 = "ENABLED";
                        return Task.CompletedTask;
                    });

                using var coordinator2 = new ConnectionCoordinator(
                    new FakeOracleConnector((_, _) => Task.FromResult<IOracleDatabaseConnection>(conn2)));
                using var controller2 = new LiveTraceController(
                    coordinator2,
                    () => MappedPolicy,
                    probe,
                    source,
                    operationTimeout: TimeSpan.FromSeconds(5));

                try
                {
                    await TestWait.WithTimeout(
                        coordinator2.ConnectAsync(SyntheticConnectionData.CreateSettings(), TimeSpan.FromSeconds(2), CancellationToken.None),
                        2000);
                    var target2 = new TraceTargetPin(coordinator2.ConnectionGeneration, TestIdentity, 42, 1001, ServerTracePath);

                    Task<TraceControlOperationResult> startTask2 = controller2.StartTraceAsync(
                        target2,
                        MakeSession(),
                        new TraceStartOptions(true, false, TimeSpan.FromMinutes(1)));
                    TestAssert.True(enableStarted2.Wait(2000), "Enable call should start.");

                    controller2.NotifyConnectionLost(coordinator2.ConnectionGeneration, "synthetic drop during enable");
                    TestAssert.Equal(TraceControlPhase.Unconfirmed, controller2.Phase);
                    TestAssert.True(!controller2.Snapshot.CanAttemptStop, "Connection loss during unconfirmed enable must not allow stop.");

                    releaseEnable2.Set();
                    TraceControlOperationResult lateStart2 = await TestWait.WithTimeout(startTask2, 2000);
                    TestAssert.Equal(TraceControlOperationStatus.Unconfirmed, lateStart2.Status);
                    TestAssert.Equal(TraceControlPhase.Unconfirmed, controller2.Phase);
                    TestAssert.True(!controller2.Snapshot.CanAttemptStop, "Late EnterTracing after Unconfirmed must not grant ownership or overwrite phase.");
                    TestAssert.True(controller2.RetainedBaseline is null, "Rejected late EnterTracing must dispose unattached baseline.");
                    TestAssert.Equal(TraceControlOperationStatus.Rejected, (await TestWait.WithTimeout(controller2.StopTraceAsync(), 2000)).Status);
                    TestAssert.Equal(
                        TraceControlOperationStatus.Rejected,
                        (await TestWait.WithTimeout(controller2.StopForConnectionReleaseAsync(TraceStopReason.Disconnect, TimeSpan.FromSeconds(1)), 2000)).Status);
                    TestAssert.Equal(0, conn2.DisableCallCount);
                    TestAssert.Equal(0, source.ActiveHandleCount);
                }
                finally
                {
                    releaseEnable2.Set();
                }
            }

            // Case B: Confirmed owned trace retains stop retry after failed stop, then revokes ownership once known stopped.
            string sqlTraceB = "DISABLED";
            int disableAttemptB = 0;
            var connB = new FakeOracleConnection(
                TestIdentity,
                _ => Task.FromResult<IReadOnlyList<OracleSessionInfo>>(new[] { MakeSession() }),
                (_, _) => Task.FromResult(MakeSnapshot(TestIdentity, MakeStateRow(sqlTrace: sqlTraceB))),
                (_, _, _, _, _) =>
                {
                    sqlTraceB = "ENABLED";
                    return Task.CompletedTask;
                },
                (_, _, _) =>
                {
                    int attempt = Interlocked.Increment(ref disableAttemptB);
                    if (attempt == 1)
                    {
                        return Task.FromException(new IOException("synthetic transient stop failure"));
                    }

                    sqlTraceB = "DISABLED";
                    return Task.CompletedTask;
                });

            using (var vmB = new MainViewModel(
                       new FakeOracleConnector((_, _) => Task.FromResult<IOracleDatabaseConnection>(connB)),
                       probe,
                       source))
            {
                await TestWait.WithTimeout(vmB.ConnectAsync(SyntheticConnectionData.CreateSettings(), TimeSpan.FromSeconds(2)), 2000);
                await TestWait.WithTimeout(vmB.ApplyTracePathPolicyAsync(MappedPolicy), 2000);
                await TestWait.WithTimeout(vmB.LastRefreshTask, 2000);
                vmB.SessionsPanel.SelectedSession = vmB.Sessions[0];

                TraceControlOperationResult started = await TestWait.WithTimeout(vmB.StartTraceAsync(), 2000);
                TestAssert.Equal(TraceControlOperationStatus.Started, started.Status);
                TestAssert.True(vmB.CanStopTrace, "Confirmed owned trace must allow stop.");

                TraceControlOperationResult failedStop = await TestWait.WithTimeout(vmB.StopTraceAsync(), 2000);
                TestAssert.Equal(TraceControlOperationStatus.Unconfirmed, failedStop.Status);
                TestAssert.True(vmB.CanStopTrace, "Failed stop on confirmed owned trace must keep stop retry enabled.");
                TestAssert.Equal(1, connB.DisableCallCount);

                TraceControlOperationResult stillEnabled = await TestWait.WithTimeout(vmB.CheckTraceStatusAsync(), 2000);
                TestAssert.Equal(TraceControlOperationStatus.Unconfirmed, stillEnabled.Status);
                TestAssert.True(vmB.CanStopTrace, "Status check seeing Enabled on confirmed owned trace must preserve stop retry.");

                TraceControlOperationResult retriedStop = await TestWait.WithTimeout(vmB.StopTraceAsync(), 2000);
                TestAssert.Equal(TraceControlOperationStatus.Stopped, retriedStop.Status);
                TestAssert.Equal(TraceControlPhase.Idle, vmB.TraceController.Phase);
                TestAssert.Equal(2, connB.DisableCallCount);

                // Once stopped (ownership revoked), a later externally enabled trace on the same SID/SERIAL# must never be disabled.
                sqlTraceB = "ENABLED";
                TestAssert.Equal(TraceControlOperationStatus.Rejected, (await TestWait.WithTimeout(vmB.StopTraceAsync(), 2000)).Status);
                TestAssert.Equal(TraceControlOperationStatus.Rejected, (await TestWait.WithTimeout(vmB.StopTraceForCloseAsync(), 2000)).Status);
                await TestWait.WithTimeout(vmB.DisconnectAsync(), 2000);
                TestAssert.Equal(2, connB.DisableCallCount);
            }
        });
    }

    private static T WaitOnDispatcher<T>(Task<T> task, int timeoutMs = 3000)
    {
        PumpUntil(() => task.IsCompleted, timeoutMs, "Timed out waiting for task on WPF dispatcher.");
        return task.GetAwaiter().GetResult();
    }

    private static void PumpUntil(Func<bool> condition, int timeoutMs, string message)
    {
        DateTime deadline = DateTime.UtcNow.AddMilliseconds(timeoutMs);
        while (!condition())
        {
            if (DateTime.UtcNow >= deadline)
            {
                throw new Exception(message);
            }

            WpfStaHost.PumpDispatcher();
            if (!condition())
            {
                Thread.Sleep(5);
            }
        }
    }

    private static int FindIndex(IReadOnlyList<string> list, string item, int startIndex)
    {
        for (int i = startIndex; i < list.Count; i++)
        {
            if (string.Equals(list[i], item, StringComparison.Ordinal))
            {
                return i;
            }
        }

        return -1;
    }
}

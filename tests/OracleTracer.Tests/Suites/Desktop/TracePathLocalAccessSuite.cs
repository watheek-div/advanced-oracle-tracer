using System;
using System.Collections.Generic;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Data;
using System.Windows.Threading;
using OracleTracer.Connection;
using OracleTracer.Features.Sessions;
using OracleTracer.Features.Toolbar;
using OracleTracer.Features.TraceControl;
using OracleTracer.Features.TracePaths;
using OracleTracer.Paths;
using OracleTracer.Sessions;
using OracleTracer.Tests.Suites.TraceEngine;
using OracleTracer.Tests.Support;
using OracleTracer.Tests.TestDoubles.Desktop;
using OracleTracer.Tests.TestDoubles.Oracle;
using OracleTracer.Tests.TestDoubles.Paths;
using OracleTracer.Tracing;

namespace OracleTracer.Tests.Suites.Desktop;

internal static class TracePathLocalAccessSuite
{
    private const string LocalTraceFile = @"C:\oracle\diag\db1\ora_42.trc";
    private static readonly DatabaseIdentity TestIdentity = new("TESTDB", "INST1");

    private static OracleSessionInfo MakeSession(
        int sid = 42,
        int serial = 1001,
        string sqlTrace = "DISABLED",
        string traceFile = LocalTraceFile,
        string server = "DEDICATED") =>
        new(sid, serial, "APP_USER", "ws-1", "app.exe", "ACTIVE", "sql42", sqlTrace, traceFile, server);

    private static OracleSessionStateRow MakeStateRow(
        int sid = 42,
        int serial = 1001,
        string sqlTrace = "DISABLED",
        string traceFile = LocalTraceFile) =>
        new(sid, serial, "USER", "DEDICATED", "APP_USER", "ws-1", "app.exe", "ACTIVE", "sql42", sqlTrace, traceFile);

    private static SessionServerSnapshot MakeSnapshot(params OracleSessionStateRow[] rows) =>
        new(TestIdentity, rows);

    private static SessionRow MakeRow(string traceFile) =>
        new()
        {
            DatabaseName = "TESTDB",
            InstanceName = "INST1",
            Sid = 42,
            SerialNumber = 1001,
            Server = "Dedicated",
            TraceFile = traceFile
        };

    private static FakeOracleConnection MakeLocalTraceConnection(
        string sqlTrace = "DISABLED",
        string traceFile = LocalTraceFile) =>
        new(
            TestIdentity,
            _ => Task.FromResult<IReadOnlyList<OracleSessionInfo>>(new[]
            {
                MakeSession(sqlTrace: sqlTrace, traceFile: traceFile)
            }),
            (_, _) => Task.FromResult(MakeSnapshot(MakeStateRow(sqlTrace: sqlTrace, traceFile: traceFile))));

    public static void TestInlinePreferencePersistsAndImmediatelyRechecks()
    {
        SingleThreadTestContext.Run(async () =>
        {
            var store = new InMemoryTracePathLocalAccessStore();
            var probe = new FakeTraceFileProbe((_, _) => TraceFileProbeResult.Accessible(2048));
            var connection = MakeLocalTraceConnection();

            using (var vm = new MainViewModel(
                       new FakeOracleConnector((_, _) => Task.FromResult<IOracleDatabaseConnection>(connection)),
                       probe,
                       new FakeTraceFileSource(),
                       tracePathLocalAccessStore: store))
            {
                await TestWait.WithTimeout(vm.ConnectAsync(SyntheticConnectionData.CreateSettings(), TimeSpan.FromSeconds(2)), 2000);
                await TestWait.WithTimeout(vm.LastRefreshTask, 2000);
                vm.SessionsPanel.SelectedSession = vm.Sessions[0];
                TracePathResolutionResult initial = await TestWait.WithTimeout(vm.SessionsPanel.TracePathPanel.LastResolutionTask, 2000);

                TestAssert.Equal(TracePathResolutionStatus.NotConfigured, initial.Status);
                TestAssert.True(!vm.SessionsPanel.TracePathPanel.AllowDirectLocalAccess, "Direct local access must default off.");

                TracePathResolutionResult enabled = await TestWait.WithTimeout(
                    vm.SessionsPanel.TracePathPanel.SetDirectLocalAccessAsync(true),
                    2000);

                TestAssert.Equal(TracePathResolutionStatus.Resolved, enabled.Status);
                TestAssert.True(enabled.UsedDirectAccess && enabled.ResolvedPath == LocalTraceFile,
                    "Enabling direct local access must immediately recheck and resolve the selected path directly.");
                TestAssert.True(vm.SessionsPanel.TracePathPanel.AllowDirectLocalAccess, "Inline preference must report enabled.");
                TestAssert.True(store.AllowDirectLocalAccess, "Inline preference must persist through the injected store.");
                TestAssert.Equal(0, connection.EnableCallCount);
                TestAssert.Equal(0, connection.QueryStateCallCount);
                TestAssert.Equal(TraceControlPhase.Idle, vm.TraceController.Phase);

                TracePathResolutionResult disabled = await TestWait.WithTimeout(
                    vm.SessionsPanel.TracePathPanel.SetDirectLocalAccessAsync(false),
                    2000);

                TestAssert.Equal(TracePathResolutionStatus.NotConfigured, disabled.Status);
                TestAssert.True(!store.AllowDirectLocalAccess, "Inline opt-out must persist false.");
            }

            using (var restarted = new MainViewModel(
                       new FakeOracleConnector((_, _) => Task.FromResult<IOracleDatabaseConnection>(MakeLocalTraceConnection())),
                       probe,
                       new FakeTraceFileSource(),
                       tracePathLocalAccessStore: store))
            {
                TestAssert.True(!restarted.SessionsPanel.TracePathPanel.AllowDirectLocalAccess,
                    "Restart with persisted false must stay off.");
            }
        });
    }

    public static void TestRestartRestoresOptInWithoutPersistingMappings()
    {
        SingleThreadTestContext.Run(async () =>
        {
            string directory = Path.Combine(Path.GetTempPath(), "aot-issue33-desktop-" + Guid.NewGuid().ToString("N"));
            string path = Path.Combine(directory, FileTracePathLocalAccessStore.FileName);
            try
            {
                var probe = new FakeTraceFileProbe((_, _) => TraceFileProbeResult.Accessible(2048));
                using (var first = new MainViewModel(
                           new FakeOracleConnector((_, _) => Task.FromResult<IOracleDatabaseConnection>(MakeLocalTraceConnection())),
                           probe,
                           new FakeTraceFileSource(),
                           tracePathLocalAccessStore: new FileTracePathLocalAccessStore(path)))
                {
                    await TestWait.WithTimeout(first.ConnectAsync(SyntheticConnectionData.CreateSettings(), TimeSpan.FromSeconds(2)), 2000);
                    await TestWait.WithTimeout(first.LastRefreshTask, 2000);
                    first.SessionsPanel.SelectedSession = first.Sessions[0];
                    await TestWait.WithTimeout(first.SessionsPanel.TracePathPanel.LastResolutionTask, 2000);

                    var mapping = TracePathMapping.Create("/u01/trace", @"Z:\trace");
                    await TestWait.WithTimeout(
                        first.ApplyTracePathPolicyAsync(new TracePathAccessPolicy(false, new[] { mapping })),
                        2000);
                    await TestWait.WithTimeout(first.SessionsPanel.TracePathPanel.SetDirectLocalAccessAsync(true), 2000);

                    TestAssert.True(first.SessionsPanel.TracePathPanel.AllowDirectLocalAccess, "Opt-in must be on.");
                    TestAssert.Equal(1, first.SessionsPanel.TracePathPanel.Policy.Mappings.Count);
                }

                string content = File.ReadAllText(path);
                TestAssert.Equal("{\"allowDirectLocalAccess\":true}", content);
                TestAssert.True(
                    content.IndexOf("Z:", StringComparison.OrdinalIgnoreCase) < 0 &&
                    content.IndexOf("mapping", StringComparison.OrdinalIgnoreCase) < 0,
                    "Persistence must exclude path mappings.");

                using var restarted = new MainViewModel(
                    new FakeOracleConnector((_, _) => Task.FromResult<IOracleDatabaseConnection>(MakeLocalTraceConnection())),
                    probe,
                    new FakeTraceFileSource(),
                    tracePathLocalAccessStore: new FileTracePathLocalAccessStore(path));
                TestAssert.True(restarted.SessionsPanel.TracePathPanel.Policy.AllowDirectLocalAccess,
                    "Restart must restore persisted direct local access opt-in.");
                TestAssert.Equal(0, restarted.SessionsPanel.TracePathPanel.Policy.Mappings.Count);
                await TestWait.WithTimeout(restarted.ConnectAsync(SyntheticConnectionData.CreateSettings(), TimeSpan.FromSeconds(2)), 2000);
                await TestWait.WithTimeout(restarted.LastRefreshTask, 2000);
                restarted.SessionsPanel.SelectedSession = restarted.Sessions[0];
                TracePathResolutionResult resolved = await TestWait.WithTimeout(
                    restarted.SessionsPanel.TracePathPanel.LastResolutionTask,
                    2000);
                TestAssert.Equal(TracePathResolutionStatus.Resolved, resolved.Status);
                TestAssert.True(resolved.UsedDirectAccess, "Restored opt-in must enable direct local resolution.");
            }
            finally
            {
                if (Directory.Exists(directory))
                {
                    Directory.Delete(directory, recursive: true);
                }
            }
        });
    }

    public static void TestMappingDialogOptOutPersistsAndRechecks()
    {
        SingleThreadTestContext.Run(async () =>
        {
            var store = new InMemoryTracePathLocalAccessStore(allowDirectLocalAccess: true);
            var probe = new FakeTraceFileProbe((_, _) => TraceFileProbeResult.Accessible(2048));
            var connection = MakeLocalTraceConnection();

            using var vm = new MainViewModel(
                new FakeOracleConnector((_, _) => Task.FromResult<IOracleDatabaseConnection>(connection)),
                probe,
                new FakeTraceFileSource(),
                tracePathLocalAccessStore: store);
            await TestWait.WithTimeout(vm.ConnectAsync(SyntheticConnectionData.CreateSettings(), TimeSpan.FromSeconds(2)), 2000);
            await TestWait.WithTimeout(vm.LastRefreshTask, 2000);
            vm.SessionsPanel.SelectedSession = vm.Sessions[0];
            TracePathResolutionResult initial = await TestWait.WithTimeout(vm.SessionsPanel.TracePathPanel.LastResolutionTask, 2000);
            TestAssert.Equal(TracePathResolutionStatus.Resolved, initial.Status);

            var dialog = new TracePathMappingDialogViewModel(vm.SessionsPanel.TracePathPanel.Policy);
            TestAssert.True(dialog.AllowDirectLocalAccess, "Dialog must start from the current opt-in state.");
            TestAssert.True(dialog.TrySave(false, null, null, out _), "Turning direct local access off should save.");
            TestAssert.True(!dialog.ResultPolicy.AllowDirectLocalAccess, "Dialog result must carry the opt-out.");

            TracePathResolutionResult rechecked = await TestWait.WithTimeout(
                vm.ApplyTracePathPolicyAsync(dialog.ResultPolicy),
                2000);
            TestAssert.True(!store.AllowDirectLocalAccess, "Dialog opt-out must persist false.");
            TestAssert.Equal(TracePathResolutionStatus.NotConfigured, rechecked.Status);
            TestAssert.Equal(0, connection.EnableCallCount);
        });
    }

    public static void TestSaveFailureKeepsSessionChangeAndClearsWarningAfterRetry()
    {
        SingleThreadTestContext.Run(async () =>
        {
            var probe = new FakeTraceFileProbe((_, _) => TraceFileProbeResult.Accessible(2048));
            var store = new FailingSaveStore();
            using var vm = new SessionTracePathViewModel(probe, store);
            await TestWait.WithTimeout(vm.UpdateSelectedSessionAsync(MakeRow(LocalTraceFile)), 2000);

            TracePathResolutionResult enabled = await TestWait.WithTimeout(vm.SetDirectLocalAccessAsync(true), 2000);
            TestAssert.Equal(TracePathResolutionStatus.Resolved, enabled.Status);
            TestAssert.True(enabled.UsedDirectAccess, "Save failure must keep the current-session opt-in active.");
            TestAssert.True(vm.AllowDirectLocalAccess, "Policy must keep the changed opt-in for this session.");
            TestAssert.True(!store.AllowDirectLocalAccess, "Failed save must not claim persistence succeeded.");
            TestAssert.True(vm.HasAccessPreferenceWarning, "Failed save must show a warning.");
            TestAssert.True(vm.AccessPreferenceWarning.IndexOf("may not persist", StringComparison.OrdinalIgnoreCase) >= 0,
                "Save warning must explain the preference may not persist after restart.");

            store.FailSave = false;
            TracePathResolutionResult disabled = await TestWait.WithTimeout(vm.SetDirectLocalAccessAsync(false), 2000);
            TestAssert.Equal(TracePathResolutionStatus.NotConfigured, disabled.Status);
            TestAssert.True(!vm.AllowDirectLocalAccess && !store.AllowDirectLocalAccess,
                "Successful later save must persist opt-out.");
            TestAssert.True(!vm.HasAccessPreferenceWarning, "Successful save must clear the preference warning.");
        });
    }

    public static void TestCorruptLoadDefaultsOffAndWarnsSafely()
    {
        SingleThreadTestContext.Run(async () =>
        {
            string directory = Path.Combine(Path.GetTempPath(), "aot-issue33-load-" + Guid.NewGuid().ToString("N"));
            string path = Path.Combine(directory, FileTracePathLocalAccessStore.FileName);
            try
            {
                Directory.CreateDirectory(directory);
                File.WriteAllText(path, "not-json");
                var probe = new FakeTraceFileProbe((_, _) => TraceFileProbeResult.Accessible(2048));
                using var vm = new SessionTracePathViewModel(probe, new FileTracePathLocalAccessStore(path));

                TestAssert.True(!vm.AllowDirectLocalAccess, "Corrupt load must default direct local access off.");
                TestAssert.True(vm.HasAccessPreferenceWarning, "Corrupt load must warn safely.");
                TracePathResolutionResult result = await TestWait.WithTimeout(
                    vm.UpdateSelectedSessionAsync(MakeRow(LocalTraceFile)),
                    2000);
                TestAssert.Equal(TracePathResolutionStatus.NotConfigured, result.Status);
                TestAssert.True(!vm.IsStatusResolved, "Corrupt load must never auto-enable direct access.");
                TestAssert.Equal("not-json", File.ReadAllText(path));
            }
            finally
            {
                if (Directory.Exists(directory))
                {
                    Directory.Delete(directory, recursive: true);
                }
            }
        });
    }

    public static void TestMissingAccessDeniedAndInaccessibleStatesStayDistinctAndSafe()
    {
        SingleThreadTestContext.Run(async () =>
        {
            var probe = new FakeTraceFileProbe((path, _) =>
            {
                if (path.IndexOf("missing", StringComparison.OrdinalIgnoreCase) >= 0)
                {
                    return TraceFileProbeResult.Missing("Trace file was not found.");
                }

                if (path.IndexOf("denied", StringComparison.OrdinalIgnoreCase) >= 0)
                {
                    return TraceFileProbeResult.AccessDenied("Access to the trace file was denied.");
                }

                return TraceFileProbeResult.NotYetCreated("Trace file has not been created yet.");
            });
            var store = new InMemoryTracePathLocalAccessStore(allowDirectLocalAccess: true);
            using var vm = new SessionTracePathViewModel(probe, store);

            TracePathResolutionResult missing = await TestWait.WithTimeout(
                vm.UpdateSelectedSessionAsync(MakeRow(@"C:\oracle\diag\missing\ora_42.trc")),
                2000);
            TestAssert.Equal(TracePathResolutionStatus.Missing, missing.Status);
            TestAssert.True(vm.StatusText.IndexOf("denied", StringComparison.OrdinalIgnoreCase) < 0,
                "Missing should stay distinct from access denied.");

            TracePathResolutionResult denied = await TestWait.WithTimeout(
                vm.UpdateSelectedSessionAsync(MakeRow(@"C:\oracle\diag\denied\ora_42.trc")),
                2000);
            TestAssert.Equal(TracePathResolutionStatus.AccessDenied, denied.Status);
            TestAssert.True(vm.IsStatusError, "Access denied must remain an error state.");
            TestAssert.True(vm.StatusText.IndexOf("denied", StringComparison.OrdinalIgnoreCase) >= 0,
                "Access denied must keep its distinct message.");

            TracePathResolutionResult pending = await TestWait.WithTimeout(
                vm.UpdateSelectedSessionAsync(MakeRow(@"C:\oracle\diag\pending\ora_42.trc")),
                2000);
            TestAssert.Equal(TracePathResolutionStatus.NotYetCreated, pending.Status);
            TestAssert.True(!vm.IsStatusError, "Not-yet-created must stay a waiting state.");
            TestAssert.True(vm.CanRetry, "Accessible states must remain retryable.");
            TestAssert.True(store.AllowDirectLocalAccess, "Path failures must not change the persisted opt-in.");
        });
    }

    public static void TestDefaultConstructorsUseIsolatedInMemoryStore()
    {
        SingleThreadTestContext.Run(async () =>
        {
            var probe = new FakeTraceFileProbe((_, _) => TraceFileProbeResult.Accessible(16));
            using (var first = new SessionTracePathViewModel(probe))
            {
                await TestWait.WithTimeout(first.SetDirectLocalAccessAsync(true), 2000);
            }

            using (var second = new SessionTracePathViewModel(probe))
            {
                TestAssert.True(!second.AllowDirectLocalAccess,
                    "Default test constructors must not persist to the real user preference.");
            }

            var connector = new FakeOracleConnector((_, _) =>
                Task.FromException<IOracleDatabaseConnection>(new InvalidOperationException("unused")));
            using (var firstMain = new MainViewModel(connector, probe, new FakeTraceFileSource()))
            {
                await TestWait.WithTimeout(firstMain.SessionsPanel.TracePathPanel.SetDirectLocalAccessAsync(true), 2000);
            }

            using var secondMain = new MainViewModel(connector, probe, new FakeTraceFileSource());
            TestAssert.True(!secondMain.SessionsPanel.TracePathPanel.AllowDirectLocalAccess,
                "Default MainViewModel must use an isolated in-memory preference store.");
        });
    }

    public static void TestNonEligiblePathsRequireMappingAndNeverEnableDirectly()
    {
        const string linuxTraceFile = "/u01/oracle/diag/trace/ora_42.trc";
        const string uncTraceFile = @"\\untrusted.example.test\diag\trace\ora_42.trc";
        const string forwardUncTraceFile = "//untrusted.example.test/diag/trace/ora_42.trc";

        SingleThreadTestContext.Run(async () =>
        {
            var probe = new FakeTraceFileProbe((_, _) => TraceFileProbeResult.Accessible(2048));
            var store = new InMemoryTracePathLocalAccessStore();

            // Dedicated Linux path: never suggests direct local access even with no mappings configured.
            FakeOracleConnection linuxConnection = MakeLocalTraceConnection(traceFile: linuxTraceFile);
            using (var vm = new MainViewModel(
                       new FakeOracleConnector((_, _) => Task.FromResult<IOracleDatabaseConnection>(linuxConnection)),
                       probe,
                       new FakeTraceFileSource(),
                       tracePathLocalAccessStore: store))
            {
                await TestWait.WithTimeout(vm.ConnectAsync(SyntheticConnectionData.CreateSettings(), TimeSpan.FromSeconds(2)), 2000);
                await TestWait.WithTimeout(vm.LastRefreshTask, 2000);
                vm.SessionsPanel.SelectedSession = vm.Sessions[0];
                TracePathResolutionResult linuxOff = await TestWait.WithTimeout(vm.SessionsPanel.TracePathPanel.LastResolutionTask, 2000);

                TestAssert.Equal(TracePathResolutionStatus.MappingRequired, linuxOff.Status);
                TestAssert.True(!linuxOff.UsedDirectAccess && linuxOff.ResolvedPath is null,
                    "Linux path must not resolve directly when direct access is off.");
                TestAssert.True(
                    vm.SessionsPanel.TracePathPanel.StatusText.IndexOf("mapping", StringComparison.OrdinalIgnoreCase) >= 0,
                    "Linux status must require a directory mapping.");
                TestAssert.True(
                    vm.SessionsPanel.TracePathPanel.StatusText.IndexOf("Allow direct local access", StringComparison.OrdinalIgnoreCase) < 0 &&
                    vm.SessionsPanel.TracePathPanel.StatusText.IndexOf("Direct local access is off", StringComparison.OrdinalIgnoreCase) < 0,
                    "Linux status must never offer direct local access.");
                TestAssert.Equal(0, probe.CallCount);

                TraceControlOperationResult linuxStartOff = await TestWait.WithTimeout(vm.StartTraceAsync(), 2000);
                TestAssert.Equal(TraceControlOperationStatus.Rejected, linuxStartOff.Status);
                TestAssert.True(
                    linuxStartOff.Message.IndexOf("mapping", StringComparison.OrdinalIgnoreCase) >= 0 &&
                    linuxStartOff.Message.IndexOf("Allow direct local access", StringComparison.OrdinalIgnoreCase) < 0,
                    "Starting trace on an unmapped Linux path must report that mapping is required.");
                TestAssert.Equal(0, linuxConnection.EnableCallCount);

                TracePathResolutionResult linuxOn = await TestWait.WithTimeout(
                    vm.SessionsPanel.TracePathPanel.SetDirectLocalAccessAsync(true),
                    2000);
                TestAssert.Equal(TracePathResolutionStatus.MappingRequired, linuxOn.Status);
                TestAssert.True(!linuxOn.UsedDirectAccess && linuxOn.ResolvedPath is null,
                    "Linux path must remain blocked from direct access even when opt-in is enabled.");
                TestAssert.True(
                    vm.SessionsPanel.TracePathPanel.StatusText.IndexOf("Allow direct local access", StringComparison.OrdinalIgnoreCase) < 0,
                    "Linux status must still not offer direct local access after opt-in.");
                TestAssert.Equal(0, probe.CallCount);

                TraceControlOperationResult linuxStartOn = await TestWait.WithTimeout(vm.StartTraceAsync(), 2000);
                TestAssert.Equal(TraceControlOperationStatus.Rejected, linuxStartOn.Status);
                TestAssert.Equal(0, linuxConnection.EnableCallCount);
                TestAssert.Equal(0, probe.CallCount);

                TracePathResolutionResult linuxUnmatched = await TestWait.WithTimeout(
                    vm.ApplyTracePathPolicyAsync(new TracePathAccessPolicy(
                        allowDirectLocalAccess: false,
                        mappings: new[] { TracePathMapping.Create("/u02/other", @"Z:\other") })),
                    2000);
                TestAssert.Equal(TracePathResolutionStatus.MappingRequired, linuxUnmatched.Status);
                TestAssert.True(
                    linuxUnmatched.Message.IndexOf("No configured mapping matched", StringComparison.OrdinalIgnoreCase) >= 0 &&
                    linuxUnmatched.Message.IndexOf("Linux server paths require a configured directory mapping", StringComparison.OrdinalIgnoreCase) >= 0,
                    "Unmatched Linux path must report both no matching mapping and the mapping requirement.");
                TestAssert.Equal(0, probe.CallCount);
            }

            // Dedicated UNC path: never probed or offered direct local access whether opt-in is off or on.
            FakeOracleConnection uncConnection = MakeLocalTraceConnection(traceFile: uncTraceFile);
            using (var vm = new MainViewModel(
                       new FakeOracleConnector((_, _) => Task.FromResult<IOracleDatabaseConnection>(uncConnection)),
                       probe,
                       new FakeTraceFileSource(),
                       tracePathLocalAccessStore: new InMemoryTracePathLocalAccessStore()))
            {
                await TestWait.WithTimeout(vm.ConnectAsync(SyntheticConnectionData.CreateSettings(), TimeSpan.FromSeconds(2)), 2000);
                await TestWait.WithTimeout(vm.LastRefreshTask, 2000);
                vm.SessionsPanel.SelectedSession = vm.Sessions[0];
                TracePathResolutionResult uncOff = await TestWait.WithTimeout(vm.SessionsPanel.TracePathPanel.LastResolutionTask, 2000);

                TestAssert.Equal(TracePathResolutionStatus.UntrustedUncRejected, uncOff.Status);
                TestAssert.True(!uncOff.UsedDirectAccess && uncOff.ResolvedPath is null,
                    "UNC path must not resolve directly when direct access is off.");
                TestAssert.True(
                    vm.SessionsPanel.TracePathPanel.StatusText.IndexOf("mapping", StringComparison.OrdinalIgnoreCase) >= 0 &&
                    vm.SessionsPanel.TracePathPanel.StatusText.IndexOf("Allow direct local access", StringComparison.OrdinalIgnoreCase) < 0,
                    "UNC status must require an explicit mapping and never offer direct local access.");
                TestAssert.Equal(0, probe.CallCount);

                TracePathResolutionResult uncOn = await TestWait.WithTimeout(
                    vm.SessionsPanel.TracePathPanel.SetDirectLocalAccessAsync(true),
                    2000);
                TestAssert.Equal(TracePathResolutionStatus.UntrustedUncRejected, uncOn.Status);
                TestAssert.True(!uncOn.UsedDirectAccess && uncOn.ResolvedPath is null,
                    "UNC path must never enable directly even when opt-in is enabled.");
                TestAssert.Equal(0, probe.CallCount);

                TraceControlOperationResult uncStart = await TestWait.WithTimeout(vm.StartTraceAsync(), 2000);
                TestAssert.Equal(TraceControlOperationStatus.Rejected, uncStart.Status);
                TestAssert.Equal(0, uncConnection.EnableCallCount);
                TestAssert.Equal(0, probe.CallCount);
            }

            // Forward-slash UNC, non-dedicated session, and eligible dedicated local Windows path.
            using (var pathVm = new SessionTracePathViewModel(probe, new InMemoryTracePathLocalAccessStore()))
            {
                TracePathResolutionResult forwardUnc = await TestWait.WithTimeout(
                    pathVm.UpdateSelectedSessionAsync(MakeRow(forwardUncTraceFile)),
                    2000);
                TestAssert.Equal(TracePathResolutionStatus.UntrustedUncRejected, forwardUnc.Status);
                TestAssert.True(
                    pathVm.StatusText.IndexOf("mapping", StringComparison.OrdinalIgnoreCase) >= 0 &&
                    pathVm.StatusText.IndexOf("Allow direct local access", StringComparison.OrdinalIgnoreCase) < 0,
                    "Forward-slash UNC status must require an explicit mapping and never offer direct local access.");

                var sharedRow = new SessionRow
                {
                    DatabaseName = "TESTDB",
                    InstanceName = "INST1",
                    Sid = 42,
                    SerialNumber = 1001,
                    Server = "Shared",
                    TraceFile = LocalTraceFile
                };
                TracePathResolutionResult nonDedicatedOff = await TestWait.WithTimeout(
                    pathVm.UpdateSelectedSessionAsync(sharedRow),
                    2000);
                TestAssert.Equal(TracePathResolutionStatus.NonDedicatedSession, nonDedicatedOff.Status);
                TestAssert.True(
                    pathVm.StatusText.IndexOf("Allow direct local access", StringComparison.OrdinalIgnoreCase) < 0,
                    "Non-dedicated sessions must not offer direct local access.");

                TracePathResolutionResult nonDedicatedOn = await TestWait.WithTimeout(
                    pathVm.SetDirectLocalAccessAsync(true),
                    2000);
                TestAssert.Equal(TracePathResolutionStatus.NonDedicatedSession, nonDedicatedOn.Status);
                TestAssert.True(!nonDedicatedOn.UsedDirectAccess && nonDedicatedOn.ResolvedPath is null,
                    "Non-dedicated sessions must never resolve directly.");

                await TestWait.WithTimeout(pathVm.SetDirectLocalAccessAsync(false), 2000);
                TracePathResolutionResult localOff = await TestWait.WithTimeout(
                    pathVm.UpdateSelectedSessionAsync(MakeRow(LocalTraceFile)),
                    2000);
                TestAssert.Equal(TracePathResolutionStatus.NotConfigured, localOff.Status);
                TestAssert.True(
                    pathVm.StatusText.IndexOf("Allow direct local access", StringComparison.OrdinalIgnoreCase) >= 0 &&
                    pathVm.StatusText.IndexOf("local Windows", StringComparison.OrdinalIgnoreCase) >= 0,
                    "Only eligible dedicated local Windows paths should suggest enabling direct local access.");
                TestAssert.Equal(0, probe.CallCount);
            }
        });
    }

    public static void TestDisabledStartSuppressionAndDistinctPathFailure()
    {
        SingleThreadTestContext.Run(async () =>
        {
            var store = new InMemoryTracePathLocalAccessStore();
            var probe = new FakeTraceFileProbe((_, _) => TraceFileProbeResult.Accessible(2048));
            var connection = MakeLocalTraceConnection();
            using var vm = new MainViewModel(
                new FakeOracleConnector((_, _) => Task.FromResult<IOracleDatabaseConnection>(connection)),
                probe,
                new FakeTraceFileSource(),
                tracePathLocalAccessStore: store);

            await TestWait.WithTimeout(vm.ConnectAsync(SyntheticConnectionData.CreateSettings(), TimeSpan.FromSeconds(2)), 2000);
            await TestWait.WithTimeout(vm.LastRefreshTask, 2000);
            vm.SessionsPanel.SelectedSession = vm.Sessions[0];
            TracePathResolutionResult initial = await TestWait.WithTimeout(vm.SessionsPanel.TracePathPanel.LastResolutionTask, 2000);
            TestAssert.Equal(TracePathResolutionStatus.NotConfigured, initial.Status);

            TraceControlOperationResult first = await TestWait.WithTimeout(vm.StartTraceAsync(), 2000);
            TestAssert.Equal(TraceControlOperationStatus.Rejected, first.Status);
            TestAssert.Equal(string.Empty, first.Message);
            TestAssert.Equal(TraceControlPhase.Idle, first.Phase);
            TestAssert.Equal(TraceControlPhase.Idle, vm.TraceControlPanel.Phase);
            TestAssert.True(!vm.TraceControlPanel.IsStatusError, "NotConfigured start must not show a trace-control error.");
            TestAssert.True(vm.TraceControlPanel.StatusText.IndexOf("direct local access", StringComparison.OrdinalIgnoreCase) < 0,
                "NotConfigured start must not duplicate the path warning in trace control.");
            TestAssert.Equal(1, connection.QueryStateCallCount);
            TestAssert.Equal(0, connection.EnableCallCount);

            TraceControlOperationResult second = await TestWait.WithTimeout(vm.StartTraceAsync(), 2000);
            TestAssert.Equal(TraceControlOperationStatus.Rejected, second.Status);
            TestAssert.Equal(string.Empty, second.Message);
            TestAssert.True(!vm.TraceControlPanel.IsStatusError, "Repeated start must stay neutral.");
            TestAssert.Equal(2, connection.QueryStateCallCount);

            bool accessible = false;
            var missingProbe = new FakeTraceFileProbe((_, _) => accessible
                ? TraceFileProbeResult.Accessible(64)
                : TraceFileProbeResult.Missing("Trace file was not found."));
            var enabledStore = new InMemoryTracePathLocalAccessStore(allowDirectLocalAccess: true);
            var secondConnection = MakeLocalTraceConnection();
            using var failureVm = new MainViewModel(
                new FakeOracleConnector((_, _) => Task.FromResult<IOracleDatabaseConnection>(secondConnection)),
                missingProbe,
                new FakeTraceFileSource(),
                tracePathLocalAccessStore: enabledStore);
            await TestWait.WithTimeout(failureVm.ConnectAsync(SyntheticConnectionData.CreateSettings(), TimeSpan.FromSeconds(2)), 2000);
            await TestWait.WithTimeout(failureVm.LastRefreshTask, 2000);
            failureVm.SessionsPanel.SelectedSession = failureVm.Sessions[0];
            TracePathResolutionResult missingPath = await TestWait.WithTimeout(
                failureVm.SessionsPanel.TracePathPanel.LastResolutionTask,
                2000);
            TestAssert.Equal(TracePathResolutionStatus.Missing, missingPath.Status);

            TraceControlOperationResult pathFailure = await TestWait.WithTimeout(failureVm.StartTraceAsync(), 2000);
            TestAssert.Equal(TraceControlOperationStatus.Rejected, pathFailure.Status);
            TestAssert.True(!string.IsNullOrWhiteSpace(pathFailure.Message), "Other path failures must keep a message.");
            TestAssert.True(failureVm.TraceControlPanel.IsStatusError, "Other path failures must show distinct trace-control feedback.");
            TestAssert.True(
                failureVm.TraceControlPanel.StatusText.IndexOf("not found", StringComparison.OrdinalIgnoreCase) >= 0,
                "Distinct missing-file message must reach trace control.");
        });
    }

    public static void TestStalePathFailureClearsAfterResolutionOrPolicyChange()
    {
        SingleThreadTestContext.Run(async () =>
        {
            bool accessible = false;
            var probe = new FakeTraceFileProbe((_, _) => accessible
                ? TraceFileProbeResult.Accessible(64)
                : TraceFileProbeResult.Missing("Trace file was not found."));
            var store = new InMemoryTracePathLocalAccessStore(allowDirectLocalAccess: true);
            var connection = MakeLocalTraceConnection();
            using var vm = new MainViewModel(
                new FakeOracleConnector((_, _) => Task.FromResult<IOracleDatabaseConnection>(connection)),
                probe,
                new FakeTraceFileSource(),
                tracePathLocalAccessStore: store);

            await TestWait.WithTimeout(vm.ConnectAsync(SyntheticConnectionData.CreateSettings(), TimeSpan.FromSeconds(2)), 2000);
            await TestWait.WithTimeout(vm.LastRefreshTask, 2000);
            vm.SessionsPanel.SelectedSession = vm.Sessions[0];
            await TestWait.WithTimeout(vm.SessionsPanel.TracePathPanel.LastResolutionTask, 2000);

            TestAssert.Equal(TraceControlOperationStatus.Rejected, (await TestWait.WithTimeout(vm.StartTraceAsync(), 2000)).Status);
            TestAssert.True(vm.TraceControlPanel.IsStatusError, "Missing path failure should start as an error warning.");

            accessible = true;
            TracePathResolutionResult retried = await TestWait.WithTimeout(vm.RetrySessionTracePathAsync(), 2000);
            TestAssert.Equal(TracePathResolutionStatus.Resolved, retried.Status);
            TestAssert.True(!vm.TraceControlPanel.IsStatusError, "Path resolution change must clear the stale path failure.");

            accessible = false;
            TestAssert.Equal(TraceControlOperationStatus.Rejected, (await TestWait.WithTimeout(vm.StartTraceAsync(), 2000)).Status);
            TestAssert.True(vm.TraceControlPanel.IsStatusError, "Fresh missing path failure should reappear.");

            TracePathResolutionResult disabled = await TestWait.WithTimeout(
                vm.ApplyTracePathPolicyAsync(TracePathAccessPolicy.Disabled),
                2000);
            TestAssert.Equal(TracePathResolutionStatus.NotConfigured, disabled.Status);
            TestAssert.True(!vm.TraceControlPanel.IsStatusError, "Policy change must clear the stale path failure.");
            TestAssert.Equal(TraceControlPhase.Idle, vm.TraceController.Phase);
        });
    }

    public static void TestInlineCheckboxBindingOnSta()
    {
        WpfStaHost.EnsureApplication();
            SynchronizationContext? previous = SynchronizationContext.Current;
            SynchronizationContext.SetSynchronizationContext(
                new DispatcherSynchronizationContext(Dispatcher.CurrentDispatcher));
            try
            {
                var store = new InMemoryTracePathLocalAccessStore();
                var probe = new FakeTraceFileProbe((_, _) => TraceFileProbeResult.Accessible(2048));
                var connection = MakeLocalTraceConnection();
                using var vm = new MainViewModel(
                    new FakeOracleConnector((_, _) => Task.FromResult<IOracleDatabaseConnection>(connection)),
                    probe,
                    new FakeTraceFileSource(),
                    tracePathLocalAccessStore: store);

                WaitOnDispatcher(vm.ConnectAsync(SyntheticConnectionData.CreateSettings(), TimeSpan.FromSeconds(2)));
                WaitOnDispatcher(vm.LastRefreshTask);
                vm.SessionsPanel.SelectedSession = vm.Sessions[0];
                WaitOnDispatcher(vm.SessionsPanel.TracePathPanel.LastResolutionTask);

                var sessionsView = new SessionsView { DataContext = vm.SessionsPanel };
                CheckBox allowCheck = WpfStaHost.RequireControl<CheckBox>(sessionsView, "AllowDirectLocalAccessCheckBox");
                TextBox pathStatus = WpfStaHost.RequireControl<TextBox>(sessionsView, "TracePathStatusTextBox");
                TextBlock accessWarning = WpfStaHost.RequireControl<TextBlock>(sessionsView, "TracePathAccessWarningTextBlock");
                WpfStaHost.PumpDispatcher();

                BindingExpression? binding = BindingOperations.GetBindingExpression(allowCheck, ToggleButton.IsCheckedProperty);
                TestAssert.True(binding is not null && binding.Status == BindingStatus.Active,
                    "Inline checkbox must be actively bound.");
                TestAssert.True(allowCheck.IsChecked == false, "Inline checkbox must start off.");
                TestAssert.Equal(Visibility.Collapsed, accessWarning.Visibility);
                TestAssert.True(pathStatus.Text.IndexOf("Direct local access", StringComparison.OrdinalIgnoreCase) >= 0,
                    "Off state should explain how to enable eligible trace paths.");

                allowCheck.IsChecked = true;
                WpfStaHost.PumpDispatcher();
                WaitOnDispatcher(vm.SessionsPanel.TracePathPanel.LastPreferenceChangeTask);
                WpfStaHost.PumpDispatcher();

                TestAssert.True(allowCheck.IsChecked == true, "Checkbox must reflect immediate opt-in.");
                TestAssert.True(store.AllowDirectLocalAccess, "Checkbox binding must persist immediately.");
                TestAssert.Equal(TracePathResolutionStatus.Resolved, vm.SessionsPanel.TracePathPanel.CurrentResult.Status);
                TestAssert.True(pathStatus.Text.IndexOf("Direct", StringComparison.OrdinalIgnoreCase) >= 0,
                    "Status must refresh immediately to direct access.");
                TestAssert.Equal(0, connection.EnableCallCount);
                TestAssert.Equal(0, connection.QueryStateCallCount);
            }
            finally
            {
                SynchronizationContext.SetSynchronizationContext(previous);
            }
    }

    public static void TestDisabledStartShowsNoDuplicateToastOnSta()
    {
        WpfStaHost.EnsureApplication();
            SynchronizationContext? previous = SynchronizationContext.Current;
            SynchronizationContext.SetSynchronizationContext(
                new DispatcherSynchronizationContext(Dispatcher.CurrentDispatcher));
            try
            {
                var store = new InMemoryTracePathLocalAccessStore();
                var probe = new FakeTraceFileProbe((_, _) => TraceFileProbeResult.Accessible(2048));
                var connection = MakeLocalTraceConnection();
                using var vm = new MainViewModel(
                    new FakeOracleConnector((_, _) => Task.FromResult<IOracleDatabaseConnection>(connection)),
                    probe,
                    new FakeTraceFileSource(),
                    tracePathLocalAccessStore: store);

                WaitOnDispatcher(vm.ConnectAsync(SyntheticConnectionData.CreateSettings(), TimeSpan.FromSeconds(2)));
                WaitOnDispatcher(vm.LastRefreshTask);
                vm.SessionsPanel.SelectedSession = vm.Sessions[0];
                WaitOnDispatcher(vm.SessionsPanel.TracePathPanel.LastResolutionTask);

                var window = new MainWindow(vm);
                try
                {
                    window.Measure(new Size(900, 600));
                    window.Arrange(new Rect(0, 0, 900, 600));
                    window.UpdateLayout();
                    WpfStaHost.PumpDispatcher();

                    ToolbarView? toolbar = FindLogicalDescendant<ToolbarView>(window);
                    TestAssert.True(toolbar is not null, "MainWindow must contain the trace toolbar.");
                    Button startButton = WpfStaHost.RequireControl<Button>(toolbar!, "StartTraceButton");
                    Border noticeBanner = WpfStaHost.RequireControl<Border>(window, "NoticeBanner");
                    TextBlock noticeText = WpfStaHost.RequireControl<TextBlock>(window, "NoticeTextBlock");
                    SessionsView? sessionsView = FindLogicalDescendant<SessionsView>(window);
                    TestAssert.True(sessionsView is not null, "MainWindow must contain the sessions view.");
                    TextBox pathStatus = WpfStaHost.RequireControl<TextBox>(sessionsView!, "TracePathStatusTextBox");
                    TextBox controlStatus = WpfStaHost.RequireControl<TextBox>(sessionsView!, "TraceControlStatusTextBox");
                    string originalPathStatus = pathStatus.Text;

                    TestAssert.True(startButton.IsEnabled, "Start must be enabled while disconnected from a trace.");

                    startButton.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                    PumpUntil(
                        () => connection.QueryStateCallCount >= 1 && vm.CanStartTrace,
                        2000,
                        "First disabled start should finish.");
                    WpfStaHost.PumpDispatcher();

                    TestAssert.Equal(Visibility.Collapsed, noticeBanner.Visibility);
                    TestAssert.True(string.IsNullOrWhiteSpace(noticeText.Text), "Disabled start must not show a toast.");
                    TestAssert.True(
                        controlStatus.Text.IndexOf("direct local access", StringComparison.OrdinalIgnoreCase) < 0,
                        "NotConfigured start must not duplicate the path warning in trace control.");
                    TestAssert.Equal(originalPathStatus, pathStatus.Text);

                    startButton.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                    PumpUntil(
                        () => connection.QueryStateCallCount >= 2 && vm.CanStartTrace,
                        2000,
                        "Second disabled start should finish.");
                    WpfStaHost.PumpDispatcher();

                    TestAssert.Equal(Visibility.Collapsed, noticeBanner.Visibility);
                    TestAssert.True(string.IsNullOrWhiteSpace(noticeText.Text), "Repeated start must not show duplicated toasts.");
                    TestAssert.Equal(originalPathStatus, pathStatus.Text);
                    TestAssert.True(
                        controlStatus.Text.IndexOf("direct local access", StringComparison.OrdinalIgnoreCase) < 0,
                        "Repeated start must not accumulate trace-control warnings.");
                    TestAssert.Equal(0, connection.EnableCallCount);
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

    private sealed class FailingSaveStore : ITracePathLocalAccessStore
    {
        public bool AllowDirectLocalAccess { get; private set; }
        public bool FailSave { get; set; } = true;

        public bool TryLoad(out bool allowDirectLocalAccess, out string? warning)
        {
            allowDirectLocalAccess = AllowDirectLocalAccess;
            warning = null;
            return true;
        }

        public bool TrySave(bool allowDirectLocalAccess, out string? warning)
        {
            if (FailSave)
            {
                warning = "Could not save the direct local access setting. This change applies only for this session and may not persist after restart.";
                return false;
            }

            AllowDirectLocalAccess = allowDirectLocalAccess;
            warning = null;
            return true;
        }
    }

    private static T? FindLogicalDescendant<T>(DependencyObject root) where T : DependencyObject
    {
        foreach (object child in LogicalTreeHelper.GetChildren(root))
        {
            if (child is T match)
            {
                return match;
            }

            if (child is DependencyObject dependency)
            {
                T? nested = FindLogicalDescendant<T>(dependency);
                if (nested is not null)
                {
                    return nested;
                }
            }
        }

        return null;
    }

    private static void WaitOnDispatcher(Task task)
    {
        PumpUntil(() => task.IsCompleted, 3000, "Timed out waiting for task on WPF dispatcher.");
        task.GetAwaiter().GetResult();
    }

    private static void PumpUntil(Func<bool> condition, int timeoutMs, string failureMessage)
    {
        DateTime deadline = DateTime.UtcNow.AddMilliseconds(timeoutMs);
        while (!condition())
        {
            if (DateTime.UtcNow >= deadline)
            {
                throw new InvalidOperationException(failureMessage);
            }

            WpfStaHost.PumpDispatcher();
            Thread.Sleep(10);
        }

        WpfStaHost.PumpDispatcher();
    }
}

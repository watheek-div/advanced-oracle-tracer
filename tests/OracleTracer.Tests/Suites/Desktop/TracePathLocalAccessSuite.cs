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
    private static readonly OracleConnectionSettings PrimarySettings = SyntheticConnectionData.CreateSettings();
    private static readonly TracePathConnectionEndpoint PrimaryEndpoint =
        TracePathConnectionEndpoint.FromConnectionSettings(PrimarySettings);

    private static OracleConnectionSettings MakeSettings(
        string host = "db.example.test",
        int port = 1521,
        OracleIdentifierKind kind = OracleIdentifierKind.ServiceName,
        string database = "ORCL",
        string user = "tester") =>
        new(host, port, kind, database, user, "S3cret!Value");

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

    private static SessionRow MakeRow(string traceFile, string server = "Dedicated") =>
        new()
        {
            DatabaseName = "TESTDB",
            InstanceName = "INST1",
            Sid = 42,
            SerialNumber = 1001,
            Server = server,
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
            var store = new InMemoryTracePathAccessStore();
            var probe = new FakeTraceFileProbe((_, _) => TraceFileProbeResult.Accessible(2048));
            var connection = MakeLocalTraceConnection();

            using (var vm = new MainViewModel(
                       new FakeOracleConnector((_, _) => Task.FromResult<IOracleDatabaseConnection>(connection)),
                       probe,
                       new FakeTraceFileSource(),
                       tracePathAccessStore: store))
            {
                await TestWait.WithTimeout(vm.ConnectAsync(PrimarySettings, TimeSpan.FromSeconds(2)), 2000);
                await TestWait.WithTimeout(vm.LastRefreshTask, 2000);
                vm.SessionsPanel.SelectedSession = vm.Sessions[0];
                TracePathResolutionResult initial = await TestWait.WithTimeout(vm.SessionsPanel.TracePathPanel.LastResolutionTask, 2000);

                TestAssert.Equal(TracePathResolutionStatus.NotConfigured, initial.Status);
                TestAssert.Equal(TracePathAccessMode.Unselected, vm.SessionsPanel.TracePathPanel.AccessMode);

                TracePathResolutionResult enabled = await TestWait.WithTimeout(
                    vm.SelectTraceAccessModeAsync(TracePathAccessMode.LocalAccess),
                    2000);

                TestAssert.Equal(TracePathResolutionStatus.Resolved, enabled.Status);
                TestAssert.True(enabled.UsedDirectAccess && enabled.ResolvedPath == LocalTraceFile,
                    "Selecting Local access must immediately recheck and resolve the local Windows path directly.");
                TestAssert.Equal(TracePathAccessMode.LocalAccess, store.GetSettings(PrimaryEndpoint).Mode);
                TestAssert.Equal(0, connection.EnableCallCount);
                TestAssert.Equal(0, connection.QueryStateCallCount);
                TestAssert.Equal(TraceControlPhase.Idle, vm.TraceController.Phase);

                TracePathResolutionResult mappedNoConfig = await TestWait.WithTimeout(
                    vm.SelectTraceAccessModeAsync(TracePathAccessMode.PathMapping),
                    2000);

                TestAssert.Equal(TracePathResolutionStatus.MappingRequired, mappedNoConfig.Status);
                TestAssert.True(!mappedNoConfig.UsedDirectAccess && mappedNoConfig.ResolvedPath is null,
                    "Switching to Path mapping without mappings must clear direct resolution and never fall back locally.");
                TestAssert.Equal(TracePathAccessMode.PathMapping, store.GetSettings(PrimaryEndpoint).Mode);
            }

            using (var restarted = new MainViewModel(
                       new FakeOracleConnector((_, _) => Task.FromResult<IOracleDatabaseConnection>(MakeLocalTraceConnection())),
                       probe,
                       new FakeTraceFileSource(),
                       tracePathAccessStore: store))
            {
                await TestWait.WithTimeout(restarted.ConnectAsync(PrimarySettings, TimeSpan.FromSeconds(2)), 2000);
                TestAssert.Equal(TracePathAccessMode.PathMapping, restarted.SessionsPanel.TracePathPanel.AccessMode);
                TestAssert.Equal(0, restarted.SessionsPanel.TracePathPanel.ConfiguredMappings.Count);
            }
        });
    }

    public static void TestRestartRestoresOptInWithoutPersistingMappings()
    {
        SingleThreadTestContext.Run(async () =>
        {
            string directory = Path.Combine(Path.GetTempPath(), "aot-issue45-desktop-" + Guid.NewGuid().ToString("N"));
            string path = Path.Combine(directory, FileTracePathAccessStore.FileName);
            OracleConnectionSettings mappingEndpointSettings = MakeSettings(database: "MAPDB");
            var mappingEndpoint = TracePathConnectionEndpoint.FromConnectionSettings(mappingEndpointSettings);
            try
            {
                var probe = new FakeTraceFileProbe((_, _) => TraceFileProbeResult.Accessible(2048));
                var mapping = TracePathMapping.Create("/u01/trace", @"Z:\trace");

                using (var first = new MainViewModel(
                           new FakeOracleConnector((_, _) => Task.FromResult<IOracleDatabaseConnection>(MakeLocalTraceConnection())),
                           probe,
                           new FakeTraceFileSource(),
                           tracePathAccessStore: new FileTracePathAccessStore(path)))
                {
                    await TestWait.WithTimeout(first.ConnectAsync(PrimarySettings, TimeSpan.FromSeconds(2)), 2000);
                    await TestWait.WithTimeout(first.SelectTraceAccessModeAsync(TracePathAccessMode.LocalAccess), 2000);
                    await TestWait.WithTimeout(first.DisconnectAsync(), 2000);

                    await TestWait.WithTimeout(first.ConnectAsync(mappingEndpointSettings, TimeSpan.FromSeconds(2)), 2000);
                    await TestWait.WithTimeout(first.ApplyTracePathMappingsAsync(new[] { mapping }), 2000);
                    TestAssert.Equal(TracePathAccessMode.PathMapping, first.SessionsPanel.TracePathPanel.AccessMode);
                    TestAssert.Equal(1, first.SessionsPanel.TracePathPanel.ConfiguredMappings.Count);
                }

                string content = File.ReadAllText(path);
                TestAssert.True(
                    content.IndexOf("S3cret", StringComparison.OrdinalIgnoreCase) < 0 &&
                    content.IndexOf("tester", StringComparison.OrdinalIgnoreCase) < 0 &&
                    content.IndexOf("password", StringComparison.OrdinalIgnoreCase) < 0,
                    "Persisted file must never include usernames or passwords.");

                using var restarted = new MainViewModel(
                    new FakeOracleConnector((_, _) => Task.FromResult<IOracleDatabaseConnection>(MakeLocalTraceConnection())),
                    probe,
                    new FakeTraceFileSource(),
                    tracePathAccessStore: new FileTracePathAccessStore(path));

                // Endpoint A restores LocalAccess with no mappings.
                await TestWait.WithTimeout(restarted.ConnectAsync(PrimarySettings, TimeSpan.FromSeconds(2)), 2000);
                await TestWait.WithTimeout(restarted.LastRefreshTask, 2000);
                TestAssert.Equal(TracePathAccessMode.LocalAccess, restarted.SessionsPanel.TracePathPanel.AccessMode);
                TestAssert.Equal(0, restarted.SessionsPanel.TracePathPanel.ConfiguredMappings.Count);
                restarted.SessionsPanel.SelectedSession = restarted.Sessions[0];
                TracePathResolutionResult resolvedDirect = await TestWait.WithTimeout(
                    restarted.SessionsPanel.TracePathPanel.LastResolutionTask,
                    2000);
                TestAssert.Equal(TracePathResolutionStatus.Resolved, resolvedDirect.Status);
                TestAssert.True(resolvedDirect.UsedDirectAccess, "Restored LocalAccess must resolve directly.");
                await TestWait.WithTimeout(restarted.DisconnectAsync(), 2000);

                // Endpoint B restores PathMapping with confirmed mappings.
                await TestWait.WithTimeout(restarted.ConnectAsync(mappingEndpointSettings, TimeSpan.FromSeconds(2)), 2000);
                TestAssert.Equal(TracePathAccessMode.PathMapping, restarted.SessionsPanel.TracePathPanel.AccessMode);
                TestAssert.Equal(1, restarted.SessionsPanel.TracePathPanel.ConfiguredMappings.Count);
                TestAssert.Equal("/u01/trace", restarted.SessionsPanel.TracePathPanel.ConfiguredMappings[0].NormalizedServerDirectory);
                TestAssert.Equal(@"Z:\trace", restarted.SessionsPanel.TracePathPanel.ConfiguredMappings[0].NormalizedTargetDirectory);
                TestAssert.True(Equals(mappingEndpoint, restarted.SessionsPanel.TracePathPanel.ActiveEndpoint),
                    "Active endpoint must reflect the connected endpoint.");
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
            var store = new InMemoryTracePathAccessStore(
                PrimaryEndpoint,
                new TracePathEndpointSettings(
                    TracePathAccessMode.PathMapping,
                    new[] { TracePathMapping.Create(@"C:\oracle\diag\db1", @"Z:\mapped") }));
            var probe = new FakeTraceFileProbe((_, _) => TraceFileProbeResult.Accessible(2048));
            var connection = MakeLocalTraceConnection();

            using var vm = new MainViewModel(
                new FakeOracleConnector((_, _) => Task.FromResult<IOracleDatabaseConnection>(connection)),
                probe,
                new FakeTraceFileSource(),
                tracePathAccessStore: store);
            await TestWait.WithTimeout(vm.ConnectAsync(PrimarySettings, TimeSpan.FromSeconds(2)), 2000);
            await TestWait.WithTimeout(vm.LastRefreshTask, 2000);
            vm.SessionsPanel.SelectedSession = vm.Sessions[0];
            TracePathResolutionResult initial = await TestWait.WithTimeout(vm.SessionsPanel.TracePathPanel.LastResolutionTask, 2000);
            TestAssert.Equal(TracePathResolutionStatus.Resolved, initial.Status);
            TestAssert.True(!initial.UsedDirectAccess, "Mapped path must not report direct access.");

            // Canceling draft changes must keep saved confirmed mappings intact.
            var canceledDraft = new TracePathMappingDialogViewModel(vm.SessionsPanel.TracePathPanel.ConfiguredMappings);
            canceledDraft.SelectedMapping = canceledDraft.Mappings[0];
            TestAssert.True(canceledDraft.RemoveSelectedMapping(), "Draft removal should succeed.");
            TestAssert.Equal(1, vm.SessionsPanel.TracePathPanel.ConfiguredMappings.Count);
            TestAssert.Equal(1, store.GetSettings(PrimaryEndpoint).Mappings.Count);

            // Saving removed mapping persists empty mappings and rechecks with no local fallback.
            var confirmedDraft = new TracePathMappingDialogViewModel(vm.SessionsPanel.TracePathPanel.ConfiguredMappings);
            confirmedDraft.SelectedMapping = confirmedDraft.Mappings[0];
            TestAssert.True(confirmedDraft.RemoveSelectedMapping(), "Removing mapping should succeed.");
            TestAssert.True(confirmedDraft.TrySave(null, null, out _), "Saving empty mappings should succeed.");

            TracePathResolutionResult rechecked = await TestWait.WithTimeout(
                vm.ApplyTracePathMappingsAsync(confirmedDraft.ResultMappings),
                2000);
            TestAssert.Equal(0, store.GetSettings(PrimaryEndpoint).Mappings.Count);
            TestAssert.Equal(TracePathResolutionStatus.MappingRequired, rechecked.Status);
            TestAssert.True(!rechecked.UsedDirectAccess, "Empty Path mapping mode must not fall back to local access.");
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
            vm.SetConnectionEndpoint(PrimaryEndpoint);
            await TestWait.WithTimeout(vm.UpdateSelectedSessionAsync(MakeRow(LocalTraceFile)), 2000);

            TracePathResolutionResult enabled = await TestWait.WithTimeout(
                vm.SelectAccessModeAsync(TracePathAccessMode.LocalAccess),
                2000);
            TestAssert.Equal(TracePathResolutionStatus.Resolved, enabled.Status);
            TestAssert.True(enabled.UsedDirectAccess, "Save failure must keep the current-session selection active.");
            TestAssert.Equal(TracePathAccessMode.LocalAccess, vm.AccessMode);
            TestAssert.Equal(TracePathAccessMode.Unselected, store.SavedMode);
            TestAssert.True(vm.HasAccessPreferenceWarning, "Failed save must show a warning.");
            TestAssert.True(vm.AccessPreferenceWarning.IndexOf("may not persist", StringComparison.OrdinalIgnoreCase) >= 0,
                "Save warning must explain the preference may not persist after restart.");

            store.FailSave = false;
            TracePathResolutionResult switched = await TestWait.WithTimeout(
                vm.SelectAccessModeAsync(TracePathAccessMode.PathMapping),
                2000);
            TestAssert.Equal(TracePathResolutionStatus.MappingRequired, switched.Status);
            TestAssert.Equal(TracePathAccessMode.PathMapping, vm.AccessMode);
            TestAssert.Equal(TracePathAccessMode.PathMapping, store.SavedMode);
            TestAssert.True(!vm.HasAccessPreferenceWarning, "Successful save must clear the preference warning.");
        });
    }

    public static void TestCorruptLoadDefaultsOffAndWarnsSafely()
    {
        SingleThreadTestContext.Run(async () =>
        {
            string directory = Path.Combine(Path.GetTempPath(), "aot-issue45-load-" + Guid.NewGuid().ToString("N"));
            string path = Path.Combine(directory, FileTracePathAccessStore.FileName);
            try
            {
                Directory.CreateDirectory(directory);
                const string legacyPayload = "{\"allowDirectLocalAccess\":true}";
                File.WriteAllText(path, legacyPayload);
                var probe = new FakeTraceFileProbe((_, _) => TraceFileProbeResult.Accessible(2048));
                using var vm = new SessionTracePathViewModel(probe, new FileTracePathAccessStore(path));
                vm.SetConnectionEndpoint(PrimaryEndpoint);

                TestAssert.Equal(TracePathAccessMode.Unselected, vm.AccessMode);
                TestAssert.True(vm.HasAccessPreferenceWarning, "Legacy/corrupt load must warn safely.");
                TracePathResolutionResult result = await TestWait.WithTimeout(
                    vm.UpdateSelectedSessionAsync(MakeRow(LocalTraceFile)),
                    2000);
                TestAssert.Equal(TracePathResolutionStatus.NotConfigured, result.Status);
                TestAssert.True(!vm.IsStatusResolved, "Legacy global flag must never grant access.");
                TestAssert.Equal(legacyPayload, File.ReadAllText(path));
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
            var store = new InMemoryTracePathAccessStore(
                PrimaryEndpoint,
                new TracePathEndpointSettings(TracePathAccessMode.LocalAccess));
            using var vm = new SessionTracePathViewModel(probe, store);
            vm.SetConnectionEndpoint(PrimaryEndpoint);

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
            TestAssert.Equal(TracePathAccessMode.LocalAccess, store.GetSettings(PrimaryEndpoint).Mode);
        });
    }

    public static void TestDefaultConstructorsUseIsolatedInMemoryStore()
    {
        SingleThreadTestContext.Run(async () =>
        {
            var probe = new FakeTraceFileProbe((_, _) => TraceFileProbeResult.Accessible(16));
            using (var first = new SessionTracePathViewModel(probe))
            {
                first.SetConnectionEndpoint(PrimaryEndpoint);
                await TestWait.WithTimeout(first.SelectAccessModeAsync(TracePathAccessMode.LocalAccess), 2000);
            }

            using (var second = new SessionTracePathViewModel(probe))
            {
                second.SetConnectionEndpoint(PrimaryEndpoint);
                TestAssert.Equal(TracePathAccessMode.Unselected, second.AccessMode);
            }

            var connector = new FakeOracleConnector((_, _) =>
                Task.FromResult<IOracleDatabaseConnection>(MakeLocalTraceConnection()));
            using (var firstMain = new MainViewModel(connector, probe, new FakeTraceFileSource()))
            {
                await TestWait.WithTimeout(firstMain.ConnectAsync(PrimarySettings, TimeSpan.FromSeconds(2)), 2000);
                await TestWait.WithTimeout(firstMain.SelectTraceAccessModeAsync(TracePathAccessMode.LocalAccess), 2000);
            }

            using var secondMain = new MainViewModel(connector, probe, new FakeTraceFileSource());
            await TestWait.WithTimeout(secondMain.ConnectAsync(PrimarySettings, TimeSpan.FromSeconds(2)), 2000);
            TestAssert.Equal(TracePathAccessMode.Unselected, secondMain.SessionsPanel.TracePathPanel.AccessMode);
        });
    }

    public static void TestEndpointIsolationAndModeSwitchClearsStaleResolution()
    {
        SingleThreadTestContext.Run(async () =>
        {
            var store = new InMemoryTracePathAccessStore();
            using var slowStarted = new ManualResetEventSlim(false);
            using var releaseSlow = new ManualResetEventSlim(false);
            var probe = new FakeTraceFileProbe((path, _) =>
            {
                if (path.IndexOf("slow", StringComparison.OrdinalIgnoreCase) >= 0)
                {
                    slowStarted.Set();
                    releaseSlow.Wait(5000);
                    return TraceFileProbeResult.Accessible(9999);
                }

                return TraceFileProbeResult.Accessible(128);
            });

            OracleConnectionSettings sidEndpoint = MakeSettings(kind: OracleIdentifierKind.Sid);
            OracleConnectionSettings portEndpoint = MakeSettings(port: 1522);
            OracleConnectionSettings hostEndpoint = MakeSettings(host: "db2.example.test");
            OracleConnectionSettings dbEndpoint = MakeSettings(database: "PDB2");

            using var vm = new MainViewModel(
                new FakeOracleConnector((_, _) => Task.FromResult<IOracleDatabaseConnection>(
                    MakeLocalTraceConnection(traceFile: @"C:\oracle\diag\slow\ora_42.trc"))),
                probe,
                new FakeTraceFileSource(),
                tracePathAccessStore: store);

            // Connect to PrimaryEndpoint, choose LocalAccess, start slow probe, then switch mode to PathMapping.
            await TestWait.WithTimeout(vm.ConnectAsync(PrimarySettings, TimeSpan.FromSeconds(2)), 2000);
            await TestWait.WithTimeout(vm.LastRefreshTask, 2000);
            vm.SessionsPanel.SelectedSession = vm.Sessions[0];
            Task<TracePathResolutionResult> slowTask = vm.SelectTraceAccessModeAsync(TracePathAccessMode.LocalAccess);
            TestAssert.True(slowStarted.Wait(2000), "Slow local probe should start.");

            TracePathResolutionResult switched = await TestWait.WithTimeout(
                vm.SelectTraceAccessModeAsync(TracePathAccessMode.PathMapping),
                2000);
            TestAssert.Equal(TracePathResolutionStatus.MappingRequired, switched.Status);
            TestAssert.True(!vm.SessionsPanel.TracePathPanel.IsStatusResolved, "Stale resolution must be cleared immediately on mode switch.");

            releaseSlow.Set();
            TracePathResolutionResult canceled = await TestWait.WithTimeout(slowTask, 2000);
            TestAssert.Equal(TracePathResolutionStatus.Canceled, canceled.Status);
            TestAssert.Equal(TracePathResolutionStatus.MappingRequired, vm.SessionsPanel.TracePathPanel.CurrentResult.Status);
            TestAssert.Equal(TracePathAccessMode.PathMapping, vm.SessionsPanel.TracePathPanel.AccessMode);

            // Disconnecting clears mode/mappings/resolution and each distinct endpoint starts Unselected.
            await TestWait.WithTimeout(vm.DisconnectAsync(), 2000);
            TestAssert.Equal(TracePathAccessMode.Unselected, vm.SessionsPanel.TracePathPanel.AccessMode);
            TestAssert.Equal(TracePathResolutionStatus.NoSessionSelected, vm.SessionsPanel.TracePathPanel.CurrentResult.Status);

            foreach (OracleConnectionSettings other in new[] { sidEndpoint, portEndpoint, hostEndpoint, dbEndpoint })
            {
                await TestWait.WithTimeout(vm.ConnectAsync(other, TimeSpan.FromSeconds(2)), 2000);
                TestAssert.Equal(TracePathAccessMode.Unselected, vm.SessionsPanel.TracePathPanel.AccessMode);
                TestAssert.Equal(0, vm.SessionsPanel.TracePathPanel.ConfiguredMappings.Count);
                TestAssert.Equal(TracePathResolutionStatus.NoSessionSelected, vm.SessionsPanel.TracePathPanel.CurrentResult.Status);
                await TestWait.WithTimeout(vm.DisconnectAsync(), 2000);
            }
        });
    }

    public static void TestNonEligiblePathsRequireMappingAndNeverEnableDirectly()
    {
        const string linuxTraceFile = "/u01/oracle/diag/trace/ora_42.trc";
        const string uncTraceFile = @"\\untrusted.example.test\diag\trace\ora_42.trc";
        const string forwardUncTraceFile = "//untrusted.example.test/diag/trace/ora_42.trc";
        const string adminShareTraceFile = @"\\server.example.test\C$\diag\ora_42.trc";

        SingleThreadTestContext.Run(async () =>
        {
            var probe = new FakeTraceFileProbe((_, _) => TraceFileProbeResult.Accessible(2048));
            var store = new InMemoryTracePathAccessStore();

            // Dedicated Linux path: never suggests Local access.
            FakeOracleConnection linuxConnection = MakeLocalTraceConnection(traceFile: linuxTraceFile);
            using (var vm = new MainViewModel(
                       new FakeOracleConnector((_, _) => Task.FromResult<IOracleDatabaseConnection>(linuxConnection)),
                       probe,
                       new FakeTraceFileSource(),
                       tracePathAccessStore: store))
            {
                await TestWait.WithTimeout(vm.ConnectAsync(PrimarySettings, TimeSpan.FromSeconds(2)), 2000);
                await TestWait.WithTimeout(vm.LastRefreshTask, 2000);
                vm.SessionsPanel.SelectedSession = vm.Sessions[0];
                TracePathResolutionResult linuxOff = await TestWait.WithTimeout(vm.SessionsPanel.TracePathPanel.LastResolutionTask, 2000);

                TestAssert.Equal(TracePathResolutionStatus.MappingRequired, linuxOff.Status);
                TestAssert.True(
                    vm.SessionsPanel.TracePathPanel.StatusText.IndexOf("mapping", StringComparison.OrdinalIgnoreCase) >= 0 &&
                    vm.SessionsPanel.TracePathPanel.StatusText.IndexOf("Local access", StringComparison.OrdinalIgnoreCase) < 0,
                    "Linux status must require Path mapping and never offer Local access.");
                TestAssert.Equal(0, probe.CallCount);

                TraceControlOperationResult linuxStartOff = await TestWait.WithTimeout(vm.StartTraceAsync(), 2000);
                TestAssert.Equal(TraceControlOperationStatus.Rejected, linuxStartOff.Status);
                TestAssert.Equal(0, linuxConnection.EnableCallCount);

                TracePathResolutionResult linuxLocal = await TestWait.WithTimeout(
                    vm.SelectTraceAccessModeAsync(TracePathAccessMode.LocalAccess),
                    2000);
                TestAssert.Equal(TracePathResolutionStatus.MappingRequired, linuxLocal.Status);
                TestAssert.Equal(0, probe.CallCount);

                TracePathResolutionResult linuxUnmatched = await TestWait.WithTimeout(
                    vm.ApplyTracePathMappingsAsync(new[] { TracePathMapping.Create("/u02/other", @"Z:\other") }),
                    2000);
                TestAssert.Equal(TracePathResolutionStatus.MappingRequired, linuxUnmatched.Status);
                TestAssert.True(
                    linuxUnmatched.Message.IndexOf("No configured mapping matched", StringComparison.OrdinalIgnoreCase) >= 0,
                    "Unmatched Linux path must report no matching mapping.");
                TestAssert.Equal(0, probe.CallCount);
            }

            // Dedicated UNC path: never probed automatically.
            FakeOracleConnection uncConnection = MakeLocalTraceConnection(traceFile: uncTraceFile);
            using (var vm = new MainViewModel(
                       new FakeOracleConnector((_, _) => Task.FromResult<IOracleDatabaseConnection>(uncConnection)),
                       probe,
                       new FakeTraceFileSource(),
                       tracePathAccessStore: new InMemoryTracePathAccessStore()))
            {
                await TestWait.WithTimeout(vm.ConnectAsync(PrimarySettings, TimeSpan.FromSeconds(2)), 2000);
                await TestWait.WithTimeout(vm.LastRefreshTask, 2000);
                vm.SessionsPanel.SelectedSession = vm.Sessions[0];
                TracePathResolutionResult uncOff = await TestWait.WithTimeout(vm.SessionsPanel.TracePathPanel.LastResolutionTask, 2000);

                TestAssert.Equal(TracePathResolutionStatus.UntrustedUncRejected, uncOff.Status);
                TestAssert.Equal(0, probe.CallCount);

                TracePathResolutionResult uncLocal = await TestWait.WithTimeout(
                    vm.SelectTraceAccessModeAsync(TracePathAccessMode.LocalAccess),
                    2000);
                TestAssert.Equal(TracePathResolutionStatus.UntrustedUncRejected, uncLocal.Status);
                TestAssert.Equal(0, probe.CallCount);

                TraceControlOperationResult uncStart = await TestWait.WithTimeout(vm.StartTraceAsync(), 2000);
                TestAssert.Equal(TraceControlOperationStatus.Rejected, uncStart.Status);
                TestAssert.Equal(0, uncConnection.EnableCallCount);
                TestAssert.Equal(0, probe.CallCount);
            }

            using (var pathVm = new SessionTracePathViewModel(probe, new InMemoryTracePathAccessStore()))
            {
                pathVm.SetConnectionEndpoint(PrimaryEndpoint);
                TestAssert.Equal(
                    TracePathResolutionStatus.UntrustedUncRejected,
                    (await TestWait.WithTimeout(pathVm.UpdateSelectedSessionAsync(MakeRow(forwardUncTraceFile)), 2000)).Status);
                TestAssert.Equal(
                    TracePathResolutionStatus.InvalidSourcePath,
                    (await TestWait.WithTimeout(pathVm.UpdateSelectedSessionAsync(MakeRow(adminShareTraceFile)), 2000)).Status);

                TestAssert.Equal(
                    TracePathResolutionStatus.NonDedicatedSession,
                    (await TestWait.WithTimeout(pathVm.UpdateSelectedSessionAsync(MakeRow(LocalTraceFile, "Shared")), 2000)).Status);
                TestAssert.Equal(
                    TracePathResolutionStatus.NonDedicatedSession,
                    (await TestWait.WithTimeout(pathVm.SelectAccessModeAsync(TracePathAccessMode.LocalAccess), 2000)).Status);

                await TestWait.WithTimeout(pathVm.SelectAccessModeAsync(TracePathAccessMode.Unselected), 2000);
                TracePathResolutionResult localUnselected = await TestWait.WithTimeout(
                    pathVm.UpdateSelectedSessionAsync(MakeRow(LocalTraceFile)),
                    2000);
                TestAssert.Equal(TracePathResolutionStatus.NotConfigured, localUnselected.Status);
                TestAssert.True(
                    pathVm.StatusText.IndexOf("Local access", StringComparison.OrdinalIgnoreCase) >= 0 &&
                    pathVm.StatusText.IndexOf("Path mapping", StringComparison.OrdinalIgnoreCase) >= 0,
                    "Eligible dedicated local Windows path should explain both Trace access choices.");
                TestAssert.Equal(0, probe.CallCount);
            }
        });
    }

    public static void TestDisabledStartSuppressionAndDistinctPathFailure()
    {
        SingleThreadTestContext.Run(async () =>
        {
            var store = new InMemoryTracePathAccessStore();
            var probe = new FakeTraceFileProbe((_, _) => TraceFileProbeResult.Accessible(2048));
            var connection = MakeLocalTraceConnection();
            using var vm = new MainViewModel(
                new FakeOracleConnector((_, _) => Task.FromResult<IOracleDatabaseConnection>(connection)),
                probe,
                new FakeTraceFileSource(),
                tracePathAccessStore: store);

            await TestWait.WithTimeout(vm.ConnectAsync(PrimarySettings, TimeSpan.FromSeconds(2)), 2000);
            await TestWait.WithTimeout(vm.LastRefreshTask, 2000);
            vm.SessionsPanel.SelectedSession = vm.Sessions[0];
            TracePathResolutionResult initial = await TestWait.WithTimeout(vm.SessionsPanel.TracePathPanel.LastResolutionTask, 2000);
            TestAssert.Equal(TracePathResolutionStatus.NotConfigured, initial.Status);

            TraceControlOperationResult first = await TestWait.WithTimeout(vm.StartTraceAsync(), 2000);
            TestAssert.Equal(TraceControlOperationStatus.Rejected, first.Status);
            TestAssert.Equal(string.Empty, first.Message);
            TestAssert.Equal(TraceControlPhase.Idle, first.Phase);
            TestAssert.True(!vm.TraceControlPanel.IsStatusError, "NotConfigured start must not show a trace-control error.");
            TestAssert.Equal(1, connection.QueryStateCallCount);
            TestAssert.Equal(0, connection.EnableCallCount);

            TraceControlOperationResult second = await TestWait.WithTimeout(vm.StartTraceAsync(), 2000);
            TestAssert.Equal(TraceControlOperationStatus.Rejected, second.Status);
            TestAssert.Equal(string.Empty, second.Message);
            TestAssert.True(!vm.TraceControlPanel.IsStatusError, "Repeated start must stay neutral.");
            TestAssert.Equal(2, connection.QueryStateCallCount);

            var missingProbe = new FakeTraceFileProbe((_, _) => TraceFileProbeResult.Missing("Trace file was not found."));
            var enabledStore = new InMemoryTracePathAccessStore(
                PrimaryEndpoint,
                new TracePathEndpointSettings(TracePathAccessMode.LocalAccess));
            var secondConnection = MakeLocalTraceConnection();
            using var failureVm = new MainViewModel(
                new FakeOracleConnector((_, _) => Task.FromResult<IOracleDatabaseConnection>(secondConnection)),
                missingProbe,
                new FakeTraceFileSource(),
                tracePathAccessStore: enabledStore);
            await TestWait.WithTimeout(failureVm.ConnectAsync(PrimarySettings, TimeSpan.FromSeconds(2)), 2000);
            await TestWait.WithTimeout(failureVm.LastRefreshTask, 2000);
            failureVm.SessionsPanel.SelectedSession = failureVm.Sessions[0];
            TestAssert.Equal(
                TracePathResolutionStatus.Missing,
                (await TestWait.WithTimeout(failureVm.SessionsPanel.TracePathPanel.LastResolutionTask, 2000)).Status);

            TraceControlOperationResult pathFailure = await TestWait.WithTimeout(failureVm.StartTraceAsync(), 2000);
            TestAssert.Equal(TraceControlOperationStatus.Rejected, pathFailure.Status);
            TestAssert.True(failureVm.TraceControlPanel.IsStatusError, "Distinct path failure must show trace-control error.");
            TestAssert.True(failureVm.TraceControlPanel.StatusText.IndexOf("not found", StringComparison.OrdinalIgnoreCase) >= 0,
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
            var store = new InMemoryTracePathAccessStore(
                PrimaryEndpoint,
                new TracePathEndpointSettings(TracePathAccessMode.LocalAccess));
            var connection = MakeLocalTraceConnection();
            using var vm = new MainViewModel(
                new FakeOracleConnector((_, _) => Task.FromResult<IOracleDatabaseConnection>(connection)),
                probe,
                new FakeTraceFileSource(),
                tracePathAccessStore: store);

            await TestWait.WithTimeout(vm.ConnectAsync(PrimarySettings, TimeSpan.FromSeconds(2)), 2000);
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

            TracePathResolutionResult switched = await TestWait.WithTimeout(
                vm.SelectTraceAccessModeAsync(TracePathAccessMode.PathMapping),
                2000);
            TestAssert.Equal(TracePathResolutionStatus.MappingRequired, switched.Status);
            TestAssert.True(!vm.TraceControlPanel.IsStatusError, "Mode change must clear the stale path failure.");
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
            var store = new InMemoryTracePathAccessStore();
            var probe = new FakeTraceFileProbe((_, _) => TraceFileProbeResult.Accessible(2048));
            var connection = MakeLocalTraceConnection();
            using var vm = new MainViewModel(
                new FakeOracleConnector((_, _) => Task.FromResult<IOracleDatabaseConnection>(connection)),
                probe,
                new FakeTraceFileSource(),
                tracePathAccessStore: store);

            var sessionsView = new SessionsView { DataContext = vm.SessionsPanel };
            ComboBox accessCombo = WpfStaHost.RequireControl<ComboBox>(sessionsView, "TraceAccessComboBox");
            TextBlock placeholder = WpfStaHost.RequireControl<TextBlock>(sessionsView, "TraceAccessPlaceholderTextBlock");
            Button configureButton = WpfStaHost.RequireControl<Button>(sessionsView, "ConfigureTraceAccessButton");
            TextBox pathStatus = WpfStaHost.RequireControl<TextBox>(sessionsView, "TracePathStatusTextBox");
            TextBlock accessWarning = WpfStaHost.RequireControl<TextBlock>(sessionsView, "TracePathAccessWarningTextBlock");
            WpfStaHost.PumpDispatcher();

            TestAssert.True(sessionsView.FindName("AllowDirectLocalAccessCheckBox") is null, "Legacy checkbox must be removed.");
            TestAssert.True(sessionsView.FindName("PathMappingButton") is null, "Legacy Path mapping button must be removed.");
            TestAssert.True(!accessCombo.IsEnabled, "Selector must be disabled while disconnected.");
            TestAssert.Equal(Visibility.Visible, placeholder.Visibility);
            TestAssert.Equal(Visibility.Collapsed, configureButton.Visibility);

            WaitOnDispatcher(vm.ConnectAsync(PrimarySettings, TimeSpan.FromSeconds(2)));
            WaitOnDispatcher(vm.LastRefreshTask);
            vm.SessionsPanel.SelectedSession = vm.Sessions[0];
            WaitOnDispatcher(vm.SessionsPanel.TracePathPanel.LastResolutionTask);
            WpfStaHost.PumpDispatcher();

            BindingExpression? binding = BindingOperations.GetBindingExpression(accessCombo, Selector.SelectedItemProperty);
            TestAssert.True(binding is not null && binding.Status == BindingStatus.Active,
                "Trace access ComboBox must be actively bound.");
            TestAssert.True(accessCombo.IsEnabled, "Selector must enable after connecting.");
            TestAssert.True(accessCombo.SelectedItem is null, "New endpoint must start unselected.");
            TestAssert.Equal(Visibility.Visible, placeholder.Visibility);
            TestAssert.Equal(Visibility.Collapsed, configureButton.Visibility);
            TestAssert.Equal(Visibility.Collapsed, accessWarning.Visibility);
            TestAssert.True(
                pathStatus.Text.IndexOf("Local access", StringComparison.OrdinalIgnoreCase) >= 0 &&
                pathStatus.Text.IndexOf("Path mapping", StringComparison.OrdinalIgnoreCase) >= 0,
                "Unselected state should explain both access choices.");

            // Select Local access -> hides Configure, persists, and resolves immediately.
            accessCombo.SelectedIndex = 0;
            WpfStaHost.PumpDispatcher();
            WaitOnDispatcher(vm.SessionsPanel.TracePathPanel.LastPreferenceChangeTask);
            WpfStaHost.PumpDispatcher();

            TestAssert.Equal(TracePathAccessMode.LocalAccess, store.GetSettings(PrimaryEndpoint).Mode);
            TestAssert.Equal(Visibility.Collapsed, placeholder.Visibility);
            TestAssert.Equal(Visibility.Collapsed, configureButton.Visibility);
            TestAssert.Equal(TracePathResolutionStatus.Resolved, vm.SessionsPanel.TracePathPanel.CurrentResult.Status);
            TestAssert.True(pathStatus.Text.IndexOf("Direct", StringComparison.OrdinalIgnoreCase) >= 0,
                "Status must refresh immediately to direct access.");

            // Select Path mapping -> shows Configure beside the selector and clears stale direct resolution.
            accessCombo.SelectedIndex = 1;
            WpfStaHost.PumpDispatcher();
            WaitOnDispatcher(vm.SessionsPanel.TracePathPanel.LastPreferenceChangeTask);
            WpfStaHost.PumpDispatcher();

            TestAssert.Equal(TracePathAccessMode.PathMapping, store.GetSettings(PrimaryEndpoint).Mode);
            TestAssert.Equal(Visibility.Collapsed, placeholder.Visibility);
            TestAssert.Equal(Visibility.Visible, configureButton.Visibility);
            TestAssert.Equal(TracePathResolutionStatus.MappingRequired, vm.SessionsPanel.TracePathPanel.CurrentResult.Status);
            TestAssert.Equal(0, connection.EnableCallCount);
            TestAssert.Equal(0, connection.QueryStateCallCount);

            // Minimum-size MainWindow layout check.
            var window = new MainWindow(vm);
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

    public static void TestDisabledStartShowsNoDuplicateToastOnSta()
    {
        WpfStaHost.EnsureApplication();
        SynchronizationContext? previous = SynchronizationContext.Current;
        SynchronizationContext.SetSynchronizationContext(
            new DispatcherSynchronizationContext(Dispatcher.CurrentDispatcher));
        try
        {
            var store = new InMemoryTracePathAccessStore();
            var probe = new FakeTraceFileProbe((_, _) => TraceFileProbeResult.Accessible(2048));
            var connection = MakeLocalTraceConnection();
            using var vm = new MainViewModel(
                new FakeOracleConnector((_, _) => Task.FromResult<IOracleDatabaseConnection>(connection)),
                probe,
                new FakeTraceFileSource(),
                tracePathAccessStore: store);

            WaitOnDispatcher(vm.ConnectAsync(PrimarySettings, TimeSpan.FromSeconds(2)));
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

                TestAssert.True(startButton.IsEnabled, "Start must be enabled while idle with a dedicated session.");

                startButton.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                PumpUntil(
                    () => connection.QueryStateCallCount >= 1 && vm.CanStartTrace,
                    2000,
                    "First unselected start should finish.");
                WpfStaHost.PumpDispatcher();

                TestAssert.Equal(Visibility.Collapsed, noticeBanner.Visibility);
                TestAssert.True(string.IsNullOrWhiteSpace(noticeText.Text), "Unselected start must not show a toast.");
                TestAssert.True(
                    controlStatus.Text.IndexOf("Local access", StringComparison.OrdinalIgnoreCase) < 0,
                    "NotConfigured start must not duplicate the path warning in trace control.");
                TestAssert.Equal(originalPathStatus, pathStatus.Text);

                startButton.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                PumpUntil(
                    () => connection.QueryStateCallCount >= 2 && vm.CanStartTrace,
                    2000,
                    "Second unselected start should finish.");
                WpfStaHost.PumpDispatcher();

                TestAssert.Equal(Visibility.Collapsed, noticeBanner.Visibility);
                TestAssert.True(string.IsNullOrWhiteSpace(noticeText.Text), "Repeated start must not show duplicated toasts.");
                TestAssert.Equal(originalPathStatus, pathStatus.Text);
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

    private sealed class FailingSaveStore : ITracePathAccessStore
    {
        public TracePathAccessMode SavedMode { get; private set; } = TracePathAccessMode.Unselected;
        public bool FailSave { get; set; } = true;

        public bool TryLoad(
            TracePathConnectionEndpoint endpoint,
            out TracePathEndpointSettings settings,
            out string? warning)
        {
            settings = new TracePathEndpointSettings(SavedMode);
            warning = null;
            return true;
        }

        public bool TrySave(
            TracePathConnectionEndpoint endpoint,
            TracePathEndpointSettings settings,
            out string? warning)
        {
            if (FailSave)
            {
                warning = "Could not save trace access settings for this connection. This change applies only for this session and may not persist after restart.";
                return false;
            }

            SavedMode = settings.Mode;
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

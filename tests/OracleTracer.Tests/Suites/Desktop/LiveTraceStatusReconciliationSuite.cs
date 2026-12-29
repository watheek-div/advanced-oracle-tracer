using System;
using System.Collections.Generic;
using System.IO;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Threading;
using OracleTracer.Connection;
using OracleTracer.Features.Sessions;
using OracleTracer.Features.TracePaths;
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

internal static class LiveTraceStatusReconciliationSuite
{
    private const string LocalTracePath = @"C:\synthetic\diag\inst1_ora_42.trc";
    private const string SecondLocalTracePath = @"C:\synthetic\diag\inst1_ora_77.trc";
    private static readonly DatabaseIdentity TestIdentity = new("TESTDB", "INST1");
    private static readonly OracleConnectionSettings TestSettings = SyntheticConnectionData.CreateSettings();
    private static readonly TracePathConnectionEndpoint TestEndpoint =
        TracePathConnectionEndpoint.FromConnectionSettings(TestSettings);
    private static readonly Encoding Utf8NoBom =
        new UTF8Encoding(encoderShouldEmitUTF8Identifier: false, throwOnInvalidBytes: false);

    private static OracleSessionInfo MakeSession(
        int sid = 42,
        int serial = 1001,
        string status = "ACTIVE",
        string sqlTrace = "DISABLED",
        string? traceFile = LocalTracePath,
        string server = "DEDICATED") =>
        new(sid, serial, "APP_USER", "ws-1", "app.exe", status, "sql42", sqlTrace, traceFile, server);

    private static OracleSessionStateRow MakeStateRow(
        int sid = 42,
        int serial = 1001,
        string status = "ACTIVE",
        string sqlTrace = "DISABLED",
        string? traceFile = LocalTracePath,
        string server = "DEDICATED") =>
        new(sid, serial, "USER", server, "APP_USER", "ws-1", "app.exe", status, "sql42", sqlTrace, traceFile);

    private static SessionServerSnapshot MakeSnapshot(params OracleSessionStateRow[] rows) =>
        new(TestIdentity, rows);

    public static void TestInitiallyMissingFileReconcilesOnBytesWithoutRetryOrPerEventProbesOnSta()
    {
        WpfStaHost.EnsureApplication();
        SynchronizationContext? previous = SynchronizationContext.Current;
        SynchronizationContext.SetSynchronizationContext(
            new DispatcherSynchronizationContext(Dispatcher.CurrentDispatcher));
        try
        {
            RunInitiallyMissingFileReconciliationSta();
        }
        finally
        {
            SynchronizationContext.SetSynchronizationContext(previous);
        }
    }

    private static void RunInitiallyMissingFileReconciliationSta()
    {
        bool fileExists = false;
        byte[] currentBytes = Array.Empty<byte>();
        var fileIdentity = new TraceFileIdentity(7, 4201);
        bool serverTraceEnabled = false;

        var probe = new FakeTraceFileProbe((_, _) =>
            fileExists
                ? TraceFileProbeResult.Accessible(currentBytes.Length)
                : TraceFileProbeResult.NotYetCreated("Trace file does not exist yet."));
        var source = new FakeTraceFileSource();
        source.SetOpenHandler((_, _) =>
            fileExists
                ? TraceFileOpenResult.Opened(source.CreateHandle(currentBytes, fileIdentity))
                : TraceFileOpenResult.FileNotYetCreated());
        var connection = new FakeOracleConnection(
            TestIdentity,
            _ => Task.FromResult<IReadOnlyList<OracleSessionInfo>>(new[]
            {
                MakeSession(42, 1001, sqlTrace: serverTraceEnabled ? "ENABLED" : "DISABLED", traceFile: LocalTracePath),
                MakeSession(77, 2002, sqlTrace: "DISABLED", traceFile: SecondLocalTracePath)
            }),
            (sid, _) => Task.FromResult(MakeSnapshot(
                MakeStateRow(
                    sid,
                    sid == 42 ? 1001 : 2002,
                    sqlTrace: sid == 42 && serverTraceEnabled ? "ENABLED" : "DISABLED",
                    traceFile: sid == 42 ? LocalTracePath : SecondLocalTracePath))),
            (_, _, _, _, _) => { serverTraceEnabled = true; return Task.CompletedTask; },
            (_, _, _) => { serverTraceEnabled = false; return Task.CompletedTask; });

        var pollGate = new AsyncManualResetGate();
        var store = new InMemoryTracePathAccessStore(
            TestEndpoint,
            new TracePathEndpointSettings(TracePathAccessMode.LocalAccess));

        using var vm = new MainViewModel(
            new FakeOracleConnector((_, _) => Task.FromResult<IOracleDatabaseConnection>(connection)),
            probe,
            source,
            livePollDelayAsync: (_, ct) => pollGate.WaitNextAsync(ct),
            livePollInterval: TimeSpan.FromMilliseconds(5),
            tracePathAccessStore: store);

        var window = new MainWindow(vm);
        try
        {
            window.Measure(new Size(1000, 680));
            window.Arrange(new Rect(0, 0, 1000, 680));
            window.UpdateLayout();
            WpfStaHost.PumpDispatcher();

            SessionsView? sessionsView = FindLogicalDescendant<SessionsView>(window);
            TestAssert.True(sessionsView is not null, "MainWindow must contain SessionsView.");
            DataGrid grid = WpfStaHost.RequireControl<DataGrid>(sessionsView!, "SessionsDataGrid");
            TextBox pathStatusBox = WpfStaHost.RequireControl<TextBox>(sessionsView!, "TracePathStatusTextBox");
            Border noticeBanner = WpfStaHost.RequireControl<Border>(window, "NoticeBanner");
            TestAssert.Equal(10, grid.Columns.Count);

            WaitOnDispatcher(vm.ConnectAsync(TestSettings, TimeSpan.FromSeconds(2)));
            WaitOnDispatcher(vm.LastRefreshTask);
            vm.SessionsPanel.SelectedSession = vm.Sessions[0];
            WaitOnDispatcher(vm.SessionsPanel.TracePathPanel.LastResolutionTask);
            WpfStaHost.PumpDispatcher();

            TestAssert.Equal(TracePathResolutionStatus.NotYetCreated, vm.SessionsPanel.TracePathPanel.CurrentResult.Status);
            TestAssert.True(pathStatusBox.Text.IndexOf("does not exist", StringComparison.OrdinalIgnoreCase) >= 0,
                "Initial Trace path status should report file missing.");
            TestAssert.Equal("Disabled", vm.Sessions[0].SqlTrace);
            TestAssert.Equal("Disabled", vm.Sessions[1].SqlTrace);

            // Start tracing while file is still absent -> SQL trace updates to Enabled, Trace path stays NotYetCreated.
            TraceControlOperationResult started = WaitOnDispatcher(vm.StartTraceAsync());
            WpfStaHost.PumpDispatcher();
            TestAssert.Equal(TraceControlOperationStatus.Started, started.Status);
            TestAssert.Equal(LiveTraceStreamStatus.WaitingForFile, vm.LiveStreamSnapshot!.Status);
            TestAssert.Equal(TracePathResolutionStatus.NotYetCreated, vm.SessionsPanel.TracePathPanel.CurrentResult.Status);
            TestAssert.Equal("Enabled", vm.Sessions[0].SqlTrace);
            TestAssert.Equal("Disabled", vm.Sessions[1].SqlTrace);
            TestAssert.Equal(Visibility.Collapsed, noticeBanner.Visibility);

            int probeCountAfterStart = probe.CallCount;

            // Create file with a complete SQL record and release one poll tick.
            string firstChunk = "EXEC #1:c=1,e=10,r=1\r\n";
            currentBytes = Utf8NoBom.GetBytes(firstChunk);
            fileExists = true;
            pollGate.ReleaseOne();
            PumpUntil(
                () => vm.TraceEvents.Count == 1 && vm.LiveStreamSnapshot?.Status == LiveTraceStreamStatus.Reading,
                2000,
                "Expected Reading state and first live event.");
            WpfStaHost.PumpDispatcher();

            TestAssert.Equal(TracePathResolutionStatus.Resolved, vm.SessionsPanel.TracePathPanel.CurrentResult.Status);
            TestAssert.True(vm.SessionsPanel.TracePathPanel.IsStatusResolved, "Trace path must reconcile to Resolved.");
            TestAssert.True(!vm.SessionsPanel.TracePathPanel.IsStatusPending, "Trace path must clear pending state.");
            TestAssert.True(
                pathStatusBox.Text.IndexOf("Resolved (Direct):", StringComparison.Ordinal) >= 0 &&
                pathStatusBox.Text.IndexOf("does not exist", StringComparison.OrdinalIgnoreCase) < 0,
                "Trace path text must update cleanly without stale missing feedback. Actual: " + pathStatusBox.Text);
            TestAssert.Equal(pathStatusBox.Text, pathStatusBox.ToolTip as string);
            TestAssert.Equal(probeCountAfterStart, probe.CallCount);
            TestAssert.Equal("Enabled", vm.Sessions[0].SqlTrace);
            TestAssert.Equal("Disabled", vm.Sessions[1].SqlTrace);
            TestAssert.Equal(Visibility.Collapsed, noticeBanner.Visibility);

            // Subsequent event batches must not trigger per-event probes.
            currentBytes = Utf8NoBom.GetBytes(firstChunk + "EXEC #2:c=2,e=20,r=2\r\nEXEC #3:c=3,e=30,r=3\r\n");
            pollGate.ReleaseOne();
            PumpUntil(() => vm.TraceEvents.Count == 3, 2000, "Expected 3 live events.");
            WpfStaHost.PumpDispatcher();
            TestAssert.Equal(probeCountAfterStart, probe.CallCount);

            // Clean manual stop updates matching session cell back to Disabled and preserves resolved path and events.
            TraceControlOperationResult stopped = WaitOnDispatcher(vm.StopTraceAsync());
            WpfStaHost.PumpDispatcher();
            TestAssert.Equal(TraceControlOperationStatus.Stopped, stopped.Status);
            TestAssert.Equal("Disabled", vm.Sessions[0].SqlTrace);
            TestAssert.Equal("Disabled", vm.Sessions[1].SqlTrace);
            TestAssert.Equal(TracePathResolutionStatus.Resolved, vm.SessionsPanel.TracePathPanel.CurrentResult.Status);
            TestAssert.Equal(3, vm.TraceEvents.Count);
            TestAssert.True(vm.CanStartTrace, "Start trace should re-enable after confirmed stop.");
        }
        finally
        {
            window.Close();
        }
    }

    public static void TestMissingInitialProbeReconcilesOnAccessAndLaterFileLossAndAccessDeniedStayVisible()
    {
        SingleThreadTestContext.Run(async () =>
        {
            // Subcase A: Initially Missing from probe -> file appears before StartTraceAsync baseline -> reconciles without extra probes.
            {
                bool filePresent = false;
                byte[] bytes = Utf8NoBom.GetBytes("HEADER\r\n");
                bool enabled = false;
                var probe = new FakeTraceFileProbe((_, _) =>
                    filePresent
                        ? TraceFileProbeResult.Accessible(bytes.Length)
                        : TraceFileProbeResult.Missing("Trace file directory was not found."));
                var source = new FakeTraceFileSource();
                source.SetOpenHandler((_, _) =>
                    filePresent
                        ? TraceFileOpenResult.Opened(source.CreateHandle(bytes, new TraceFileIdentity(2, 100)))
                        : TraceFileOpenResult.FileNotYetCreated());
                var conn = new FakeOracleConnection(
                    TestIdentity,
                    _ => Task.FromResult<IReadOnlyList<OracleSessionInfo>>(new[] { MakeSession() }),
                    (_, _) => Task.FromResult(MakeSnapshot(MakeStateRow(sqlTrace: enabled ? "ENABLED" : "DISABLED"))),
                    (_, _, _, _, _) => { enabled = true; return Task.CompletedTask; },
                    (_, _, _) => { enabled = false; return Task.CompletedTask; });

                var store = new InMemoryTracePathAccessStore(
                    TestEndpoint,
                    new TracePathEndpointSettings(TracePathAccessMode.LocalAccess));
                using var vm = new MainViewModel(
                    new FakeOracleConnector((_, _) => Task.FromResult<IOracleDatabaseConnection>(conn)),
                    probe,
                    source,
                    livePollDelayAsync: (_, ct) => new AsyncManualResetGate().WaitNextAsync(ct),
                    tracePathAccessStore: store);

                await TestWait.WithTimeout(vm.ConnectAsync(TestSettings, TimeSpan.FromSeconds(2)), 2000);
                await TestWait.WithTimeout(vm.LastRefreshTask, 2000);
                vm.SessionsPanel.SelectedSession = vm.Sessions[0];
                await TestWait.WithTimeout(vm.SessionsPanel.TracePathPanel.LastResolutionTask, 2000);
                TestAssert.Equal(TracePathResolutionStatus.Missing, vm.SessionsPanel.TracePathPanel.CurrentResult.Status);

                filePresent = true;
                TraceControlOperationResult started = await TestWait.WithTimeout(vm.StartTraceAsync(), 2000);
                TestAssert.Equal(TraceControlOperationStatus.Started, started.Status);
                TestAssert.Equal(TracePathResolutionStatus.Resolved, vm.SessionsPanel.TracePathPanel.CurrentResult.Status);
                TestAssert.Equal("Enabled", vm.Sessions[0].SqlTrace);
                await TestWait.WithTimeout(vm.StopTraceAsync(), 2000);
                TestAssert.Equal("Disabled", vm.Sessions[0].SqlTrace);
            }

            // Subcase B & C: Initially NotYetCreated -> AccessDenied retry stays visible -> recovers to Resolved on bytes -> later file deletion transitions to Missing.
            {
                int mode = 0; // 0=absent, 1=accessDenied, 2=data, 3=deleted
                byte[] bytes = Utf8NoBom.GetBytes("EXEC #1:c=1,e=10,r=1\r\n");
                bool enabled = false;
                var fileIdentity = new TraceFileIdentity(3, 300);
                var probe = new FakeTraceFileProbe((_, _) => TraceFileProbeResult.NotYetCreated());
                var source = new FakeTraceFileSource();
                source.SetOpenHandler((_, _) =>
                {
                    return mode switch
                    {
                        1 => TraceFileOpenResult.AccessDenied("Access denied while opening synthetic trace file."),
                        2 => TraceFileOpenResult.Opened(source.CreateHandle(bytes, fileIdentity)),
                        _ => TraceFileOpenResult.FileNotYetCreated()
                    };
                });
                var conn = new FakeOracleConnection(
                    TestIdentity,
                    _ => Task.FromResult<IReadOnlyList<OracleSessionInfo>>(new[] { MakeSession() }),
                    (_, _) => Task.FromResult(MakeSnapshot(MakeStateRow(sqlTrace: enabled ? "ENABLED" : "DISABLED"))),
                    (_, _, _, _, _) => { enabled = true; return Task.CompletedTask; },
                    (_, _, _) => { enabled = false; return Task.CompletedTask; });

                var pollGate = new AsyncManualResetGate();
                var store = new InMemoryTracePathAccessStore(
                    TestEndpoint,
                    new TracePathEndpointSettings(TracePathAccessMode.LocalAccess));
                using var vm = new MainViewModel(
                    new FakeOracleConnector((_, _) => Task.FromResult<IOracleDatabaseConnection>(conn)),
                    probe,
                    source,
                    livePollDelayAsync: (_, ct) => pollGate.WaitNextAsync(ct),
                    livePollInterval: TimeSpan.FromMilliseconds(5),
                    tracePathAccessStore: store);

                await TestWait.WithTimeout(vm.ConnectAsync(TestSettings, TimeSpan.FromSeconds(2)), 2000);
                await TestWait.WithTimeout(vm.LastRefreshTask, 2000);
                vm.SessionsPanel.SelectedSession = vm.Sessions[0];
                await TestWait.WithTimeout(vm.SessionsPanel.TracePathPanel.LastResolutionTask, 2000);
                await TestWait.WithTimeout(vm.StartTraceAsync(), 2000);
                int probeCountAfterStart = probe.CallCount;

                // AccessDenied surfaces visibly in both live pane and Trace path.
                mode = 1;
                pollGate.ReleaseOne();
                await WaitUntilAsync(
                    () => vm.LiveStreamSnapshot?.Status == LiveTraceStreamStatus.RetryingRead &&
                          vm.SessionsPanel.TracePathPanel.CurrentResult.Status == TracePathResolutionStatus.AccessDenied,
                    2000,
                    "Live AccessDenied must stay visible in Trace path.");
                TestAssert.True(vm.SessionsPanel.TracePathPanel.IsStatusError, "AccessDenied must be an error state.");
                TestAssert.Equal(probeCountAfterStart, probe.CallCount);

                // Recovery with actual bytes reconciles live-originated AccessDenied to Resolved.
                mode = 2;
                pollGate.ReleaseOne();
                await WaitUntilAsync(
                    () => vm.TraceEvents.Count == 1 &&
                          vm.SessionsPanel.TracePathPanel.CurrentResult.Status == TracePathResolutionStatus.Resolved,
                    2000,
                    "Recovery with live bytes should reconcile to Resolved.");
                TestAssert.Equal(probeCountAfterStart, probe.CallCount);

                // Later deletion marks live pane Incomplete AND replaces stale Resolved with Missing.
                mode = 3;
                pollGate.ReleaseOne();
                await WaitUntilAsync(
                    () => vm.LiveStreamSnapshot?.Status == LiveTraceStreamStatus.Incomplete &&
                          vm.SessionsPanel.TracePathPanel.CurrentResult.Status == TracePathResolutionStatus.Missing,
                    2000,
                    "Later file loss must remain visible in Trace path.");
                TestAssert.True(!vm.SessionsPanel.TracePathPanel.IsStatusResolved, "Deleted file must not stay Resolved.");
                TestAssert.Equal(probeCountAfterStart, probe.CallCount);

                await TestWait.WithTimeout(vm.StopTraceAsync(), 2000);
                TestAssert.Equal("Disabled", vm.Sessions[0].SqlTrace);
            }

            // Subcase D: Probe-originated AccessDenied must never be cleared by live reconciliation.
            {
                var probe = new FakeTraceFileProbe((_, _) => TraceFileProbeResult.AccessDenied("Permission denied."));
                var store = new InMemoryTracePathAccessStore(
                    TestEndpoint,
                    new TracePathEndpointSettings(TracePathAccessMode.LocalAccess));
                using var pathVm = new SessionTracePathViewModel(probe, store);
                pathVm.SetConnectionEndpoint(TestEndpoint);
                var row = new SessionRow
                {
                    DatabaseName = "TESTDB",
                    InstanceName = "INST1",
                    Sid = 42,
                    SerialNumber = 1001,
                    Server = "Dedicated",
                    TraceFile = LocalTracePath
                };
                TracePathResolutionResult denied = await TestWait.WithTimeout(pathVm.UpdateSelectedSessionAsync(row), 2000);
                TestAssert.Equal(TracePathResolutionStatus.AccessDenied, denied.Status);

                bool reconciled = pathVm.TryReconcileLiveFileAccess(
                    TestEndpoint,
                    pathVm.PolicyVersion,
                    row.SelectionKey,
                    LocalTracePath,
                    LocalTracePath,
                    usedDirectAccess: true,
                    LiveTraceFileAccessState.Accessible,
                    128);
                TestAssert.True(!reconciled, "Probe-originated AccessDenied must not be overwritten by live reconciliation.");
                TestAssert.Equal(TracePathResolutionStatus.AccessDenied, pathVm.CurrentResult.Status);

                bool overwrittenMissing = pathVm.TryReconcileLiveFileAccess(
                    TestEndpoint,
                    pathVm.PolicyVersion,
                    row.SelectionKey,
                    LocalTracePath,
                    LocalTracePath,
                    usedDirectAccess: true,
                    LiveTraceFileAccessState.Missing,
                    0);
                TestAssert.True(!overwrittenMissing, "Probe-originated AccessDenied must not be masked by Missing.");
                TestAssert.Equal(TracePathResolutionStatus.AccessDenied, pathVm.CurrentResult.Status);
            }

            // Subcase E: Empty 0-byte file reconciles to Resolved (0.0 KB); never-created file stopped stays NotYetCreated.
            {
                bool fileCreatedEmpty = false;
                bool enabled = false;
                var probe = new FakeTraceFileProbe((_, _) => TraceFileProbeResult.NotYetCreated());
                var source = new FakeTraceFileSource();
                source.SetOpenHandler((_, _) =>
                    fileCreatedEmpty
                        ? TraceFileOpenResult.Opened(source.CreateHandle(Array.Empty<byte>(), new TraceFileIdentity(4, 400)))
                        : TraceFileOpenResult.FileNotYetCreated());
                var conn = new FakeOracleConnection(
                    TestIdentity,
                    _ => Task.FromResult<IReadOnlyList<OracleSessionInfo>>(new[] { MakeSession() }),
                    (_, _) => Task.FromResult(MakeSnapshot(MakeStateRow(sqlTrace: enabled ? "ENABLED" : "DISABLED"))),
                    (_, _, _, _, _) => { enabled = true; return Task.CompletedTask; },
                    (_, _, _) => { enabled = false; return Task.CompletedTask; });
                var pollGate = new AsyncManualResetGate();
                var store = new InMemoryTracePathAccessStore(
                    TestEndpoint,
                    new TracePathEndpointSettings(TracePathAccessMode.LocalAccess));

                using var vm = new MainViewModel(
                    new FakeOracleConnector((_, _) => Task.FromResult<IOracleDatabaseConnection>(conn)),
                    probe,
                    source,
                    livePollDelayAsync: (_, ct) => pollGate.WaitNextAsync(ct),
                    livePollInterval: TimeSpan.FromMilliseconds(5),
                    tracePathAccessStore: store);

                await TestWait.WithTimeout(vm.ConnectAsync(TestSettings, TimeSpan.FromSeconds(2)), 2000);
                await TestWait.WithTimeout(vm.LastRefreshTask, 2000);
                vm.SessionsPanel.SelectedSession = vm.Sessions[0];
                await TestWait.WithTimeout(vm.SessionsPanel.TracePathPanel.LastResolutionTask, 2000);

                await TestWait.WithTimeout(vm.StartTraceAsync(), 2000);
                await TestWait.WithTimeout(vm.StopTraceAsync(), 2000);
                TestAssert.Equal(TracePathResolutionStatus.NotYetCreated, vm.SessionsPanel.TracePathPanel.CurrentResult.Status);

                await TestWait.WithTimeout(vm.StartTraceAsync(), 2000);
                fileCreatedEmpty = true;
                pollGate.ReleaseOne();
                await WaitUntilAsync(
                    () => vm.SessionsPanel.TracePathPanel.CurrentResult.Status == TracePathResolutionStatus.Resolved,
                    2000,
                    "Empty 0-byte created file should reconcile to Resolved.");
                TestAssert.Equal(0L, vm.SessionsPanel.TracePathPanel.CurrentResult.FileSizeBytes);
                await TestWait.WithTimeout(vm.StopTraceAsync(), 2000);
            }
        });
    }

    public static void TestAuthoritativeSqlTraceUpdatesForAutoStopAndUncertainOrFailedStates()
    {
        SingleThreadTestContext.Run(async () =>
        {
            byte[] header = Utf8NoBom.GetBytes("HEADER\r\n");
            var probe = new FakeTraceFileProbe((_, _) => TraceFileProbeResult.Accessible(header.Length));
            var source = new FakeTraceFileSource();
            source.SetOpenHandler((_, _) =>
                TraceFileOpenResult.Opened(source.CreateHandle(header, new TraceFileIdentity(5, 500))));
            var store = new InMemoryTracePathAccessStore(
                TestEndpoint,
                new TracePathEndpointSettings(TracePathAccessMode.LocalAccess));

            // Subcase A: Automatic timeout stop updates matching row back to Disabled.
            {
                bool enabled = false;
                var timerGate = new TaskCompletionSource<object?>(TaskCreationOptions.RunContinuationsAsynchronously);
                var timerStarted = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
                var conn = new FakeOracleConnection(
                    TestIdentity,
                    _ => Task.FromResult<IReadOnlyList<OracleSessionInfo>>(new[] { MakeSession() }),
                    (_, _) => Task.FromResult(MakeSnapshot(MakeStateRow(sqlTrace: enabled ? "ENABLED" : "DISABLED"))),
                    (_, _, _, _, _) => { enabled = true; return Task.CompletedTask; },
                    (_, _, _) => { enabled = false; return Task.CompletedTask; });

                using var vm = new MainViewModel(
                    new FakeOracleConnector((_, _) => Task.FromResult<IOracleDatabaseConnection>(conn)),
                    probe,
                    source,
                    traceDelayAsync: (_, ct) =>
                    {
                        timerStarted.TrySetResult(true);
                        var tcs = new TaskCompletionSource<object?>(TaskCreationOptions.RunContinuationsAsynchronously);
                        ct.Register(() => tcs.TrySetCanceled(ct));
                        timerGate.Task.ContinueWith(_ => tcs.TrySetResult(null), TaskScheduler.Default);
                        return tcs.Task;
                    },
                    tracePathAccessStore: store);

                await TestWait.WithTimeout(vm.ConnectAsync(TestSettings, TimeSpan.FromSeconds(2)), 2000);
                await TestWait.WithTimeout(vm.LastRefreshTask, 2000);
                vm.SessionsPanel.SelectedSession = vm.Sessions[0];
                await TestWait.WithTimeout(vm.StartTraceAsync(new TraceStartOptions(true, false, TimeSpan.FromMinutes(1))), 2000);
                TestAssert.Equal("Enabled", vm.Sessions[0].SqlTrace);
                await TestWait.WithTimeout(timerStarted.Task, 2000);

                timerGate.SetResult(null);
                await WaitUntilAsync(
                    () => vm.TraceController.Phase == TraceControlPhase.Idle && vm.Sessions[0].SqlTrace == "Disabled",
                    2000,
                    "Auto-stop must update matching SQL trace cell to Disabled.");
                TestAssert.True(vm.CanStartTrace, "Start should re-enable after confirmed auto-stop.");
            }

            // Subcase B: Enable throws without post-snapshot -> stays Disabled (never inferred Enabled even when file has data).
            {
                var conn = new FakeOracleConnection(
                    TestIdentity,
                    _ => Task.FromResult<IReadOnlyList<OracleSessionInfo>>(new[] { MakeSession() }),
                    (_, _) => Task.FromResult(MakeSnapshot(MakeStateRow(sqlTrace: "DISABLED"))),
                    (_, _, _, _, _) => Task.FromException(new IOException("synthetic enable transport failure")));

                using var vm = new MainViewModel(
                    new FakeOracleConnector((_, _) => Task.FromResult<IOracleDatabaseConnection>(conn)),
                    probe,
                    source,
                    tracePathAccessStore: store);
                await TestWait.WithTimeout(vm.ConnectAsync(TestSettings, TimeSpan.FromSeconds(2)), 2000);
                await TestWait.WithTimeout(vm.LastRefreshTask, 2000);
                vm.SessionsPanel.SelectedSession = vm.Sessions[0];

                TraceControlOperationResult res = await TestWait.WithTimeout(vm.StartTraceAsync(), 2000);
                TestAssert.Equal(TraceControlOperationStatus.Unconfirmed, res.Status);
                TestAssert.True(vm.LiveStreamSnapshot is null, "Unconfirmed enable must not start live stream.");
                TestAssert.Equal("Disabled", vm.Sessions[0].SqlTrace);
            }

            // Subcase C: Enable returns normally, post-enable still says Disabled -> stays Disabled.
            {
                var conn = new FakeOracleConnection(
                    TestIdentity,
                    _ => Task.FromResult<IReadOnlyList<OracleSessionInfo>>(new[] { MakeSession() }),
                    (_, _) => Task.FromResult(MakeSnapshot(MakeStateRow(sqlTrace: "DISABLED"))),
                    (_, _, _, _, _) => Task.CompletedTask);

                using var vm = new MainViewModel(
                    new FakeOracleConnector((_, _) => Task.FromResult<IOracleDatabaseConnection>(conn)),
                    probe,
                    source,
                    tracePathAccessStore: store);
                await TestWait.WithTimeout(vm.ConnectAsync(TestSettings, TimeSpan.FromSeconds(2)), 2000);
                await TestWait.WithTimeout(vm.LastRefreshTask, 2000);
                vm.SessionsPanel.SelectedSession = vm.Sessions[0];

                TraceControlOperationResult res = await TestWait.WithTimeout(vm.StartTraceAsync(), 2000);
                TestAssert.Equal(TraceControlOperationStatus.Unconfirmed, res.Status);
                TestAssert.Equal("Disabled", vm.Sessions[0].SqlTrace);
            }

            // Subcase D: Enable throws, post-enable authoritatively observes Enabled -> updates to Enabled while staying Unconfirmed with CanStopTrace=false.
            {
                string sqlTrace = "DISABLED";
                var conn = new FakeOracleConnection(
                    TestIdentity,
                    _ => Task.FromResult<IReadOnlyList<OracleSessionInfo>>(new[] { MakeSession() }),
                    (_, _) => Task.FromResult(MakeSnapshot(MakeStateRow(sqlTrace: sqlTrace))),
                    (_, _, _, _, _) =>
                    {
                        sqlTrace = "ENABLED";
                        return Task.FromException(new InvalidOperationException("synthetic non-transport enable failure"));
                    });

                using var vm = new MainViewModel(
                    new FakeOracleConnector((_, _) => Task.FromResult<IOracleDatabaseConnection>(conn)),
                    probe,
                    source,
                    tracePathAccessStore: store);
                await TestWait.WithTimeout(vm.ConnectAsync(TestSettings, TimeSpan.FromSeconds(2)), 2000);
                await TestWait.WithTimeout(vm.LastRefreshTask, 2000);
                vm.SessionsPanel.SelectedSession = vm.Sessions[0];

                TraceControlOperationResult res = await TestWait.WithTimeout(vm.StartTraceAsync(), 2000);
                TestAssert.Equal(TraceControlOperationStatus.Unconfirmed, res.Status);
                TestAssert.Equal("Enabled", vm.Sessions[0].SqlTrace);
                TestAssert.True(!vm.CanStartTrace, "Start must stay blocked.");
                TestAssert.True(!vm.CanStopTrace, "Stop must stay blocked when ownership is unconfirmed.");

                // Even after clearing warning while server is still Enabled, Start remains blocked in UI and rejected authoritatively on server.
                TestAssert.Equal(TraceControlOperationStatus.Cleared, vm.ClearTraceWarning().Status);
                TestAssert.Equal("Enabled", vm.Sessions[0].SqlTrace);
                TestAssert.True(!vm.CanStartTrace, "Cleared warning must not re-enable Start while row is Enabled.");
                TraceControlOperationResult retry = await TestWait.WithTimeout(vm.StartTraceAsync(), 2000);
                TestAssert.Equal(TraceControlOperationStatus.Rejected, retry.Status);
                TestAssert.Equal(1, conn.EnableCallCount);
            }

            // Subcase E: Pre-check discovers stale Disabled row is already Enabled on server -> updates row to Enabled with 0 enables.
            {
                var conn = new FakeOracleConnection(
                    TestIdentity,
                    _ => Task.FromResult<IReadOnlyList<OracleSessionInfo>>(new[] { MakeSession(sqlTrace: "DISABLED") }),
                    (_, _) => Task.FromResult(MakeSnapshot(MakeStateRow(sqlTrace: "ENABLED"))));

                using var vm = new MainViewModel(
                    new FakeOracleConnector((_, _) => Task.FromResult<IOracleDatabaseConnection>(conn)),
                    probe,
                    source,
                    tracePathAccessStore: store);
                await TestWait.WithTimeout(vm.ConnectAsync(TestSettings, TimeSpan.FromSeconds(2)), 2000);
                await TestWait.WithTimeout(vm.LastRefreshTask, 2000);
                vm.SessionsPanel.SelectedSession = vm.Sessions[0];

                TraceControlOperationResult res = await TestWait.WithTimeout(vm.StartTraceAsync(), 2000);
                TestAssert.Equal(TraceControlOperationStatus.Rejected, res.Status);
                TestAssert.Equal(0, conn.EnableCallCount);
                TestAssert.Equal("Enabled", vm.Sessions[0].SqlTrace);
                TestAssert.True(!vm.CanStartTrace, "UI eligibility must disable Start after discovering server trace is Enabled.");
            }

            // Subcase F, G, H: Disable throws / post-disable stays Enabled / unknown SQL_TRACE keep row Enabled until CheckStatus confirms Disabled.
            {
                string sqlTrace = "DISABLED";
                bool throwDisable = true;
                var conn = new FakeOracleConnection(
                    TestIdentity,
                    _ => Task.FromResult<IReadOnlyList<OracleSessionInfo>>(new[] { MakeSession() }),
                    (_, _) => Task.FromResult(MakeSnapshot(MakeStateRow(sqlTrace: sqlTrace))),
                    (_, _, _, _, _) => { sqlTrace = "ENABLED"; return Task.CompletedTask; },
                    (_, _, _) =>
                    {
                        if (throwDisable)
                        {
                            return Task.FromException(new IOException("synthetic disable failure"));
                        }

                        return Task.CompletedTask;
                    });

                using var vm = new MainViewModel(
                    new FakeOracleConnector((_, _) => Task.FromResult<IOracleDatabaseConnection>(conn)),
                    probe,
                    source,
                    tracePathAccessStore: store);
                await TestWait.WithTimeout(vm.ConnectAsync(TestSettings, TimeSpan.FromSeconds(2)), 2000);
                await TestWait.WithTimeout(vm.LastRefreshTask, 2000);
                vm.SessionsPanel.SelectedSession = vm.Sessions[0];

                await TestWait.WithTimeout(vm.StartTraceAsync(), 2000);
                TestAssert.Equal("Enabled", vm.Sessions[0].SqlTrace);

                // F: disable throws -> stays Enabled.
                TraceControlOperationResult unconfirmedStop = await TestWait.WithTimeout(vm.StopTraceAsync(), 2000);
                TestAssert.Equal(TraceControlOperationStatus.Unconfirmed, unconfirmedStop.Status);
                TestAssert.Equal("Enabled", vm.Sessions[0].SqlTrace);

                // G: disable succeeds, post-disable still Enabled -> stays Enabled.
                throwDisable = false;
                TraceControlOperationResult stillEnabledStop = await TestWait.WithTimeout(vm.StopTraceAsync(), 2000);
                TestAssert.Equal(TraceControlOperationStatus.Unconfirmed, stillEnabledStop.Status);
                TestAssert.Equal("Enabled", vm.Sessions[0].SqlTrace);

                // H: unknown SQL_TRACE -> stays Enabled, no disable invoked.
                sqlTrace = "MAYBE";
                int disablesBefore = conn.DisableCallCount;
                TraceControlOperationResult unknownStop = await TestWait.WithTimeout(vm.StopTraceAsync(), 2000);
                TestAssert.Equal(TraceControlOperationStatus.Unconfirmed, unknownStop.Status);
                TestAssert.Equal(disablesBefore, conn.DisableCallCount);
                TestAssert.Equal("Enabled", vm.Sessions[0].SqlTrace);

                // CheckStatus confirms Disabled -> updates cell to Disabled.
                sqlTrace = "DISABLED";
                TraceControlOperationResult confirmed = await TestWait.WithTimeout(vm.CheckTraceStatusAsync(), 2000);
                TestAssert.Equal(TraceControlOperationStatus.StatusConfirmed, confirmed.Status);
                TestAssert.Equal("Disabled", vm.Sessions[0].SqlTrace);
                TestAssert.True(vm.CanStartTrace, "Start should re-enable once CheckStatus confirms Disabled.");
            }
        });
    }

    public static void TestPreservesSelectionFiltersOtherSessionsAndGuardsSidReuseChangedAccessAndReconnect()
    {
        SingleThreadTestContext.Run(async () =>
        {
            byte[] fileBytes = Utf8NoBom.GetBytes("EXEC #1:c=1,e=10,r=1\r\n");
            bool fileReady = false;
            bool enabled42 = false;
            bool reused42 = false;
            bool session42ListEnabled = false;

            var probe = new FakeTraceFileProbe((_, _) =>
                fileReady
                    ? TraceFileProbeResult.Accessible(fileBytes.Length)
                    : TraceFileProbeResult.NotYetCreated());
            var source = new FakeTraceFileSource();
            source.SetOpenHandler((_, _) =>
                fileReady
                    ? TraceFileOpenResult.Opened(source.CreateHandle(fileBytes, new TraceFileIdentity(6, 600)))
                    : TraceFileOpenResult.FileNotYetCreated());

            IOracleDatabaseConnection CreateConn()
            {
                return new FakeOracleConnection(
                    TestIdentity,
                    _ => Task.FromResult<IReadOnlyList<OracleSessionInfo>>(
                        reused42
                            ? new[]
                            {
                                MakeSession(42, 9999, sqlTrace: "DISABLED", traceFile: LocalTracePath),
                                MakeSession(77, 2002, sqlTrace: "DISABLED", traceFile: SecondLocalTracePath)
                            }
                            : new[]
                            {
                                MakeSession(42, 1001, sqlTrace: session42ListEnabled ? "ENABLED" : "DISABLED", traceFile: LocalTracePath),
                                MakeSession(77, 2002, sqlTrace: "DISABLED", traceFile: SecondLocalTracePath)
                            }),
                    (sid, _) =>
                    {
                        if (sid == 42 && reused42)
                        {
                            return Task.FromResult(MakeSnapshot(MakeStateRow(42, 9999, sqlTrace: "ENABLED", traceFile: LocalTracePath)));
                        }

                        return Task.FromResult(MakeSnapshot(MakeStateRow(
                            sid,
                            sid == 42 ? 1001 : 2002,
                            sqlTrace: sid == 42 && enabled42 ? "ENABLED" : "DISABLED",
                            traceFile: sid == 42 ? LocalTracePath : SecondLocalTracePath)));
                    },
                    (_, _, _, _, _) => { enabled42 = true; return Task.CompletedTask; },
                    (_, _, _) => { enabled42 = false; return Task.CompletedTask; });
            }

            var pollGate = new AsyncManualResetGate();
            var store = new InMemoryTracePathAccessStore(
                TestEndpoint,
                new TracePathEndpointSettings(TracePathAccessMode.LocalAccess));

            using var vm = new MainViewModel(
                new FakeOracleConnector((_, _) => Task.FromResult(CreateConn())),
                probe,
                source,
                livePollDelayAsync: (_, ct) => pollGate.WaitNextAsync(ct),
                livePollInterval: TimeSpan.FromMilliseconds(5),
                tracePathAccessStore: store);

            await TestWait.WithTimeout(vm.ConnectAsync(TestSettings, TimeSpan.FromSeconds(2)), 2000);
            await TestWait.WithTimeout(vm.LastRefreshTask, 2000);

            SessionRow row42 = vm.Sessions[0];
            SessionRow row77 = vm.Sessions[1];
            vm.SessionsPanel.SelectedSession = row42;
            await TestWait.WithTimeout(vm.SessionsPanel.TracePathPanel.LastResolutionTask, 2000);

            // Start with active filter "disabled" -> selection must be preserved when SID 42 updates to Enabled.
            vm.SessionsPanel.SessionSearchText = "disabled";
            await TestWait.WithTimeout(vm.StartTraceAsync(), 2000);
            TestAssert.Equal("Enabled", row42.SqlTrace);
            TestAssert.Equal("Disabled", row77.SqlTrace);
            TestAssert.True(ReferenceEquals(row42, vm.SessionsPanel.SelectedSession), "Filter must preserve selected session on SqlTrace update.");
            TestAssert.Equal("disabled", vm.SessionsPanel.SessionSearchText);

            // Switch selection to SID 77 and filter to "77"; live bytes for SID 42 must never touch SID 77's Trace path.
            vm.SessionsPanel.SessionSearchText = "77";
            vm.SessionsPanel.SelectedSession = row77;
            await TestWait.WithTimeout(vm.SessionsPanel.TracePathPanel.LastResolutionTask, 2000);
            TestAssert.Equal(TracePathResolutionStatus.NotYetCreated, vm.SessionsPanel.TracePathPanel.CurrentResult.Status);
            TestAssert.Equal(SecondLocalTracePath, vm.SessionsPanel.TracePathPanel.OriginalPath);

            fileReady = true;
            pollGate.ReleaseOne();
            await WaitUntilAsync(() => vm.TraceEvents.Count == 1, 2000, "SID 42 live event should arrive while SID 77 is selected.");
            TestAssert.Equal(TracePathResolutionStatus.NotYetCreated, vm.SessionsPanel.TracePathPanel.CurrentResult.Status);
            TestAssert.Equal(SecondLocalTracePath, vm.SessionsPanel.TracePathPanel.OriginalPath);

            // Stop SID 42 while SID 77 is selected and filtered -> SID 42 updates to Disabled; SID 77, selection, filter, and events preserved.
            await TestWait.WithTimeout(vm.StopTraceAsync(), 2000);
            TestAssert.Equal("Disabled", row42.SqlTrace);
            TestAssert.Equal("Disabled", row77.SqlTrace);
            TestAssert.True(ReferenceEquals(row77, vm.SessionsPanel.SelectedSession), "Stop of another session must preserve selection.");
            TestAssert.Equal("77", vm.SessionsPanel.SessionSearchText);
            TestAssert.Equal(1, vm.TraceEvents.Count);

            // Changed access settings guard (LocalAccess -> PathMapping -> LocalAccess invalidates reconciliation).
            vm.SessionsPanel.SessionSearchText = string.Empty;
            vm.SessionsPanel.SelectedSession = row42;
            fileReady = false;
            await TestWait.WithTimeout(vm.RetrySessionTracePathAsync(), 2000);
            TestAssert.Equal(TracePathResolutionStatus.NotYetCreated, vm.SessionsPanel.TracePathPanel.CurrentResult.Status);
            await TestWait.WithTimeout(vm.StartTraceAsync(), 2000);

            await TestWait.WithTimeout(vm.SelectTraceAccessModeAsync(TracePathAccessMode.PathMapping), 2000);
            await TestWait.WithTimeout(vm.SelectTraceAccessModeAsync(TracePathAccessMode.LocalAccess), 2000);
            TestAssert.Equal(TracePathResolutionStatus.NotYetCreated, vm.SessionsPanel.TracePathPanel.CurrentResult.Status);

            fileReady = true;
            pollGate.ReleaseOne();
            await WaitUntilAsync(() => vm.TraceEvents.Count == 1, 2000, "Capture 2 event should arrive.");
            TestAssert.Equal(TracePathResolutionStatus.NotYetCreated, vm.SessionsPanel.TracePathPanel.CurrentResult.Status);

            // SID reuse guard: SID 42 reused with Serial# 9999 -> SessionAlreadyGone, never disables, never touches new row.
            reused42 = true;
            TraceControlOperationResult gone = await TestWait.WithTimeout(vm.StopTraceAsync(), 2000);
            TestAssert.Equal(TraceControlOperationStatus.SessionAlreadyGone, gone.Status);
            TestAssert.True(gone.ObservedTraceEnabled is null, "SessionAlreadyGone must not claim Disabled.");
            await TestWait.WithTimeout(vm.RefreshSessionsAsync(), 2000);
            TestAssert.Equal(9999, vm.Sessions[0].SerialNumber);
            TestAssert.Equal("Disabled", vm.Sessions[0].SqlTrace);
            bool touchedReused = vm.SessionsPanel.ApplyAuthoritativeSqlTrace(
                new SessionSelectionKey("TESTDB", "INST1", 42, 1001),
                "Enabled");
            TestAssert.True(!touchedReused, "Observation for old serial# must never modify reused SID.");
            TestAssert.Equal("Disabled", vm.Sessions[0].SqlTrace);

            // Refresh race & disconnect/reconnect guard: old generation observation must not mutate reconnected session.
            reused42 = false;
            enabled42 = false;
            session42ListEnabled = false;
            await TestWait.WithTimeout(vm.RefreshSessionsAsync(), 2000);
            vm.SessionsPanel.SelectedSession = vm.Sessions[0];
            await TestWait.WithTimeout(vm.StartTraceAsync(), 2000);
            TestAssert.Equal("Enabled", vm.Sessions[0].SqlTrace);

            // Disconnect and reconnect to same endpoint with same SID/Serial#; stop updates only new generation.
            await TestWait.WithTimeout(vm.DisconnectAsync(), 2000);
            enabled42 = false;
            session42ListEnabled = false;
            await TestWait.WithTimeout(vm.ConnectAsync(TestSettings, TimeSpan.FromSeconds(2)), 2000);
            await TestWait.WithTimeout(vm.LastRefreshTask, 2000);
            TestAssert.Equal("Disabled", vm.Sessions[0].SqlTrace);
            vm.SessionsPanel.SelectedSession = vm.Sessions[0];
            await TestWait.WithTimeout(vm.SessionsPanel.TracePathPanel.LastResolutionTask, 2000);
            TestAssert.Equal(TracePathResolutionStatus.Resolved, vm.SessionsPanel.TracePathPanel.CurrentResult.Status);

            // Late observation with mismatched endpoint, resolved path, or direct/mapped mode must be rejected.
            bool wrongEndpoint = vm.SessionsPanel.TracePathPanel.TryReconcileLiveFileAccess(
                new TracePathConnectionEndpoint("other.example.test", 1521, OracleIdentifierKind.ServiceName, "OTHER"),
                vm.SessionsPanel.TracePathPanel.PolicyVersion,
                vm.Sessions[0].SelectionKey,
                LocalTracePath,
                LocalTracePath,
                usedDirectAccess: true,
                LiveTraceFileAccessState.Missing,
                0);
            TestAssert.True(!wrongEndpoint, "Mismatched endpoint must not reconcile Trace path.");
            bool wrongPath = vm.SessionsPanel.TracePathPanel.TryReconcileLiveFileAccess(
                TestEndpoint,
                vm.SessionsPanel.TracePathPanel.PolicyVersion,
                vm.Sessions[0].SelectionKey,
                LocalTracePath,
                SecondLocalTracePath,
                usedDirectAccess: true,
                LiveTraceFileAccessState.Missing,
                0);
            TestAssert.True(!wrongPath, "Mismatched resolved path must not reconcile Trace path.");
            bool wrongAccessKind = vm.SessionsPanel.TracePathPanel.TryReconcileLiveFileAccess(
                TestEndpoint,
                vm.SessionsPanel.TracePathPanel.PolicyVersion,
                vm.Sessions[0].SelectionKey,
                LocalTracePath,
                LocalTracePath,
                usedDirectAccess: false,
                LiveTraceFileAccessState.Missing,
                0);
            TestAssert.True(!wrongAccessKind, "Mismatched direct/mapped flag must not reconcile Trace path.");
            TestAssert.Equal(TracePathResolutionStatus.Resolved, vm.SessionsPanel.TracePathPanel.CurrentResult.Status);
        });
    }

    public static void TestSessionRowPropertyChangedAndRefreshSupersedesStaleSequence()
    {
        var row = new SessionRow
        {
            DatabaseName = "TESTDB",
            InstanceName = "INST1",
            Sid = 42,
            SerialNumber = 1001,
            SqlTrace = "Disabled"
        };

        int sqlTraceNotifications = 0;
        row.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName == nameof(SessionRow.SqlTrace))
            {
                sqlTraceNotifications++;
            }
        };

        TestAssert.True(!row.ApplyAuthoritativeSqlTrace("Disabled"), "Setting identical SqlTrace should be a no-op.");
        TestAssert.Equal(0, sqlTraceNotifications);
        TestAssert.True(row.ApplyAuthoritativeSqlTrace("Enabled"), "Changing SqlTrace should report true.");
        TestAssert.Equal(1, sqlTraceNotifications);
        TestAssert.Equal("Enabled", row.SqlTrace);

        row.SqlTrace = "Disabled";
        TestAssert.Equal(2, sqlTraceNotifications);
        TestAssert.Equal("Disabled", row.SqlTrace);

        SingleThreadTestContext.Run(async () =>
        {
            // Verify pre-existing Enabled session from session query stays rejected client-side,
            // and a newer refresh supersedes an older authoritative observation.
            bool serverTraceEnabled = false;
            bool preExistingEnabled = true;
            var probe = new FakeTraceFileProbe((_, _) => TraceFileProbeResult.Accessible(16));
            var source = new FakeTraceFileSource();
            source.SetOpenHandler((_, _) =>
                TraceFileOpenResult.Opened(source.CreateHandle(new byte[16], new TraceFileIdentity(9, 900))));
            var conn = new FakeOracleConnection(
                TestIdentity,
                _ => Task.FromResult<IReadOnlyList<OracleSessionInfo>>(new[]
                {
                    MakeSession(42, 1001, sqlTrace: preExistingEnabled || serverTraceEnabled ? "ENABLED" : "DISABLED")
                }),
                (_, _) => Task.FromResult(MakeSnapshot(MakeStateRow(42, 1001, sqlTrace: serverTraceEnabled ? "ENABLED" : "DISABLED"))),
                (_, _, _, _, _) => { serverTraceEnabled = true; return Task.CompletedTask; },
                (_, _, _) => { serverTraceEnabled = false; return Task.CompletedTask; });

            var store = new InMemoryTracePathAccessStore(
                TestEndpoint,
                new TracePathEndpointSettings(TracePathAccessMode.LocalAccess));
            using var vm = new MainViewModel(
                new FakeOracleConnector((_, _) => Task.FromResult<IOracleDatabaseConnection>(conn)),
                probe,
                source,
                tracePathAccessStore: store);

            await TestWait.WithTimeout(vm.ConnectAsync(TestSettings, TimeSpan.FromSeconds(2)), 2000);
            await TestWait.WithTimeout(vm.LastRefreshTask, 2000);
            vm.SessionsPanel.SelectedSession = vm.Sessions[0];
            TestAssert.Equal("Enabled", vm.Sessions[0].SqlTrace);
            TestAssert.True(!vm.CanStartTrace, "Pre-existing Enabled session must disable Start.");
            TraceControlOperationResult preExistingRejected = await TestWait.WithTimeout(vm.StartTraceAsync(), 2000);
            TestAssert.Equal(TraceControlOperationStatus.Rejected, preExistingRejected.Status);
            TestAssert.Equal(0, conn.QueryStateCallCount);
            TestAssert.Equal(0, conn.EnableCallCount);

            preExistingEnabled = false;
            await TestWait.WithTimeout(vm.RefreshSessionsAsync(), 2000);
            TestAssert.Equal("Disabled", vm.Sessions[0].SqlTrace);
            vm.SessionsPanel.SelectedSession = vm.Sessions[0];
            await TestWait.WithTimeout(vm.StartTraceAsync(), 2000);
            TestAssert.Equal("Enabled", vm.Sessions[0].SqlTrace);

            // External DBA disables trace on Oracle; refresh supersedes older Enabled observation.
            serverTraceEnabled = false;
            await TestWait.WithTimeout(vm.RefreshSessionsAsync(), 2000);
            TestAssert.Equal("Disabled", vm.Sessions[0].SqlTrace);
        });
    }

    public static void TestRestartAfterRefreshWhileTracingAndConfirmedStopWithoutAnotherRefresh()
    {
        SingleThreadTestContext.Run(async () =>
        {
            bool serverTraceEnabled = false;
            byte[] header = Utf8NoBom.GetBytes("HEADER\r\n");
            var probe = new FakeTraceFileProbe((_, _) => TraceFileProbeResult.Accessible(header.Length));
            var source = new FakeTraceFileSource();
            source.SetOpenHandler((_, _) =>
                TraceFileOpenResult.Opened(source.CreateHandle(header, new TraceFileIdentity(11, 1101))));
            var conn = new FakeOracleConnection(
                TestIdentity,
                _ => Task.FromResult<IReadOnlyList<OracleSessionInfo>>(new[]
                {
                    MakeSession(42, 1001, sqlTrace: serverTraceEnabled ? "ENABLED" : "DISABLED")
                }),
                (_, _) => Task.FromResult(MakeSnapshot(MakeStateRow(
                    42,
                    1001,
                    sqlTrace: serverTraceEnabled ? "ENABLED" : "DISABLED"))),
                (_, _, _, _, _) => { serverTraceEnabled = true; return Task.CompletedTask; },
                (_, _, _) => { serverTraceEnabled = false; return Task.CompletedTask; });

            var store = new InMemoryTracePathAccessStore(
                TestEndpoint,
                new TracePathEndpointSettings(TracePathAccessMode.LocalAccess));
            using var vm = new MainViewModel(
                new FakeOracleConnector((_, _) => Task.FromResult<IOracleDatabaseConnection>(conn)),
                probe,
                source,
                livePollDelayAsync: (_, ct) => new AsyncManualResetGate().WaitNextAsync(ct),
                tracePathAccessStore: store);

            await TestWait.WithTimeout(vm.ConnectAsync(TestSettings, TimeSpan.FromSeconds(2)), 2000);
            await TestWait.WithTimeout(vm.LastRefreshTask, 2000);
            SessionRow initialRow = vm.Sessions[0];
            vm.SessionsPanel.SelectedSession = initialRow;
            await TestWait.WithTimeout(vm.SessionsPanel.TracePathPanel.LastResolutionTask, 2000);
            TestAssert.Equal(1, conn.ListSessionsCallCount);
            TestAssert.Equal("Disabled", initialRow.SqlTrace);
            TestAssert.True(vm.CanStartTrace, "Start trace should be enabled before starting.");

            // Start trace and confirm UI shows Enabled.
            TraceControlOperationResult firstStart = await TestWait.WithTimeout(vm.StartTraceAsync(), 2000);
            TestAssert.Equal(TraceControlOperationStatus.Started, firstStart.Status);
            TestAssert.Equal(TraceControlPhase.Tracing, firstStart.Phase);
            TestAssert.Equal(1, conn.EnableCallCount);
            TestAssert.Equal("Enabled", initialRow.SqlTrace);
            TestAssert.True(!vm.CanStartTrace, "Start trace must be disabled while tracing.");

            // Refresh while tracing so the new SessionRow originates with refreshed SQL_TRACE = Enabled.
            SessionQueryResult refreshWhileEnabled = await TestWait.WithTimeout(vm.RefreshSessionsAsync(), 2000);
            TestAssert.Equal(SessionQueryStatus.Success, refreshWhileEnabled.Status);
            TestAssert.Equal(2, conn.ListSessionsCallCount);
            SessionRow refreshedRow = vm.Sessions[0];
            TestAssert.True(!ReferenceEquals(initialRow, refreshedRow), "Refresh should replace the SessionRow instance.");
            TestAssert.True(ReferenceEquals(refreshedRow, vm.SessionsPanel.SelectedSession), "Refresh while tracing must preserve selection.");
            TestAssert.Equal("Enabled", refreshedRow.SqlTrace);
            TestAssert.True(!vm.CanStartTrace, "Start trace must remain disabled after refresh while enabled.");

            // Stop and confirm Disabled without refreshing sessions.
            TraceControlOperationResult stopped = await TestWait.WithTimeout(vm.StopTraceAsync(), 2000);
            TestAssert.Equal(TraceControlOperationStatus.Stopped, stopped.Status);
            TestAssert.Equal(TraceControlPhase.Idle, stopped.Phase);
            TestAssert.Equal(1, conn.DisableCallCount);
            TestAssert.Equal(2, conn.ListSessionsCallCount);
            TestAssert.True(ReferenceEquals(refreshedRow, vm.Sessions[0]), "No refresh should occur after confirmed stop.");
            TestAssert.Equal("Disabled", refreshedRow.SqlTrace);
            TestAssert.True(vm.CanStartTrace, "Start trace should re-enable after confirmed stop.");

            // Restart must succeed without another refresh and still perform an authoritative server pre-check.
            int queryCallsBeforeRestart = conn.QueryStateCallCount;
            TraceControlOperationResult restarted = await TestWait.WithTimeout(vm.StartTraceAsync(), 2000);
            TestAssert.Equal(TraceControlOperationStatus.Started, restarted.Status);
            TestAssert.Equal(TraceControlPhase.Tracing, restarted.Phase);
            TestAssert.Equal(2, conn.EnableCallCount);
            TestAssert.Equal(2, conn.ListSessionsCallCount);
            TestAssert.True(conn.QueryStateCallCount > queryCallsBeforeRestart,
                "Restart must still recheck server state authoritatively before enabling.");
            TestAssert.Equal("Enabled", refreshedRow.SqlTrace);

            TraceControlOperationResult secondStop = await TestWait.WithTimeout(vm.StopTraceAsync(), 2000);
            TestAssert.Equal(TraceControlOperationStatus.Stopped, secondStop.Status);
            TestAssert.Equal(2, conn.DisableCallCount);
            TestAssert.Equal("Disabled", refreshedRow.SqlTrace);
            TestAssert.True(vm.CanStartTrace, "Start trace should re-enable after second confirmed stop.");

            // If Oracle is re-enabled externally without a refresh, starting must still reject via server recheck.
            serverTraceEnabled = true;
            int queryCallsBeforeExternalCheck = conn.QueryStateCallCount;
            TraceControlOperationResult externalRejected = await TestWait.WithTimeout(vm.StartTraceAsync(), 2000);
            TestAssert.Equal(TraceControlOperationStatus.Rejected, externalRejected.Status);
            TestAssert.Equal(2, conn.EnableCallCount);
            TestAssert.Equal(2, conn.ListSessionsCallCount);
            TestAssert.True(conn.QueryStateCallCount > queryCallsBeforeExternalCheck,
                "Start after confirmed stop must recheck server state authoritatively.");
            TestAssert.Equal("Enabled", refreshedRow.SqlTrace);
            TestAssert.True(!vm.CanStartTrace, "Start trace must disable once authoritative check observes Enabled.");
        });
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

    private static async Task WaitUntilAsync(Func<bool> condition, int timeoutMs, string message)
    {
        DateTime deadline = DateTime.UtcNow.AddMilliseconds(timeoutMs);
        while (!condition())
        {
            if (DateTime.UtcNow >= deadline)
            {
                throw new Exception(message);
            }

            await Task.Delay(5);
        }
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

    private sealed class AsyncManualResetGate
    {
        private readonly object _gate = new();
        private readonly Queue<TaskCompletionSource<bool>> _waiters = new();
        private int _permits;

        public Task WaitNextAsync(CancellationToken cancellationToken)
        {
            if (cancellationToken.IsCancellationRequested)
            {
                return Task.FromCanceled(cancellationToken);
            }

            TaskCompletionSource<bool> tcs;
            lock (_gate)
            {
                if (_permits > 0)
                {
                    _permits--;
                    return Task.CompletedTask;
                }

                tcs = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
                _waiters.Enqueue(tcs);
            }

            if (cancellationToken.CanBeCanceled)
            {
                cancellationToken.Register(
                    static state => ((TaskCompletionSource<bool>)state!).TrySetCanceled(),
                    tcs);
            }

            return tcs.Task;
        }

        public void ReleaseOne()
        {
            TaskCompletionSource<bool>? waiter = null;
            lock (_gate)
            {
                while (_waiters.Count > 0)
                {
                    TaskCompletionSource<bool> candidate = _waiters.Dequeue();
                    if (!candidate.Task.IsCompleted)
                    {
                        waiter = candidate;
                        break;
                    }
                }

                if (waiter is null)
                {
                    _permits++;
                }
            }

            waiter?.TrySetResult(true);
        }
    }
}

using System;
using System.Collections.Generic;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;
using OracleTracer.Connection;
using OracleTracer.Features.Sessions;
using OracleTracer.Features.Toolbar;
using OracleTracer.Sessions;
using OracleTracer.Tests.Support;
using OracleTracer.Tests.TestDoubles.Desktop;
using OracleTracer.Tests.TestDoubles.Oracle;

namespace OracleTracer.Tests.Suites.Desktop;

internal static class SessionsViewModelSuite
{
    public static void TestMissingProcessDataAndDisplayFields()
    {
        var identity = new DatabaseIdentity("TESTDB", "INST1");
        var vm = new SessionsViewModel();
        vm.UpdateConnectionState(true, false, false, identity);

        vm.ApplySessions(identity, new[]
        {
            new OracleSessionInfo(10, 100, null, null, null, "ACTIVE", null, null, null),
            new OracleSessionInfo(20, 200, "ALICE", "ws-a", "app.exe", "INACTIVE", "sql123", "ENABLED", "/diag/ora_20.trc")
        });

        TestAssert.Equal(2, vm.VisibleSessionCount);
        TestAssert.Equal("—", vm.Sessions[0].TraceFileDisplay);
        TestAssert.True(vm.Sessions[0].TraceFileToolTip is null, "Missing trace file should not show an empty tooltip.");
        TestAssert.Equal("Active", vm.Sessions[0].Status);
        TestAssert.Equal("Unknown", vm.Sessions[0].SqlTrace);
        TestAssert.Equal("/diag/ora_20.trc", vm.Sessions[1].TraceFileDisplay);
        TestAssert.Equal("/diag/ora_20.trc", vm.Sessions[1].TraceFileToolTip);
        TestAssert.Equal("Enabled", vm.Sessions[1].SqlTrace);
    }

    public static void TestSearchAndStatusFiltersAndCounts()
    {
        var identity = new DatabaseIdentity("TESTDB", "INST1");
        var vm = new SessionsViewModel();
        vm.UpdateConnectionState(true, false, false, identity);
        vm.ApplySessions(identity, new[]
        {
            new OracleSessionInfo(10, 100, "ALICE", "ws-alpha", "orders.exe", "ACTIVE", "111aaa", "ENABLED", "/diag/a.trc"),
            new OracleSessionInfo(20, 200, "BOB", "ws-beta", "reports.exe", "INACTIVE", "222bbb", "DISABLED", "/diag/b.trc"),
            new OracleSessionInfo(30, 300, "CAROL", "ws-gamma", "admin.exe", "KILLED", null, "DISABLED", null)
        });

        TestAssert.Equal(3, vm.VisibleSessionCount);
        TestAssert.True(vm.CanFilterSessions, "Filters should be enabled when sessions are loaded.");
        foreach (string filter in vm.SessionStatusFilters)
        {
            TestAssert.True(!string.Equals(filter, "Blocked", StringComparison.OrdinalIgnoreCase),
                "Status filter must not offer Blocked.");
        }

        vm.SelectedSession = vm.Sessions[0];
        vm.SelectedSessionStatus = "Inactive";
        TestAssert.Equal(1, vm.VisibleSessionCount);
        TestAssert.True(vm.SelectedSession is null, "Filtering out the selected row should clear selection.");

        vm.SelectedSessionStatus = "All statuses";
        vm.SessionSearchText = "enabled";
        TestAssert.Equal(1, vm.VisibleSessionCount);

        vm.SessionSearchText = "ws-gamma";
        TestAssert.Equal(1, vm.VisibleSessionCount);

        vm.SelectedSessionStatus = "Killed";
        TestAssert.Equal(1, vm.VisibleSessionCount);

        vm.SessionSearchText = "no-such-session";
        TestAssert.Equal(0, vm.VisibleSessionCount);
        TestAssert.True(!vm.HasVisibleSessions, "No rows should be visible when search matches nothing.");
        TestAssert.True(vm.CanFilterSessions, "Filters must stay enabled so the user can clear a non-matching filter.");
        TestAssert.Equal("No matching sessions", vm.SessionsEmptyTitle);
    }

    public static void TestEmptyResultsAndErrorStates()
    {
        var identity = new DatabaseIdentity("TESTDB", "INST1");
        var vm = new SessionsViewModel();
        vm.UpdateConnectionState(true, false, false, identity);

        vm.ApplySessions(identity, Array.Empty<OracleSessionInfo>());
        TestAssert.Equal(0, vm.VisibleSessionCount);
        TestAssert.Equal("No user sessions", vm.SessionsEmptyTitle);
        TestAssert.True(!vm.IsEmptyErrorState, "Empty query result is not an error state.");

        string privilegeError = OracleConnectionErrorMapper.MapSessionQueryOracleNumber(942);
        vm.SetError(privilegeError);
        TestAssert.True(vm.HasError, "Error flag should be set.");
        TestAssert.True(vm.IsEmptyErrorState, "Empty error state should be active when no rows exist.");
        TestAssert.True(vm.IsHeaderStatusError, "Header status should indicate error.");
        TestAssert.Equal("Unable to load sessions", vm.SessionsEmptyTitle);
        TestAssert.Equal(privilegeError, vm.SessionsEmptyDescription);

        vm.ApplySessions(identity, new[]
        {
            new OracleSessionInfo(10, 100, "ALICE", "ws-a", "app.exe", "ACTIVE", null, "DISABLED", null)
        });
        TestAssert.True(!vm.HasError, "Successful refresh should clear error state.");
        TestAssert.Equal(1, vm.VisibleSessionCount);

        vm.SetError("The Oracle connection was lost while listing sessions (ORA-03113).");
        TestAssert.Equal(1, vm.VisibleSessionCount);
        TestAssert.True(vm.IsHeaderStatusError, "Header should display safe error even when previous rows remain.");
        TestAssert.True(!vm.IsEmptyErrorState, "Empty error state should not trigger when rows are visible.");
    }

    public static void TestSelectionRestoreAndSidReuseAndInstanceMismatch()
    {
        var inst1 = new DatabaseIdentity("TESTDB", "INST1");
        var inst2 = new DatabaseIdentity("TESTDB", "INST2");
        var vm = new SessionsViewModel();
        vm.UpdateConnectionState(true, false, false, inst1);

        vm.ApplySessions(inst1, new[]
        {
            new OracleSessionInfo(42, 100, "ALICE", "ws-a", "app.exe", "ACTIVE", "sql1", "DISABLED", null),
            new OracleSessionInfo(55, 200, "BOB", "ws-b", "app.exe", "INACTIVE", null, "DISABLED", null)
        });

        vm.SelectedSession = vm.Sessions[0];
        vm.ApplySessions(inst1, new[]
        {
            new OracleSessionInfo(42, 100, "ALICE", "ws-a", "app.exe", "INACTIVE", "sql2", "ENABLED", "/diag/a.trc"),
            new OracleSessionInfo(55, 200, "BOB", "ws-b", "app.exe", "INACTIVE", null, "DISABLED", null)
        });
        TestAssert.True(vm.SelectedSession is not null, "Matching instance + SID + serial# should restore selection.");
        TestAssert.Equal(42, vm.SelectedSession!.Sid);
        TestAssert.Equal(100, vm.SelectedSession!.SerialNumber);
        TestAssert.Equal("Enabled", vm.SelectedSession!.SqlTrace);

        // SID 42 reused with a new serial#.
        vm.ApplySessions(inst1, new[]
        {
            new OracleSessionInfo(42, 101, "OTHER", "ws-c", "app.exe", "ACTIVE", null, "DISABLED", null),
            new OracleSessionInfo(55, 200, "BOB", "ws-b", "app.exe", "INACTIVE", null, "DISABLED", null)
        });
        TestAssert.True(vm.SelectedSession is null, "Reused SID with different serial# must clear stale selection.");

        // Select again, then disappear.
        vm.SelectedSession = vm.Sessions[1];
        vm.ApplySessions(inst1, new[]
        {
            new OracleSessionInfo(42, 101, "OTHER", "ws-c", "app.exe", "ACTIVE", null, "DISABLED", null)
        });
        TestAssert.True(vm.SelectedSession is null, "Disappeared session must clear stale selection.");

        // Same SID + serial# on a different instance must not match.
        vm.SelectedSession = vm.Sessions[0];
        vm.ApplySessions(inst2, new[]
        {
            new OracleSessionInfo(42, 101, "OTHER", "ws-c", "app.exe", "ACTIVE", null, "DISABLED", null)
        });
        TestAssert.True(vm.SelectedSession is null, "Selection must not carry across different instances.");
    }

    public static void TestSelectionChangeDuringRefreshUsesLatestSelection()
    {
        SingleThreadTestContext.Run(async () =>
        {
            int call = 0;
            using var refresh2Started = new ManualResetEventSlim(false);
            using var refresh3Started = new ManualResetEventSlim(false);
            var refresh2Source = new TaskCompletionSource<IReadOnlyList<OracleSessionInfo>>(TaskCreationOptions.RunContinuationsAsynchronously);
            var refresh3Source = new TaskCompletionSource<IReadOnlyList<OracleSessionInfo>>(TaskCreationOptions.RunContinuationsAsynchronously);

            var connection = new FakeOracleConnection(
                new DatabaseIdentity("TESTDB", "INST1"),
                _ =>
                {
                    int current = Interlocked.Increment(ref call);
                    if (current == 1)
                    {
                        return Task.FromResult<IReadOnlyList<OracleSessionInfo>>(new[]
                        {
                            new OracleSessionInfo(10, 100, "ALICE", "ws-a", "app.exe", "ACTIVE", null, "DISABLED", null),
                            new OracleSessionInfo(20, 200, "BOB", "ws-b", "app.exe", "ACTIVE", null, "DISABLED", null)
                        });
                    }

                    if (current == 2)
                    {
                        refresh2Started.Set();
                        return refresh2Source.Task;
                    }

                    refresh3Started.Set();
                    return refresh3Source.Task;
                });

            var connector = new FakeOracleConnector((_, _) => Task.FromResult<IOracleDatabaseConnection>(connection));
            using var vm = new MainViewModel(connector);

            ConnectionAttemptResult connected = await vm.ConnectAsync(
                SyntheticConnectionData.CreateSettings(),
                TimeSpan.FromSeconds(2));
            TestAssert.Equal(ConnectionAttemptStatus.Success, connected.Status);
            await TestWait.WithTimeout(vm.LastRefreshTask, 2000);
            TestAssert.Equal(2, vm.Sessions.Count);

            // Start refresh 2 with session 10 selected, then switch user selection to session 20 before completion.
            vm.SessionsPanel.SelectedSession = vm.Sessions[0];
            Task<SessionQueryResult> refresh2 = vm.RefreshSessionsAsync(TimeSpan.FromSeconds(5));
            TestAssert.True(refresh2Started.Wait(2000), "Refresh 2 should start.");

            vm.SessionsPanel.SelectedSession = vm.Sessions[1];
            refresh2Source.SetResult(new[]
            {
                new OracleSessionInfo(10, 100, "ALICE_V2", "ws-a", "app.exe", "ACTIVE", null, "DISABLED", null),
                new OracleSessionInfo(20, 200, "BOB_V2", "ws-b", "app.exe", "ACTIVE", null, "ENABLED", "/diag/bob.trc")
            });
            SessionQueryResult result2 = await TestWait.WithTimeout(refresh2, 2000);
            TestAssert.Equal(SessionQueryStatus.Success, result2.Status);
            TestAssert.True(vm.SessionsPanel.SelectedSession is not null, "Latest selected session should be restored.");
            TestAssert.Equal(20, vm.SessionsPanel.SelectedSession!.Sid);
            TestAssert.Equal("BOB_V2", vm.SessionsPanel.SelectedSession!.Username);

            // Start refresh 3, then clear selection before completion — selection must stay cleared.
            Task<SessionQueryResult> refresh3 = vm.RefreshSessionsAsync(TimeSpan.FromSeconds(5));
            TestAssert.True(refresh3Started.Wait(2000), "Refresh 3 should start.");

            vm.SessionsPanel.SelectedSession = null;
            refresh3Source.SetResult(new[]
            {
                new OracleSessionInfo(10, 100, "ALICE_V3", "ws-a", "app.exe", "ACTIVE", null, "DISABLED", null),
                new OracleSessionInfo(20, 200, "BOB_V3", "ws-b", "app.exe", "ACTIVE", null, "ENABLED", "/diag/bob.trc")
            });
            SessionQueryResult result3 = await TestWait.WithTimeout(refresh3, 2000);
            TestAssert.Equal(SessionQueryStatus.Success, result3.Status);
            TestAssert.True(vm.SessionsPanel.SelectedSession is null, "Clearing selection during refresh must stay cleared.");
        });
    }

    public static void TestStaleRefreshAfterDisconnectAndReconnectIsIgnored()
    {
        SingleThreadTestContext.Run(async () =>
        {
            int conn1Calls = 0;
            using var staleStarted = new ManualResetEventSlim(false);
            var staleSource = new TaskCompletionSource<IReadOnlyList<OracleSessionInfo>>(TaskCreationOptions.RunContinuationsAsynchronously);

            var conn1 = new FakeOracleConnection(
                new DatabaseIdentity("TESTDB", "INST1"),
                _ =>
                {
                    int call = Interlocked.Increment(ref conn1Calls);
                    if (call == 1)
                    {
                        return Task.FromResult<IReadOnlyList<OracleSessionInfo>>(new[]
                        {
                            new OracleSessionInfo(11, 111, "CONN1_USER", "ws-1", "app1.exe", "ACTIVE", null, "DISABLED", null)
                        });
                    }

                    staleStarted.Set();
                    return staleSource.Task;
                });

            var conn2 = new FakeOracleConnection(
                new DatabaseIdentity("TESTDB", "INST1"),
                _ => Task.FromResult<IReadOnlyList<OracleSessionInfo>>(new[]
                {
                    new OracleSessionInfo(99, 999, "CONN2_USER", "ws-2", "app2.exe", "ACTIVE", "sql99", "ENABLED", "/diag/99.trc")
                }));

            int openCount = 0;
            var connector = new FakeOracleConnector((_, _) =>
            {
                int current = Interlocked.Increment(ref openCount);
                return Task.FromResult<IOracleDatabaseConnection>(current == 1 ? conn1 : conn2);
            });

            using var vm = new MainViewModel(connector);

            await TestWait.WithTimeout(vm.ConnectAsync(SyntheticConnectionData.CreateSettings(), TimeSpan.FromSeconds(2)), 2000);
            await TestWait.WithTimeout(vm.LastRefreshTask, 2000);
            TestAssert.Equal(1, vm.Sessions.Count);
            vm.SessionsPanel.SelectedSession = vm.Sessions[0];

            Task<SessionQueryResult> staleRefresh = vm.RefreshSessionsAsync(TimeSpan.FromSeconds(5));
            TestAssert.True(staleStarted.Wait(2000), "Stale refresh should start on first connection.");

            await TestWait.WithTimeout(vm.DisconnectAsync(), 2000);
            TestAssert.Equal(0, vm.Sessions.Count);
            TestAssert.True(vm.SessionsPanel.SelectedSession is null, "Disconnect must clear selection.");

            await TestWait.WithTimeout(vm.ConnectAsync(SyntheticConnectionData.CreateSettings(), TimeSpan.FromSeconds(2)), 2000);
            await TestWait.WithTimeout(vm.LastRefreshTask, 2000);
            TestAssert.Equal(1, vm.Sessions.Count);
            TestAssert.Equal(99, vm.Sessions[0].Sid);
            vm.SessionsPanel.SelectedSession = vm.Sessions[0];

            staleSource.SetResult(new[]
            {
                new OracleSessionInfo(11, 111, "STALE_USER", "ws-stale", "stale.exe", "ACTIVE", null, "DISABLED", null)
            });
            SessionQueryResult staleResult = await TestWait.WithTimeout(staleRefresh, 2000);
            TestAssert.Equal(SessionQueryStatus.Stale, staleResult.Status);

            TestAssert.Equal(1, vm.Sessions.Count);
            TestAssert.Equal(99, vm.Sessions[0].Sid);
            TestAssert.Equal("CONN2_USER", vm.Sessions[0].Username);
            TestAssert.Equal(99, vm.SessionsPanel.SelectedSession!.Sid);
            TestAssert.True(!conn1.DisposedDuringListSessions, "Old connection must not be disposed while stale query executes.");
        });
    }

    public static void TestOfflineTraceFileSelectionPreservedDuringSessionsFlow()
    {
        SingleThreadTestContext.Run(async () =>
        {
            string fakePath = Path.Combine("C:\\synthetic", "sample_offline.trc");
            var connection = new FakeOracleConnection(
                new DatabaseIdentity("TESTDB", "INST1"),
                _ => Task.FromException<IReadOnlyList<OracleSessionInfo>>(
                    new InvalidOperationException("password=S3cret!Value")));
            var connector = new FakeOracleConnector((_, _) => Task.FromResult<IOracleDatabaseConnection>(connection));
            using var vm = new MainViewModel(connector);

            vm.SetSelectedTraceFile(fakePath);
            TestAssert.Equal("sample_offline.trc", vm.SelectedTraceFileName);

            await TestWait.WithTimeout(vm.ConnectAsync(SyntheticConnectionData.CreateSettings(), TimeSpan.FromSeconds(2)), 2000);
            SessionQueryResult failed = await TestWait.WithTimeout(vm.LastRefreshTask, 2000);
            TestAssert.Equal(SessionQueryStatus.Failed, failed.Status);
            TestAssert.Equal("sample_offline.trc", vm.SelectedTraceFileName);

            await TestWait.WithTimeout(vm.DisconnectAsync(), 2000);
            TestAssert.Equal("sample_offline.trc", vm.SelectedTraceFileName);
            TestAssert.True(vm.CanOpenTraceFile, "Offline trace file selection must remain enabled.");
        });
    }

    public static void TestSessionGridColumnsAndToolbarRefreshOnSta()
    {
        WpfStaHost.EnsureApplication();

        var sessionsView = new SessionsView();
        var toolbarView = new ToolbarView();
        var sessionsVm = new SessionsViewModel();
        var toolbarVm = new ToolbarViewModel();

        sessionsView.DataContext = sessionsVm;
        toolbarView.DataContext = toolbarVm;
        WpfStaHost.PumpDispatcher();

        DataGrid grid = WpfStaHost.RequireControl<DataGrid>(sessionsView, "SessionsDataGrid");
        TestAssert.Equal(9, grid.Columns.Count);
        TestAssert.Equal("SID", grid.Columns[0].Header);
        TestAssert.Equal("Serial #", grid.Columns[1].Header);
        TestAssert.Equal("Username", grid.Columns[2].Header);
        TestAssert.Equal("Machine", grid.Columns[3].Header);
        TestAssert.Equal("Program", grid.Columns[4].Header);
        TestAssert.Equal("Status", grid.Columns[5].Header);
        TestAssert.Equal("SQL ID", grid.Columns[6].Header);
        TestAssert.Equal("SQL trace", grid.Columns[7].Header);
        TestAssert.Equal("Trace file", grid.Columns[8].Header);

        Button refreshButton = WpfStaHost.RequireControl<Button>(toolbarView, "RefreshButton");
        TestAssert.True(ReferenceEquals(toolbarVm, refreshButton.DataContext), "Refresh should inherit the toolbar view model DataContext.");
        BindingExpression? isEnabledBinding = BindingOperations.GetBindingExpression(refreshButton, UIElement.IsEnabledProperty);
        TestAssert.True(isEnabledBinding is not null, "Refresh IsEnabled should be data-bound.");
        TestAssert.Equal(BindingStatus.Active, isEnabledBinding!.Status);
        TestAssert.True(!refreshButton.IsEnabled, "Refresh should be disabled while disconnected.");

        toolbarVm.UpdateConnectionState(true, false, false, new DatabaseIdentity("TESTDB", "INST1"));
        WpfStaHost.PumpDispatcher();
        TestAssert.Equal(BindingStatus.Active, isEnabledBinding!.Status);
        TestAssert.True(refreshButton.IsEnabled, "Refresh should be enabled when connected.");

        toolbarVm.UpdateRefreshState(true);
        WpfStaHost.PumpDispatcher();
        TestAssert.Equal(BindingStatus.Active, isEnabledBinding!.Status);
        TestAssert.True(!refreshButton.IsEnabled, "Refresh should be disabled while a refresh is in progress.");
    }
}

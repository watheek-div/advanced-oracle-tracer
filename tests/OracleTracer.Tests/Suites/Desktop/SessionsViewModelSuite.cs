using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.IO;
using System.Reflection;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Data;
using System.Windows.Media;
using System.Windows.Threading;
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
        TestAssert.Equal(10, grid.Columns.Count);
        TestAssert.Equal("SID", grid.Columns[0].Header);
        TestAssert.Equal("Serial #", grid.Columns[1].Header);
        TestAssert.Equal("Username", grid.Columns[2].Header);
        TestAssert.Equal("Machine", grid.Columns[3].Header);
        TestAssert.Equal("Program", grid.Columns[4].Header);
        TestAssert.Equal("Module", grid.Columns[5].Header);
        TestAssert.Equal("Status", grid.Columns[6].Header);
        TestAssert.Equal("SQL ID", grid.Columns[7].Header);
        TestAssert.Equal("SQL trace", grid.Columns[8].Header);
        TestAssert.Equal("Trace file", grid.Columns[9].Header);

        var moduleColumn = grid.Columns[5] as DataGridTextColumn
            ?? throw new Exception("Module column must be a DataGridTextColumn.");
        TestAssert.Equal("Module", moduleColumn.SortMemberPath);
        TestAssert.True(moduleColumn.CanUserSort && grid.CanUserSortColumns, "Module column must be sortable.");
        TestAssert.Equal("Module", (moduleColumn.Binding as Binding)?.Path?.Path);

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

    public static void TestModuleDisplaySearchSortNullLongAndRefresh()
    {
        const string longModule = "SyntheticEnterpriseBillingModule.NightlyReconciliationJob.v2_0123456789";
        var inst1 = new DatabaseIdentity("TESTDB", "INST1");
        var inst2 = new DatabaseIdentity("TESTDB", "INST2");
        var vm = new SessionsViewModel();
        vm.UpdateConnectionState(true, false, false, inst1);

        vm.ApplySessions(inst1, new[]
        {
            new OracleSessionInfo(10, 100, "ALICE", "ws-a", "app.exe", "ACTIVE", "sql1", "DISABLED", "/diag/a.trc", "DEDICATED", "  zeta.mod  "),
            new OracleSessionInfo(20, 200, "BOB", "ws-b", "app.exe", "INACTIVE", "sql2", "ENABLED", "/diag/b.trc", "DEDICATED", null),
            new OracleSessionInfo(30, 300, "CAROL", "ws-c", "worker.exe", "ACTIVE", "sql3", "DISABLED", null, "DEDICATED", "   "),
            new OracleSessionInfo(40, 400, "DAVE", "ws-d", "batch.exe", "ACTIVE", "sql4", "DISABLED", null, "DEDICATED", longModule),
            new OracleSessionInfo(50, 500, "EVE", "ws-e", "cli.exe", "KILLED", null, "DISABLED", null, "SHARED", "alpha.mod")
        });

        TestAssert.Equal(5, vm.VisibleSessionCount);
        TestAssert.Equal("zeta.mod", vm.Sessions[0].Module);
        TestAssert.Equal("zeta.mod", vm.Sessions[0].ModuleToolTip);
        TestAssert.Equal(string.Empty, vm.Sessions[1].Module);
        TestAssert.True(vm.Sessions[1].ModuleToolTip is null, "Null module must not show a tooltip.");
        TestAssert.Equal(string.Empty, vm.Sessions[2].Module);
        TestAssert.True(vm.Sessions[2].ModuleToolTip is null, "Whitespace module must not show a tooltip.");
        TestAssert.Equal(longModule, vm.Sessions[3].Module);
        TestAssert.Equal(longModule, vm.Sessions[3].ModuleToolTip);
        TestAssert.Equal("alpha.mod", vm.Sessions[4].Module);

        // Direct SessionRow with null! Module stays safe for tooltip and filtering.
        var nullRow = new SessionRow { Sid = 60, SerialNumber = 600, Status = "Active", Module = null! };
        TestAssert.True(nullRow.ModuleToolTip is null, "Direct null Module must not show a tooltip.");
        vm.Sessions.Add(nullRow);

        // Case-insensitive search matches Module and combines with status filter.
        vm.SelectedSession = vm.Sessions[0];
        vm.SessionSearchText = "NIGHTLYRECONCILIATION";
        TestAssert.Equal(1, vm.VisibleSessionCount);
        TestAssert.True(vm.SelectedSession is null, "Filtering out selected session via Module search must clear selection.");

        vm.SessionSearchText = "ALPHA";
        TestAssert.Equal(1, vm.VisibleSessionCount);
        vm.SelectedSessionStatus = "Active";
        TestAssert.Equal(0, vm.VisibleSessionCount);
        TestAssert.True(vm.CanFilterSessions, "Filters must stay enabled when Module search + status hides all rows.");
        vm.SelectedSessionStatus = "Killed";
        TestAssert.Equal(1, vm.VisibleSessionCount);

        // Reset filter and sort descending on Module; refresh must preserve sort, update Module, restore selection, and keep trace/server fields.
        vm.SelectedSessionStatus = "All statuses";
        vm.SessionSearchText = string.Empty;
        vm.SessionsView.SortDescriptions.Clear();
        vm.SessionsView.SortDescriptions.Add(new SortDescription(nameof(SessionRow.Module), ListSortDirection.Descending));
        vm.SessionsView.Refresh();

        List<string> descModulesBeforeRefresh = ReadVisibleModules(vm.SessionsView);
        TestAssert.Equal("zeta.mod", descModulesBeforeRefresh[0]);
        TestAssert.Equal(longModule, descModulesBeforeRefresh[1]);
        TestAssert.Equal("alpha.mod", descModulesBeforeRefresh[2]);

        vm.SelectedSession = vm.Sessions[0];
        vm.ApplySessions(inst1, new[]
        {
            new OracleSessionInfo(10, 100, "ALICE", "ws-a", "app.exe", "ACTIVE", "sql1b", "ENABLED", "/diag/a2.trc", "DEDICATED", "mid.mod"),
            new OracleSessionInfo(20, 200, "BOB", "ws-b", "app.exe", "INACTIVE", "sql2", "DISABLED", "/diag/b.trc", "DEDICATED", null),
            new OracleSessionInfo(40, 400, "DAVE", "ws-d", "batch.exe", "ACTIVE", "sql4", "DISABLED", null, "DEDICATED", longModule),
            new OracleSessionInfo(50, 500, "EVE", "ws-e", "cli.exe", "KILLED", null, "DISABLED", null, "SHARED", "alpha.mod")
        });

        TestAssert.True(vm.SelectedSession is not null, "Matching instance + SID + serial# should restore selection after Module update.");
        TestAssert.Equal(10, vm.SelectedSession!.Sid);
        TestAssert.Equal("mid.mod", vm.SelectedSession!.Module);
        TestAssert.Equal("Enabled", vm.SelectedSession!.SqlTrace);
        TestAssert.Equal("Dedicated", vm.SelectedSession!.Server);
        TestAssert.Equal("/diag/a2.trc", vm.SelectedSession!.TraceFile);

        List<string> descModulesAfterRefresh = ReadVisibleModules(vm.SessionsView);
        TestAssert.Equal(4, descModulesAfterRefresh.Count);
        TestAssert.Equal(longModule, descModulesAfterRefresh[0]);
        TestAssert.Equal("mid.mod", descModulesAfterRefresh[1]);
        TestAssert.Equal("alpha.mod", descModulesAfterRefresh[2]);
        TestAssert.Equal(string.Empty, descModulesAfterRefresh[3]);

        // Reused SID and cross-instance refresh still clear selection.
        vm.ApplySessions(inst1, new[]
        {
            new OracleSessionInfo(10, 101, "OTHER", "ws-x", "app.exe", "ACTIVE", null, "DISABLED", null, "DEDICATED", "mid.mod")
        });
        TestAssert.True(vm.SelectedSession is null, "Reused SID must clear selection even if Module matches.");

        vm.SelectedSession = vm.Sessions[0];
        vm.ApplySessions(inst2, new[]
        {
            new OracleSessionInfo(10, 101, "OTHER", "ws-x", "app.exe", "ACTIVE", null, "DISABLED", null, "DEDICATED", "mid.mod")
        });
        TestAssert.True(vm.SelectedSession is null, "Instance mismatch must clear selection even if Module matches.");
    }

    public static void TestModuleGridColumnTooltipSortThemesAndMinWidthOnSta()
    {
        WpfStaHost.EnsureApplication();
        SynchronizationContext? previousContext = SynchronizationContext.Current;
        SynchronizationContext.SetSynchronizationContext(
            new DispatcherSynchronizationContext(Dispatcher.CurrentDispatcher));

        MainViewModel? vm = null;
        MainWindow? window = null;
        try
        {
            const string longModule = "beta.long.synthetic.module.0123456789abcdefghijklmnopqrstuvwxyz";
            var identity = new DatabaseIdentity("TESTDB", "INST1");
            vm = new MainViewModel();
            vm.SessionsPanel.UpdateConnectionState(true, false, false, identity);
            vm.SessionsPanel.ApplySessions(identity, new[]
            {
                new OracleSessionInfo(10, 100, "ALICE", "ws-1", "app.exe", "ACTIVE", "sql1", "DISABLED", "/diag/a.trc", "DEDICATED", "zeta.mod"),
                new OracleSessionInfo(20, 200, "BOB", "ws-2", "worker.exe", "ACTIVE", "sql2", "ENABLED", "/diag/b.trc", "DEDICATED", null),
                new OracleSessionInfo(30, 300, "CAROL", "ws-3", "batch.exe", "INACTIVE", "sql3", "DISABLED", null, "DEDICATED", longModule),
                new OracleSessionInfo(40, 400, "DAVE", "ws-4", "cli.exe", "ACTIVE", null, "DISABLED", null, "DEDICATED", "alpha.mod")
            });

            window = new MainWindow(vm);
            ThemeManager.Apply(AppTheme.Light);
            LayoutWindowTemplate(window, 1280, 760);

            SessionsView sessionsView = WpfStaHost.RequireControl<SessionsView>(window, "SessionsView");
            DataGrid grid = WpfStaHost.RequireControl<DataGrid>(sessionsView, "SessionsDataGrid");
            TextBox searchBox = WpfStaHost.RequireControl<TextBox>(sessionsView, "SessionsSearchTextBox");
            TextBlock placeholder = WpfStaHost.RequireControl<TextBlock>(sessionsView, "SessionsSearchPlaceholderTextBlock");
            ComboBox statusCombo = WpfStaHost.RequireControl<ComboBox>(sessionsView, "SessionStatusComboBox");

            TestAssert.Equal(10, grid.Columns.Count);
            DataGridColumn programColumn = grid.Columns[4];
            var moduleColumn = grid.Columns[5] as DataGridTextColumn
                ?? throw new Exception("Column 5 must be Module DataGridTextColumn.");
            DataGridColumn statusColumn = grid.Columns[6];
            TestAssert.Equal("Program", programColumn.Header);
            TestAssert.Equal("Module", moduleColumn.Header);
            TestAssert.Equal("Status", statusColumn.Header);
            TestAssert.Equal(4, programColumn.DisplayIndex);
            TestAssert.Equal(5, moduleColumn.DisplayIndex);
            TestAssert.Equal(6, statusColumn.DisplayIndex);
            TestAssert.Equal("Module", moduleColumn.SortMemberPath);
            TestAssert.True(moduleColumn.CanUserSort && grid.CanUserSortColumns, "Module column must support header sorting.");
            TestAssert.Equal("Module", (moduleColumn.Binding as Binding)?.Path?.Path);

            // Search hint and tooltip include Module.
            TestAssert.True(placeholder.Text.IndexOf("module", StringComparison.OrdinalIgnoreCase) >= 0,
                "Search placeholder hint must mention module.");
            var searchBorder = searchBox.Parent is Grid searchGrid ? searchGrid.Parent as Border : null;
            TestAssert.True(searchBorder is not null, "Search box must sit inside its styled Border.");
            TestAssert.True((searchBorder!.ToolTip as string)?.IndexOf("module", StringComparison.OrdinalIgnoreCase) >= 0,
                "Search box tooltip must mention module.");
            AssertInsideElement(placeholder, searchBorder, "Search placeholder at 1280x760");

            // Header sorting ascending and descending via DataGridColumnHeader.OnClick.
            DataGridColumnHeader programHeader = FindColumnHeader(grid, "Program")
                ?? throw new Exception("Program column header was not realized.");
            DataGridColumnHeader moduleHeader = FindColumnHeader(grid, "Module")
                ?? throw new Exception("Module column header was not realized.");
            DataGridColumnHeader statusHeader = FindColumnHeader(grid, "Status")
                ?? throw new Exception("Status column header was not realized.");
            AssertNoOverlap(GetBounds(programHeader, grid), GetBounds(moduleHeader, grid), "Program vs Module headers");
            AssertNoOverlap(GetBounds(moduleHeader, grid), GetBounds(statusHeader, grid), "Module vs Status headers");

            InvokeHeader(grid, moduleHeader);
            TestAssert.Equal(ListSortDirection.Ascending, moduleColumn.SortDirection);
            var ascArrow = moduleHeader.Template?.FindName("SortArrow", moduleHeader) as System.Windows.Shapes.Path;
            TestAssert.True(ascArrow is not null && ascArrow.Visibility == Visibility.Visible, "Sort arrow must show for ascending Module sort.");
            List<string> ascModules = ReadVisibleModules(grid.Items);
            TestAssert.Equal(string.Empty, ascModules[0]);
            TestAssert.Equal("alpha.mod", ascModules[1]);
            TestAssert.Equal(longModule, ascModules[2]);
            TestAssert.Equal("zeta.mod", ascModules[3]);

            InvokeHeader(grid, moduleHeader);
            TestAssert.Equal(ListSortDirection.Descending, moduleColumn.SortDirection);
            var descArrow = moduleHeader.Template?.FindName("SortArrow", moduleHeader) as System.Windows.Shapes.Path;
            TestAssert.True(descArrow is not null && descArrow.Visibility == Visibility.Visible, "Sort arrow must show for descending Module sort.");
            List<string> descModules = ReadVisibleModules(grid.Items);
            TestAssert.Equal("zeta.mod", descModules[0]);
            TestAssert.Equal(longModule, descModules[1]);
            TestAssert.Equal("alpha.mod", descModules[2]);
            TestAssert.Equal(string.Empty, descModules[3]);

            // Plain text, ellipsis, tooltips, and both Light & Dark theme colors on realized Module cells.
            foreach (AppTheme theme in new[] { AppTheme.Light, AppTheme.Dark })
            {
                ThemeManager.Apply(theme);
                LayoutWindowTemplate(window, 1280, 760);
                TestAssert.True(grid.ActualWidth > 0 && grid.ActualHeight > 0, theme + ": SessionsDataGrid must lay out visibly at 1280x760.");

                var expectedFg = Application.Current.TryFindResource("TextPrimaryBrush") as SolidColorBrush
                    ?? throw new Exception("Missing TextPrimaryBrush for " + theme);

                DataGridRow longRow = RealizeRow(grid, 1, theme + " long module row");
                var longCell = moduleColumn.GetCellContent(longRow) as TextBlock
                    ?? throw new Exception(theme + ": long Module cell must render a TextBlock.");
                TestAssert.Equal(longModule, longCell.Text);
                TestAssert.Equal(longModule, longCell.ToolTip as string);
                TestAssert.Equal(TextTrimming.CharacterEllipsis, longCell.TextTrimming);
                TestAssert.True(longCell.Background is null, theme + ": Module cell must stay plain text without badge background.");
                TestAssert.True(longCell.Effect is null, theme + ": Module cell must not use glow/effects.");
                TestAssert.True(!(longCell.Foreground is GradientBrush), theme + ": Module cell must not use gradients.");
                TestAssert.Equal(expectedFg.Color, ((SolidColorBrush)longCell.Foreground).Color);

                DataGridRow emptyRow = RealizeRow(grid, 3, theme + " empty module row");
                var emptyCell = moduleColumn.GetCellContent(emptyRow) as TextBlock
                    ?? throw new Exception(theme + ": empty Module cell must render a TextBlock.");
                TestAssert.Equal(string.Empty, emptyCell.Text);
                TestAssert.True(emptyCell.ToolTip is null, theme + ": empty Module cell must not show an empty tooltip.");
                TestAssert.Equal(TextTrimming.CharacterEllipsis, emptyCell.TextTrimming);
                TestAssert.Equal(expectedFg.Color, ((SolidColorBrush)emptyCell.Foreground).Color);

                // Minimum window size (760x460) layout sanity in both themes (consistent with MainWindow MinWidth/MinHeight and SessionsView fixed strip height).
                TestAssert.Equal(760d, window.MinWidth);
                TestAssert.Equal(460d, window.MinHeight);
                LayoutWindowTemplate(window, 760, 460);
                TestAssert.True(
                    sessionsView.ActualWidth > 0 && sessionsView.ActualHeight > 0 && grid.ActualWidth > 0,
                    theme + ": SessionsView and SessionsDataGrid width must lay out visibly at 760x460.");
                TestAssert.Equal(5, moduleColumn.DisplayIndex);
                AssertInsideElement(placeholder, searchBorder, theme + " search placeholder at 760x460");
                AssertNoOverlap(
                    GetBounds(searchBorder, sessionsView),
                    GetBounds(statusCombo, sessionsView),
                    theme + " search box vs status filter at 760x460");
            }
        }
        finally
        {
            window?.Close();
            vm?.Dispose();
            ThemeManager.Apply(AppTheme.Light);
            SynchronizationContext.SetSynchronizationContext(previousContext);
        }
    }

    private static List<string> ReadVisibleModules(System.Collections.IEnumerable items)
    {
        var result = new List<string>();
        foreach (object item in items)
        {
            if (item is SessionRow row)
            {
                result.Add(row.Module ?? string.Empty);
            }
        }

        return result;
    }

    private static void InvokeHeader(DataGrid grid, DataGridColumnHeader header)
    {
        MethodInfo onClick = typeof(DataGridColumnHeader).GetMethod(
            "OnClick",
            BindingFlags.NonPublic | BindingFlags.Instance,
            null,
            Type.EmptyTypes,
            null)
            ?? throw new Exception("DataGridColumnHeader.OnClick() was not found.");

        onClick.Invoke(header, Array.Empty<object>());
        WpfStaHost.PumpDispatcher();
        grid.UpdateLayout();
    }

    private static DataGridColumnHeader? FindColumnHeader(DependencyObject root, string headerText)
    {
        if (root is DataGridColumnHeader header &&
            string.Equals(header.Content as string, headerText, StringComparison.Ordinal))
        {
            return header;
        }

        int count = VisualTreeHelper.GetChildrenCount(root);
        for (int i = 0; i < count; i++)
        {
            DataGridColumnHeader? found = FindColumnHeader(VisualTreeHelper.GetChild(root, i), headerText);
            if (found is not null)
            {
                return found;
            }
        }

        return null;
    }

    private static DataGridRow RealizeRow(DataGrid grid, int rowIndex, string context)
    {
        grid.ApplyTemplate();
        grid.UpdateLayout();
        var row = grid.ItemContainerGenerator.ContainerFromIndex(rowIndex) as DataGridRow;
        if (row is null)
        {
            grid.ScrollIntoView(grid.Items[rowIndex]);
            grid.UpdateLayout();
            WpfStaHost.PumpDispatcher();
            grid.UpdateLayout();
            row = grid.ItemContainerGenerator.ContainerFromIndex(rowIndex) as DataGridRow;
        }

        row = row ?? throw new Exception(context + ": DataGridRow " + rowIndex + " was not generated.");
        row.ApplyTemplate();
        grid.UpdateLayout();
        return row;
    }

    private static void LayoutWindowTemplate(Window window, double width, double height)
    {
        void Pass()
        {
            window.ApplyTemplate();
            if (VisualTreeHelper.GetChildrenCount(window) > 0 &&
                VisualTreeHelper.GetChild(window, 0) is FrameworkElement root)
            {
                root.Measure(new Size(width, height));
                root.Arrange(new Rect(0, 0, width, height));
                root.UpdateLayout();
            }
        }

        Pass();
        WpfStaHost.PumpDispatcher();
        Pass();
    }

    private static Rect GetBounds(FrameworkElement element, Visual ancestor) =>
        element.TransformToAncestor(ancestor)
            .TransformBounds(new Rect(0, 0, element.ActualWidth, element.ActualHeight));

    private static void AssertInsideElement(FrameworkElement inner, FrameworkElement outer, string context)
    {
        Rect rect = GetBounds(inner, outer);
        TestAssert.True(
            rect.Left >= -0.5 &&
            rect.Top >= -0.5 &&
            rect.Right <= outer.ActualWidth + 0.5 &&
            rect.Bottom <= outer.ActualHeight + 0.5,
            context + " clipped outside bounds (" + outer.ActualWidth + "x" + outer.ActualHeight + "): " + rect + ".");
    }

    private static void AssertNoOverlap(Rect a, Rect b, string context)
    {
        Rect overlap = Rect.Intersect(a, b);
        TestAssert.True(
            overlap.IsEmpty || overlap.Width <= 0.5 || overlap.Height <= 0.5,
            context + " overlap detected: " + a + " vs " + b + ".");
    }
}

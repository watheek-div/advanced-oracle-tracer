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
using OracleTracer.Features.TracePaths;
using OracleTracer.Paths;
using OracleTracer.Sessions;
using OracleTracer.Tests.Support;
using OracleTracer.Tests.TestDoubles.Desktop;
using OracleTracer.Tests.TestDoubles.Oracle;
using OracleTracer.Tests.TestDoubles.Paths;

namespace OracleTracer.Tests.Suites.Desktop;

internal static class SessionTracePathViewModelSuite
{
    public static void TestStaleSelectionDisconnectAndRetryWithoutBlocking()
    {
        SingleThreadTestContext.Run(async () =>
        {
            using var firstStarted = new ManualResetEventSlim(false);
            using var releaseFirst = new ManualResetEventSlim(false);
            int attempt = 0;

            var probe = new FakeTraceFileProbe((path, _) =>
            {
                if (path.IndexOf("ora_10.trc", StringComparison.OrdinalIgnoreCase) >= 0)
                {
                    firstStarted.Set();
                    releaseFirst.Wait(5000);
                    return TraceFileProbeResult.AccessDenied();
                }

                if (path.IndexOf("ora_20.trc", StringComparison.OrdinalIgnoreCase) >= 0)
                {
                    int current = Interlocked.Increment(ref attempt);
                    return current == 1
                        ? TraceFileProbeResult.NotYetCreated()
                        : TraceFileProbeResult.Accessible(2048);
                }

                return TraceFileProbeResult.Missing();
            });

            var policy = new TracePathAccessPolicy(
                false,
                new[] { TracePathMapping.Create("/u01/trace", @"Z:\trace") });

            using var vm = new SessionTracePathViewModel(probe);
            await TestWait.WithTimeout(vm.ApplyPolicyAsync(policy), 2000);

            var sessionA = new SessionRow
            {
                DatabaseName = "TESTDB",
                InstanceName = "INST1",
                Sid = 10,
                SerialNumber = 100,
                Server = "Dedicated",
                TraceFile = "/u01/trace/ora_10.trc"
            };
            var sessionB = new SessionRow
            {
                DatabaseName = "TESTDB",
                InstanceName = "INST1",
                Sid = 20,
                SerialNumber = 200,
                Server = "Dedicated",
                TraceFile = "/u01/trace/ora_20.trc"
            };

            Task<TracePathResolutionResult> taskA = vm.UpdateSelectedSessionAsync(sessionA);
            TestAssert.True(firstStarted.Wait(2000), "Session A probe should start.");
            TestAssert.True(vm.IsResolving, "ViewModel should report resolving while session A probe runs.");
            TestAssert.Equal("/u01/trace/ora_10.trc", vm.OriginalPath);

            // Switch selection to session B while session A is still blocked.
            TracePathResolutionResult resultB1 = await TestWait.WithTimeout(vm.UpdateSelectedSessionAsync(sessionB), 2000);
            TestAssert.Equal(TracePathResolutionStatus.NotYetCreated, resultB1.Status);
            TestAssert.Equal("/u01/trace/ora_20.trc", vm.OriginalPath);
            TestAssert.True(vm.CanRetry, "Not-yet-created file should enable Retry.");

            // Unblock stale session A probe; it must never overwrite session B.
            releaseFirst.Set();
            TracePathResolutionResult staleA = await TestWait.WithTimeout(taskA, 2000);
            TestAssert.Equal(TracePathResolutionStatus.Canceled, staleA.Status);
            TestAssert.Equal("/u01/trace/ora_20.trc", vm.OriginalPath);
            TestAssert.Equal(TracePathResolutionStatus.NotYetCreated, vm.CurrentResult.Status);

            // Explicit retry succeeds without blocking UI context.
            TracePathResolutionResult retryB = await TestWait.WithTimeout(vm.RetryAsync(), 2000);
            TestAssert.Equal(TracePathResolutionStatus.Resolved, retryB.Status);
            TestAssert.Equal(@"Z:\trace\ora_20.trc", vm.ResolvedPath);
            TestAssert.True(vm.IsStatusResolved, "Resolved status flag should be true.");

            // Same identity/server/path does not re-probe unnecessarily.
            int countBefore = probe.CallCount;
            var sessionBSame = new SessionRow
            {
                DatabaseName = "TESTDB",
                InstanceName = "INST1",
                Sid = 20,
                SerialNumber = 200,
                Server = "Dedicated",
                TraceFile = "/u01/trace/ora_20.trc"
            };
            await TestWait.WithTimeout(vm.UpdateSelectedSessionAsync(sessionBSame), 2000);
            TestAssert.Equal(countBefore, probe.CallCount);

            // Updated trace path for same SID/serial triggers re-resolution.
            var sessionBUpdated = new SessionRow
            {
                DatabaseName = "TESTDB",
                InstanceName = "INST1",
                Sid = 20,
                SerialNumber = 200,
                Server = "Dedicated",
                TraceFile = "/u01/trace/ora_20_new.trc"
            };
            TracePathResolutionResult updatedRes = await TestWait.WithTimeout(vm.UpdateSelectedSessionAsync(sessionBUpdated), 2000);
            TestAssert.Equal(TracePathResolutionStatus.Missing, updatedRes.Status);
            TestAssert.Equal(countBefore + 1, probe.CallCount);

            // Clear resets state completely.
            vm.Clear();
            TestAssert.Equal(TracePathResolutionStatus.NoSessionSelected, vm.CurrentResult.Status);
            TestAssert.Equal(string.Empty, vm.OriginalPath);
            TestAssert.True(!vm.CanCopyOriginalPath, "Copy path should be disabled when cleared.");
            TestAssert.True(!vm.CanRetry, "Retry should be disabled when cleared.");
        });
    }

    public static void TestManualOpenTrcPreservedWithSessionTraceResolution()
    {
        SingleThreadTestContext.Run(async () =>
        {
            var probe = new FakeTraceFileProbe((_, _) => TraceFileProbeResult.Accessible(1024));
            var connection = new FakeOracleConnection(
                new DatabaseIdentity("TESTDB", "INST1"),
                _ => Task.FromResult<IReadOnlyList<OracleSessionInfo>>(new[]
                {
                    new OracleSessionInfo(
                        33, 330, "APP", "ws-1", "app.exe", "ACTIVE", "sql33", "ENABLED",
                        "/u01/trace/ora_33.trc", "DEDICATED")
                }));
            var connector = new FakeOracleConnector((_, _) => Task.FromResult<IOracleDatabaseConnection>(connection));
            using var vm = new MainViewModel(connector, probe);

            string manualPath = Path.Combine(@"C:\synthetic", "manual_open.trc");
            vm.SetSelectedTraceFile(manualPath);
            TestAssert.Equal("manual_open.trc", vm.SelectedTraceFileName);

            await TestWait.WithTimeout(vm.ConnectAsync(SyntheticConnectionData.CreateSettings(), TimeSpan.FromSeconds(2)), 2000);
            var policy = new TracePathAccessPolicy(
                false,
                new[] { TracePathMapping.Create("/u01/trace", @"Z:\trace") });
            await TestWait.WithTimeout(vm.ApplyTracePathPolicyAsync(policy), 2000);
            await TestWait.WithTimeout(vm.LastRefreshTask, 2000);
            TestAssert.Equal(1, vm.Sessions.Count);

            vm.SessionsPanel.SelectedSession = vm.Sessions[0];
            TracePathResolutionResult resolved = await TestWait.WithTimeout(vm.SessionsPanel.TracePathPanel.LastResolutionTask, 2000);
            TestAssert.Equal(TracePathResolutionStatus.Resolved, resolved.Status);
            TestAssert.Equal("/u01/trace/ora_33.trc", vm.GetSelectedOriginalTracePath());
            TestAssert.Equal("manual_open.trc", vm.SelectedTraceFileName);

            await TestWait.WithTimeout(vm.DisconnectAsync(), 2000);
            TestAssert.Equal(TracePathResolutionStatus.NoSessionSelected, vm.SessionsPanel.TracePathPanel.CurrentResult.Status);
            TestAssert.Equal("manual_open.trc", vm.SelectedTraceFileName);
            TestAssert.True(vm.CanOpenTraceFile, "Manual Open .trc must stay enabled.");
        });
    }

    public static void TestMappingDialogViewModelValidation()
    {
        var vm = new TracePathMappingDialogViewModel(Array.Empty<TracePathMapping>());
        TestAssert.Equal(0, vm.MappingCount);

        TestAssert.True(
            !vm.TryAddMapping("/u01/trace/../bad", @"Z:\trace", out TracePathMappingField badServerField),
            "Traversal in server directory must fail.");
        TestAssert.Equal(TracePathMappingField.ServerDirectory, badServerField);

        TestAssert.True(
            !vm.TryAddMapping("/u01/trace", "/mnt/linux_target", out TracePathMappingField badTargetField),
            "Linux target directory must fail.");
        TestAssert.Equal(TracePathMappingField.TargetDirectory, badTargetField);

        TestAssert.True(
            !vm.TryAddMapping("/u01/trace", @"\\server.example.test\C$\trace", out TracePathMappingField adminShareField),
            "Administrative share target must fail.");
        TestAssert.Equal(TracePathMappingField.TargetDirectory, adminShareField);

        TestAssert.True(vm.TryAddMapping("/u01/trace", @"Z:\trace", out _), "Valid mapping should succeed.");
        TestAssert.Equal(1, vm.MappingCount);

        TestAssert.True(!vm.TryAddMapping("/u01/trace/", @"Z:\other", out _), "Conflicting duplicate mapping must fail.");
        TestAssert.True(!vm.TryAddMapping("/u01/trace", @"z:/TRACE/", out _), "Identical duplicate mapping must fail.");

        TestAssert.True(
            !vm.TrySave("/u02/pending", string.Empty, out TracePathMappingField pendingField),
            "Pending un-added text must block Save.");
        TestAssert.Equal(TracePathMappingField.TargetDirectory, pendingField);

        TestAssert.True(vm.TrySave(string.Empty, string.Empty, out _), "Save with clean fields should succeed.");
        TestAssert.Equal(TracePathAccessMode.PathMapping, vm.ResultPolicy.Mode);
        TestAssert.True(!vm.ResultPolicy.AllowDirectLocalAccess, "Path mapping dialog result must never enable local access.");
        TestAssert.Equal(1, vm.ResultMappings.Count);
        TestAssert.Equal(1, vm.ResultPolicy.Mappings.Count);

        TestAssert.True(vm.RemoveSelectedMapping(), "Removing selected mapping should succeed.");
        TestAssert.Equal(0, vm.MappingCount);
    }

    public static void TestSessionsTracePathStripAndMappingDialogOnSta()
    {
        WpfStaHost.EnsureApplication();

        var probe = new FakeTraceFileProbe((_, _) => TraceFileProbeResult.AccessDenied());
        var sessionsVm = new SessionsViewModel(probe);
        var sessionsView = new SessionsView { DataContext = sessionsVm };
        WpfStaHost.PumpDispatcher();

        // Keep exact 10 columns intact in SessionsDataGrid.
        DataGrid grid = WpfStaHost.RequireControl<DataGrid>(sessionsView, "SessionsDataGrid");
        TestAssert.Equal(10, grid.Columns.Count);

        TextBox originalPathBox = WpfStaHost.RequireControl<TextBox>(sessionsView, "OriginalTracePathTextBox");
        TextBox statusBox = WpfStaHost.RequireControl<TextBox>(sessionsView, "TracePathStatusTextBox");
        Button copyButton = WpfStaHost.RequireControl<Button>(sessionsView, "CopyTracePathButton");
        Button retryButton = WpfStaHost.RequireControl<Button>(sessionsView, "RetryTracePathButton");
        ComboBox accessCombo = WpfStaHost.RequireControl<ComboBox>(sessionsView, "TraceAccessComboBox");
        TextBlock placeholder = WpfStaHost.RequireControl<TextBlock>(sessionsView, "TraceAccessPlaceholderTextBlock");
        Button configureButton = WpfStaHost.RequireControl<Button>(sessionsView, "ConfigureTraceAccessButton");

        TestAssert.True(sessionsView.FindName("AllowDirectLocalAccessCheckBox") is null, "Legacy checkbox must be removed.");
        TestAssert.True(sessionsView.FindName("PathMappingButton") is null, "Standalone Path mapping button must be removed.");
        TestAssert.True(originalPathBox.IsReadOnly, "Original trace path must be read-only.");
        TestAssert.True(statusBox.IsReadOnly, "Status text must be read-only.");
        TestAssert.True(!copyButton.IsEnabled, "Copy path must be disabled with no selection.");
        TestAssert.True(!retryButton.IsEnabled, "Retry must be disabled with no selection.");
        TestAssert.True(!accessCombo.IsEnabled, "Trace access selector must be disabled while disconnected.");
        TestAssert.True(accessCombo.SelectedItem is null, "Trace access selector must start unselected.");
        TestAssert.Equal(Visibility.Visible, placeholder.Visibility);
        TestAssert.Equal(Visibility.Collapsed, configureButton.Visibility);
        TestAssert.Equal(2, accessCombo.Items.Count);

        BindingExpression? originalBinding = BindingOperations.GetBindingExpression(originalPathBox, TextBox.TextProperty);
        TestAssert.True(originalBinding is not null && originalBinding.Status == BindingStatus.Active, "OriginalPathTextBox binding must be active.");

        var identity = new DatabaseIdentity("TESTDB", "INST1");
        var endpoint = new TracePathConnectionEndpoint("db.example.test", 1521, OracleIdentifierKind.ServiceName, "ORCL");
        sessionsVm.UpdateConnectionState(true, false, false, identity, endpoint);
        var mappings = new[] { TracePathMapping.Create("/u01/trace", @"Z:\trace") };
        sessionsVm.TracePathPanel.ApplyMappingsAsync(mappings).GetAwaiter().GetResult();
        WpfStaHost.PumpDispatcher();
        TestAssert.Equal(Visibility.Visible, configureButton.Visibility);
        TestAssert.Equal(Visibility.Collapsed, placeholder.Visibility);

        sessionsVm.ApplySessions(identity, new[]
        {
            new OracleSessionInfo(50, 500, "APP", "ws", "app.exe", "ACTIVE", null, "ENABLED", "/u01/trace/ora_50.trc", "DEDICATED")
        });
        sessionsVm.SelectedSession = sessionsVm.Sessions[0];
        DateTime deadlineUtc = DateTime.UtcNow.AddSeconds(2);
        while (!sessionsVm.TracePathPanel.LastResolutionTask.IsCompleted)
        {
            if (DateTime.UtcNow >= deadlineUtc)
            {
                throw new Exception("Timed out waiting for trace path resolution on STA.");
            }

            WpfStaHost.PumpDispatcher(System.Windows.Threading.DispatcherPriority.Background);
            Thread.Sleep(5);
        }

        sessionsVm.TracePathPanel.LastResolutionTask.GetAwaiter().GetResult();
        WpfStaHost.PumpDispatcher();

        TestAssert.Equal("/u01/trace/ora_50.trc", originalPathBox.Text);
        TestAssert.True(copyButton.IsEnabled, "Copy path should enable once original path is present.");
        TestAssert.True(retryButton.IsEnabled, "Retry should enable on access denied.");
        TestAssert.True(statusBox.Text.IndexOf("Access denied", StringComparison.OrdinalIgnoreCase) >= 0, "Status should report access denied.");

        sessionsVm.TracePathPanel.Dispose();

        // Modal dialog creates and validates on STA without the duplicate checkbox.
        var dialog = new TracePathMappingDialog(mappings);
        try
        {
            TestAssert.True(dialog.FindName("AllowDirectLocalAccessCheckBox") is null,
                "Mapping editor must not contain the duplicate direct local access checkbox.");
            TextBox serverBox = WpfStaHost.RequireControl<TextBox>(dialog, "ServerDirectoryTextBox");
            TextBox targetBox = WpfStaHost.RequireControl<TextBox>(dialog, "TargetDirectoryTextBox");
            Button addButton = WpfStaHost.RequireControl<Button>(dialog, "AddMappingButton");
            TextBlock errorBlock = WpfStaHost.RequireControl<TextBlock>(dialog, "ValidationErrorTextBlock");

            serverBox.Text = "/u02/trace/../bad";
            targetBox.Text = @"Z:\bad";
            addButton.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            TestAssert.Equal(Visibility.Visible, errorBlock.Visibility);
            TestAssert.True(errorBlock.Text.Length > 0, "Validation error should be displayed.");
        }
        finally
        {
            dialog.Close();
        }
    }
}

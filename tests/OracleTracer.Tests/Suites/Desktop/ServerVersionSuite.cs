using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;
using System.Windows.Threading;
using OracleTracer.Connection;
using OracleTracer.Features.Sessions;
using OracleTracer.Features.Toolbar;
using OracleTracer.Paths;
using OracleTracer.Sessions;
using OracleTracer.Tests.Support;
using OracleTracer.Tests.TestDoubles.Desktop;
using OracleTracer.Tests.TestDoubles.Oracle;
using OracleTracer.Tracing;

namespace OracleTracer.Tests.Suites.Desktop;

internal static class ServerVersionSuite
{
    public static void TestDatabaseIdentityVersionsAndMissingMetadata()
    {
        var defaultIdentity = new DatabaseIdentity("TESTDB", "INST1");
        TestAssert.Equal("TESTDB (INST1)", defaultIdentity.DisplayText);
        TestAssert.True(defaultIdentity.ServerVersion is null, "Two-argument DatabaseIdentity must leave ServerVersion null.");

        string[] validVersions =
        {
            "11.2.0.4.0",
            "12.2.0.1.0",
            "19.21.0.0.0",
            "21.3.0.0.0",
            "23.4.0.24.05",
            "11.2"
        };

        foreach (string version in validVersions)
        {
            var identity = new DatabaseIdentity("TESTDB", "INST1", "  " + version + "\r\n");
            TestAssert.Equal(version, identity.ServerVersion);
            TestAssert.Equal("TESTDB (INST1)", identity.DisplayText);
            AssertNoMarketingVersion(identity.ServerVersion, "DatabaseIdentity.ServerVersion");
        }

        string?[] missingOrInvalid =
        {
            null,
            string.Empty,
            "   ",
            "Oracle 11g R2",
            "19c",
            "23ai",
            "11.2.0.4.0 Production",
            "11..2",
            ".11.2",
            "11.2.",
            "19",
            "Unknown",
            "19.21.0.0.0-alpha"
        };

        foreach (string? raw in missingOrInvalid)
        {
            var identity = new DatabaseIdentity("TESTDB", "INST1", raw);
            TestAssert.True(identity.ServerVersion is null, "Missing or non-numeric version metadata must normalize to null. Input: " + (raw ?? "<null>"));
            TestAssert.Equal("TESTDB (INST1)", identity.DisplayText);
        }
    }

    public static void TestFixedVersionMentionsRemovedFromRuntimeUiAndErrorGuidance()
    {
        var toolbar = new ToolbarViewModel();
        TestAssert.Equal("Disconnected", toolbar.ConnectionStatusText);
        TestAssert.Equal(string.Empty, toolbar.ServerVersionText);
        TestAssert.True(!toolbar.HasServerVersion, "Disconnected toolbar must not report a server version.");
        TestAssert.True(toolbar.ServerVersionToolTip is null, "Disconnected toolbar must not expose a server version tooltip.");
        AssertNoFixedVersion(toolbar.ConnectButtonToolTip, "ToolbarViewModel.ConnectButtonToolTip");
        AssertNoFixedVersion(toolbar.ConnectionStatusText, "ToolbarViewModel.ConnectionStatusText");

        var sessions = new SessionsViewModel();
        AssertNoFixedVersion(sessions.SessionsEmptyTitle, "SessionsViewModel.SessionsEmptyTitle");
        AssertNoFixedVersion(sessions.SessionsEmptyDescription, "SessionsViewModel.SessionsEmptyDescription");

        string ora6550 = OracleConnectionErrorMapper.MapTraceControlOracleNumber(6550, "start trace");
        TestAssert.True(ora6550.IndexOf("ORA-06550", StringComparison.Ordinal) >= 0, "ORA-06550 mapping must keep the Oracle error code.");
        TestAssert.True(ora6550.IndexOf("DBMS_MONITOR", StringComparison.Ordinal) >= 0, "ORA-06550 mapping must keep DBMS_MONITOR guidance.");
        AssertNoFixedVersion(ora6550, "ORA-06550 trace control error message");

        AssertNoFixedVersion(OracleConnectionErrorMapper.MapOracleNumber(1017), "ORA-01017 connection error");
        AssertNoFixedVersion(OracleConnectionErrorMapper.MapSessionQueryOracleNumber(942), "ORA-00942 session query error");
    }

    public static void TestConnectionTransitionsClearAndReplaceServerVersion()
    {
        SingleThreadTestContext.Run(async () =>
        {
            using var releaseClose1 = new ManualResetEventSlim(false);
            TaskCompletionSource<IOracleDatabaseConnection>? pendingOpen = null;
            int step = 0;

            var conn1 = new BlockingCloseConnection(
                new DatabaseIdentity("DB1", "INST1", "11.2.0.4.0"),
                releaseClose1,
                5000);
            var conn2 = new FakeOracleConnection(new DatabaseIdentity("DB2", "INST2", "19.21.0.0.0"));
            var conn3 = new FakeOracleConnection(new DatabaseIdentity("DB3", "INST3", "23.4.0.24.05"));
            var conn4 = new FakeOracleConnection(
                new DatabaseIdentity("DB4", "INST4", null),
                _ => Task.FromResult<IReadOnlyList<OracleSessionInfo>>(new[]
                {
                    new OracleSessionInfo(10, 100, "APP_USER", "ws-1", "app.exe", "ACTIVE", null, "DISABLED", null, "DEDICATED")
                }));

            var connector = new FakeOracleConnector((_, _) =>
            {
                int current = Interlocked.Increment(ref step);
                return current switch
                {
                    1 => pendingOpen!.Task,
                    2 => Task.FromException<IOracleDatabaseConnection>(new InvalidOperationException("password=S3cret!Value")),
                    3 => Task.FromResult<IOracleDatabaseConnection>(conn2),
                    4 => Task.FromResult<IOracleDatabaseConnection>(conn3),
                    5 => Task.FromResult<IOracleDatabaseConnection>(conn4),
                    _ => pendingOpen!.Task
                };
            });

            using var vm = new MainViewModel(connector);

            // Disconnected initially.
            TestAssert.Equal("Disconnected", vm.ConnectionStatusText);
            TestAssert.Equal(string.Empty, vm.Toolbar.ServerVersionText);
            TestAssert.True(!vm.Toolbar.HasServerVersion, "Initial disconnected state must not have a version.");

            // Connecting transient status has no version.
            pendingOpen = new TaskCompletionSource<IOracleDatabaseConnection>(TaskCreationOptions.RunContinuationsAsynchronously);
            Task<ConnectionAttemptResult> firstConnect = vm.ConnectAsync(
                SyntheticConnectionData.CreateSettings(),
                TimeSpan.FromSeconds(5));
            TestAssert.Equal("Connecting…", vm.Toolbar.ConnectionStatusText);
            TestAssert.Equal(string.Empty, vm.Toolbar.ServerVersionText);
            TestAssert.True(!vm.Toolbar.HasServerVersion, "Connecting state must not show a version.");

            // Complete connect with 11.2.0.4.0.
            pendingOpen.SetResult(conn1);
            ConnectionAttemptResult res1 = await TestWait.WithTimeout(firstConnect, 2000);
            TestAssert.Equal(ConnectionAttemptStatus.Success, res1.Status);
            await TestWait.WithTimeout(vm.LastRefreshTask, 2000);
            TestAssert.Equal("11.2.0.4.0", vm.Toolbar.ServerVersionText);
            TestAssert.True(vm.Toolbar.HasServerVersion, "Connected toolbar must expose reported numeric version.");
            TestAssert.Equal("Connected: DB1 (INST1)", vm.Toolbar.ConnectionStatusText);
            TestAssert.Equal("Connected: DB1 (INST1)", vm.ConnectionStatusText);
            TestAssert.Equal("Connected to DB1 (INST1).", res1.Message);
            TestAssert.True(
                vm.Toolbar.ServerVersionToolTip is not null &&
                vm.Toolbar.ServerVersionToolTip.IndexOf("11.2.0.4.0", StringComparison.Ordinal) >= 0 &&
                vm.Toolbar.ServerVersionToolTip.IndexOf("19.33", StringComparison.Ordinal) < 0,
                "Server version tooltip must show reported server version without the client driver version.");
            AssertNoMarketingVersion(vm.Toolbar.ServerVersionToolTip, "ToolbarViewModel.ServerVersionToolTip");

            var pin = new TraceTargetPin(1, conn1.Identity, 42, 1001, null);
            TestAssert.Equal("SID 42, Serial# 1001 on DB1 (INST1)", pin.DisplayLabel);
            TestAssert.True(
                TraceControlOperationResult.BuildRecoveryGuidance(pin).IndexOf("11.2.0.4.0", StringComparison.Ordinal) < 0,
                "Recovery guidance identity label must remain unchanged without version.");

            // Transient Disconnecting… clears prior version immediately.
            Task disconnect1 = vm.DisconnectAsync();
            TestAssert.Equal("Disconnecting…", vm.Toolbar.ConnectionStatusText);
            TestAssert.Equal(string.Empty, vm.Toolbar.ServerVersionText);
            TestAssert.True(!vm.Toolbar.HasServerVersion, "Disconnecting state must clear prior version.");
            releaseClose1.Set();
            await TestWait.WithTimeout(disconnect1, 2000);
            TestAssert.Equal("Disconnected", vm.Toolbar.ConnectionStatusText);
            TestAssert.Equal(string.Empty, vm.Toolbar.ServerVersionText);

            // Failed connect keeps version cleared and never leaks secrets.
            ConnectionAttemptResult failed = await TestWait.WithTimeout(
                vm.ConnectAsync(SyntheticConnectionData.CreateSettings(), TimeSpan.FromSeconds(2)),
                2000);
            TestAssert.Equal(ConnectionAttemptStatus.Failed, failed.Status);
            TestAssert.True(failed.Message.IndexOf("S3cret", StringComparison.OrdinalIgnoreCase) < 0, "Failure message must stay safe.");
            TestAssert.Equal("Disconnected", vm.Toolbar.ConnectionStatusText);
            TestAssert.Equal(string.Empty, vm.Toolbar.ServerVersionText);

            // Reconnect with 19.21.0.0.0 replaces prior version with no marketing guess.
            ConnectionAttemptResult res2 = await TestWait.WithTimeout(
                vm.ConnectAsync(SyntheticConnectionData.CreateSettings(), TimeSpan.FromSeconds(2)),
                2000);
            TestAssert.Equal(ConnectionAttemptStatus.Success, res2.Status);
            await TestWait.WithTimeout(vm.LastRefreshTask, 2000);
            TestAssert.Equal("19.21.0.0.0", vm.Toolbar.ServerVersionText);
            TestAssert.Equal("Connected: DB2 (INST2)", vm.Toolbar.ConnectionStatusText);
            AssertNoMarketingVersion(vm.Toolbar.ServerVersionText, "Reconnected 19.21.0.0.0");

            await TestWait.WithTimeout(vm.DisconnectAsync(), 2000);
            TestAssert.Equal(string.Empty, vm.Toolbar.ServerVersionText);

            // Reconnect with 23.4.0.24.05 preserves leading zero verbatim.
            ConnectionAttemptResult res3 = await TestWait.WithTimeout(
                vm.ConnectAsync(SyntheticConnectionData.CreateSettings(), TimeSpan.FromSeconds(2)),
                2000);
            TestAssert.Equal(ConnectionAttemptStatus.Success, res3.Status);
            await TestWait.WithTimeout(vm.LastRefreshTask, 2000);
            TestAssert.Equal("23.4.0.24.05", vm.Toolbar.ServerVersionText);
            TestAssert.Equal("Connected: DB3 (INST3)", vm.Toolbar.ConnectionStatusText);
            AssertNoMarketingVersion(vm.Toolbar.ServerVersionText, "Reconnected 23.4.0.24.05");

            await TestWait.WithTimeout(vm.DisconnectAsync(), 2000);
            TestAssert.Equal(string.Empty, vm.Toolbar.ServerVersionText);

            // Reconnect with missing version keeps connection usable and omits version.
            ConnectionAttemptResult res4 = await TestWait.WithTimeout(
                vm.ConnectAsync(SyntheticConnectionData.CreateSettings(), TimeSpan.FromSeconds(2)),
                2000);
            TestAssert.Equal(ConnectionAttemptStatus.Success, res4.Status);
            await TestWait.WithTimeout(vm.LastRefreshTask, 2000);
            TestAssert.True(vm.IsConnected, "Connection without version metadata must stay usable.");
            TestAssert.Equal(1, vm.Sessions.Count);
            TestAssert.Equal(string.Empty, vm.Toolbar.ServerVersionText);
            TestAssert.True(!vm.Toolbar.HasServerVersion, "Missing metadata must omit version.");
            TestAssert.Equal("Connected: DB4 (INST4)", vm.Toolbar.ConnectionStatusText);

            await TestWait.WithTimeout(vm.DisconnectAsync(), 2000);

            // Canceled connect keeps version cleared.
            pendingOpen = new TaskCompletionSource<IOracleDatabaseConnection>(TaskCreationOptions.RunContinuationsAsynchronously);
            Task<ConnectionAttemptResult> canceledTask = vm.ConnectAsync(
                SyntheticConnectionData.CreateSettings(),
                TimeSpan.FromSeconds(5));
            TestAssert.Equal("Connecting…", vm.Toolbar.ConnectionStatusText);
            TestAssert.Equal(string.Empty, vm.Toolbar.ServerVersionText);
            vm.CancelConnect();
            ConnectionAttemptResult canceled = await TestWait.WithTimeout(canceledTask, 2000);
            TestAssert.Equal(ConnectionAttemptStatus.Canceled, canceled.Status);
            TestAssert.Equal("Disconnected", vm.Toolbar.ConnectionStatusText);
            TestAssert.Equal(string.Empty, vm.Toolbar.ServerVersionText);
            pendingOpen.TrySetCanceled();

            // Direct ToolbarViewModel guard: never expose version while disconnected, connecting, or disconnecting.
            var identityWithVersion = new DatabaseIdentity("DBX", "INSTX", "19.21.0.0.0");
            vm.Toolbar.UpdateConnectionState(false, false, false, identityWithVersion);
            TestAssert.Equal(string.Empty, vm.Toolbar.ServerVersionText);
            vm.Toolbar.UpdateConnectionState(true, true, false, identityWithVersion);
            TestAssert.Equal(string.Empty, vm.Toolbar.ServerVersionText);
            vm.Toolbar.UpdateConnectionState(true, false, true, identityWithVersion);
            TestAssert.Equal(string.Empty, vm.Toolbar.ServerVersionText);
        });
    }

    public static void TestToolbarVersionVisibilityAndPlainTextUiOnSta()
    {
        WpfStaHost.EnsureApplication();
        SynchronizationContext? previous = SynchronizationContext.Current;
        SynchronizationContext.SetSynchronizationContext(
            new DispatcherSynchronizationContext(Dispatcher.CurrentDispatcher));
        try
        {
            var toolbarVm = new ToolbarViewModel();
            var toolbarView = new ToolbarView { DataContext = toolbarVm };
            WpfStaHost.PumpDispatcher();

            TextBlock versionBlock = WpfStaHost.RequireControl<TextBlock>(toolbarView, "ServerVersionTextBlock");
            TextBlock separatorBlock = WpfStaHost.RequireControl<TextBlock>(toolbarView, "ServerVersionSeparatorTextBlock");
            TextBlock statusBlock = WpfStaHost.RequireControl<TextBlock>(toolbarView, "ConnectionStatusTextBlock");
            Button connectButton = WpfStaHost.RequireControl<Button>(toolbarView, "ConnectButton");

            BindingExpression? versionTextBinding = BindingOperations.GetBindingExpression(versionBlock, TextBlock.TextProperty);
            BindingExpression? versionVisBinding = BindingOperations.GetBindingExpression(versionBlock, UIElement.VisibilityProperty);
            BindingExpression? sepVisBinding = BindingOperations.GetBindingExpression(separatorBlock, UIElement.VisibilityProperty);
            BindingExpression? statusTextBinding = BindingOperations.GetBindingExpression(statusBlock, TextBlock.TextProperty);
            TestAssert.True(versionTextBinding is not null && versionTextBinding.Status == BindingStatus.Active, "ServerVersionTextBlock.Text binding must be active.");
            TestAssert.True(versionVisBinding is not null && versionVisBinding.Status == BindingStatus.Active, "ServerVersionTextBlock.Visibility binding must be active.");
            TestAssert.True(sepVisBinding is not null && sepVisBinding.Status == BindingStatus.Active, "ServerVersionSeparatorTextBlock.Visibility binding must be active.");
            TestAssert.True(statusTextBinding is not null && statusTextBinding.Status == BindingStatus.Active, "ConnectionStatusTextBlock.Text binding must be active.");

            // Plain-text layout: right status area holds only plain TextBlocks without badge borders or dots.
            var statusPanel = versionBlock.Parent as StackPanel;
            TestAssert.True(statusPanel is not null, "ServerVersionTextBlock must sit directly inside the status StackPanel.");
            TestAssert.True(versionBlock.Background is null && separatorBlock.Background is null && statusBlock.Background is null,
                "Toolbar status text must stay plain without badge backgrounds.");
            foreach (object child in statusPanel!.Children)
            {
                TestAssert.True(child is TextBlock, "Toolbar status area must contain plain TextBlocks only.");
            }

            // Disconnected: only Disconnected visible.
            TestAssert.Equal(Visibility.Collapsed, versionBlock.Visibility);
            TestAssert.Equal(Visibility.Collapsed, separatorBlock.Visibility);
            TestAssert.Equal(string.Empty, versionBlock.Text);
            TestAssert.Equal("Disconnected", statusBlock.Text);
            AssertNoFixedVersion(connectButton.ToolTip as string, "ToolbarView ConnectButton tooltip");

            // Transient Connecting… hides version and separator.
            toolbarVm.UpdateConnectionState(false, true, false, new DatabaseIdentity("TESTDB", "INST1", "11.2.0.4.0"));
            WpfStaHost.PumpDispatcher();
            TestAssert.Equal(Visibility.Collapsed, versionBlock.Visibility);
            TestAssert.Equal(Visibility.Collapsed, separatorBlock.Visibility);
            TestAssert.Equal("Connecting…", statusBlock.Text);

            // Connected with multiple reported versions.
            foreach (string version in new[] { "11.2.0.4.0", "19.21.0.0.0", "23.4.0.24.05" })
            {
                toolbarVm.UpdateConnectionState(true, false, false, new DatabaseIdentity("TESTDB", "INST1", version));
                WpfStaHost.PumpDispatcher();
                TestAssert.Equal(Visibility.Visible, versionBlock.Visibility);
                TestAssert.Equal(Visibility.Visible, separatorBlock.Visibility);
                TestAssert.Equal(version, versionBlock.Text);
                TestAssert.Equal("·", separatorBlock.Text);
                TestAssert.Equal("Connected: TESTDB (INST1)", statusBlock.Text);
                AssertNoMarketingVersion(versionBlock.Text, "ServerVersionTextBlock");
            }

            // Connected without version metadata or with non-numeric text omits version and separator.
            foreach (string? missing in new string?[] { null, "", "   ", "Oracle 11g R2" })
            {
                toolbarVm.UpdateConnectionState(true, false, false, new DatabaseIdentity("TESTDB", "INST1", missing));
                WpfStaHost.PumpDispatcher();
                TestAssert.Equal(Visibility.Collapsed, versionBlock.Visibility);
                TestAssert.Equal(Visibility.Collapsed, separatorBlock.Visibility);
                TestAssert.Equal(string.Empty, versionBlock.Text);
                TestAssert.Equal("Connected: TESTDB (INST1)", statusBlock.Text);
            }

            // Transient Disconnecting… and Disconnected clear version and separator.
            toolbarVm.UpdateConnectionState(true, false, false, new DatabaseIdentity("TESTDB", "INST1", "19.21.0.0.0"));
            WpfStaHost.PumpDispatcher();
            toolbarVm.UpdateConnectionState(true, false, true, new DatabaseIdentity("TESTDB", "INST1", "19.21.0.0.0"));
            WpfStaHost.PumpDispatcher();
            TestAssert.Equal(Visibility.Collapsed, versionBlock.Visibility);
            TestAssert.Equal(Visibility.Collapsed, separatorBlock.Visibility);
            TestAssert.Equal("Disconnecting…", statusBlock.Text);

            toolbarVm.UpdateConnectionState(false, false, false, null);
            WpfStaHost.PumpDispatcher();
            TestAssert.Equal(Visibility.Collapsed, versionBlock.Visibility);
            TestAssert.Equal(Visibility.Collapsed, separatorBlock.Visibility);
            TestAssert.Equal("Disconnected", statusBlock.Text);

            // Duplicate branding removed from ToolbarView (#55) and fixed version mentions absent from ToolbarView.
            var toolbarTexts = new List<TextBlock>();
            CollectLogicalDescendants(toolbarView, toolbarTexts);
            bool foundBrand = false;
            foreach (TextBlock tb in toolbarTexts)
            {
                if (string.Equals(tb.Text, "Oracle Tracer", StringComparison.Ordinal) ||
                    string.Equals(tb.Text, "Advanced Oracle Tracer", StringComparison.Ordinal))
                {
                    foundBrand = true;
                }

                AssertNoFixedVersion(tb.Text, "ToolbarView text");
                AssertNoFixedVersion(tb.ToolTip as string, "ToolbarView tooltip");
            }

            TestAssert.True(!foundBrand, "ToolbarView must not duplicate Oracle Tracer branding (#55).");

            // ConnectDialog and TracePathMappingDialog contain no fixed version mentions.
            var connectDialog = new ConnectDialog();
            try
            {
                var connectTexts = new List<TextBlock>();
                CollectLogicalDescendants(connectDialog, connectTexts);
                foreach (TextBlock tb in connectTexts)
                {
                    AssertNoFixedVersion(tb.Text, "ConnectDialog text");
                }
            }
            finally
            {
                connectDialog.Close();
            }

            var mappingDialog = new TracePathMappingDialog(Array.Empty<TracePathMapping>());
            try
            {
                var mappingTexts = new List<TextBlock>();
                CollectLogicalDescendants(mappingDialog, mappingTexts);
                foreach (TextBlock tb in mappingTexts)
                {
                    AssertNoFixedVersion(tb.Text, "TracePathMappingDialog text");
                }
            }
            finally
            {
                mappingDialog.Close();
            }

            // MainWindow shows version ONLY in top toolbar (not in footer) and keeps layout valid at min size.
            var connection = new FakeOracleConnection(new DatabaseIdentity("TESTDB", "INST1", "19.21.0.0.0"));
            using var mainVm = new MainViewModel(
                new FakeOracleConnector((_, _) => Task.FromResult<IOracleDatabaseConnection>(connection)));
            var window = new MainWindow(mainVm);
            try
            {
                TestAssert.Equal("Advanced Oracle Tracer", window.Title);
                TestAssert.Equal("v1.0.0", WindowChromeBehavior.GetTitleVersionText(window));
                WaitOnDispatcher(mainVm.ConnectAsync(SyntheticConnectionData.CreateSettings(), TimeSpan.FromSeconds(2)));
                WaitOnDispatcher(mainVm.LastRefreshTask);
                WpfStaHost.PumpDispatcher();

                window.Measure(new Size(760, 460));
                window.Arrange(new Rect(0, 0, 760, 460));
                window.UpdateLayout();

                ToolbarView? mainToolbar = FindLogicalDescendant<ToolbarView>(window);
                TestAssert.True(mainToolbar is not null, "MainWindow must contain ToolbarView.");
                TextBlock mainVersion = WpfStaHost.RequireControl<TextBlock>(mainToolbar!, "ServerVersionTextBlock");
                TextBlock mainSeparator = WpfStaHost.RequireControl<TextBlock>(mainToolbar!, "ServerVersionSeparatorTextBlock");
                TextBlock mainStatus = WpfStaHost.RequireControl<TextBlock>(mainToolbar!, "ConnectionStatusTextBlock");
                TestAssert.Equal(Visibility.Visible, mainVersion.Visibility);
                TestAssert.Equal(Visibility.Visible, mainSeparator.Visibility);
                TestAssert.Equal("19.21.0.0.0", mainVersion.Text);
                TestAssert.Equal("Connected: TESTDB (INST1)", mainStatus.Text);

                Border? footerBorder = FindFooterBorder(window);
                TestAssert.True(footerBorder is not null, "MainWindow must contain the footer status bar.");
                var footerTexts = new List<TextBlock>();
                CollectLogicalDescendants(footerBorder!, footerTexts);
                bool foundFooterStatus = false;
                foreach (TextBlock tb in footerTexts)
                {
                    if (string.Equals(tb.Text, "Connected: TESTDB (INST1)", StringComparison.Ordinal))
                    {
                        foundFooterStatus = true;
                    }

                    TestAssert.True(
                        string.IsNullOrEmpty(tb.Text) ||
                        (tb.Text.IndexOf("19.21.0.0.0", StringComparison.Ordinal) < 0 &&
                         tb.Text.IndexOf("v1.0.0", StringComparison.OrdinalIgnoreCase) < 0),
                        "Footer must not display the server version or app version.");
                }

                TestAssert.True(foundFooterStatus, "Footer must still display Connected: TESTDB (INST1).");

                WaitOnDispatcher(mainVm.DisconnectAsync());
                WpfStaHost.PumpDispatcher();
                TestAssert.Equal(Visibility.Collapsed, mainVersion.Visibility);
                TestAssert.Equal(Visibility.Collapsed, mainSeparator.Visibility);
                TestAssert.Equal("Disconnected", mainStatus.Text);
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

    private static void AssertNoFixedVersion(string? text, string context)
    {
        if (string.IsNullOrEmpty(text))
        {
            return;
        }

        TestAssert.True(
            text!.IndexOf("11g", StringComparison.OrdinalIgnoreCase) < 0 &&
            text.IndexOf("11.2", StringComparison.OrdinalIgnoreCase) < 0,
            context + " must not contain a hardcoded Oracle version. Actual: " + text);
    }

    private static void AssertNoMarketingVersion(string? text, string context)
    {
        if (string.IsNullOrEmpty(text))
        {
            return;
        }

        string[] marketingTokens = { "11g", "12c", "18c", "19c", "21c", "23c", "23ai" };
        foreach (string token in marketingTokens)
        {
            TestAssert.True(
                text!.IndexOf(token, StringComparison.OrdinalIgnoreCase) < 0,
                context + " must not guess or show marketing version '" + token + "'. Actual: " + text);
        }
    }

    private static Border? FindFooterBorder(MainWindow window)
    {
        if (window.Content is not Grid rootGrid)
        {
            return null;
        }

        foreach (UIElement child in rootGrid.Children)
        {
            if (child is Border border && Grid.GetRow(border) == 2)
            {
                return border;
            }
        }

        return null;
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

    private static void CollectLogicalDescendants<T>(DependencyObject root, List<T> results) where T : DependencyObject
    {
        foreach (object child in LogicalTreeHelper.GetChildren(root))
        {
            if (child is T match)
            {
                results.Add(match);
            }

            if (child is DependencyObject dependency)
            {
                CollectLogicalDescendants(dependency, results);
            }
        }
    }

    private static void WaitOnDispatcher(Task task)
    {
        DateTime deadline = DateTime.UtcNow.AddSeconds(3);
        while (!task.IsCompleted)
        {
            if (DateTime.UtcNow >= deadline)
            {
                throw new InvalidOperationException("Timed out waiting for task on WPF dispatcher.");
            }

            WpfStaHost.PumpDispatcher();
            Thread.Sleep(5);
        }

        WpfStaHost.PumpDispatcher();
        task.GetAwaiter().GetResult();
    }
}

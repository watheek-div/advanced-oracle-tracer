using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.IO;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;
using System.Windows.Threading;
using OracleTracer.Connection;
using OracleTracer.Export;
using OracleTracer.Features.Toolbar;
using OracleTracer.Features.TraceEvents;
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

internal static class TraceExportDesktopSuite
{
    private static readonly DatabaseIdentity TestIdentity = new("TESTDB", "INST1");
    private static readonly Encoding Utf8NoBom =
        new UTF8Encoding(encoderShouldEmitUTF8Identifier: false, throwOnInvalidBytes: false);
    private static readonly Encoding Utf8WithBom =
        new UTF8Encoding(encoderShouldEmitUTF8Identifier: true, throwOnInvalidBytes: false);

    private static OracleSessionInfo MakeSession(
        string traceFile,
        string sqlTrace = "DISABLED") =>
        new(42, 1001, "APP_USER", "ws-1", "app.exe", "ACTIVE", "sql42", sqlTrace, traceFile, "DEDICATED");

    private static OracleSessionStateRow MakeStateRow(
        string traceFile,
        string sqlTrace = "DISABLED") =>
        new(42, 1001, "USER", "DEDICATED", "APP_USER", "ws-1", "app.exe", "ACTIVE", "sql42", sqlTrace, traceFile);

    private static SessionServerSnapshot MakeSnapshot(string traceFile, string sqlTrace) =>
        new(TestIdentity, new[] { MakeStateRow(traceFile, sqlTrace) });

    public static void TestOfflineViewModelFilterSortIndependentOrderAndRetainsSelection()
    {
        string tempDir = CreateTempDirectory();
        try
        {
            string sourcePath = Path.Combine(tempDir, "offline_vm.trc");
            string rawDest = Path.Combine(tempDir, "out_raw.trc");
            string csvDest = Path.Combine(tempDir, "out_events.csv");
            string sqlDest = Path.Combine(tempDir, "out_sql.sql");

            string traceText =
                "PARSING IN CURSOR #1 len=42 dep=0 uid=1 oct=3 lid=1 tim=1 hv=1 ad='0' sqlid='sql_a'\r\n" +
                "select 'café € س 😀', \"A,B\" from t_first where id = :id\r\n" +
                "END OF STMT\r\n" +
                "BINDS #1:\r\n" +
                " bind 0: name='p_id' dty=2 mxl=22(22) mal=00 scl=00 pre=00 acflg=03 oacflg=00 oacfl2=0 size=24 offset=0\r\n" +
                "   bfp=0000000000000001 bln=22 avl=04 flg=02\r\n" +
                "   value=777\r\n" +
                "EXEC #1:c=1,e=10,r=1\r\n" +
                "WAIT #1: nam='=1+1' ela= 500\r\n" +
                "PARSING IN CURSOR #2 len=30 dep=0 uid=1 oct=3 lid=1 tim=2 hv=2 ad='0' sqlid='sql_b'\r\n" +
                "select 'second' from t_second\r\n" +
                "END OF STMT\r\n" +
                "EXEC #2:c=2,e=900,r=2\r\n";
            byte[] sourceBytes = Utf8NoBom.GetBytes(traceText);
            File.WriteAllBytes(sourcePath, sourceBytes);

            SingleThreadTestContext.Run(async () =>
            {
                using var vm = new MainViewModel();
                OfflineTraceLoadResult loaded = await TestWait.WithTimeout(vm.OpenTraceFileAsync(sourcePath), 2000);
                TestAssert.Equal(OfflineTraceLoadStatus.Completed, loaded.Status);
                TestAssert.True(vm.CanExport && vm.CanExportTraceFile, "Export must enable after offline load.");

                // Apply filter AND reverse UI sort description; select an event and switch to Raw tab.
                vm.TraceEventsPanel.SelectedEventKind = "EXEC";
                vm.TraceEventsPanel.TraceEventsView.SortDescriptions.Add(
                    new SortDescription(nameof(TraceEventRow.ElapsedMicroseconds), ListSortDirection.Descending));
                vm.TraceEventsPanel.TraceEventsView.Refresh();
                TraceEventRow selected = vm.TraceEvents[2]; // EXEC #1
                vm.TraceEventsPanel.SelectedEvent = selected;
                vm.EventDetailsPanel.DetailsTabIndex = 1;

                // Export raw .trc -> byte-for-byte original file.
                TraceExportResult rawResult = await TestWait.WithTimeout(
                    vm.ExportAsync(TraceExportKind.RawTrace, rawDest), 2000);
                TestAssert.Equal(TraceExportStatus.Completed, rawResult.Status);
                AssertBytesEqual(sourceBytes, File.ReadAllBytes(rawDest));

                // Export CSV -> filtered EXEC rows in original source order (Sequence 2 before Sequence 5), independent of UI descending sort!
                TraceExportResult csvResult = await TestWait.WithTimeout(
                    vm.ExportAsync(TraceExportKind.CsvEvents, csvDest), 2000);
                TestAssert.Equal(TraceExportStatus.Completed, csvResult.Status);
                TestAssert.Equal(2, csvResult.EventCount);
                string csvText = File.ReadAllText(csvDest, Utf8WithBom);
                int idxFirst = csvText.IndexOf("t_first", StringComparison.Ordinal);
                int idxSecond = csvText.IndexOf("t_second", StringComparison.Ordinal);
                TestAssert.True(idxFirst > 0 && idxSecond > idxFirst, "CSV must export in original source order.");
                TestAssert.True(!csvText.Contains("=1+1"), "Filtered-out WAIT event must not appear in CSV.");
                TestAssert.True(csvText.Contains("café € س 😀"), "CSV must preserve Unicode.");

                // Export SQL -> original SQL in source order without substituting binds.
                TraceExportResult sqlResult = await TestWait.WithTimeout(
                    vm.ExportAsync(TraceExportKind.SqlStatements, sqlDest), 2000);
                TestAssert.Equal(TraceExportStatus.Completed, sqlResult.Status);
                TestAssert.Equal(2, sqlResult.SqlStatementCount);
                string sqlText = File.ReadAllText(sqlDest, Utf8NoBom);
                int sqlIdx1 = sqlText.IndexOf("t_first", StringComparison.Ordinal);
                int sqlIdx2 = sqlText.IndexOf("t_second", StringComparison.Ordinal);
                TestAssert.True(sqlIdx1 >= 0 && sqlIdx2 > sqlIdx1, "SQL must export in original source order.");
                TestAssert.True(sqlText.Contains(":id") && !sqlText.Contains("777"), "SQL must keep original placeholders without bind substitution.");

                // Verify UI selection, filter, sort, details tab, and loaded rows were all retained.
                TestAssert.True(ReferenceEquals(selected, vm.TraceEventsPanel.SelectedEvent), "Selected event must stay intact.");
                TestAssert.Equal("EXEC", vm.TraceEventsPanel.SelectedEventKind);
                TestAssert.Equal(1, vm.EventDetailsPanel.DetailsTabIndex);
                TestAssert.Equal(1, vm.TraceEventsPanel.TraceEventsView.SortDescriptions.Count);
                TestAssert.Equal(7, vm.TraceEvents.Count);
            });
        }
        finally
        {
            CleanupTempDirectory(tempDir);
        }
    }

    public static void TestLiveCaptureExportAfterStopAndDisconnectWithSubsequentGrowth()
    {
        string tempDir = CreateTempDirectory();
        try
        {
            string localTracePath = Path.Combine(tempDir, "inst1_ora_42.trc");
            string rawDest = Path.Combine(tempDir, "live_export.trc");
            string csvDest = Path.Combine(tempDir, "live_export.csv");
            string sqlDest = Path.Combine(tempDir, "live_export.sql");

            byte[] preBytes = Utf8NoBom.GetBytes(
                new string('B', 280) + "\r\n" +
                "PARSING IN CURSOR #1 len=25 dep=0 uid=1 oct=3 lid=1 tim=1 hv=1 ad='0' sqlid='pre'\r\n" +
                "select PRE_OLD from t_old\r\n" +
                "END OF STMT\r\n" +
                "EXEC #1:c=1,e=1,r=1\r\n");
            File.WriteAllBytes(localTracePath, preBytes);

            byte[] liveBytes = Utf8NoBom.GetBytes(
                "PARSING IN CURSOR #2 len=36 dep=0 uid=1 oct=3 lid=1 tim=2 hv=2 ad='0' sqlid='live'\r\n" +
                "select 'café € س 😀' from t_live where k = :k\r\n" +
                "END OF STMT\r\n" +
                "EXEC #2:c=2,e=25,r=1\r\n");
            byte[] postStopBytes = Utf8NoBom.GetBytes(
                "PARSING IN CURSOR #3 len=25 dep=0 uid=1 oct=3 lid=1 tim=3 hv=3 ad='0' sqlid='post'\r\n" +
                "select POST_AFTER_STOP from t_post\r\n" +
                "END OF STMT\r\n" +
                "EXEC #3:c=3,e=30,r=1\r\n");

            SingleThreadTestContext.Run(async () =>
            {
                bool serverEnabled = false;
                var localPolicy = new TracePathAccessPolicy(allowDirectLocalAccess: true, mappings: null);
                var connection = new FakeOracleConnection(
                    TestIdentity,
                    _ => Task.FromResult<IReadOnlyList<OracleSessionInfo>>(new[]
                    {
                        MakeSession(localTracePath, serverEnabled ? "ENABLED" : "DISABLED")
                    }),
                    (_, _) => Task.FromResult(MakeSnapshot(localTracePath, serverEnabled ? "ENABLED" : "DISABLED")),
                    (_, _, _, _, _) => { serverEnabled = true; return Task.CompletedTask; },
                    (_, _, _) => { serverEnabled = false; return Task.CompletedTask; });

                var pollGate = new AsyncManualResetGate();
                using var vm = new MainViewModel(
                    new FakeOracleConnector((_, _) => Task.FromResult<IOracleDatabaseConnection>(connection)),
                    livePollDelayAsync: (_, ct) => pollGate.WaitNextAsync(ct),
                    livePollInterval: TimeSpan.FromMilliseconds(5));

                await TestWait.WithTimeout(vm.ApplyTracePathPolicyAsync(localPolicy), 2000);
                await TestWait.WithTimeout(vm.ConnectAsync(SyntheticConnectionData.CreateSettings(), TimeSpan.FromSeconds(2)), 2000);
                await TestWait.WithTimeout(vm.LastRefreshTask, 2000);
                vm.SessionsPanel.SelectedSession = vm.Sessions[0];

                TestAssert.Equal(TraceControlOperationStatus.Started, (await TestWait.WithTimeout(vm.StartTraceAsync(), 2000)).Status);
                TestAssert.True(!vm.CanExport, "Export must be disabled while live capture is active.");

                AppendBytes(localTracePath, liveBytes);
                pollGate.ReleaseOne();
                await WaitUntilAsync(() => vm.TraceEvents.Count == 3, 2000, "Expected 3 live events.");

                TestAssert.Equal(TraceControlOperationStatus.Stopped, (await TestWait.WithTimeout(vm.StopTraceAsync(), 2000)).Status);
                TestAssert.True(vm.CanExport && vm.CanExportTraceFile, "Export must enable after clean stop.");

                // Disconnect and append subsequent bytes after stop.
                await TestWait.WithTimeout(vm.DisconnectAsync(), 2000);
                AppendBytes(localTracePath, postStopBytes);

                TestAssert.True(vm.CanExport && vm.CanExportTraceFile, "Metadata must remain preserved after stop and disconnect.");

                TraceExportResult rawResult = await TestWait.WithTimeout(
                    vm.ExportAsync(TraceExportKind.RawTrace, rawDest), 2000);
                TestAssert.Equal(TraceExportStatus.Completed, rawResult.Status);
                AssertBytesEqual(liveBytes, File.ReadAllBytes(rawDest));

                TraceExportResult csvResult = await TestWait.WithTimeout(
                    vm.ExportAsync(TraceExportKind.CsvEvents, csvDest), 2000);
                TestAssert.Equal(TraceExportStatus.Completed, csvResult.Status);
                TestAssert.True(File.ReadAllText(csvDest, Utf8WithBom).Contains("café € س 😀"), "CSV must preserve live Unicode.");

                TraceExportResult sqlResult = await TestWait.WithTimeout(
                    vm.ExportAsync(TraceExportKind.SqlStatements, sqlDest), 2000);
                TestAssert.Equal(TraceExportStatus.Completed, sqlResult.Status);
                string sqlText = File.ReadAllText(sqlDest, Utf8NoBom);
                TestAssert.True(sqlText.Contains("t_live") && !sqlText.Contains("PRE_OLD") && !sqlText.Contains("POST_AFTER_STOP"),
                    "SQL export must contain only captured live SQL.");
            });
        }
        finally
        {
            CleanupTempDirectory(tempDir);
        }
    }

    public static void TestIncompleteLiveCaptureBlocksRawTraceButAllowsFilteredCsvSql()
    {
        string tempDir = CreateTempDirectory();
        try
        {
            string destRaw = Path.Combine(tempDir, "blocked_raw.trc");
            string destCsv = Path.Combine(tempDir, "retained_incomplete.csv");
            byte[] sentinel = Utf8NoBom.GetBytes("KEEP_EXISTING");
            File.WriteAllBytes(destRaw, sentinel);

            SingleThreadTestContext.Run(async () =>
            {
                byte[] pre = Utf8NoBom.GetBytes(new string('A', 280) + "\r\n");
                byte[] ev1 = Utf8NoBom.GetBytes("EXEC #1:c=1,e=10,r=1\r\n");
                byte[] current = pre;
                var identity = new TraceFileIdentity(1, 7001);
                bool serverEnabled = false;

                var source = new FakeTraceFileSource();
                source.SetOpenHandler((_, _) => TraceFileOpenResult.Opened(source.CreateHandle(current, identity)));
                var probe = new FakeTraceFileProbe((_, _) => TraceFileProbeResult.Accessible(pre.Length));
                var policy = new TracePathAccessPolicy(false, new[] { TracePathMapping.Create("/u01/trace", @"Z:\trace") });
                var connection = new FakeOracleConnection(
                    TestIdentity,
                    _ => Task.FromResult<IReadOnlyList<OracleSessionInfo>>(new[]
                    {
                        MakeSession("/u01/trace/ora_42.trc", serverEnabled ? "ENABLED" : "DISABLED")
                    }),
                    (_, _) => Task.FromResult(MakeSnapshot("/u01/trace/ora_42.trc", serverEnabled ? "ENABLED" : "DISABLED")),
                    (_, _, _, _, _) => { serverEnabled = true; return Task.CompletedTask; },
                    (_, _, _) => { serverEnabled = false; return Task.CompletedTask; });

                var pollGate = new AsyncManualResetGate();
                using var vm = new MainViewModel(
                    new FakeOracleConnector((_, _) => Task.FromResult<IOracleDatabaseConnection>(connection)),
                    probe,
                    source,
                    livePollDelayAsync: (_, ct) => pollGate.WaitNextAsync(ct),
                    livePollInterval: TimeSpan.FromMilliseconds(5));

                await TestWait.WithTimeout(vm.ApplyTracePathPolicyAsync(policy), 2000);
                await TestWait.WithTimeout(vm.ConnectAsync(SyntheticConnectionData.CreateSettings(), TimeSpan.FromSeconds(2)), 2000);
                await TestWait.WithTimeout(vm.LastRefreshTask, 2000);
                vm.SessionsPanel.SelectedSession = vm.Sessions[0];
                await TestWait.WithTimeout(vm.StartTraceAsync(), 2000);

                current = Combine(pre, ev1);
                pollGate.ReleaseOne();
                await WaitUntilAsync(() => vm.TraceEvents.Count == 1, 2000, "Event 1 should arrive.");

                // Truncate source to force Incomplete discontinuity.
                current = Utf8NoBom.GetBytes("short");
                pollGate.ReleaseOne();
                await WaitUntilAsync(() => vm.LiveStreamSnapshot?.Status == LiveTraceStreamStatus.Incomplete,
                    2000, "Expected Incomplete status after truncation.");
                await TestWait.WithTimeout(vm.StopTraceAsync(), 2000);

                TestAssert.True(vm.CanExport, "Retained CSV/SQL export should remain enabled.");
                TestAssert.True(!vm.CanExportTraceFile, "Raw .trc export must be disabled for incomplete capture.");

                TraceExportResult rawAttempt = await TestWait.WithTimeout(
                    vm.ExportAsync(TraceExportKind.RawTrace, destRaw, allowOverwrite: true), 2000);
                TestAssert.Equal(TraceExportStatus.SourceTruncated, rawAttempt.Status);
                AssertBytesEqual(sentinel, File.ReadAllBytes(destRaw));

                TraceExportResult csvAttempt = await TestWait.WithTimeout(
                    vm.ExportAsync(TraceExportKind.CsvEvents, destCsv), 2000);
                TestAssert.Equal(TraceExportStatus.Completed, csvAttempt.Status);
                TestAssert.Equal(1, csvAttempt.EventCount);
                TestAssert.True(csvAttempt.Message.IndexOf("incomplete", StringComparison.OrdinalIgnoreCase) >= 0,
                    "CSV completion message should note incomplete capture.");
            });
        }
        finally
        {
            CleanupTempDirectory(tempDir);
        }
    }

    public static void TestExportConflictPreventionAndResponsiveCancellation()
    {
        string tempDir = CreateTempDirectory();
        try
        {
            string sourcePath = Path.Combine(tempDir, "conflict_src.trc");
            string destPath = Path.Combine(tempDir, "conflict_dest.trc");
            byte[] sourceBytes = Utf8NoBom.GetBytes("EXEC #1:c=1,e=10,r=1\r\n");
            byte[] sentinel = Utf8NoBom.GetBytes("PROTECTED_DESTINATION");
            File.WriteAllBytes(sourcePath, sourceBytes);
            File.WriteAllBytes(destPath, sentinel);

            SingleThreadTestContext.Run(async () =>
            {
                using var writeEntered = new ManualResetEventSlim(false);
                using var releaseWrite = new ManualResetEventSlim(false);
                var gatingFs = new GatingExportFileSystem(destPath, writeEntered, releaseWrite);
                using var vm = new MainViewModel(exportFileSystem: gatingFs);

                await TestWait.WithTimeout(vm.OpenTraceFileAsync(sourcePath), 2000);
                vm.TraceEventsPanel.SelectedEvent = vm.TraceEvents[0];

                Task<TraceExportResult> exportTask = vm.ExportAsync(TraceExportKind.CsvEvents, destPath, allowOverwrite: true);
                TestAssert.True(writeEntered.Wait(2000), "Export should enter write phase.");

                TestAssert.True(vm.IsExporting, "IsExporting must be true during write.");
                TestAssert.True(!vm.CanExport, "Overlapping export must be disabled.");
                TestAssert.True(!vm.CanOpenTraceFile, "Open .trc must be disabled while exporting.");
                TestAssert.True(!vm.TraceEventsPanel.CanClearTrace, "Clear must be disabled while exporting.");

                TraceExportResult overlapExport = await TestWait.WithTimeout(
                    vm.ExportAsync(TraceExportKind.SqlStatements, Path.Combine(tempDir, "other.sql")), 2000);
                TestAssert.Equal(TraceExportStatus.Unavailable, overlapExport.Status);
                OfflineTraceLoadResult overlapOpen = await TestWait.WithTimeout(vm.OpenTraceFileAsync(sourcePath), 2000);
                TestAssert.Equal(OfflineTraceLoadStatus.Unavailable, overlapOpen.Status);
                TraceControlOperationResult overlapStart = await TestWait.WithTimeout(vm.StartTraceAsync(), 2000);
                TestAssert.Equal(TraceControlOperationStatus.Rejected, overlapStart.Status);
                TestAssert.True(!vm.TraceEventsPanel.ClearSelectedTraceFile(), "Clear must refuse during export.");

                TestAssert.True(vm.CancelExport(), "CancelExport should cancel active export.");
                releaseWrite.Set();

                TraceExportResult canceled = await TestWait.WithTimeout(exportTask, 2000);
                TestAssert.Equal(TraceExportStatus.Canceled, canceled.Status);
                TestAssert.True(gatingFs.TempDeleted, "Temp file must be deleted on cancel.");
                AssertBytesEqual(sentinel, File.ReadAllBytes(destPath));
                TestAssert.True(!vm.IsExporting && vm.CanExport && vm.CanOpenTraceFile && vm.TraceEventsPanel.CanClearTrace,
                    "Controls must re-enable after export cancellation.");
                TestAssert.Equal(1, vm.TraceEvents.Count);
                TestAssert.True(vm.TraceEventsPanel.SelectedEvent is not null, "Selection must be retained after cancel.");
            });
        }
        finally
        {
            CleanupTempDirectory(tempDir);
        }
    }

    public static void TestToolbarExportMenuAndHeaderCancelBindOnSta()
    {
        WpfStaHost.EnsureApplication();
        SynchronizationContext? previous = SynchronizationContext.Current;
        SynchronizationContext.SetSynchronizationContext(
            new DispatcherSynchronizationContext(Dispatcher.CurrentDispatcher));
        string tempDir = CreateTempDirectory();
        try
        {
            string sourcePath = Path.Combine(tempDir, "sta_export.trc");
            File.WriteAllBytes(sourcePath, Utf8NoBom.GetBytes("EXEC #1:c=1,e=10,r=1\r\n"));

            using var vm = new MainViewModel();
            var toolbar = new ToolbarView { DataContext = vm.Toolbar };
            var header = new TraceEventsHeaderView { DataContext = vm.TraceEventsPanel };
            WpfStaHost.PumpDispatcher();

            Button exportBtn = WpfStaHost.RequireControl<Button>(toolbar, "ExportButton");
            Border exportStrip = WpfStaHost.RequireControl<Border>(header, "ExportStatusStripBorder");
            Button cancelExportBtn = WpfStaHost.RequireControl<Button>(header, "CancelExportButton");
            TextBlock exportStatusText = WpfStaHost.RequireControl<TextBlock>(header, "ExportStatusTextBlock");
            TestAssert.True(IsLogicalDescendantOf(exportStrip, cancelExportBtn), "Cancel export button must be inside the export status strip Border.");
            TestAssert.True(IsLogicalDescendantOf(exportStrip, exportStatusText), "Export status text must be inside the export status strip Border.");
            TestAssert.True(exportBtn.ContextMenu is not null, "Export button must expose a ContextMenu.");
            TestAssert.Equal(3, exportBtn.ContextMenu!.Items.Count);
            var rawItem = (MenuItem)exportBtn.ContextMenu.Items[0];
            var csvItem = (MenuItem)exportBtn.ContextMenu.Items[1];
            var sqlItem = (MenuItem)exportBtn.ContextMenu.Items[2];

            TestAssert.Equal("Trace file (.trc)", rawItem.Header);
            TestAssert.Equal("Visible events (.csv)", csvItem.Header);
            TestAssert.Equal("SQL statements (.sql)", sqlItem.Header);
            TestAssert.True(!exportBtn.IsEnabled, "Export should start disabled with no trace loaded.");
            TestAssert.Equal(Visibility.Collapsed, exportStrip.Visibility);
            TestAssert.Equal(string.Empty, exportStatusText.Text);
            BindingExpression? exportStatusBinding = BindingOperations.GetBindingExpression(exportStatusText, TextBlock.TextProperty);
            TestAssert.True(exportStatusBinding is not null && exportStatusBinding.Status == BindingStatus.Active,
                "Export status Text binding must be active.");

            // Load offline file -> all three export items enable with active bindings while export strip stays collapsed.
            Task<OfflineTraceLoadResult> loadTask = vm.OpenTraceFileAsync(sourcePath);
            PumpUntil(() => loadTask.IsCompleted, 2000, "Offline load should finish on dispatcher.");
            WpfStaHost.PumpDispatcher();

            BindingExpression? exportBinding = BindingOperations.GetBindingExpression(exportBtn, UIElement.IsEnabledProperty);
            BindingExpression? rawBinding = BindingOperations.GetBindingExpression(rawItem, UIElement.IsEnabledProperty);
            BindingExpression? csvBinding = BindingOperations.GetBindingExpression(csvItem, UIElement.IsEnabledProperty);
            BindingExpression? sqlBinding = BindingOperations.GetBindingExpression(sqlItem, UIElement.IsEnabledProperty);
            TestAssert.True(exportBinding is not null && exportBinding.Status == BindingStatus.Active, "Export IsEnabled binding must be active.");
            TestAssert.True(rawBinding is not null && rawBinding.Status == BindingStatus.Active, "Raw trace menu item IsEnabled binding must be active.");
            TestAssert.True(csvBinding is not null && csvBinding.Status == BindingStatus.Active, "CSV menu item IsEnabled binding must be active.");
            TestAssert.True(sqlBinding is not null && sqlBinding.Status == BindingStatus.Active, "SQL menu item IsEnabled binding must be active.");
            TestAssert.True(exportBtn.IsEnabled, "Export button should enable after offline load.");
            TestAssert.True(rawItem.IsEnabled && csvItem.IsEnabled && sqlItem.IsEnabled, "All 3 export menu items should enable.");
            TestAssert.Equal(Visibility.Collapsed, exportStrip.Visibility);

            // While exporting -> Export and menu items disable; export strip Border becomes visible with usable Cancel button inside it.
            TestAssert.True(vm.TraceEventsPanel.TryBeginExport("Exporting…"), "Should enter exporting state.");
            WpfStaHost.PumpDispatcher();
            header.Measure(new Size(620, 200));
            header.Arrange(new Rect(0, 0, 620, 200));
            header.UpdateLayout();
            TestAssert.True(!exportBtn.IsEnabled, "Export button must disable while exporting.");
            TestAssert.True(!rawItem.IsEnabled && !csvItem.IsEnabled && !sqlItem.IsEnabled, "All 3 export menu items must disable while exporting.");
            TestAssert.Equal(Visibility.Visible, exportStrip.Visibility);
            TestAssert.Equal("Exporting…", exportStatusText.Text);
            TestAssert.True(exportStrip.IsEnabled && exportStrip.IsHitTestVisible, "Export strip Border must be enabled and hit-testable while exporting.");
            TestAssert.Equal(Visibility.Visible, cancelExportBtn.Visibility);
            TestAssert.True(cancelExportBtn.IsEnabled && cancelExportBtn.IsHitTestVisible, "Cancel button must be enabled and hit-testable while exporting.");
            TestAssert.True(cancelExportBtn.ActualWidth > 0 && cancelExportBtn.ActualHeight > 0, "Cancel button must lay out with non-zero size while exporting.");

            int cancelClicks = 0;
            EventHandler onCancelRequested = (_, _) => cancelClicks++;
            header.CancelExportRequested += onCancelRequested;
            try
            {
                cancelExportBtn.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            }
            finally
            {
                header.CancelExportRequested -= onCancelRequested;
            }

            TestAssert.Equal(1, cancelClicks);

            // After export completes -> Export and menu items re-enable and export strip Border collapses again.
            vm.TraceEventsPanel.EndExport();
            WpfStaHost.PumpDispatcher();
            TestAssert.True(exportBtn.IsEnabled, "Export button must re-enable after export.");
            TestAssert.True(rawItem.IsEnabled && csvItem.IsEnabled && sqlItem.IsEnabled, "All 3 export menu items must re-enable after export.");
            TestAssert.Equal(Visibility.Collapsed, exportStrip.Visibility);
            TestAssert.Equal(string.Empty, exportStatusText.Text);

            // Incomplete live source -> raw .trc item disabled, CSV & SQL enabled.
            vm.Toolbar.UpdateExportSourceState(hasExportSource: true, canExportRawTrace: false, isIncomplete: true, rawUnavailableReason: "Capture incomplete.");
            WpfStaHost.PumpDispatcher();
            TestAssert.True(exportBtn.IsEnabled, "Export dropdown stays enabled for CSV/SQL.");
            TestAssert.True(!rawItem.IsEnabled && csvItem.IsEnabled && sqlItem.IsEnabled, "Only raw .trc item should disable when source is incomplete.");
            TestAssert.Equal(Visibility.Collapsed, exportStrip.Visibility);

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
            CleanupTempDirectory(tempDir);
        }
    }

    private static bool IsLogicalDescendantOf(DependencyObject ancestor, DependencyObject node)
    {
        DependencyObject? current = LogicalTreeHelper.GetParent(node);
        while (current is not null)
        {
            if (ReferenceEquals(current, ancestor))
            {
                return true;
            }

            current = LogicalTreeHelper.GetParent(current);
        }

        return false;
    }

    private static byte[] Combine(params byte[][] parts)
    {
        int total = 0;
        for (int i = 0; i < parts.Length; i++)
        {
            total += parts[i].Length;
        }

        byte[] result = new byte[total];
        int offset = 0;
        for (int i = 0; i < parts.Length; i++)
        {
            Buffer.BlockCopy(parts[i], 0, result, offset, parts[i].Length);
            offset += parts[i].Length;
        }

        return result;
    }

    private static void AssertBytesEqual(byte[] expected, byte[] actual)
    {
        TestAssert.Equal(expected.Length, actual.Length);
        for (int i = 0; i < expected.Length; i++)
        {
            if (expected[i] != actual[i])
            {
                throw new Exception("Byte mismatch at offset " + i + ": expected 0x" +
                                    expected[i].ToString("X2") + ", actual 0x" + actual[i].ToString("X2"));
            }
        }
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

    private static void AppendBytes(string path, byte[] bytes)
    {
        using var stream = new FileStream(path, FileMode.OpenOrCreate, FileAccess.Write, FileShare.ReadWrite);
        stream.Seek(0, SeekOrigin.End);
        stream.Write(bytes, 0, bytes.Length);
        stream.Flush();
    }

    private static string CreateTempDirectory()
    {
        string path = Path.Combine(Path.GetTempPath(), "aot-issue14-dt-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(path);
        return path;
    }

    private static void CleanupTempDirectory(string path)
    {
        try
        {
            if (Directory.Exists(path))
            {
                Directory.Delete(path, recursive: true);
            }
        }
        catch (IOException)
        {
        }
        catch (UnauthorizedAccessException)
        {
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

    private sealed class GatingExportFileSystem : ITraceExportFileSystem
    {
        private readonly FileSystemTraceExportFileSystem _inner = new();
        private readonly string _targetPath;
        private readonly ManualResetEventSlim _writeEntered;
        private readonly ManualResetEventSlim _releaseWrite;

        public GatingExportFileSystem(
            string targetPath,
            ManualResetEventSlim writeEntered,
            ManualResetEventSlim releaseWrite)
        {
            _targetPath = targetPath;
            _writeEntered = writeEntered;
            _releaseWrite = releaseWrite;
        }

        public bool TempDeleted { get; private set; }

        public bool FileExists(string path) => _inner.FileExists(path);

        public bool DirectoryExists(string path) => _inner.DirectoryExists(path);

        public TraceExportAliasCheck CheckSourceAlias(
            string destinationPath,
            TraceExportSourceMetadata? source,
            ITraceFileHandle? openSourceHandle) =>
            _inner.CheckSourceAlias(destinationPath, source, openSourceHandle);

        public Stream CreateTempFile(string destinationPath, out string tempPath)
        {
            tempPath = Path.Combine(Path.GetDirectoryName(_targetPath)!, ".aot-export-gate-" + Guid.NewGuid().ToString("N") + ".tmp");
            return new GatingStream(_writeEntered, _releaseWrite);
        }

        public void CommitTempFile(string tempPath, string destinationPath, bool allowOverwrite) =>
            _inner.CommitTempFile(tempPath, destinationPath, allowOverwrite);

        public void DeleteTempFile(string tempPath)
        {
            TempDeleted = true;
            _inner.DeleteTempFile(tempPath);
        }
    }

    private sealed class GatingStream : MemoryStream
    {
        private readonly ManualResetEventSlim _writeEntered;
        private readonly ManualResetEventSlim _releaseWrite;

        public GatingStream(ManualResetEventSlim writeEntered, ManualResetEventSlim releaseWrite)
        {
            _writeEntered = writeEntered;
            _releaseWrite = releaseWrite;
        }

        public override void Write(byte[] buffer, int offset, int count)
        {
            _writeEntered.Set();
            _releaseWrite.Wait(5000);
            base.Write(buffer, offset, count);
        }
    }
}

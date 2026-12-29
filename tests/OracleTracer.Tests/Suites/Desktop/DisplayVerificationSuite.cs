using System;
using System.Collections.Generic;
using System.Globalization;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Data;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Shapes;
using System.Windows.Shell;
using System.Windows.Threading;
using OracleTracer.Connection;
using OracleTracer.Features.Connection;
using OracleTracer.Features.EventDetails;
using OracleTracer.Features.Sessions;
using OracleTracer.Features.Toolbar;
using OracleTracer.Features.TraceEvents;
using OracleTracer.Features.TracePaths;
using OracleTracer.Parsing;
using OracleTracer.Paths;
using OracleTracer.Sessions;
using OracleTracer.Tests.Support;
using OracleTracer.Tests.TestDoubles.Desktop;
using OracleTracer.Tests.TestDoubles.Paths;
using OracleTracer.Tracing;

namespace OracleTracer.Tests.Suites.Desktop;

internal static class DisplayVerificationSuite
{
    private const double MinWindowWidthDip = 760.0;
    private const double MinWindowHeightDip = 460.0;
    private const double DefaultWindowWidthDip = 1280.0;
    private const double DefaultWindowHeightDip = 760.0;
    private const string LongLinuxTracePath =
        "/u01/app/oracle/diag/rdbms/enterprise_billing_primary/PROD_RAC_CLUSTER_NODE_02/trace/PROD_RAC_CLUSTER_NODE_02_ora_123456_synthetic_worker.trc";
    private const string LongWindowsTracePath =
        @"D:\OracleDiag\rdbms\synthetic_db\inst01\trace\inst01_ora_987654_very_long_synthetic_trace_file_name.trc";
    private const string LongSqlText =
        "SELECT o.order_id, o.customer_account_identifier, c.billing_region_code, l.product_sku_code, " +
        "SUM(l.quantity * l.unit_price_amount) AS extended_total_amount\r\n" +
        "FROM synthetic_schema.enterprise_customer_orders o\r\n" +
        "INNER JOIN synthetic_schema.enterprise_customer_accounts c ON c.account_id = o.account_id\r\n" +
        "INNER JOIN synthetic_schema.enterprise_order_line_items l ON l.order_id = o.order_id\r\n" +
        "WHERE o.created_timestamp_utc >= TO_TIMESTAMP(:start_utc, 'YYYY-MM-DD\"T\"HH24:MI:SS')\r\n" +
        "  AND o.order_status_code IN ('PENDING_VALIDATION', 'APPROVED_FOR_FULFILLMENT', 'PARTIALLY_SHIPPED')\r\n" +
        "GROUP BY o.order_id, o.customer_account_identifier, c.billing_region_code, l.product_sku_code\r\n" +
        "ORDER BY extended_total_amount DESC";

    public static void TestIntegratedLayoutAcrossDpiAndWorkAreaSizesOnSta()
    {
        WpfStaHost.EnsureApplication();
        SynchronizationContextResetter sync = SynchronizationContextResetter.UseDispatcher();
        MainViewModel? vm = null;
        MainWindow? window = null;

        try
        {
            var scenarios = BuildLayoutScenarios();
            vm = CreatePopulatedMainViewModel();
            window = new MainWindow(vm);
            PopulateSyntheticNotice(window, "Synthetic long notice: disconnected safely after verifying trace session state and releasing local resources without saving credentials.");

            // Verify valid export-enabled state with live bindings before entering export.
            ThemeManager.Apply(AppTheme.Light);
            LayoutScaledWindow(window, DefaultWindowWidthDip, DefaultWindowHeightDip, 1.0, useHeightFromContent: false);
            AssertExportBindingsAndState(
                window,
                vm,
                expectedExporting: false,
                expectedSourceEnabled: true,
                context: "Light export-enabled initial");

            // Confirm active live capture rejects export (mutually exclusive states).
            using (var retryingVm = new MainViewModel(
                traceFileProbe: new FakeTraceFileProbe((_, _) => TraceFileProbeResult.Accessible(4096)),
                tracePathAccessStore: new InMemoryTracePathAccessStore(),
                lastConnectionProfileStore: new InMemoryLastConnectionProfileStore(),
                themePreferenceStore: new InMemoryThemePreferenceStore()))
            {
                var identity = new DatabaseIdentity("SYNTH_DB", "INST1", "19.21.0.0.0");
                var pin = new TraceTargetPin(1, identity, 101, 41001, LongLinuxTracePath);
                var baseline = new TraceBaselineInfo(
                    pin,
                    LongLinuxTracePath,
                    @"Z:\oracle_diag\primary\inst02\PROD_RAC_CLUSTER_NODE_02_ora_123456_synthetic_worker.trc",
                    initialOffset: 1024,
                    fileWasAbsent: false,
                    usedDirectAccess: false,
                    capturedAtUtc: new DateTimeOffset(2026, 1, 15, 10, 0, 0, TimeSpan.Zero),
                    fileIdentityDisplay: "vol1:idx42");
                retryingVm.TraceEventsPanel.ApplyLiveStreamState(new LiveTraceStreamSnapshot(
                    captureId: 1,
                    status: LiveTraceStreamStatus.RetryingRead,
                    target: pin,
                    baseline: baseline,
                    startedAtUtc: new DateTimeOffset(2026, 1, 15, 10, 0, 0, TimeSpan.Zero),
                    stoppedAtUtc: null,
                    bytesRead: 4096,
                    currentOffset: 5120,
                    eventsParsed: 11,
                    truncatedEventCount: 1,
                    isError: false,
                    isWarning: true,
                    isFinalized: false,
                    statusText: "Retrying read from synthetic trace source.",
                    exportMetadata: null,
                    fileAccessState: LiveTraceFileAccessState.Accessible));
                TestAssert.True(retryingVm.TraceEventsPanel.IsLiveCaptureActiveOrDraining, "RetryingRead must be treated as active.");
                TestAssert.True(!retryingVm.TraceEventsPanel.TryBeginExport("Should be blocked"), "Active live capture must reject TryBeginExport.");
                TestAssert.True(!retryingVm.IsExporting && !retryingVm.CanExport, "Active live capture must not export.");
            }

            // Enter export-active state on the finalized live capture and assert TryBeginExport succeeds.
            const string activeExportStatus = "Exporting filtered visible events to enterprise-billing-synthetic-export.csv…";
            TestAssert.True(
                vm.TraceEventsPanel.TryBeginExport(activeExportStatus),
                "Finalized live capture must allow TryBeginExport.");
            WpfStaHost.PumpDispatcher();
            LayoutScaledWindow(window, DefaultWindowWidthDip, DefaultWindowHeightDip, 1.0, useHeightFromContent: false);
            AssertExportBindingsAndState(
                window,
                vm,
                expectedExporting: true,
                expectedSourceEnabled: true,
                context: "Light export-active",
                expectedStatusText: activeExportStatus);

            foreach (AppTheme theme in new[] { AppTheme.Light, AppTheme.Dark })
            {
                ThemeManager.Apply(theme);

                foreach (LayoutScenario scenario in scenarios)
                {
                    string context = theme + " " + scenario.Name;
                    window.WindowState = scenario.IsMaximized ? WindowState.Maximized : WindowState.Normal;
                    LayoutScaledWindow(window, scenario.PhysicalWidth, scenario.PhysicalHeight, scenario.DpiScale, useHeightFromContent: false);

                    AssertMainWindowIntegratedLayout(window, vm, scenario, context);

                    // Also exercise the Raw trace tab at representative 100%, 125%, 150%, and 200% default/minimum cases.
                    if (scenario.CheckRawTab)
                    {
                        vm.EventDetailsPanel.DetailsTabIndex = 1;
                        LayoutScaledWindow(window, scenario.PhysicalWidth, scenario.PhysicalHeight, scenario.DpiScale, useHeightFromContent: false);
                        EventDetailsView details = WpfStaHost.RequireControl<EventDetailsView>(window, "EventDetailsView");
                        TextBox rawEvent = WpfStaHost.RequireControl<TextBox>(details, "RawEventTextBox");
                        TextBox rawBinds = WpfStaHost.RequireControl<TextBox>(details, "RawBindsTextBox");
                        TestAssert.True(rawEvent.ActualWidth > 0 && rawEvent.ActualHeight > 0, context + ": RawEventTextBox must lay out visibly.");
                        TestAssert.True(rawBinds.ActualWidth > 0 && rawBinds.ActualHeight > 0, context + ": RawBindsTextBox must lay out visibly.");
                        vm.EventDetailsPanel.DetailsTabIndex = 0;
                    }
                }
            }

            // End export and confirm the strip collapses and export bindings re-enable.
            vm.TraceEventsPanel.EndExport();
            WpfStaHost.PumpDispatcher();
            window.WindowState = WindowState.Normal;
            LayoutScaledWindow(window, DefaultWindowWidthDip, DefaultWindowHeightDip, 1.0, useHeightFromContent: false);
            AssertExportBindingsAndState(
                window,
                vm,
                expectedExporting: false,
                expectedSourceEnabled: true,
                context: "Dark export-ended");
        }
        finally
        {
            window?.Close();
            vm?.Dispose();
            ThemeManager.Apply(AppTheme.Light);
            sync.Dispose();
        }
    }

    public static void TestAccessibilityFocusMenusAndPlainTextHygieneOnSta()
    {
        WpfStaHost.EnsureApplication();
        SynchronizationContextResetter sync = SynchronizationContextResetter.UseDispatcher();
        MainViewModel? vm = null;
        MainWindow? window = null;
        ConnectDialog? connectDialog = null;
        TraceOptionsDialog? optionsDialog = null;
        TracePathMappingDialog? mappingDialog = null;

        try
        {
            vm = CreatePopulatedMainViewModel();
            window = new MainWindow(vm);
            PopulateSyntheticNotice(window, "Synthetic status notice for plain-text and accessibility audit.");
            connectDialog = new ConnectDialog(CreateLongSyntheticProfile());
            optionsDialog = new TraceOptionsDialog(new TraceOptions
            {
                CaptureWaits = true,
                CaptureBindValues = true,
                EnableTimeLimit = true,
                AutoStopMinutes = 15
            });
            mappingDialog = new TracePathMappingDialog(CreateSyntheticMappings());

            Window[] allWindows = { window, connectDialog, optionsDialog, mappingDialog };

            foreach (AppTheme theme in new[] { AppTheme.Light, AppTheme.Dark })
            {
                ThemeManager.Apply(theme);
                string context = theme + " theme";

                LayoutScaledWindow(window, DefaultWindowWidthDip, DefaultWindowHeightDip, 1.0, useHeightFromContent: false);
                LayoutScaledWindow(connectDialog, connectDialog.Width, 0, 1.0, useHeightFromContent: true);
                LayoutScaledWindow(optionsDialog, optionsDialog.Width, 0, 1.0, useHeightFromContent: true);
                LayoutScaledWindow(mappingDialog, mappingDialog.Width, 0, 1.0, useHeightFromContent: true);

                // Plain-text hygiene: no Ellipse status dots, no gradients, no badge backgrounds, no unexpected effects/pills.
                foreach (Window w in allWindows)
                {
                    FrameworkElement root = RequireWindowTemplateRoot(w);
                    AssertNoBadgesGradientsOrUnexpectedEffects(root, context + " " + w.GetType().Name);
                }

                // Parenthesized counts remain visible as plain text.
                SessionsView sessionsView = WpfStaHost.RequireControl<SessionsView>(window, "SessionsView");
                TraceEventsHeaderView eventsHeader = WpfStaHost.RequireControl<TraceEventsHeaderView>(window, "TraceEventsHeaderView");
                TestAssert.True(ContainsVisualText(sessionsView, "(" + vm.SessionsPanel.VisibleSessionCount.ToString(CultureInfo.InvariantCulture) + ")"),
                    context + ": Sessions count must render in parentheses.");
                TextBlock eventCount = WpfStaHost.RequireControl<TextBlock>(eventsHeader, "VisibleEventCountTextBlock");
                TestAssert.Equal("(" + vm.TraceEventsPanel.VisibleEventCount.ToString(CultureInfo.InvariantCulture) + ")", eventCount.Text);

                // Interactive control accessibility & focus-cue checks across MainWindow and dialogs.
                AssertInteractiveControlsAccessibleAndFocusable(window, context + " MainWindow");
                AssertInteractiveControlsAccessibleAndFocusable(connectDialog, context + " ConnectDialog");
                AssertInteractiveControlsAccessibleAndFocusable(optionsDialog, context + " TraceOptionsDialog");
                AssertInteractiveControlsAccessibleAndFocusable(mappingDialog, context + " TracePathMappingDialog");

                // Notice banner stays non-modal and non-hit-testable.
                Border noticeBanner = WpfStaHost.RequireControl<Border>(window, "NoticeBanner");
                TestAssert.True(!noticeBanner.IsHitTestVisible, context + ": NoticeBanner must remain non-hit-testable.");

                // Read-only detail/path/recovery text boxes remain selectable/copyable.
                string[] readOnlyBoxes =
                {
                    "OriginalTracePathTextBox",
                    "TracePathStatusTextBox",
                    "TraceControlStatusTextBox",
                    "TraceControlRecoveryTextBox"
                };
                foreach (string name in readOnlyBoxes)
                {
                    TextBox tb = WpfStaHost.RequireControl<TextBox>(sessionsView, name);
                    TestAssert.True(tb.IsReadOnly && tb.Focusable, context + ": " + name + " must stay read-only and focusable for copying.");
                }

                EventDetailsView detailsView = WpfStaHost.RequireControl<EventDetailsView>(window, "EventDetailsView");
                foreach (string name in new[] { "WaitTextBox", "ErrorTextBox", "StatementTextBox", "RecordTextBox", "RawEventTextBox", "RawBindsTextBox" })
                {
                    TextBox tb = WpfStaHost.RequireControl<TextBox>(detailsView, name);
                    TestAssert.True(tb.IsReadOnly && tb.Focusable, context + ": " + name + " must stay read-only and focusable for copying.");
                }

                // Menu & ComboBox popups: accessible names, bindings, theme parity, non-zero layout, and neutral shadow-only check (D-08).
                AssertExportMenuAccessibleAndThemed(window, theme, expectedEnabled: true);
                AssertComboBoxPopupLayoutAndTheme(WpfStaHost.RequireControl<ComboBox>(sessionsView, "SessionStatusComboBox"), theme, context + " SessionStatusComboBox");
                AssertComboBoxPopupLayoutAndTheme(WpfStaHost.RequireControl<ComboBox>(eventsHeader, "EventKindComboBox"), theme, context + " EventKindComboBox");
                AssertComboBoxPopupLayoutAndTheme(WpfStaHost.RequireControl<ComboBox>(sessionsView, "TraceAccessComboBox"), theme, context + " TraceAccessComboBox");
                AssertComboBoxPopupLayoutAndTheme(WpfStaHost.RequireControl<ComboBox>(connectDialog, "IdentifierKindComboBox"), theme, context + " IdentifierKindComboBox");

                // Verify export-active Cancel button accessibility and disabled ExportMenu state without conflicting live capture.
                const string exportAuditStatus = "Exporting synthetic accessibility check…";
                TestAssert.True(
                    vm.TraceEventsPanel.TryBeginExport(exportAuditStatus),
                    context + ": finalized live capture must allow TryBeginExport.");
                try
                {
                    WpfStaHost.PumpDispatcher();
                    LayoutScaledWindow(window, DefaultWindowWidthDip, DefaultWindowHeightDip, 1.0, useHeightFromContent: false);
                    AssertExportBindingsAndState(window, vm, expectedExporting: true, expectedSourceEnabled: true, context + " export-active", exportAuditStatus);
                    AssertInteractiveControlsAccessibleAndFocusable(window, context + " MainWindow (export active)");
                    AssertExportMenuAccessibleAndThemed(window, theme, expectedEnabled: false);
                }
                finally
                {
                    vm.TraceEventsPanel.EndExport();
                    WpfStaHost.PumpDispatcher();
                }
            }
        }
        finally
        {
            mappingDialog?.Close();
            optionsDialog?.Close();
            connectDialog?.Close();
            window?.Close();
            vm?.Dispose();
            ThemeManager.Apply(AppTheme.Light);
            sync.Dispose();
        }
    }

    public static void TestContrastMatrixLightAndDarkOnSta()
    {
        WpfStaHost.EnsureApplication();
        SynchronizationContextResetter sync = SynchronizationContextResetter.UseDispatcher();
        MainViewModel? vm = null;
        MainWindow? window = null;

        try
        {
            vm = CreatePopulatedMainViewModel();
            window = new MainWindow(vm);

            foreach (AppTheme theme in new[] { AppTheme.Light, AppTheme.Dark })
            {
                ThemeManager.Apply(theme);
                LayoutScaledWindow(window, DefaultWindowWidthDip, DefaultWindowHeightDip, 1.0, useHeightFromContent: false);

                string ctx = theme.ToString();

                // Core readable text pairs expected to meet WCAG AA >= 4.5:1 in both themes.
                AssertResourceContrast(ctx, "TitleBarFgBrush", "TitleBarBgBrush", 4.5);
                AssertResourceContrast(ctx, "TitleBarInactiveFgBrush", "TitleBarBgBrush", 4.5);
                AssertResourceContrast(ctx, "TitleBarButtonFgBrush", "TitleBarBgBrush", 4.5);
                AssertResourceContrast(ctx, "TitleBarCloseHoverFgBrush", "TitleBarCloseHoverBgBrush", 4.5);
                AssertResourceContrast(ctx, "TextPrimaryBrush", "SurfaceBrush", 4.5);
                AssertResourceContrast(ctx, "TextPrimaryBrush", "SurfaceSubtleBrush", 4.5);
                AssertResourceContrast(ctx, "TextPrimaryBrush", "SurfaceCodeBrush", 4.5);
                AssertResourceContrast(ctx, "TextPrimaryBrush", "WindowBgBrush", 4.5);
                AssertResourceContrast(ctx, "TextSecondaryBrush", "SurfaceBrush", 4.5);
                AssertResourceContrast(ctx, "TextSecondaryBrush", "SurfaceSubtleBrush", 4.5);
                AssertResourceContrast(ctx, "TextMutedBrush", "SurfaceBrush", 4.5);
                AssertResourceContrast(ctx, "ColumnHeaderTextBrush", "SurfaceSubtleBrush", 4.5);
                AssertResourceContrast(ctx, "StatementTextBrush", "SurfaceCodeBrush", 4.5);
                AssertResourceContrast(ctx, "BlueSelectTextBrush", "BlueSelectBgBrush", 4.5);
                AssertResourceContrast(ctx, "BlueAccentBrush", "SurfaceBrush", 4.5);
                AssertResourceContrast(ctx, "PendingTextBrush", "SurfaceBrush", 4.5);
                AssertResourceContrast(ctx, "PendingTextBrush", "SurfaceSubtleBrush", 4.5);
                AssertResourceContrast(ctx, "ErrorTextBrush", "SurfaceBrush", 4.5);
                AssertResourceContrast(ctx, "ErrorTextBrush", "SurfaceSubtleBrush", 4.5);
                AssertResourceContrast(ctx, "ErrorTextBrush", "SurfaceCodeBrush", 4.5);
                AssertResourceContrast(ctx, "ToastFgBrush", "ToastBgBrush", 4.5);
                AssertResourceContrast(ctx, "PrimaryTextBrush", "PrimaryBrush", 4.5);
                AssertResourceContrast(ctx, "PrimaryTextBrush", "PrimaryHoverBrush", 4.5);
                AssertResourceContrast(ctx, "TraceStartTextBrush", "TraceAccentBrush", 4.5);
                AssertResourceContrast(ctx, "TraceStartTextBrush", "TraceStartHoverBrush", 4.5);
                AssertResourceContrast(ctx, "TraceStartTextBrush", "TraceStartPressedBrush", 4.5);
                AssertResourceContrast(ctx, "TraceStartDisabledFgBrush", "TraceStartDisabledBgBrush", 4.5);
                AssertResourceContrast(ctx, "TraceAccentBrush", "SurfaceBrush", 3.0);
                AssertResourceContrast(ctx, "StopTextBrush", "StopBrush", 4.5);
                AssertResourceContrast(ctx, "StopTextBrush", "StopHoverBrush", 4.5);
                AssertResourceContrast(ctx, "ToolbarButtonFgBrush", "ToolbarButtonBgBrush", 4.5);
                AssertResourceContrast(ctx, "TextPrimaryBrush", "ButtonLightHoverBgBrush", 4.5);

                // Semantic event kind and session status foregrounds on normal SurfaceBrush.
                AssertResourceContrast(ctx, "EventKindSelectBrush", "SurfaceBrush", 4.5);
                AssertResourceContrast(ctx, "EventKindUpdateBrush", "SurfaceBrush", 4.5);
                AssertResourceContrast(ctx, "EventKindInsertBrush", "SurfaceBrush", 4.5);
                AssertResourceContrast(ctx, "EventKindBeginBrush", "SurfaceBrush", 4.5);
                AssertResourceContrast(ctx, "EventKindErrorBrush", "SurfaceBrush", 4.5);
                AssertResourceContrast(ctx, "EventKindDefaultBrush", "SurfaceBrush", 4.5);
                AssertResourceContrast(ctx, "SessionStatusActiveBrush", "SurfaceBrush", 4.5);
                AssertResourceContrast(ctx, "SessionStatusAlertBrush", "SurfaceBrush", 4.5);
                AssertResourceContrast(ctx, "SessionStatusDefaultBrush", "SurfaceBrush", 4.5);

                // Selected-row semantic pairs: Light passes >= 4.5:1; Dark has documented defects D-10c/d/e (4.27-4.49:1).
                double selectedSemanticFloor = theme == AppTheme.Light ? 4.5 : 4.2;
                AssertResourceContrast(ctx, "EventKindSelectBrush", "BlueSelectBgBrush", 4.5);
                AssertResourceContrast(ctx, "EventKindUpdateBrush", "BlueSelectBgBrush", 4.5);
                AssertResourceContrast(ctx, "EventKindInsertBrush", "BlueSelectBgBrush", 4.5);
                AssertResourceContrast(ctx, "SessionStatusActiveBrush", "BlueSelectBgBrush", 4.5);
                AssertResourceContrast(ctx, "EventKindBeginBrush", "BlueSelectBgBrush", selectedSemanticFloor);   // D-10d: Dark ~4.35:1
                AssertResourceContrast(ctx, "EventKindErrorBrush", "BlueSelectBgBrush", selectedSemanticFloor);   // D-10c: Dark ~4.27:1
                AssertResourceContrast(ctx, "SessionStatusAlertBrush", "BlueSelectBgBrush", selectedSemanticFloor); // D-10c: Dark ~4.27:1
                AssertResourceContrast(ctx, "EventKindDefaultBrush", "BlueSelectBgBrush", selectedSemanticFloor); // D-10e: Dark ~4.49:1
                AssertResourceContrast(ctx, "SessionStatusDefaultBrush", "BlueSelectBgBrush", selectedSemanticFloor); // D-10e: Dark ~4.49:1

                if (theme == AppTheme.Light)
                {
                    // Pre-existing Light contrast defects documented in docs/display-review.md (do not modify production code in #57).
                    AssertResourceContrast(ctx, "TextMutedBrush", "SurfaceSubtleBrush", 4.2);       // D-10a: ~4.36:1 (< 4.5:1)
                    AssertResourceContrast(ctx, "FocusRingBrush", "SurfaceBrush", 2.5);             // D-10b: ~2.77:1 (< 3.0:1)
                    AssertResourceContrast(ctx, "FocusRingBrush", "SurfaceSubtleBrush", 2.5);       // D-10b: ~2.58:1 (< 3.0:1)
                    AssertResourceContrast(ctx, "TextPlaceholderBrush", "SurfaceBrush", 2.8);       // D-10f: ~3.06:1 (< 4.5:1)
                    AssertResourceContrast(ctx, "TextPlaceholderBrush", "SurfaceCodeBrush", 2.8);   // D-10f: ~2.90:1 (< 4.5:1)
                }
                else
                {
                    AssertResourceContrast(ctx, "TextMutedBrush", "SurfaceSubtleBrush", 4.5);
                    AssertResourceContrast(ctx, "TextMutedBrush", "SurfaceCodeBrush", 4.5);
                    AssertResourceContrast(ctx, "FocusRingBrush", "SurfaceBrush", 3.0);
                    AssertResourceContrast(ctx, "TextPlaceholderBrush", "SurfaceBrush", 4.2);       // D-10g: ~4.44:1 (< 4.5:1)
                    AssertResourceContrast(ctx, "TextPlaceholderBrush", "SurfaceCodeBrush", 4.5);
                }

                // Confirm realized DataGrid cells bind live theme brushes (not stale static values).
                SessionsView sessionsView = WpfStaHost.RequireControl<SessionsView>(window, "SessionsView");
                DataGrid sessionsGrid = WpfStaHost.RequireControl<DataGrid>(sessionsView, "SessionsDataGrid");
                DataGridRow activeRow = RealizeRow(sessionsGrid, 0, ctx + " Active session");
                AssertBrushMatchesResource(FindVisualTextBlock(activeRow, "Active")?.Foreground, "SessionStatusActiveBrush", ctx + " Active cell");
                DataGridRow blockedRow = RealizeRow(sessionsGrid, 5, ctx + " Blocked session");
                AssertBrushMatchesResource(FindVisualTextBlock(blockedRow, "BLOCKED")?.Foreground, "SessionStatusAlertBrush", ctx + " Blocked cell");

                TraceEventsView eventsView = FindLogicalDescendant<TraceEventsView>(window)
                    ?? throw new Exception("MainWindow must contain TraceEventsView.");
                DataGrid eventsGrid = WpfStaHost.RequireControl<DataGrid>(eventsView, "TraceEventsDataGrid");
                DataGridRow selectRow = RealizeRow(eventsGrid, 1, ctx + " SELECT event");
                AssertBrushMatchesResource(FindVisualTextBlock(selectRow, "SELECT")?.Foreground, "EventKindSelectBrush", ctx + " SELECT cell");
                DataGridRow errorRow = RealizeRow(eventsGrid, 7, ctx + " ERROR event");
                AssertBrushMatchesResource(FindVisualTextBlock(errorRow, "ERROR")?.Foreground, "EventKindErrorBrush", ctx + " ERROR cell");
            }
        }
        finally
        {
            window?.Close();
            vm?.Dispose();
            ThemeManager.Apply(AppTheme.Light);
            sync.Dispose();
        }
    }

    public static void TestDialogsSyntheticLongDataAndValidationFocusAcrossDpiOnSta()
    {
        WpfStaHost.EnsureApplication();
        SynchronizationContextResetter sync = SynchronizationContextResetter.UseDispatcher();
        ConnectDialog? connectDialog = null;
        TraceOptionsDialog? optionsDialog = null;
        TracePathMappingDialog? mappingDialog = null;

        try
        {
            double[] dpiScales = { 1.0, 1.25, 1.5, 2.0 };
            LastConnectionProfile longProfile = CreateLongSyntheticProfile();

            connectDialog = new ConnectDialog(longProfile);
            optionsDialog = new TraceOptionsDialog(new TraceOptions
            {
                CaptureWaits = true,
                CaptureBindValues = true,
                EnableTimeLimit = true,
                AutoStopMinutes = 15
            });
            mappingDialog = new TracePathMappingDialog(CreateSyntheticMappings());

            // Verify validation error surfaces and text selection works on invalid fields without showing windows.
            TextBox connectPort = WpfStaHost.RequireControl<TextBox>(connectDialog, "PortTextBox");
            Button connectBtn = WpfStaHost.RequireControl<Button>(connectDialog, "ConnectButton");
            TextBlock connectError = WpfStaHost.RequireControl<TextBlock>(connectDialog, "ValidationErrorTextBlock");
            connectPort.Text = "99999";
            connectBtn.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            TestAssert.Equal(Visibility.Visible, connectError.Visibility);
            TestAssert.Equal(connectPort.Text.Length, connectPort.SelectionLength);
            connectPort.Text = "1521";
            connectBtn.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            TestAssert.Equal(Visibility.Visible, connectError.Visibility);
            TestAssert.True(connectError.Text.IndexOf("password", StringComparison.OrdinalIgnoreCase) >= 0,
                "ConnectDialog must report empty password when restored profile fields are valid.");

            TextBox minutesBox = WpfStaHost.RequireControl<TextBox>(optionsDialog, "AutoStopMinutesTextBox");
            Button optionsSave = WpfStaHost.RequireControl<Button>(optionsDialog, "SaveButton");
            TextBlock optionsError = WpfStaHost.RequireControl<TextBlock>(optionsDialog, "ValidationErrorTextBlock");
            minutesBox.Text = "0";
            optionsSave.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            TestAssert.Equal(Visibility.Visible, optionsError.Visibility);
            TestAssert.Equal(minutesBox.Text.Length, minutesBox.SelectionLength);

            TextBox serverDirBox = WpfStaHost.RequireControl<TextBox>(mappingDialog, "ServerDirectoryTextBox");
            TextBox targetDirBox = WpfStaHost.RequireControl<TextBox>(mappingDialog, "TargetDirectoryTextBox");
            Button mappingSave = WpfStaHost.RequireControl<Button>(mappingDialog, "SaveButton");
            TextBlock mappingError = WpfStaHost.RequireControl<TextBlock>(mappingDialog, "ValidationErrorTextBlock");
            serverDirBox.Text = "/u01/app/oracle/diag/rdbms/pending_unadded/trace";
            targetDirBox.Text = string.Empty;
            mappingSave.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            TestAssert.Equal(Visibility.Visible, mappingError.Visibility);
            TestAssert.True(mappingError.Text.IndexOf("Add mapping", StringComparison.OrdinalIgnoreCase) >= 0,
                "TracePathMappingDialog must block saving un-added pending inputs.");

            // Check layout across all 4 DPI scales and both themes (Service name + SID on ConnectDialog).
            foreach (AppTheme theme in new[] { AppTheme.Light, AppTheme.Dark })
            {
                ThemeManager.Apply(theme);

                foreach (double scale in dpiScales)
                {
                    string ctx = theme + " @" + ((int)Math.Round(scale * 100)).ToString(CultureInfo.InvariantCulture) + "%";

                    foreach (int identifierMode in new[] { 0, 1 })
                    {
                        ComboBox kindCombo = WpfStaHost.RequireControl<ComboBox>(connectDialog, "IdentifierKindComboBox");
                        kindCombo.SelectedIndex = identifierMode;
                        LayoutScaledWindow(connectDialog, connectDialog.Width, 0, scale, useHeightFromContent: true);
                        AssertDialogLayoutClean(connectDialog, scale, ctx + " ConnectDialog mode=" + identifierMode);
                        AssertButtonsNoOverlap(connectDialog, ctx + " ConnectDialog");
                    }

                    LayoutScaledWindow(optionsDialog, optionsDialog.Width, 0, scale, useHeightFromContent: true);
                    AssertDialogLayoutClean(optionsDialog, scale, ctx + " TraceOptionsDialog");
                    AssertButtonsNoOverlap(optionsDialog, ctx + " TraceOptionsDialog");

                    LayoutScaledWindow(mappingDialog, mappingDialog.Width, 0, scale, useHeightFromContent: true);
                    AssertDialogLayoutClean(mappingDialog, scale, ctx + " TracePathMappingDialog");
                    AssertButtonsNoOverlap(mappingDialog, ctx + " TracePathMappingDialog");

                    DataGrid mappingsGrid = WpfStaHost.RequireControl<DataGrid>(mappingDialog, "MappingsDataGrid");
                    TestAssert.True(mappingsGrid.ActualHeight <= 161.0, ctx + ": MappingsDataGrid must respect bounded MaxHeight=160.");
                }
            }
        }
        finally
        {
            mappingDialog?.Close();
            optionsDialog?.Close();
            connectDialog?.Close();
            ThemeManager.Apply(AppTheme.Light);
            sync.Dispose();
        }
    }

    private static List<LayoutScenario> BuildLayoutScenarios()
    {
        var scenarios = new List<LayoutScenario>();
        var initial = new WindowChromeBehavior.NativeMinMaxInfo
        {
            MinTrackSize = new WindowChromeBehavior.NativePoint { X = 120, Y = 80 },
            MaxTrackSize = new WindowChromeBehavior.NativePoint { X = 8192, Y = 8192 }
        };

        double[] scales = { 1.0, 1.25, 1.5, 2.0 };
        foreach (double scale in scales)
        {
            string pct = ((int)Math.Round(scale * 100)).ToString(CultureInfo.InvariantCulture) + "%";

            // Minimum size (760x460 DIPs) simulated via LayoutTransform scale (not per-monitor DPI).
            scenarios.Add(new LayoutScenario(
                "Min 760x460 @" + pct,
                MinWindowWidthDip * scale,
                MinWindowHeightDip * scale,
                scale,
                isMaximized: false,
                isMinimumHeight: true,
                checkRawTab: false));

            // Default size (1280x760 DIPs) simulated via LayoutTransform scale (not per-monitor DPI).
            scenarios.Add(new LayoutScenario(
                "Default 1280x760 @" + pct,
                DefaultWindowWidthDip * scale,
                DefaultWindowHeightDip * scale,
                scale,
                isMaximized: false,
                isMinimumHeight: false,
                checkRawTab: true));

            // Representative 1920x1080 maximized work area minus taskbar (40px * scale).
            int taskbarPx = (int)Math.Round(40.0 * scale);
            WindowChromeBehavior.NativeMinMaxInfo max1080 = WindowChromeBehavior.ComputeMinMaxInfo(
                new WindowChromeBehavior.NativeRect { Left = 0, Top = 0, Right = 1920, Bottom = 1080 },
                new WindowChromeBehavior.NativeRect { Left = 0, Top = 0, Right = 1920, Bottom = 1080 - taskbarPx },
                MinWindowWidthDip,
                MinWindowHeightDip,
                double.PositiveInfinity,
                double.PositiveInfinity,
                scale,
                scale,
                initial);
            scenarios.Add(new LayoutScenario(
                "Max 1920x1080 @" + pct + " (" + max1080.MaxSize.X + "x" + max1080.MaxSize.Y + "px)",
                max1080.MaxSize.X,
                max1080.MaxSize.Y,
                scale,
                isMaximized: true,
                isMinimumHeight: false,
                checkRawTab: false));
        }

        // Representative 1366x768 laptop maximized work area at 100% and 125% DPI.
        foreach (double laptopScale in new[] { 1.0, 1.25 })
        {
            string pct = ((int)Math.Round(laptopScale * 100)).ToString(CultureInfo.InvariantCulture) + "%";
            int taskbarPx = (int)Math.Round(40.0 * laptopScale);
            WindowChromeBehavior.NativeMinMaxInfo laptopMax = WindowChromeBehavior.ComputeMinMaxInfo(
                new WindowChromeBehavior.NativeRect { Left = 0, Top = 0, Right = 1366, Bottom = 768 },
                new WindowChromeBehavior.NativeRect { Left = 0, Top = 0, Right = 1366, Bottom = 768 - taskbarPx },
                MinWindowWidthDip,
                MinWindowHeightDip,
                double.PositiveInfinity,
                double.PositiveInfinity,
                laptopScale,
                laptopScale,
                initial);
            scenarios.Add(new LayoutScenario(
                "Laptop 1366x768 @" + pct + " (" + laptopMax.MaxSize.X + "x" + laptopMax.MaxSize.Y + "px)",
                laptopMax.MaxSize.X,
                laptopMax.MaxSize.Y,
                laptopScale,
                isMaximized: true,
                isMinimumHeight: false,
                checkRawTab: false));
        }

        return scenarios;
    }

    private static void AssertMainWindowIntegratedLayout(
        MainWindow window,
        MainViewModel vm,
        LayoutScenario scenario,
        string context)
    {
        FrameworkElement root = RequireWindowTemplateRoot(window);
        Border outerBorder = RequireTemplatePart<Border>(window, "WindowOuterBorder");
        Border titleBar = RequireTemplatePart<Border>(window, "TitleBarBorder");
        TextBlock titleText = RequireTemplatePart<TextBlock>(window, "PART_TitleTextBlock");
        TextBlock versionText = RequireTemplatePart<TextBlock>(window, "PART_TitleVersionTextBlock");
        Button themeToggle = RequireTemplatePart<Button>(window, "PART_ThemeToggleButton");
        Button minBtn = RequireTemplatePart<Button>(window, "PART_MinimizeButton");
        Button maxBtn = RequireTemplatePart<Button>(window, "PART_MaximizeRestoreButton");
        Button closeBtn = RequireTemplatePart<Button>(window, "PART_CloseButton");

        double expectedBorder = scenario.IsMaximized ? 0.0 : 1.0;
        TestAssert.Equal(new Thickness(expectedBorder), outerBorder.BorderThickness);
        TestAssert.True(Math.Abs(titleBar.ActualHeight - 36.0) <= 1.0, context + ": Title bar must remain 36 DIPs tall.");
        TestAssert.True(titleText.ActualWidth > 0, context + ": Title text must remain visible.");
        TestAssert.Equal(Visibility.Visible, versionText.Visibility);
        TestAssert.True(versionText.ActualWidth > 0, context + ": Title version text must remain visible.");

        Rect titleRect = GetBoundsRelativeTo(titleText, titleBar);
        Rect versionRect = GetBoundsRelativeTo(versionText, titleBar);
        Rect toggleRect = GetBoundsRelativeTo(themeToggle, titleBar);
        Rect minRect = GetBoundsRelativeTo(minBtn, titleBar);
        Rect maxRect = GetBoundsRelativeTo(maxBtn, titleBar);
        Rect closeRect = GetBoundsRelativeTo(closeBtn, titleBar);
        AssertNoRectOverlap(titleRect, versionRect, context + " title vs version");
        AssertNoRectOverlap(versionRect, toggleRect, context + " version vs theme toggle");
        AssertNoRectOverlap(titleRect, toggleRect, context + " title vs theme toggle");
        AssertNoRectOverlap(toggleRect, minRect, context + " theme toggle vs minimize");
        AssertNoRectOverlap(minRect, maxRect, context + " minimize vs maximize");
        AssertNoRectOverlap(maxRect, closeRect, context + " maximize vs close");

        ToolbarView toolbar = FindLogicalDescendant<ToolbarView>(window)
            ?? throw new Exception(context + ": ToolbarView missing.");
        SessionsView sessionsView = WpfStaHost.RequireControl<SessionsView>(window, "SessionsView");
        TraceEventsHeaderView eventsHeader = WpfStaHost.RequireControl<TraceEventsHeaderView>(window, "TraceEventsHeaderView");
        EventDetailsView detailsView = WpfStaHost.RequireControl<EventDetailsView>(window, "EventDetailsView");
        Border noticeBanner = WpfStaHost.RequireControl<Border>(window, "NoticeBanner");
        Border footer = FindFooterBorder(window)
            ?? throw new Exception(context + ": Footer border missing.");

        TestAssert.True(toolbar.ActualHeight > 0 && toolbar.ActualWidth > 0, context + ": Toolbar must lay out visibly.");
        TestAssert.True(sessionsView.ActualHeight > 0 && sessionsView.ActualWidth > 0, context + ": SessionsView must lay out visibly.");
        TestAssert.True(eventsHeader.ActualHeight > 0 && eventsHeader.ActualWidth > 0, context + ": TraceEventsHeaderView must lay out visibly.");
        TestAssert.True(detailsView.ActualWidth > 0, context + ": EventDetailsView must retain positive width.");
        if (!scenario.IsMinimumHeight)
        {
            TestAssert.True(detailsView.ActualHeight > 0, context + ": EventDetailsView must lay out with positive height.");
        }

        TestAssert.True(footer.ActualHeight >= 30.0, context + ": Footer status bar must remain visible.");

        // Toolbar internal non-overlap and bounds check.
        Border toolbarBorder = WpfStaHost.RequireControl<Border>(toolbar, "ToolbarBorder");
        FrameworkElement actionsPanel = WpfStaHost.RequireControl<FrameworkElement>(toolbar, "ActionsPanel");
        StackPanel statusPanel = WpfStaHost.RequireControl<StackPanel>(toolbar, "StatusPanel");
        AssertNoRectOverlap(
            GetBoundsRelativeTo(actionsPanel, toolbarBorder),
            GetBoundsRelativeTo(statusPanel, toolbarBorder),
            context + " toolbar actions vs status");

        // Footer vs Toolbar vs Workspace top-level bounds.
        Rect toolbarRect = GetBoundsRelativeTo(toolbar, root);
        Rect footerRect = GetBoundsRelativeTo(footer, root);
        AssertInsideBounds(root, toolbarRect, context + " Toolbar", tolerance: 1.5);
        AssertInsideBounds(root, footerRect, context + " Footer", tolerance: 1.5);
        AssertNoRectOverlap(toolbarRect, footerRect, context + " Toolbar vs Footer");

        Rect sessionsRect = GetBoundsRelativeTo(sessionsView, root);
        Rect eventsHeaderRect = GetBoundsRelativeTo(eventsHeader, root);
        Rect detailsRect = GetBoundsRelativeTo(detailsView, root);
        Rect noticeRect = GetBoundsRelativeTo(noticeBanner, root);

        if (!scenario.IsMinimumHeight)
        {
            AssertInsideBounds(root, sessionsRect, context + " SessionsView", tolerance: 1.5);
            AssertInsideBounds(root, eventsHeaderRect, context + " TraceEventsHeaderView", tolerance: 1.5);
            AssertInsideBounds(root, detailsRect, context + " EventDetailsView", tolerance: 1.5);
            AssertInsideBounds(root, noticeRect, context + " NoticeBanner", tolerance: 1.5);
            AssertNoRectOverlap(sessionsRect, eventsHeaderRect, context + " SessionsView vs TraceEventsHeaderView");
            AssertNoRectOverlap(sessionsRect, footerRect, context + " SessionsView vs Footer");
            AssertNoRectOverlap(eventsHeaderRect, footerRect, context + " TraceEventsHeaderView vs Footer");
        }
        else
        {
            // Finding D-02: at minimum 760x460 when the toolbar wraps status to row 1 (~79 DIP),
            // Sessions MinHeight(135) + Splitter(12) + TraceEvents MinHeight(165) = 312 DIP exceeds
            // remaining workspace height (~288 DIP). Guard against regression worse than 48 DIP.
            double overrun = Math.Max(0, detailsRect.Bottom - footerRect.Top);
            TestAssert.True(
                overrun <= 48.0,
                context + ": Minimum-size workspace overrun exceeded tracked D-02 envelope (" + overrun.ToString("F1", CultureInfo.InvariantCulture) + " DIPs).");
        }

        // Check SessionsView action strips do not overlap sibling buttons.
        Button copyPathBtn = WpfStaHost.RequireControl<Button>(sessionsView, "CopyTracePathButton");
        Button retryPathBtn = WpfStaHost.RequireControl<Button>(sessionsView, "RetryTracePathButton");
        AssertNoRectOverlap(
            GetBoundsRelativeTo(copyPathBtn, sessionsView),
            GetBoundsRelativeTo(retryPathBtn, sessionsView),
            context + " Copy path vs Retry");

        Button checkStatusBtn = WpfStaHost.RequireControl<Button>(sessionsView, "CheckTraceStatusButton");
        Button clearWarningBtn = WpfStaHost.RequireControl<Button>(sessionsView, "ClearTraceWarningButton");
        AssertNoRectOverlap(
            GetBoundsRelativeTo(checkStatusBtn, sessionsView),
            GetBoundsRelativeTo(clearWarningBtn, sessionsView),
            context + " Check status vs Clear warning");

        // Check TraceEventsHeaderView export strip Cancel button and status text do not overlap.
        Border exportStrip = WpfStaHost.RequireControl<Border>(eventsHeader, "ExportStatusStripBorder");
        Button cancelExportBtn = WpfStaHost.RequireControl<Button>(eventsHeader, "CancelExportButton");
        TextBlock exportStatusText = WpfStaHost.RequireControl<TextBlock>(eventsHeader, "ExportStatusTextBlock");
        TestAssert.Equal(Visibility.Visible, exportStrip.Visibility);
        TestAssert.True(exportStrip.IsEnabled && exportStrip.IsHitTestVisible, context + ": ExportStatusStripBorder must remain enabled and hit-testable.");
        TestAssert.True(
            cancelExportBtn.IsEnabled && cancelExportBtn.IsHitTestVisible && cancelExportBtn.ActualWidth > 0 && cancelExportBtn.ActualHeight > 0,
            context + ": CancelExportButton must lay out usably while exporting.");
        TestAssert.True(!string.IsNullOrEmpty(exportStatusText.Text), context + ": ExportStatusTextBlock must display active export status.");
        AssertNoRectOverlap(
            GetBoundsRelativeTo(exportStatusText, exportStrip),
            GetBoundsRelativeTo(cancelExportBtn, exportStrip),
            context + " Export status vs Cancel");

        // Check EventDetailsView tab items do not overlap the floating Copy button at default split proportions.
        TabControl detailsTabs = WpfStaHost.RequireControl<TabControl>(detailsView, "DetailsTabControl");
        Button copyEventBtn = WpfStaHost.RequireControl<Button>(detailsView, "CopyEventButton");
        if (detailsView.ActualHeight > 0)
        {
            foreach (object item in detailsTabs.Items)
            {
                if (item is TabItem tab && tab.ActualWidth > 0)
                {
                    AssertNoRectOverlap(
                        GetBoundsRelativeTo(tab, detailsView),
                        GetBoundsRelativeTo(copyEventBtn, detailsView),
                        context + " Tab '" + tab.Header + "' vs Copy");
                }
            }
        }

        // Long values must expose full tooltips.
        TestAssert.Equal(LongLinuxTracePath, vm.Sessions[0].TraceFileToolTip);
        TestAssert.True(!string.IsNullOrEmpty(vm.Sessions[0].UsernameToolTip), context + ": Long username must expose tooltip.");
        TestAssert.True(!string.IsNullOrEmpty(vm.Sessions[0].MachineToolTip), context + ": Long machine must expose tooltip.");
        TestAssert.True(!string.IsNullOrEmpty(vm.Sessions[0].ProgramToolTip), context + ": Long program must expose tooltip.");
        TestAssert.Equal(vm.Toolbar.ConnectionStatusText, WpfStaHost.RequireControl<TextBlock>(toolbar, "ConnectionStatusTextBlock").ToolTip as string);
        TestAssert.True(!string.IsNullOrEmpty(vm.TraceEvents[1].SummaryToolTip), context + ": Long SQL summary must expose tooltip.");
    }

    private static MainViewModel CreatePopulatedMainViewModel()
    {
        var probe = new FakeTraceFileProbe((_, _) => TraceFileProbeResult.Accessible(4096));
        var vm = new MainViewModel(
            traceFileProbe: probe,
            tracePathAccessStore: new InMemoryTracePathAccessStore(),
            lastConnectionProfileStore: new InMemoryLastConnectionProfileStore(),
            themePreferenceStore: new InMemoryThemePreferenceStore());

        var identity = new DatabaseIdentity(
            "ENTERPRISE_BILLING_PRIMARY_DATABASE_01",
            "PROD_RAC_CLUSTER_NODE_02",
            "19.21.0.0.0");
        var endpoint = new TracePathConnectionEndpoint(
            "oracle-primary-cluster-node-01.synthetic.example.test",
            1521,
            OracleIdentifierKind.ServiceName,
            "ENTERPRISE_SYNTHETIC_SERVICE");

        vm.SessionsPanel.UpdateConnectionState(true, false, false, identity, endpoint);
        vm.SessionsPanel.ApplySessions(identity, new[]
        {
            new OracleSessionInfo(
                101, 41001,
                "SYNTHETIC_ENTERPRISE_APPLICATION_SERVICE_ACCOUNT_ALPHA",
                "app-node-west-region-01.synthetic.example.test",
                "SyntheticBatchProcessor.WorkerHost.exe (pool-04)",
                "ACTIVE", "9f8e7d6c5b4a3", "ENABLED", LongLinuxTracePath, "DEDICATED"),
            new OracleSessionInfo(
                102, 41002,
                "SYNTHETIC_REPORTING_READER",
                "report-host-02.synthetic.example.test",
                "ReportingService.exe",
                "INACTIVE", "1a2b3c4d5e6f7", "DISABLED", LongWindowsTracePath, "DEDICATED"),
            new OracleSessionInfo(
                103, 41003,
                "SYNTHETIC_ADMIN_USER",
                "ops-workstation.synthetic.example.test",
                "sqlplus.exe",
                "KILLED", null, "DISABLED", null, "DEDICATED"),
            new OracleSessionInfo(
                104, 41004,
                null, null, null,
                "CACHED", null, null, null, null),
            new OracleSessionInfo(
                105, 41005,
                "SYNTHETIC_BATCH_JOB",
                "batch-05.synthetic.example.test",
                "Worker.exe",
                "SNIPED", "ab12cd34ef56", "DISABLED", LongLinuxTracePath, "SHARED"),
            new OracleSessionInfo(
                106, 41006,
                "SYNTHETIC_BLOCKED_SESSION",
                "api-node-03.synthetic.example.test",
                "OrderApi.exe",
                "BLOCKED", "ff00ee11dd22", "DISABLED", LongWindowsTracePath, "DEDICATED")
        });

        vm.SessionsPanel.SetError("Synthetic session query error: ORA-00942 table or view does not exist on SYS.V_$SESSION. Ask a DBA for read grants.");
        vm.SessionsPanel.SelectedSession = vm.Sessions[0];

        var pin = new TraceTargetPin(1, identity, 101, 41001, LongLinuxTracePath);
        var baseline = new TraceBaselineInfo(
            pin,
            LongLinuxTracePath,
            @"Z:\oracle_diag\primary\inst02\PROD_RAC_CLUSTER_NODE_02_ora_123456_synthetic_worker.trc",
            initialOffset: 1024,
            fileWasAbsent: false,
            usedDirectAccess: false,
            capturedAtUtc: new DateTimeOffset(2026, 1, 15, 10, 0, 0, TimeSpan.Zero),
            fileIdentityDisplay: "vol1:idx42");

        var traceControlSnapshot = new TraceControlStateSnapshot(
            TraceControlPhase.Unconfirmed,
            "Trace stop could not be confirmed for SID 101, SERIAL# 41001 after a synthetic connection drop.",
            TraceControlOperationResult.BuildRecoveryGuidance(pin),
            pin,
            new TraceStartOptions(waits: true, binds: false, timeLimit: TimeSpan.FromMinutes(10)),
            baseline,
            canAttemptStop: true,
            canCheckStatus: true,
            canClearWarning: true,
            isError: true,
            isPending: false,
            autoStopDeadlineUtc: null);
        vm.TraceControlPanel.ApplySnapshot(traceControlSnapshot, marshalToUi: false);
        vm.Toolbar.UpdateTraceControlState(traceControlSnapshot);

        // Use a finalized live capture with complete export metadata so export-enabled
        // and export-active states are valid without violating mutual exclusion with active reads.
        var exportMetadata = new TraceExportSourceMetadata(
            sourceKind: TraceExportSourceKind.LiveCapture,
            displayName: "PROD_RAC_CLUSTER_NODE_02_ora_123456_synthetic_worker.trc",
            resolvedPath: @"Z:\oracle_diag\primary\inst02\PROD_RAC_CLUSTER_NODE_02_ora_123456_synthetic_worker.trc",
            originalPath: LongLinuxTracePath,
            startOffset: 1024,
            endOffset: 5120,
            fileWasAbsent: false,
            wasNeverCreated: false,
            hasBoundFile: true,
            boundIdentity: new TraceExportFileIdentity(1, 42),
            prefixLength: 0,
            prefixHash: null,
            anchorOffset: 0,
            anchorLength: 0,
            anchorHash: null,
            rangeHash: null,
            isFinalized: true,
            isComplete: true,
            hasDiscontinuity: false,
            incompleteReason: null,
            bindsMayBePresent: false);

        vm.TraceEventsPanel.ApplyLiveStreamState(new LiveTraceStreamSnapshot(
            captureId: 1,
            status: LiveTraceStreamStatus.Completed,
            target: pin,
            baseline: baseline,
            startedAtUtc: new DateTimeOffset(2026, 1, 15, 10, 0, 0, TimeSpan.Zero),
            stoppedAtUtc: new DateTimeOffset(2026, 1, 15, 10, 2, 15, TimeSpan.Zero),
            bytesRead: 4096,
            currentOffset: 5120,
            eventsParsed: 11,
            truncatedEventCount: 1,
            isError: false,
            isWarning: false,
            isFinalized: true,
            statusText: "Live capture stopped cleanly; 11 events retained from offset 1024 to 5120 and ready for export.",
            exportMetadata: exportMetadata,
            fileAccessState: LiveTraceFileAccessState.Accessible));

        var binds = new[]
        {
            new BindVariableRow { Position = 0, Name = ":start_utc", Type = "VARCHAR2", TypeCode = 1, Value = "2026-01-15T00:00:00", ValueState = TraceBindValueState.Value, RawRecord = " bind 0: dty=1 mxl=32 value=\"2026-01-15T00:00:00\"" },
            new BindVariableRow { Position = 1, Name = ":nullable_note", Type = "VARCHAR2", TypeCode = 1, IsNull = true, ValueState = TraceBindValueState.Null, RawRecord = " bind 1: dty=1 value=NULL" },
            new BindVariableRow { Position = 2, Name = ":empty_tag", Type = "VARCHAR2", TypeCode = 1, IsEmpty = true, ValueState = TraceBindValueState.Empty, RawRecord = " bind 2: dty=1 value=\"\"" },
            new BindVariableRow { Position = 3, Name = ":missing_val", Type = "NUMBER", TypeCode = 2, IsMissing = true, ValueState = TraceBindValueState.Missing, RawRecord = " bind 3: dty=2 (value missing)" },
            new BindVariableRow { Position = 4, Name = ":long_trunc", Type = "VARCHAR2", TypeCode = 1, Value = new string('X', 160), IsTruncated = true, ValueState = TraceBindValueState.Value, RawRecord = " bind 4: dty=1 truncated value=" + new string('X', 160) }
        };

        var events = new[]
        {
            new TraceEventRow { Sequence = 0, Number = 1, Kind = "PARSING IN CURSOR", CursorId = "1401234567890", SqlId = "9f8e7d6c5b4a3", SqlText = LongSqlText, Statement = LongSqlText, Summary = LongSqlText.Replace("\r\n", " "), RawBlock = "PARSING IN CURSOR #1401234567890 len=542 dep=0 uid=42 oct=3 lid=42 tim=100 hv=99 ad='0' sqlid='9f8e7d6c5b4a3'\r\n" + LongSqlText },
            new TraceEventRow { Sequence = 1, Number = 2, Kind = "SELECT", CursorId = "1401234567890", SqlId = "9f8e7d6c5b4a3", SqlText = LongSqlText, Statement = LongSqlText, Summary = LongSqlText.Replace("\r\n", " "), ElapsedMicroseconds = 123456, CpuMicroseconds = 45678, Rows = 0, RawBlock = "FETCH #1401234567890:c=45678,e=123456,p=12,cr=88,cu=0,r=0", BindRawBlock = "BINDS #1401234567890:\r\n bind 0: dty=1 value=\"2026-01-15T00:00:00\"\r\n bind 4: dty=1 truncated value=" + new string('X', 160), BindVariables = binds },
            new TraceEventRow { Sequence = 2, Number = 3, Kind = "UPDATE", CursorId = "2", SqlId = "u1234567890ab", SqlText = "UPDATE synthetic_items SET status = 'ACTIVE' WHERE id = :id", Statement = "UPDATE synthetic_items SET status = 'ACTIVE' WHERE id = :id", Summary = "UPDATE synthetic_items SET status = 'ACTIVE' WHERE id = :id", ElapsedMicroseconds = 4200, Rows = 1, RawBlock = "EXEC #2:c=1000,e=4200,r=1" },
            new TraceEventRow { Sequence = 3, Number = 4, Kind = "INSERT", CursorId = "3", SqlId = "i1234567890ab", SqlText = "INSERT INTO synthetic_audit(msg) VALUES (:m)", Statement = "INSERT INTO synthetic_audit(msg) VALUES (:m)", Summary = "INSERT INTO synthetic_audit(msg) VALUES (:m)", ElapsedMicroseconds = 900, Rows = 1, RawBlock = "EXEC #3:c=200,e=900,r=1" },
            new TraceEventRow { Sequence = 4, Number = 5, Kind = "BEGIN", CursorId = "4", SqlId = "b1234567890ab", SqlText = "BEGIN synthetic_pkg.run_step(:step); END;", Statement = "BEGIN synthetic_pkg.run_step(:step); END;", Summary = "BEGIN synthetic_pkg.run_step(:step); END;", ElapsedMicroseconds = 15000, RawBlock = "EXEC #4:c=3000,e=15000,r=0" },
            new TraceEventRow { Sequence = 5, Number = 6, Kind = "EXEC", CursorId = "5", SqlId = "e1234567890ab", SqlText = "SELECT 1 FROM dual", Statement = "SELECT 1 FROM dual", Summary = "SELECT 1 FROM dual", ElapsedMicroseconds = 250, Rows = 1, IsTruncated = true, RawBlock = "EXEC #5:c=100,e=250,r=1" },
            new TraceEventRow { Sequence = 6, Number = 7, Kind = "WAIT", CursorId = "1401234567890", WaitName = "db file sequential read (synthetic object=424242 file=17 block=88991)", Summary = "db file sequential read", ElapsedMicroseconds = 8120, RawBlock = "WAIT #1401234567890: nam='db file sequential read' ela= 8120 file#=17 block#=88991 blocks=1" },
            new TraceEventRow { Sequence = 7, Number = 8, Kind = "ERROR", CursorId = "1401234567890", SqlId = "9f8e7d6c5b4a3", ErrorText = "ORA-00942: table or view does not exist (synthetic long diagnostic message verifying wrapped display inside EventDetailsView)", Summary = "ORA-00942: table or view does not exist", RawBlock = "PARSE ERROR #1401234567890:len=542 dep=0 uid=42 oct=3 err=942" },
            new TraceEventRow { Sequence = 8, Number = 9, Kind = "FETCH", CursorId = "1401234567890", SqlId = "9f8e7d6c5b4a3", Summary = "FETCH #1401234567890", ElapsedMicroseconds = 500, Rows = null, RawBlock = "FETCH #1401234567890:c=100,e=500" },
            new TraceEventRow { Sequence = 9, Number = 10, Kind = "STAT", CursorId = "1401234567890", Summary = "STAT #1401234567890 id=1 cnt=10", RawBlock = "STAT #1401234567890 id=1 cnt=10 pid=0 pos=1 obj=0 op='TABLE ACCESS FULL SYNTHETIC_ORDERS'" },
            new TraceEventRow { Sequence = 10, Number = 11, Kind = "XCTEND", Summary = "XCTEND rlbk=0, rd_only=1", RawBlock = "XCTEND rlbk=0, rd_only=1, tim=200" }
        };

        foreach (TraceEventRow row in events)
        {
            vm.TraceEventsPanel.TraceEvents.Add(row);
        }

        vm.TraceEventsPanel.TraceEventsView.Refresh();
        vm.TraceEventsPanel.SelectedEvent = events[1]; // SELECT with long SQL and 5 synthetic binds.
        return vm;
    }

    private static LastConnectionProfile CreateLongSyntheticProfile() =>
        LastConnectionProfile.FromConnectionSettings(new OracleConnectionSettings(
            "oracle-primary-cluster-node-01.synthetic.example.test",
            1521,
            OracleIdentifierKind.ServiceName,
            "ENTERPRISE_SYNTHETIC_SERVICE_ALPHA",
            "SYNTHETIC_TRACE_OBSERVER_USER",
            "S3cret!Value"));

    private static TracePathMapping[] CreateSyntheticMappings() =>
        new[]
        {
            TracePathMapping.Create(
                "/u01/app/oracle/diag/rdbms/enterprise_billing_primary/PROD_RAC_CLUSTER_NODE_02/trace",
                @"\\fileserver.synthetic.example.test\oracle_diag_share\enterprise_billing_primary\inst02\trace"),
            TracePathMapping.Create(
                @"D:\OracleDiag\rdbms\synthetic_db\inst01\trace",
                @"Z:\synthetic_trace_mirror\inst01\trace"),
            TracePathMapping.Create(
                "/u02/app/oracle/admin/synthetic_warehouse/udump",
                @"C:\SyntheticTraces\warehouse\udump"),
            TracePathMapping.Create(
                @"\\dbhost.synthetic.example.test\diag_share\node04\trace",
                @"\\mirror.synthetic.example.test\diag_ro\node04\trace")
        };

    private static void PopulateSyntheticNotice(MainWindow window, string text)
    {
        Border noticeBanner = WpfStaHost.RequireControl<Border>(window, "NoticeBanner");
        TextBlock noticeText = WpfStaHost.RequireControl<TextBlock>(window, "NoticeTextBlock");
        noticeText.Text = text;
        noticeBanner.Visibility = Visibility.Visible;
    }

    private static void AssertInteractiveControlsAccessibleAndFocusable(Window window, string context)
    {
        var controls = new List<Control>();
        CollectLogicalDescendants(window, controls);

        // Include custom WindowChrome template parts explicitly.
        window.ApplyTemplate();
        foreach (string partName in new[] { "PART_SystemMenuButton", "PART_ThemeToggleButton", "PART_MinimizeButton", "PART_MaximizeRestoreButton", "PART_CloseButton" })
        {
            if (window.Template?.FindName(partName, window) is Button part && part.Visibility == Visibility.Visible)
            {
                controls.Add(part);
            }
        }

        foreach (Control control in controls)
        {
            if (control.Visibility != Visibility.Visible)
            {
                continue;
            }

            if (control is TabItem tabItem)
            {
                TestAssert.True(
                    tabItem.Header is string header && !string.IsNullOrWhiteSpace(header),
                    context + ": visible TabItem must expose a non-empty Header.");
                TestAssert.True(tabItem.Focusable, context + ": TabItem '" + tabItem.Header + "' must be Focusable.");
                TestAssert.True(tabItem.IsTabStop, context + ": TabItem '" + tabItem.Header + "' must remain a Tab stop.");
                TestAssert.True(tabItem.FocusVisualStyle is not null, context + ": TabItem '" + tabItem.Header + "' must define a visible FocusVisualStyle.");
                continue;
            }

            if (control is Button or TextBox or PasswordBox or ComboBox or CheckBox or TabControl or DataGrid or GridSplitter)
            {
                string accessibleName = GetAccessibleName(control);
                TestAssert.True(
                    !string.IsNullOrWhiteSpace(accessibleName),
                    context + ": visible " + control.GetType().Name + " '" + control.Name + "' must expose an accessible name.");

                bool isSystemMenuIcon = string.Equals(control.Name, "PART_SystemMenuButton", StringComparison.Ordinal);
                if (isSystemMenuIcon)
                {
                    // TitleBarSystemMenuButtonStyle deliberately keeps the title bar icon button
                    // non-focusable and out of Tab order; verify pointer command + native Alt+Space caption alternative.
                    TestAssert.True(!control.Focusable, context + ": PART_SystemMenuButton must stay non-focusable per WindowChrome.xaml.");
                    TestAssert.True(!control.IsTabStop, context + ": PART_SystemMenuButton must not add an extra Tab stop.");
                    TestAssert.True(WindowChrome.GetIsHitTestVisibleInChrome(control), context + ": PART_SystemMenuButton must be hit-testable in chrome.");
                    TestAssert.True(
                        control is Button systemMenuButton && ReferenceEquals(systemMenuButton.Command, SystemCommands.ShowSystemMenuCommand),
                        context + ": PART_SystemMenuButton must bind SystemCommands.ShowSystemMenuCommand.");
                    TestAssert.True(
                        SystemCommands.ShowSystemMenuCommand.CanExecute(null, window),
                        context + ": ShowSystemMenuCommand must be executable for window system menu.");
                    TestAssert.Equal(WindowStyle.SingleBorderWindow, window.WindowStyle);
                    TextBlock titleText = RequireTemplatePart<TextBlock>(window, "PART_TitleTextBlock");
                    TestAssert.True(
                        !WindowChrome.GetIsHitTestVisibleInChrome(titleText),
                        context + ": PART_TitleTextBlock must stay caption hit-testable for the native system menu alternative.");
                    continue;
                }

                TestAssert.True(
                    control.Focusable,
                    context + ": " + control.GetType().Name + " '" + control.Name + "' must be Focusable.");

                if (control is Button or ComboBox or CheckBox or GridSplitter or TextBox or PasswordBox)
                {
                    TestAssert.True(control.IsTabStop, context + ": " + control.Name + " must remain a Tab stop.");
                }

                if (control is Button or ComboBox or CheckBox or GridSplitter)
                {
                    TestAssert.True(
                        control.FocusVisualStyle is not null,
                        context + ": " + control.Name + " must define a visible FocusVisualStyle.");
                }
            }
        }
    }

    private static void AssertExportBindingsAndState(
        MainWindow window,
        MainViewModel vm,
        bool expectedExporting,
        bool expectedSourceEnabled,
        string context,
        string expectedStatusText = "")
    {
        ToolbarView toolbar = FindLogicalDescendant<ToolbarView>(window)
            ?? throw new Exception(context + ": MainWindow must contain ToolbarView.");
        Button exportBtn = WpfStaHost.RequireControl<Button>(toolbar, "ExportButton");
        ContextMenu menu = exportBtn.ContextMenu ?? throw new Exception(context + ": ExportButton must expose ExportMenu.");
        TraceEventsHeaderView eventsHeader = WpfStaHost.RequireControl<TraceEventsHeaderView>(window, "TraceEventsHeaderView");
        Border exportStrip = WpfStaHost.RequireControl<Border>(eventsHeader, "ExportStatusStripBorder");
        Button cancelExportBtn = WpfStaHost.RequireControl<Button>(eventsHeader, "CancelExportButton");
        TextBlock exportStatusText = WpfStaHost.RequireControl<TextBlock>(eventsHeader, "ExportStatusTextBlock");

        bool expectedButtonsEnabled = expectedSourceEnabled && !expectedExporting;
        TestAssert.Equal(expectedExporting, vm.IsExporting);
        TestAssert.Equal(expectedSourceEnabled, vm.TraceEventsPanel.HasExportSource);
        TestAssert.Equal(expectedButtonsEnabled, vm.CanExport);
        TestAssert.Equal(expectedButtonsEnabled, vm.CanExportTraceFile);
        TestAssert.Equal(expectedButtonsEnabled, vm.CanExportCsv);
        TestAssert.Equal(expectedButtonsEnabled, vm.CanExportSql);
        TestAssert.True(ReferenceEquals(menu.DataContext, vm.Toolbar), context + ": ExportMenu must sync DataContext to ToolbarViewModel.");

        BindingExpression? exportBinding = BindingOperations.GetBindingExpression(exportBtn, UIElement.IsEnabledProperty);
        TestAssert.True(exportBinding is not null && exportBinding.Status == BindingStatus.Active, context + ": ExportButton IsEnabled binding must be active.");
        TestAssert.Equal(expectedButtonsEnabled, exportBtn.IsEnabled);

        TestAssert.Equal(3, menu.Items.Count);
        foreach (object itemObj in menu.Items)
        {
            var item = itemObj as MenuItem ?? throw new Exception(context + ": ExportMenu items must be MenuItem controls.");
            BindingExpression? itemBinding = BindingOperations.GetBindingExpression(item, UIElement.IsEnabledProperty);
            TestAssert.True(itemBinding is not null && itemBinding.Status == BindingStatus.Active, context + ": Export MenuItem '" + item.Header + "' IsEnabled binding must be active.");
            TestAssert.Equal(expectedButtonsEnabled, item.IsEnabled);
        }

        BindingExpression? statusBinding = BindingOperations.GetBindingExpression(exportStatusText, TextBlock.TextProperty);
        TestAssert.True(statusBinding is not null && statusBinding.Status == BindingStatus.Active, context + ": ExportStatusTextBlock Text binding must be active.");
        TestAssert.Equal(expectedExporting ? Visibility.Visible : Visibility.Collapsed, exportStrip.Visibility);
        TestAssert.Equal(expectedExporting ? expectedStatusText : string.Empty, exportStatusText.Text);
        if (expectedExporting)
        {
            TestAssert.True(exportStrip.IsEnabled && exportStrip.IsHitTestVisible, context + ": ExportStatusStripBorder must be enabled and hit-testable while exporting.");
            TestAssert.Equal(Visibility.Visible, cancelExportBtn.Visibility);
            TestAssert.True(cancelExportBtn.IsEnabled && cancelExportBtn.IsHitTestVisible, context + ": CancelExportButton must be enabled and hit-testable while exporting.");
            TestAssert.True(cancelExportBtn.ActualWidth > 0 && cancelExportBtn.ActualHeight > 0, context + ": CancelExportButton must lay out visibly while exporting.");
        }
    }

    private static string GetAccessibleName(Control control)
    {
        string name = AutomationProperties.GetName(control);
        if (!string.IsNullOrWhiteSpace(name))
        {
            return name;
        }

        if (control is ContentControl cc && cc.Content is string text && !string.IsNullOrWhiteSpace(text))
        {
            return text;
        }

        return string.Empty;
    }

    private static void AssertExportMenuAccessibleAndThemed(MainWindow window, AppTheme theme, bool expectedEnabled)
    {
        ToolbarView toolbar = FindLogicalDescendant<ToolbarView>(window)
            ?? throw new Exception("MainWindow must contain ToolbarView.");
        Button exportBtn = WpfStaHost.RequireControl<Button>(toolbar, "ExportButton");
        ContextMenu menu = exportBtn.ContextMenu ?? throw new Exception("ExportButton must expose ExportMenu.");

        menu.ApplyTemplate();
        TestAssert.True(ReferenceEquals(menu.DataContext, exportBtn.DataContext), theme + ": ExportMenu must share DataContext with ExportButton.");
        TestAssert.True(menu.Effect is null, theme + ": ExportMenu must not apply a custom Effect.");
        string expectedBg = theme == AppTheme.Light ? "#FFFFFF" : "#1E293B";
        string expectedBorder = theme == AppTheme.Light ? "#DCE3EC" : "#334155";
        string expectedItemFg = expectedEnabled
            ? (theme == AppTheme.Light ? "#182D44" : "#E2E8F0")
            : (theme == AppTheme.Light ? "#8A9CB0" : "#64748B");
        AssertBrushHex(menu.Background, expectedBg, theme + " ExportMenu.Background");
        AssertBrushHex(menu.BorderBrush, expectedBorder, theme + " ExportMenu.BorderBrush");

        TestAssert.Equal(3, menu.Items.Count);
        foreach (object itemObj in menu.Items)
        {
            var item = itemObj as MenuItem ?? throw new Exception("ExportMenu items must be MenuItem controls.");
            BindingExpression? enabledBinding = BindingOperations.GetBindingExpression(item, UIElement.IsEnabledProperty);
            TestAssert.True(enabledBinding is not null && enabledBinding.Status == BindingStatus.Active,
                theme + ": Export MenuItem '" + item.Header + "' must keep an active IsEnabled binding.");
            TestAssert.Equal(expectedEnabled, item.IsEnabled);
            TestAssert.True(item.Focusable, theme + ": Export MenuItem '" + item.Header + "' must remain Focusable for keyboard menu navigation.");

            item.ApplyTemplate();
            item.Measure(new Size(320, 40));
            item.Arrange(new Rect(0, 0, Math.Max(180, item.DesiredSize.Width), Math.Max(24, item.DesiredSize.Height)));
            item.UpdateLayout();
            TestAssert.True(!string.IsNullOrWhiteSpace(AutomationProperties.GetName(item)),
                theme + ": Export MenuItem '" + item.Header + "' must expose AutomationProperties.Name.");
            TestAssert.True(item.ActualWidth > 0 && item.ActualHeight > 0,
                theme + ": Export MenuItem '" + item.Header + "' must lay out with positive bounds.");
            AssertBrushHex(item.Foreground, expectedItemFg, theme + " ExportMenuItem '" + item.Header + "' Foreground");
            AssertNoBadgesGradientsOrUnexpectedEffects(item, theme + " ExportMenuItem '" + item.Header + "'");
        }
    }

    private static void AssertComboBoxPopupLayoutAndTheme(ComboBox combo, AppTheme theme, string context)
    {
        combo.ApplyTemplate();
        var popup = combo.Template?.FindName("Popup", combo) as Popup
            ?? throw new Exception(context + ": FilterComboBoxStyle must define Popup.");
        TestAssert.True(!popup.Focusable, context + ": Popup container must stay non-focusable so keyboard navigation targets items.");
        TestAssert.True(popup.AllowsTransparency, context + ": Popup must enable transparency for corner radius and elevation shadow.");
        var popupRoot = popup.Child as FrameworkElement
            ?? throw new Exception(context + ": Popup must define a child FrameworkElement.");

        popupRoot.Measure(new Size(320, 260));
        popupRoot.Arrange(new Rect(0, 0, Math.Max(180, popupRoot.DesiredSize.Width), Math.Max(80, popupRoot.DesiredSize.Height)));
        popupRoot.UpdateLayout();

        // Finding D-08: FilterComboBoxStyle popup uses one dark neutral DropShadowEffect (Opacity <= 0.12, ShadowDepth > 0).
        // Verify no bright colored glow, GradientBrush, or Ellipse appears inside the detached popup visual tree.
        AssertNoBadgesGradientsOrUnexpectedEffects(popupRoot, context + " Popup", allowNeutralPopupShadow: true);

        string expectedBg = theme == AppTheme.Light ? "#FFFFFF" : "#1E293B";
        string expectedBorder = theme == AppTheme.Light ? "#DCE3EC" : "#334155";
        var grid = popupRoot as Grid ?? throw new Exception(context + ": expected Grid popup root.");
        Border? surface = null;
        for (int i = grid.Children.Count - 1; i >= 0; i--)
        {
            if (grid.Children[i] is Border border)
            {
                surface = border;
                break;
            }
        }

        TestAssert.True(surface is not null, context + ": popup surface Border missing.");
        AssertBrushHex(surface!.Background, expectedBg, context + " popup Background");
        AssertBrushHex(surface.BorderBrush, expectedBorder, context + " popup BorderBrush");
        var scrollViewer = surface.Child as ScrollViewer ?? throw new Exception(context + ": popup surface must host ScrollViewer.");
        var itemsHost = scrollViewer.Content as StackPanel ?? throw new Exception(context + ": popup ScrollViewer must host StackPanel items host.");
        TestAssert.True(itemsHost.IsItemsHost, context + ": popup StackPanel must be the items host.");
        TestAssert.Equal(KeyboardNavigationMode.Contained, KeyboardNavigation.GetDirectionalNavigation(itemsHost));
    }

    private static void AssertNoBadgesGradientsOrUnexpectedEffects(
        DependencyObject root,
        string context,
        bool allowNeutralPopupShadow = false)
    {
        if (root is Ellipse)
        {
            throw new Exception(context + ": must not contain Ellipse status dots.");
        }

        if (root is UIElement ui && ui.Effect is not null)
        {
            bool allowed = allowNeutralPopupShadow &&
                           ui.Effect is System.Windows.Media.Effects.DropShadowEffect shadow &&
                           shadow.ShadowDepth > 0 &&
                           shadow.Opacity <= 0.12 &&
                           ComputeRelativeLuminance(shadow.Color) <= 0.05;
            TestAssert.True(allowed, context + ": unexpected Effect '" + ui.Effect.GetType().Name + "' found.");
        }

        if (root is Border border)
        {
            TestAssert.True(!(border.Background is GradientBrush), context + ": border background must not use gradients.");
            TestAssert.True(!(border.BorderBrush is GradientBrush), context + ": border brush must not use gradients.");

            if (border.ActualHeight > 0 &&
                border.ActualHeight <= 28.0 &&
                border.CornerRadius.TopLeft >= 10.0 &&
                border.Child is TextBlock)
            {
                throw new Exception(context + ": pill/badge-shaped Border detected around text.");
            }
        }

        if (root is TextBlock tb)
        {
            TestAssert.True(tb.Background is null, context + ": TextBlock '" + tb.Text + "' must not use badge background.");
            TestAssert.True(!(tb.Foreground is GradientBrush), context + ": TextBlock foreground must not use gradients.");
        }

        if (root is Path path)
        {
            TestAssert.True(!(path.Stroke is GradientBrush) && !(path.Fill is GradientBrush),
                context + ": Path must not use gradients.");
        }

        int count = VisualTreeHelper.GetChildrenCount(root);
        for (int i = 0; i < count; i++)
        {
            AssertNoBadgesGradientsOrUnexpectedEffects(
                VisualTreeHelper.GetChild(root, i),
                context,
                allowNeutralPopupShadow);
        }
    }

    private static void AssertDialogLayoutClean(Window dialog, double scale, string context)
    {
        FrameworkElement root = RequireWindowTemplateRoot(dialog);
        double physicalWidth = dialog.Width * scale;
        TestAssert.True(
            root.DesiredSize.Width <= physicalWidth + 1.5,
            context + ": horizontal overflow (" + root.DesiredSize.Width.ToString("F1", CultureInfo.InvariantCulture) + "px > " + physicalWidth.ToString("F1", CultureInfo.InvariantCulture) + "px).");
        TestAssert.True(
            root.ActualHeight > 0 && !double.IsInfinity(root.DesiredSize.Height) && !double.IsNaN(root.DesiredSize.Height),
            context + ": dialog height must be positive and finite.");
        TestAssert.Equal(SizeToContent.Height, dialog.SizeToContent);
        TestAssert.Equal(ResizeMode.NoResize, dialog.ResizeMode);
        TestAssert.True(!dialog.ShowInTaskbar, context + ": dialog must keep ShowInTaskbar=false.");

        Border titleBar = RequireTemplatePart<Border>(dialog, "TitleBarBorder");
        TestAssert.True(Math.Abs(titleBar.ActualHeight - 36.0) <= 1.0, context + ": dialog title bar must remain 36 DIPs.");
    }

    private static void AssertButtonsNoOverlap(Window dialog, string context)
    {
        FrameworkElement root = RequireWindowTemplateRoot(dialog);
        var buttons = new List<Button>();
        if (dialog.Content is DependencyObject contentRoot)
        {
            CollectLogicalDescendants(contentRoot, buttons);
        }

        var visible = new List<Button>();
        foreach (Button btn in buttons)
        {
            if (btn.Visibility == Visibility.Visible && btn.ActualWidth > 0 && btn.ActualHeight > 0)
            {
                AssertInsideBounds(root, GetBoundsRelativeTo(btn, root), context + " button '" + btn.Content + "'", tolerance: 1.5);
                visible.Add(btn);
            }
        }

        for (int i = 0; i < visible.Count; i++)
        {
            for (int j = i + 1; j < visible.Count; j++)
            {
                AssertNoRectOverlap(
                    GetBoundsRelativeTo(visible[i], root),
                    GetBoundsRelativeTo(visible[j], root),
                    context + " '" + visible[i].Content + "' vs '" + visible[j].Content + "'");
            }
        }
    }

    // Synthetic LayoutTransform scaling only: this exercises WPF layout bounds at scaled
    // transform factors and does NOT simulate true per-monitor DPI (TransformToDevice,
    // VisualTreeHelper.GetDpi, WM_DPICHANGED, ClearType rasterization, or native frame metrics).
    private static void LayoutScaledWindow(
        Window window,
        double physicalWidth,
        double physicalHeight,
        double scale,
        bool useHeightFromContent)
    {
        void Pass()
        {
            window.ApplyTemplate();
            FrameworkElement root = RequireWindowTemplateRoot(window);
            Transform originalTransform = root.LayoutTransform;
            try
            {
                root.LayoutTransform = Math.Abs(scale - 1.0) > 0.001
                    ? new ScaleTransform(scale, scale)
                    : Transform.Identity;

                double measureHeight = useHeightFromContent ? double.PositiveInfinity : physicalHeight;
                root.Measure(new Size(physicalWidth, measureHeight));
                double arrangeHeight = useHeightFromContent ? root.DesiredSize.Height : physicalHeight;
                root.Arrange(new Rect(0, 0, physicalWidth, arrangeHeight));
                root.UpdateLayout();
            }
            catch
            {
                root.LayoutTransform = originalTransform;
                throw;
            }
        }

        Pass();
        WpfStaHost.PumpDispatcher();
        Pass();
    }

    private static FrameworkElement RequireWindowTemplateRoot(Window window)
    {
        window.ApplyTemplate();
        if (VisualTreeHelper.GetChildrenCount(window) == 0 ||
            VisualTreeHelper.GetChild(window, 0) is not FrameworkElement root)
        {
            throw new Exception(window.GetType().Name + " must expose a visual template root.");
        }

        return root;
    }

    private static T RequireTemplatePart<T>(Window window, string partName) where T : class
    {
        window.ApplyTemplate();
        object? found = window.Template?.FindName(partName, window);
        if (found is not T part)
        {
            throw new Exception("Missing template part '" + partName + "' on " + window.GetType().Name + ".");
        }

        return part;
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

        if (row is null)
        {
            throw new Exception(context + ": DataGridRow " + rowIndex + " was not generated.");
        }

        row.ApplyTemplate();
        grid.UpdateLayout();
        return row;
    }

    private static Rect GetBoundsRelativeTo(FrameworkElement element, Visual ancestor) =>
        element.TransformToAncestor(ancestor)
            .TransformBounds(new Rect(0, 0, element.ActualWidth, element.ActualHeight));

    private static void AssertInsideBounds(FrameworkElement root, Rect rect, string context, double tolerance = 1.0)
    {
        TestAssert.True(
            rect.Left >= -tolerance &&
            rect.Top >= -tolerance &&
            rect.Right <= root.ActualWidth + tolerance &&
            rect.Bottom <= root.ActualHeight + tolerance,
            context + " clipped outside bounds (" +
            root.ActualWidth.ToString("F1", CultureInfo.InvariantCulture) + "x" +
            root.ActualHeight.ToString("F1", CultureInfo.InvariantCulture) + "): " + rect + ".");
    }

    private static void AssertNoRectOverlap(Rect a, Rect b, string context)
    {
        Rect overlap = Rect.Intersect(a, b);
        TestAssert.True(
            overlap.IsEmpty || overlap.Width <= 0.5 || overlap.Height <= 0.5,
            context + " overlap detected: " + a + " vs " + b + ".");
    }

    private static void AssertResourceContrast(string themeContext, string fgKey, string bgKey, double minRatio)
    {
        var fg = Application.Current.TryFindResource(fgKey) as SolidColorBrush
            ?? throw new Exception(themeContext + ": missing brush '" + fgKey + "'.");
        var bg = Application.Current.TryFindResource(bgKey) as SolidColorBrush
            ?? throw new Exception(themeContext + ": missing brush '" + bgKey + "'.");

        double l1 = ComputeRelativeLuminance(fg.Color);
        double l2 = ComputeRelativeLuminance(bg.Color);
        double ratio = (Math.Max(l1, l2) + 0.05) / (Math.Min(l1, l2) + 0.05);
        TestAssert.True(
            ratio >= minRatio,
            themeContext + " " + fgKey + " on " + bgKey + ": expected >= " +
            minRatio.ToString("F2", CultureInfo.InvariantCulture) + ":1 but got " +
            ratio.ToString("F2", CultureInfo.InvariantCulture) + ":1.");
    }

    private static double ComputeRelativeLuminance(Color color)
    {
        static double Linearize(byte channel)
        {
            double s = channel / 255.0;
            return s <= 0.03928 ? s / 12.92 : Math.Pow((s + 0.055) / 1.055, 2.4);
        }

        return 0.2126 * Linearize(color.R) + 0.7152 * Linearize(color.G) + 0.0722 * Linearize(color.B);
    }

    private static void AssertBrushHex(object? value, string expectedHex, string context)
    {
        var brush = value as SolidColorBrush
            ?? throw new Exception(context + " expected SolidColorBrush but got " + (value?.GetType().Name ?? "<null>") + ".");
        string actualHex = "#" + brush.Color.R.ToString("X2") + brush.Color.G.ToString("X2") + brush.Color.B.ToString("X2");
        TestAssert.True(
            string.Equals(expectedHex, actualHex, StringComparison.OrdinalIgnoreCase),
            context + ": expected " + expectedHex + " but got " + actualHex + ".");
    }

    private static void AssertBrushMatchesResource(object? value, string resourceKey, string context)
    {
        var expected = Application.Current.TryFindResource(resourceKey) as SolidColorBrush
            ?? throw new Exception(context + ": missing resource '" + resourceKey + "'.");
        var actual = value as SolidColorBrush
            ?? throw new Exception(context + ": expected SolidColorBrush but got " + (value?.GetType().Name ?? "<null>") + ".");
        TestAssert.Equal(expected.Color, actual.Color);
    }

    private static bool ContainsVisualText(DependencyObject root, string text) =>
        FindVisualTextBlock(root, text) is not null;

    private static TextBlock? FindVisualTextBlock(DependencyObject root, string text)
    {
        if (root is TextBlock tb && string.Equals(tb.Text, text, StringComparison.Ordinal))
        {
            return tb;
        }

        int count = VisualTreeHelper.GetChildrenCount(root);
        for (int i = 0; i < count; i++)
        {
            TextBlock? found = FindVisualTextBlock(VisualTreeHelper.GetChild(root, i), text);
            if (found is not null)
            {
                return found;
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

    private readonly struct LayoutScenario
    {
        public LayoutScenario(
            string name,
            double physicalWidth,
            double physicalHeight,
            double dpiScale,
            bool isMaximized,
            bool isMinimumHeight,
            bool checkRawTab)
        {
            Name = name;
            PhysicalWidth = physicalWidth;
            PhysicalHeight = physicalHeight;
            DpiScale = dpiScale;
            IsMaximized = isMaximized;
            IsMinimumHeight = isMinimumHeight;
            CheckRawTab = checkRawTab;
        }

        public string Name { get; }
        public double PhysicalWidth { get; }
        public double PhysicalHeight { get; }
        public double DpiScale { get; }
        public bool IsMaximized { get; }
        public bool IsMinimumHeight { get; }
        public bool CheckRawTab { get; }
    }

    private readonly struct SynchronizationContextResetter : IDisposable
    {
        private readonly System.Threading.SynchronizationContext? _previous;

        private SynchronizationContextResetter(System.Threading.SynchronizationContext? previous)
        {
            _previous = previous;
        }

        public static SynchronizationContextResetter UseDispatcher()
        {
            var previous = System.Threading.SynchronizationContext.Current;
            System.Threading.SynchronizationContext.SetSynchronizationContext(
                new DispatcherSynchronizationContext(Dispatcher.CurrentDispatcher));
            return new SynchronizationContextResetter(previous);
        }

        public void Dispose() =>
            System.Threading.SynchronizationContext.SetSynchronizationContext(_previous);
    }
}

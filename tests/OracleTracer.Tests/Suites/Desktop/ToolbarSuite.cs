using System;
using System.Collections.Generic;
using System.Threading;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Shapes;
using System.Windows.Threading;
using OracleTracer.Connection;
using OracleTracer.Features.Sessions;
using OracleTracer.Features.Toolbar;
using OracleTracer.Features.TraceEvents;
using OracleTracer.Tests.Support;
using OracleTracer.Tests.TestDoubles.Desktop;
using OracleTracer.Tracing;

namespace OracleTracer.Tests.Suites.Desktop;

internal static class ToolbarSuite
{
    public static void TestToolbarRemovesDuplicateBrandingAndKeepsActionsTooltipsAndMenuOnSta()
    {
        WpfStaHost.EnsureApplication();
        MainWindow? window = null;
        try
        {
            ThemeManager.Apply(AppTheme.Light);
            window = new MainWindow();
            LayoutWindowTemplate(window, 1280, 760);

            window.ApplyTemplate();
            var titleText = window.Template?.FindName("PART_TitleTextBlock", window) as TextBlock
                ?? throw new Exception("MainWindow title bar must retain PART_TitleTextBlock.");
            var versionText = window.Template?.FindName("PART_TitleVersionTextBlock", window) as TextBlock
                ?? throw new Exception("MainWindow title bar must retain PART_TitleVersionTextBlock.");
            var titleIcon = window.Template?.FindName("TitleBarAppIconImage", window) as Image
                ?? throw new Exception("MainWindow title bar must retain TitleBarAppIconImage.");
            var systemMenuBtn = window.Template?.FindName("PART_SystemMenuButton", window) as Button
                ?? throw new Exception("MainWindow title bar must retain PART_SystemMenuButton.");
            TestAssert.Equal("Advanced Oracle Tracer", window.Title);
            TestAssert.Equal("Advanced Oracle Tracer", titleText.Text);
            TestAssert.Equal("v1.0.0", versionText.Text);
            TestAssert.Equal(Visibility.Visible, versionText.Visibility);
            var iconFrame = window.Icon as BitmapFrame
                ?? throw new Exception("MainWindow must bind AppIcon.ico as a BitmapFrame.");
            var decoder = iconFrame.Decoder as IconBitmapDecoder
                ?? throw new Exception("MainWindow must bind AppIcon.ico via IconBitmapDecoder.");
            TestAssert.Equal(9, decoder.Frames.Count);
            TestAssert.True(
                titleIcon.Source is BitmapFrame titleIconFrame &&
                ReferenceEquals(titleIconFrame.Decoder, decoder) &&
                ReferenceEquals(titleIconFrame, decoder.Frames[8]) &&
                titleIconFrame.PixelWidth == 256 &&
                titleIconFrame.PixelHeight == 256,
                "Title bar must display the 256x256 AppIcon.ico frame from the same decoder as Window.Icon.");
            TestAssert.Equal(32.0, titleIcon.Width);
            TestAssert.Equal(32.0, titleIcon.Height);
            TestAssert.Equal(36.0, systemMenuBtn.Width);

            ToolbarView toolbar = FindLogicalDescendant<ToolbarView>(window)
                ?? throw new Exception("MainWindow must contain ToolbarView.");
            Border toolbarBorder = WpfStaHost.RequireControl<Border>(toolbar, "ToolbarBorder");
            TestAssert.Equal(new CornerRadius(0), toolbarBorder.CornerRadius);
            TestAssert.Equal(new Thickness(0, 0, 0, 1), toolbarBorder.BorderThickness);

            // Confirm duplicate branding is removed from both logical and visual trees of ToolbarView.
            var logicalTexts = new List<TextBlock>();
            CollectLogicalDescendants(toolbar, logicalTexts);
            foreach (TextBlock tb in logicalTexts)
            {
                TestAssert.True(
                    !string.Equals(tb.Text, "Oracle Tracer", StringComparison.Ordinal) &&
                    !string.Equals(tb.Text, "Advanced Oracle Tracer", StringComparison.Ordinal) &&
                    !string.Equals(tb.Text, "v1.0.0", StringComparison.Ordinal),
                    "ToolbarView must not contain duplicate branding or app version text.");
            }

            var visualTexts = new List<TextBlock>();
            CollectVisualDescendants(toolbar, visualTexts);
            foreach (TextBlock tb in visualTexts)
            {
                TestAssert.True(
                    !string.Equals(tb.Text, "Oracle Tracer", StringComparison.Ordinal) &&
                    !string.Equals(tb.Text, "Advanced Oracle Tracer", StringComparison.Ordinal) &&
                    !string.Equals(tb.Text, "v1.0.0", StringComparison.Ordinal),
                    "ToolbarView visual tree must not contain duplicate branding or app version text.");
            }

            var visualPaths = new List<Path>();
            CollectVisualDescendants(toolbar, visualPaths);
            foreach (Path path in visualPaths)
            {
                TestAssert.True(
                    !ReferenceEquals(path.Data, Application.Current.Resources["IconPulse"]),
                    "ToolbarView must not contain duplicate IconPulse icon.");
            }

            AssertToolbarNoBadgesOrGradients(toolbarBorder);

            // Preserve all 7 toolbar actions, automation names, focus visuals, ShowOnDisabled tooltips, and shortcuts.
            string[] buttonNames =
            {
                "ConnectButton",
                "RefreshButton",
                "StartTraceButton",
                "StopTraceButton",
                "TraceOptionsButton",
                "OpenTraceFileButton",
                "ExportButton"
            };
            foreach (string name in buttonNames)
            {
                Button btn = WpfStaHost.RequireControl<Button>(toolbar, name);
                TestAssert.True(!string.IsNullOrWhiteSpace(AutomationProperties.GetName(btn)), name + " must keep AutomationProperties.Name.");
                TestAssert.True(btn.Focusable && btn.IsTabStop, name + " must stay keyboard focusable.");
                TestAssert.True(btn.FocusVisualStyle is not null, name + " must define a visible FocusVisualStyle.");
                TestAssert.True(ToolTipService.GetShowOnDisabled(btn), name + " must show tooltip when disabled.");
            }

            Button openBtn = WpfStaHost.RequireControl<Button>(toolbar, "OpenTraceFileButton");
            TestAssert.True(
                (openBtn.ToolTip as string)?.IndexOf("Ctrl+O", StringComparison.Ordinal) >= 0,
                "Open .trc tooltip must preserve Ctrl+O shortcut hint.");

            Button exportBtn = WpfStaHost.RequireControl<Button>(toolbar, "ExportButton");
            TestAssert.True(exportBtn.ContextMenu is not null, "ExportButton must preserve ExportMenu.");
            TestAssert.Equal(3, exportBtn.ContextMenu!.Items.Count);
            TestAssert.Equal("Trace file (.trc)", ((MenuItem)exportBtn.ContextMenu.Items[0]).Header);
            TestAssert.Equal("Visible events (.csv)", ((MenuItem)exportBtn.ContextMenu.Items[1]).Header);
            TestAssert.Equal("SQL statements (.sql)", ((MenuItem)exportBtn.ContextMenu.Items[2]).Header);

            StackPanel statusPanel = WpfStaHost.RequireControl<StackPanel>(toolbar, "StatusPanel");
            TestAssert.Equal(3, statusPanel.Children.Count);
            foreach (object child in statusPanel.Children)
            {
                TestAssert.True(child is TextBlock, "Toolbar status area must contain plain TextBlocks only.");
            }

            // Connected state preserves F5 shortcut hint on Refresh tooltip.
            var vm = new ToolbarViewModel();
            vm.UpdateConnectionState(true, false, false, new DatabaseIdentity("TESTDB", "INST1", "19.21.0.0.0"));
            toolbar.DataContext = vm;
            WpfStaHost.PumpDispatcher();
            Button refreshBtn = WpfStaHost.RequireControl<Button>(toolbar, "RefreshButton");
            TestAssert.True(
                (refreshBtn.ToolTip as string)?.IndexOf("F5", StringComparison.Ordinal) >= 0,
                "Refresh tooltip must preserve F5 shortcut hint when connected.");
        }
        finally
        {
            window?.Close();
            ThemeManager.Apply(AppTheme.Light);
        }
    }

    public static void TestToolbarResponsiveLayoutMinimumWidthLongIdentityAndDpiOnSta()
    {
        WpfStaHost.EnsureApplication();
        SynchronizationContext? previous = SynchronizationContext.Current;
        SynchronizationContext.SetSynchronizationContext(
            new DispatcherSynchronizationContext(Dispatcher.CurrentDispatcher));

        MainWindow? window = null;
        try
        {
            ThemeManager.Apply(AppTheme.Light);
            var toolbarVm = new ToolbarViewModel();
            var toolbar = new ToolbarView { DataContext = toolbarVm };

            Border toolbarBorder = WpfStaHost.RequireControl<Border>(toolbar, "ToolbarBorder");
            Border tracingDivider = WpfStaHost.RequireControl<Border>(toolbar, "TracingDivider");
            Border fileExportDivider = WpfStaHost.RequireControl<Border>(toolbar, "FileExportDivider");
            Border statusSeparator = WpfStaHost.RequireControl<Border>(toolbar, "StatusRowSeparator");
            FrameworkElement actionsPanel = WpfStaHost.RequireControl<FrameworkElement>(toolbar, "ActionsPanel");
            StackPanel statusPanel = WpfStaHost.RequireControl<StackPanel>(toolbar, "StatusPanel");
            TextBlock versionBlock = WpfStaHost.RequireControl<TextBlock>(toolbar, "ServerVersionTextBlock");
            TextBlock statusBlock = WpfStaHost.RequireControl<TextBlock>(toolbar, "ConnectionStatusTextBlock");
            Button[] buttons = GetToolbarButtons(toolbar);

            // 1. Wide (1280 DIPs) connected with normal identity -> single row, both dividers visible, no overlap.
            toolbarVm.UpdateConnectionState(true, false, false, new DatabaseIdentity("TESTDB", "INST1", "19.21.0.0.0"));
            LayoutToolbar(toolbar, 1280);
            TestAssert.Equal(0, Grid.GetRow(statusPanel));
            TestAssert.Equal(Visibility.Collapsed, statusSeparator.Visibility);
            TestAssert.Equal(Visibility.Visible, tracingDivider.Visibility);
            TestAssert.Equal(Visibility.Visible, fileExportDivider.Visibility);
            TestAssert.Equal(Visibility.Visible, versionBlock.Visibility);
            TestAssert.Equal("19.21.0.0.0", versionBlock.Text);
            AssertNoButtonOverlapOrClipping(toolbarBorder, buttons, "1280 connected");
            AssertNoRectOverlap(
                GetBoundsRelativeTo(actionsPanel, toolbarBorder),
                GetBoundsRelativeTo(statusPanel, toolbarBorder),
                "1280 actions vs status");

            // 2. Wide (1280 DIPs) with very long connection identity -> single row, trimmed with tooltip, real version visible.
            const string longDb = "ENTERPRISE_PRODUCTION_DATABASE_ALPHA_BETA_GAMMA_DELTA_EPSILON";
            const string longInst = "CLUSTER_INSTANCE_NODE_01_SECONDARY_STANDBY";
            toolbarVm.UpdateConnectionState(true, false, false, new DatabaseIdentity(longDb, longInst, "23.4.0.24.05"));
            LayoutToolbar(toolbar, 1280);
            TestAssert.Equal(0, Grid.GetRow(statusPanel));
            TestAssert.Equal(Visibility.Collapsed, statusSeparator.Visibility);
            TestAssert.Equal(Visibility.Visible, versionBlock.Visibility);
            TestAssert.Equal("23.4.0.24.05", versionBlock.Text);
            TestAssert.True(statusBlock.ToolTip as string == toolbarVm.ConnectionStatusText, "Status tooltip must expose full long connection identity.");
            TestAssert.True(!double.IsPositiveInfinity(statusBlock.MaxWidth), "Long connection name must be bounded so CharacterEllipsis trims.");
            AssertNoButtonOverlapOrClipping(toolbarBorder, buttons, "1280 long identity");
            AssertInsideBounds(toolbarBorder, statusPanel, "1280 long identity status");
            AssertNoRectOverlap(
                GetBoundsRelativeTo(actionsPanel, toolbarBorder),
                GetBoundsRelativeTo(statusPanel, toolbarBorder),
                "1280 long identity actions vs status");

            // 3. Minimum width (760 DIPs) connected with long identity -> clean two-row layout, all 7 actions accessible on row 0.
            LayoutToolbar(toolbar, 760);
            TestAssert.Equal(1, Grid.GetRow(statusPanel));
            TestAssert.Equal(Visibility.Visible, statusSeparator.Visibility);
            TestAssert.Equal(Visibility.Visible, versionBlock.Visibility);
            TestAssert.Equal("23.4.0.24.05", versionBlock.Text);
            AssertNoButtonOverlapOrClipping(toolbarBorder, buttons, "760 long identity");
            AssertInsideBounds(toolbarBorder, statusPanel, "760 long identity status");
            AssertNoRectOverlap(
                GetBoundsRelativeTo(actionsPanel, toolbarBorder),
                GetBoundsRelativeTo(statusPanel, toolbarBorder),
                "760 long identity actions vs status");

            // 4. Narrow widths (640 and 420 DIPs) -> clean wrapping with no clipping, overlap, or orphan leading dividers.
            foreach (double narrowWidth in new[] { 640.0, 420.0 })
            {
                LayoutToolbar(toolbar, narrowWidth);
                AssertNoButtonOverlapOrClipping(toolbarBorder, buttons, narrowWidth + " narrow");
                AssertInsideBounds(toolbarBorder, statusPanel, narrowWidth + " narrow status");
                AssertNoOrphanLeadingDivider(toolbar, "TracingGroup", tracingDivider, narrowWidth + " TracingDivider");
                AssertNoOrphanLeadingDivider(toolbar, "FileExportGroup", fileExportDivider, narrowWidth + " FileExportDivider");
                AssertNoRectOverlap(
                    GetBoundsRelativeTo(actionsPanel, toolbarBorder),
                    GetBoundsRelativeTo(statusPanel, toolbarBorder),
                    narrowWidth + " narrow actions vs status");
            }

            // 5. Synthetic 150% DPI scaling inside 760 and 1280 DIP hosts.
            foreach (double hostWidth in new[] { 1280.0, 760.0 })
            {
                var dpiHost = new Grid { Width = hostWidth };
                var scaledToolbar = new ToolbarView
                {
                    DataContext = toolbarVm,
                    LayoutTransform = new ScaleTransform(1.5, 1.5)
                };
                dpiHost.Children.Add(scaledToolbar);
                dpiHost.Measure(new Size(hostWidth, double.PositiveInfinity));
                dpiHost.Arrange(new Rect(0, 0, hostWidth, dpiHost.DesiredSize.Height));
                dpiHost.UpdateLayout();
                WpfStaHost.PumpDispatcher();
                dpiHost.Measure(new Size(hostWidth, double.PositiveInfinity));
                dpiHost.Arrange(new Rect(0, 0, hostWidth, dpiHost.DesiredSize.Height));
                dpiHost.UpdateLayout();

                Border scaledBorder = WpfStaHost.RequireControl<Border>(scaledToolbar, "ToolbarBorder");
                AssertNoButtonOverlapOrClipping(scaledBorder, GetToolbarButtons(scaledToolbar), hostWidth + " @ 150%");
                AssertInsideBounds(scaledBorder, WpfStaHost.RequireControl<StackPanel>(scaledToolbar, "StatusPanel"), hostWidth + " @ 150% status");
                AssertNoOrphanLeadingDivider(scaledToolbar, "TracingGroup", WpfStaHost.RequireControl<Border>(scaledToolbar, "TracingDivider"), hostWidth + " @ 150% TracingDivider");
                AssertNoOrphanLeadingDivider(scaledToolbar, "FileExportGroup", WpfStaHost.RequireControl<Border>(scaledToolbar, "FileExportDivider"), hostWidth + " @ 150% FileExportDivider");
            }

            // 6. Single-screen MainWindow layout at minimum size (760x460).
            window = new MainWindow();
            LayoutWindowTemplate(window, 760, 460);
            ToolbarView mainToolbar = FindLogicalDescendant<ToolbarView>(window)
                ?? throw new Exception("MainWindow must contain ToolbarView.");
            FrameworkElement sessionsView = WpfStaHost.RequireControl<FrameworkElement>(window, "SessionsView");
            FrameworkElement traceHeader = WpfStaHost.RequireControl<FrameworkElement>(window, "TraceEventsHeaderView");
            FrameworkElement detailsView = WpfStaHost.RequireControl<FrameworkElement>(window, "EventDetailsView");
            TestAssert.True(mainToolbar.ActualHeight > 0, "MainWindow toolbar must lay out cleanly at 760x460.");
            TestAssert.True(sessionsView.ActualHeight > 0, "SessionsView must remain visible at 760x460.");
            TestAssert.True(traceHeader.ActualHeight > 0, "TraceEventsHeaderView must remain visible at 760x460.");
            TestAssert.True(detailsView.ActualWidth > 0 && detailsView.ActualHeight > 0, "EventDetailsView must remain visible at 760x460.");
        }
        finally
        {
            window?.Close();
            ThemeManager.Apply(AppTheme.Light);
            SynchronizationContext.SetSynchronizationContext(previous);
        }
    }

    public static void TestToolbarStatesThemeSwitchingAndContrastParityOnSta()
    {
        WpfStaHost.EnsureApplication();
        SynchronizationContext? previous = SynchronizationContext.Current;
        SynchronizationContext.SetSynchronizationContext(
            new DispatcherSynchronizationContext(Dispatcher.CurrentDispatcher));

        MainWindow? window = null;
        MainViewModel? mainVm = null;
        try
        {
            ThemeManager.Apply(AppTheme.Light);
            var identity = new DatabaseIdentity("TESTDB", "INST1", "19.21.0.0.0");
            mainVm = new MainViewModel();
            ToolbarViewModel vm = mainVm.Toolbar;
            window = new MainWindow(mainVm);
            ToolbarView toolbar = FindLogicalDescendant<ToolbarView>(window)
                ?? throw new Exception("MainWindow must contain ToolbarView.");

            Border toolbarBorder = WpfStaHost.RequireControl<Border>(toolbar, "ToolbarBorder");
            Border tracingDivider = WpfStaHost.RequireControl<Border>(toolbar, "TracingDivider");
            Border fileExportDivider = WpfStaHost.RequireControl<Border>(toolbar, "FileExportDivider");
            Button connectBtn = WpfStaHost.RequireControl<Button>(toolbar, "ConnectButton");
            Button refreshBtn = WpfStaHost.RequireControl<Button>(toolbar, "RefreshButton");
            Button startBtn = WpfStaHost.RequireControl<Button>(toolbar, "StartTraceButton");
            Button stopBtn = WpfStaHost.RequireControl<Button>(toolbar, "StopTraceButton");
            Button optionsBtn = WpfStaHost.RequireControl<Button>(toolbar, "TraceOptionsButton");
            Button openBtn = WpfStaHost.RequireControl<Button>(toolbar, "OpenTraceFileButton");
            Button exportBtn = WpfStaHost.RequireControl<Button>(toolbar, "ExportButton");
            TextBlock versionBlock = WpfStaHost.RequireControl<TextBlock>(toolbar, "ServerVersionTextBlock");
            TextBlock separatorBlock = WpfStaHost.RequireControl<TextBlock>(toolbar, "ServerVersionSeparatorTextBlock");
            TextBlock statusBlock = WpfStaHost.RequireControl<TextBlock>(toolbar, "ConnectionStatusTextBlock");

            // Check style trigger definitions use DynamicResource for hover, pressed, and disabled states.
            VerifyToolbarStyleTriggers("ToolbarButtonStyle", "ToolbarButtonHoverBgBrush", "ToolbarButtonPressedBgBrush", "ToolbarButtonDisabledBgBrush");
            VerifyToolbarStyleTriggers("ToolbarPrimaryButtonStyle", "TraceStartHoverBrush", "TraceStartPressedBrush", "TraceStartDisabledBgBrush");
            VerifyToolbarStyleTriggers("ToolbarStopButtonStyle", "StopHoverBrush", "StopPressedBrush", "StopDisabledBgBrush");
            VerifyToolbarPrimaryStyleContracts();

            // Verify Light theme in Disconnected state (Start & Stop disabled, Refresh & Export disabled, Connect/Options/Open enabled).
            LayoutWindowTemplate(window, 1280, 760);
            SessionsView sessionsView = WpfStaHost.RequireControl<SessionsView>(window, "SessionsView");
            TraceEventsHeaderView eventsHeader = WpfStaHost.RequireControl<TraceEventsHeaderView>(window, "TraceEventsHeaderView");
            Path sessionsHeaderIcon = FindVisualPathByResourceKey(sessionsView, "IconSessions")
                ?? throw new Exception("SessionsView must contain IconSessions header icon.");
            Path eventsHeaderIcon = FindVisualPathByResourceKey(eventsHeader, "IconList")
                ?? throw new Exception("TraceEventsHeaderView must contain IconList header icon.");
            Path startPlayGlyph = FindVisualPathByResourceKey(startBtn, "IconPlay")
                ?? throw new Exception("StartTraceButton must contain IconPlay glyph.");
            TestAssert.True(connectBtn.IsEnabled && optionsBtn.IsEnabled && openBtn.IsEnabled, "Connect, Options, and Open must start enabled.");
            TestAssert.True(!refreshBtn.IsEnabled && !startBtn.IsEnabled && !stopBtn.IsEnabled && !exportBtn.IsEnabled,
                "Refresh, Start, Stop, and Export must start disabled.");
            AssertBrushHex(toolbarBorder.Background, "#FFFFFF", "Light ToolbarBg");
            AssertBrushHex(toolbarBorder.BorderBrush, "#D6DFEA", "Light ToolbarBorder");
            AssertBrushHex(tracingDivider.Background, "#DCE3EC", "Light TracingDivider");
            AssertBrushHex(fileExportDivider.Background, "#DCE3EC", "Light FileExportDivider");
            AssertBrushHex(GetTemplateBorderBackground(connectBtn), "#FFFFFF", "Light enabled Connect bg");
            AssertBrushHex(connectBtn.Foreground, "#182D44", "Light enabled Connect fg");
            AssertBrushHex(GetTemplateBorderBackground(refreshBtn), "#F5F7FB", "Light disabled Refresh bg");
            AssertBrushHex(refreshBtn.Foreground, "#7A8CA0", "Light disabled Refresh fg");
            AssertBrushHex(GetTemplateBorderBackground(startBtn), "#C8EEEA", "Light disabled Start bg");
            AssertBrushHex(GetTemplateBorderBrush(startBtn), "#7AC9C0", "Light disabled Start border");
            AssertBrushHex(startBtn.Foreground, "#2A7069", "Light disabled Start fg");
            AssertBrushHex(startPlayGlyph.Fill, "#2A7069", "Light disabled Start play glyph");
            AssertBrushDistinct(GetTemplateBorderBackground(startBtn), GetTemplateBorderBackground(refreshBtn), "Light disabled Start vs neutral disabled bg");
            AssertBrushDistinct(GetTemplateBorderBrush(startBtn), GetTemplateBorderBrush(refreshBtn), "Light disabled Start vs neutral disabled border");
            AssertBrushDistinct(startBtn.Foreground, refreshBtn.Foreground, "Light disabled Start vs neutral disabled fg");
            AssertBrushHex(sessionsHeaderIcon.Stroke, "#0D9488", "Light Sessions header icon");
            AssertBrushHex(eventsHeaderIcon.Stroke, "#0D9488", "Light Trace events header icon");
            AssertSharedTraceAccent(sessionsHeaderIcon.Stroke, "Light Sessions header icon");
            AssertSharedTraceAccent(eventsHeaderIcon.Stroke, "Light Trace events header icon");
            AssertMinimumContrast(sessionsHeaderIcon.Stroke, Application.Current.Resources["SurfaceBrush"], 3.0, "Light Sessions icon contrast");
            AssertMinimumContrast(eventsHeaderIcon.Stroke, Application.Current.Resources["SurfaceBrush"], 3.0, "Light Trace events icon contrast");
            AssertBrushHex(GetTemplateBorderBackground(stopBtn), "#F5F7FB", "Light disabled Stop bg");
            AssertBrushHex(stopBtn.Foreground, "#7A8CA0", "Light disabled Stop fg");
            AssertBrushHex(statusBlock.Foreground, "#182D44", "Light status fg");

            // Enable Start & Export on Light, verify shared turquoise Start/header icons + state contrast.
            vm.UpdateConnectionState(true, false, false, identity);
            vm.UpdateSelectedSessionEligibility(true);
            vm.UpdateExportSourceState(hasExportSource: true, canExportRawTrace: true, isIncomplete: false);
            LayoutWindowTemplate(window, 1280, 760);
            TestAssert.True(startBtn.IsEnabled && !stopBtn.IsEnabled && refreshBtn.IsEnabled && exportBtn.IsEnabled,
                "Connected eligible idle state must enable Refresh, Start, and Export while keeping Stop disabled.");
            AssertBrushHex(GetTemplateBorderBackground(startBtn), "#0D9488", "Light enabled Start bg");
            AssertBrushHex(GetTemplateBorderBrush(startBtn), "#0D9488", "Light enabled Start border");
            AssertBrushHex(startBtn.Foreground, "#000E0C", "Light enabled Start fg");
            AssertBrushHex(startPlayGlyph.Fill, "#000E0C", "Light enabled Start play glyph");
            AssertSharedTraceAccent(GetTemplateBorderBackground(startBtn), "Light enabled Start bg");
            AssertSharedTraceAccent(GetTemplateBorderBrush(startBtn), "Light enabled Start border");
            AssertSharedTraceAccent(sessionsHeaderIcon.Stroke, "Light Sessions header icon (enabled)");
            AssertSharedTraceAccent(eventsHeaderIcon.Stroke, "Light Trace events header icon (enabled)");
            AssertBrushDistinct(GetTemplateBorderBackground(startBtn), Application.Current.Resources["TraceStartHoverBrush"], "Light Start rest vs hover");
            AssertBrushDistinct(GetTemplateBorderBackground(startBtn), Application.Current.Resources["TraceStartPressedBrush"], "Light Start rest vs pressed");
            AssertBrushDistinct(Application.Current.Resources["TraceStartHoverBrush"], Application.Current.Resources["TraceStartPressedBrush"], "Light Start hover vs pressed");
            AssertBrushDistinct(GetTemplateBorderBackground(startBtn), Application.Current.Resources["TraceStartDisabledBgBrush"], "Light Start enabled vs disabled bg");
            AssertBrushHex(Application.Current.Resources["PrimaryBrush"], "#15BD94", "Light PrimaryBrush unchanged");
            AssertBrushHex(Application.Current.Resources["BlueAccentBrush"], "#1666CC", "Light BlueAccentBrush unchanged");
            TestAssert.True(Application.Current.TryFindResource("BlueIconBrush") is null, "BlueIconBrush must be replaced by TraceAccentBrush.");
            AssertBrushHex(versionBlock.Foreground, "#50647F", "Light version fg");
            AssertBrushHex(separatorBlock.Foreground, "#50647F", "Light separator fg");
            AssertMinimumContrast(connectBtn.Foreground, GetTemplateBorderBackground(connectBtn), 4.5, "Light button contrast");
            AssertMinimumContrast(startBtn.Foreground, GetTemplateBorderBackground(startBtn), 4.5, "Light Start contrast");
            AssertMinimumContrast(startPlayGlyph.Fill, GetTemplateBorderBackground(startBtn), 4.5, "Light Start play glyph contrast");
            AssertMinimumContrast(startBtn.Foreground, Application.Current.Resources["TraceStartHoverBrush"], 4.5, "Light Start hover contrast");
            AssertMinimumContrast(startBtn.Foreground, Application.Current.Resources["TraceStartPressedBrush"], 4.5, "Light Start pressed contrast");
            AssertMinimumContrast(statusBlock.Foreground, toolbarBorder.Background, 4.5, "Light status contrast");
            AssertMinimumContrast(versionBlock.Foreground, toolbarBorder.Background, 4.5, "Light version contrast");

            // Switch to Tracing state -> Stop enabled (red!), Start/Options/Open/Export disabled.
            var pin = new TraceTargetPin(1, identity, 42, 1001, "/u01/trace/ora_42.trc");
            vm.UpdateTraceControlState(new TraceControlStateSnapshot(
                TraceControlPhase.Tracing,
                "Tracing SID 42",
                null,
                pin,
                null,
                null,
                canAttemptStop: true,
                canCheckStatus: false,
                canClearWarning: false,
                isError: false,
                isPending: false,
                autoStopDeadlineUtc: null));
            LayoutWindowTemplate(window, 1280, 760);
            TestAssert.True(stopBtn.IsEnabled && !startBtn.IsEnabled && !optionsBtn.IsEnabled && !openBtn.IsEnabled && !exportBtn.IsEnabled,
                "Tracing state must enable Stop and disable Start, Options, Open, and Export.");
            AssertBrushHex(GetTemplateBorderBackground(stopBtn), "#C9333E", "Light enabled Stop bg");
            AssertBrushHex(stopBtn.Foreground, "#FFFFFF", "Light enabled Stop fg");
            AssertMinimumContrast(stopBtn.Foreground, GetTemplateBorderBackground(stopBtn), 4.5, "Light Stop contrast");
            AssertMinimumContrast(
                Application.Current.Resources["StopTextBrush"],
                Application.Current.Resources["StopHoverBrush"],
                4.5,
                "Light Stop hover contrast");

            // Live switch Light -> Dark while tracing -> verify Dark parity & contrast.
            ThemeManager.Apply(AppTheme.Dark);
            LayoutWindowTemplate(window, 1280, 760);
            AssertBrushHex(toolbarBorder.Background, "#1E293B", "Dark ToolbarBg");
            AssertBrushHex(toolbarBorder.BorderBrush, "#334155", "Dark ToolbarBorder");
            AssertBrushHex(tracingDivider.Background, "#475569", "Dark TracingDivider");
            AssertBrushHex(fileExportDivider.Background, "#475569", "Dark FileExportDivider");
            AssertBrushHex(GetTemplateBorderBackground(connectBtn), "#273449", "Dark enabled Connect bg");
            AssertBrushHex(connectBtn.Foreground, "#E2E8F0", "Dark enabled Connect fg");
            AssertBrushHex(GetTemplateBorderBackground(startBtn), "#11403E", "Dark disabled Start bg");
            AssertBrushHex(GetTemplateBorderBrush(startBtn), "#1D6E68", "Dark disabled Start border");
            AssertBrushHex(startBtn.Foreground, "#5BBFB4", "Dark disabled Start fg");
            AssertBrushHex(startPlayGlyph.Fill, "#5BBFB4", "Dark disabled Start play glyph");
            AssertBrushDistinct(GetTemplateBorderBackground(startBtn), GetTemplateBorderBackground(refreshBtn), "Dark disabled Start vs neutral disabled bg");
            AssertBrushDistinct(GetTemplateBorderBrush(startBtn), GetTemplateBorderBrush(refreshBtn), "Dark disabled Start vs neutral disabled border");
            AssertBrushDistinct(startBtn.Foreground, refreshBtn.Foreground, "Dark disabled Start vs neutral disabled fg");
            AssertBrushHex(sessionsHeaderIcon.Stroke, "#14B8A6", "Dark Sessions header icon");
            AssertBrushHex(eventsHeaderIcon.Stroke, "#14B8A6", "Dark Trace events header icon");
            AssertSharedTraceAccent(sessionsHeaderIcon.Stroke, "Dark Sessions header icon");
            AssertSharedTraceAccent(eventsHeaderIcon.Stroke, "Dark Trace events header icon");
            AssertMinimumContrast(sessionsHeaderIcon.Stroke, Application.Current.Resources["SurfaceBrush"], 3.0, "Dark Sessions icon contrast");
            AssertMinimumContrast(eventsHeaderIcon.Stroke, Application.Current.Resources["SurfaceBrush"], 3.0, "Dark Trace events icon contrast");
            AssertBrushHex(GetTemplateBorderBackground(stopBtn), "#C12F3A", "Dark enabled Stop bg");
            AssertBrushHex(stopBtn.Foreground, "#FFFFFF", "Dark enabled Stop fg");
            AssertBrushHex(statusBlock.Foreground, "#E2E8F0", "Dark status fg");
            AssertBrushHex(versionBlock.Foreground, "#94A3B8", "Dark version fg");
            AssertMinimumContrast(connectBtn.Foreground, GetTemplateBorderBackground(connectBtn), 4.5, "Dark button contrast");
            AssertMinimumContrast(stopBtn.Foreground, GetTemplateBorderBackground(stopBtn), 4.5, "Dark Stop contrast");
            AssertMinimumContrast(
                Application.Current.Resources["StopTextBrush"],
                Application.Current.Resources["StopHoverBrush"],
                4.5,
                "Dark Stop hover contrast");
            AssertMinimumContrast(statusBlock.Foreground, toolbarBorder.Background, 4.5, "Dark status contrast");
            AssertMinimumContrast(versionBlock.Foreground, toolbarBorder.Background, 4.5, "Dark version contrast");

            // Return to Idle in Dark theme and verify enabled Start + disabled Stop contrast.
            vm.UpdateTraceControlState(new TraceControlStateSnapshot(
                TraceControlPhase.Idle,
                "Idle",
                null,
                null,
                null,
                null,
                canAttemptStop: false,
                canCheckStatus: false,
                canClearWarning: false,
                isError: false,
                isPending: false,
                autoStopDeadlineUtc: null));
            LayoutWindowTemplate(window, 1280, 760);
            AssertBrushHex(GetTemplateBorderBackground(startBtn), "#14B8A6", "Dark enabled Start bg");
            AssertBrushHex(GetTemplateBorderBrush(startBtn), "#14B8A6", "Dark enabled Start border");
            AssertBrushHex(startBtn.Foreground, "#000E0C", "Dark enabled Start fg");
            AssertBrushHex(startPlayGlyph.Fill, "#000E0C", "Dark enabled Start play glyph");
            AssertSharedTraceAccent(GetTemplateBorderBackground(startBtn), "Dark enabled Start bg");
            AssertSharedTraceAccent(GetTemplateBorderBrush(startBtn), "Dark enabled Start border");
            AssertSharedTraceAccent(sessionsHeaderIcon.Stroke, "Dark Sessions header icon (enabled)");
            AssertSharedTraceAccent(eventsHeaderIcon.Stroke, "Dark Trace events header icon (enabled)");
            AssertBrushDistinct(GetTemplateBorderBackground(startBtn), Application.Current.Resources["TraceStartHoverBrush"], "Dark Start rest vs hover");
            AssertBrushDistinct(GetTemplateBorderBackground(startBtn), Application.Current.Resources["TraceStartPressedBrush"], "Dark Start rest vs pressed");
            AssertBrushDistinct(Application.Current.Resources["TraceStartHoverBrush"], Application.Current.Resources["TraceStartPressedBrush"], "Dark Start hover vs pressed");
            AssertBrushDistinct(GetTemplateBorderBackground(startBtn), Application.Current.Resources["TraceStartDisabledBgBrush"], "Dark Start enabled vs disabled bg");
            AssertBrushHex(Application.Current.Resources["PrimaryBrush"], "#15BD94", "Dark PrimaryBrush unchanged");
            AssertBrushHex(Application.Current.Resources["BlueAccentBrush"], "#60A5FA", "Dark BlueAccentBrush unchanged");
            AssertBrushHex(GetTemplateBorderBackground(stopBtn), "#192334", "Dark disabled Stop bg");
            AssertBrushHex(stopBtn.Foreground, "#64748B", "Dark disabled Stop fg");
            AssertMinimumContrast(startBtn.Foreground, GetTemplateBorderBackground(startBtn), 4.5, "Dark Start contrast");
            AssertMinimumContrast(startPlayGlyph.Fill, GetTemplateBorderBackground(startBtn), 4.5, "Dark Start play glyph contrast");
            AssertMinimumContrast(startBtn.Foreground, Application.Current.Resources["TraceStartHoverBrush"], 4.5, "Dark Start hover contrast");
            AssertMinimumContrast(startBtn.Foreground, Application.Current.Resources["TraceStartPressedBrush"], 4.5, "Dark Start pressed contrast");

            // Live switch back Dark -> Light and verify restored Light toolbar and shared header icon colors.
            ThemeManager.Apply(AppTheme.Light);
            LayoutWindowTemplate(window, 1280, 760);
            AssertBrushHex(toolbarBorder.Background, "#FFFFFF", "Restored Light ToolbarBg");
            AssertBrushHex(GetTemplateBorderBackground(connectBtn), "#FFFFFF", "Restored Light Connect bg");
            AssertBrushHex(connectBtn.Foreground, "#182D44", "Restored Light Connect fg");
            AssertBrushHex(GetTemplateBorderBackground(startBtn), "#0D9488", "Restored Light Start bg");
            AssertBrushHex(GetTemplateBorderBrush(startBtn), "#0D9488", "Restored Light Start border");
            AssertBrushHex(startBtn.Foreground, "#000E0C", "Restored Light Start fg");
            AssertBrushHex(startPlayGlyph.Fill, "#000E0C", "Restored Light Start play glyph");
            AssertSharedTraceAccent(GetTemplateBorderBackground(startBtn), "Restored Light Start bg");
            AssertSharedTraceAccent(GetTemplateBorderBrush(startBtn), "Restored Light Start border");
            AssertSharedTraceAccent(sessionsHeaderIcon.Stroke, "Restored Light Sessions header icon");
            AssertSharedTraceAccent(eventsHeaderIcon.Stroke, "Restored Light Trace events header icon");
        }
        finally
        {
            window?.Close();
            mainVm?.Dispose();
            ThemeManager.Apply(AppTheme.Light);
            SynchronizationContext.SetSynchronizationContext(previous);
        }
    }

    private static Button[] GetToolbarButtons(ToolbarView toolbar) =>
        new[]
        {
            WpfStaHost.RequireControl<Button>(toolbar, "ConnectButton"),
            WpfStaHost.RequireControl<Button>(toolbar, "RefreshButton"),
            WpfStaHost.RequireControl<Button>(toolbar, "StartTraceButton"),
            WpfStaHost.RequireControl<Button>(toolbar, "StopTraceButton"),
            WpfStaHost.RequireControl<Button>(toolbar, "TraceOptionsButton"),
            WpfStaHost.RequireControl<Button>(toolbar, "OpenTraceFileButton"),
            WpfStaHost.RequireControl<Button>(toolbar, "ExportButton")
        };

    private static void LayoutToolbar(ToolbarView toolbar, double width)
    {
        void Pass()
        {
            toolbar.ApplyTemplate();
            toolbar.Measure(new Size(width, double.PositiveInfinity));
            toolbar.Arrange(new Rect(0, 0, width, toolbar.DesiredSize.Height));
            toolbar.UpdateLayout();
        }

        Pass();
        WpfStaHost.PumpDispatcher();
        Pass();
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

    private static void AssertNoButtonOverlapOrClipping(Border root, Button[] buttons, string context)
    {
        var rects = new Rect[buttons.Length];
        for (int i = 0; i < buttons.Length; i++)
        {
            TestAssert.True(buttons[i].ActualWidth > 0 && buttons[i].ActualHeight > 0,
                context + ": " + buttons[i].Name + " must render with positive size.");
            rects[i] = GetBoundsRelativeTo(buttons[i], root);
            AssertInsideBounds(root, rects[i], context + " " + buttons[i].Name);
        }

        for (int i = 0; i < buttons.Length; i++)
        {
            for (int j = i + 1; j < buttons.Length; j++)
            {
                AssertNoRectOverlap(rects[i], rects[j], context + " " + buttons[i].Name + " vs " + buttons[j].Name);
            }
        }
    }

    private static void AssertNoOrphanLeadingDivider(ToolbarView toolbar, string groupName, Border divider, string context)
    {
        FrameworkElement group = WpfStaHost.RequireControl<FrameworkElement>(toolbar, groupName);
        if (Grid.GetColumn(group) == 0)
        {
            TestAssert.Equal(Visibility.Collapsed, divider.Visibility);
        }
        else
        {
            TestAssert.Equal(Visibility.Visible, divider.Visibility);
            TestAssert.True(divider.ActualWidth > 0, context + " must have visible width when shown between groups.");
        }
    }

    private static void AssertInsideBounds(Border root, FrameworkElement element, string context) =>
        AssertInsideBounds(root, GetBoundsRelativeTo(element, root), context);

    private static void AssertInsideBounds(Border root, Rect rect, string context)
    {
        TestAssert.True(
            rect.Left >= -1.0 &&
            rect.Top >= -1.0 &&
            rect.Right <= root.ActualWidth + 1.0 &&
            rect.Bottom <= root.ActualHeight + 1.0,
            context + " clipped outside toolbar bounds (" + root.ActualWidth + "x" + root.ActualHeight + "): " + rect + ".");
    }

    private static void AssertNoRectOverlap(Rect a, Rect b, string context)
    {
        Rect overlap = Rect.Intersect(a, b);
        TestAssert.True(
            overlap.IsEmpty || overlap.Width <= 0.5 || overlap.Height <= 0.5,
            context + " overlap detected: " + a + " vs " + b + ".");
    }

    private static Rect GetBoundsRelativeTo(FrameworkElement element, Visual ancestor) =>
        element.TransformToAncestor(ancestor)
            .TransformBounds(new Rect(0, 0, element.ActualWidth, element.ActualHeight));

    private static void AssertToolbarNoBadgesOrGradients(DependencyObject root)
    {
        if (root is Ellipse)
        {
            throw new Exception("Toolbar must not contain status dots or Ellipse elements.");
        }

        if (root is UIElement ui && ui.Effect is not null)
        {
            throw new Exception("Toolbar must not apply glow or shadow effects.");
        }

        if (root is Border border)
        {
            TestAssert.True(!(border.Background is GradientBrush), "Toolbar border must not use gradient backgrounds.");
            TestAssert.True(!(border.BorderBrush is GradientBrush), "Toolbar border must not use gradient borders.");
        }

        if (root is TextBlock tb)
        {
            TestAssert.True(tb.Background is null, "Toolbar TextBlocks must not use badge backgrounds.");
            TestAssert.True(!(tb.Foreground is GradientBrush), "Toolbar text must not use gradient brushes.");
        }

        if (root is Path path)
        {
            TestAssert.True(!(path.Stroke is GradientBrush) && !(path.Fill is GradientBrush), "Toolbar icons must not use gradient brushes.");
        }

        int count = VisualTreeHelper.GetChildrenCount(root);
        for (int i = 0; i < count; i++)
        {
            AssertToolbarNoBadgesOrGradients(VisualTreeHelper.GetChild(root, i));
        }
    }

    private static void VerifyToolbarStyleTriggers(
        string styleKey,
        string hoverBrushKey,
        string pressedBrushKey,
        string disabledBrushKey)
    {
        var style = Application.Current.Resources[styleKey] as Style
            ?? throw new Exception("Missing style '" + styleKey + "'.");
        var template = FindStyleSetterValue<ControlTemplate>(style, Control.TemplateProperty)
            ?? throw new Exception(styleKey + " must define a ControlTemplate.");

        TestAssert.True(
            HasTemplateTriggerDynamicSetter(template, UIElement.IsMouseOverProperty, true, Border.BackgroundProperty, hoverBrushKey),
            styleKey + " must define IsMouseOver background trigger referencing " + hoverBrushKey + ".");
        TestAssert.True(
            HasTemplateTriggerDynamicSetter(template, ButtonBase.IsPressedProperty, true, Border.BackgroundProperty, pressedBrushKey),
            styleKey + " must define IsPressed background trigger referencing " + pressedBrushKey + ".");
        TestAssert.True(
            HasTemplateTriggerDynamicSetter(template, UIElement.IsEnabledProperty, false, Border.BackgroundProperty, disabledBrushKey),
            styleKey + " must define IsEnabled=False background trigger referencing " + disabledBrushKey + ".");
    }

    private static T? FindStyleSetterValue<T>(Style style, DependencyProperty property) where T : class
    {
        for (Style? current = style; current is not null; current = current.BasedOn)
        {
            foreach (SetterBase setterBase in current.Setters)
            {
                if (setterBase is Setter setter && ReferenceEquals(setter.Property, property) && setter.Value is T value)
                {
                    return value;
                }
            }
        }

        return null;
    }

    private static bool HasTemplateTriggerDynamicSetter(
        ControlTemplate template,
        DependencyProperty triggerProperty,
        object triggerValue,
        DependencyProperty setterProperty,
        string expectedResourceKey)
    {
        foreach (TriggerBase triggerBase in template.Triggers)
        {
            if (triggerBase is Trigger trigger &&
                ReferenceEquals(trigger.Property, triggerProperty) &&
                Equals(trigger.Value, triggerValue))
            {
                foreach (SetterBase setterBase in trigger.Setters)
                {
                    if (setterBase is Setter setter &&
                        ReferenceEquals(setter.Property, setterProperty) &&
                        setter.Value is DynamicResourceExtension dynamicResource &&
                        string.Equals(dynamicResource.ResourceKey as string, expectedResourceKey, StringComparison.Ordinal))
                    {
                        return true;
                    }
                }
            }
        }

        return false;
    }

    private static void VerifyToolbarPrimaryStyleContracts()
    {
        var style = Application.Current.Resources["ToolbarPrimaryButtonStyle"] as Style
            ?? throw new Exception("Missing style 'ToolbarPrimaryButtonStyle'.");
        TestAssert.True(
            HasStyleDynamicSetter(style, Control.BackgroundProperty, "TraceAccentBrush"),
            "ToolbarPrimaryButtonStyle Background must reference TraceAccentBrush dynamically.");
        TestAssert.True(
            HasStyleDynamicSetter(style, Control.BorderBrushProperty, "TraceAccentBrush"),
            "ToolbarPrimaryButtonStyle BorderBrush must reference TraceAccentBrush dynamically.");
        TestAssert.True(
            HasStyleDynamicSetter(style, Control.ForegroundProperty, "TraceStartTextBrush"),
            "ToolbarPrimaryButtonStyle Foreground must reference TraceStartTextBrush dynamically.");

        var template = FindStyleSetterValue<ControlTemplate>(style, Control.TemplateProperty)
            ?? throw new Exception("ToolbarPrimaryButtonStyle must define a ControlTemplate.");
        TestAssert.True(
            HasTemplateTriggerDynamicSetter(template, UIElement.IsMouseOverProperty, true, Border.BorderBrushProperty, "TraceStartHoverBrush"),
            "ToolbarPrimaryButtonStyle must define IsMouseOver border trigger referencing TraceStartHoverBrush.");
        TestAssert.True(
            HasTemplateTriggerDynamicSetter(template, ButtonBase.IsPressedProperty, true, Border.BorderBrushProperty, "TraceStartPressedBrush"),
            "ToolbarPrimaryButtonStyle must define IsPressed border trigger referencing TraceStartPressedBrush.");
        TestAssert.True(
            HasTemplateTriggerDynamicSetter(template, UIElement.IsEnabledProperty, false, Border.BorderBrushProperty, "TraceStartDisabledBorderBrush"),
            "ToolbarPrimaryButtonStyle must define IsEnabled=False border trigger referencing TraceStartDisabledBorderBrush.");
        TestAssert.True(
            HasTemplateTriggerDynamicSetter(template, UIElement.IsEnabledProperty, false, Control.ForegroundProperty, "TraceStartDisabledFgBrush"),
            "ToolbarPrimaryButtonStyle must define IsEnabled=False foreground trigger referencing TraceStartDisabledFgBrush.");
    }

    private static bool HasStyleDynamicSetter(Style style, DependencyProperty property, string expectedResourceKey)
    {
        foreach (SetterBase setterBase in style.Setters)
        {
            if (setterBase is Setter setter &&
                ReferenceEquals(setter.Property, property) &&
                setter.Value is DynamicResourceExtension dynamicResource &&
                string.Equals(dynamicResource.ResourceKey as string, expectedResourceKey, StringComparison.Ordinal))
            {
                return true;
            }
        }

        return false;
    }

    private static Brush? GetTemplateBorderBackground(Button button)
    {
        button.ApplyTemplate();
        var border = button.Template?.FindName("Bd", button) as Border
            ?? throw new Exception("Button '" + button.Name + "' must define template border 'Bd'.");
        return border.Background;
    }

    private static Brush? GetTemplateBorderBrush(Button button)
    {
        button.ApplyTemplate();
        var border = button.Template?.FindName("Bd", button) as Border
            ?? throw new Exception("Button '" + button.Name + "' must define template border 'Bd'.");
        return border.BorderBrush;
    }

    private static Path? FindVisualPathByResourceKey(DependencyObject root, string geometryKey)
    {
        object? expected = Application.Current.Resources[geometryKey];
        if (expected is null)
        {
            return null;
        }

        var paths = new List<Path>();
        CollectVisualDescendants(root, paths);
        foreach (Path path in paths)
        {
            if (ReferenceEquals(path.Data, expected))
            {
                return path;
            }
        }

        return null;
    }

    private static void AssertSharedTraceAccent(object? value, string context)
    {
        var expected = Application.Current.TryFindResource("TraceAccentBrush") as SolidColorBrush
            ?? throw new Exception(context + ": missing TraceAccentBrush.");
        var actual = value as SolidColorBrush
            ?? throw new Exception(context + " expected SolidColorBrush but got " + (value?.GetType().Name ?? "<null>") + ".");
        TestAssert.Equal(expected.Color, actual.Color);
    }

    private static void AssertBrushDistinct(object? firstValue, object? secondValue, string context)
    {
        var first = firstValue as SolidColorBrush
            ?? throw new Exception(context + ": first value must be SolidColorBrush.");
        var second = secondValue as SolidColorBrush
            ?? throw new Exception(context + ": second value must be SolidColorBrush.");
        TestAssert.True(first.Color != second.Color, context + ": expected distinct colors but both were " + first.Color + ".");
    }

    private static void AssertBrushHex(object? value, string expectedHex, string context)
    {
        var brush = value as SolidColorBrush
            ?? throw new Exception(context + " expected SolidColorBrush but got " + (value?.GetType().Name ?? "<null>") + ".");
        TestAssert.Equal((byte)0xFF, brush.Color.A);
        string actualHex = "#" + brush.Color.R.ToString("X2") + brush.Color.G.ToString("X2") + brush.Color.B.ToString("X2");
        TestAssert.True(
            string.Equals(expectedHex, actualHex, StringComparison.OrdinalIgnoreCase),
            context + ": expected " + expectedHex + " but got " + actualHex + ".");
    }

    private static void AssertMinimumContrast(object? foregroundValue, object? backgroundValue, double minRatio, string context)
    {
        var fg = foregroundValue as SolidColorBrush
            ?? throw new Exception(context + ": foreground must be SolidColorBrush.");
        var bg = backgroundValue as SolidColorBrush
            ?? throw new Exception(context + ": background must be SolidColorBrush.");
        double l1 = ComputeRelativeLuminance(fg.Color);
        double l2 = ComputeRelativeLuminance(bg.Color);
        double ratio = (Math.Max(l1, l2) + 0.05) / (Math.Min(l1, l2) + 0.05);
        TestAssert.True(
            ratio >= minRatio,
            context + ": expected contrast >= " + minRatio.ToString("F2") + ":1 but got " + ratio.ToString("F2") + ":1.");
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

    private static void CollectVisualDescendants<T>(DependencyObject root, List<T> results) where T : DependencyObject
    {
        int count = VisualTreeHelper.GetChildrenCount(root);
        for (int i = 0; i < count; i++)
        {
            DependencyObject child = VisualTreeHelper.GetChild(root, i);
            if (child is T match)
            {
                results.Add(match);
            }

            CollectVisualDescendants(child, results);
        }
    }
}

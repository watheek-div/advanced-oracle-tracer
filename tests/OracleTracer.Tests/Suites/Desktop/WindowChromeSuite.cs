using System;
using System.Collections.Generic;
using System.IO;
using System.Reflection;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Automation.Peers;
using System.Windows.Automation.Provider;
using System.Windows.Controls;
using System.Windows.Documents;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Shapes;
using System.Windows.Shell;
using System.Windows.Threading;
using OracleTracer.Connection;
using OracleTracer.Features.Toolbar;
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

internal static class WindowChromeSuite
{
    private const string ServerTracePath = "/u01/trace/inst1_ora_42.trc";
    private static readonly DatabaseIdentity TestIdentity = new("TESTDB", "INST1");
    private static readonly TracePathAccessPolicy MappedPolicy = new(
        allowDirectLocalAccess: false,
        mappings: new[] { TracePathMapping.Create("/u01/trace", @"Z:\trace") });

    public static void TestMainWindowChromeConfigurationAndTitleBarLayoutOnSta()
    {
        WpfStaHost.EnsureApplication();
        MainWindow? window = null;
        try
        {
            window = new MainWindow();
            WindowChrome? chrome = WindowChrome.GetWindowChrome(window);
            TestAssert.True(chrome is not null, "MainWindow must have a WindowChrome attached.");
            TestAssert.Equal(36.0, chrome!.CaptionHeight);
            TestAssert.Equal(new CornerRadius(0), chrome.CornerRadius);
            TestAssert.Equal(new Thickness(0, 0, 0, 1), chrome.GlassFrameThickness);
            TestAssert.Equal(NonClientFrameEdges.None, chrome.NonClientFrameEdges);
            TestAssert.Equal(new Thickness(WindowChromeBehavior.ResizableBorderThickness), chrome.ResizeBorderThickness);
            TestAssert.True(!chrome.UseAeroCaptionButtons, "Native Aero caption buttons must be disabled.");
            TestAssert.Equal(WindowStyle.SingleBorderWindow, window.WindowStyle);
            TestAssert.True(!window.AllowsTransparency, "AllowsTransparency must remain false for Snap, DPI, and rendering.");
            TestAssert.Equal(ResizeMode.CanResize, window.ResizeMode);
            TestAssert.True(WindowChromeBehavior.GetShowThemeToggle(window), "MainWindow must enable the title bar theme toggle button.");

            LayoutWindowTemplate(window, 1280, 760);

            Border outerBorder = RequireTemplatePart<Border>(window, "WindowOuterBorder");
            Border titleBar = RequireTemplatePart<Border>(window, "TitleBarBorder");
            Button systemMenuBtn = RequireTemplatePart<Button>(window, "PART_SystemMenuButton");
            Image appIconImage = RequireTemplatePart<Image>(window, "TitleBarAppIconImage");
            DockPanel titleHost = RequireTemplatePart<DockPanel>(window, "PART_TitleHost");
            TextBlock titleText = RequireTemplatePart<TextBlock>(window, "PART_TitleTextBlock");
            TextBlock versionText = RequireTemplatePart<TextBlock>(window, "PART_TitleVersionTextBlock");
            Button themeToggleBtn = RequireTemplatePart<Button>(window, "PART_ThemeToggleButton");
            System.Windows.Shapes.Path themeGlyph = RequireTemplatePart<System.Windows.Shapes.Path>(window, "ThemeToggleGlyphPath");
            Button minimizeBtn = RequireTemplatePart<Button>(window, "PART_MinimizeButton");
            Button maximizeRestoreBtn = RequireTemplatePart<Button>(window, "PART_MaximizeRestoreButton");
            Button closeBtn = RequireTemplatePart<Button>(window, "PART_CloseButton");
            System.Windows.Shapes.Path minGlyph = RequireTemplatePart<System.Windows.Shapes.Path>(window, "MinimizeGlyphPath");
            System.Windows.Shapes.Path closeGlyph = RequireTemplatePart<System.Windows.Shapes.Path>(window, "CloseGlyphPath");

            maximizeRestoreBtn.ApplyTemplate();
            var maxGlyph = maximizeRestoreBtn.Template?.FindName("GlyphPath", maximizeRestoreBtn) as System.Windows.Shapes.Path;
            TestAssert.True(maxGlyph is not null, "Maximize/Restore button must define a vector GlyphPath.");

            TestAssert.Equal(new Thickness(1), outerBorder.BorderThickness);
            TestAssert.True(outerBorder.Child is AdornerDecorator, "WindowOuterBorder must wrap title bar and content in an AdornerDecorator so caption focus visuals render.");
            AssertActualHeight(titleBar, 36.0, "TitleBarBorder");
            TestAssert.Equal("Advanced Oracle Tracer", window.Title);
            TestAssert.Equal("Advanced Oracle Tracer", titleText.Text);
            TestAssert.Equal("v1.0.0", WindowChromeBehavior.GetTitleVersionText(window));
            TestAssert.Equal("v1.0.0", versionText.Text);
            TestAssert.Equal(Visibility.Visible, versionText.Visibility);
            TestAssert.True(versionText.Text.IndexOf('+') < 0, "Title bar version must omit any commit/build suffix.");
            TestAssert.True(versionText.FontSize < titleText.FontSize, "Title bar version must use a smaller font size than the main title.");
            TestAssert.Equal(FontWeights.SemiBold, titleText.FontWeight);
            TestAssert.Equal(FontWeights.Normal, versionText.FontWeight);
            TestAssert.True(versionText.Background is null && versionText.Effect is null && !(versionText.Foreground is GradientBrush),
                "Title bar version must render as plain text without badges, glow, or gradients.");
            TestAssert.True(!WindowChrome.GetIsHitTestVisibleInChrome(titleHost), "Title host must stay caption hit-testable for native dragging, double-click, and system menu.");
            TestAssert.True(!WindowChrome.GetIsHitTestVisibleInChrome(titleText), "Title text must stay caption hit-testable for native dragging, double-click, and system menu.");
            TestAssert.True(!WindowChrome.GetIsHitTestVisibleInChrome(versionText), "Title version text must stay caption hit-testable for native dragging, double-click, and system menu.");
            AssertAppIconWiring(window, appIconImage, "MainWindow");
            AssertAppIconFit(titleBar, systemMenuBtn, appIconImage, titleText, "MainWindow");
            AssertTitleVersionFit(titleBar, titleText, versionText, themeToggleBtn, "MainWindow");
            double titleWidthAtDefault = titleText.ActualWidth;
            AssertDesktopAssemblyMetadata();
            TestAssert.True(window.Content is Grid, "MainWindow must keep its main workspace Grid content.");

            // Theme toggle button before window caption buttons (#56).
            TestAssert.Equal(Visibility.Visible, themeToggleBtn.Visibility);
            AssertActualWidth(themeToggleBtn, 36.0, "PART_ThemeToggleButton");
            TestAssert.True(WindowChrome.GetIsHitTestVisibleInChrome(themeToggleBtn), "Theme toggle button must be hit-testable in chrome.");
            TestAssert.True(themeToggleBtn.Focusable && themeToggleBtn.IsTabStop, "Theme toggle button must be keyboard focusable.");
            TestAssert.True(themeToggleBtn.FocusVisualStyle is not null, "Theme toggle button must define a visible FocusVisualStyle.");
            TestAssert.Equal("Switch to dark mode", themeToggleBtn.ToolTip as string);
            TestAssert.Equal("Switch to dark mode", AutomationProperties.GetName(themeToggleBtn));
            TestAssert.True(!string.IsNullOrWhiteSpace(AutomationProperties.GetHelpText(themeToggleBtn)), "Theme toggle button must define HelpText.");
            TestAssert.True(ReferenceEquals(themeGlyph.Data, Application.Current.Resources["IconMoon"]), "Light theme must show IconMoon on theme toggle button.");
            TestAssert.Equal(2, Grid.GetColumn(themeToggleBtn));

            // System menu icon button.
            TestAssert.True(WindowChrome.GetIsHitTestVisibleInChrome(systemMenuBtn), "System menu button must be hit-testable in chrome.");
            TestAssert.Equal("System menu", AutomationProperties.GetName(systemMenuBtn));
            TestAssert.Equal("System menu", systemMenuBtn.ToolTip as string);
            TestAssert.True(!systemMenuBtn.IsTabStop, "System menu icon button must not add an extra Tab stop.");
            TestAssert.True(ReferenceEquals(systemMenuBtn.Command, SystemCommands.ShowSystemMenuCommand), "System menu button must use SystemCommands.ShowSystemMenuCommand.");

            // Window caption buttons: vector glyphs, automation names, tooltips, keyboard focusability, and chrome hit-testing.
            AssertCaptionButton(minimizeBtn, "Minimize", SystemCommands.MinimizeWindowCommand);
            AssertCaptionButton(maximizeRestoreBtn, "Maximize", SystemCommands.MaximizeWindowCommand);
            AssertCaptionButton(closeBtn, "Close", SystemCommands.CloseWindowCommand);
            TestAssert.True(ReferenceEquals(minGlyph.Data, Application.Current.Resources["IconWindowMinimize"]), "Minimize button must use IconWindowMinimize geometry.");
            TestAssert.True(ReferenceEquals(maxGlyph!.Data, Application.Current.Resources["IconWindowMaximize"]), "Maximize button must use IconWindowMaximize geometry.");
            TestAssert.True(ReferenceEquals(closeGlyph.Data, Application.Current.Resources["IconWindowClose"]), "Close button must use IconWindowClose geometry.");

            // Verify minimum-size layout preserves full title bar branding while duplicate toolbar branding is removed (#55).
            LayoutWindowTemplate(window, 760, 460);
            AssertActualHeight(titleBar, 36.0, "TitleBarBorder at minimum window size");
            AssertActualWidth(themeToggleBtn, 36.0, "PART_ThemeToggleButton at minimum window size");
            AssertActualWidth(minimizeBtn, 46.0, "PART_MinimizeButton at minimum window size");
            AssertActualWidth(maximizeRestoreBtn, 46.0, "PART_MaximizeRestoreButton at minimum window size");
            AssertActualWidth(closeBtn, 46.0, "PART_CloseButton at minimum window size");
            TestAssert.True(titleText.ActualWidth > 0, "Title text must remain visible at minimum window width.");
            TestAssert.True(titleText.ActualWidth >= titleWidthAtDefault - 1.0, "Main title must fit without trimming at minimum window width.");
            TestAssert.Equal("Advanced Oracle Tracer", titleText.Text);
            TestAssert.Equal("v1.0.0", versionText.Text);
            TestAssert.Equal(Visibility.Visible, versionText.Visibility);
            AssertAppIconWiring(window, appIconImage, "MainWindow at minimum window size");
            AssertAppIconFit(titleBar, systemMenuBtn, appIconImage, titleText, "MainWindow at minimum window size");
            AssertTitleVersionFit(titleBar, titleText, versionText, themeToggleBtn, "MainWindow at minimum window size");

            ToolbarView? toolbar = FindLogicalDescendant<ToolbarView>(window);
            TestAssert.True(toolbar is not null, "MainWindow must keep ToolbarView.");
            TestAssert.True(!ContainsLogicalText(toolbar!, "Oracle Tracer"), "Duplicate Oracle Tracer name must be removed from ToolbarView for #55.");
            TestAssert.True(!ContainsLogicalText(toolbar!, "Advanced Oracle Tracer"), "Duplicate Advanced Oracle Tracer name must not appear in ToolbarView.");
            TestAssert.True(!ContainsLogicalText(toolbar!, "v1.0.0"), "App version must not be duplicated in ToolbarView.");
            TestAssert.True(!ContainsPathData(toolbar!, Application.Current.Resources["IconPulse"]), "Duplicate IconPulse icon must be removed from ToolbarView for #55.");
        }
        finally
        {
            window?.Close();
        }
    }

    public static void TestWindowChromeCommandsResizeModeAndStateTransitionsOnSta()
    {
        WpfStaHost.EnsureApplication();

        // Pure resize-mode and state command rules.
        TestAssert.True(WindowChromeBehavior.CanMinimize(ResizeMode.CanResize), "CanResize allows minimize.");
        TestAssert.True(WindowChromeBehavior.CanMinimize(ResizeMode.CanResizeWithGrip), "CanResizeWithGrip allows minimize.");
        TestAssert.True(WindowChromeBehavior.CanMinimize(ResizeMode.CanMinimize), "CanMinimize allows minimize.");
        TestAssert.True(!WindowChromeBehavior.CanMinimize(ResizeMode.NoResize), "NoResize disallows minimize.");

        TestAssert.True(WindowChromeBehavior.CanMaximize(ResizeMode.CanResize, WindowState.Normal), "Normal CanResize allows maximize.");
        TestAssert.True(!WindowChromeBehavior.CanMaximize(ResizeMode.CanResize, WindowState.Maximized), "Maximized CanResize disallows maximize.");
        TestAssert.True(WindowChromeBehavior.CanRestore(ResizeMode.CanResize, WindowState.Maximized), "Maximized CanResize allows restore.");
        TestAssert.True(!WindowChromeBehavior.CanRestore(ResizeMode.CanResize, WindowState.Normal), "Normal CanResize disallows restore.");
        TestAssert.True(!WindowChromeBehavior.CanMaximize(ResizeMode.CanMinimize, WindowState.Normal), "CanMinimize disallows maximize.");
        TestAssert.True(!WindowChromeBehavior.CanRestore(ResizeMode.CanMinimize, WindowState.Maximized), "CanMinimize disallows restore.");
        TestAssert.True(!WindowChromeBehavior.CanMaximize(ResizeMode.NoResize, WindowState.Normal), "NoResize disallows maximize.");
        TestAssert.True(!WindowChromeBehavior.CanRestore(ResizeMode.NoResize, WindowState.Maximized), "NoResize disallows restore.");

        // Work-area, taskbar offset, negative multi-monitor coordinates, DPI scaling, and max-track tests.
        var initial = new WindowChromeBehavior.NativeMinMaxInfo
        {
            MinTrackSize = new WindowChromeBehavior.NativePoint { X = 120, Y = 80 },
            MaxTrackSize = new WindowChromeBehavior.NativePoint { X = 4096, Y = 4096 }
        };

        // Primary 1920x1080 with 40px bottom taskbar at 100% DPI.
        WindowChromeBehavior.NativeMinMaxInfo primary = WindowChromeBehavior.ComputeMinMaxInfo(
            new WindowChromeBehavior.NativeRect { Left = 0, Top = 0, Right = 1920, Bottom = 1080 },
            new WindowChromeBehavior.NativeRect { Left = 0, Top = 0, Right = 1920, Bottom = 1040 },
            minWidthDip: 760,
            minHeightDip: 460,
            maxWidthDip: double.PositiveInfinity,
            maxHeightDip: double.PositiveInfinity,
            dpiScaleX: 1.0,
            dpiScaleY: 1.0,
            initial);
        TestAssert.Equal(0, primary.MaxPosition.X);
        TestAssert.Equal(0, primary.MaxPosition.Y);
        TestAssert.Equal(1920, primary.MaxSize.X);
        TestAssert.Equal(1040, primary.MaxSize.Y);
        TestAssert.Equal(760, primary.MinTrackSize.X);
        TestAssert.Equal(460, primary.MinTrackSize.Y);
        TestAssert.Equal(4096, primary.MaxTrackSize.X);

        // Secondary monitor to the left with top/left taskbar at 150% DPI.
        WindowChromeBehavior.NativeMinMaxInfo secondaryHighDpi = WindowChromeBehavior.ComputeMinMaxInfo(
            new WindowChromeBehavior.NativeRect { Left = -1920, Top = 0, Right = 0, Bottom = 1200 },
            new WindowChromeBehavior.NativeRect { Left = -1860, Top = 48, Right = 0, Bottom = 1200 },
            minWidthDip: 760,
            minHeightDip: 460,
            maxWidthDip: 1600,
            maxHeightDip: 1000,
            dpiScaleX: 1.5,
            dpiScaleY: 1.5,
            initial);
        TestAssert.Equal(60, secondaryHighDpi.MaxPosition.X);
        TestAssert.Equal(48, secondaryHighDpi.MaxPosition.Y);
        TestAssert.Equal(1860, secondaryHighDpi.MaxSize.X);
        TestAssert.Equal(1152, secondaryHighDpi.MaxSize.Y);
        TestAssert.Equal(1140, secondaryHighDpi.MinTrackSize.X);
        TestAssert.Equal(690, secondaryHighDpi.MinTrackSize.Y);
        TestAssert.Equal(2400, secondaryHighDpi.MaxTrackSize.X);
        TestAssert.Equal(1500, secondaryHighDpi.MaxTrackSize.Y);

        // Scaling back down from 150% to 100% DPI lowers min track size properly.
        WindowChromeBehavior.NativeMinMaxInfo scaledDown = WindowChromeBehavior.ComputeMinMaxInfo(
            new WindowChromeBehavior.NativeRect { Left = 0, Top = 0, Right = 1920, Bottom = 1080 },
            new WindowChromeBehavior.NativeRect { Left = 0, Top = 0, Right = 1920, Bottom = 1040 },
            minWidthDip: 760,
            minHeightDip: 460,
            maxWidthDip: double.PositiveInfinity,
            maxHeightDip: double.PositiveInfinity,
            dpiScaleX: 1.0,
            dpiScaleY: 1.0,
            initial);
        TestAssert.Equal(760, scaledDown.MinTrackSize.X);
        TestAssert.Equal(460, scaledDown.MinTrackSize.Y);

        // Empty work area leaves current MINMAXINFO unchanged.
        WindowChromeBehavior.NativeMinMaxInfo unchanged = WindowChromeBehavior.ComputeMinMaxInfo(
            new WindowChromeBehavior.NativeRect { Left = 0, Top = 0, Right = 0, Bottom = 0 },
            new WindowChromeBehavior.NativeRect { Left = 0, Top = 0, Right = 0, Bottom = 0 },
            760, 460, double.PositiveInfinity, double.PositiveInfinity, 1.0, 1.0, initial);
        TestAssert.Equal(120, unchanged.MinTrackSize.X);
        TestAssert.Equal(80, unchanged.MinTrackSize.Y);

        MainWindow? window = null;
        try
        {
            window = new MainWindow();
            WindowChrome chrome = WindowChrome.GetWindowChrome(window)
                ?? throw new Exception("MainWindow must have a WindowChrome.");
            TestAssert.Equal(5, window.CommandBindings.Count);

            LayoutWindowTemplate(window, 1280, 760);

            Border outerBorder = RequireTemplatePart<Border>(window, "WindowOuterBorder");
            Button maxRestoreBtn = RequireTemplatePart<Button>(window, "PART_MaximizeRestoreButton");
            maxRestoreBtn.ApplyTemplate();
            var glyphPath = maxRestoreBtn.Template?.FindName("GlyphPath", maxRestoreBtn) as System.Windows.Shapes.Path
                ?? throw new Exception("Maximize/Restore glyph path missing.");

            // Normal state.
            TestAssert.True(CanExecuteCommand(SystemCommands.MinimizeWindowCommand, window), "Minimize command must be enabled on MainWindow.");
            TestAssert.True(CanExecuteCommand(SystemCommands.MaximizeWindowCommand, window), "Maximize command must be enabled in Normal state.");
            TestAssert.True(!CanExecuteCommand(SystemCommands.RestoreWindowCommand, window), "Restore command must be disabled in Normal state.");
            TestAssert.True(CanExecuteCommand(SystemCommands.CloseWindowCommand, window), "Close command must be enabled.");
            TestAssert.True(CanExecuteCommand(SystemCommands.ShowSystemMenuCommand, window), "ShowSystemMenu command must be enabled.");
            TestAssert.Equal("Maximize", maxRestoreBtn.ToolTip as string);
            TestAssert.Equal("Maximize", AutomationProperties.GetName(maxRestoreBtn));
            TestAssert.True(ReferenceEquals(maxRestoreBtn.Command, SystemCommands.MaximizeWindowCommand), "Normal state must bind MaximizeWindowCommand.");
            TestAssert.True(ReferenceEquals(glyphPath.Data, Application.Current.Resources["IconWindowMaximize"]), "Normal state must show Maximize glyph.");

            // Transition to Maximized state.
            window.WindowState = WindowState.Maximized;
            LayoutWindowTemplate(window, 1280, 760);
            TestAssert.Equal(new Thickness(0), outerBorder.BorderThickness);
            TestAssert.Equal(new Thickness(0), chrome.ResizeBorderThickness);
            TestAssert.True(!CanExecuteCommand(SystemCommands.MaximizeWindowCommand, window), "Maximize command must be disabled in Maximized state.");
            TestAssert.True(CanExecuteCommand(SystemCommands.RestoreWindowCommand, window), "Restore command must be enabled in Maximized state.");
            TestAssert.Equal("Restore", maxRestoreBtn.ToolTip as string);
            TestAssert.Equal("Restore", AutomationProperties.GetName(maxRestoreBtn));
            TestAssert.True(ReferenceEquals(maxRestoreBtn.Command, SystemCommands.RestoreWindowCommand), "Maximized state must bind RestoreWindowCommand.");
            TestAssert.True(ReferenceEquals(glyphPath.Data, Application.Current.Resources["IconWindowRestore"]), "Maximized state must show Restore glyph.");

            // Transition back to Normal state.
            window.WindowState = WindowState.Normal;
            LayoutWindowTemplate(window, 1280, 760);
            TestAssert.Equal(new Thickness(1), outerBorder.BorderThickness);
            TestAssert.Equal(new Thickness(WindowChromeBehavior.ResizableBorderThickness), chrome.ResizeBorderThickness);
            TestAssert.Equal("Maximize", maxRestoreBtn.ToolTip as string);
            TestAssert.Equal("Maximize", AutomationProperties.GetName(maxRestoreBtn));
            TestAssert.True(ReferenceEquals(maxRestoreBtn.Command, SystemCommands.MaximizeWindowCommand), "Restored Normal state must bind MaximizeWindowCommand.");
            TestAssert.True(ReferenceEquals(glyphPath.Data, Application.Current.Resources["IconWindowMaximize"]), "Restored Normal state must show Maximize glyph.");

            // Closing detaches command bindings cleanly.
            window.Close();
            TestAssert.Equal(0, window.CommandBindings.Count);
            window = null;
        }
        finally
        {
            window?.Close();
        }
    }

    public static void TestMainWindowCloseCommandPreservesCloseCleanupAndConfirmationOnSta()
    {
        WpfStaHost.EnsureApplication();
        SynchronizationContext? previous = SynchronizationContext.Current;
        SynchronizationContext.SetSynchronizationContext(
            new DispatcherSynchronizationContext(Dispatcher.CurrentDispatcher));
        try
        {
            // Case 1: Idle MainWindow closes cleanly via custom Close button -> SystemCommands.CloseWindow -> WM_CLOSE -> OnClosing.
            var idleWindow = new MainWindow();
            bool idleClosed = false;
            idleWindow.Closed += (_, _) => idleClosed = true;
            try
            {
                new WindowInteropHelper(idleWindow).EnsureHandle();
                LayoutWindowTemplate(idleWindow, 1024, 640);
                Button closeBtn = RequireTemplatePart<Button>(idleWindow, "PART_CloseButton");
                TestAssert.True(closeBtn.IsEnabled, "Close button must be enabled.");

                InvokeButton(closeBtn);
                PumpUntil(() => idleClosed, 2000, "Custom Close button must close idle MainWindow via WM_CLOSE.");
            }
            finally
            {
                if (!idleClosed)
                {
                    idleWindow.Close();
                }
            }

            // Case 2: Active trace whose stop fails keeps MainWindow open once and closes on second click without re-calling disable.
            var probe = new FakeTraceFileProbe((_, _) => TraceFileProbeResult.Accessible(32));
            var source = new FakeTraceFileSource();
            source.SetOpenHandler((_, _) =>
                TraceFileOpenResult.Opened(source.CreateHandle(new byte[32], new TraceFileIdentity(1, 901))));
            bool enabled = false;
            var conn = new FakeOracleConnection(
                TestIdentity,
                _ => Task.FromResult<IReadOnlyList<OracleSessionInfo>>(new[]
                {
                    new OracleSessionInfo(42, 1001, "APP_USER", "ws-1", "app.exe", "ACTIVE", "sql42", enabled ? "ENABLED" : "DISABLED", ServerTracePath, "DEDICATED")
                }),
                (_, _) => Task.FromResult(new SessionServerSnapshot(
                    TestIdentity,
                    new[]
                    {
                        new OracleSessionStateRow(42, 1001, "USER", "DEDICATED", "APP_USER", "ws-1", "app.exe", "ACTIVE", "sql42", enabled ? "ENABLED" : "DISABLED", ServerTracePath)
                    })),
                (_, _, _, _, _) => { enabled = true; return Task.CompletedTask; },
                (_, _, _) => Task.FromException(new IOException("synthetic close disable failure")));

            using var vm = new MainViewModel(
                new FakeOracleConnector((_, _) => Task.FromResult<IOracleDatabaseConnection>(conn)),
                probe,
                source,
                traceCloseCleanupTimeout: TimeSpan.FromSeconds(1));
            var tracedWindow = new MainWindow(vm);
            bool tracedClosed = false;
            tracedWindow.Closed += (_, _) => tracedClosed = true;
            TextBlock notice = WpfStaHost.RequireControl<TextBlock>(tracedWindow, "NoticeTextBlock");

            try
            {
                new WindowInteropHelper(tracedWindow).EnsureHandle();
                LayoutWindowTemplate(tracedWindow, 1024, 640);
                Button closeBtn = RequireTemplatePart<Button>(tracedWindow, "PART_CloseButton");

                WaitOnDispatcher(vm.ConnectAsync(SyntheticConnectionData.CreateSettings(), TimeSpan.FromSeconds(2)));
                WaitOnDispatcher(vm.ApplyTracePathPolicyAsync(MappedPolicy));
                WaitOnDispatcher(vm.LastRefreshTask);
                vm.SessionsPanel.SelectedSession = vm.Sessions[0];
                WaitOnDispatcher(vm.StartTraceAsync());

                InvokeButton(closeBtn);
                PumpUntil(
                    () => vm.TraceController.Phase == TraceControlPhase.Unconfirmed &&
                          notice.Text.IndexOf("could not be confirmed", StringComparison.OrdinalIgnoreCase) >= 0,
                    3000,
                    "Custom Close button must run live trace close cleanup and show unconfirmed notice.");
                TestAssert.True(!tracedClosed, "MainWindow must stay open once after failed trace cleanup.");
                TestAssert.Equal(1, conn.DisableCallCount);

                InvokeButton(closeBtn);
                PumpUntil(() => tracedClosed, 2000, "Second custom Close button click must close acknowledged unconfirmed attempt.");
                TestAssert.Equal(1, conn.DisableCallCount);
            }
            finally
            {
                if (!tracedClosed)
                {
                    tracedWindow.Close();
                }
            }
        }
        finally
        {
            SynchronizationContext.SetSynchronizationContext(previous);
        }
    }

    public static void TestSecondaryDialogsChromeControlsModalBehaviorAndKeysOnSta()
    {
        WpfStaHost.EnsureApplication();
        MainWindow? mainWindow = null;
        ConnectDialog? connectDialog = null;
        TraceOptionsDialog? optionsDialog = null;
        TracePathMappingDialog? mappingDialog = null;

        try
        {
            mainWindow = new MainWindow();
            connectDialog = new ConnectDialog();
            optionsDialog = new TraceOptionsDialog(new TraceOptions());
            mappingDialog = new TracePathMappingDialog(Array.Empty<TracePathMapping>());

            WindowChrome mainChrome = WindowChrome.GetWindowChrome(mainWindow)
                ?? throw new Exception("MainWindow must have a WindowChrome.");
            var seenChromes = new List<WindowChrome> { mainChrome };

            VerifyDialogChrome(connectDialog, "Connect to Oracle", seenChromes, 430);
            VerifyDialogChrome(optionsDialog, "Trace options", seenChromes, 410);
            VerifyDialogChrome(mappingDialog, "Trace path mappings", seenChromes, 560);
        }
        finally
        {
            mappingDialog?.Close();
            optionsDialog?.Close();
            connectDialog?.Close();
            mainWindow?.Close();
        }
    }

    public static void TestChromeThemeParityLightAndDarkAndHoverStatesOnSta()
    {
        WpfStaHost.EnsureApplication();

        var light = new ResourceDictionary { Source = ThemeManager.GetThemeUri(AppTheme.Light) };
        var dark = new ResourceDictionary { Source = ThemeManager.GetThemeUri(AppTheme.Dark) };
        string[] requiredKeys =
        {
            "TitleBarBgBrush",
            "TitleBarFgBrush",
            "TitleBarInactiveFgBrush",
            "TitleBarBorderBrush",
            "TitleBarWindowBorderBrush",
            "TitleBarAccentBrush",
            "TitleBarButtonFgBrush",
            "TitleBarButtonInactiveFgBrush",
            "TitleBarButtonHoverBgBrush",
            "TitleBarButtonPressedBgBrush",
            "TitleBarCloseHoverBgBrush",
            "TitleBarClosePressedBgBrush",
            "TitleBarCloseHoverFgBrush"
        };

        foreach (string key in requiredKeys)
        {
            TestAssert.True(light.Contains(key) && light[key] is SolidColorBrush, "Light theme must define solid brush '" + key + "'.");
            TestAssert.True(dark.Contains(key) && dark[key] is SolidColorBrush, "Dark theme must define solid brush '" + key + "'.");
        }

        AssertBrushHex(light["TitleBarBgBrush"], "#FFFFFF", "Light TitleBarBgBrush");
        AssertBrushHex(dark["TitleBarBgBrush"], "#1E293B", "Dark TitleBarBgBrush");
        AssertBrushHex(light["TitleBarFgBrush"], "#182D44", "Light TitleBarFgBrush");
        AssertBrushHex(dark["TitleBarFgBrush"], "#E2E8F0", "Dark TitleBarFgBrush");
        AssertBrushHex(light["TitleBarButtonFgBrush"], "#182D44", "Light TitleBarButtonFgBrush");
        AssertBrushHex(dark["TitleBarButtonFgBrush"], "#E2E8F0", "Dark TitleBarButtonFgBrush");
        AssertBrushHex(light["TitleBarCloseHoverBgBrush"], "#C42B1C", "Light TitleBarCloseHoverBgBrush");
        AssertBrushHex(dark["TitleBarCloseHoverBgBrush"], "#C42B1C", "Dark TitleBarCloseHoverBgBrush");
        AssertBrushHex(light["TitleBarCloseHoverFgBrush"], "#FFFFFF", "Light TitleBarCloseHoverFgBrush");
        AssertBrushHex(dark["TitleBarCloseHoverFgBrush"], "#FFFFFF", "Dark TitleBarCloseHoverFgBrush");
        AssertSubduedReadableVersionBrush(light, "Light");
        AssertSubduedReadableVersionBrush(dark, "Dark");

        // Verify shared style triggers for hover, pressed, red close hover, and inactive state.
        var captionStyle = Application.Current.Resources["TitleBarCaptionButtonStyle"] as Style
            ?? throw new Exception("Missing TitleBarCaptionButtonStyle.");
        TestAssert.True(HasTriggerSetter(captionStyle, UIElement.IsMouseOverProperty, true, Control.BackgroundProperty, "TitleBarButtonHoverBgBrush"),
            "Caption buttons must define hover background trigger.");
        TestAssert.True(HasTriggerSetter(captionStyle, System.Windows.Controls.Primitives.ButtonBase.IsPressedProperty, true, Control.BackgroundProperty, "TitleBarButtonPressedBgBrush"),
            "Caption buttons must define pressed background trigger.");
        TestAssert.True(HasDataTriggerSetter(captionStyle, false, Control.ForegroundProperty, "TitleBarButtonInactiveFgBrush"),
            "Caption buttons must dim foreground when window is inactive.");

        var closeStyle = Application.Current.Resources["TitleBarCloseButtonStyle"] as Style
            ?? throw new Exception("Missing TitleBarCloseButtonStyle.");
        TestAssert.True(HasTriggerSetter(closeStyle, UIElement.IsMouseOverProperty, true, Control.BackgroundProperty, "TitleBarCloseHoverBgBrush"),
            "Close button must define red hover background trigger.");
        TestAssert.True(HasTriggerSetter(closeStyle, UIElement.IsMouseOverProperty, true, Control.ForegroundProperty, "TitleBarCloseHoverFgBrush"),
            "Close button must define white hover foreground trigger.");
        TestAssert.True(HasTriggerSetter(closeStyle, System.Windows.Controls.Primitives.ButtonBase.IsPressedProperty, true, Control.BackgroundProperty, "TitleBarClosePressedBgBrush"),
            "Close button must define pressed background trigger.");

        MainWindow? mainWindow = null;
        ConnectDialog? connectDialog = null;
        TraceOptionsDialog? optionsDialog = null;
        TracePathMappingDialog? mappingDialog = null;

        try
        {
            ThemeManager.Apply(AppTheme.Light);
            mainWindow = new MainWindow();
            connectDialog = new ConnectDialog();
            optionsDialog = new TraceOptionsDialog(new TraceOptions());
            mappingDialog = new TracePathMappingDialog(Array.Empty<TracePathMapping>());

            Window[] allWindows = { mainWindow, connectDialog, optionsDialog, mappingDialog };
            foreach (Window w in allWindows)
            {
                LayoutWindowTemplate(w, w is MainWindow ? 1280 : w.Width, 640);
                AssertTitleBarNoBadgesOrGradients(RequireTemplatePart<Border>(w, "TitleBarBorder"));
            }

            // Unshown windows have IsActive == false, so title and caption foregrounds resolve to inactive theme brushes.
            AssertWindowChromeColors(mainWindow, "#FFFFFF", "#DCE3EC", "#C8D3E1", "#63768B", "#0E8F6F", "Light MainWindow");
            AssertWindowChromeColors(connectDialog, "#FFFFFF", "#DCE3EC", "#C8D3E1", "#63768B", "#0E8F6F", "Light ConnectDialog");
            AssertWindowChromeColors(optionsDialog, "#FFFFFF", "#DCE3EC", "#C8D3E1", "#63768B", "#0E8F6F", "Light TraceOptionsDialog");
            AssertWindowChromeColors(mappingDialog, "#FFFFFF", "#DCE3EC", "#C8D3E1", "#63768B", "#0E8F6F", "Light TracePathMappingDialog");

            ThemeManager.Apply(AppTheme.Dark);
            foreach (Window w in allWindows)
            {
                LayoutWindowTemplate(w, w is MainWindow ? 1280 : w.Width, 640);
            }

            AssertWindowChromeColors(mainWindow, "#1E293B", "#334155", "#334155", "#94A3B8", "#4DE0BB", "Dark MainWindow");
            AssertWindowChromeColors(connectDialog, "#1E293B", "#334155", "#334155", "#94A3B8", "#4DE0BB", "Dark ConnectDialog");
            AssertWindowChromeColors(optionsDialog, "#1E293B", "#334155", "#334155", "#94A3B8", "#4DE0BB", "Dark TraceOptionsDialog");
            AssertWindowChromeColors(mappingDialog, "#1E293B", "#334155", "#334155", "#94A3B8", "#4DE0BB", "Dark TracePathMappingDialog");

            ThemeManager.Apply(AppTheme.Light);
            foreach (Window w in allWindows)
            {
                LayoutWindowTemplate(w, w is MainWindow ? 1280 : w.Width, 640);
            }

            AssertWindowChromeColors(mainWindow, "#FFFFFF", "#DCE3EC", "#C8D3E1", "#63768B", "#0E8F6F", "Restored Light MainWindow");
        }
        finally
        {
            mappingDialog?.Close();
            optionsDialog?.Close();
            connectDialog?.Close();
            mainWindow?.Close();
            ThemeManager.Apply(AppTheme.Light);
        }
    }

    private static void VerifyDialogChrome(
        Window dialog,
        string expectedTitle,
        List<WindowChrome> seenChromes,
        double width)
    {
        WindowChrome chrome = WindowChrome.GetWindowChrome(dialog)
            ?? throw new Exception(expectedTitle + " must have a WindowChrome.");
        foreach (WindowChrome prior in seenChromes)
        {
            TestAssert.True(!ReferenceEquals(prior, chrome), expectedTitle + " must not share a WindowChrome instance with another window.");
        }

        seenChromes.Add(chrome);
        TestAssert.Equal(36.0, chrome.CaptionHeight);
        TestAssert.Equal(new CornerRadius(0), chrome.CornerRadius);
        TestAssert.Equal(new Thickness(0, 0, 0, 1), chrome.GlassFrameThickness);
        TestAssert.Equal(new Thickness(0), chrome.ResizeBorderThickness);
        TestAssert.True(!chrome.UseAeroCaptionButtons, expectedTitle + " must disable Aero caption buttons.");
        TestAssert.Equal(ResizeMode.NoResize, dialog.ResizeMode);
        TestAssert.True(!dialog.ShowInTaskbar, expectedTitle + " must keep ShowInTaskbar=false.");
        TestAssert.Equal(SizeToContent.Height, dialog.SizeToContent);
        TestAssert.Equal(WindowStartupLocation.CenterOwner, dialog.WindowStartupLocation);
        TestAssert.Equal(expectedTitle, dialog.Title);
        TestAssert.True(expectedTitle.IndexOf("v1.0.0", StringComparison.OrdinalIgnoreCase) < 0, expectedTitle + " must not include app version.");
        TestAssert.Equal(string.Empty, WindowChromeBehavior.GetTitleVersionText(dialog));
        TestAssert.True(!WindowChromeBehavior.GetShowThemeToggle(dialog), expectedTitle + " must not show MainWindow's theme toggle button.");

        LayoutWindowTemplate(dialog, width, double.PositiveInfinity);

        Border titleBar = RequireTemplatePart<Border>(dialog, "TitleBarBorder");
        Button systemMenuBtn = RequireTemplatePart<Button>(dialog, "PART_SystemMenuButton");
        TextBlock titleText = RequireTemplatePart<TextBlock>(dialog, "PART_TitleTextBlock");
        TextBlock versionText = RequireTemplatePart<TextBlock>(dialog, "PART_TitleVersionTextBlock");
        Image appIconImage = RequireTemplatePart<Image>(dialog, "TitleBarAppIconImage");
        Button themeToggleBtn = RequireTemplatePart<Button>(dialog, "PART_ThemeToggleButton");
        Button minimizeBtn = RequireTemplatePart<Button>(dialog, "PART_MinimizeButton");
        Button maximizeRestoreBtn = RequireTemplatePart<Button>(dialog, "PART_MaximizeRestoreButton");
        Button closeBtn = RequireTemplatePart<Button>(dialog, "PART_CloseButton");

        AssertActualHeight(titleBar, 36.0, expectedTitle + " TitleBarBorder");
        TestAssert.Equal(expectedTitle, titleText.Text);
        TestAssert.Equal(string.Empty, versionText.Text);
        TestAssert.Equal(Visibility.Collapsed, versionText.Visibility);
        TestAssert.Equal(0.0, versionText.ActualWidth);
        TestAssert.True(!WindowChrome.GetIsHitTestVisibleInChrome(versionText), expectedTitle + " version slot must remain caption hit-testable.");
        AssertAppIconWiring(dialog, appIconImage, expectedTitle);
        AssertAppIconFit(titleBar, systemMenuBtn, appIconImage, titleText, expectedTitle);
        TestAssert.Equal(Visibility.Collapsed, themeToggleBtn.Visibility);
        TestAssert.Equal(Visibility.Collapsed, minimizeBtn.Visibility);
        TestAssert.Equal(Visibility.Collapsed, maximizeRestoreBtn.Visibility);
        TestAssert.Equal(Visibility.Visible, closeBtn.Visibility);
        AssertCaptionButton(closeBtn, "Close", SystemCommands.CloseWindowCommand);

        TestAssert.True(!CanExecuteCommand(SystemCommands.MinimizeWindowCommand, dialog), expectedTitle + " must reject Minimize.");
        TestAssert.True(!CanExecuteCommand(SystemCommands.MaximizeWindowCommand, dialog), expectedTitle + " must reject Maximize.");
        TestAssert.True(!CanExecuteCommand(SystemCommands.RestoreWindowCommand, dialog), expectedTitle + " must reject Restore.");
        TestAssert.True(CanExecuteCommand(SystemCommands.CloseWindowCommand, dialog), expectedTitle + " must allow Close.");

        var buttons = new List<Button>();
        if (dialog.Content is DependencyObject contentRoot)
        {
            CollectLogicalDescendants(contentRoot, buttons);
        }

        int cancelCount = 0;
        int defaultCount = 0;
        foreach (Button btn in buttons)
        {
            if (btn.IsCancel)
            {
                cancelCount++;
            }

            if (btn.IsDefault)
            {
                defaultCount++;
            }
        }

        TestAssert.Equal(1, cancelCount);
        TestAssert.Equal(1, defaultCount);

        bool closed = false;
        dialog.Closed += (_, _) => closed = true;
        new WindowInteropHelper(dialog).EnsureHandle();
        LayoutWindowTemplate(dialog, width, double.PositiveInfinity);
        InvokeButton(closeBtn);
        PumpUntil(() => closed, 2000, expectedTitle + " must close via custom Close button.");
    }

    private static void AssertActualWidth(FrameworkElement element, double expectedDip, string context)
    {
        TestAssert.Equal(expectedDip, element.Width);
        AssertRoundedActualDimension(expectedDip, element.ActualWidth, VisualTreeHelper.GetDpi(element).DpiScaleX, "X", context);
    }

    private static void AssertActualHeight(FrameworkElement element, double expectedDip, string context)
    {
        TestAssert.Equal(expectedDip, element.Height);
        AssertRoundedActualDimension(expectedDip, element.ActualHeight, VisualTreeHelper.GetDpi(element).DpiScaleY, "Y", context);
    }

    private static void AssertRoundedActualDimension(
        double expectedDip,
        double actualDip,
        double dpiScale,
        string axis,
        string context)
    {
        TestAssert.True(
            dpiScale > 0 && !double.IsNaN(dpiScale) && !double.IsInfinity(dpiScale),
            context + ": expected positive finite DPI scale on " + axis + " axis but got " + dpiScale + ".");
        double toleranceDip = 1.0 / dpiScale;
        TestAssert.True(
            Math.Abs(actualDip - expectedDip) <= toleranceDip,
            context + ": expected " + expectedDip + " DIPs within 1 px (" + toleranceDip + " DIPs at " + dpiScale + "x " + axis + ") but got " + actualDip + " DIPs.");
    }

    private static void AssertCaptionButton(Button button, string expectedName, RoutedCommand expectedCommand)
    {
        TestAssert.True(WindowChrome.GetIsHitTestVisibleInChrome(button), expectedName + " button must be hit-testable in chrome.");
        TestAssert.Equal(expectedName, AutomationProperties.GetName(button));
        TestAssert.Equal(expectedName, button.ToolTip as string);
        TestAssert.True(button.Focusable && button.IsTabStop, expectedName + " button must be keyboard focusable.");
        TestAssert.True(button.FocusVisualStyle is not null, expectedName + " button must define a visible FocusVisualStyle.");
        TestAssert.True(ReferenceEquals(button.Command, expectedCommand), expectedName + " button must bind expected SystemCommand.");
    }

    private static void AssertWindowChromeColors(
        Window window,
        string expectedBg,
        string expectedDivider,
        string expectedOuterBorder,
        string expectedFg,
        string expectedAccent,
        string context)
    {
        Border outerBorder = RequireTemplatePart<Border>(window, "WindowOuterBorder");
        Border titleBar = RequireTemplatePart<Border>(window, "TitleBarBorder");
        TextBlock titleText = RequireTemplatePart<TextBlock>(window, "PART_TitleTextBlock");
        TextBlock versionText = RequireTemplatePart<TextBlock>(window, "PART_TitleVersionTextBlock");
        Image appIconImage = RequireTemplatePart<Image>(window, "TitleBarAppIconImage");
        Button closeBtn = RequireTemplatePart<Button>(window, "PART_CloseButton");

        AssertBrushHex(titleBar.Background, expectedBg, context + " TitleBar.Background");
        AssertBrushHex(titleBar.BorderBrush, expectedDivider, context + " TitleBar.BorderBrush");
        AssertBrushHex(outerBorder.BorderBrush, expectedOuterBorder, context + " WindowOuterBorder.BorderBrush");
        AssertBrushHex(titleText.Foreground, expectedFg, context + " Title.Foreground");
        AssertBrushHex(versionText.Foreground, expectedFg, context + " TitleVersion.Foreground");
        AssertMinimumContrast(versionText.Foreground, titleBar.Background, 4.5, context + " TitleVersion contrast");
        TestAssert.Equal(window is MainWindow ? Visibility.Visible : Visibility.Collapsed, versionText.Visibility);
        AssertAppIconSource(window, appIconImage, context);
        AssertBrushHex(Application.Current.TryFindResource("TitleBarAccentBrush"), expectedAccent, context + " TitleBarAccentBrush");
        AssertBrushHex(closeBtn.Foreground, expectedFg, context + " CloseButton.Foreground");
    }

    private static void AssertAppIconWiring(Window window, Image appIconImage, string context)
    {
        TestAssert.True(window.Icon is BitmapFrame, context + ": Window.Icon must be a decoded BitmapFrame from AppIcon.ico.");
        var iconFrame = (BitmapFrame)window.Icon!;
        var decoder = iconFrame.Decoder as IconBitmapDecoder
            ?? throw new Exception(context + ": Window.Icon must decode via IconBitmapDecoder.");

        int[] expectedSizes = { 16, 20, 24, 32, 40, 48, 64, 128, 256 };
        TestAssert.Equal(expectedSizes.Length, decoder.Frames.Count);
        var seenSizes = new HashSet<int>();
        for (int i = 0; i < decoder.Frames.Count; i++)
        {
            BitmapFrame frame = decoder.Frames[i];
            TestAssert.Equal(frame.PixelWidth, frame.PixelHeight);
            TestAssert.True(seenSizes.Add(frame.PixelWidth), context + ": Duplicate ICO frame size " + frame.PixelWidth + ".");
            TestAssert.Equal(32, frame.Format.BitsPerPixel);
            byte[] corner = new byte[4];
            frame.CopyPixels(new Int32Rect(0, 0, 1, 1), corner, 4, 0);
            TestAssert.Equal((byte)0, corner[3]);
            if (frame.PixelWidth >= 16 && frame.PixelWidth <= 64)
            {
                AssertSmallIconAlphaFootprint(frame, context);
            }
        }

        foreach (int size in expectedSizes)
        {
            TestAssert.True(seenSizes.Contains(size), context + ": AppIcon.ico is missing " + size + "x" + size + " frame.");
        }

        AssertAppIconSource(window, appIconImage, context);
        TestAssert.Equal(32.0, appIconImage.Width);
        TestAssert.Equal(32.0, appIconImage.Height);
        TestAssert.Equal(Stretch.Uniform, appIconImage.Stretch);
        TestAssert.Equal(HorizontalAlignment.Center, appIconImage.HorizontalAlignment);
        TestAssert.Equal(VerticalAlignment.Center, appIconImage.VerticalAlignment);
        TestAssert.Equal(BitmapScalingMode.HighQuality, RenderOptions.GetBitmapScalingMode(appIconImage));
        TestAssert.True(appIconImage.Effect is null, context + ": Title bar icon must not apply glow or shadow effects.");
    }

    private static void AssertSmallIconAlphaFootprint(BitmapFrame frame, string context)
    {
        int size = frame.PixelWidth;
        int stride = size * 4;
        byte[] pixels = new byte[stride * size];
        frame.CopyPixels(pixels, stride, 0);

        int last = size - 1;
        TestAssert.Equal((byte)0, pixels[3]);
        TestAssert.Equal((byte)0, pixels[(last * 4) + 3]);
        TestAssert.Equal((byte)0, pixels[(last * stride) + 3]);
        TestAssert.Equal((byte)0, pixels[(last * stride) + (last * 4) + 3]);

        const byte visibleAlphaThreshold = 16;
        int minX = size;
        int minY = size;
        int maxX = -1;
        int maxY = -1;
        for (int y = 0; y < size; y++)
        {
            int rowOffset = y * stride;
            for (int x = 0; x < size; x++)
            {
                if (pixels[rowOffset + (x * 4) + 3] > visibleAlphaThreshold)
                {
                    if (x < minX) minX = x;
                    if (x > maxX) maxX = x;
                    if (y < minY) minY = y;
                    if (y > maxY) maxY = y;
                }
            }
        }

        TestAssert.True(maxX >= minX && maxY >= minY, context + ": " + size + "x" + size + " ICO frame has no visible pixels.");

        int visibleWidth = (maxX - minX) + 1;
        int visibleHeight = (maxY - minY) + 1;
        // AppIcon.Small.svg preserves the original 57.2x37.2 pill geometry inside viewBox="3 3 58 58".
        // Allow up to 1.9 px total raster rounding per dimension across antialiased edges at small sizes (16-64 px).
        const double viewBoxSize = 58.0;
        const double artworkWidth = 57.2;
        const double artworkHeight = 37.2;
        const double rasterRoundingPx = 1.9;
        double expectedWidth = size * (artworkWidth / viewBoxSize);
        double expectedHeight = size * (artworkHeight / viewBoxSize);
        double minWidth = expectedWidth - rasterRoundingPx;
        double maxWidth = Math.Min(size, expectedWidth + rasterRoundingPx);
        double minHeight = expectedHeight - rasterRoundingPx;
        double maxHeight = Math.Min(size, expectedHeight + rasterRoundingPx);
        double expectedAspectRatio = artworkWidth / artworkHeight;
        double minAspectRatio = minWidth / maxHeight;
        double maxAspectRatio = maxWidth / minHeight;
        double actualAspectRatio = (double)visibleWidth / visibleHeight;

        TestAssert.True(
            visibleWidth >= minWidth,
            context + ": " + size + "x" + size + " visible alpha width " + visibleWidth + " px is below expected 57.2/58 footprint (" + Math.Round(expectedWidth, 2) + " px, min " + Math.Round(minWidth, 2) + " px with " + rasterRoundingPx + " px rounding tolerance).");
        TestAssert.True(
            visibleHeight >= minHeight && visibleHeight <= maxHeight,
            context + ": " + size + "x" + size + " visible alpha height " + visibleHeight + " px is outside expected 37.2/58 footprint (" + Math.Round(expectedHeight, 2) + " px, range " + Math.Round(minHeight, 2) + "-" + Math.Round(maxHeight, 2) + " px with " + rasterRoundingPx + " px rounding tolerance).");
        TestAssert.True(
            actualAspectRatio >= minAspectRatio && actualAspectRatio <= maxAspectRatio,
            context + ": " + size + "x" + size + " visible alpha aspect ratio " + Math.Round(actualAspectRatio, 2) + " (" + visibleWidth + "x" + visibleHeight + " px) is outside expected 57.2/37.2 ratio (" + Math.Round(expectedAspectRatio, 2) + ", range " + Math.Round(minAspectRatio, 2) + "-" + Math.Round(maxAspectRatio, 2) + " allowing " + rasterRoundingPx + " px rounding per dimension).");
    }

    private static void AssertAppIconSource(Window window, Image appIconImage, string context)
    {
        TestAssert.True(window.Icon is BitmapFrame, context + ": Window.Icon must be a decoded BitmapFrame from AppIcon.ico.");
        var iconFrame = (BitmapFrame)window.Icon!;
        var decoder = iconFrame.Decoder as IconBitmapDecoder
            ?? throw new Exception(context + ": Window.Icon must decode via IconBitmapDecoder.");
        TestAssert.Equal(9, decoder.Frames.Count);
        BitmapFrame largeFrame = decoder.Frames[8];
        TestAssert.Equal(256, largeFrame.PixelWidth);
        TestAssert.Equal(256, largeFrame.PixelHeight);

        TestAssert.True(appIconImage.Source is BitmapFrame, context + ": TitleBarAppIconImage.Source must be a decoded BitmapFrame.");
        var displayedFrame = (BitmapFrame)appIconImage.Source!;
        TestAssert.True(ReferenceEquals(displayedFrame.Decoder, decoder), context + ": TitleBarAppIconImage must use the same embedded AppIcon.ico decoder as Window.Icon.");
        TestAssert.True(ReferenceEquals(displayedFrame, largeFrame), context + ": TitleBarAppIconImage must bind the 256x256 frame (Frames[8]) from AppIcon.ico.");
        TestAssert.Equal(256, displayedFrame.PixelWidth);
        TestAssert.Equal(256, displayedFrame.PixelHeight);
        TestAssert.Equal(16, iconFrame.PixelWidth);
        TestAssert.Equal(16, iconFrame.PixelHeight);
        TestAssert.True(!ReferenceEquals(appIconImage.Source, window.Icon), context + ": TitleBarAppIconImage must not upscale the default 16px Window.Icon frame.");
    }

    private static void AssertAppIconFit(
        Border titleBar,
        Button systemMenuBtn,
        Image appIconImage,
        TextBlock titleText,
        string context)
    {
        AssertActualWidth(systemMenuBtn, 36.0, context + " PART_SystemMenuButton");
        AssertActualWidth(appIconImage, 32.0, context + " TitleBarAppIconImage");
        AssertActualHeight(appIconImage, 32.0, context + " TitleBarAppIconImage");
        TestAssert.True(
            systemMenuBtn.ActualHeight >= appIconImage.ActualHeight - 0.5,
            context + ": PART_SystemMenuButton height (" + systemMenuBtn.ActualHeight + ") must accommodate 32 DIP icon (" + appIconImage.ActualHeight + ").");

        Rect iconInBtn = appIconImage.TransformToAncestor(systemMenuBtn)
            .TransformBounds(new Rect(0, 0, appIconImage.ActualWidth, appIconImage.ActualHeight));
        TestAssert.True(
            iconInBtn.Left >= -0.5 &&
            iconInBtn.Top >= -0.5 &&
            iconInBtn.Right <= systemMenuBtn.ActualWidth + 0.5 &&
            iconInBtn.Bottom <= systemMenuBtn.ActualHeight + 0.5,
            context + ": TitleBarAppIconImage clipped outside PART_SystemMenuButton (" + systemMenuBtn.ActualWidth + "x" + systemMenuBtn.ActualHeight + "): " + iconInBtn + ".");

        double centerDeltaX = Math.Abs((iconInBtn.Left + iconInBtn.Width / 2.0) - (systemMenuBtn.ActualWidth / 2.0));
        double centerDeltaY = Math.Abs((iconInBtn.Top + iconInBtn.Height / 2.0) - (systemMenuBtn.ActualHeight / 2.0));
        TestAssert.True(
            centerDeltaX <= 1.0 && centerDeltaY <= 1.0,
            context + ": TitleBarAppIconImage must remain centered inside PART_SystemMenuButton (delta=" + centerDeltaX + "," + centerDeltaY + ").");

        Rect iconInBar = appIconImage.TransformToAncestor(titleBar)
            .TransformBounds(new Rect(0, 0, appIconImage.ActualWidth, appIconImage.ActualHeight));
        Rect btnInBar = systemMenuBtn.TransformToAncestor(titleBar)
            .TransformBounds(new Rect(0, 0, systemMenuBtn.ActualWidth, systemMenuBtn.ActualHeight));
        Rect titleInBar = titleText.TransformToAncestor(titleBar)
            .TransformBounds(new Rect(0, 0, titleText.ActualWidth, titleText.ActualHeight));

        TestAssert.True(
            iconInBar.Left >= -0.5 &&
            iconInBar.Top >= -0.5 &&
            iconInBar.Right <= titleBar.ActualWidth + 0.5 &&
            iconInBar.Bottom <= titleBar.ActualHeight + 0.5,
            context + ": TitleBarAppIconImage clipped outside TitleBarBorder (" + titleBar.ActualWidth + "x" + titleBar.ActualHeight + "): " + iconInBar + ".");

        TestAssert.True(titleText.ActualWidth > 0, context + ": Title text must remain visible beside the enlarged icon.");
        AssertNoRectOverlap(btnInBar, titleInBar, context + " PART_SystemMenuButton vs PART_TitleTextBlock");
        AssertNoRectOverlap(iconInBar, titleInBar, context + " TitleBarAppIconImage vs PART_TitleTextBlock");
    }

    private static void AssertNoRectOverlap(Rect a, Rect b, string context)
    {
        Rect overlap = Rect.Intersect(a, b);
        TestAssert.True(
            overlap.IsEmpty || overlap.Width <= 0.5 || overlap.Height <= 0.5,
            context + " overlap detected: " + a + " vs " + b + ".");
    }

    private static void AssertDesktopAssemblyMetadata()
    {
        Assembly desktopAssembly = typeof(MainWindow).Assembly;
        TestAssert.Equal("Advanced Oracle Tracer", desktopAssembly.GetCustomAttribute<AssemblyProductAttribute>()?.Product);
        TestAssert.Equal("Advanced Oracle Tracer", desktopAssembly.GetCustomAttribute<AssemblyTitleAttribute>()?.Title);
        string? description = desktopAssembly.GetCustomAttribute<AssemblyDescriptionAttribute>()?.Description;
        TestAssert.True(!string.IsNullOrWhiteSpace(description), "Desktop assembly must define a non-empty Description.");
        TestAssert.Equal("1.0.0.0", desktopAssembly.GetCustomAttribute<AssemblyFileVersionAttribute>()?.Version);
        string? informationalVersion = desktopAssembly.GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion;
        TestAssert.Equal("1.0.0", informationalVersion);
        TestAssert.True(informationalVersion is not null && informationalVersion.IndexOf('+') < 0, "Product version must not include a git revision suffix.");
        TestAssert.Equal("Advanced Oracle Tracer", WindowChromeBehavior.GetApplicationTitle(desktopAssembly));
        TestAssert.Equal("v1.0.0", WindowChromeBehavior.GetApplicationVersionText(desktopAssembly));
        TestAssert.Equal("v1.0.0", WindowChromeBehavior.FormatVersionText("1.0.0+deadbeef"));
        TestAssert.Equal("v2.1.0", WindowChromeBehavior.FormatVersionText("v2.1.0+abc123"));
        TestAssert.Equal("v1.2.3-beta.1", WindowChromeBehavior.FormatVersionText(" 1.2.3-beta.1+sha "));
        TestAssert.Equal(string.Empty, WindowChromeBehavior.FormatVersionText(null));
        TestAssert.Equal(string.Empty, WindowChromeBehavior.FormatVersionText("   "));
        TestAssert.Equal(string.Empty, WindowChromeBehavior.FormatVersionText("+deadbeef"));
    }

    private static void AssertTitleVersionFit(
        Border titleBar,
        TextBlock titleText,
        TextBlock versionText,
        Button themeToggleBtn,
        string context)
    {
        TestAssert.True(versionText.ActualWidth > 0 && versionText.ActualHeight > 0, context + ": Title bar version must render with positive size.");
        Rect titleInBar = titleText.TransformToAncestor(titleBar)
            .TransformBounds(new Rect(0, 0, titleText.ActualWidth, titleText.ActualHeight));
        Rect versionInBar = versionText.TransformToAncestor(titleBar)
            .TransformBounds(new Rect(0, 0, versionText.ActualWidth, versionText.ActualHeight));
        Rect toggleInBar = themeToggleBtn.TransformToAncestor(titleBar)
            .TransformBounds(new Rect(0, 0, themeToggleBtn.ActualWidth, themeToggleBtn.ActualHeight));

        double gap = versionInBar.Left - titleInBar.Right;
        TestAssert.True(gap >= 4.0 && gap <= 12.0, context + ": Title bar version must sit beside main title (gap=" + gap + ").");
        TestAssert.True(
            versionInBar.Top >= -0.5 &&
            versionInBar.Bottom <= titleBar.ActualHeight + 0.5 &&
            versionInBar.Right <= titleBar.ActualWidth + 0.5,
            context + ": Title bar version clipped outside TitleBarBorder: " + versionInBar + ".");
        AssertNoRectOverlap(titleInBar, versionInBar, context + " PART_TitleTextBlock vs PART_TitleVersionTextBlock");
        AssertNoRectOverlap(versionInBar, toggleInBar, context + " PART_TitleVersionTextBlock vs PART_ThemeToggleButton");
    }

    private static void AssertSubduedReadableVersionBrush(ResourceDictionary theme, string context)
    {
        double versionContrast = ComputeContrastRatio(theme["TitleBarInactiveFgBrush"], theme["TitleBarBgBrush"], context + " version");
        double activeTitleContrast = ComputeContrastRatio(theme["TitleBarFgBrush"], theme["TitleBarBgBrush"], context + " active title");
        TestAssert.True(versionContrast >= 4.5, context + ": Version brush must stay WCAG AA readable (>= 4.5:1), got " + versionContrast.ToString("F2") + ":1.");
        TestAssert.True(versionContrast < activeTitleContrast, context + ": Version brush must be subdued relative to active title brush.");
    }

    private static void AssertMinimumContrast(object? foregroundValue, object? backgroundValue, double minRatio, string context)
    {
        double ratio = ComputeContrastRatio(foregroundValue, backgroundValue, context);
        TestAssert.True(ratio >= minRatio, context + ": expected contrast >= " + minRatio.ToString("F2") + ":1 but got " + ratio.ToString("F2") + ":1.");
    }

    private static double ComputeContrastRatio(object? foregroundValue, object? backgroundValue, string context)
    {
        var fg = foregroundValue as SolidColorBrush
            ?? throw new Exception(context + ": foreground must be SolidColorBrush.");
        var bg = backgroundValue as SolidColorBrush
            ?? throw new Exception(context + ": background must be SolidColorBrush.");
        double l1 = ComputeRelativeLuminance(fg.Color);
        double l2 = ComputeRelativeLuminance(bg.Color);
        return (Math.Max(l1, l2) + 0.05) / (Math.Min(l1, l2) + 0.05);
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

    private static void AssertTitleBarNoBadgesOrGradients(DependencyObject root)
    {
        if (root is Ellipse)
        {
            throw new Exception("Title bar must not contain status dots or Ellipse elements.");
        }

        if (root is UIElement ui && ui.Effect is not null)
        {
            throw new Exception("Title bar must not apply glow or shadow effects.");
        }

        if (root is Border border)
        {
            TestAssert.Equal(new CornerRadius(0), border.CornerRadius);
            TestAssert.True(!(border.Background is GradientBrush), "Title bar border must not use gradient backgrounds.");
            TestAssert.True(!(border.BorderBrush is GradientBrush), "Title bar border must not use gradient borders.");
        }

        if (root is TextBlock tb)
        {
            TestAssert.True(!(tb.Foreground is GradientBrush), "Title bar text must not use gradient brushes.");
        }

        if (root is System.Windows.Shapes.Path path)
        {
            TestAssert.True(!(path.Stroke is GradientBrush) && !(path.Fill is GradientBrush), "Title bar icons must not use gradient brushes.");
        }

        int count = VisualTreeHelper.GetChildrenCount(root);
        for (int i = 0; i < count; i++)
        {
            AssertTitleBarNoBadgesOrGradients(VisualTreeHelper.GetChild(root, i));
        }
    }

    private static bool HasTriggerSetter(
        Style style,
        DependencyProperty triggerProperty,
        object triggerValue,
        DependencyProperty setterProperty,
        string expectedResourceKey)
    {
        foreach (TriggerBase triggerBase in style.Triggers)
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

    private static bool HasDataTriggerSetter(
        Style style,
        object triggerValue,
        DependencyProperty setterProperty,
        string expectedResourceKey)
    {
        foreach (TriggerBase triggerBase in style.Triggers)
        {
            if (triggerBase is DataTrigger dataTrigger &&
                (Equals(dataTrigger.Value, triggerValue) ||
                 string.Equals(Convert.ToString(dataTrigger.Value), Convert.ToString(triggerValue), StringComparison.OrdinalIgnoreCase)))
            {
                foreach (SetterBase setterBase in dataTrigger.Setters)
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

    private static bool CanExecuteCommand(RoutedCommand command, IInputElement target) =>
        command.CanExecute(null, target);

    private static void InvokeButton(Button button)
    {
        AutomationPeer? peer = UIElementAutomationPeer.CreatePeerForElement(button);
        if (peer?.GetPattern(PatternInterface.Invoke) is not IInvokeProvider invokeProvider)
        {
            throw new Exception("Button '" + button.Name + "' must expose IInvokeProvider.");
        }

        invokeProvider.Invoke();
        WpfStaHost.PumpDispatcher();
    }

    private static T RequireTemplatePart<T>(Window window, string partName) where T : class
    {
        window.ApplyTemplate();
        object? found = window.Template?.FindName(partName, window);
        if (found is not T part)
        {
            throw new Exception("Could not find template part '" + partName + "' on " + window.GetType().Name + ".");
        }

        return part;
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
                double arrangeHeight = double.IsInfinity(height) ? root.DesiredSize.Height : height;
                root.Arrange(new Rect(0, 0, width, arrangeHeight));
                root.UpdateLayout();
            }
        }

        Pass();
        WpfStaHost.PumpDispatcher();
        Pass();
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

    private static bool ContainsLogicalText(DependencyObject root, string expected)
    {
        var texts = new List<TextBlock>();
        CollectLogicalDescendants(root, texts);
        foreach (TextBlock tb in texts)
        {
            if (string.Equals(tb.Text, expected, StringComparison.Ordinal))
            {
                return true;
            }
        }

        return false;
    }

    private static bool ContainsPathData(DependencyObject root, object? expectedGeometry)
    {
        var paths = new List<System.Windows.Shapes.Path>();
        CollectLogicalDescendants(root, paths);
        foreach (System.Windows.Shapes.Path path in paths)
        {
            if (ReferenceEquals(path.Data, expectedGeometry))
            {
                return true;
            }
        }

        return false;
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
}

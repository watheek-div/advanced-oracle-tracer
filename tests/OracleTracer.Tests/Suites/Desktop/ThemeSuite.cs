using System;
using System.Collections.Generic;
using System.IO;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Automation.Peers;
using System.Windows.Automation.Provider;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Media;
using System.Windows.Shell;
using System.Windows.Threading;
using OracleTracer.Connection;
using OracleTracer.Features.Connection;
using OracleTracer.Features.EventDetails;
using OracleTracer.Features.Sessions;
using OracleTracer.Features.Toolbar;
using OracleTracer.Features.TraceEvents;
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

internal static class ThemeSuite
{
    public static void TestThemeDictionariesHaveMatchingKeysAndPalettes()
    {
        WpfStaHost.EnsureApplication();

        var light = new ResourceDictionary { Source = ThemeManager.GetThemeUri(AppTheme.Light) };
        var dark = new ResourceDictionary { Source = ThemeManager.GetThemeUri(AppTheme.Dark) };

        TestAssert.True(light.Count > 0, "Light theme dictionary must define semantic resources.");
        TestAssert.Equal(light.Count, dark.Count);

        foreach (object key in light.Keys)
        {
            TestAssert.True(dark.Contains(key), "Dark theme is missing key '" + key + "'.");
            object lightValue = light[key]!;
            object darkValue = dark[key]!;
            TestAssert.Equal(lightValue.GetType(), darkValue.GetType());
            TestAssert.True(
                !(lightValue is GradientBrush) && !(darkValue is GradientBrush),
                "Theme key '" + key + "' must not use gradients.");
        }

        foreach (object key in dark.Keys)
        {
            TestAssert.True(light.Contains(key), "Light theme is missing key '" + key + "'.");
        }

        // Preserve existing Light appearance and #55 Light toolbar palette.
        AssertDictionaryBrushHex(light, "WindowBgBrush", "#EDF1F6");
        AssertDictionaryBrushHex(light, "NavyBrush", "#102339");
        AssertDictionaryBrushHex(light, "ToolbarBgBrush", "#FFFFFF");
        AssertDictionaryBrushHex(light, "ToolbarBorderBrush", "#D6DFEA");
        AssertDictionaryBrushHex(light, "ToolbarDividerBrush", "#DCE3EC");
        AssertDictionaryBrushHex(light, "ToolbarButtonFgBrush", "#182D44");
        AssertDictionaryBrushHex(light, "ToolbarButtonBgBrush", "#FFFFFF");
        AssertDictionaryBrushHex(light, "ToolbarButtonBorderBrush", "#D3DCE7");
        AssertDictionaryBrushHex(light, "StopBrush", "#C9333E");
        AssertDictionaryBrushHex(light, "PrimaryBrush", "#15BD94");
        AssertDictionaryBrushHex(light, "BlueAccentBrush", "#1666CC");
        AssertDictionaryBrushHex(light, "TraceAccentBrush", "#0D9488");
        AssertDictionaryBrushHex(light, "TraceStartHoverBrush", "#14B8A6");
        AssertDictionaryBrushHex(light, "TraceStartPressedBrush", "#0B897E");
        AssertDictionaryBrushHex(light, "TraceStartTextBrush", "#000E0C");
        AssertDictionaryBrushHex(light, "TraceStartDisabledBgBrush", "#C8EEEA");
        AssertDictionaryBrushHex(light, "TraceStartDisabledBorderBrush", "#7AC9C0");
        AssertDictionaryBrushHex(light, "TraceStartDisabledFgBrush", "#2A7069");
        TestAssert.True(!light.Contains("BlueIconBrush"), "Light theme must replace BlueIconBrush with TraceAccentBrush.");
        AssertDictionaryBrushHex(light, "StatusToolbarTextBrush", "#182D44");
        AssertDictionaryBrushHex(light, "StatusToolbarMutedTextBrush", "#50647F");
        AssertDictionaryBrushHex(light, "SurfaceBrush", "#FFFFFF");
        AssertDictionaryBrushHex(light, "BorderCardBrush", "#D6DFEA");
        AssertDictionaryBrushHex(light, "TextPrimaryBrush", "#182D44");
        AssertDictionaryBrushHex(light, "EventKindSelectBrush", "#135DBB");
        AssertDictionaryBrushHex(light, "SessionStatusActiveBrush", "#066D49");

        // Enforce requested Dark palette anchors and #55 Dark toolbar parity.
        AssertDictionaryBrushHex(dark, "WindowBgBrush", "#0F172A");
        AssertDictionaryBrushHex(dark, "NavyBrush", "#0F172A");
        AssertDictionaryBrushHex(dark, "ToolbarBgBrush", "#1E293B");
        AssertDictionaryBrushHex(dark, "ToolbarBorderBrush", "#334155");
        AssertDictionaryBrushHex(dark, "ToolbarDividerBrush", "#475569");
        AssertDictionaryBrushHex(dark, "ToolbarButtonFgBrush", "#E2E8F0");
        AssertDictionaryBrushHex(dark, "ToolbarButtonBgBrush", "#273449");
        AssertDictionaryBrushHex(dark, "ToolbarButtonBorderBrush", "#3B4C63");
        AssertDictionaryBrushHex(dark, "StopBrush", "#C12F3A");
        AssertDictionaryBrushHex(dark, "PrimaryBrush", "#15BD94");
        AssertDictionaryBrushHex(dark, "BlueAccentBrush", "#60A5FA");
        AssertDictionaryBrushHex(dark, "TraceAccentBrush", "#14B8A6");
        AssertDictionaryBrushHex(dark, "TraceStartHoverBrush", "#2DD4BF");
        AssertDictionaryBrushHex(dark, "TraceStartPressedBrush", "#0D9488");
        AssertDictionaryBrushHex(dark, "TraceStartTextBrush", "#000E0C");
        AssertDictionaryBrushHex(dark, "TraceStartDisabledBgBrush", "#11403E");
        AssertDictionaryBrushHex(dark, "TraceStartDisabledBorderBrush", "#1D6E68");
        AssertDictionaryBrushHex(dark, "TraceStartDisabledFgBrush", "#5BBFB4");
        TestAssert.True(!dark.Contains("BlueIconBrush"), "Dark theme must replace BlueIconBrush with TraceAccentBrush.");
        AssertDictionaryBrushHex(dark, "StatusToolbarTextBrush", "#E2E8F0");
        AssertDictionaryBrushHex(dark, "StatusToolbarMutedTextBrush", "#94A3B8");
        AssertDictionaryBrushHex(dark, "SurfaceBrush", "#1E293B");
        AssertDictionaryBrushHex(dark, "BorderCardBrush", "#334155");
        AssertDictionaryBrushHex(dark, "BorderSubtleBrush", "#334155");
        AssertDictionaryBrushHex(dark, "BorderInputBrush", "#334155");
        AssertDictionaryBrushHex(dark, "TextPrimaryBrush", "#E2E8F0");
    }

    public static void TestDefaultThemeIsLightAndSwitchPreservesUnrelatedResources()
    {
        WpfStaHost.EnsureApplication();
        ResourceDictionary appResources = Application.Current.Resources;
        const string directKey = "ThemeTest_UnrelatedDirectValue";
        const string mergedKey = "ThemeTest_UnrelatedMergedValue";
        var unrelatedDict = new ResourceDictionary { { mergedKey, "keep-me" } };

        AppTheme originalTheme = ThemeManager.CurrentTheme;
        appResources[directKey] = "direct-keep";
        appResources.MergedDictionaries.Add(unrelatedDict);

        var unrelatedMerged = new List<ResourceDictionary>();
        foreach (ResourceDictionary dict in appResources.MergedDictionaries)
        {
            if (!ThemeManager.IsThemeDictionary(dict))
            {
                unrelatedMerged.Add(dict);
            }
        }

        int initialMergedCount = appResources.MergedDictionaries.Count;
        try
        {
            TestAssert.Equal(AppTheme.Light, originalTheme);
            TestAssert.True(ThemeManager.IsThemeDictionary(appResources.MergedDictionaries[0]), "Theme dictionary should occupy index 0.");
            AssertResourceBrushHex("WindowBgBrush", "#EDF1F6");
            AssertResourceBrushHex("NavyBrush", "#102339");

            var eventConverter = new EventKindToForegroundConverter();
            var statusConverter = new SessionStatusToBrushConverter();
            AssertBrushHex(eventConverter.Convert("SELECT", typeof(Brush), null, System.Globalization.CultureInfo.InvariantCulture), "#135DBB", "Light EventKind SELECT");
            AssertBrushHex(statusConverter.Convert("active", typeof(Brush), null, System.Globalization.CultureInfo.InvariantCulture), "#066D49", "Light SessionStatus active");

            ThemeManager.Apply(AppTheme.Dark);
            TestAssert.Equal(AppTheme.Dark, ThemeManager.CurrentTheme);
            TestAssert.Equal(initialMergedCount, appResources.MergedDictionaries.Count);
            AssertResourceBrushHex("WindowBgBrush", "#0F172A");
            AssertResourceBrushHex("SurfaceBrush", "#1E293B");
            AssertResourceBrushHex("BorderCardBrush", "#334155");
            AssertResourceBrushHex("TextPrimaryBrush", "#E2E8F0");
            AssertBrushHex(eventConverter.Convert("SELECT", typeof(Brush), null, System.Globalization.CultureInfo.InvariantCulture), "#60A5FA", "Dark EventKind SELECT");
            AssertBrushHex(statusConverter.Convert("active", typeof(Brush), null, System.Globalization.CultureInfo.InvariantCulture), "#34D399", "Dark SessionStatus active");

            // Idempotent re-apply must not add duplicate dictionaries.
            ThemeManager.Apply(AppTheme.Dark);
            TestAssert.Equal(initialMergedCount, appResources.MergedDictionaries.Count);
            AssertUnrelatedResourcesPreserved(appResources, directKey, mergedKey, unrelatedMerged);

            ThemeManager.Apply(AppTheme.Light);
            TestAssert.Equal(AppTheme.Light, ThemeManager.CurrentTheme);
            TestAssert.Equal(initialMergedCount, appResources.MergedDictionaries.Count);
            AssertResourceBrushHex("WindowBgBrush", "#EDF1F6");
            AssertUnrelatedResourcesPreserved(appResources, directKey, mergedKey, unrelatedMerged);

            // Standalone dictionary without an existing theme inserts at index 0 and preserves existing entries.
            var standalone = new ResourceDictionary { { "StandaloneKey", "preserved" } };
            standalone.MergedDictionaries.Add(new ResourceDictionary { { "MergedStandaloneKey", "also-preserved" } });
            ThemeManager.Apply(AppTheme.Dark, standalone);
            TestAssert.Equal(AppTheme.Dark, ThemeManager.GetActiveTheme(standalone));
            TestAssert.Equal(2, standalone.MergedDictionaries.Count);
            TestAssert.Equal("preserved", standalone["StandaloneKey"] as string);
            TestAssert.Equal("also-preserved", standalone["MergedStandaloneKey"] as string);
        }
        finally
        {
            appResources.Remove(directKey);
            appResources.MergedDictionaries.Remove(unrelatedDict);
            ThemeManager.Apply(AppTheme.Light);
        }
    }

    public static void TestLiveThemeSwitchUpdatesOpenWindowsAndControlsOnSta()
    {
        WpfStaHost.EnsureApplication();
        SynchronizationContext? previousContext = SynchronizationContext.Current;
        SynchronizationContext.SetSynchronizationContext(
            new DispatcherSynchronizationContext(Dispatcher.CurrentDispatcher));

        MainWindow? mainWindow = null;
        ConnectDialog? connectDialog = null;
        TraceOptionsDialog? optionsDialog = null;
        TracePathMappingDialog? mappingDialog = null;
        MainViewModel? vm = null;

        try
        {
            ThemeManager.Apply(AppTheme.Light);

            var identity = new DatabaseIdentity("TESTDB", "INST1");
            vm = new MainViewModel();
            vm.SessionsPanel.UpdateConnectionState(true, false, false, identity);
            vm.SessionsPanel.ApplySessions(identity, new[]
            {
                new OracleSessionInfo(10, 100, "ALICE", "ws-a", "app.exe", "ACTIVE", "sql1", "DISABLED", null),
                new OracleSessionInfo(20, 200, "BOB", "ws-b", "app.exe", "BLOCKED", "sql2", "DISABLED", null)
            });

            vm.TraceEventsPanel.TraceEvents.Add(new TraceEventRow
            {
                Sequence = 0,
                Number = 1,
                Kind = "SELECT",
                Summary = "select 1 from dual"
            });
            vm.TraceEventsPanel.TraceEvents.Add(new TraceEventRow
            {
                Sequence = 1,
                Number = 2,
                Kind = "ERROR",
                Summary = "ORA-00942"
            });
            vm.TraceEventsPanel.SelectedEvent = vm.TraceEventsPanel.TraceEvents[0];

            mainWindow = new MainWindow(vm);
            connectDialog = new ConnectDialog();
            optionsDialog = new TraceOptionsDialog(new TraceOptions());
            mappingDialog = new TracePathMappingDialog(Array.Empty<TracePathMapping>());

            ToolbarView toolbar = FindLogicalDescendant<ToolbarView>(mainWindow)
                ?? throw new Exception("MainWindow must contain ToolbarView.");
            SessionsView sessionsView = WpfStaHost.RequireControl<SessionsView>(mainWindow, "SessionsView");
            TraceEventsHeaderView eventsHeader = WpfStaHost.RequireControl<TraceEventsHeaderView>(mainWindow, "TraceEventsHeaderView");
            TraceEventsView eventsView = FindLogicalDescendant<TraceEventsView>(mainWindow)
                ?? throw new Exception("MainWindow must contain TraceEventsView.");
            EventDetailsView detailsView = WpfStaHost.RequireControl<EventDetailsView>(mainWindow, "EventDetailsView");
            TabControl detailsTabs = WpfStaHost.RequireControl<TabControl>(detailsView, "DetailsTabControl");
            Border footer = FindFooterBorder(mainWindow)
                ?? throw new Exception("MainWindow must contain footer Border.");
            Border noticeBanner = WpfStaHost.RequireControl<Border>(mainWindow, "NoticeBanner");
            TextBlock noticeText = WpfStaHost.RequireControl<TextBlock>(mainWindow, "NoticeTextBlock");
            DataGrid sessionsGrid = WpfStaHost.RequireControl<DataGrid>(sessionsView, "SessionsDataGrid");
            DataGrid eventsGrid = WpfStaHost.RequireControl<DataGrid>(eventsView, "TraceEventsDataGrid");
            Button connectBtn = WpfStaHost.RequireControl<Button>(toolbar, "ConnectButton");
            Button dialogConnectBtn = WpfStaHost.RequireControl<Button>(connectDialog, "ConnectButton");
            PasswordBox passwordInput = WpfStaHost.RequireControl<PasswordBox>(connectDialog, "PasswordInput");
            CheckBox captureBinds = WpfStaHost.RequireControl<CheckBox>(optionsDialog, "CaptureBindsCheckBox");
            TextBlock bindsWarning = WpfStaHost.RequireControl<TextBlock>(optionsDialog, "BindsWarningTextBlock");
            Border toolbarBorder = toolbar.Content as Border ?? throw new Exception("Toolbar root must be a Border.");
            Border sessionsCard = sessionsView.Content as Border ?? throw new Exception("SessionsView root must be a Border.");
            Grid detailsRoot = detailsView.Content as Grid ?? throw new Exception("EventDetailsView root must be a Grid.");
            Button exportBtn = WpfStaHost.RequireControl<Button>(toolbar, "ExportButton");

            toolbar.ApplyTemplate();
            sessionsView.ApplyTemplate();
            eventsHeader.ApplyTemplate();
            eventsView.ApplyTemplate();
            detailsView.ApplyTemplate();
            sessionsGrid.ApplyTemplate();
            eventsGrid.ApplyTemplate();
            detailsTabs.ApplyTemplate();
            connectBtn.ApplyTemplate();
            dialogConnectBtn.ApplyTemplate();
            exportBtn.ApplyTemplate();
            passwordInput.ApplyTemplate();
            captureBinds.ApplyTemplate();

            LayoutOpenWindows(mainWindow, connectDialog, optionsDialog, mappingDialog);
            System.Windows.Shapes.Path sessionsHeaderIcon = FindVisualPathByResourceKey(sessionsView, "IconSessions")
                ?? throw new Exception("SessionsView must contain IconSessions header icon.");
            System.Windows.Shapes.Path eventsHeaderIcon = FindVisualPathByResourceKey(eventsHeader, "IconList")
                ?? throw new Exception("TraceEventsHeaderView must contain IconList header icon.");

            TestAssert.Equal(2, vm.SessionsPanel.Sessions.Count);
            TestAssert.Equal(2, sessionsGrid.Items.Count);
            TestAssert.Equal(2, vm.TraceEventsPanel.TraceEvents.Count);
            TestAssert.Equal(2, eventsGrid.Items.Count);
            TestAssert.True(
                ReferenceEquals(vm.TraceEventsPanel.TraceEvents[0], vm.EventDetailsPanel.SelectedEvent),
                "Selected event must survive MainWindow initialization.");
            TestAssert.True(exportBtn.ContextMenu is not null, "ExportButton must expose ExportMenu.");
            TestAssert.True(ReferenceEquals(exportBtn.ContextMenu!.Style, Application.Current.Resources["ThemedContextMenuStyle"]), "ExportMenu must use ThemedContextMenuStyle.");
            TestAssert.True(ReferenceEquals(((MenuItem)exportBtn.ContextMenu.Items[0]).Style, Application.Current.Resources["ThemedMenuItemStyle"]), "ExportMenu items must use ThemedMenuItemStyle.");

            // Initial Light state.
            AssertBrushHex(mainWindow.Background, "#EDF1F6", "Light MainWindow.Background");
            AssertBrushHex(mainWindow.Foreground, "#182D44", "Light MainWindow.Foreground");
            AssertBrushHex(toolbarBorder.Background, "#FFFFFF", "Light ToolbarView.Background");
            AssertBrushHex(toolbarBorder.BorderBrush, "#D6DFEA", "Light ToolbarView.BorderBrush");
            AssertBrushHex(connectBtn.Background, "#FFFFFF", "Light ConnectButton.Background");
            AssertBrushHex(connectBtn.BorderBrush, "#D3DCE7", "Light ConnectButton.BorderBrush");
            AssertBrushHex(connectBtn.Foreground, "#182D44", "Light ConnectButton.Foreground");
            AssertBrushHex(footer.Background, "#FFFFFF", "Light Footer.Background");
            AssertBrushHex(footer.BorderBrush, "#D6DFEA", "Light Footer.BorderBrush");
            AssertBrushHex(noticeBanner.Background, "#132C44", "Light NoticeBanner.Background");
            AssertBrushHex(noticeText.Foreground, "#FFFFFF", "Light NoticeTextBlock.Foreground");
            AssertBrushHex(sessionsCard.Background, "#FFFFFF", "Light SessionsCard.Background");
            AssertBrushHex(sessionsCard.BorderBrush, "#D6DFEA", "Light SessionsCard.BorderBrush");
            AssertBrushHex(sessionsGrid.Background, "#FFFFFF", "Light SessionsGrid.Background");
            AssertBrushHex(sessionsGrid.HorizontalGridLinesBrush, "#E8EDF3", "Light SessionsGrid.HorizontalGridLinesBrush");
            AssertBrushHex(detailsRoot.Background, "#FFFFFF", "Light EventDetailsView.Background");
            AssertBrushHex(connectDialog.Background, "#FFFFFF", "Light ConnectDialog.Background");
            AssertBrushHex(dialogConnectBtn.Background, "#15BD94", "Light ConnectDialog primary button unchanged");
            AssertBrushHex(sessionsHeaderIcon.Stroke, "#0D9488", "Light Sessions header icon");
            AssertBrushHex(eventsHeaderIcon.Stroke, "#0D9488", "Light Trace events header icon");
            AssertBrushHex(passwordInput.Background, "#FFFFFF", "Light PasswordInput.Background");
            AssertBrushHex(optionsDialog.Background, "#FFFFFF", "Light TraceOptionsDialog.Background");
            AssertBrushHex(bindsWarning.Foreground, "#8A570C", "Light BindsWarning (unchecked)");
            AssertBrushHex(mappingDialog.Background, "#FFFFFF", "Light TracePathMappingDialog.Background");
            AssertRowTextForeground(sessionsGrid, 0, "Active", "#066D49", "Light Active session status");
            AssertRowTextForeground(sessionsGrid, 1, "BLOCKED", "#B4283C", "Light Blocked session status");
            AssertRowTextForeground(eventsGrid, 0, "SELECT", "#135DBB", "Light SELECT event kind");
            AssertRowTextForeground(eventsGrid, 1, "ERROR", "#B91E42", "Light ERROR event kind");
            AssertVisualTextForeground(detailsView, "SELECT", "#135DBB", "Light Details SELECT kind");

            // Check binds warning switches resource reference to ErrorTextBrush dynamically.
            captureBinds.IsChecked = true;
            WpfStaHost.PumpDispatcher();
            AssertBrushHex(bindsWarning.Foreground, "#B91E42", "Light BindsWarning (checked)");

            // Live switch Light -> Dark on the exact same open window/control instances.
            ThemeManager.Apply(AppTheme.Dark);
            LayoutOpenWindows(mainWindow, connectDialog, optionsDialog, mappingDialog);

            AssertBrushHex(mainWindow.Background, "#0F172A", "Dark MainWindow.Background");
            AssertBrushHex(mainWindow.Foreground, "#E2E8F0", "Dark MainWindow.Foreground");
            AssertBrushHex(toolbarBorder.Background, "#1E293B", "Dark ToolbarView.Background");
            AssertBrushHex(toolbarBorder.BorderBrush, "#334155", "Dark ToolbarView.BorderBrush");
            AssertBrushHex(connectBtn.Background, "#273449", "Dark ConnectButton.Background");
            AssertBrushHex(connectBtn.BorderBrush, "#3B4C63", "Dark ConnectButton.BorderBrush");
            AssertBrushHex(connectBtn.Foreground, "#E2E8F0", "Dark ConnectButton.Foreground");
            AssertBrushHex(footer.Background, "#1E293B", "Dark Footer.Background");
            AssertBrushHex(footer.BorderBrush, "#334155", "Dark Footer.BorderBrush");
            AssertBrushHex(noticeBanner.Background, "#0F172A", "Dark NoticeBanner.Background");
            AssertBrushHex(noticeText.Foreground, "#E2E8F0", "Dark NoticeTextBlock.Foreground");
            AssertBrushHex(sessionsCard.Background, "#1E293B", "Dark SessionsCard.Background");
            AssertBrushHex(sessionsCard.BorderBrush, "#334155", "Dark SessionsCard.BorderBrush");
            AssertBrushHex(sessionsGrid.Background, "#1E293B", "Dark SessionsGrid.Background");
            AssertBrushHex(sessionsGrid.HorizontalGridLinesBrush, "#293548", "Dark SessionsGrid.HorizontalGridLinesBrush");
            AssertBrushHex(detailsRoot.Background, "#1E293B", "Dark EventDetailsView.Background");
            AssertBrushHex(connectDialog.Background, "#1E293B", "Dark ConnectDialog.Background");
            AssertBrushHex(dialogConnectBtn.Background, "#15BD94", "Dark ConnectDialog primary button unchanged");
            AssertBrushHex(sessionsHeaderIcon.Stroke, "#14B8A6", "Dark Sessions header icon");
            AssertBrushHex(eventsHeaderIcon.Stroke, "#14B8A6", "Dark Trace events header icon");
            AssertBrushHex(passwordInput.Background, "#1E293B", "Dark PasswordInput.Background");
            AssertBrushHex(passwordInput.CaretBrush, "#E2E8F0", "Dark PasswordInput.CaretBrush");
            AssertBrushHex(optionsDialog.Background, "#1E293B", "Dark TraceOptionsDialog.Background");
            AssertBrushHex(bindsWarning.Foreground, "#FB7185", "Dark BindsWarning (checked)");
            AssertBrushHex(mappingDialog.Background, "#1E293B", "Dark TracePathMappingDialog.Background");
            AssertRowTextForeground(sessionsGrid, 0, "Active", "#34D399", "Dark Active session status");
            AssertRowTextForeground(sessionsGrid, 1, "BLOCKED", "#FB7185", "Dark Blocked session status");
            AssertRowTextForeground(eventsGrid, 0, "SELECT", "#60A5FA", "Dark SELECT event kind");
            AssertRowTextForeground(eventsGrid, 1, "ERROR", "#FB7185", "Dark ERROR event kind");
            AssertVisualTextForeground(detailsView, "SELECT", "#60A5FA", "Dark Details SELECT kind");

            captureBinds.IsChecked = false;
            WpfStaHost.PumpDispatcher();
            AssertBrushHex(bindsWarning.Foreground, "#FBBF24", "Dark BindsWarning (unchecked)");

            // Live switch Dark -> Light back on the exact same open window/control instances.
            ThemeManager.Apply(AppTheme.Light);
            LayoutOpenWindows(mainWindow, connectDialog, optionsDialog, mappingDialog);

            AssertBrushHex(mainWindow.Background, "#EDF1F6", "Restored Light MainWindow.Background");
            AssertBrushHex(toolbarBorder.Background, "#FFFFFF", "Restored Light ToolbarView.Background");
            AssertBrushHex(toolbarBorder.BorderBrush, "#D6DFEA", "Restored Light ToolbarView.BorderBrush");
            AssertBrushHex(connectBtn.Background, "#FFFFFF", "Restored Light ConnectButton.Background");
            AssertBrushHex(connectBtn.BorderBrush, "#D3DCE7", "Restored Light ConnectButton.BorderBrush");
            AssertBrushHex(connectBtn.Foreground, "#182D44", "Restored Light ConnectButton.Foreground");
            AssertBrushHex(footer.Background, "#FFFFFF", "Restored Light Footer.Background");
            AssertBrushHex(sessionsCard.Background, "#FFFFFF", "Restored Light SessionsCard.Background");
            AssertBrushHex(detailsRoot.Background, "#FFFFFF", "Restored Light EventDetailsView.Background");
            AssertBrushHex(connectDialog.Background, "#FFFFFF", "Restored Light ConnectDialog.Background");
            AssertBrushHex(dialogConnectBtn.Background, "#15BD94", "Restored Light ConnectDialog primary button unchanged");
            AssertBrushHex(sessionsHeaderIcon.Stroke, "#0D9488", "Restored Light Sessions header icon");
            AssertBrushHex(eventsHeaderIcon.Stroke, "#0D9488", "Restored Light Trace events header icon");
            AssertBrushHex(optionsDialog.Background, "#FFFFFF", "Restored Light TraceOptionsDialog.Background");
            AssertBrushHex(bindsWarning.Foreground, "#8A570C", "Restored Light BindsWarning (unchecked)");
            AssertBrushHex(mappingDialog.Background, "#FFFFFF", "Restored Light TracePathMappingDialog.Background");
            AssertRowTextForeground(sessionsGrid, 0, "Active", "#066D49", "Restored Light Active session status");
            AssertRowTextForeground(sessionsGrid, 1, "BLOCKED", "#B4283C", "Restored Light Blocked session status");
            AssertRowTextForeground(eventsGrid, 0, "SELECT", "#135DBB", "Restored Light SELECT event kind");
            AssertRowTextForeground(eventsGrid, 1, "ERROR", "#B91E42", "Restored Light ERROR event kind");
            AssertVisualTextForeground(detailsView, "SELECT", "#135DBB", "Restored Light Details SELECT kind");
        }
        finally
        {
            mappingDialog?.Close();
            optionsDialog?.Close();
            connectDialog?.Close();
            mainWindow?.Close();
            vm?.Dispose();
            ThemeManager.Apply(AppTheme.Light);
            SynchronizationContext.SetSynchronizationContext(previousContext);
        }
    }

    public static void TestThemePreferenceStoreDefaultsValidationAndIsolation()
    {
        WpfStaHost.EnsureApplication();
        TestAssert.True(
            !string.Equals(FileThemePreferenceStore.FileName, FileLastConnectionProfileStore.FileName, StringComparison.OrdinalIgnoreCase),
            "Theme preference file must stay separate from last-connection.json.");
        TestAssert.True(
            !string.Equals(FileThemePreferenceStore.FileName, FileTracePathAccessStore.FileName, StringComparison.OrdinalIgnoreCase),
            "Theme preference file must stay separate from trace-path-endpoint-access.json.");

        WithTempDirectory(directory =>
        {
            string path = Path.Combine(directory, FileThemePreferenceStore.FileName);
            var store = new FileThemePreferenceStore(path);

            TestAssert.Equal(AppTheme.Light, store.Load());

            // Round-trip Dark and Light across fresh store instances (restart simulation).
            TestAssert.True(store.TrySave(AppTheme.Dark), "Saving Dark theme should succeed.");
            string darkJson = File.ReadAllText(path);
            TestAssert.True(darkJson.IndexOf("\"theme\"", StringComparison.Ordinal) >= 0, "Saved JSON must include theme key.");
            TestAssert.True(darkJson.IndexOf("Dark", StringComparison.Ordinal) >= 0, "Saved JSON must store Dark.");
            TestAssert.True(darkJson.IndexOf("password", StringComparison.OrdinalIgnoreCase) < 0, "Saved JSON must not contain credentials.");
            TestAssert.True(darkJson.IndexOf("host", StringComparison.OrdinalIgnoreCase) < 0, "Saved JSON must not contain connection fields.");
            TestAssert.True(darkJson.IndexOf("mappings", StringComparison.OrdinalIgnoreCase) < 0, "Saved JSON must not contain trace path mappings.");
            TestAssert.True(darkJson.IndexOf("__type", StringComparison.OrdinalIgnoreCase) < 0, "Saved JSON must not emit serializer type metadata.");
            TestAssert.Equal(AppTheme.Dark, new FileThemePreferenceStore(path).Load());

            // Valid UTF-8 with BOM still restores.
            File.WriteAllText(path, darkJson, new UTF8Encoding(encoderShouldEmitUTF8Identifier: true));
            TestAssert.Equal(AppTheme.Dark, new FileThemePreferenceStore(path).Load());

            TestAssert.True(store.TrySave(AppTheme.Light), "Saving Light theme should succeed.");
            TestAssert.Equal(AppTheme.Light, new FileThemePreferenceStore(path).Load());

            // Invalid/corrupt payloads always fall back to Light without throwing.
            string[] invalidPayloads =
            {
                string.Empty,
                "   \r\n  ",
                "{bad json",
                "[]",
                "null",
                "{}",
                "{\"theme\":\"Dark\"} trailing",
                "{\"theme\":\"dark\"}",
                "{\"theme\":\"HighContrast\"}",
                "{\"theme\":1}",
                "{\"theme\":true}",
                "{\"theme\":null}",
                "{\"theme\":\"Dark\",\"password\":\"S3cret!\"}",
                "{\"theme\":\"Dark\",\"__type\":\"Evil\"}",
                "{\"theme\":\"Light\",\"theme\":\"Dark\"}",
                new string('a', 5000)
            };
            foreach (string payload in invalidPayloads)
            {
                File.WriteAllText(path, payload, new UTF8Encoding(encoderShouldEmitUTF8Identifier: false));
                TestAssert.Equal(AppTheme.Light, store.Load());
            }

            File.WriteAllBytes(path, new byte[] { 0xFF, 0xFE, 0x00, 0x00 });
            TestAssert.Equal(AppTheme.Light, store.Load());

            File.WriteAllBytes(path, new byte[] { 0xEF, 0xBB, 0xBF });
            TestAssert.Equal(AppTheme.Light, store.Load());

            // Unwritable/unreadable targets fail gracefully without throwing.
            string dirTarget = Path.Combine(directory, "as-dir");
            Directory.CreateDirectory(dirTarget);
            TestAssert.True(!new FileThemePreferenceStore(dirTarget).TrySave(AppTheme.Dark), "Directory target must fail TrySave safely.");
            TestAssert.Equal(AppTheme.Light, new FileThemePreferenceStore(dirTarget).Load());

            string parentFile = Path.Combine(directory, "parent-file");
            File.WriteAllText(parentFile, "x");
            string childPath = Path.Combine(parentFile, FileThemePreferenceStore.FileName);
            TestAssert.True(!new FileThemePreferenceStore(childPath).TrySave(AppTheme.Dark), "File parent path must fail TrySave safely.");

            string readOnlyPath = Path.Combine(directory, "readonly-theme.json");
            var readOnlyStore = new FileThemePreferenceStore(readOnlyPath);
            TestAssert.True(readOnlyStore.TrySave(AppTheme.Dark), "Initial write before read-only check should succeed.");
            File.SetAttributes(readOnlyPath, FileAttributes.ReadOnly);
            try
            {
                TestAssert.True(!readOnlyStore.TrySave(AppTheme.Light), "Read-only file must fail TrySave safely.");
                TestAssert.Equal(AppTheme.Dark, readOnlyStore.Load());
            }
            finally
            {
                File.SetAttributes(readOnlyPath, FileAttributes.Normal);
            }

            // Invalid enum rejected.
            TestAssert.True(!store.TrySave((AppTheme)99), "Invalid enum value must fail TrySave safely.");
            var memory = new InMemoryThemePreferenceStore((AppTheme)99);
            TestAssert.Equal(AppTheme.Light, memory.Load());
            TestAssert.True(!memory.TrySave((AppTheme)99), "In-memory store must reject invalid enum.");
            TestAssert.True(memory.TrySave(AppTheme.Dark), "In-memory store should accept Dark.");
            TestAssert.Equal(AppTheme.Dark, memory.Load());
        });

        // Default MainViewModel constructors must stay isolated in memory.
        try
        {
            ThemeManager.Apply(AppTheme.Light);
            using (var first = new MainViewModel())
            {
                TestAssert.Equal(AppTheme.Light, first.LoadThemePreference());
                TestAssert.Equal(AppTheme.Dark, first.ToggleTheme());
                TestAssert.True(!first.HasThemeSaveWarning, "In-memory default store should save without warning.");
                TestAssert.Equal(AppTheme.Dark, first.LoadThemePreference());
            }

            using var second = new MainViewModel();
            TestAssert.Equal(AppTheme.Light, second.LoadThemePreference());
        }
        finally
        {
            ThemeManager.Apply(AppTheme.Light);
        }
    }

    public static void TestThemeToggleButtonAccessibilityAndKeyboardOnSta()
    {
        WpfStaHost.EnsureApplication();
        WithTempDirectory(directory =>
        {
            string path = Path.Combine(directory, FileThemePreferenceStore.FileName);
            var store = new FileThemePreferenceStore(path);
            MainWindow? firstWindow = null;
            MainWindow? restartedWindow = null;
            MainViewModel? firstVm = null;
            MainViewModel? restartedVm = null;

            try
            {
                ThemeManager.Apply(store.Load());
                TestAssert.Equal(AppTheme.Light, ThemeManager.CurrentTheme);

                firstVm = new MainViewModel(themePreferenceStore: store);
                firstWindow = new MainWindow(firstVm);
                LayoutWindowChrome(firstWindow, 1280, 760);

                Border titleBar = RequireTemplatePart<Border>(firstWindow, "TitleBarBorder");
                TextBlock titleText = RequireTemplatePart<TextBlock>(firstWindow, "PART_TitleTextBlock");
                Button toggleBtn = RequireTemplatePart<Button>(firstWindow, "PART_ThemeToggleButton");
                System.Windows.Shapes.Path glyph = RequireTemplatePart<System.Windows.Shapes.Path>(firstWindow, "ThemeToggleGlyphPath");
                Button minimizeBtn = RequireTemplatePart<Button>(firstWindow, "PART_MinimizeButton");
                Button maximizeBtn = RequireTemplatePart<Button>(firstWindow, "PART_MaximizeRestoreButton");
                Button closeBtn = RequireTemplatePart<Button>(firstWindow, "PART_CloseButton");

                TestAssert.Equal(Visibility.Visible, toggleBtn.Visibility);
                TestAssert.True(WindowChrome.GetIsHitTestVisibleInChrome(toggleBtn), "Theme toggle button must be hit-testable in WindowChrome.");
                TestAssert.True(toggleBtn.Focusable && toggleBtn.IsTabStop, "Theme toggle button must be keyboard focusable.");
                TestAssert.True(toggleBtn.FocusVisualStyle is not null, "Theme toggle button must define a focus visual.");
                TestAssert.Equal("Switch to dark mode", toggleBtn.ToolTip as string);
                TestAssert.Equal("Switch to dark mode", AutomationProperties.GetName(toggleBtn));
                TestAssert.True(!string.IsNullOrWhiteSpace(AutomationProperties.GetHelpText(toggleBtn)), "Theme toggle must define HelpText.");
                TestAssert.True(ReferenceEquals(glyph.Data, Application.Current.Resources["IconMoon"]), "Light theme must show moon icon.");

                AssertTitleBarTogglePlacement(titleBar, titleText, toggleBtn, minimizeBtn, maximizeBtn, closeBtn, "1280x760");
                LayoutWindowChrome(firstWindow, 760, 460);
                AssertTitleBarTogglePlacement(titleBar, titleText, toggleBtn, minimizeBtn, maximizeBtn, closeBtn, "760x460");

                // Invoke button via UI Automation (keyboard/screen-reader activation path).
                InvokeButton(toggleBtn);
                TestAssert.Equal(AppTheme.Dark, ThemeManager.CurrentTheme);
                TestAssert.Equal("Switch to light mode", toggleBtn.ToolTip as string);
                TestAssert.Equal("Switch to light mode", AutomationProperties.GetName(toggleBtn));
                TestAssert.True(ReferenceEquals(glyph.Data, Application.Current.Resources["IconSun"]), "Dark theme must show sun icon.");
                TestAssert.True(!firstVm.HasThemeSaveWarning, "Saving to writable isolated file must succeed without warning.");
                TestAssert.Equal(AppTheme.Dark, new FileThemePreferenceStore(path).Load());

                // Direct ThemeManager.Apply keeps toggle button synced via ThemeChanged event.
                ThemeManager.Apply(AppTheme.Light);
                TestAssert.Equal("Switch to dark mode", toggleBtn.ToolTip as string);
                TestAssert.Equal("Switch to dark mode", AutomationProperties.GetName(toggleBtn));
                TestAssert.True(ReferenceEquals(glyph.Data, Application.Current.Resources["IconMoon"]), "Direct Light apply must restore moon icon.");

                // Switch back to Dark via button, close window, verify closed window unsubscribed cleanly.
                InvokeButton(toggleBtn);
                TestAssert.Equal(AppTheme.Dark, new FileThemePreferenceStore(path).Load());
                firstWindow.Close();
                firstWindow = null;
                firstVm = null;

                // Applying theme after close must not throw or leave stale handlers.
                ThemeManager.Apply(AppTheme.Light);

                // Restart simulation: restore from isolated store BEFORE constructing/showing MainWindow.
                var restartedStore = new FileThemePreferenceStore(path);
                ThemeManager.Apply(restartedStore.Load());
                restartedVm = new MainViewModel(themePreferenceStore: restartedStore);
                restartedWindow = new MainWindow(restartedVm);
                LayoutWindowChrome(restartedWindow, 1280, 760);

                Button restartedToggle = RequireTemplatePart<Button>(restartedWindow, "PART_ThemeToggleButton");
                System.Windows.Shapes.Path restartedGlyph = RequireTemplatePart<System.Windows.Shapes.Path>(restartedWindow, "ThemeToggleGlyphPath");
                TestAssert.Equal(AppTheme.Dark, ThemeManager.CurrentTheme);
                AssertBrushHex(restartedWindow.Background, "#0F172A", "Restarted Dark MainWindow.Background");
                TestAssert.Equal("Switch to light mode", restartedToggle.ToolTip as string);
                TestAssert.Equal("Switch to light mode", AutomationProperties.GetName(restartedToggle));
                TestAssert.True(ReferenceEquals(restartedGlyph.Data, Application.Current.Resources["IconSun"]), "Restarted Dark window must initialize with sun icon.");
            }
            finally
            {
                restartedWindow?.Close();
                firstWindow?.Close();
                restartedVm?.Dispose();
                firstVm?.Dispose();
                ThemeManager.Apply(AppTheme.Light);
            }
        });
    }

    public static void TestThemeToggleFailedWriteAppliesForSessionAndWarnsGracefullyOnSta()
    {
        WpfStaHost.EnsureApplication();
        WithTempDirectory(directory =>
        {
            var failingStore = new ThrowingOrFailingThemeStore(AppTheme.Light) { FailSave = true };
            string readOnlyPath = Path.Combine(directory, "readonly-theme.json");
            var seedStore = new FileThemePreferenceStore(readOnlyPath);
            TestAssert.True(seedStore.TrySave(AppTheme.Light), "Initial theme file creation should succeed.");
            string originalContent = File.ReadAllText(readOnlyPath);
            File.SetAttributes(readOnlyPath, FileAttributes.ReadOnly);

            MainWindow? window = null;
            MainViewModel? vm = null;
            try
            {
                ThemeManager.Apply(AppTheme.Light);
                vm = new MainViewModel(themePreferenceStore: failingStore);
                window = new MainWindow(vm);
                LayoutWindowChrome(window, 1280, 760);

                Button toggleBtn = RequireTemplatePart<Button>(window, "PART_ThemeToggleButton");
                Border noticeBanner = WpfStaHost.RequireControl<Border>(window, "NoticeBanner");
                TextBlock noticeText = WpfStaHost.RequireControl<TextBlock>(window, "NoticeTextBlock");

                InvokeButton(toggleBtn);
                TestAssert.Equal(AppTheme.Dark, ThemeManager.CurrentTheme);
                AssertBrushHex(window.Background, "#0F172A", "Failed save must still apply Dark for current session.");
                TestAssert.True(vm.HasThemeSaveWarning, "Failed save must set ThemeSaveWarning.");
                TestAssert.Equal(Visibility.Visible, noticeBanner.Visibility);
                TestAssert.True(
                    noticeText.Text.IndexOf("could not save", StringComparison.OrdinalIgnoreCase) >= 0,
                    "Failed save notice must honestly inform the user.");
                TestAssert.Equal(AppTheme.Light, failingStore.StoredTheme);

                // Recovery: next toggle succeeds and clears warning.
                failingStore.FailSave = false;
                InvokeButton(toggleBtn);
                TestAssert.Equal(AppTheme.Light, ThemeManager.CurrentTheme);
                TestAssert.Equal(AppTheme.Light, failingStore.StoredTheme);
                TestAssert.True(!vm.HasThemeSaveWarning, "Successful save must clear ThemeSaveWarning.");

                // Read-only real file target also leaves existing file intact.
                using var readOnlyVm = new MainViewModel(themePreferenceStore: new FileThemePreferenceStore(readOnlyPath));
                TestAssert.Equal(AppTheme.Dark, readOnlyVm.SetTheme(AppTheme.Dark));
                TestAssert.True(readOnlyVm.HasThemeSaveWarning, "Read-only file save failure must set warning.");
                TestAssert.Equal(originalContent, File.ReadAllText(readOnlyPath));
            }
            finally
            {
                window?.Close();
                vm?.Dispose();
                if (File.Exists(readOnlyPath))
                {
                    File.SetAttributes(readOnlyPath, FileAttributes.Normal);
                }

                ThemeManager.Apply(AppTheme.Light);
            }
        });
    }

    public static void TestThemeTogglePreservesActiveConnectionLiveCaptureFiltersAndSelectionsOnSta()
    {
        WpfStaHost.EnsureApplication();
        SynchronizationContext? previousContext = SynchronizationContext.Current;
        SynchronizationContext.SetSynchronizationContext(
            new DispatcherSynchronizationContext(Dispatcher.CurrentDispatcher));

        MainWindow? mainWindow = null;
        MainViewModel? vm = null;
        ConnectDialog? connectDialog = null;
        TraceOptionsDialog? optionsDialog = null;
        TracePathMappingDialog? mappingDialog = null;

        try
        {
            ThemeManager.Apply(AppTheme.Light);

            var identity = new DatabaseIdentity("TESTDB", "INST1", "19.21.0.0.0");
            const string tracePath = "/u01/trace/ora_42.trc";
            byte[] pre = Encoding.UTF8.GetBytes(new string('A', 280) + "\r\n");
            byte[] liveBytes = Encoding.UTF8.GetBytes(
                "PARSING IN CURSOR #1 len=25 dep=0 uid=1 oct=3 lid=1 tim=1 hv=1 ad='0' sqlid='live1'\r\n" +
                "select 'row' from t_live\r\n" +
                "END OF STMT\r\n" +
                "EXEC #1:c=2,e=25,r=1\r\n");
            byte[] current = pre;
            var fileIdentity = new TraceFileIdentity(1, 5001);
            bool serverEnabled = false;

            var source = new FakeTraceFileSource();
            source.SetOpenHandler((_, _) => TraceFileOpenResult.Opened(source.CreateHandle(current, fileIdentity)));
            var probe = new FakeTraceFileProbe((_, _) => TraceFileProbeResult.Accessible(pre.Length));
            var policy = new TracePathAccessPolicy(false, new[] { TracePathMapping.Create("/u01/trace", @"Z:\trace") });
            var connection = new FakeOracleConnection(
                identity,
                _ => Task.FromResult<IReadOnlyList<OracleSessionInfo>>(new[]
                {
                    new OracleSessionInfo(42, 1001, "APP_USER", "ws-1", "app.exe", "ACTIVE", "sql42", serverEnabled ? "ENABLED" : "DISABLED", tracePath, "DEDICATED"),
                    new OracleSessionInfo(55, 2002, "OTHER", "ws-2", "other.exe", "INACTIVE", "sql55", "DISABLED", null, "DEDICATED")
                }),
                (_, _) => Task.FromResult(new SessionServerSnapshot(
                    identity,
                    new[]
                    {
                        new OracleSessionStateRow(42, 1001, "USER", "DEDICATED", "APP_USER", "ws-1", "app.exe", "ACTIVE", "sql42", serverEnabled ? "ENABLED" : "DISABLED", tracePath)
                    })),
                (_, _, _, _, _) => { serverEnabled = true; return Task.CompletedTask; },
                (_, _, _) => { serverEnabled = false; return Task.CompletedTask; });

            var pollGate = new AsyncManualResetGate();
            var themeStore = new InMemoryThemePreferenceStore();
            vm = new MainViewModel(
                new FakeOracleConnector((_, _) => Task.FromResult<IOracleDatabaseConnection>(connection)),
                probe,
                source,
                livePollDelayAsync: (_, ct) => pollGate.WaitNextAsync(ct),
                livePollInterval: TimeSpan.FromMilliseconds(5),
                themePreferenceStore: themeStore);

            mainWindow = new MainWindow(vm);
            connectDialog = new ConnectDialog();
            optionsDialog = new TraceOptionsDialog(new TraceOptions());
            mappingDialog = new TracePathMappingDialog(Array.Empty<TracePathMapping>());
            LayoutWindowChrome(mainWindow, 1280, 900);
            LayoutOpenWindows(mainWindow, connectDialog, optionsDialog, mappingDialog);

            WaitOnDispatcher(vm.ConnectAsync(SyntheticConnectionData.CreateSettings(), TimeSpan.FromSeconds(2)));
            WaitOnDispatcher(vm.ApplyTracePathPolicyAsync(policy));
            WaitOnDispatcher(vm.LastRefreshTask);

            vm.SessionsPanel.SelectedSession = vm.Sessions[0];
            vm.SessionsPanel.SessionSearchText = "APP_USER";
            TestAssert.Equal(TraceControlOperationStatus.Started, WaitOnDispatcher(vm.StartTraceAsync()).Status);

            current = Combine(pre, liveBytes);
            pollGate.ReleaseOne();
            PumpUntil(() => vm.TraceEvents.Count == 3, 2000, "Expected 3 live events before theme toggle.");

            vm.TraceEventsPanel.EventSearchText = "t_live";
            TraceEventRow? selectedEvent = null;
            foreach (object item in vm.TraceEventsPanel.TraceEventsView)
            {
                if (item is TraceEventRow row)
                {
                    selectedEvent = row;
                    break;
                }
            }

            TestAssert.True(selectedEvent is not null, "Filtered live events must contain at least one matching row.");
            vm.TraceEventsPanel.SelectedEvent = selectedEvent;
            vm.EventDetailsPanel.DetailsTabIndex = 1; // Raw trace tab
            LayoutOpenWindows(mainWindow, connectDialog, optionsDialog, mappingDialog);

            long captureInstanceId = vm.TraceController.TraceInstanceId;
            long liveCaptureId = vm.LiveStreamSnapshot!.CaptureId;
            SessionRow selectedSession = vm.SessionsPanel.SelectedSession!;
            string connectionStatus = vm.ConnectionStatusText;
            Button toggleBtn = RequireTemplatePart<Button>(mainWindow, "PART_ThemeToggleButton");
            SessionsView sessionsView = WpfStaHost.RequireControl<SessionsView>(mainWindow, "SessionsView");
            TraceEventsView eventsView = FindLogicalDescendant<TraceEventsView>(mainWindow)
                ?? throw new Exception("MainWindow must contain TraceEventsView.");
            EventDetailsView detailsView = WpfStaHost.RequireControl<EventDetailsView>(mainWindow, "EventDetailsView");
            DataGrid sessionsGrid = WpfStaHost.RequireControl<DataGrid>(sessionsView, "SessionsDataGrid");
            DataGrid eventsGrid = WpfStaHost.RequireControl<DataGrid>(eventsView, "TraceEventsDataGrid");
            TextBox rawEventBox = WpfStaHost.RequireControl<TextBox>(detailsView, "RawEventTextBox");

            // Toggle Light -> Dark via title bar button while live capture and filters are active.
            InvokeButton(toggleBtn);
            LayoutOpenWindows(mainWindow, connectDialog, optionsDialog, mappingDialog);

            TestAssert.Equal(AppTheme.Dark, ThemeManager.CurrentTheme);
            TestAssert.Equal(AppTheme.Dark, themeStore.Load());
            TestAssert.True(vm.IsConnected, "Connection must remain open across theme switch.");
            TestAssert.Equal(connectionStatus, vm.ConnectionStatusText);
            TestAssert.Equal(TraceControlPhase.Tracing, vm.TraceController.Phase);
            TestAssert.Equal(captureInstanceId, vm.TraceController.TraceInstanceId);
            TestAssert.Equal(liveCaptureId, vm.LiveStreamSnapshot!.CaptureId);
            TestAssert.Equal("APP_USER", vm.SessionsPanel.SessionSearchText);
            TestAssert.True(ReferenceEquals(selectedSession, vm.SessionsPanel.SelectedSession), "Selected session must be preserved.");
            TestAssert.Equal("t_live", vm.TraceEventsPanel.EventSearchText);
            TestAssert.True(ReferenceEquals(selectedEvent, vm.TraceEventsPanel.SelectedEvent), "Selected trace event must be preserved.");
            TestAssert.Equal(1, vm.EventDetailsPanel.DetailsTabIndex);

            AssertBrushHex(mainWindow.Background, "#0F172A", "Dark MainWindow.Background during live capture");
            AssertBrushHex(rawEventBox.Background, "#0F172A", "Dark RawEventTextBox.Background");
            AssertBrushHex(rawEventBox.Foreground, "#E2E8F0", "Dark RawEventTextBox.Foreground");
            AssertBrushHex(rawEventBox.SelectionBrush, "#60A5FA", "Dark RawEventTextBox.SelectionBrush");
            DataGridRow selectedSessionRow = RealizeRow(sessionsGrid, 0, "Dark selected session row");
            AssertBrushHex(selectedSessionRow.Background, "#1E3A5F", "Dark selected session row background");
            AssertBrushHex(selectedSessionRow.Foreground, "#DBEAFE", "Dark selected session row foreground");
            AssertBrushHex(selectedSessionRow.BorderBrush, "#60A5FA", "Dark selected session row border");
            DataGridRow selectedEventRow = RealizeRow(eventsGrid, 0, "Dark selected event row");
            AssertBrushHex(selectedEventRow.Background, "#1E3A5F", "Dark selected event row background");

            // Toggle Dark -> Light back and verify state + colors restored.
            InvokeButton(toggleBtn);
            LayoutOpenWindows(mainWindow, connectDialog, optionsDialog, mappingDialog);

            TestAssert.Equal(AppTheme.Light, ThemeManager.CurrentTheme);
            TestAssert.Equal(AppTheme.Light, themeStore.Load());
            TestAssert.True(vm.IsConnected, "Connection must remain open after restoring Light.");
            TestAssert.Equal(TraceControlPhase.Tracing, vm.TraceController.Phase);
            TestAssert.Equal(captureInstanceId, vm.TraceController.TraceInstanceId);
            TestAssert.Equal("APP_USER", vm.SessionsPanel.SessionSearchText);
            TestAssert.Equal("t_live", vm.TraceEventsPanel.EventSearchText);
            TestAssert.Equal(1, vm.EventDetailsPanel.DetailsTabIndex);
            TestAssert.True(ReferenceEquals(selectedSession, vm.SessionsPanel.SelectedSession), "Selected session must stay preserved.");
            TestAssert.True(ReferenceEquals(selectedEvent, vm.TraceEventsPanel.SelectedEvent), "Selected trace event must stay preserved.");
            AssertBrushHex(mainWindow.Background, "#EDF1F6", "Restored Light MainWindow.Background");
            AssertBrushHex(rawEventBox.Background, "#F7F9FC", "Restored Light RawEventTextBox.Background");
            AssertBrushHex(rawEventBox.SelectionBrush, "#207AF0", "Restored Light RawEventTextBox.SelectionBrush");

            // Stop capture cleanly before closing window.
            TestAssert.Equal(TraceControlOperationStatus.Stopped, WaitOnDispatcher(vm.StopTraceAsync()).Status);
        }
        finally
        {
            mappingDialog?.Close();
            optionsDialog?.Close();
            connectDialog?.Close();
            mainWindow?.Close();
            vm?.Dispose();
            ThemeManager.Apply(AppTheme.Light);
            SynchronizationContext.SetSynchronizationContext(previousContext);
        }
    }

    public static void TestThemeMenusPopupsInputsAndFocusStylesUpdateOnSta()
    {
        WpfStaHost.EnsureApplication();
        SynchronizationContext? previousContext = SynchronizationContext.Current;
        SynchronizationContext.SetSynchronizationContext(
            new DispatcherSynchronizationContext(Dispatcher.CurrentDispatcher));

        WithTempDirectory(directory =>
        {
            string syntheticTracePath = Path.Combine(directory, "theme_menu_export.trc");
            File.WriteAllText(
                syntheticTracePath,
                "EXEC #1:c=1,e=10,r=1\r\n",
                new UTF8Encoding(encoderShouldEmitUTF8Identifier: false));

            MainViewModel? vm = null;
            MainWindow? window = null;
            ConnectDialog? connectDialog = null;
            Window? popupHostWindow = null;
            try
            {
                ThemeManager.Apply(AppTheme.Light);
                vm = new MainViewModel();
                window = new MainWindow(vm);
                connectDialog = new ConnectDialog();
                LayoutWindowChrome(window, 1280, 760);
                LayoutWindow(connectDialog, 430, 480);

                ToolbarView toolbar = FindLogicalDescendant<ToolbarView>(window)
                    ?? throw new Exception("MainWindow must contain ToolbarView.");
                SessionsView sessionsView = WpfStaHost.RequireControl<SessionsView>(window, "SessionsView");
                Button exportBtn = WpfStaHost.RequireControl<Button>(toolbar, "ExportButton");
                ContextMenu exportMenu = exportBtn.ContextMenu ?? throw new Exception("ExportButton must have ExportMenu.");
                MenuItem exportMenuItem = (MenuItem)exportMenu.Items[0];
                MenuItem exportCsvMenuItem = (MenuItem)exportMenu.Items[1];
                MenuItem exportSqlMenuItem = (MenuItem)exportMenu.Items[2];
                ComboBox statusCombo = WpfStaHost.RequireControl<ComboBox>(sessionsView, "SessionStatusComboBox");
                TextBox hostBox = WpfStaHost.RequireControl<TextBox>(connectDialog, "HostTextBox");
                PasswordBox passwordBox = WpfStaHost.RequireControl<PasswordBox>(connectDialog, "PasswordInput");
                var toolTip = new ToolTip { Content = "Sample action tooltip" };
                var separator = new Separator
                {
                    Style = Application.Current.TryFindResource(MenuItem.SeparatorStyleKey) as Style
                };
                var toolTipHost = new Border { ToolTip = toolTip };
                popupHostWindow = new Window
                {
                    Content = new StackPanel
                    {
                        Children = { toolTipHost, separator }
                    }
                };
                LayoutWindow(popupHostWindow, 200, 100);

                statusCombo.ApplyTemplate();
                var popup = statusCombo.Template?.FindName("Popup", statusCombo) as Popup
                    ?? throw new Exception("FilterComboBoxStyle must define Popup.");
                var popupRoot = popup.Child as FrameworkElement
                    ?? throw new Exception("FilterComboBoxStyle Popup must contain a child element.");

                void LayoutPopups()
                {
                    exportMenu.ApplyTemplate();
                    exportMenuItem.ApplyTemplate();
                    exportCsvMenuItem.ApplyTemplate();
                    exportSqlMenuItem.ApplyTemplate();
                    toolTip.ApplyTemplate();
                    separator.ApplyTemplate();
                    separator.Measure(new Size(120, 10));
                    separator.Arrange(new Rect(0, 0, 120, 10));
                    separator.UpdateLayout();
                    hostBox.ApplyTemplate();
                    passwordBox.ApplyTemplate();
                    popupRoot.Measure(new Size(200, 200));
                    popupRoot.Arrange(new Rect(0, 0, 200, 200));
                    popupRoot.UpdateLayout();
                    WpfStaHost.PumpDispatcher();
                }

                ToolbarViewModel expectedToolbar = vm.Toolbar;
                void AssertExportMenuItemBindingsActive()
                {
                    TestAssert.True(
                        ReferenceEquals(exportMenu.DataContext, expectedToolbar),
                        "ExportMenu must keep DataContext synced to ToolbarViewModel.");
                    foreach (MenuItem item in new[] { exportMenuItem, exportCsvMenuItem, exportSqlMenuItem })
                    {
                        System.Windows.Data.BindingExpression? binding =
                            System.Windows.Data.BindingOperations.GetBindingExpression(item, UIElement.IsEnabledProperty);
                        TestAssert.True(
                            binding is not null && binding.Status == System.Windows.Data.BindingStatus.Active,
                            "Export MenuItem '" + item.Header + "' must keep an active IsEnabled binding.");
                    }
                }

                // Light initial state: no trace source loaded -> Export button and menu items legitimately disabled.
                LayoutPopups();
                AssertExportMenuItemBindingsActive();
                TestAssert.True(
                    !exportBtn.IsEnabled && !exportMenuItem.IsEnabled && !exportCsvMenuItem.IsEnabled && !exportSqlMenuItem.IsEnabled,
                    "Export button and menu items must start disabled without a trace source.");
                AssertBrushHex(toolTip.Background, "#FFFFFF", "Light ToolTip.Background");
                AssertBrushHex(toolTip.BorderBrush, "#D3DCE7", "Light ToolTip.BorderBrush");
                AssertBrushHex(toolTip.Foreground, "#182D44", "Light ToolTip.Foreground");
                AssertBrushHex(exportMenu.Background, "#FFFFFF", "Light ExportMenu.Background");
                AssertBrushHex(exportMenu.BorderBrush, "#DCE3EC", "Light ExportMenu.BorderBrush");
                AssertBrushHex(exportMenuItem.Foreground, "#8A9CB0", "Light disabled ExportMenuItem.Foreground");
                AssertBrushHex(exportCsvMenuItem.Foreground, "#8A9CB0", "Light disabled ExportCsvMenuItem.Foreground");
                AssertBrushHex(exportSqlMenuItem.Foreground, "#8A9CB0", "Light disabled ExportSqlMenuItem.Foreground");
                AssertBrushHex(hostBox.Background, "#FFFFFF", "Light DialogTextBox.Background");
                AssertBrushHex(hostBox.SelectionBrush, "#207AF0", "Light DialogTextBox.SelectionBrush");
                AssertBrushHex(passwordBox.SelectionBrush, "#207AF0", "Light PasswordBox.SelectionBrush");
                AssertResourceBrushHex("FocusRingBrush", "#549CFF");
                AssertBrushHex(Application.Current.TryFindResource(SystemColors.ControlBrushKey), "#F5F7FB", "Light ScrollViewer corner ControlBrushKey");
                AssertPopupBorderBrush(popupRoot, "#FFFFFF", "#DCE3EC", "Light ComboBox Popup");
                TestAssert.True(VisualTreeHelper.GetChildrenCount(separator) == 1 && VisualTreeHelper.GetChild(separator, 0) is Border,
                    "Separator template must render a flat Border.");
                AssertBrushHex(((Border)VisualTreeHelper.GetChild(separator, 0)).Background, "#DCE3EC", "Light Separator.Background");

                // Light enabled state via legitimate synthetic offline .trc load on the same control instances.
                OfflineTraceLoadResult loaded = WaitOnDispatcher(vm.OpenTraceFileAsync(syntheticTracePath));
                TestAssert.Equal(OfflineTraceLoadStatus.Completed, loaded.Status);
                LayoutPopups();
                AssertExportMenuItemBindingsActive();
                TestAssert.True(
                    exportBtn.IsEnabled && exportMenuItem.IsEnabled && exportCsvMenuItem.IsEnabled && exportSqlMenuItem.IsEnabled,
                    "Export button and menu items must enable after loading a synthetic offline .trc file.");
                AssertBrushHex(exportMenuItem.Foreground, "#182D44", "Light enabled ExportMenuItem.Foreground");
                AssertBrushHex(exportCsvMenuItem.Foreground, "#182D44", "Light enabled ExportCsvMenuItem.Foreground");
                AssertBrushHex(exportSqlMenuItem.Foreground, "#182D44", "Light enabled ExportSqlMenuItem.Foreground");

                // Dark enabled state after live theme switch on the same control instances.
                ThemeManager.Apply(AppTheme.Dark);
                LayoutPopups();
                AssertExportMenuItemBindingsActive();
                TestAssert.Equal(0, exportMenu.Resources.MergedDictionaries.Count);
                TestAssert.Equal(0, toolTip.Resources.MergedDictionaries.Count);
                TestAssert.True(
                    exportBtn.IsEnabled && exportMenuItem.IsEnabled && exportCsvMenuItem.IsEnabled && exportSqlMenuItem.IsEnabled,
                    "Export button and menu items must remain enabled after switching to Dark.");
                AssertBrushHex(toolTip.Background, "#1E293B", "Dark ToolTip.Background");
                AssertBrushHex(toolTip.BorderBrush, "#334155", "Dark ToolTip.BorderBrush");
                AssertBrushHex(toolTip.Foreground, "#E2E8F0", "Dark ToolTip.Foreground");
                AssertBrushHex(exportMenu.Background, "#1E293B", "Dark ExportMenu.Background");
                AssertBrushHex(exportMenu.BorderBrush, "#334155", "Dark ExportMenu.BorderBrush");
                AssertBrushHex(exportMenuItem.Foreground, "#E2E8F0", "Dark enabled ExportMenuItem.Foreground");
                AssertBrushHex(exportCsvMenuItem.Foreground, "#E2E8F0", "Dark enabled ExportCsvMenuItem.Foreground");
                AssertBrushHex(exportSqlMenuItem.Foreground, "#E2E8F0", "Dark enabled ExportSqlMenuItem.Foreground");
                AssertBrushHex(hostBox.Background, "#1E293B", "Dark DialogTextBox.Background");
                AssertBrushHex(hostBox.BorderBrush, "#334155", "Dark DialogTextBox.BorderBrush");
                AssertBrushHex(hostBox.Foreground, "#E2E8F0", "Dark DialogTextBox.Foreground");
                AssertBrushHex(hostBox.CaretBrush, "#E2E8F0", "Dark DialogTextBox.CaretBrush");
                AssertBrushHex(hostBox.SelectionBrush, "#60A5FA", "Dark DialogTextBox.SelectionBrush");
                AssertBrushHex(passwordBox.SelectionBrush, "#60A5FA", "Dark PasswordBox.SelectionBrush");
                AssertResourceBrushHex("FocusRingBrush", "#60A5FA");
                AssertBrushHex(Application.Current.TryFindResource(SystemColors.ControlBrushKey), "#1E293B", "Dark ScrollViewer corner ControlBrushKey");
                AssertPopupBorderBrush(popupRoot, "#1E293B", "#334155", "Dark ComboBox Popup");

                // Confirm implicit TextBox, ContextMenu, MenuItem, ToolTip, and Separator styles are registered.
                TestAssert.True(Application.Current.Resources[typeof(ContextMenu)] is Style, "Implicit ContextMenu style must be registered.");
                TestAssert.True(Application.Current.Resources[typeof(MenuItem)] is Style, "Implicit MenuItem style must be registered.");
                TestAssert.True(Application.Current.Resources[typeof(ToolTip)] is Style, "Implicit ToolTip style must be registered.");
                TestAssert.True(Application.Current.Resources[typeof(TextBox)] is Style, "Implicit TextBox style must be registered.");
                TestAssert.True(Application.Current.Resources[MenuItem.SeparatorStyleKey] is Style, "MenuItem separator style must be registered.");
                TestAssert.True(VisualTreeHelper.GetChildrenCount(separator) == 1 && VisualTreeHelper.GetChild(separator, 0) is Border,
                    "Separator template must render a flat Border.");
                AssertBrushHex(((Border)VisualTreeHelper.GetChild(separator, 0)).Background, "#334155", "Dark Separator.Background");

                // Dark disabled state via clearing the synthetic trace source on the same control instances.
                vm.ClearSelectedTraceFile();
                LayoutPopups();
                AssertExportMenuItemBindingsActive();
                TestAssert.True(
                    !exportBtn.IsEnabled && !exportMenuItem.IsEnabled && !exportCsvMenuItem.IsEnabled && !exportSqlMenuItem.IsEnabled,
                    "Export button and menu items must disable after clearing the trace source.");
                AssertBrushHex(exportMenuItem.Foreground, "#64748B", "Dark disabled ExportMenuItem.Foreground");
                AssertBrushHex(exportCsvMenuItem.Foreground, "#64748B", "Dark disabled ExportCsvMenuItem.Foreground");
                AssertBrushHex(exportSqlMenuItem.Foreground, "#64748B", "Dark disabled ExportSqlMenuItem.Foreground");

                // Switch Dark -> Light while disabled on the same control instances to confirm detached popup disabled state updates live.
                ThemeManager.Apply(AppTheme.Light);
                LayoutPopups();
                AssertExportMenuItemBindingsActive();
                TestAssert.Equal(0, exportMenu.Resources.MergedDictionaries.Count);
                TestAssert.Equal(0, toolTip.Resources.MergedDictionaries.Count);
                AssertBrushHex(exportMenu.Background, "#FFFFFF", "Restored Light ExportMenu.Background");
                AssertBrushHex(exportMenu.BorderBrush, "#DCE3EC", "Restored Light ExportMenu.BorderBrush");
                AssertBrushHex(exportMenuItem.Foreground, "#8A9CB0", "Restored Light disabled ExportMenuItem.Foreground");
                AssertBrushHex(exportCsvMenuItem.Foreground, "#8A9CB0", "Restored Light disabled ExportCsvMenuItem.Foreground");
                AssertBrushHex(exportSqlMenuItem.Foreground, "#8A9CB0", "Restored Light disabled ExportSqlMenuItem.Foreground");
                AssertBrushHex(toolTip.Background, "#FFFFFF", "Restored Light ToolTip.Background");
                AssertPopupBorderBrush(popupRoot, "#FFFFFF", "#DCE3EC", "Restored Light ComboBox Popup");

                // Confirm all focus visual styles dynamically reference FocusRingBrush.
                foreach (string styleKey in new[] { "FocusRingStyle", "FocusRingTightStyle", "TitleBarButtonFocusVisualStyle" })
                {
                    var style = Application.Current.Resources[styleKey] as Style
                        ?? throw new Exception("Missing focus visual style '" + styleKey + "'.");
                    var templateSetter = style.Setters[0] as Setter
                        ?? throw new Exception(styleKey + " must define a Template setter.");
                    TestAssert.True(templateSetter.Value is ControlTemplate, styleKey + " must define a ControlTemplate.");
                }
            }
            finally
            {
                popupHostWindow?.Close();
                connectDialog?.Close();
                window?.Close();
                vm?.Dispose();
                ThemeManager.Apply(AppTheme.Light);
                SynchronizationContext.SetSynchronizationContext(previousContext);
            }
        });
    }

    private static void AssertPopupBorderBrush(FrameworkElement popupRoot, string expectedBg, string expectedBorder, string context)
    {
        var grid = popupRoot as Grid
            ?? throw new Exception(context + " expected Grid popup root.");
        Border? surface = null;
        for (int i = grid.Children.Count - 1; i >= 0; i--)
        {
            if (grid.Children[i] is Border border)
            {
                surface = border;
                break;
            }
        }

        TestAssert.True(surface is not null, context + " should contain a popup surface Border.");
        AssertBrushHex(surface!.Background, expectedBg, context + " Background");
        AssertBrushHex(surface.BorderBrush, expectedBorder, context + " BorderBrush");
    }

    private static void AssertTitleBarTogglePlacement(
        Border titleBar,
        TextBlock titleText,
        Button toggleBtn,
        Button minimizeBtn,
        Button maximizeBtn,
        Button closeBtn,
        string context)
    {
        Rect toggleRect = GetBoundsRelativeTo(toggleBtn, titleBar);
        Rect titleRect = GetBoundsRelativeTo(titleText, titleBar);
        Rect minRect = GetBoundsRelativeTo(minimizeBtn, titleBar);
        Rect maxRect = GetBoundsRelativeTo(maximizeBtn, titleBar);
        Rect closeRect = GetBoundsRelativeTo(closeBtn, titleBar);

        TestAssert.True(toggleRect.Width >= 35.0 && toggleRect.Height >= 34.0, context + ": theme toggle must render with full hit target.");
        TestAssert.True(toggleRect.Right <= minRect.Left + 0.5, context + ": theme toggle must sit immediately before Minimize.");
        AssertNoRectOverlap(titleRect, toggleRect, context + " title vs theme toggle");
        AssertNoRectOverlap(toggleRect, minRect, context + " theme toggle vs Minimize");
        AssertNoRectOverlap(toggleRect, maxRect, context + " theme toggle vs Maximize");
        AssertNoRectOverlap(toggleRect, closeRect, context + " theme toggle vs Close");
    }

    private static Rect GetBoundsRelativeTo(FrameworkElement element, Visual ancestor) =>
        element.TransformToAncestor(ancestor)
            .TransformBounds(new Rect(0, 0, element.ActualWidth, element.ActualHeight));

    private static void AssertNoRectOverlap(Rect a, Rect b, string context)
    {
        Rect overlap = Rect.Intersect(a, b);
        TestAssert.True(
            overlap.IsEmpty || overlap.Width <= 0.5 || overlap.Height <= 0.5,
            context + " overlap detected: " + a + " vs " + b + ".");
    }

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

    private static void LayoutWindowChrome(Window window, double width, double height)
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

    private static void WithTempDirectory(Action<string> action)
    {
        string directory = Path.Combine(Path.GetTempPath(), "aot-issue56-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(directory);
        try
        {
            action(directory);
        }
        finally
        {
            if (Directory.Exists(directory))
            {
                Directory.Delete(directory, recursive: true);
            }
        }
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

    private sealed class ThrowingOrFailingThemeStore : IThemePreferenceStore
    {
        public ThrowingOrFailingThemeStore(AppTheme initial)
        {
            StoredTheme = initial;
        }

        public AppTheme StoredTheme { get; private set; }
        public bool FailSave { get; set; }

        public AppTheme Load() => StoredTheme;

        public bool TrySave(AppTheme theme)
        {
            if (FailSave)
            {
                throw new IOException("simulated theme write failure");
            }

            StoredTheme = theme;
            return true;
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

    private static void AssertUnrelatedResourcesPreserved(
        ResourceDictionary appResources,
        string directKey,
        string mergedKey,
        List<ResourceDictionary> expectedMerged)
    {
        TestAssert.Equal("direct-keep", appResources[directKey]);
        TestAssert.Equal("keep-me", appResources[mergedKey]);

        var actualMerged = new List<ResourceDictionary>();
        foreach (ResourceDictionary dict in appResources.MergedDictionaries)
        {
            if (!ThemeManager.IsThemeDictionary(dict))
            {
                actualMerged.Add(dict);
            }
        }

        TestAssert.Equal(expectedMerged.Count, actualMerged.Count);
        for (int i = 0; i < expectedMerged.Count; i++)
        {
            TestAssert.True(
                ReferenceEquals(expectedMerged[i], actualMerged[i]),
                "Unrelated merged dictionary at index " + i + " must be preserved.");
        }
    }

    private static void AssertDictionaryBrushHex(ResourceDictionary dictionary, string key, string expectedHex)
    {
        TestAssert.True(dictionary.Contains(key), "Dictionary must contain key '" + key + "'.");
        AssertBrushHex(dictionary[key], expectedHex, key);
    }

    private static void AssertResourceBrushHex(string key, string expectedHex) =>
        AssertBrushHex(Application.Current.TryFindResource(key), expectedHex, key);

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

    private static void AssertRowTextForeground(
        DataGrid grid,
        int rowIndex,
        string expectedText,
        string expectedHex,
        string context)
    {
        DataGridRow row = RealizeRow(grid, rowIndex, context);
        AssertVisualTextForeground(row, expectedText, expectedHex, context);
    }

    private static DataGridRow RealizeRow(DataGrid grid, int rowIndex, string context)
    {
        TestAssert.True(
            rowIndex >= 0 && rowIndex < grid.Items.Count,
            context + ": expected item at index " + rowIndex + " but DataGrid has " + grid.Items.Count + " items.");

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

    private static void AssertVisualTextForeground(
        DependencyObject root,
        string expectedText,
        string expectedHex,
        string context)
    {
        TextBlock? match = FindVisualTextBlock(root, expectedText);
        TestAssert.True(match is not null, context + ": could not find TextBlock '" + expectedText + "'.");
        AssertBrushHex(match!.Foreground, expectedHex, context);
    }

    private static System.Windows.Shapes.Path? FindVisualPathByResourceKey(DependencyObject root, string geometryKey)
    {
        object? expected = Application.Current.Resources[geometryKey];
        if (expected is null)
        {
            return null;
        }

        if (root is System.Windows.Shapes.Path path && ReferenceEquals(path.Data, expected))
        {
            return path;
        }

        int count = VisualTreeHelper.GetChildrenCount(root);
        for (int i = 0; i < count; i++)
        {
            System.Windows.Shapes.Path? found = FindVisualPathByResourceKey(VisualTreeHelper.GetChild(root, i), geometryKey);
            if (found is not null)
            {
                return found;
            }
        }

        return null;
    }

    private static TextBlock? FindVisualTextBlock(DependencyObject root, string text)
    {
        if (root is TextBlock tb && string.Equals(tb.Text, text, StringComparison.Ordinal))
        {
            return tb;
        }

        int count = VisualTreeHelper.GetChildrenCount(root);
        for (int i = 0; i < count; i++)
        {
            DependencyObject child = VisualTreeHelper.GetChild(root, i);
            TextBlock? found = FindVisualTextBlock(child, text);
            if (found is not null)
            {
                return found;
            }
        }

        return null;
    }

    private static void LayoutOpenWindows(
        MainWindow mainWindow,
        ConnectDialog connectDialog,
        TraceOptionsDialog optionsDialog,
        TracePathMappingDialog mappingDialog)
    {
        void Pass()
        {
            LayoutWindow(mainWindow, 1280, 900);
            LayoutWindow(connectDialog, 430, 480);
            LayoutWindow(optionsDialog, 410, 420);
            LayoutWindow(mappingDialog, 560, 440);
        }

        Pass();
        WpfStaHost.PumpDispatcher();
        Pass();
    }

    private static void LayoutWindow(Window window, double width, double height)
    {
        // Unshown WPF Windows default to Visibility.Collapsed, so measure/arrange window.Content directly.
        if (window.Content is FrameworkElement content)
        {
            double measureHeight = window.SizeToContent is SizeToContent.Height or SizeToContent.WidthAndHeight
                ? double.PositiveInfinity
                : height;
            content.ApplyTemplate();
            content.Measure(new Size(width, measureHeight));
            double arrangeHeight = double.IsInfinity(measureHeight)
                ? content.DesiredSize.Height
                : height;
            content.Arrange(new Rect(0, 0, width, arrangeHeight));
            content.UpdateLayout();
            return;
        }

        window.ApplyTemplate();
        window.Measure(new Size(width, height));
        window.Arrange(new Rect(0, 0, width, height));
        window.UpdateLayout();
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
}

using System;
using System.Collections.Generic;
using System.Threading;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Threading;
using OracleTracer.Connection;
using OracleTracer.Features.EventDetails;
using OracleTracer.Features.Sessions;
using OracleTracer.Features.Toolbar;
using OracleTracer.Features.TraceEvents;
using OracleTracer.Paths;
using OracleTracer.Sessions;
using OracleTracer.Tests.Support;
using OracleTracer.Tests.TestDoubles.Desktop;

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
            PasswordBox passwordInput = WpfStaHost.RequireControl<PasswordBox>(connectDialog, "PasswordInput");
            CheckBox captureBinds = WpfStaHost.RequireControl<CheckBox>(optionsDialog, "CaptureBindsCheckBox");
            TextBlock bindsWarning = WpfStaHost.RequireControl<TextBlock>(optionsDialog, "BindsWarningTextBlock");
            Border toolbarBorder = toolbar.Content as Border ?? throw new Exception("Toolbar root must be a Border.");
            Border sessionsCard = sessionsView.Content as Border ?? throw new Exception("SessionsView root must be a Border.");
            Grid detailsRoot = detailsView.Content as Grid ?? throw new Exception("EventDetailsView root must be a Grid.");
            Button exportBtn = WpfStaHost.RequireControl<Button>(toolbar, "ExportButton");

            toolbar.ApplyTemplate();
            sessionsView.ApplyTemplate();
            eventsView.ApplyTemplate();
            detailsView.ApplyTemplate();
            sessionsGrid.ApplyTemplate();
            eventsGrid.ApplyTemplate();
            detailsTabs.ApplyTemplate();
            connectBtn.ApplyTemplate();
            exportBtn.ApplyTemplate();
            passwordInput.ApplyTemplate();
            captureBinds.ApplyTemplate();

            LayoutOpenWindows(mainWindow, connectDialog, optionsDialog, mappingDialog);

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

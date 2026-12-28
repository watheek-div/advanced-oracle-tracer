using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Runtime.CompilerServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Media3D;

namespace OracleTracer;

public enum AppTheme
{
    Light,
    Dark
}

public static class ThemeManager
{
    private const string LightThemeSuffix = "Resources/Themes/Light.xaml";
    private const string DarkThemeSuffix = "Resources/Themes/Dark.xaml";

    private static readonly Uri LightThemeUri =
        new("pack://application:,,,/OracleTracer;component/Resources/Themes/Light.xaml", UriKind.Absolute);

    private static readonly Uri DarkThemeUri =
        new("pack://application:,,,/OracleTracer;component/Resources/Themes/Dark.xaml", UriKind.Absolute);

    public static event EventHandler<AppTheme>? ThemeChanged;

    public static AppTheme CurrentTheme =>
        Application.Current is { Resources: { } resources }
            ? GetActiveTheme(resources)
            : AppTheme.Light;

    public static string GetToggleActionText(AppTheme theme) =>
        theme == AppTheme.Dark ? "Switch to light mode" : "Switch to dark mode";

    public static string GetToggleIconKey(AppTheme theme) =>
        theme == AppTheme.Dark ? "IconSun" : "IconMoon";

    public static Uri GetThemeUri(AppTheme theme) => theme switch
    {
        AppTheme.Light => LightThemeUri,
        AppTheme.Dark => DarkThemeUri,
        _ => throw new ArgumentOutOfRangeException(nameof(theme), theme, "Unsupported theme.")
    };

    public static AppTheme GetActiveTheme(ResourceDictionary resources)
    {
        if (resources is null)
        {
            throw new ArgumentNullException(nameof(resources));
        }

        Collection<ResourceDictionary> merged = resources.MergedDictionaries;
        for (int i = merged.Count - 1; i >= 0; i--)
        {
            ResourceDictionary? dictionary = merged[i];
            if (dictionary is null)
            {
                continue;
            }

            if (IsThemeSource(dictionary.Source, DarkThemeSuffix))
            {
                return AppTheme.Dark;
            }

            if (IsThemeSource(dictionary.Source, LightThemeSuffix))
            {
                return AppTheme.Light;
            }
        }

        return AppTheme.Light;
    }

    public static void Apply(AppTheme theme)
    {
        Application? application = Application.Current;
        if (application is null)
        {
            throw new InvalidOperationException("Cannot apply a theme before Application.Current is initialized.");
        }

        if (!application.Dispatcher.CheckAccess())
        {
            throw new InvalidOperationException("Themes must be applied on the WPF UI thread.");
        }

        Apply(theme, application.Resources);
    }

    public static void Apply(AppTheme theme, ResourceDictionary targetResources)
    {
        if (targetResources is null)
        {
            throw new ArgumentNullException(nameof(targetResources));
        }

        Uri themeUri = GetThemeUri(theme);
        string targetSuffix = theme == AppTheme.Dark ? DarkThemeSuffix : LightThemeSuffix;
        Collection<ResourceDictionary> merged = targetResources.MergedDictionaries;

        int firstThemeIndex = -1;
        bool alreadyMatchesOnlyTheme = false;
        for (int i = 0; i < merged.Count; i++)
        {
            ResourceDictionary? existing = merged[i];
            if (existing is null || !IsThemeDictionary(existing))
            {
                continue;
            }

            if (firstThemeIndex < 0)
            {
                firstThemeIndex = i;
                alreadyMatchesOnlyTheme = IsThemeSource(existing.Source, targetSuffix);
            }
            else
            {
                alreadyMatchesOnlyTheme = false;
            }
        }

        if (firstThemeIndex >= 0 && alreadyMatchesOnlyTheme)
        {
            return;
        }

        var replacement = new ResourceDictionary { Source = themeUri };
        if (firstThemeIndex >= 0)
        {
            merged[firstThemeIndex] = replacement;
            for (int i = merged.Count - 1; i > firstThemeIndex; i--)
            {
                ResourceDictionary? existing = merged[i];
                if (existing is not null && IsThemeDictionary(existing))
                {
                    merged.RemoveAt(i);
                }
            }
        }
        else
        {
            merged.Insert(0, replacement);
        }

        Application? application = Application.Current;
        if (application is not null && ReferenceEquals(targetResources, application.Resources))
        {
            RefreshAttachedPopups(application, themeUri);
            ThemeChanged?.Invoke(null, theme);
        }
    }

    public static bool IsThemeDictionary(ResourceDictionary dictionary)
    {
        if (dictionary is null)
        {
            return false;
        }

        return IsThemeSource(dictionary.Source, LightThemeSuffix) ||
               IsThemeSource(dictionary.Source, DarkThemeSuffix);
    }

    private static void RefreshAttachedPopups(Application application, Uri themeUri)
    {
        var visited = new HashSet<object>(ReferenceEqualityComparer.Instance);
        var refreshedPopups = new HashSet<object>(ReferenceEqualityComparer.Instance);
        ResourceDictionary appResources = application.Resources;
        foreach (Window? window in application.Windows)
        {
            if (window is not null)
            {
                WalkAndRefreshAttachedPopups(window, appResources, themeUri, visited, refreshedPopups);
            }
        }
    }

    private static void WalkAndRefreshAttachedPopups(
        DependencyObject node,
        ResourceDictionary appResources,
        Uri themeUri,
        HashSet<object> visited,
        HashSet<object> refreshedPopups)
    {
        if (!visited.Add(node))
        {
            return;
        }

        if (node is FrameworkElement || node is FrameworkContentElement)
        {
            if (ContextMenuService.GetContextMenu(node) is FrameworkElement contextMenu &&
                refreshedPopups.Add(contextMenu))
            {
                RefreshElementResources(contextMenu, appResources, themeUri);
                WalkAndRefreshAttachedPopups(contextMenu, appResources, themeUri, visited, refreshedPopups);
            }

            if (ToolTipService.GetToolTip(node) is FrameworkElement toolTip &&
                refreshedPopups.Add(toolTip))
            {
                RefreshElementResources(toolTip, appResources, themeUri);
                WalkAndRefreshAttachedPopups(toolTip, appResources, themeUri, visited, refreshedPopups);
            }
        }

        foreach (object child in LogicalTreeHelper.GetChildren(node))
        {
            if (child is DependencyObject logicalChild)
            {
                WalkAndRefreshAttachedPopups(logicalChild, appResources, themeUri, visited, refreshedPopups);
            }
        }

        if (node is Visual || node is Visual3D)
        {
            int count = VisualTreeHelper.GetChildrenCount(node);
            for (int i = 0; i < count; i++)
            {
                DependencyObject visualChild = VisualTreeHelper.GetChild(node, i);
                if (visualChild is not null)
                {
                    WalkAndRefreshAttachedPopups(visualChild, appResources, themeUri, visited, refreshedPopups);
                }
            }
        }
    }

    private static void RefreshElementResources(
        FrameworkElement element,
        ResourceDictionary appResources,
        Uri themeUri)
    {
        ResourceDictionary elementResources = element.Resources;
        if (ReferenceEquals(elementResources, appResources))
        {
            return;
        }

        // ContextMenu and ToolTip live outside Window visual/logical trees; briefly
        // merging and removing the target theme dictionary invalidates DynamicResource
        // expressions and template triggers so they re-resolve against Application.Resources.
        ResourceDictionary? refreshDictionary = null;
        try
        {
            refreshDictionary = new ResourceDictionary { Source = themeUri };
            elementResources.MergedDictionaries.Add(refreshDictionary);
        }
        finally
        {
            if (refreshDictionary is not null)
            {
                elementResources.MergedDictionaries.Remove(refreshDictionary);
            }
        }
    }

    private static bool IsThemeSource(Uri? source, string suffix)
    {
        if (source is null)
        {
            return false;
        }

        string normalized = source.OriginalString.Replace('\\', '/');
        return string.Equals(normalized, suffix, StringComparison.OrdinalIgnoreCase) ||
               normalized.EndsWith("/" + suffix, StringComparison.OrdinalIgnoreCase);
    }

    private sealed class ReferenceEqualityComparer : IEqualityComparer<object>
    {
        public static readonly ReferenceEqualityComparer Instance = new();

        public new bool Equals(object? x, object? y) => ReferenceEquals(x, y);

        public int GetHashCode(object obj) => RuntimeHelpers.GetHashCode(obj);
    }
}

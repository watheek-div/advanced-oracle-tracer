using System;
using System.Collections.ObjectModel;
using System.Windows;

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

    public static AppTheme CurrentTheme =>
        Application.Current is { Resources: { } resources }
            ? GetActiveTheme(resources)
            : AppTheme.Light;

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
}

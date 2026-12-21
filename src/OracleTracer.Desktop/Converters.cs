using System;
using System.Globalization;
using System.Windows;
using System.Windows.Data;
using System.Windows.Media;

namespace OracleTracer;

public sealed class EventKindToForegroundConverter : IValueConverter
{
    private static readonly SolidColorBrush SelectBrush = CreateFrozen(0x13, 0x5D, 0xBB);
    private static readonly SolidColorBrush UpdateBrush = CreateFrozen(0x8F, 0x4E, 0x04);
    private static readonly SolidColorBrush InsertBrush = CreateFrozen(0x06, 0x6D, 0x49);
    private static readonly SolidColorBrush BeginBrush = CreateFrozen(0x74, 0x47, 0xC8);
    private static readonly SolidColorBrush ErrorBrush = CreateFrozen(0xB9, 0x1E, 0x42);
    private static readonly SolidColorBrush DefaultBrush = CreateFrozen(0x4F, 0x64, 0x7F);

    public object? Convert(object? value, Type targetType, object? parameter, CultureInfo culture)
    {
        string kind = (value as string ?? string.Empty).Trim().ToUpperInvariant();
        return kind switch
        {
            "SELECT" or "FETCH" => SelectBrush,
            "UPDATE" or "WAIT" => UpdateBrush,
            "INSERT" or "COMMIT" => InsertBrush,
            "BEGIN" or "EXEC" => BeginBrush,
            "ERROR" => ErrorBrush,
            _ => DefaultBrush
        };
    }

    public object? ConvertBack(object? value, Type targetType, object? parameter, CultureInfo culture) =>
        Binding.DoNothing;

    private static SolidColorBrush CreateFrozen(byte r, byte g, byte b)
    {
        var brush = new SolidColorBrush(Color.FromRgb(r, g, b));
        brush.Freeze();
        return brush;
    }
}

public sealed class SessionStatusToBrushConverter : IValueConverter
{
    private static readonly SolidColorBrush ActiveBrush = CreateFrozen(0x06, 0x6D, 0x49);
    private static readonly SolidColorBrush AlertBrush = CreateFrozen(0xB4, 0x28, 0x3C);
    private static readonly SolidColorBrush DefaultBrush = CreateFrozen(0x50, 0x64, 0x7F);

    public object? Convert(object? value, Type targetType, object? parameter, CultureInfo culture)
    {
        string status = (value as string ?? string.Empty).Trim().ToUpperInvariant();
        return status switch
        {
            "ACTIVE" or "TRACING" => ActiveBrush,
            "BLOCKED" or "ERROR" => AlertBrush,
            _ => DefaultBrush
        };
    }

    public object? ConvertBack(object? value, Type targetType, object? parameter, CultureInfo culture) =>
        Binding.DoNothing;

    private static SolidColorBrush CreateFrozen(byte r, byte g, byte b)
    {
        var brush = new SolidColorBrush(Color.FromRgb(r, g, b));
        brush.Freeze();
        return brush;
    }
}

public sealed class NullOrEmptyToVisibilityConverter : IValueConverter
{
    public object? Convert(object? value, Type targetType, object? parameter, CultureInfo culture)
    {
        bool isEmpty = value is null || (value is string text && string.IsNullOrEmpty(text));
        bool invert = string.Equals(parameter as string, "Invert", StringComparison.OrdinalIgnoreCase);
        bool visible = invert ? isEmpty : !isEmpty;
        return visible ? Visibility.Visible : Visibility.Collapsed;
    }

    public object? ConvertBack(object? value, Type targetType, object? parameter, CultureInfo culture) =>
        Binding.DoNothing;
}

public sealed class InverseBooleanToVisibilityConverter : IValueConverter
{
    public object? Convert(object? value, Type targetType, object? parameter, CultureInfo culture)
    {
        bool flag = value is bool b && b;
        return flag ? Visibility.Collapsed : Visibility.Visible;
    }

    public object? ConvertBack(object? value, Type targetType, object? parameter, CultureInfo culture) =>
        Binding.DoNothing;
}

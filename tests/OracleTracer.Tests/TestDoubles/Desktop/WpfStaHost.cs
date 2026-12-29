using System;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Threading;

namespace OracleTracer.Tests.TestDoubles.Desktop;

internal static class WpfStaHost
{
    private static readonly string[] MergedResourceDictionaryUris =
    {
        "pack://application:,,,/OracleTracer;component/Resources/Themes/Light.xaml",
        "pack://application:,,,/OracleTracer;component/Resources/Typography.xaml",
        "pack://application:,,,/OracleTracer;component/Resources/Icons.xaml",
        "pack://application:,,,/OracleTracer;component/Resources/Converters.xaml",
        "pack://application:,,,/OracleTracer;component/Resources/FocusStyles.xaml",
        "pack://application:,,,/OracleTracer;component/Resources/Buttons.xaml",
        "pack://application:,,,/OracleTracer;component/Resources/Inputs.xaml",
        "pack://application:,,,/OracleTracer;component/Resources/ScrollBars.xaml",
        "pack://application:,,,/OracleTracer;component/Resources/Tabs.xaml",
        "pack://application:,,,/OracleTracer;component/Resources/DataGrid.xaml",
        "pack://application:,,,/OracleTracer;component/Resources/Splitters.xaml",
        "pack://application:,,,/OracleTracer;component/Resources/WindowChrome.xaml"
    };

    private static Application? _application;

    public static void EnsureApplication()
    {
        if (Application.Current is { } current)
        {
            if (!current.Dispatcher.CheckAccess())
            {
                throw new InvalidOperationException("EnsureApplication must run on the WPF dispatcher thread.");
            }

            if (current.Dispatcher.HasShutdownStarted || current.Dispatcher.HasShutdownFinished)
            {
                throw new InvalidOperationException("The shared WPF test Application dispatcher is shutting down.");
            }

            if (current.ShutdownMode != ShutdownMode.OnExplicitShutdown)
            {
                current.ShutdownMode = ShutdownMode.OnExplicitShutdown;
            }

            _application = current;
            return;
        }

        if (_application is not null)
        {
            throw new InvalidOperationException(
                "The shared WPF test Application has already been shut down in this AppDomain and cannot be recreated.");
        }

        var application = new Application
        {
            ShutdownMode = ShutdownMode.OnExplicitShutdown,
            Resources = new ResourceDictionary()
        };
        _application = application;

        foreach (string resourceUri in MergedResourceDictionaryUris)
        {
            application.Resources.MergedDictionaries.Add(new ResourceDictionary
            {
                Source = new Uri(resourceUri, UriKind.Absolute)
            });
        }
    }

    public static void PumpDispatcher(DispatcherPriority priority = DispatcherPriority.ContextIdle)
    {
        Dispatcher dispatcher = Application.Current?.Dispatcher ?? _application?.Dispatcher ?? Dispatcher.CurrentDispatcher;
        if (!dispatcher.CheckAccess())
        {
            throw new InvalidOperationException("PumpDispatcher must run on the WPF dispatcher thread.");
        }

        if (dispatcher.HasShutdownStarted || dispatcher.HasShutdownFinished)
        {
            throw new InvalidOperationException("WPF dispatcher is shutting down.");
        }

        var frame = new DispatcherFrame();
        dispatcher.BeginInvoke(
            priority,
            new DispatcherOperationCallback(static state =>
            {
                ((DispatcherFrame)state!).Continue = false;
                return null;
            }),
            frame);
        Dispatcher.PushFrame(frame);
    }

    public static T RequireControl<T>(FrameworkElement root, string name) where T : class
    {
        object? found = root.FindName(name);
        if (found is not T control)
        {
            throw new Exception("Could not find control '" + name + "'.");
        }

        return control;
    }
}

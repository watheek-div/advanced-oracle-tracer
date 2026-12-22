using System;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Threading;

namespace OracleTracer.Tests.TestDoubles.Desktop;

internal static class WpfStaHost
{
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

        var application = new OracleTracer.App
        {
            ShutdownMode = ShutdownMode.OnExplicitShutdown
        };
        _application = application;
        application.InitializeComponent();
        application.ShutdownMode = ShutdownMode.OnExplicitShutdown;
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

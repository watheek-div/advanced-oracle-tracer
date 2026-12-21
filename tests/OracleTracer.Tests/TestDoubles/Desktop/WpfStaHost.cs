using System;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Threading;

namespace OracleTracer.Tests.TestDoubles.Desktop;

internal static class WpfStaHost
{
    public static void EnsureApplication()
    {
        if (Application.Current is null)
        {
            var application = new OracleTracer.App();
            application.InitializeComponent();
        }
    }

    public static void PumpDispatcher(DispatcherPriority priority = DispatcherPriority.ContextIdle)
    {
        Dispatcher dispatcher = Application.Current?.Dispatcher ?? Dispatcher.CurrentDispatcher;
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

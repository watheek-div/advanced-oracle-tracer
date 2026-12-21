using System;
using System.Windows;
using System.Windows.Controls;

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

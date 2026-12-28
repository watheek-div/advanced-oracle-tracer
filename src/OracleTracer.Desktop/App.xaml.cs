using System;
using System.Windows;
using Oracle.ManagedDataAccess.Client;
using OracleTracer.Features.Connection;
using OracleTracer.Features.TracePaths;

namespace OracleTracer;

public partial class App : Application
{
    protected override void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);
        bool check = Array.Exists(e.Args, arg => arg == "--check");
        try
        {
            using var connection = new OracleConnection();
            using var command = connection.CreateCommand();
            ITracePathAccessStore accessStore = check
                ? new InMemoryTracePathAccessStore()
                : new FileTracePathAccessStore();
            ILastConnectionProfileStore lastConnectionStore = check
                ? new InMemoryLastConnectionProfileStore()
                : new FileLastConnectionProfileStore();
            IThemePreferenceStore themeStore = check
                ? new InMemoryThemePreferenceStore()
                : new FileThemePreferenceStore();
            ThemeManager.Apply(themeStore.Load());
            var window = new MainWindow(new MainViewModel(
                tracePathAccessStore: accessStore,
                lastConnectionProfileStore: lastConnectionStore,
                themePreferenceStore: themeStore));
            if (check)
            {
                window.Measure(new Size(640, 360));
                window.Arrange(new Rect(0, 0, 640, 360));
                Shutdown(Environment.Is64BitProcess && command.Connection == connection ? 0 : 1);
                return;
            }
            window.Show();
        }
        catch (Exception ex) when (check)
        {
            Console.Error.WriteLine(ex);
            Shutdown(1);
        }
    }
}

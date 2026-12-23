using System;
using System.Windows;
using System.Windows.Controls;

namespace OracleTracer.Features.Toolbar;

public partial class ToolbarView : UserControl
{
    public event EventHandler? ConnectRequested;
    public event EventHandler? RefreshRequested;
    public event EventHandler? StartTraceRequested;
    public event EventHandler? StopTraceRequested;
    public event EventHandler? TraceOptionsRequested;
    public event EventHandler? OpenTraceFileRequested;

    public ToolbarView()
    {
        InitializeComponent();
    }

    private void ConnectButton_Click(object sender, RoutedEventArgs e) =>
        ConnectRequested?.Invoke(this, EventArgs.Empty);

    private void RefreshButton_Click(object sender, RoutedEventArgs e) =>
        RefreshRequested?.Invoke(this, EventArgs.Empty);

    private void StartTraceButton_Click(object sender, RoutedEventArgs e) =>
        StartTraceRequested?.Invoke(this, EventArgs.Empty);

    private void StopTraceButton_Click(object sender, RoutedEventArgs e) =>
        StopTraceRequested?.Invoke(this, EventArgs.Empty);

    private void TraceOptionsButton_Click(object sender, RoutedEventArgs e) =>
        TraceOptionsRequested?.Invoke(this, EventArgs.Empty);

    private void OpenTraceFileButton_Click(object sender, RoutedEventArgs e) =>
        OpenTraceFileRequested?.Invoke(this, EventArgs.Empty);
}

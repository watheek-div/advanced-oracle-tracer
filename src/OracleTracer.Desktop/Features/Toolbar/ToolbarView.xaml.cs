using System;
using System.Windows;
using System.Windows.Controls;

namespace OracleTracer.Features.Toolbar;

public partial class ToolbarView : UserControl
{
    public event EventHandler? ConnectRequested;
    public event EventHandler? RefreshRequested;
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

    private void TraceOptionsButton_Click(object sender, RoutedEventArgs e) =>
        TraceOptionsRequested?.Invoke(this, EventArgs.Empty);

    private void OpenTraceFileButton_Click(object sender, RoutedEventArgs e) =>
        OpenTraceFileRequested?.Invoke(this, EventArgs.Empty);
}

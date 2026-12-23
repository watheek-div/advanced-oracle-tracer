using System;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using OracleTracer.Tracing;

namespace OracleTracer.Features.Toolbar;

public partial class ToolbarView : UserControl
{
    public event EventHandler? ConnectRequested;
    public event EventHandler? RefreshRequested;
    public event EventHandler? StartTraceRequested;
    public event EventHandler? StopTraceRequested;
    public event EventHandler? TraceOptionsRequested;
    public event EventHandler? OpenTraceFileRequested;
    public event EventHandler<TraceExportKind>? ExportRequested;

    public ToolbarView()
    {
        InitializeComponent();
        DataContextChanged += (_, _) => SyncExportMenuDataContext();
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

    private void ExportButton_Click(object sender, RoutedEventArgs e)
    {
        SyncExportMenuDataContext();
        if (ExportButton.ContextMenu is null)
        {
            return;
        }

        ExportButton.ContextMenu.PlacementTarget = ExportButton;
        ExportButton.ContextMenu.Placement = PlacementMode.Bottom;
        ExportButton.ContextMenu.IsOpen = true;
    }

    private void ExportRawTraceMenuItem_Click(object sender, RoutedEventArgs e) =>
        ExportRequested?.Invoke(this, TraceExportKind.RawTrace);

    private void ExportCsvMenuItem_Click(object sender, RoutedEventArgs e) =>
        ExportRequested?.Invoke(this, TraceExportKind.CsvEvents);

    private void ExportSqlMenuItem_Click(object sender, RoutedEventArgs e) =>
        ExportRequested?.Invoke(this, TraceExportKind.SqlStatements);

    private void SyncExportMenuDataContext()
    {
        if (ExportButton.ContextMenu is not null)
        {
            ExportButton.ContextMenu.DataContext = DataContext;
        }
    }
}

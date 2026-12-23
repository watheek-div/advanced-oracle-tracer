using System;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;

namespace OracleTracer.Features.TraceEvents;

public partial class TraceEventsHeaderView : UserControl
{
    public event EventHandler? CancelTraceFileRequested;
    public event EventHandler? ClearTraceFileRequested;
    public event EventHandler? CancelExportRequested;

    public TraceEventsHeaderView()
    {
        InitializeComponent();
    }

    public void FocusSearch()
    {
        if (EventsSearchTextBox.IsEnabled)
        {
            EventsSearchTextBox.Focus();
            EventsSearchTextBox.SelectAll();
        }
    }

    private void CancelTraceFileButton_Click(object sender, RoutedEventArgs e) =>
        CancelTraceFileRequested?.Invoke(this, EventArgs.Empty);

    private void ClearTraceFileButton_Click(object sender, RoutedEventArgs e) =>
        ClearTraceFileRequested?.Invoke(this, EventArgs.Empty);

    private void CancelExportButton_Click(object sender, RoutedEventArgs e) =>
        CancelExportRequested?.Invoke(this, EventArgs.Empty);

    private void ClearEventSearchButton_Click(object sender, RoutedEventArgs e)
    {
        if (DataContext is TraceEventsViewModel viewModel)
        {
            viewModel.EventSearchText = string.Empty;
        }

        if (EventsSearchTextBox.IsEnabled)
        {
            EventsSearchTextBox.Focus();
        }
    }

    private void EventsSearchTextBox_KeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Escape && sender is TextBox textBox && textBox.Text.Length > 0)
        {
            textBox.Clear();
            e.Handled = true;
        }
    }
}

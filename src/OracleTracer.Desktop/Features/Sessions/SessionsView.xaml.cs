using System;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;

namespace OracleTracer.Features.Sessions;

public partial class SessionsView : UserControl
{
    public event EventHandler? CopyTracePathRequested;
    public event EventHandler? RetryTracePathRequested;
    public event EventHandler? ConfigureTracePathMappingsRequested;
    public event EventHandler? CheckTraceStatusRequested;
    public event EventHandler? ClearTraceWarningRequested;

    public SessionsView()
    {
        InitializeComponent();
    }

    public void FocusSearch()
    {
        if (SessionsSearchTextBox.IsEnabled)
        {
            SessionsSearchTextBox.Focus();
            SessionsSearchTextBox.SelectAll();
        }
    }

    private void ClearSessionSearchButton_Click(object sender, RoutedEventArgs e)
    {
        if (DataContext is SessionsViewModel viewModel)
        {
            viewModel.SessionSearchText = string.Empty;
        }

        if (SessionsSearchTextBox.IsEnabled)
        {
            SessionsSearchTextBox.Focus();
        }
    }

    private void SessionsSearchTextBox_KeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Escape && sender is TextBox textBox && textBox.Text.Length > 0)
        {
            textBox.Clear();
            e.Handled = true;
        }
    }

    private void CopyTracePathButton_Click(object sender, RoutedEventArgs e) =>
        CopyTracePathRequested?.Invoke(this, EventArgs.Empty);

    private void RetryTracePathButton_Click(object sender, RoutedEventArgs e) =>
        RetryTracePathRequested?.Invoke(this, EventArgs.Empty);

    private void ConfigureTraceAccessButton_Click(object sender, RoutedEventArgs e) =>
        ConfigureTracePathMappingsRequested?.Invoke(this, EventArgs.Empty);

    private void CheckTraceStatusButton_Click(object sender, RoutedEventArgs e) =>
        CheckTraceStatusRequested?.Invoke(this, EventArgs.Empty);

    private void ClearTraceWarningButton_Click(object sender, RoutedEventArgs e) =>
        ClearTraceWarningRequested?.Invoke(this, EventArgs.Empty);
}

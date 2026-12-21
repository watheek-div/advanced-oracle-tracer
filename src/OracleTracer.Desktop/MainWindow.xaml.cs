using System;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Threading;
using Microsoft.Win32;
using OracleTracer.Connection;

namespace OracleTracer;

public partial class MainWindow : Window
{
    private readonly MainViewModel _viewModel;
    private DispatcherTimer? _noticeTimer;

    public MainWindow()
    {
        InitializeComponent();
        _viewModel = new MainViewModel();
        DataContext = _viewModel;
    }

    protected override void OnSourceInitialized(EventArgs e)
    {
        base.OnSourceInitialized(e);
        ClampToWorkArea();
    }

    protected override void OnClosing(System.ComponentModel.CancelEventArgs e)
    {
        _viewModel.CancelConnect();
        base.OnClosing(e);
    }

    protected override void OnClosed(EventArgs e)
    {
        if (_noticeTimer is not null)
        {
            _noticeTimer.Stop();
            _noticeTimer = null;
        }

        _viewModel.Dispose();
        base.OnClosed(e);
    }

    private void ClampToWorkArea()
    {
        Rect workArea = SystemParameters.WorkArea;
        if (workArea.Width <= 0 || workArea.Height <= 0)
        {
            return;
        }

        if (MinWidth > workArea.Width)
        {
            MinWidth = Math.Max(420, workArea.Width);
        }

        if (MinHeight > workArea.Height)
        {
            MinHeight = Math.Max(320, workArea.Height);
        }

        bool clamped = false;
        double maxWidth = Math.Max(MinWidth, workArea.Width - 24);
        double maxHeight = Math.Max(MinHeight, workArea.Height - 24);

        if (Width > maxWidth)
        {
            Width = maxWidth;
            clamped = true;
        }

        if (Height > maxHeight)
        {
            Height = maxHeight;
            clamped = true;
        }

        if (clamped)
        {
            Left = workArea.Left + Math.Max(0, (workArea.Width - Width) / 2);
            Top = workArea.Top + Math.Max(0, (workArea.Height - Height) / 2);
        }
    }

    private void OpenTraceFileButton_Click(object sender, RoutedEventArgs e) =>
        OpenTraceFileDialog();

    private async void ConnectButton_Click(object sender, RoutedEventArgs e)
    {
        if (_viewModel.IsDisconnecting)
        {
            return;
        }

        if (_viewModel.IsConnectionBusy)
        {
            _viewModel.CancelConnect();
            ShowNotice("Canceling connection…");
            return;
        }

        if (_viewModel.IsConnected)
        {
            await _viewModel.DisconnectAsync();
            ShowNotice("Disconnected from Oracle.");
            return;
        }

        var dialog = new ConnectDialog
        {
            Owner = this
        };

        if (dialog.ShowDialog() != true || dialog.Result is null)
        {
            return;
        }

        ConnectionAttemptResult result;
        try
        {
            result = await _viewModel.ConnectAsync(
                dialog.Result,
                TimeSpan.FromSeconds(OracleConnectionSettings.DefaultConnectionTimeoutSeconds));
        }
        catch (Exception)
        {
            ShowNotice("Could not connect to Oracle. Verify the connection details and try again.");
            return;
        }

        switch (result.Status)
        {
            case ConnectionAttemptStatus.Success:
                ShowNotice(result.Message);
                break;
            case ConnectionAttemptStatus.Canceled:
                ShowNotice("Connection canceled.");
                break;
            case ConnectionAttemptStatus.TimedOut:
                ShowNotice("Connection timed out.");
                break;
            default:
                ShowNotice(result.Message);
                break;
        }
    }

    private void ClearTraceFileButton_Click(object sender, RoutedEventArgs e)
    {
        _viewModel.ClearSelectedTraceFile();
        ShowNotice("Selected trace file cleared.");
    }

    private void TraceOptionsButton_Click(object sender, RoutedEventArgs e)
    {
        if (!_viewModel.CanConfigureTraceOptions)
        {
            return;
        }

        var dialog = new TraceOptionsDialog(_viewModel.TraceOptions)
        {
            Owner = this
        };

        if (dialog.ShowDialog() == true)
        {
            _viewModel.ApplyTraceOptions(dialog.ResultOptions);
            ShowNotice("Trace options saved for future live tracing.");
        }
    }

    private void CopyEventButton_Click(object sender, RoutedEventArgs e)
    {
        string text = _viewModel.GetCopyText();
        if (string.IsNullOrEmpty(text))
        {
            return;
        }

        try
        {
            Clipboard.SetText(text);
            ShowNotice(_viewModel.DetailsTabIndex == 1
                ? "Raw trace text copied to clipboard."
                : "Event text copied to clipboard.");
        }
        catch (ExternalException)
        {
            ShowNotice("Could not access clipboard. Select text and press Ctrl+C.");
        }
    }

    private void ClearSessionSearchButton_Click(object sender, RoutedEventArgs e)
    {
        _viewModel.SessionSearchText = string.Empty;
        if (SessionsSearchTextBox.IsEnabled)
        {
            SessionsSearchTextBox.Focus();
        }
    }

    private void ClearEventSearchButton_Click(object sender, RoutedEventArgs e)
    {
        _viewModel.EventSearchText = string.Empty;
        if (EventsSearchTextBox.IsEnabled)
        {
            EventsSearchTextBox.Focus();
        }
    }

    private void SearchTextBox_KeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Escape && sender is TextBox textBox && textBox.Text.Length > 0)
        {
            textBox.Clear();
            e.Handled = true;
        }
    }

    private void Window_PreviewKeyDown(object sender, KeyEventArgs e)
    {
        if (Keyboard.Modifiers == ModifierKeys.Control && e.Key == Key.O)
        {
            if (_viewModel.CanOpenTraceFile)
            {
                OpenTraceFileDialog();
                e.Handled = true;
            }
        }
        else if (Keyboard.Modifiers == ModifierKeys.Control && e.Key == Key.F)
        {
            if (_viewModel.CanFilterEvents)
            {
                EventsSearchTextBox.Focus();
                EventsSearchTextBox.SelectAll();
                e.Handled = true;
            }
            else if (_viewModel.CanFilterSessions)
            {
                SessionsSearchTextBox.Focus();
                SessionsSearchTextBox.SelectAll();
                e.Handled = true;
            }
        }
    }

    private void OpenTraceFileDialog()
    {
        if (!_viewModel.CanOpenTraceFile)
        {
            return;
        }

        var dialog = new OpenFileDialog
        {
            Title = "Select Oracle trace file (offline)",
            Filter = "Trace files (*.trc;*.txt)|*.trc;*.txt|All files (*.*)|*.*",
            CheckFileExists = true,
            Multiselect = false
        };

        if (dialog.ShowDialog(this) == true)
        {
            _viewModel.SetSelectedTraceFile(dialog.FileName);
            ShowNotice("Selected " + _viewModel.SelectedTraceFileName + " (parser pending — file not parsed yet).");
        }
    }

    private void ShowNotice(string message)
    {
        NoticeTextBlock.Text = message;
        NoticeBanner.Visibility = Visibility.Visible;

        if (_noticeTimer is null)
        {
            _noticeTimer = new DispatcherTimer
            {
                Interval = TimeSpan.FromSeconds(3.2)
            };
            _noticeTimer.Tick += (_, _) =>
            {
                _noticeTimer?.Stop();
                NoticeBanner.Visibility = Visibility.Collapsed;
            };
        }

        _noticeTimer.Stop();
        _noticeTimer.Start();
    }
}

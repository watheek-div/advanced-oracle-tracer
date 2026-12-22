using System;
using System.Runtime.InteropServices;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Input;
using System.Windows.Threading;
using Microsoft.Win32;
using OracleTracer.Connection;
using OracleTracer.Reading;
using OracleTracer.Sessions;

namespace OracleTracer;

public partial class MainWindow : Window
{
    private readonly MainViewModel _viewModel;
    private DispatcherTimer? _noticeTimer;
    private bool _suppressNextRefreshNotice;
    private long _traceLoadNoticeVersion;

    public MainWindow()
    {
        InitializeComponent();
        _viewModel = new MainViewModel();
        _viewModel.SessionRefreshCompleted += SessionRefreshCompleted_Handler;
        DataContext = _viewModel;
    }

    protected override void OnSourceInitialized(EventArgs e)
    {
        base.OnSourceInitialized(e);
        ClampToWorkArea();
    }

    protected override void OnClosing(System.ComponentModel.CancelEventArgs e)
    {
        _traceLoadNoticeVersion++;
        _viewModel.CancelConnect();
        _viewModel.CancelSessionRefresh();
        _viewModel.CancelTracePathResolution();
        _viewModel.CancelTraceFileLoad();
        base.OnClosing(e);
    }

    protected override void OnClosed(EventArgs e)
    {
        if (_noticeTimer is not null)
        {
            _noticeTimer.Stop();
            _noticeTimer = null;
        }

        _viewModel.SessionRefreshCompleted -= SessionRefreshCompleted_Handler;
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

    private void OpenTraceFileRequested_Handler(object? sender, EventArgs e) =>
        OpenTraceFileDialog();

    private async void ConnectRequested_Handler(object? sender, EventArgs e)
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

    private async void RefreshRequested_Handler(object? sender, EventArgs e) =>
        await RefreshSessionsInteractiveAsync();

    private void SessionRefreshCompleted_Handler(object? sender, SessionQueryResult e)
    {
        if (!_suppressNextRefreshNotice &&
            (e.Status == SessionQueryStatus.Failed || e.Status == SessionQueryStatus.TimedOut))
        {
            ShowNotice(e.Message);
        }
    }

    private async Task RefreshSessionsInteractiveAsync()
    {
        if (!_viewModel.CanRefreshSessions)
        {
            return;
        }

        _suppressNextRefreshNotice = true;
        SessionQueryResult result;
        try
        {
            result = await _viewModel.RefreshSessionsAsync(
                TimeSpan.FromSeconds(OracleConnectionSettings.DefaultConnectionTimeoutSeconds));
        }
        catch (Exception)
        {
            ShowNotice("Could not load Oracle sessions. Check database privileges and try refreshing.");
            return;
        }
        finally
        {
            _suppressNextRefreshNotice = false;
        }

        switch (result.Status)
        {
            case SessionQueryStatus.Success:
            case SessionQueryStatus.Failed:
            case SessionQueryStatus.TimedOut:
            case SessionQueryStatus.Canceled:
                ShowNotice(result.Message);
                break;
        }
    }

    private void CancelTraceFileRequested_Handler(object? sender, EventArgs e)
    {
        _traceLoadNoticeVersion++;
        if (_viewModel.CancelTraceFileLoad())
        {
            ShowNotice("Canceled loading " + _viewModel.SelectedTraceFileName + ".");
        }
    }

    private void ClearTraceFileRequested_Handler(object? sender, EventArgs e)
    {
        _traceLoadNoticeVersion++;
        _viewModel.ClearSelectedTraceFile();
        ShowNotice("Selected trace file cleared.");
    }

    private void TraceOptionsRequested_Handler(object? sender, EventArgs e)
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

    private void CopyEventRequested_Handler(object? sender, EventArgs e)
    {
        string selectedText = EventDetailsView.GetSelectedText();
        bool copiedSelection = !string.IsNullOrEmpty(selectedText);
        string text = copiedSelection ? selectedText : _viewModel.GetCopyText();
        if (string.IsNullOrEmpty(text))
        {
            return;
        }

        try
        {
            Clipboard.SetText(text);
            ShowNotice(copiedSelection
                ? "Selected text copied to clipboard."
                : (_viewModel.DetailsTabIndex == 1
                    ? "Raw trace text copied to clipboard."
                    : "Event text copied to clipboard."));
        }
        catch (ExternalException)
        {
            ShowNotice("Could not access clipboard. Select text and press Ctrl+C.");
        }
    }

    private void CopyTracePathRequested_Handler(object? sender, EventArgs e)
    {
        string originalPath = _viewModel.GetSelectedOriginalTracePath();
        if (string.IsNullOrEmpty(originalPath))
        {
            return;
        }

        try
        {
            Clipboard.SetText(originalPath);
            ShowNotice("Original trace path copied to clipboard.");
        }
        catch (ExternalException)
        {
            ShowNotice("Could not access clipboard. Select the path and press Ctrl+C.");
        }
    }

    private async void RetryTracePathRequested_Handler(object? sender, EventArgs e)
    {
        if (!_viewModel.SessionsPanel.TracePathPanel.CanRetry)
        {
            return;
        }

        try
        {
            OracleTracer.Paths.TracePathResolutionResult result =
                await _viewModel.RetrySessionTracePathAsync();
            ShowNotice(result.Message);
        }
        catch (Exception)
        {
            ShowNotice("Could not re-check the trace file path. Try Retry again.");
        }
    }

    private async void ConfigureTracePathMappingsRequested_Handler(object? sender, EventArgs e)
    {
        var dialog = new TracePathMappingDialog(_viewModel.TracePathPolicy)
        {
            Owner = this
        };

        if (dialog.ShowDialog() == true)
        {
            try
            {
                await _viewModel.ApplyTracePathPolicyAsync(dialog.ResultPolicy);
                ShowNotice("Trace path access settings updated.");
            }
            catch (Exception)
            {
                ShowNotice("Could not apply trace path access settings.");
            }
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
                TraceEventsHeaderView.FocusSearch();
                e.Handled = true;
            }
            else if (_viewModel.CanFilterSessions)
            {
                SessionsView.FocusSearch();
                e.Handled = true;
            }
        }
        else if (Keyboard.Modifiers == ModifierKeys.None && e.Key == Key.F5)
        {
            if (_viewModel.CanRefreshSessions)
            {
                _ = RefreshSessionsInteractiveAsync();
                e.Handled = true;
            }
        }
    }

    private async void OpenTraceFileDialog()
    {
        if (!_viewModel.CanOpenTraceFile)
        {
            return;
        }

        var dialog = new OpenFileDialog
        {
            Title = "Open Oracle trace file (offline)",
            Filter = "Trace files (*.trc;*.txt)|*.trc;*.txt|All files (*.*)|*.*",
            CheckFileExists = true,
            Multiselect = false
        };

        if (dialog.ShowDialog(this) != true)
        {
            return;
        }

        await OpenTraceFileInteractiveAsync(dialog.FileName);
    }

    private async Task OpenTraceFileInteractiveAsync(string filePath)
    {
        long noticeVersion = ++_traceLoadNoticeVersion;
        OfflineTraceLoadResult result;
        try
        {
            result = await _viewModel.OpenTraceFileAsync(filePath);
        }
        catch (Exception)
        {
            if (noticeVersion == _traceLoadNoticeVersion)
            {
                ShowNotice("Could not read the trace file due to an unexpected error.");
            }

            return;
        }

        if (noticeVersion != _traceLoadNoticeVersion)
        {
            return;
        }

        string fileName = _viewModel.SelectedTraceFileName;
        if (result.Status == OfflineTraceLoadStatus.Canceled)
        {
            ShowNotice("Canceled loading " + fileName + ".");
        }
        else if (result.IsEmptyFile)
        {
            ShowNotice(fileName + " is empty.");
        }
        else if (result.HasNoRecognizedRecords)
        {
            ShowNotice("No recognized Oracle trace records found in " + fileName + ".");
        }
        else if (result.Status == OfflineTraceLoadStatus.Completed)
        {
            ShowNotice(result.Message);
        }
        else
        {
            ShowNotice(result.Message);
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

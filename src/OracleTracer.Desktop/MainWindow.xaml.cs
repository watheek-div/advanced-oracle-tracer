using System;
using System.IO;
using System.Runtime.InteropServices;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;
using Microsoft.Win32;
using OracleTracer.Connection;
using OracleTracer.Reading;
using OracleTracer.Sessions;
using OracleTracer.Tracing;

namespace OracleTracer;

public partial class MainWindow : Window
{
    private readonly MainViewModel _viewModel;
    private DispatcherTimer? _noticeTimer;
    private bool _suppressNextRefreshNotice;
    private long _traceLoadNoticeVersion;
    private bool _closeCleanupInFlight;
    private long _acknowledgedFailedCleanupTraceInstanceId;
    private Button? _themeToggleButton;
    private System.Windows.Shapes.Path? _themeToggleGlyphPath;

    public MainWindow()
        : this(new MainViewModel())
    {
    }

    public MainWindow(MainViewModel viewModel)
    {
        InitializeComponent();
        _viewModel = viewModel ?? throw new ArgumentNullException(nameof(viewModel));
        _viewModel.SessionRefreshCompleted += SessionRefreshCompleted_Handler;
        _viewModel.TraceController.StateChanged += TraceControlStateChanged_Handler;
        ThemeManager.ThemeChanged += ThemeManager_ThemeChanged;
        DataContext = _viewModel;
    }

    public override void OnApplyTemplate()
    {
        DetachThemeToggleButton();
        base.OnApplyTemplate();
        _themeToggleButton = GetTemplateChild("PART_ThemeToggleButton") as Button;
        _themeToggleGlyphPath = GetTemplateChild("ThemeToggleGlyphPath") as System.Windows.Shapes.Path;
        if (_themeToggleButton is not null)
        {
            _themeToggleButton.Click += ThemeToggleButton_Click;
        }

        UpdateThemeToggleVisuals(ThemeManager.CurrentTheme);
    }

    protected override void OnSourceInitialized(EventArgs e)
    {
        base.OnSourceInitialized(e);
        ClampToWorkArea();
    }

    protected override void OnClosing(System.ComponentModel.CancelEventArgs e)
    {
        if (_closeCleanupInFlight)
        {
            e.Cancel = true;
            return;
        }

        SyncFailedCleanupAcknowledgment();
        if (_viewModel.NeedsCloseCleanup)
        {
            ResetFailedCleanupAcknowledgment();
            e.Cancel = true;
            _ = CleanupAndCloseAsync();
            return;
        }

        _traceLoadNoticeVersion++;
        _viewModel.CancelConnect();
        _viewModel.CancelSessionRefresh();
        _viewModel.CancelTracePathResolution();
        _viewModel.CancelTraceFileLoad();
        _viewModel.CancelExport();
        base.OnClosing(e);
    }

    private async Task CleanupAndCloseAsync()
    {
        _closeCleanupInFlight = true;
        long cleanupTraceInstanceId = _viewModel.TraceController.TraceInstanceId;
        ShowNotice("Stopping active trace before closing…");
        TraceControlOperationResult result;
        try
        {
            result = await _viewModel.StopTraceForCloseAsync();
        }
        catch (Exception)
        {
            _closeCleanupInFlight = false;
            AcknowledgeFailedCleanupAttempt(cleanupTraceInstanceId);
            ShowNotice("Trace cleanup failed before closing. Review recovery guidance before closing again.");
            return;
        }

        _closeCleanupInFlight = false;
        if (result.Phase == TraceControlPhase.Idle)
        {
            ResetFailedCleanupAcknowledgment();
            Close();
            return;
        }

        // Keep window open once so the user cannot miss unconfirmed trace recovery guidance.
        // Scope acknowledgment strictly to this failed unconfirmed attempt; never bypass stop for starting or active traces.
        if (result.Phase == TraceControlPhase.Unconfirmed && !_viewModel.NeedsCloseCleanup)
        {
            AcknowledgeFailedCleanupAttempt(cleanupTraceInstanceId);
            ShowNotice("Trace stop could not be confirmed. Review recovery guidance before closing again.");
            return;
        }

        ResetFailedCleanupAcknowledgment();
        ShowNotice("Trace cleanup did not finish before closing. Stop must complete or be confirmed before closing.");
    }

    private void TraceControlStateChanged_Handler(object? sender, TraceControlStateSnapshot snapshot)
    {
        long acknowledgedId = Volatile.Read(ref _acknowledgedFailedCleanupTraceInstanceId);
        if (acknowledgedId != 0 &&
            (snapshot.Phase != TraceControlPhase.Unconfirmed ||
             _viewModel.TraceController.TraceInstanceId != acknowledgedId))
        {
            ResetFailedCleanupAcknowledgment();
        }
    }

    private void ResetFailedCleanupAcknowledgment() =>
        Interlocked.Exchange(ref _acknowledgedFailedCleanupTraceInstanceId, 0);

    private void SyncFailedCleanupAcknowledgment()
    {
        long acknowledgedId = Volatile.Read(ref _acknowledgedFailedCleanupTraceInstanceId);
        if (acknowledgedId != 0 &&
            (_viewModel.NeedsCloseCleanup ||
             _viewModel.TraceController.Phase != TraceControlPhase.Unconfirmed ||
             _viewModel.TraceController.TraceInstanceId != acknowledgedId))
        {
            ResetFailedCleanupAcknowledgment();
        }
    }

    private void AcknowledgeFailedCleanupAttempt(long cleanupTraceInstanceId)
    {
        if (cleanupTraceInstanceId > 0 &&
            !_viewModel.NeedsCloseCleanup &&
            _viewModel.TraceController.Phase == TraceControlPhase.Unconfirmed &&
            _viewModel.TraceController.TraceInstanceId == cleanupTraceInstanceId)
        {
            Interlocked.Exchange(ref _acknowledgedFailedCleanupTraceInstanceId, cleanupTraceInstanceId);
            return;
        }

        ResetFailedCleanupAcknowledgment();
    }

    protected override void OnClosed(EventArgs e)
    {
        if (_noticeTimer is not null)
        {
            _noticeTimer.Stop();
            _noticeTimer = null;
        }

        DetachThemeToggleButton();
        ThemeManager.ThemeChanged -= ThemeManager_ThemeChanged;
        _viewModel.TraceController.StateChanged -= TraceControlStateChanged_Handler;
        _viewModel.SessionRefreshCompleted -= SessionRefreshCompleted_Handler;
        _viewModel.Dispose();
        base.OnClosed(e);
    }

    private void DetachThemeToggleButton()
    {
        if (_themeToggleButton is not null)
        {
            _themeToggleButton.Click -= ThemeToggleButton_Click;
            _themeToggleButton = null;
        }

        _themeToggleGlyphPath = null;
    }

    private void ThemeToggleButton_Click(object sender, RoutedEventArgs e)
    {
        _viewModel.ToggleTheme();
        if (_viewModel.HasThemeSaveWarning)
        {
            ShowNotice(_viewModel.ThemeSaveWarning);
        }
    }

    private void ThemeManager_ThemeChanged(object? sender, AppTheme theme)
    {
        if (!Dispatcher.CheckAccess())
        {
            Dispatcher.BeginInvoke(new Action(() => UpdateThemeToggleVisuals(theme)));
            return;
        }

        UpdateThemeToggleVisuals(theme);
    }

    private void UpdateThemeToggleVisuals(AppTheme theme)
    {
        if (_themeToggleButton is null)
        {
            return;
        }

        string actionText = ThemeManager.GetToggleActionText(theme);
        _themeToggleButton.ToolTip = actionText;
        AutomationProperties.SetName(_themeToggleButton, actionText);
        if (_themeToggleGlyphPath is not null &&
            TryFindResource(ThemeManager.GetToggleIconKey(theme)) is Geometry geometry)
        {
            _themeToggleGlyphPath.Data = geometry;
        }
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

    private async void ExportRequested_Handler(object? sender, TraceExportKind kind) =>
        await ExportInteractiveAsync(kind);

    private void CancelExportRequested_Handler(object? sender, EventArgs e)
    {
        if (_viewModel.CancelExport())
        {
            ShowNotice("Canceling export…");
        }
    }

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
            TraceControlOperationResult? traceResult = _viewModel.LastDisconnectTraceResult;
            if (traceResult is not null && traceResult.Status == TraceControlOperationStatus.Unconfirmed)
            {
                ShowNotice("Disconnected, but trace stop was unconfirmed. Review recovery guidance.");
            }
            else if (traceResult is not null && traceResult.Phase == TraceControlPhase.Unconfirmed)
            {
                ShowNotice("Disconnected with an unconfirmed trace warning. Review recovery guidance and verify manually with a DBA.");
            }
            else if (traceResult is not null && traceResult.Status == TraceControlOperationStatus.Stopped)
            {
                ShowNotice("Trace stopped and disconnected from Oracle.");
            }
            else
            {
                ShowNotice("Disconnected from Oracle.");
            }

            return;
        }

        var dialog = new ConnectDialog(_viewModel.LoadLastConnectionProfile())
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

    private async void StartTraceRequested_Handler(object? sender, EventArgs e)
    {
        if (!_viewModel.CanStartTrace)
        {
            return;
        }

        try
        {
            TraceControlOperationResult result = await _viewModel.StartTraceAsync();
            ShowNotice(result.Message);
        }
        catch (Exception)
        {
            ShowNotice("Start trace failed unexpectedly. Check session trace state before retrying.");
        }
    }

    private async void StopTraceRequested_Handler(object? sender, EventArgs e)
    {
        if (!_viewModel.CanStopTrace)
        {
            return;
        }

        try
        {
            TraceControlOperationResult result = await _viewModel.StopTraceAsync();
            ShowNotice(result.Message);
        }
        catch (Exception)
        {
            ShowNotice("Stop trace failed unexpectedly. Verify session trace state in Oracle.");
        }
    }

    private async void CheckTraceStatusRequested_Handler(object? sender, EventArgs e)
    {
        if (!_viewModel.TraceControlPanel.CanCheckStatus)
        {
            return;
        }

        try
        {
            TraceControlOperationResult result = await _viewModel.CheckTraceStatusAsync();
            ShowNotice(result.Message);
        }
        catch (Exception)
        {
            ShowNotice("Could not verify trace status. Check connection and try again.");
        }
    }

    private void ClearTraceWarningRequested_Handler(object? sender, EventArgs e)
    {
        if (!_viewModel.TraceControlPanel.CanClearWarning)
        {
            return;
        }

        TraceControlOperationResult result = _viewModel.ClearTraceWarning();
        ShowNotice(result.Message);
    }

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
        if (!_viewModel.TraceEventsPanel.CanClearTrace)
        {
            return;
        }

        bool wasLive = _viewModel.TraceEventsPanel.IsDisplayingLiveCapture;
        _traceLoadNoticeVersion++;
        _viewModel.ClearSelectedTraceFile();
        ShowNotice(wasLive ? "Retained live trace cleared." : "Selected trace file cleared.");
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
            ShowNotice("Trace options updated.");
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
        if (!_viewModel.SessionsPanel.TracePathPanel.CanConfigureMappings)
        {
            return;
        }

        var dialog = new TracePathMappingDialog(_viewModel.SessionsPanel.TracePathPanel.ConfiguredMappings)
        {
            Owner = this
        };

        if (dialog.ShowDialog() == true)
        {
            try
            {
                await _viewModel.ApplyTracePathMappingsAsync(dialog.ResultMappings);
                ShowNotice(_viewModel.SessionsPanel.TracePathPanel.HasAccessPreferenceWarning
                    ? _viewModel.SessionsPanel.TracePathPanel.AccessPreferenceWarning
                    : "Trace path mappings saved.");
            }
            catch (Exception)
            {
                ShowNotice("Could not save trace path mappings.");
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

    private async Task ExportInteractiveAsync(TraceExportKind kind)
    {
        if (!_viewModel.CanExport)
        {
            ShowNotice(_viewModel.Toolbar.ExportToolTip);
            return;
        }

        if (kind == TraceExportKind.RawTrace && !_viewModel.CanExportTraceFile)
        {
            ShowNotice(_viewModel.Toolbar.ExportTraceFileToolTip);
            return;
        }

        string warningMessage = BuildSensitiveDataWarningMessage(
            kind,
            _viewModel.TraceEventsPanel.ActiveExportSourceMetadata,
            _viewModel.TraceEventsPanel.IsExportSourceIncomplete);
        MessageBoxResult consent = MessageBox.Show(
            this,
            warningMessage,
            "Sensitive data warning",
            MessageBoxButton.OKCancel,
            MessageBoxImage.Warning,
            MessageBoxResult.Cancel);
        if (consent != MessageBoxResult.OK)
        {
            ShowNotice("Export canceled.");
            return;
        }

        string baseName = BuildSafeExportBaseName(_viewModel.TraceEventsPanel.HeaderSourceDisplayName);
        var dialog = new SaveFileDialog
        {
            AddExtension = true,
            OverwritePrompt = false,
            ValidateNames = true,
            CheckPathExists = true
        };

        switch (kind)
        {
            case TraceExportKind.RawTrace:
                dialog.Title = "Export trace file (.trc)";
                dialog.Filter = "Trace files (*.trc)|*.trc|All files (*.*)|*.*";
                dialog.DefaultExt = ".trc";
                dialog.FileName = baseName + ".trc";
                break;
            case TraceExportKind.CsvEvents:
                dialog.Title = "Export visible events (.csv)";
                dialog.Filter = "CSV files (*.csv)|*.csv|All files (*.*)|*.*";
                dialog.DefaultExt = ".csv";
                dialog.FileName = baseName + "-events.csv";
                break;
            case TraceExportKind.SqlStatements:
                dialog.Title = "Export SQL statements (.sql)";
                dialog.Filter = "SQL files (*.sql)|*.sql|All files (*.*)|*.*";
                dialog.DefaultExt = ".sql";
                dialog.FileName = baseName + "-sql.sql";
                break;
            default:
                return;
        }

        if (dialog.ShowDialog(this) != true)
        {
            return;
        }

        TraceExportResult result;
        try
        {
            result = await _viewModel.ExportAsync(kind, dialog.FileName, allowOverwrite: false);
            if (result.Status == TraceExportStatus.OverwriteConfirmationRequired)
            {
                MessageBoxResult replace = MessageBox.Show(
                    this,
                    "The destination file already exists. Replace it?",
                    "Confirm replacement",
                    MessageBoxButton.YesNo,
                    MessageBoxImage.Warning,
                    MessageBoxResult.No);
                if (replace != MessageBoxResult.Yes)
                {
                    ShowNotice("Export canceled. Existing destination file was left unchanged.");
                    return;
                }

                result = await _viewModel.ExportAsync(kind, dialog.FileName, allowOverwrite: true);
            }
        }
        catch (Exception)
        {
            ShowNotice("Export failed due to an unexpected error. Any existing destination file was left unchanged.");
            return;
        }

        ShowNotice(result.Message);
    }

    private static string BuildSensitiveDataWarningMessage(
        TraceExportKind kind,
        TraceExportSourceMetadata? metadata,
        bool isIncomplete)
    {
        string bindNote = metadata is { BindsMayBePresent: true }
            ? " Bind values may be included."
            : string.Empty;
        string incompleteNote = isIncomplete
            ? "\n\nNote: This live capture ended incomplete. Only retained filtered events will be exported."
            : string.Empty;

        return kind switch
        {
            TraceExportKind.RawTrace =>
                "Exported .trc files are saved as unencrypted plain text and may contain sensitive SQL literals, usernames, host names, or error details." +
                bindNote +
                "\n\nContinue to choose a destination file?",
            TraceExportKind.CsvEvents =>
                "Exported CSV files contain only currently filtered events in original source order, saved as unencrypted plain text. They may contain sensitive SQL text, wait/error details, and raw trace records." +
                bindNote +
                incompleteNote +
                "\n\nContinue to choose a destination file?",
            TraceExportKind.SqlStatements =>
                "Exported SQL files contain only original SQL statements from currently filtered events in original source order (without substituting bind values), saved as unencrypted plain text. They may still contain sensitive literals, comments, or identifiers." +
                incompleteNote +
                "\n\nContinue to choose a destination file?",
            _ => "Exported files are saved as unencrypted plain text and may contain sensitive data.\n\nContinue?"
        };
    }

    private static string BuildSafeExportBaseName(string? sourceName)
    {
        if (string.IsNullOrWhiteSpace(sourceName))
        {
            return "oracle-trace";
        }

        string stem;
        try
        {
            stem = Path.GetFileNameWithoutExtension(sourceName!.Trim());
        }
        catch (ArgumentException)
        {
            stem = string.Empty;
        }

        if (string.IsNullOrWhiteSpace(stem))
        {
            return "oracle-trace";
        }

        char[] invalid = Path.GetInvalidFileNameChars();
        char[] chars = stem.ToCharArray();
        for (int i = 0; i < chars.Length; i++)
        {
            if (Array.IndexOf(invalid, chars[i]) >= 0)
            {
                chars[i] = '_';
            }
        }

        string sanitized = new string(chars).Trim().TrimEnd('.');
        return sanitized.Length == 0 ? "oracle-trace" : sanitized;
    }

    private void ShowNotice(string message)
    {
        if (string.IsNullOrWhiteSpace(message))
        {
            return;
        }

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

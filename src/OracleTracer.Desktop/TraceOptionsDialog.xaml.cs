using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using OracleTracer.Features.TraceOptions;

namespace OracleTracer;

public partial class TraceOptionsDialog : Window
{
    private readonly TraceOptionsDialogViewModel _viewModel;

    public TraceOptions ResultOptions => _viewModel.ResultOptions;

    public TraceOptionsDialog(TraceOptions currentOptions)
    {
        InitializeComponent();

        _viewModel = new TraceOptionsDialogViewModel(currentOptions);
        CaptureWaitsCheckBox.IsChecked = _viewModel.CaptureWaits;
        CaptureBindsCheckBox.IsChecked = _viewModel.CaptureBindValues;
        EnableTimeLimitCheckBox.IsChecked = _viewModel.EnableTimeLimit;
        AutoStopMinutesTextBox.Text = _viewModel.AutoStopMinutesText;
        BindsWarningTextBlock.Text = TraceOptionsDialogViewModel.SensitiveBindsWarningText;
        ClientTimerDisclaimerTextBlock.Text = TraceOptionsDialogViewModel.ClientTimerLimitationText;

        UpdateBindsWarningBrush();
        UpdateTimeLimitEnabled();

        Loaded += (_, _) => CaptureWaitsCheckBox.Focus();
    }

    private void CaptureBindsCheckBox_Changed(object sender, RoutedEventArgs e) =>
        UpdateBindsWarningBrush();

    private void EnableTimeLimitCheckBox_Changed(object sender, RoutedEventArgs e)
    {
        UpdateTimeLimitEnabled();
        ClearValidationError();
    }

    private void AutoStopMinutesTextBox_TextChanged(object sender, TextChangedEventArgs e) =>
        ClearValidationError();

    private void UpdateBindsWarningBrush()
    {
        string key = CaptureBindsCheckBox.IsChecked == true ? "ErrorTextBrush" : "PendingTextBrush";
        if (TryFindResource(key) is Brush brush)
        {
            BindsWarningTextBlock.Foreground = brush;
        }
    }

    private void UpdateTimeLimitEnabled() =>
        AutoStopMinutesTextBox.IsEnabled = EnableTimeLimitCheckBox.IsChecked == true;

    private void ClearValidationError()
    {
        _viewModel.ClearValidationError();
        if (ValidationErrorTextBlock.Visibility == Visibility.Visible)
        {
            ValidationErrorTextBlock.Visibility = Visibility.Collapsed;
            ValidationErrorTextBlock.Text = string.Empty;
        }
    }

    private void SaveButton_Click(object sender, RoutedEventArgs e)
    {
        if (!_viewModel.TrySave(
                CaptureWaitsCheckBox.IsChecked == true,
                CaptureBindsCheckBox.IsChecked == true,
                EnableTimeLimitCheckBox.IsChecked == true,
                AutoStopMinutesTextBox.Text))
        {
            ValidationErrorTextBlock.Text = _viewModel.ValidationError ?? string.Empty;
            ValidationErrorTextBlock.Visibility = Visibility.Visible;
            AutoStopMinutesTextBox.Focus();
            AutoStopMinutesTextBox.SelectAll();
            return;
        }

        DialogResult = true;
    }
}

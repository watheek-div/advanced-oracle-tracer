using System.Windows;
using System.Windows.Controls;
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
        AutoStopMinutesTextBox.Text = _viewModel.AutoStopMinutesText;

        Loaded += (_, _) => CaptureWaitsCheckBox.Focus();
    }

    private void AutoStopMinutesTextBox_TextChanged(object sender, TextChangedEventArgs e)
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

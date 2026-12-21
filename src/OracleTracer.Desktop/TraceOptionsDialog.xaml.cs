using System.Globalization;
using System.Windows;
using System.Windows.Controls;

namespace OracleTracer;

public partial class TraceOptionsDialog : Window
{
    public TraceOptions ResultOptions { get; private set; }

    public TraceOptionsDialog(TraceOptions currentOptions)
    {
        InitializeComponent();

        ResultOptions = (currentOptions ?? new TraceOptions()).Clone();
        CaptureWaitsCheckBox.IsChecked = ResultOptions.CaptureWaits;
        CaptureBindsCheckBox.IsChecked = ResultOptions.CaptureBindValues;
        AutoStopMinutesTextBox.Text = ResultOptions.AutoStopMinutes.ToString(CultureInfo.InvariantCulture);

        Loaded += (_, _) => CaptureWaitsCheckBox.Focus();
    }

    private void AutoStopMinutesTextBox_TextChanged(object sender, TextChangedEventArgs e)
    {
        if (ValidationErrorTextBlock.Visibility == Visibility.Visible)
        {
            ValidationErrorTextBlock.Visibility = Visibility.Collapsed;
            ValidationErrorTextBlock.Text = string.Empty;
        }
    }

    private void SaveButton_Click(object sender, RoutedEventArgs e)
    {
        string raw = (AutoStopMinutesTextBox.Text ?? string.Empty).Trim();
        if (!int.TryParse(raw, NumberStyles.Integer, CultureInfo.InvariantCulture, out int minutes) ||
            minutes < TraceOptions.MinAutoStopMinutes ||
            minutes > TraceOptions.MaxAutoStopMinutes)
        {
            ValidationErrorTextBlock.Text =
                "Enter a whole number between " +
                TraceOptions.MinAutoStopMinutes.ToString(CultureInfo.InvariantCulture) +
                " and " +
                TraceOptions.MaxAutoStopMinutes.ToString(CultureInfo.InvariantCulture) +
                ".";
            ValidationErrorTextBlock.Visibility = Visibility.Visible;
            AutoStopMinutesTextBox.Focus();
            AutoStopMinutesTextBox.SelectAll();
            return;
        }

        ResultOptions = new TraceOptions
        {
            CaptureWaits = CaptureWaitsCheckBox.IsChecked == true,
            CaptureBindValues = CaptureBindsCheckBox.IsChecked == true,
            AutoStopMinutes = minutes
        };
        DialogResult = true;
    }
}

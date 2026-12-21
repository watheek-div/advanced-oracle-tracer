using System.Windows;
using System.Windows.Controls;
using OracleTracer.Connection;
using OracleTracer.Features.Connection;

namespace OracleTracer;

public partial class ConnectDialog : Window
{
    private readonly ConnectDialogViewModel _viewModel = new();

    public ConnectDialog()
    {
        InitializeComponent();
        IdentifierKindComboBox.ItemsSource = _viewModel.IdentifierOptions;
        IdentifierKindComboBox.SelectedIndex = 0;
        PortTextBox.Text = ConnectDialogViewModel.DefaultPortText;

        Loaded += (_, _) => HostTextBox.Focus();
    }

    public OracleConnectionSettings? Result => _viewModel.Result;

    private void IdentifierKindComboBox_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        _viewModel.SelectedIdentifierIndex = IdentifierKindComboBox.SelectedIndex;
        if (DatabaseNameLabel is null)
        {
            return;
        }

        DatabaseNameLabel.Text = _viewModel.DatabaseNameLabel;
    }

    private void Input_TextChanged(object sender, TextChangedEventArgs e) => ClearError();

    private void PasswordInput_PasswordChanged(object sender, RoutedEventArgs e) => ClearError();

    private void ConnectButton_Click(object sender, RoutedEventArgs e)
    {
        if (!_viewModel.TryCreateSettings(
                HostTextBox.Text,
                PortTextBox.Text,
                DatabaseNameTextBox.Text,
                UsernameTextBox.Text,
                PasswordInput.Password,
                out ConnectField focusField))
        {
            ShowError(_viewModel.ValidationError ?? string.Empty, ResolveFocusTarget(focusField));
            return;
        }

        DialogResult = true;
    }

    private Control ResolveFocusTarget(ConnectField field) => field switch
    {
        ConnectField.Port => PortTextBox,
        ConnectField.DatabaseName => DatabaseNameTextBox,
        ConnectField.Username => UsernameTextBox,
        ConnectField.Password => PasswordInput,
        _ => HostTextBox
    };

    private void ClearError()
    {
        _viewModel.ClearValidationError();
        if (ValidationErrorTextBlock.Visibility == Visibility.Visible)
        {
            ValidationErrorTextBlock.Text = string.Empty;
            ValidationErrorTextBlock.Visibility = Visibility.Collapsed;
        }
    }

    private void ShowError(string message, Control focusTarget)
    {
        ValidationErrorTextBlock.Text = message;
        ValidationErrorTextBlock.Visibility = Visibility.Visible;
        focusTarget.Focus();

        if (focusTarget is TextBox textBox)
        {
            textBox.SelectAll();
        }
    }
}

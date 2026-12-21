using System.Globalization;
using System.Windows;
using System.Windows.Controls;
using OracleTracer.Connection;

namespace OracleTracer;

public partial class ConnectDialog : Window
{
    private const string ServiceNameOption = "Service name";
    private const string SidOption = "SID";

    public ConnectDialog()
    {
        InitializeComponent();
        IdentifierKindComboBox.ItemsSource = new[] { ServiceNameOption, SidOption };
        IdentifierKindComboBox.SelectedIndex = 0;
        PortTextBox.Text = "1521";

        Loaded += (_, _) => HostTextBox.Focus();
    }

    public OracleConnectionSettings? Result { get; private set; }

    private void IdentifierKindComboBox_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (DatabaseNameLabel is null)
        {
            return;
        }

        DatabaseNameLabel.Text = IdentifierKindComboBox.SelectedIndex == 1 ? "SID" : "Service name";
    }

    private void Input_TextChanged(object sender, TextChangedEventArgs e) => ClearError();

    private void PasswordInput_PasswordChanged(object sender, RoutedEventArgs e) => ClearError();

    private void ConnectButton_Click(object sender, RoutedEventArgs e)
    {
        string host = HostTextBox.Text.Trim();
        string? error = OracleInputValidator.ValidateHost(host);
        if (error is not null)
        {
            ShowError(error, HostTextBox);
            return;
        }

        string portText = PortTextBox.Text.Trim();
        if (!int.TryParse(portText, NumberStyles.None, CultureInfo.InvariantCulture, out int port) ||
            OracleInputValidator.ValidatePort(port) is string portError)
        {
            ShowError("Enter a port number between 1 and 65535.", PortTextBox);
            return;
        }

        OracleIdentifierKind identifierKind = IdentifierKindComboBox.SelectedIndex == 1
            ? OracleIdentifierKind.Sid
            : OracleIdentifierKind.ServiceName;

        string databaseName = DatabaseNameTextBox.Text.Trim();
        error = OracleInputValidator.ValidateDatabaseName(databaseName);
        if (error is not null)
        {
            ShowError(error, DatabaseNameTextBox);
            return;
        }

        string username = UsernameTextBox.Text.Trim();
        error = OracleInputValidator.ValidateUsername(username);
        if (error is not null)
        {
            ShowError(error, UsernameTextBox);
            return;
        }

        if (PasswordInput.Password.Length == 0)
        {
            ShowError("Enter the password.", PasswordInput);
            return;
        }

        Result = new OracleConnectionSettings(
            host,
            port,
            identifierKind,
            databaseName,
            username,
            PasswordInput.Password);
        DialogResult = true;
    }

    private void ClearError()
    {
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

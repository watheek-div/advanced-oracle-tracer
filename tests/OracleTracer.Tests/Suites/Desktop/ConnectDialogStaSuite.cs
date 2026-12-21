using System;
using System.Windows;
using System.Windows.Controls;
using OracleTracer.Tests.Support;
using OracleTracer.Tests.TestDoubles.Desktop;

namespace OracleTracer.Tests.Suites.Desktop;

internal static class ConnectDialogStaSuite
{
    public static void TestConnectDialogCreationAndValidation()
    {
        WpfStaHost.EnsureApplication();
        var dialog = new ConnectDialog();
        try
        {
            TextBox portBox = WpfStaHost.RequireControl<TextBox>(dialog, "PortTextBox");
            TestAssert.Equal("1521", portBox.Text);

            ComboBox identifierKind = WpfStaHost.RequireControl<ComboBox>(dialog, "IdentifierKindComboBox");
            TestAssert.Equal(2, identifierKind.Items.Count);
            TestAssert.Equal(0, identifierKind.SelectedIndex);

            TextBlock databaseNameLabel = WpfStaHost.RequireControl<TextBlock>(dialog, "DatabaseNameLabel");
            identifierKind.SelectedIndex = 1;
            TestAssert.Equal("SID", databaseNameLabel.Text);

            Button connectButton = WpfStaHost.RequireControl<Button>(dialog, "ConnectButton");
            TextBlock validationError = WpfStaHost.RequireControl<TextBlock>(dialog, "ValidationErrorTextBlock");

            connectButton.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            TestAssert.Equal(Visibility.Visible, validationError.Visibility);
            TestAssert.True(validationError.Text.Length > 0, "Validation error text should be shown.");
            TestAssert.True(dialog.Result is null, "Invalid input must not produce settings.");

            WpfStaHost.RequireControl<TextBox>(dialog, "HostTextBox").Text = "db.example.test";
            connectButton.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            TestAssert.True(validationError.Visibility == Visibility.Visible, "Empty database name should be rejected.");
            TestAssert.True(
                validationError.Text.Contains("service", StringComparison.OrdinalIgnoreCase) ||
                validationError.Text.Contains("SID", StringComparison.OrdinalIgnoreCase),
                "Database name validation message should be shown.");
            TestAssert.True(dialog.Result is null, "Invalid input must not produce settings.");
        }
        finally
        {
            dialog.Close();
        }
    }
}

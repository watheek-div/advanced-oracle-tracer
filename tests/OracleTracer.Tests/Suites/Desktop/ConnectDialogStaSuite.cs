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

    public static void TestConnectDialogInputLayoutAndTemplatesInBothModes()
    {
        WpfStaHost.EnsureApplication();
        var dialog = new ConnectDialog();
        PasswordBox? passwordInput = null;
        try
        {
            var content = (FrameworkElement)dialog.Content;
            TextBox hostBox = WpfStaHost.RequireControl<TextBox>(dialog, "HostTextBox");
            ComboBox identifierKind = WpfStaHost.RequireControl<ComboBox>(dialog, "IdentifierKindComboBox");
            TextBox databaseNameBox = WpfStaHost.RequireControl<TextBox>(dialog, "DatabaseNameTextBox");
            passwordInput = WpfStaHost.RequireControl<PasswordBox>(dialog, "PasswordInput");
            Control[] inputs = { hostBox, WpfStaHost.RequireControl<TextBox>(dialog, "PortTextBox"), identifierKind, databaseNameBox, WpfStaHost.RequireControl<TextBox>(dialog, "UsernameTextBox"), passwordInput };
            void Layout() { content.Measure(new Size(dialog.Width, double.PositiveInfinity)); content.Arrange(new Rect(0, 0, dialog.Width, content.DesiredSize.Height)); content.UpdateLayout(); }

            foreach (int mode in new[] { 0, 1 })
            {
                identifierKind.SelectedIndex = mode;
                if (mode == 1) { databaseNameBox.Text = "SAMPLE_gpy"; passwordInput.Password = "SyntheticOnly!1"; }
                Layout();
                WpfStaHost.PumpDispatcher();
                Layout();

                double expected = hostBox.ActualHeight;
                TestAssert.True(expected > 0, "Expected positive input height in mode " + mode + ".");
                foreach (Control input in inputs)
                    TestAssert.True(input.ActualHeight > 0 && Math.Abs(input.ActualHeight - expected) <= 1.0,
                        "Mode " + mode + ": " + input.Name + " height " + input.ActualHeight + " != " + expected + ".");
            }

            TestAssert.True(passwordInput.PasswordChar != '\0', "Native PasswordBox masking must remain enabled.");
            var passwordBorder = passwordInput.Template?.FindName("Bd", passwordInput) as Border;
            TestAssert.True(passwordBorder is not null && passwordBorder.CornerRadius == new CornerRadius(6),
                "PasswordBox border must use rounded corners.");
        }
        finally
        {
            if (passwordInput is not null) passwordInput.Password = string.Empty;
            dialog.Close();
        }
    }
}

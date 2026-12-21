using System.Collections.Generic;
using System.Globalization;
using OracleTracer.Connection;

namespace OracleTracer.Features.Connection;

public enum ConnectField
{
    Host,
    Port,
    DatabaseName,
    Username,
    Password
}

public sealed class ConnectDialogViewModel
{
    public const string ServiceNameOption = "Service name";
    public const string SidOption = "SID";
    public const string DefaultPortText = "1521";

    public ConnectDialogViewModel()
    {
        IdentifierOptions = new[] { ServiceNameOption, SidOption };
    }

    public IReadOnlyList<string> IdentifierOptions { get; }

    public int SelectedIdentifierIndex { get; set; }

    public string DatabaseNameLabel => SelectedIdentifierIndex == 1 ? SidOption : ServiceNameOption;

    public OracleConnectionSettings? Result { get; private set; }

    public string? ValidationError { get; private set; }

    public void ClearValidationError() => ValidationError = null;

    public bool TryCreateSettings(
        string? hostInput,
        string? portInput,
        string? databaseNameInput,
        string? usernameInput,
        string? passwordInput,
        out ConnectField focusField)
    {
        string host = (hostInput ?? string.Empty).Trim();
        string? error = OracleInputValidator.ValidateHost(host);
        if (error is not null)
        {
            ValidationError = error;
            focusField = ConnectField.Host;
            return false;
        }

        string portText = (portInput ?? string.Empty).Trim();
        if (!int.TryParse(portText, NumberStyles.None, CultureInfo.InvariantCulture, out int port) ||
            OracleInputValidator.ValidatePort(port) is not null)
        {
            ValidationError = "Enter a port number between 1 and 65535.";
            focusField = ConnectField.Port;
            return false;
        }

        OracleIdentifierKind identifierKind = SelectedIdentifierIndex == 1
            ? OracleIdentifierKind.Sid
            : OracleIdentifierKind.ServiceName;

        string databaseName = (databaseNameInput ?? string.Empty).Trim();
        error = OracleInputValidator.ValidateDatabaseName(databaseName);
        if (error is not null)
        {
            ValidationError = error;
            focusField = ConnectField.DatabaseName;
            return false;
        }

        string username = (usernameInput ?? string.Empty).Trim();
        error = OracleInputValidator.ValidateUsername(username);
        if (error is not null)
        {
            ValidationError = error;
            focusField = ConnectField.Username;
            return false;
        }

        string password = passwordInput ?? string.Empty;
        if (password.Length == 0)
        {
            ValidationError = "Enter the password.";
            focusField = ConnectField.Password;
            return false;
        }

        ValidationError = null;
        Result = new OracleConnectionSettings(
            host,
            port,
            identifierKind,
            databaseName,
            username,
            password);
        focusField = ConnectField.Host;
        return true;
    }
}

using System.Globalization;
using System.Text.RegularExpressions;

namespace OracleTracer.Connection;

public static class OracleInputValidator
{
    private const int MaxHostLength = 255;
    private const int MaxIdentifierLength = 128;

    private static readonly Regex HostPattern =
        new("^[A-Za-z0-9](?:[A-Za-z0-9.-]*[A-Za-z0-9])?$", RegexOptions.Compiled | RegexOptions.CultureInvariant);

    private static readonly Regex IdentifierPattern =
        new("^[A-Za-z0-9][A-Za-z0-9._$#-]*$", RegexOptions.Compiled | RegexOptions.CultureInvariant);

    public static string? ValidateHost(string? host)
    {
        string value = (host ?? string.Empty).Trim();
        if (value.Length == 0)
        {
            return "Enter a host name or IP address.";
        }

        if (value.Length > MaxHostLength)
        {
            return "The host must be " + MaxHostLength.ToString(CultureInfo.InvariantCulture) + " characters or fewer.";
        }

        if (!HostPattern.IsMatch(value))
        {
            return "Use only letters, digits, dots, and hyphens in the host. IPv6 addresses are not supported.";
        }

        return null;
    }

    public static string? ValidateDatabaseName(string? databaseName)
    {
        string value = (databaseName ?? string.Empty).Trim();
        if (value.Length == 0)
        {
            return "Enter a service name or SID.";
        }

        if (value.Length > MaxIdentifierLength)
        {
            return "The service name or SID must be " + MaxIdentifierLength.ToString(CultureInfo.InvariantCulture) + " characters or fewer.";
        }

        if (!IdentifierPattern.IsMatch(value))
        {
            return "Use only letters, digits, dot, underscore, dollar, hash, or hyphen in the service name or SID.";
        }

        return null;
    }

    public static string? ValidateUsername(string? username)
    {
        string value = (username ?? string.Empty).Trim();
        if (value.Length == 0)
        {
            return "Enter the user name.";
        }

        if (value.Length > MaxIdentifierLength)
        {
            return "The user name must be " + MaxIdentifierLength.ToString(CultureInfo.InvariantCulture) + " characters or fewer.";
        }

        if (!IdentifierPattern.IsMatch(value))
        {
            return "Use only letters, digits, dot, underscore, dollar, hash, or hyphen in the user name.";
        }

        return null;
    }

    public static string? ValidatePort(int port)
    {
        return port is >= 1 and <= 65535
            ? null
            : "Enter a port number between 1 and 65535.";
    }
}

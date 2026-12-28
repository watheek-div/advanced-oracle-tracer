namespace OracleTracer.Connection;

public sealed class DatabaseIdentity
{
    public const string Unknown = "Unknown";

    public DatabaseIdentity(string? databaseName, string? instanceName, string? serverVersion = null)
    {
        DatabaseName = string.IsNullOrWhiteSpace(databaseName) ? Unknown : databaseName!.Trim();
        InstanceName = string.IsNullOrWhiteSpace(instanceName) ? Unknown : instanceName!.Trim();
        ServerVersion = NormalizeServerVersion(serverVersion);
    }

    public string DatabaseName { get; }
    public string InstanceName { get; }
    public string? ServerVersion { get; }

    public string DisplayText => DatabaseName + " (" + InstanceName + ")";

    private static string? NormalizeServerVersion(string? serverVersion)
    {
        if (string.IsNullOrWhiteSpace(serverVersion))
        {
            return null;
        }

        string trimmed = serverVersion!.Trim();
        int dotCount = 0;
        bool segmentHasDigit = false;
        for (int i = 0; i < trimmed.Length; i++)
        {
            char ch = trimmed[i];
            if (ch >= '0' && ch <= '9')
            {
                segmentHasDigit = true;
            }
            else if (ch == '.')
            {
                if (!segmentHasDigit)
                {
                    return null;
                }

                dotCount++;
                segmentHasDigit = false;
            }
            else
            {
                return null;
            }
        }

        return dotCount >= 1 && segmentHasDigit ? trimmed : null;
    }
}

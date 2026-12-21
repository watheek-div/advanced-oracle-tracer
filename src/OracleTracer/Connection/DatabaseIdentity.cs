namespace OracleTracer.Connection;

public sealed class DatabaseIdentity
{
    public const string Unknown = "Unknown";

    public DatabaseIdentity(string? databaseName, string? instanceName)
    {
        DatabaseName = string.IsNullOrWhiteSpace(databaseName) ? Unknown : databaseName!.Trim();
        InstanceName = string.IsNullOrWhiteSpace(instanceName) ? Unknown : instanceName!.Trim();
    }

    public string DatabaseName { get; }
    public string InstanceName { get; }

    public string DisplayText => DatabaseName + " (" + InstanceName + ")";
}

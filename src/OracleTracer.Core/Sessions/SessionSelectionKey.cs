using System;
using OracleTracer.Connection;

namespace OracleTracer.Sessions;

public sealed class SessionSelectionKey : IEquatable<SessionSelectionKey>
{
    public SessionSelectionKey(string? databaseName, string? instanceName, int sid, int serialNumber)
    {
        DatabaseName = string.IsNullOrWhiteSpace(databaseName) ? DatabaseIdentity.Unknown : databaseName!.Trim();
        InstanceName = string.IsNullOrWhiteSpace(instanceName) ? DatabaseIdentity.Unknown : instanceName!.Trim();
        Sid = sid;
        SerialNumber = serialNumber;
    }

    public SessionSelectionKey(DatabaseIdentity identity, int sid, int serialNumber)
        : this(identity?.DatabaseName, identity?.InstanceName, sid, serialNumber)
    {
    }

    public string DatabaseName { get; }
    public string InstanceName { get; }
    public int Sid { get; }
    public int SerialNumber { get; }

    public bool Equals(SessionSelectionKey? other)
    {
        if (other is null)
        {
            return false;
        }

        if (ReferenceEquals(this, other))
        {
            return true;
        }

        return Sid == other.Sid &&
               SerialNumber == other.SerialNumber &&
               string.Equals(DatabaseName, other.DatabaseName, StringComparison.OrdinalIgnoreCase) &&
               string.Equals(InstanceName, other.InstanceName, StringComparison.OrdinalIgnoreCase);
    }

    public override bool Equals(object? obj) =>
        Equals(obj as SessionSelectionKey);

    public override int GetHashCode()
    {
        unchecked
        {
            int hash = 17;
            hash = (hash * 31) + StringComparer.OrdinalIgnoreCase.GetHashCode(DatabaseName);
            hash = (hash * 31) + StringComparer.OrdinalIgnoreCase.GetHashCode(InstanceName);
            hash = (hash * 31) + Sid;
            hash = (hash * 31) + SerialNumber;
            return hash;
        }
    }
}

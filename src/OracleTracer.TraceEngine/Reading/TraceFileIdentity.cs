using System;

namespace OracleTracer.Reading;

public readonly struct TraceFileIdentity : IEquatable<TraceFileIdentity>
{
    public TraceFileIdentity(
        uint volumeSerialNumber,
        ulong fileId,
        long? creationTimeUtcTicks = null)
    {
        VolumeSerialNumber = volumeSerialNumber;
        FileId = fileId;
        CreationTimeUtcTicks = creationTimeUtcTicks;
    }

    public uint VolumeSerialNumber { get; }

    public ulong FileId { get; }

    public long? CreationTimeUtcTicks { get; }

    public bool HasStrongIdentity => VolumeSerialNumber != 0 || FileId != 0;

    public bool MatchesSameFile(TraceFileIdentity other)
    {
        if (HasStrongIdentity != other.HasStrongIdentity)
        {
            return false;
        }

        if (HasStrongIdentity)
        {
            if (VolumeSerialNumber != other.VolumeSerialNumber || FileId != other.FileId)
            {
                return false;
            }
        }

        if (CreationTimeUtcTicks.HasValue && other.CreationTimeUtcTicks.HasValue)
        {
            return CreationTimeUtcTicks.Value == other.CreationTimeUtcTicks.Value;
        }

        return HasStrongIdentity || (!CreationTimeUtcTicks.HasValue && !other.CreationTimeUtcTicks.HasValue);
    }

    public bool Equals(TraceFileIdentity other) =>
        VolumeSerialNumber == other.VolumeSerialNumber &&
        FileId == other.FileId &&
        CreationTimeUtcTicks == other.CreationTimeUtcTicks;

    public override bool Equals(object? obj) =>
        obj is TraceFileIdentity other && Equals(other);

    public override int GetHashCode()
    {
        unchecked
        {
            int hash = (int)VolumeSerialNumber;
            hash = (hash * 397) ^ FileId.GetHashCode();
            hash = (hash * 397) ^ CreationTimeUtcTicks.GetHashCode();
            return hash;
        }
    }

    public static bool operator ==(TraceFileIdentity left, TraceFileIdentity right) => left.Equals(right);

    public static bool operator !=(TraceFileIdentity left, TraceFileIdentity right) => !left.Equals(right);

    public override string ToString() =>
        VolumeSerialNumber.ToString("X8") + ":" + FileId.ToString("X16");
}

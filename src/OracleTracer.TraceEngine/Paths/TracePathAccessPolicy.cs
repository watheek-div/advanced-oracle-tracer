using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;

namespace OracleTracer.Paths;

public sealed class TracePathAccessPolicy
{
    public static readonly TracePathAccessPolicy Disabled =
        new(TracePathAccessMode.Unselected, Array.Empty<TracePathMapping>());

    public TracePathAccessPolicy(
        TracePathAccessMode mode,
        IEnumerable<TracePathMapping>? mappings = null)
    {
        Mode = mode;

        if (mode == TracePathAccessMode.PathMapping && mappings is not null)
        {
            var copy = new List<TracePathMapping>();
            foreach (TracePathMapping mapping in mappings)
            {
                if (mapping is not null)
                {
                    copy.Add(mapping);
                }
            }

            Mappings = new ReadOnlyCollection<TracePathMapping>(copy);
        }
        else
        {
            Mappings = new ReadOnlyCollection<TracePathMapping>(Array.Empty<TracePathMapping>());
        }
    }

    public TracePathAccessPolicy(bool allowDirectLocalAccess, IEnumerable<TracePathMapping>? mappings)
        : this(
            ResolveExclusiveMode(allowDirectLocalAccess, mappings),
            allowDirectLocalAccess ? null : mappings)
    {
    }

    public TracePathAccessMode Mode { get; }
    public bool AllowDirectLocalAccess => Mode == TracePathAccessMode.LocalAccess;
    public IReadOnlyList<TracePathMapping> Mappings { get; }

    public static TracePathAccessPolicy ForLocalAccess() =>
        new(TracePathAccessMode.LocalAccess, Array.Empty<TracePathMapping>());

    public static TracePathAccessPolicy ForPathMapping(IEnumerable<TracePathMapping>? mappings) =>
        new(TracePathAccessMode.PathMapping, mappings);

    private static TracePathAccessMode ResolveExclusiveMode(
        bool allowDirectLocalAccess,
        IEnumerable<TracePathMapping>? mappings)
    {
        bool hasMappings = HasAnyMapping(mappings);
        if (allowDirectLocalAccess && hasMappings)
        {
            throw new ArgumentException(
                "Local access and path mappings are mutually exclusive.",
                nameof(mappings));
        }

        if (allowDirectLocalAccess)
        {
            return TracePathAccessMode.LocalAccess;
        }

        return hasMappings
            ? TracePathAccessMode.PathMapping
            : TracePathAccessMode.Unselected;
    }

    private static bool HasAnyMapping(IEnumerable<TracePathMapping>? mappings)
    {
        if (mappings is null)
        {
            return false;
        }

        foreach (TracePathMapping mapping in mappings)
        {
            if (mapping is not null)
            {
                return true;
            }
        }

        return false;
    }
}

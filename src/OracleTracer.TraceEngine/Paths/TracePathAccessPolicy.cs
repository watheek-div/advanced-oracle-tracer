using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;

namespace OracleTracer.Paths;

public sealed class TracePathAccessPolicy
{
    public static readonly TracePathAccessPolicy Disabled =
        new(allowDirectLocalAccess: false, mappings: Array.Empty<TracePathMapping>());

    public TracePathAccessPolicy(bool allowDirectLocalAccess, IEnumerable<TracePathMapping>? mappings)
    {
        AllowDirectLocalAccess = allowDirectLocalAccess;

        var copy = new List<TracePathMapping>();
        if (mappings is not null)
        {
            foreach (TracePathMapping mapping in mappings)
            {
                if (mapping is not null)
                {
                    copy.Add(mapping);
                }
            }
        }

        Mappings = new ReadOnlyCollection<TracePathMapping>(copy);
    }

    public bool AllowDirectLocalAccess { get; }
    public IReadOnlyList<TracePathMapping> Mappings { get; }
}

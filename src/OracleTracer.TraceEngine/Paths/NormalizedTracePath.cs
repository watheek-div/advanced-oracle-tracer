using System;
using System.Collections.Generic;

namespace OracleTracer.Paths;

public sealed class NormalizedTracePath
{
    public NormalizedTracePath(
        TracePathKind kind,
        string root,
        IReadOnlyList<string> segments,
        string canonicalPath)
    {
        Kind = kind;
        Root = root ?? throw new ArgumentNullException(nameof(root));
        Segments = segments ?? throw new ArgumentNullException(nameof(segments));
        CanonicalPath = canonicalPath ?? throw new ArgumentNullException(nameof(canonicalPath));
    }

    public TracePathKind Kind { get; }
    public string Root { get; }
    public IReadOnlyList<string> Segments { get; }
    public string CanonicalPath { get; }

    public StringComparison SegmentComparison =>
        Kind == TracePathKind.LinuxAbsolute
            ? StringComparison.Ordinal
            : StringComparison.OrdinalIgnoreCase;
}

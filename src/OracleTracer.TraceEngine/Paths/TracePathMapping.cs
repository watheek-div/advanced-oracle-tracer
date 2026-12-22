using System;

namespace OracleTracer.Paths;

public sealed class TracePathMapping
{
    private TracePathMapping(
        string serverDirectory,
        string localOrUncDirectory,
        NormalizedTracePath parsedServer,
        NormalizedTracePath parsedTarget)
    {
        ServerDirectory = serverDirectory;
        LocalOrUncDirectory = localOrUncDirectory;
        ParsedServer = parsedServer;
        ParsedTarget = parsedTarget;
    }

    public string ServerDirectory { get; }
    public string LocalOrUncDirectory { get; }
    public string NormalizedServerDirectory => ParsedServer.CanonicalPath;
    public string NormalizedTargetDirectory => ParsedTarget.CanonicalPath;

    internal NormalizedTracePath ParsedServer { get; }
    internal NormalizedTracePath ParsedTarget { get; }

    public static bool TryCreate(
        string? serverDirectory,
        string? localOrUncDirectory,
        out TracePathMapping? mapping,
        out string? error,
        out bool invalidServerField)
    {
        mapping = null;
        error = null;
        invalidServerField = true;

        if (!TracePathValidator.TryParseSourcePath(
                serverDirectory,
                allowTrailingSeparator: true,
                out NormalizedTracePath? parsedServer,
                out string? serverError))
        {
            error = "Server directory: " + (serverError ?? "Enter a valid absolute directory path.");
            return false;
        }

        invalidServerField = false;
        if (!TracePathValidator.TryParseTargetDirectory(
                localOrUncDirectory,
                out NormalizedTracePath? parsedTarget,
                out string? targetError))
        {
            error = "Target directory: " + (targetError ?? "Enter a valid local Windows or UNC directory path.");
            return false;
        }

        mapping = new TracePathMapping(
            parsedServer!.CanonicalPath,
            parsedTarget!.CanonicalPath,
            parsedServer,
            parsedTarget);
        return true;
    }

    public static TracePathMapping Create(string serverDirectory, string localOrUncDirectory)
    {
        if (!TryCreate(serverDirectory, localOrUncDirectory, out TracePathMapping? mapping, out string? error, out _))
        {
            throw new ArgumentException(error ?? "Invalid trace path mapping.");
        }

        return mapping!;
    }

    public bool HasSameServerDirectory(TracePathMapping? other)
    {
        if (other is null)
        {
            return false;
        }

        if (ParsedServer.Kind != other.ParsedServer.Kind)
        {
            return false;
        }

        StringComparison comparison = ParsedServer.SegmentComparison;
        if (!string.Equals(ParsedServer.Root, other.ParsedServer.Root, comparison))
        {
            return false;
        }

        if (ParsedServer.Segments.Count != other.ParsedServer.Segments.Count)
        {
            return false;
        }

        for (int i = 0; i < ParsedServer.Segments.Count; i++)
        {
            if (!string.Equals(ParsedServer.Segments[i], other.ParsedServer.Segments[i], comparison))
            {
                return false;
            }
        }

        return true;
    }

    public bool HasSameTargetDirectory(TracePathMapping? other)
    {
        if (other is null)
        {
            return false;
        }

        if (ParsedTarget.Kind != other.ParsedTarget.Kind)
        {
            return false;
        }

        if (!string.Equals(ParsedTarget.Root, other.ParsedTarget.Root, StringComparison.OrdinalIgnoreCase))
        {
            return false;
        }

        if (ParsedTarget.Segments.Count != other.ParsedTarget.Segments.Count)
        {
            return false;
        }

        for (int i = 0; i < ParsedTarget.Segments.Count; i++)
        {
            if (!string.Equals(ParsedTarget.Segments[i], other.ParsedTarget.Segments[i], StringComparison.OrdinalIgnoreCase))
            {
                return false;
            }
        }

        return true;
    }
}

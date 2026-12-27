using System;
using System.Collections.Generic;
using System.IO;

namespace OracleTracer.Paths;

public static class TracePathValidator
{
    private static readonly char[] InvalidPathChars = new[] { '*', '?', '"', '<', '>', '|', ':' };

    public static TraceServerMode ClassifyServerMode(string? server)
    {
        if (string.IsNullOrWhiteSpace(server))
        {
            return TraceServerMode.Unknown;
        }

        return server!.Trim().ToUpperInvariant() switch
        {
            "DEDICATED" => TraceServerMode.Dedicated,
            "SHARED" => TraceServerMode.Shared,
            "POOLED" => TraceServerMode.Pooled,
            "PSEUDO" => TraceServerMode.Pseudo,
            "NONE" => TraceServerMode.None,
            _ => TraceServerMode.Unknown
        };
    }

    public static bool TryParseSourcePath(
        string? rawPath,
        bool allowTrailingSeparator,
        out NormalizedTracePath? parsed,
        out string? error)
    {
        parsed = null;
        error = null;

        if (string.IsNullOrWhiteSpace(rawPath))
        {
            error = "Enter an absolute path.";
            return false;
        }

        string candidate = rawPath!;
        if (ContainsControlChar(candidate))
        {
            error = "Path must not contain control characters.";
            return false;
        }

        if (allowTrailingSeparator)
        {
            candidate = candidate.Trim();
        }
        else if (!string.Equals(candidate, candidate.Trim(), StringComparison.Ordinal))
        {
            error = "Trace file path must not have leading or trailing whitespace.";
            return false;
        }

        if (candidate.Length == 0)
        {
            error = "Enter an absolute path.";
            return false;
        }

        if (IsDeviceOrExtendedPrefix(candidate))
        {
            error = "Device and extended-length path prefixes are not allowed.";
            return false;
        }

        if (candidate.Length >= 2 && IsSeparator(candidate[0]) && IsSeparator(candidate[1]))
        {
            if (candidate[0] != candidate[1])
            {
                error = "Mixed leading path separators are not allowed.";
                return false;
            }

            if (candidate.Length >= 3 && IsSeparator(candidate[2]))
            {
                error = "Path must not start with three or more separators.";
                return false;
            }

            return TryParseUncPath(candidate, allowTrailingSeparator, out parsed, out error);
        }

        if (candidate.Length >= 2 && IsAsciiLetter(candidate[0]) && candidate[1] == ':')
        {
            return TryParseWindowsDrivePath(candidate, allowTrailingSeparator, out parsed, out error);
        }

        if (candidate[0] == '/')
        {
            return TryParseLinuxAbsolutePath(candidate, allowTrailingSeparator, out parsed, out error);
        }

        if (candidate[0] == '\\')
        {
            error = "Single leading backslash paths are drive-relative and not allowed. Use a drive path (C:\\...) or UNC path (\\\\server\\share\\...).";
            return false;
        }

        error = "Path must be an absolute Linux (/...), Windows (C:\\...), or UNC (\\\\server\\share\\...) path.";
        return false;
    }

    public static bool TryParseTargetDirectory(
        string? rawPath,
        out NormalizedTracePath? parsed,
        out string? error)
    {
        if (!TryParseSourcePath(rawPath, allowTrailingSeparator: true, out parsed, out error))
        {
            return false;
        }

        if (parsed!.Kind == TracePathKind.LinuxAbsolute)
        {
            parsed = null;
            error = "Target directory must be a local Windows path (e.g. Z:\\traces) or UNC path (e.g. \\\\server\\share\\traces).";
            return false;
        }

        return true;
    }

    public static bool TryParseWindowsFilePath(
        string? rawPath,
        out NormalizedTracePath? parsed,
        out string? error)
    {
        if (!TryParseSourcePath(rawPath, allowTrailingSeparator: false, out parsed, out error))
        {
            return false;
        }

        if (parsed!.Kind == TracePathKind.LinuxAbsolute)
        {
            parsed = null;
            error = "Resolved trace file path must be a Windows local path or UNC path.";
            return false;
        }

        return true;
    }

    public static bool TryCombineAndVerifyWithinTarget(
        NormalizedTracePath target,
        IReadOnlyList<string> relativeSegments,
        out string? resolvedPath,
        out string? error)
    {
        resolvedPath = null;
        error = null;

        if (target is null)
        {
            error = "Target directory is required.";
            return false;
        }

        if (target.Kind == TracePathKind.LinuxAbsolute)
        {
            error = "Target directory must be a Windows local or UNC path.";
            return false;
        }

        if (relativeSegments is null || relativeSegments.Count == 0)
        {
            error = "Resolved trace path must specify a file inside the mapped directory.";
            return false;
        }

        string combined = target.CanonicalPath;
        for (int i = 0; i < relativeSegments.Count; i++)
        {
            string segment = relativeSegments[i];
            if (!TryValidateSegment(segment, out error))
            {
                return false;
            }

            try
            {
                combined = Path.Combine(combined, segment);
            }
            catch (Exception ex) when (ex is ArgumentException || ex is NotSupportedException)
            {
                error = "The combined trace file path is not valid.";
                return false;
            }
        }

        string fullTargetPath;
        string fullResolvedPath;
        try
        {
            fullTargetPath = Path.GetFullPath(target.CanonicalPath);
            fullResolvedPath = Path.GetFullPath(combined);
        }
        catch (PathTooLongException)
        {
            error = "The resolved trace file path exceeds the maximum supported path length.";
            return false;
        }
        catch (Exception ex) when (ex is ArgumentException || ex is NotSupportedException)
        {
            error = "The resolved trace file path is not valid.";
            return false;
        }

        if (!TryParseTargetDirectory(fullTargetPath, out NormalizedTracePath? parsedTarget, out error) ||
            !TryParseWindowsFilePath(fullResolvedPath, out NormalizedTracePath? parsedResolved, out error))
        {
            error = "The resolved trace file path failed boundary validation.";
            return false;
        }

        if (!IsStrictlyWithin(parsedResolved!, parsedTarget!))
        {
            error = "Resolved trace path escapes the configured target directory boundary.";
            return false;
        }

        resolvedPath = parsedResolved!.CanonicalPath;
        return true;
    }

    public static bool IsStrictlyWithin(NormalizedTracePath candidate, NormalizedTracePath directory)
    {
        if (candidate is null || directory is null)
        {
            return false;
        }

        if (candidate.Kind != directory.Kind)
        {
            return false;
        }

        StringComparison comparison = directory.SegmentComparison;
        if (!string.Equals(candidate.Root, directory.Root, comparison))
        {
            return false;
        }

        if (candidate.Segments.Count <= directory.Segments.Count)
        {
            return false;
        }

        for (int i = 0; i < directory.Segments.Count; i++)
        {
            if (!string.Equals(candidate.Segments[i], directory.Segments[i], comparison))
            {
                return false;
            }
        }

        return true;
    }

    private static bool TryParseUncPath(
        string candidate,
        bool allowTrailingSeparator,
        out NormalizedTracePath? parsed,
        out string? error)
    {
        parsed = null;
        error = null;

        int serverStart = 2;
        int serverEnd = FindNextSeparator(candidate, serverStart);
        if (serverEnd < 0)
        {
            error = "UNC path must include both a server name and a share name.";
            return false;
        }

        string server = candidate.Substring(serverStart, serverEnd - serverStart);
        if (!TryValidateUncServerName(server, out error))
        {
            return false;
        }

        int shareStart = serverEnd + 1;
        while (shareStart < candidate.Length && IsSeparator(candidate[shareStart]))
        {
            error = "UNC path must not contain empty separators between the server and share name.";
            return false;
        }

        if (shareStart >= candidate.Length)
        {
            error = "UNC path must include a share name.";
            return false;
        }

        int shareEnd = FindNextSeparator(candidate, shareStart);
        string share = shareEnd < 0
            ? candidate.Substring(shareStart)
            : candidate.Substring(shareStart, shareEnd - shareStart);

        if (!TryValidateUncShareName(share, out error))
        {
            return false;
        }

        string remainder = shareEnd < 0 ? string.Empty : candidate.Substring(shareEnd + 1);
        if (!allowTrailingSeparator && (remainder.Length == 0 || IsSeparator(remainder[remainder.Length - 1])))
        {
            error = "Trace file path must reference a file, not a share or directory.";
            return false;
        }

        if (!TryParseSegments(remainder, out List<string> segments, out error))
        {
            return false;
        }

        if (!allowTrailingSeparator && segments.Count == 0)
        {
            error = "Trace file path must reference a file, not a share or directory.";
            return false;
        }

        string root = "\\\\" + server + "\\" + share + "\\";
        string canonical = segments.Count == 0
            ? root
            : root + string.Join("\\", segments);
        parsed = new NormalizedTracePath(TracePathKind.Unc, root, segments, canonical);
        return true;
    }

    private static bool TryParseWindowsDrivePath(
        string candidate,
        bool allowTrailingSeparator,
        out NormalizedTracePath? parsed,
        out string? error)
    {
        parsed = null;
        error = null;

        if (candidate.Length < 3 || !IsSeparator(candidate[2]))
        {
            error = "Windows drive path must be absolute, such as C:\\trace\\file.trc.";
            return false;
        }

        string root = char.ToUpperInvariant(candidate[0]) + ":\\";
        string remainder = candidate.Substring(3);
        if (!allowTrailingSeparator && (remainder.Length == 0 || IsSeparator(remainder[remainder.Length - 1])))
        {
            error = "Trace file path must reference a file, not a directory.";
            return false;
        }

        if (!TryParseSegments(remainder, out List<string> segments, out error))
        {
            return false;
        }

        if (!allowTrailingSeparator && segments.Count == 0)
        {
            error = "Trace file path must reference a file, not a directory.";
            return false;
        }

        string canonical = segments.Count == 0
            ? root
            : root + string.Join("\\", segments);
        parsed = new NormalizedTracePath(TracePathKind.WindowsAbsolute, root, segments, canonical);
        return true;
    }

    private static bool TryParseLinuxAbsolutePath(
        string candidate,
        bool allowTrailingSeparator,
        out NormalizedTracePath? parsed,
        out string? error)
    {
        parsed = null;
        error = null;

        string remainder = candidate.Substring(1);
        if (!allowTrailingSeparator && (remainder.Length == 0 || IsSeparator(remainder[remainder.Length - 1])))
        {
            error = "Trace file path must reference a file, not a directory.";
            return false;
        }

        if (!TryParseSegments(remainder, out List<string> segments, out error))
        {
            return false;
        }

        if (!allowTrailingSeparator && segments.Count == 0)
        {
            error = "Trace file path must reference a file, not a directory.";
            return false;
        }

        string canonical = segments.Count == 0
            ? "/"
            : "/" + string.Join("/", segments);
        parsed = new NormalizedTracePath(TracePathKind.LinuxAbsolute, "/", segments, canonical);
        return true;
    }

    private static bool TryParseSegments(string remainder, out List<string> segments, out string? error)
    {
        segments = new List<string>();
        error = null;

        if (remainder.Length == 0)
        {
            return true;
        }

        string[] parts = remainder.Split('/', '\\');
        for (int i = 0; i < parts.Length; i++)
        {
            string part = parts[i];
            if (part.Length == 0)
            {
                continue;
            }

            if (!TryValidateSegment(part, out error))
            {
                segments.Clear();
                return false;
            }

            segments.Add(part);
        }

        return true;
    }

    private static bool TryValidateSegment(string segment, out string? error)
    {
        error = null;

        if (string.IsNullOrEmpty(segment))
        {
            error = "Path contains an empty segment.";
            return false;
        }

        if (segment == "." || segment == "..")
        {
            error = "Relative and traversal path segments ('.' or '..') are not allowed.";
            return false;
        }

        if (segment[0] == ' ' || segment[segment.Length - 1] == ' ')
        {
            error = "Path segments must not begin or end with spaces.";
            return false;
        }

        if (segment[segment.Length - 1] == '.')
        {
            error = "Path segments must not end with a dot.";
            return false;
        }

        if (segment.IndexOfAny(InvalidPathChars) >= 0 || ContainsControlChar(segment))
        {
            error = "Path contains invalid or disallowed characters.";
            return false;
        }

        if (IsReservedWindowsDeviceName(segment))
        {
            error = "Path contains a reserved Windows device name.";
            return false;
        }

        return true;
    }

    private static bool TryValidateUncServerName(string server, out string? error)
    {
        error = null;

        if (string.IsNullOrWhiteSpace(server))
        {
            error = "UNC server name is missing.";
            return false;
        }

        if (server == "." || server == ".." || server == "?")
        {
            error = "UNC server name is not valid.";
            return false;
        }

        if (server[0] == '-' || server[0] == '.' ||
            server[server.Length - 1] == '-' || server[server.Length - 1] == '.')
        {
            error = "UNC server name is not valid.";
            return false;
        }

        for (int i = 0; i < server.Length; i++)
        {
            char c = server[i];
            bool allowed = IsAsciiLetterOrDigit(c) || c == '.' || c == '-' || c == '_';
            if (!allowed)
            {
                error = "UNC server name contains disallowed characters.";
                return false;
            }
        }

        return true;
    }

    private static bool TryValidateUncShareName(string share, out string? error)
    {
        error = null;

        if (string.IsNullOrWhiteSpace(share))
        {
            error = "UNC share name is missing.";
            return false;
        }

        if (share == "." || share == "..")
        {
            error = "UNC share name is not valid.";
            return false;
        }

        if (share[0] == ' ' || share[share.Length - 1] == ' ' || share[share.Length - 1] == '.')
        {
            error = "UNC share name must not begin or end with a space or end with a dot.";
            return false;
        }

        if (share.IndexOfAny(InvalidPathChars) >= 0 || ContainsControlChar(share))
        {
            error = "UNC share name contains disallowed characters.";
            return false;
        }

        if (IsAdministrativeShare(share))
        {
            error = "Administrative UNC shares (such as C$, ADMIN$, IPC$, or PRINT$) are not allowed.";
            return false;
        }

        return true;
    }

    private static bool IsAdministrativeShare(string share)
    {
        if (share.Length == 2 && IsAsciiLetter(share[0]) && share[1] == '$')
        {
            return true;
        }

        return share.Equals("ADMIN$", StringComparison.OrdinalIgnoreCase) ||
               share.Equals("IPC$", StringComparison.OrdinalIgnoreCase) ||
               share.Equals("PRINT$", StringComparison.OrdinalIgnoreCase);
    }

    private static bool IsDeviceOrExtendedPrefix(string value)
    {
        if (value.Length < 4)
        {
            return false;
        }

        char c0 = value[0];
        char c1 = value[1];
        char c2 = value[2];
        char c3 = value[3];

        // \\?\ , \\.\ , \??\ and forward/mixed equivalents.
        return IsSeparator(c0) &&
               ((IsSeparator(c1) && (c2 == '?' || c2 == '.') && IsSeparator(c3)) ||
                (c1 == '?' && c2 == '?' && IsSeparator(c3)));
    }

    private static bool IsReservedWindowsDeviceName(string segment)
    {
        int dotIndex = segment.IndexOf('.');
        string stem = (dotIndex >= 0 ? segment.Substring(0, dotIndex) : segment).TrimEnd(' ').ToUpperInvariant();

        if (stem == "CON" || stem == "PRN" || stem == "AUX" || stem == "NUL")
        {
            return true;
        }

        if (stem.Length == 4 &&
            (stem.StartsWith("COM", StringComparison.Ordinal) || stem.StartsWith("LPT", StringComparison.Ordinal)) &&
            stem[3] >= '1' && stem[3] <= '9')
        {
            return true;
        }

        return false;
    }

    private static int FindNextSeparator(string value, int startIndex)
    {
        for (int i = startIndex; i < value.Length; i++)
        {
            if (IsSeparator(value[i]))
            {
                return i;
            }
        }

        return -1;
    }

    private static bool ContainsControlChar(string value)
    {
        for (int i = 0; i < value.Length; i++)
        {
            if (char.IsControl(value[i]))
            {
                return true;
            }
        }

        return false;
    }

    private static bool IsSeparator(char c) => c == '/' || c == '\\';

    private static bool IsAsciiLetter(char c) =>
        (c >= 'A' && c <= 'Z') || (c >= 'a' && c <= 'z');

    private static bool IsAsciiLetterOrDigit(char c) =>
        IsAsciiLetter(c) || (c >= '0' && c <= '9');
}

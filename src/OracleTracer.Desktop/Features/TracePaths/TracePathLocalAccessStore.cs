using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Globalization;
using System.IO;
using System.Text;
using OracleTracer.Connection;
using OracleTracer.Paths;

namespace OracleTracer.Features.TracePaths;

public sealed class TracePathEndpointSettings
{
    public static readonly TracePathEndpointSettings Unselected =
        new(TracePathAccessMode.Unselected, Array.Empty<TracePathMapping>());

    public TracePathEndpointSettings(
        TracePathAccessMode mode,
        IEnumerable<TracePathMapping>? mappings = null)
    {
        if (mode != TracePathAccessMode.Unselected &&
            mode != TracePathAccessMode.LocalAccess &&
            mode != TracePathAccessMode.PathMapping)
        {
            throw new ArgumentOutOfRangeException(nameof(mode), "Unsupported trace access mode.");
        }

        Mode = mode;

        var copy = new List<TracePathMapping>();
        if (mappings is not null)
        {
            foreach (TracePathMapping mapping in mappings)
            {
                if (mapping is null)
                {
                    continue;
                }

                bool duplicate = false;
                for (int i = 0; i < copy.Count; i++)
                {
                    if (copy[i].HasSameServerDirectory(mapping))
                    {
                        duplicate = true;
                        break;
                    }
                }

                if (!duplicate)
                {
                    copy.Add(mapping);
                }
            }
        }

        Mappings = new ReadOnlyCollection<TracePathMapping>(copy);
    }

    public TracePathAccessMode Mode { get; }
    public IReadOnlyList<TracePathMapping> Mappings { get; }

    public TracePathAccessPolicy ToPolicy() => Mode switch
    {
        TracePathAccessMode.LocalAccess => TracePathAccessPolicy.ForLocalAccess(),
        TracePathAccessMode.PathMapping => TracePathAccessPolicy.ForPathMapping(Mappings),
        _ => TracePathAccessPolicy.Disabled
    };
}

public interface ITracePathAccessStore
{
    bool TryLoad(
        TracePathConnectionEndpoint endpoint,
        out TracePathEndpointSettings settings,
        out string? warning);

    bool TrySave(
        TracePathConnectionEndpoint endpoint,
        TracePathEndpointSettings settings,
        out string? warning);
}

public sealed class InMemoryTracePathAccessStore : ITracePathAccessStore
{
    private readonly object _gate = new();
    private readonly Dictionary<string, TracePathEndpointSettings> _entries =
        new(StringComparer.Ordinal);

    public InMemoryTracePathAccessStore()
    {
    }

    public InMemoryTracePathAccessStore(
        TracePathConnectionEndpoint endpoint,
        TracePathEndpointSettings settings)
    {
        if (endpoint is null)
        {
            throw new ArgumentNullException(nameof(endpoint));
        }

        _entries[endpoint.CanonicalKey] = settings ?? TracePathEndpointSettings.Unselected;
    }

    public TracePathEndpointSettings GetSettings(TracePathConnectionEndpoint endpoint)
    {
        if (endpoint is null)
        {
            throw new ArgumentNullException(nameof(endpoint));
        }

        lock (_gate)
        {
            return _entries.TryGetValue(endpoint.CanonicalKey, out TracePathEndpointSettings? existing)
                ? existing
                : TracePathEndpointSettings.Unselected;
        }
    }

    public bool TryLoad(
        TracePathConnectionEndpoint endpoint,
        out TracePathEndpointSettings settings,
        out string? warning)
    {
        if (endpoint is null)
        {
            settings = TracePathEndpointSettings.Unselected;
            warning = "No connection endpoint is active.";
            return false;
        }

        lock (_gate)
        {
            settings = _entries.TryGetValue(endpoint.CanonicalKey, out TracePathEndpointSettings? existing)
                ? existing
                : TracePathEndpointSettings.Unselected;
            warning = null;
            return true;
        }
    }

    public bool TrySave(
        TracePathConnectionEndpoint endpoint,
        TracePathEndpointSettings settings,
        out string? warning)
    {
        if (endpoint is null)
        {
            warning = "No connection endpoint is active.";
            return false;
        }

        TracePathEndpointSettings effective = settings ?? TracePathEndpointSettings.Unselected;
        lock (_gate)
        {
            if (effective.Mode == TracePathAccessMode.Unselected && effective.Mappings.Count == 0)
            {
                _entries.Remove(endpoint.CanonicalKey);
            }
            else
            {
                _entries[endpoint.CanonicalKey] = effective;
            }

            warning = null;
            return true;
        }
    }
}

public sealed class FileTracePathAccessStore : ITracePathAccessStore
{
    public const string FileName = "trace-path-endpoint-access.json";
    public const int SchemaVersion = 2;

    private const string LoadWarning =
        "Could not read saved trace access settings for this connection. Select Local access or Path mapping before accessing trace files.";

    private const string SaveWarning =
        "Could not save trace access settings for this connection. This change applies only for this session and may not persist after restart.";

    private readonly object _gate = new();

    public FileTracePathAccessStore(string? filePath = null)
    {
        if (filePath is not null && string.IsNullOrWhiteSpace(filePath))
        {
            throw new ArgumentException("A settings file path is required.", nameof(filePath));
        }

        FilePath = filePath ?? DefaultFilePath;
    }

    public static string DefaultFilePath => Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
        "OracleTracer",
        FileName);

    public string FilePath { get; }

    public bool TryLoad(
        TracePathConnectionEndpoint endpoint,
        out TracePathEndpointSettings settings,
        out string? warning)
    {
        settings = TracePathEndpointSettings.Unselected;
        warning = null;

        if (endpoint is null)
        {
            warning = LoadWarning;
            return false;
        }

        lock (_gate)
        {
            try
            {
                if (!File.Exists(FilePath))
                {
                    return true;
                }

                string content = File.ReadAllText(FilePath);
                if (!TryParseDocument(content, out Dictionary<string, EndpointEntry> entries))
                {
                    warning = LoadWarning;
                    return false;
                }

                if (entries.TryGetValue(endpoint.CanonicalKey, out EndpointEntry? entry))
                {
                    settings = entry.Settings;
                }

                return true;
            }
            catch (Exception)
            {
                settings = TracePathEndpointSettings.Unselected;
                warning = LoadWarning;
                return false;
            }
        }
    }

    public bool TrySave(
        TracePathConnectionEndpoint endpoint,
        TracePathEndpointSettings settings,
        out string? warning)
    {
        warning = null;

        if (endpoint is null)
        {
            warning = SaveWarning;
            return false;
        }

        TracePathEndpointSettings effective = settings ?? TracePathEndpointSettings.Unselected;
        lock (_gate)
        {
            string? tempPath = null;
            try
            {
                Dictionary<string, EndpointEntry> entries;
                if (File.Exists(FilePath))
                {
                    // I/O and permission errors abort without modifying the existing file.
                    string existingContent = File.ReadAllText(FilePath);
                    entries = TryParseDocument(existingContent, out Dictionary<string, EndpointEntry> parsed)
                        ? parsed
                        : new Dictionary<string, EndpointEntry>(StringComparer.Ordinal);
                }
                else
                {
                    entries = new Dictionary<string, EndpointEntry>(StringComparer.Ordinal);
                }

                if (effective.Mode == TracePathAccessMode.Unselected && effective.Mappings.Count == 0)
                {
                    entries.Remove(endpoint.CanonicalKey);
                }
                else
                {
                    entries[endpoint.CanonicalKey] = new EndpointEntry(endpoint, effective);
                }

                string fullPath = Path.GetFullPath(FilePath);
                string? directory = Path.GetDirectoryName(fullPath);
                if (string.IsNullOrEmpty(directory))
                {
                    directory = Directory.GetCurrentDirectory();
                }

                Directory.CreateDirectory(directory);
                tempPath = Path.Combine(directory, ".trace-path-endpoint-access-" + Guid.NewGuid().ToString("N") + ".tmp");
                string json = SerializeDocument(entries);
                byte[] utf8Bytes = new UTF8Encoding(encoderShouldEmitUTF8Identifier: false).GetBytes(json);

                using (var stream = new FileStream(tempPath, FileMode.CreateNew, FileAccess.Write, FileShare.None))
                {
                    stream.Write(utf8Bytes, 0, utf8Bytes.Length);
                    stream.Flush(flushToDisk: true);
                }

                if (File.Exists(fullPath))
                {
                    try
                    {
                        File.Replace(tempPath, fullPath, null, ignoreMetadataErrors: true);
                    }
                    catch (FileNotFoundException)
                    {
                        File.Move(tempPath, fullPath);
                    }
                }
                else
                {
                    File.Move(tempPath, fullPath);
                }

                tempPath = null;
                return true;
            }
            catch (Exception)
            {
                warning = SaveWarning;
                return false;
            }
            finally
            {
                if (tempPath is not null)
                {
                    try
                    {
                        if (File.Exists(tempPath))
                        {
                            File.Delete(tempPath);
                        }
                    }
                    catch
                    {
                    }
                }
            }
        }
    }

    private static string SerializeDocument(Dictionary<string, EndpointEntry> entries)
    {
        var keys = new List<string>(entries.Keys);
        keys.Sort(StringComparer.Ordinal);

        var sb = new StringBuilder();
        sb.Append("{\n");
        sb.Append("  \"version\": ").Append(SchemaVersion.ToString(CultureInfo.InvariantCulture)).Append(",\n");
        sb.Append("  \"endpoints\": [");

        for (int i = 0; i < keys.Count; i++)
        {
            EndpointEntry entry = entries[keys[i]];
            if (i > 0)
            {
                sb.Append(',');
            }

            sb.Append("\n    {\n");
            sb.Append("      \"host\": ");
            AppendJsonString(sb, entry.Endpoint.Host);
            sb.Append(",\n      \"port\": ");
            sb.Append(entry.Endpoint.Port.ToString(CultureInfo.InvariantCulture));
            sb.Append(",\n      \"identifierKind\": ");
            AppendJsonString(sb, entry.Endpoint.IdentifierKind == OracleIdentifierKind.Sid ? "Sid" : "ServiceName");
            sb.Append(",\n      \"databaseName\": ");
            AppendJsonString(sb, entry.Endpoint.DatabaseName);
            sb.Append(",\n      \"mode\": ");
            AppendJsonString(sb, FormatMode(entry.Settings.Mode));
            sb.Append(",\n      \"mappings\": [");

            for (int j = 0; j < entry.Settings.Mappings.Count; j++)
            {
                TracePathMapping mapping = entry.Settings.Mappings[j];
                if (j > 0)
                {
                    sb.Append(',');
                }

                sb.Append("\n        {\n");
                sb.Append("          \"serverDirectory\": ");
                AppendJsonString(sb, mapping.NormalizedServerDirectory);
                sb.Append(",\n          \"targetDirectory\": ");
                AppendJsonString(sb, mapping.NormalizedTargetDirectory);
                sb.Append("\n        }");
            }

            if (entry.Settings.Mappings.Count > 0)
            {
                sb.Append("\n      ");
            }

            sb.Append("]\n    }");
        }

        if (keys.Count > 0)
        {
            sb.Append('\n');
        }

        sb.Append("  ]\n}");
        return sb.ToString();
    }

    private static void AppendJsonString(StringBuilder sb, string value)
    {
        sb.Append('"');
        for (int i = 0; i < value.Length; i++)
        {
            char c = value[i];
            switch (c)
            {
                case '"':
                    sb.Append("\\\"");
                    break;
                case '\\':
                    sb.Append("\\\\");
                    break;
                case '\b':
                    sb.Append("\\b");
                    break;
                case '\f':
                    sb.Append("\\f");
                    break;
                case '\n':
                    sb.Append("\\n");
                    break;
                case '\r':
                    sb.Append("\\r");
                    break;
                case '\t':
                    sb.Append("\\t");
                    break;
                default:
                    if (c < 0x20)
                    {
                        sb.Append("\\u");
                        sb.Append(((int)c).ToString("x4", CultureInfo.InvariantCulture));
                    }
                    else
                    {
                        sb.Append(c);
                    }

                    break;
            }
        }

        sb.Append('"');
    }

    private static string FormatMode(TracePathAccessMode mode) => mode switch
    {
        TracePathAccessMode.LocalAccess => "LocalAccess",
        TracePathAccessMode.PathMapping => "PathMapping",
        _ => "Unselected"
    };

    private static bool TryParseMode(string value, out TracePathAccessMode mode)
    {
        switch (value)
        {
            case "Unselected":
                mode = TracePathAccessMode.Unselected;
                return true;
            case "LocalAccess":
                mode = TracePathAccessMode.LocalAccess;
                return true;
            case "PathMapping":
                mode = TracePathAccessMode.PathMapping;
                return true;
            default:
                mode = TracePathAccessMode.Unselected;
                return false;
        }
    }

    private static bool TryParseIdentifierKind(string value, out OracleIdentifierKind kind)
    {
        switch (value)
        {
            case "ServiceName":
                kind = OracleIdentifierKind.ServiceName;
                return true;
            case "Sid":
                kind = OracleIdentifierKind.Sid;
                return true;
            default:
                kind = OracleIdentifierKind.ServiceName;
                return false;
        }
    }

    private static bool TryParseDocument(
        string? content,
        out Dictionary<string, EndpointEntry> entries)
    {
        entries = new Dictionary<string, EndpointEntry>(StringComparer.Ordinal);
        if (string.IsNullOrWhiteSpace(content))
        {
            return false;
        }

        string text = content!.TrimStart('\uFEFF');
        var reader = new JsonReader(text);
        if (!reader.TryConsumeChar('{'))
        {
            return false;
        }

        bool hasVersion = false;
        bool hasEndpoints = false;
        var seenTopKeys = new HashSet<string>(StringComparer.Ordinal);

        if (!reader.TryConsumeChar('}'))
        {
            while (true)
            {
                if (!reader.TryReadString(out string key) || !seenTopKeys.Add(key) || !reader.TryConsumeChar(':'))
                {
                    return false;
                }

                if (key == "version")
                {
                    if (!reader.TryReadInt32(out int version) || version != SchemaVersion)
                    {
                        return false;
                    }

                    hasVersion = true;
                }
                else if (key == "endpoints")
                {
                    if (!TryParseEndpointsArray(ref reader, entries))
                    {
                        return false;
                    }

                    hasEndpoints = true;
                }
                else
                {
                    return false;
                }

                if (reader.TryConsumeChar(','))
                {
                    continue;
                }

                if (!reader.TryConsumeChar('}'))
                {
                    return false;
                }

                break;
            }
        }

        return hasVersion && hasEndpoints && reader.IsAtEnd();
    }

    private static bool TryParseEndpointsArray(
        ref JsonReader reader,
        Dictionary<string, EndpointEntry> entries)
    {
        if (!reader.TryConsumeChar('['))
        {
            return false;
        }

        if (reader.TryConsumeChar(']'))
        {
            return true;
        }

        while (true)
        {
            if (!TryParseEndpointEntry(ref reader, out EndpointEntry? entry) || entry is null)
            {
                return false;
            }

            if (entries.ContainsKey(entry.Endpoint.CanonicalKey))
            {
                return false;
            }

            entries[entry.Endpoint.CanonicalKey] = entry;

            if (reader.TryConsumeChar(','))
            {
                continue;
            }

            return reader.TryConsumeChar(']');
        }
    }

    private static bool TryParseEndpointEntry(ref JsonReader reader, out EndpointEntry? entry)
    {
        entry = null;
        if (!reader.TryConsumeChar('{'))
        {
            return false;
        }

        string? host = null;
        int port = 0;
        OracleIdentifierKind identifierKind = OracleIdentifierKind.ServiceName;
        string? databaseName = null;
        TracePathAccessMode mode = TracePathAccessMode.Unselected;
        List<TracePathMapping>? mappings = null;

        bool hasHost = false;
        bool hasPort = false;
        bool hasIdentifierKind = false;
        bool hasDatabaseName = false;
        bool hasMode = false;
        bool hasMappings = false;
        var seenKeys = new HashSet<string>(StringComparer.Ordinal);

        if (!reader.TryConsumeChar('}'))
        {
            while (true)
            {
                if (!reader.TryReadString(out string key) || !seenKeys.Add(key) || !reader.TryConsumeChar(':'))
                {
                    return false;
                }

                switch (key)
                {
                    case "host":
                        if (!reader.TryReadString(out host))
                        {
                            return false;
                        }

                        hasHost = true;
                        break;
                    case "port":
                        if (!reader.TryReadInt32(out port))
                        {
                            return false;
                        }

                        hasPort = true;
                        break;
                    case "identifierKind":
                        if (!reader.TryReadString(out string kindText) ||
                            !TryParseIdentifierKind(kindText, out identifierKind))
                        {
                            return false;
                        }

                        hasIdentifierKind = true;
                        break;
                    case "databaseName":
                        if (!reader.TryReadString(out databaseName))
                        {
                            return false;
                        }

                        hasDatabaseName = true;
                        break;
                    case "mode":
                        if (!reader.TryReadString(out string modeText) ||
                            !TryParseMode(modeText, out mode))
                        {
                            return false;
                        }

                        hasMode = true;
                        break;
                    case "mappings":
                        if (!TryParseMappingsArray(ref reader, out mappings))
                        {
                            return false;
                        }

                        hasMappings = true;
                        break;
                    default:
                        return false;
                }

                if (reader.TryConsumeChar(','))
                {
                    continue;
                }

                if (!reader.TryConsumeChar('}'))
                {
                    return false;
                }

                break;
            }
        }

        if (!hasHost || !hasPort || !hasIdentifierKind || !hasDatabaseName || !hasMode || !hasMappings)
        {
            return false;
        }

        if (!TracePathConnectionEndpoint.TryCreate(
                host,
                port,
                identifierKind,
                databaseName,
                out TracePathConnectionEndpoint? endpoint,
                out _))
        {
            return false;
        }

        entry = new EndpointEntry(endpoint!, new TracePathEndpointSettings(mode, mappings));
        return true;
    }

    private static bool TryParseMappingsArray(ref JsonReader reader, out List<TracePathMapping> mappings)
    {
        mappings = new List<TracePathMapping>();
        if (!reader.TryConsumeChar('['))
        {
            return false;
        }

        if (reader.TryConsumeChar(']'))
        {
            return true;
        }

        while (true)
        {
            if (!TryParseMapping(ref reader, out TracePathMapping? mapping) || mapping is null)
            {
                return false;
            }

            for (int i = 0; i < mappings.Count; i++)
            {
                if (mappings[i].HasSameServerDirectory(mapping))
                {
                    return false;
                }
            }

            mappings.Add(mapping);

            if (reader.TryConsumeChar(','))
            {
                continue;
            }

            return reader.TryConsumeChar(']');
        }
    }

    private static bool TryParseMapping(ref JsonReader reader, out TracePathMapping? mapping)
    {
        mapping = null;
        if (!reader.TryConsumeChar('{'))
        {
            return false;
        }

        string? serverDirectory = null;
        string? targetDirectory = null;
        bool hasServer = false;
        bool hasTarget = false;
        var seenKeys = new HashSet<string>(StringComparer.Ordinal);

        if (!reader.TryConsumeChar('}'))
        {
            while (true)
            {
                if (!reader.TryReadString(out string key) || !seenKeys.Add(key) || !reader.TryConsumeChar(':'))
                {
                    return false;
                }

                switch (key)
                {
                    case "serverDirectory":
                        if (!reader.TryReadString(out serverDirectory))
                        {
                            return false;
                        }

                        hasServer = true;
                        break;
                    case "targetDirectory":
                        if (!reader.TryReadString(out targetDirectory))
                        {
                            return false;
                        }

                        hasTarget = true;
                        break;
                    default:
                        return false;
                }

                if (reader.TryConsumeChar(','))
                {
                    continue;
                }

                if (!reader.TryConsumeChar('}'))
                {
                    return false;
                }

                break;
            }
        }

        if (!hasServer || !hasTarget)
        {
            return false;
        }

        return TracePathMapping.TryCreate(serverDirectory, targetDirectory, out mapping, out _, out _);
    }

    private sealed class EndpointEntry
    {
        public EndpointEntry(TracePathConnectionEndpoint endpoint, TracePathEndpointSettings settings)
        {
            Endpoint = endpoint;
            Settings = settings;
        }

        public TracePathConnectionEndpoint Endpoint { get; }
        public TracePathEndpointSettings Settings { get; }
    }

    private struct JsonReader
    {
        private readonly string _text;
        private int _index;

        public JsonReader(string text)
        {
            _text = text;
            _index = 0;
        }

        public bool IsAtEnd()
        {
            SkipWhitespace();
            return _index == _text.Length;
        }

        public bool TryConsumeChar(char expected)
        {
            SkipWhitespace();
            if (_index < _text.Length && _text[_index] == expected)
            {
                _index++;
                return true;
            }

            return false;
        }

        public bool TryReadInt32(out int value)
        {
            value = 0;
            SkipWhitespace();
            int start = _index;
            if (start >= _text.Length || !IsAsciiDigit(_text[start]))
            {
                return false;
            }

            if (_text[start] == '0' && start + 1 < _text.Length && IsAsciiDigit(_text[start + 1]))
            {
                return false;
            }

            while (_index < _text.Length && IsAsciiDigit(_text[_index]))
            {
                _index++;
            }

            if (_index < _text.Length)
            {
                char next = _text[_index];
                if (next == '.' || next == 'e' || next == 'E')
                {
                    return false;
                }
            }

            string digits = _text.Substring(start, _index - start);
            return int.TryParse(digits, NumberStyles.None, CultureInfo.InvariantCulture, out value);
        }

        public bool TryReadString(out string value)
        {
            value = string.Empty;
            SkipWhitespace();
            if (_index >= _text.Length || _text[_index] != '"')
            {
                return false;
            }

            _index++;
            var sb = new StringBuilder();
            while (_index < _text.Length)
            {
                char c = _text[_index++];
                if (c == '"')
                {
                    value = sb.ToString();
                    return true;
                }

                if (c < 0x20)
                {
                    return false;
                }

                if (c == '\\')
                {
                    if (_index >= _text.Length)
                    {
                        return false;
                    }

                    char escaped = _text[_index++];
                    switch (escaped)
                    {
                        case '"':
                            sb.Append('"');
                            break;
                        case '\\':
                            sb.Append('\\');
                            break;
                        case '/':
                            sb.Append('/');
                            break;
                        case 'b':
                            sb.Append('\b');
                            break;
                        case 'f':
                            sb.Append('\f');
                            break;
                        case 'n':
                            sb.Append('\n');
                            break;
                        case 'r':
                            sb.Append('\r');
                            break;
                        case 't':
                            sb.Append('\t');
                            break;
                        case 'u':
                            if (_index + 4 > _text.Length)
                            {
                                return false;
                            }

                            string hex = _text.Substring(_index, 4);
                            if (!int.TryParse(hex, NumberStyles.AllowHexSpecifier, CultureInfo.InvariantCulture, out int code))
                            {
                                return false;
                            }

                            _index += 4;
                            sb.Append((char)code);
                            break;
                        default:
                            return false;
                    }
                }
                else
                {
                    sb.Append(c);
                }
            }

            return false;
        }

        private void SkipWhitespace()
        {
            while (_index < _text.Length)
            {
                char c = _text[_index];
                if (c == ' ' || c == '\t' || c == '\r' || c == '\n')
                {
                    _index++;
                }
                else
                {
                    break;
                }
            }
        }

        private static bool IsAsciiDigit(char c) => c >= '0' && c <= '9';
    }
}

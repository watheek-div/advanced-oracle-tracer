using System;
using System.IO;
using System.Text;

namespace OracleTracer.Features.TracePaths;

public interface ITracePathLocalAccessStore
{
    bool TryLoad(out bool allowDirectLocalAccess, out string? warning);
    bool TrySave(bool allowDirectLocalAccess, out string? warning);
}

public sealed class InMemoryTracePathLocalAccessStore : ITracePathLocalAccessStore
{
    private readonly object _gate = new();
    private bool _allowDirectLocalAccess;

    public InMemoryTracePathLocalAccessStore(bool allowDirectLocalAccess = false)
    {
        _allowDirectLocalAccess = allowDirectLocalAccess;
    }

    public bool AllowDirectLocalAccess
    {
        get
        {
            lock (_gate)
            {
                return _allowDirectLocalAccess;
            }
        }
    }

    public bool TryLoad(out bool allowDirectLocalAccess, out string? warning)
    {
        lock (_gate)
        {
            allowDirectLocalAccess = _allowDirectLocalAccess;
            warning = null;
            return true;
        }
    }

    public bool TrySave(bool allowDirectLocalAccess, out string? warning)
    {
        lock (_gate)
        {
            _allowDirectLocalAccess = allowDirectLocalAccess;
            warning = null;
            return true;
        }
    }
}

public sealed class FileTracePathLocalAccessStore : ITracePathLocalAccessStore
{
    public const string FileName = "trace-path-access.json";

    private const string LoadWarning =
        "Could not read the saved direct local access setting. Direct local access is off until you enable it again.";

    private const string SaveWarning =
        "Could not save the direct local access setting. This change applies only for this session and may not persist after restart.";

    public FileTracePathLocalAccessStore(string? filePath = null)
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

    public bool TryLoad(out bool allowDirectLocalAccess, out string? warning)
    {
        allowDirectLocalAccess = false;
        warning = null;

        try
        {
            if (!File.Exists(FilePath))
            {
                return true;
            }

            string content = File.ReadAllText(FilePath);
            if (TryParse(content, out bool parsed))
            {
                allowDirectLocalAccess = parsed;
                return true;
            }

            warning = LoadWarning;
            return false;
        }
        catch (Exception)
        {
            allowDirectLocalAccess = false;
            warning = LoadWarning;
            return false;
        }
    }

    public bool TrySave(bool allowDirectLocalAccess, out string? warning)
    {
        warning = null;

        try
        {
            string? directory = Path.GetDirectoryName(FilePath);
            if (!string.IsNullOrEmpty(directory))
            {
                Directory.CreateDirectory(directory);
            }

            string content = allowDirectLocalAccess
                ? "{\"allowDirectLocalAccess\":true}"
                : "{\"allowDirectLocalAccess\":false}";
            File.WriteAllText(FilePath, content, new UTF8Encoding(encoderShouldEmitUTF8Identifier: false));
            return true;
        }
        catch (Exception)
        {
            warning = SaveWarning;
            return false;
        }
    }

    private static bool TryParse(string? content, out bool allowDirectLocalAccess)
    {
        allowDirectLocalAccess = false;
        if (string.IsNullOrWhiteSpace(content))
        {
            return false;
        }

        string text = content!.Trim().TrimStart('\uFEFF').Trim();
        if (text.Length < 2 || text[0] != '{' || text[text.Length - 1] != '}')
        {
            return false;
        }

        string body = text.Substring(1, text.Length - 2).Trim();
        const string key = "\"allowDirectLocalAccess\"";
        if (!body.StartsWith(key, StringComparison.Ordinal))
        {
            return false;
        }

        string remainder = body.Substring(key.Length).TrimStart();
        if (remainder.Length == 0 || remainder[0] != ':')
        {
            return false;
        }

        remainder = remainder.Substring(1).Trim();
        if (remainder.Equals("true", StringComparison.Ordinal))
        {
            allowDirectLocalAccess = true;
            return true;
        }

        if (remainder.Equals("false", StringComparison.Ordinal))
        {
            allowDirectLocalAccess = false;
            return true;
        }

        return false;
    }
}

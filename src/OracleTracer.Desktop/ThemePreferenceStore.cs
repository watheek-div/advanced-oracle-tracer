using System;
using System.Collections.Generic;
using System.IO;
using System.Runtime.Serialization;
using System.Runtime.Serialization.Json;
using System.Text;
using System.Xml;

namespace OracleTracer;

public interface IThemePreferenceStore
{
    AppTheme Load();
    bool TrySave(AppTheme theme);
}

public sealed class InMemoryThemePreferenceStore : IThemePreferenceStore
{
    private readonly object _gate = new();
    private AppTheme _theme;

    public InMemoryThemePreferenceStore(AppTheme initialTheme = AppTheme.Light)
    {
        _theme = IsSupportedTheme(initialTheme) ? initialTheme : AppTheme.Light;
    }

    public AppTheme Load()
    {
        lock (_gate)
        {
            return _theme;
        }
    }

    public bool TrySave(AppTheme theme)
    {
        if (!IsSupportedTheme(theme))
        {
            return false;
        }

        lock (_gate)
        {
            _theme = theme;
            return true;
        }
    }

    internal static bool IsSupportedTheme(AppTheme theme) =>
        theme == AppTheme.Light || theme == AppTheme.Dark;
}

public sealed class FileThemePreferenceStore : IThemePreferenceStore
{
    public const string FileName = "theme.json";
    private const int MaxFileBytes = 4096;
    private const string LightToken = "Light";
    private const string DarkToken = "Dark";

    private static readonly Encoding StrictUtf8 =
        new UTF8Encoding(encoderShouldEmitUTF8Identifier: false, throwOnInvalidBytes: true);

    private static readonly XmlDictionaryReaderQuotas ReaderQuotas = new()
    {
        MaxDepth = 2,
        MaxStringContentLength = 64,
        MaxArrayLength = 1,
        MaxBytesPerRead = 4096,
        MaxNameTableCharCount = 128
    };

    private static readonly DataContractJsonSerializer Serializer = new(
        typeof(ThemePreferenceDto),
        new DataContractJsonSerializerSettings
        {
            EmitTypeInformation = EmitTypeInformation.Never
        });

    private readonly object _gate = new();

    public FileThemePreferenceStore(string? filePath = null)
    {
        if (filePath is not null && string.IsNullOrWhiteSpace(filePath))
        {
            throw new ArgumentException("A theme preference file path is required.", nameof(filePath));
        }

        FilePath = filePath ?? DefaultFilePath;
    }

    public static string DefaultFilePath => Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
        "OracleTracer",
        FileName);

    public string FilePath { get; }

    public AppTheme Load()
    {
        lock (_gate)
        {
            try
            {
                byte[]? rawBytes = ReadFileBytes(FilePath);
                if (rawBytes is null)
                {
                    return AppTheme.Light;
                }

                return TryDeserialize(rawBytes, out AppTheme theme) ? theme : AppTheme.Light;
            }
            catch (Exception)
            {
                return AppTheme.Light;
            }
        }
    }

    public bool TrySave(AppTheme theme)
    {
        if (!InMemoryThemePreferenceStore.IsSupportedTheme(theme))
        {
            return false;
        }

        lock (_gate)
        {
            string? tempPath = null;
            try
            {
                byte[] utf8Bytes = Serialize(theme);
                string fullPath = Path.GetFullPath(FilePath);
                string? directory = Path.GetDirectoryName(fullPath);
                string targetDirectory = string.IsNullOrEmpty(directory)
                    ? Directory.GetCurrentDirectory()
                    : directory!;

                Directory.CreateDirectory(targetDirectory);
                tempPath = Path.Combine(targetDirectory, ".theme-" + Guid.NewGuid().ToString("N") + ".tmp");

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

    private static byte[] Serialize(AppTheme theme)
    {
        var dto = new ThemePreferenceDto
        {
            Theme = theme == AppTheme.Dark ? DarkToken : LightToken
        };

        using var stream = new MemoryStream();
        using (XmlDictionaryWriter writer = JsonReaderWriterFactory.CreateJsonWriter(
                   stream,
                   StrictUtf8,
                   ownsStream: false,
                   indent: true,
                   indentChars: "  "))
        {
            Serializer.WriteObject(writer, dto);
            writer.Flush();
        }

        return stream.ToArray();
    }

    private static bool TryDeserialize(byte[] rawBytes, out AppTheme theme)
    {
        theme = AppTheme.Light;
        if (rawBytes.Length == 0 || rawBytes.Length > MaxFileBytes)
        {
            return false;
        }

        int offset = rawBytes.Length >= 3 &&
                     rawBytes[0] == 0xEF &&
                     rawBytes[1] == 0xBB &&
                     rawBytes[2] == 0xBF
            ? 3
            : 0;
        int count = rawBytes.Length - offset;
        if (count == 0)
        {
            return false;
        }

        _ = StrictUtf8.GetString(rawBytes, offset, count);

        using XmlDictionaryReader reader = JsonReaderWriterFactory.CreateJsonReader(
            rawBytes,
            offset,
            count,
            Encoding.UTF8,
            ReaderQuotas,
            null);

        if (reader.MoveToContent() != XmlNodeType.Element ||
            reader.LocalName != "root" ||
            reader.NamespaceURI.Length != 0 ||
            reader.GetAttribute("type") != "object" ||
            reader.IsEmptyElement)
        {
            return false;
        }

        string? themeText = null;
        var seen = new HashSet<string>(StringComparer.Ordinal);

        reader.ReadStartElement();
        while (reader.MoveToContent() == XmlNodeType.Element)
        {
            if (reader.NamespaceURI.Length != 0 || !seen.Add(reader.LocalName))
            {
                return false;
            }

            if (reader.LocalName != "theme" || reader.GetAttribute("type") != "string")
            {
                return false;
            }

            themeText = reader.ReadElementContentAsString();
        }

        if (reader.NodeType != XmlNodeType.EndElement)
        {
            return false;
        }

        reader.ReadEndElement();
        if (reader.MoveToContent() != XmlNodeType.None || !reader.EOF)
        {
            return false;
        }

        return seen.Count == 1 &&
               themeText is not null &&
               TryParseTheme(themeText, out theme);
    }

    private static bool TryParseTheme(string value, out AppTheme theme)
    {
        if (string.Equals(value, LightToken, StringComparison.Ordinal))
        {
            theme = AppTheme.Light;
            return true;
        }

        if (string.Equals(value, DarkToken, StringComparison.Ordinal))
        {
            theme = AppTheme.Dark;
            return true;
        }

        theme = AppTheme.Light;
        return false;
    }

    private static byte[]? ReadFileBytes(string path)
    {
        using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read);
        if (stream.Length <= 0 || stream.Length > MaxFileBytes)
        {
            return null;
        }

        byte[] buffer = new byte[(int)stream.Length + 1];
        int totalRead = 0;
        while (totalRead < buffer.Length)
        {
            int read = stream.Read(buffer, totalRead, buffer.Length - totalRead);
            if (read == 0)
            {
                break;
            }

            totalRead += read;
        }

        if (totalRead == 0 || totalRead > MaxFileBytes)
        {
            return null;
        }

        if (totalRead == buffer.Length)
        {
            return buffer;
        }

        var exact = new byte[totalRead];
        Buffer.BlockCopy(buffer, 0, exact, 0, totalRead);
        return exact;
    }

    [DataContract]
    private sealed class ThemePreferenceDto
    {
        [DataMember(Name = "theme", Order = 0, IsRequired = true)]
        public string? Theme { get; set; }
    }
}

using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Runtime.Serialization;
using System.Runtime.Serialization.Json;
using System.Text;
using System.Xml;
using OracleTracer.Connection;

namespace OracleTracer.Features.Connection;

public sealed class LastConnectionProfile
{
    public LastConnectionProfile(
        string host,
        int port,
        OracleIdentifierKind identifierKind,
        string databaseName,
        string username)
    {
        string? hostError = OracleInputValidator.ValidateHost(host);
        if (hostError is not null)
        {
            throw new ArgumentException(hostError, nameof(host));
        }

        string? portError = OracleInputValidator.ValidatePort(port);
        if (portError is not null)
        {
            throw new ArgumentOutOfRangeException(nameof(port), portError);
        }

        if (identifierKind != OracleIdentifierKind.ServiceName &&
            identifierKind != OracleIdentifierKind.Sid)
        {
            throw new ArgumentOutOfRangeException(nameof(identifierKind), "Select a valid Oracle identifier type.");
        }

        string? databaseError = OracleInputValidator.ValidateDatabaseName(databaseName);
        if (databaseError is not null)
        {
            throw new ArgumentException(databaseError, nameof(databaseName));
        }

        string? usernameError = OracleInputValidator.ValidateUsername(username);
        if (usernameError is not null)
        {
            throw new ArgumentException(usernameError, nameof(username));
        }

        Host = host.Trim();
        Port = port;
        IdentifierKind = identifierKind;
        DatabaseName = databaseName.Trim();
        Username = username.Trim();
    }

    public string Host { get; }
    public int Port { get; }
    public OracleIdentifierKind IdentifierKind { get; }
    public string DatabaseName { get; }
    public string Username { get; }

    public static LastConnectionProfile FromConnectionSettings(OracleConnectionSettings settings)
    {
        if (settings is null)
        {
            throw new ArgumentNullException(nameof(settings));
        }

        return new LastConnectionProfile(
            settings.Host,
            settings.Port,
            settings.IdentifierKind,
            settings.DatabaseName,
            settings.Username);
    }

    public static bool TryCreate(
        string? host,
        int port,
        OracleIdentifierKind identifierKind,
        string? databaseName,
        string? username,
        out LastConnectionProfile? profile)
    {
        profile = null;
        if (OracleInputValidator.ValidateHost(host) is not null ||
            OracleInputValidator.ValidatePort(port) is not null ||
            (identifierKind != OracleIdentifierKind.ServiceName && identifierKind != OracleIdentifierKind.Sid) ||
            OracleInputValidator.ValidateDatabaseName(databaseName) is not null ||
            OracleInputValidator.ValidateUsername(username) is not null)
        {
            return false;
        }

        profile = new LastConnectionProfile(
            host!.Trim(),
            port,
            identifierKind,
            databaseName!.Trim(),
            username!.Trim());
        return true;
    }

    public override string ToString()
    {
        string identifier = IdentifierKind == OracleIdentifierKind.Sid ? "SID" : "Service name";
        return "LastConnectionProfile { Host = " + Host +
               ", Port = " + Port.ToString(CultureInfo.InvariantCulture) +
               ", " + identifier + " = " + DatabaseName +
               ", Username = " + Username + " }";
    }
}

public interface ILastConnectionProfileStore
{
    LastConnectionProfile? Load();
    bool TrySave(LastConnectionProfile profile);
}

public sealed class InMemoryLastConnectionProfileStore : ILastConnectionProfileStore
{
    private readonly object _gate = new();
    private LastConnectionProfile? _profile;

    public InMemoryLastConnectionProfileStore(LastConnectionProfile? initialProfile = null)
    {
        _profile = initialProfile;
    }

    public LastConnectionProfile? Load()
    {
        lock (_gate)
        {
            return _profile;
        }
    }

    public bool TrySave(LastConnectionProfile profile)
    {
        if (profile is null)
        {
            return false;
        }

        lock (_gate)
        {
            _profile = profile;
            return true;
        }
    }
}

public sealed class FileLastConnectionProfileStore : ILastConnectionProfileStore
{
    public const string FileName = "last-connection.json";
    private const int MaxFileBytes = 16 * 1024;
    private const string ServiceNameToken = "ServiceName";
    private const string SidToken = "Sid";

    private static readonly Encoding StrictUtf8 =
        new UTF8Encoding(encoderShouldEmitUTF8Identifier: false, throwOnInvalidBytes: true);

    private static readonly XmlDictionaryReaderQuotas ReaderQuotas = new()
    {
        MaxDepth = 4,
        MaxStringContentLength = 1024,
        MaxArrayLength = 16,
        MaxBytesPerRead = 4096,
        MaxNameTableCharCount = 1024
    };

    private static readonly DataContractJsonSerializer Serializer = new(
        typeof(LastConnectionProfileDto),
        new DataContractJsonSerializerSettings
        {
            EmitTypeInformation = EmitTypeInformation.Never
        });

    private readonly object _gate = new();

    public FileLastConnectionProfileStore(string? filePath = null)
    {
        if (filePath is not null && string.IsNullOrWhiteSpace(filePath))
        {
            throw new ArgumentException("A profile file path is required.", nameof(filePath));
        }

        FilePath = filePath ?? DefaultFilePath;
    }

    public static string DefaultFilePath => Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
        "OracleTracer",
        FileName);

    public string FilePath { get; }

    public LastConnectionProfile? Load()
    {
        lock (_gate)
        {
            try
            {
                byte[]? rawBytes = ReadFileBytes(FilePath);
                if (rawBytes is null)
                {
                    return null;
                }

                return TryDeserialize(rawBytes, out LastConnectionProfile? profile) ? profile : null;
            }
            catch (Exception)
            {
                return null;
            }
        }
    }

    public bool TrySave(LastConnectionProfile profile)
    {
        if (profile is null)
        {
            return false;
        }

        lock (_gate)
        {
            string? tempPath = null;
            try
            {
                byte[] utf8Bytes = Serialize(profile);
                string fullPath = Path.GetFullPath(FilePath);
                string? directory = Path.GetDirectoryName(fullPath);
                string targetDirectory = string.IsNullOrEmpty(directory)
                    ? Directory.GetCurrentDirectory()
                    : directory!;

                Directory.CreateDirectory(targetDirectory);
                tempPath = Path.Combine(targetDirectory, ".last-connection-" + Guid.NewGuid().ToString("N") + ".tmp");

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

    private static byte[] Serialize(LastConnectionProfile profile)
    {
        var dto = new LastConnectionProfileDto
        {
            Host = profile.Host,
            Port = profile.Port,
            IdentifierKind = profile.IdentifierKind == OracleIdentifierKind.Sid ? SidToken : ServiceNameToken,
            DatabaseName = profile.DatabaseName,
            Username = profile.Username
        };

        using var stream = new MemoryStream();
        using (XmlDictionaryWriter writer = JsonReaderWriterFactory.CreateJsonWriter(
                   stream,
                   Encoding.UTF8,
                   ownsStream: false,
                   indent: true,
                   indentChars: "  "))
        {
            Serializer.WriteObject(writer, dto);
            writer.Flush();
        }

        return stream.ToArray();
    }

    private static bool TryDeserialize(byte[] rawBytes, out LastConnectionProfile? profile)
    {
        profile = null;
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

        string? host = null;
        int port = 0;
        OracleIdentifierKind identifierKind = OracleIdentifierKind.ServiceName;
        string? databaseName = null;
        string? username = null;
        var seen = new HashSet<string>(StringComparer.Ordinal);

        reader.ReadStartElement();
        while (reader.MoveToContent() == XmlNodeType.Element)
        {
            if (reader.NamespaceURI.Length != 0 || !seen.Add(reader.LocalName))
            {
                return false;
            }

            string key = reader.LocalName;
            string? jsonType = reader.GetAttribute("type");
            if (key == "port")
            {
                if (jsonType != "number" || reader.IsEmptyElement)
                {
                    return false;
                }

                string portText = reader.ReadElementContentAsString();
                if (!int.TryParse(portText, NumberStyles.None, CultureInfo.InvariantCulture, out port))
                {
                    return false;
                }
            }
            else if (key == "host" || key == "identifierKind" || key == "databaseName" || key == "username")
            {
                if (jsonType != "string")
                {
                    return false;
                }

                string value = reader.ReadElementContentAsString();
                switch (key)
                {
                    case "host":
                        host = value;
                        break;
                    case "identifierKind":
                        if (!TryParseIdentifierKind(value, out identifierKind))
                        {
                            return false;
                        }

                        break;
                    case "databaseName":
                        databaseName = value;
                        break;
                    case "username":
                        username = value;
                        break;
                }
            }
            else
            {
                return false;
            }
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

        return seen.Count == 5 &&
               LastConnectionProfile.TryCreate(host, port, identifierKind, databaseName, username, out profile);
    }

    private static bool TryParseIdentifierKind(string value, out OracleIdentifierKind kind)
    {
        if (string.Equals(value, ServiceNameToken, StringComparison.Ordinal))
        {
            kind = OracleIdentifierKind.ServiceName;
            return true;
        }

        if (string.Equals(value, SidToken, StringComparison.Ordinal))
        {
            kind = OracleIdentifierKind.Sid;
            return true;
        }

        kind = OracleIdentifierKind.ServiceName;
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
    private sealed class LastConnectionProfileDto
    {
        [DataMember(Name = "host", Order = 0, IsRequired = true)]
        public string? Host { get; set; }

        [DataMember(Name = "port", Order = 1, IsRequired = true)]
        public int Port { get; set; }

        [DataMember(Name = "identifierKind", Order = 2, IsRequired = true)]
        public string? IdentifierKind { get; set; }

        [DataMember(Name = "databaseName", Order = 3, IsRequired = true)]
        public string? DatabaseName { get; set; }

        [DataMember(Name = "username", Order = 4, IsRequired = true)]
        public string? Username { get; set; }
    }
}

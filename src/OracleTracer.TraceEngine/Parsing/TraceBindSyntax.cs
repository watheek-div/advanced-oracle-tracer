using System;
using System.Globalization;

namespace OracleTracer.Parsing;

internal static class TraceBindSyntax
{
    public static bool TryReadBlockHeader(string line, out string cursorId)
    {
        cursorId = string.Empty;
        int i = SkipWhitespace(line, 0);
        if (!StartsWith(line, i, "BINDS", StringComparison.Ordinal))
        {
            return false;
        }

        i += 5;
        int wsStart = i;
        i = SkipWhitespace(line, i);
        if (i == wsStart || i >= line.Length || line[i] != '#')
        {
            return false;
        }

        i++;
        int digitsStart = i;
        while (i < line.Length && IsDigit(line[i]))
        {
            i++;
        }

        if (i == digitsStart)
        {
            return false;
        }

        string candidate = line.Substring(digitsStart, i - digitsStart);
        i = SkipWhitespace(line, i);
        if (i >= line.Length || line[i] != ':')
        {
            return false;
        }

        i++;
        i = SkipWhitespace(line, i);
        if (i != line.Length)
        {
            return false;
        }

        cursorId = candidate;
        return true;
    }

    public static bool IsBindBlockLine(string line)
    {
        string? unusedName;
        int unusedPosition;
        int? unusedType;
        if (TryReadBindHeader(line, out unusedPosition, out unusedName, out unusedType))
        {
            return true;
        }

        int i = SkipWhitespace(line, 0);
        if (i >= line.Length)
        {
            return false;
        }

        string[] keys =
        {
            "value",
            "bfp",
            "kxsbbbfp",
            "bln",
            "avl",
            "flg",
            "dty",
            "oacdty",
            "mxl",
            "mxlc",
            "mal",
            "scl",
            "pre",
            "acflg",
            "oacflg",
            "oacfl2",
            "fl2",
            "frm",
            "csi",
            "siz",
            "size",
            "off",
            "offset",
            "name"
        };

        for (int k = 0; k < keys.Length; k++)
        {
            string key = keys[k];
            if (!StartsWith(line, i, key, StringComparison.OrdinalIgnoreCase))
            {
                continue;
            }

            int j = SkipWhitespace(line, i + key.Length);
            if (j < line.Length && line[j] == '=')
            {
                return true;
            }
        }

        return false;
    }

    public static bool TryReadBindHeader(
        string line,
        out int position,
        out string? name,
        out int? typeCode)
    {
        position = 0;
        name = null;
        typeCode = null;

        int i = SkipWhitespace(line, 0);
        if (!StartsWith(line, i, "bind", StringComparison.OrdinalIgnoreCase))
        {
            return false;
        }

        i += 4;
        int afterKeyword = i;
        i = SkipWhitespace(line, i);
        bool hadHash = false;
        if (i < line.Length && line[i] == '#')
        {
            hadHash = true;
            i++;
            i = SkipWhitespace(line, i);
        }
        else if (i == afterKeyword && (i >= line.Length || !IsDigit(line[i])))
        {
            return false;
        }

        int digitsStart = i;
        while (i < line.Length && IsDigit(line[i]))
        {
            i++;
        }

        if (i == digitsStart)
        {
            return false;
        }

        int parsedPosition;
        if (!int.TryParse(
            line.Substring(digitsStart, i - digitsStart),
            NumberStyles.Integer,
            CultureInfo.InvariantCulture,
            out parsedPosition))
        {
            return false;
        }

        i = SkipWhitespace(line, i);
        if (i < line.Length && line[i] == '(')
        {
            int nameStart = i + 1;
            int nameEnd = line.IndexOf(')', nameStart);
            if (nameEnd < 0)
            {
                return false;
            }

            name = line.Substring(nameStart, nameEnd - nameStart);
            i = SkipWhitespace(line, nameEnd + 1);
        }

        if (i < line.Length && line[i] == ':')
        {
            i++;
        }
        else if (!hadHash || (i < line.Length && !char.IsWhiteSpace(line[i])))
        {
            return false;
        }

        if (name == null)
        {
            name = ReadOptionalName(line);
        }

        typeCode = ReadTypeCode(line);
        position = parsedPosition;
        return true;
    }

    public static bool TryReadValueLine(string line, out string remainder)
    {
        remainder = string.Empty;
        int i = SkipWhitespace(line, 0);
        if (!StartsWith(line, i, "value", StringComparison.OrdinalIgnoreCase))
        {
            return false;
        }

        int j = SkipWhitespace(line, i + 5);
        if (j >= line.Length || line[j] != '=')
        {
            return false;
        }

        remainder = line.Substring(j + 1);
        return true;
    }

    public static string? ReadOptionalName(string line)
    {
        string? name = TraceFields.ReadValue(line, "name");
        if (name != null)
        {
            return name;
        }

        return TraceFields.ReadValue(line, "bindname");
    }

    public static int? ReadTypeCode(string line)
    {
        int? code = ReadInt(line, "dty", NumberStyles.Integer);
        if (code.HasValue)
        {
            return code;
        }

        return ReadInt(line, "oacdty", NumberStyles.Integer);
    }

    public static int? ReadFlag(string line)
    {
        return ReadInt(line, "flg", NumberStyles.HexNumber);
    }

    public static int? ReadAvailableLength(string line)
    {
        return ReadInt(line, "avl", NumberStyles.Integer);
    }

    public static string? FormatOracleType(int? code)
    {
        if (!code.HasValue)
        {
            return null;
        }

        switch (code.Value)
        {
            case 1:
                return "VARCHAR2";
            case 2:
                return "NUMBER";
            case 8:
                return "LONG";
            case 12:
                return "DATE";
            case 23:
                return "RAW";
            case 24:
                return "LONG RAW";
            case 96:
                return "CHAR";
            case 100:
                return "BINARY_FLOAT";
            case 101:
                return "BINARY_DOUBLE";
            case 112:
                return "CLOB";
            case 113:
                return "BLOB";
            case 114:
                return "BFILE";
            case 180:
                return "TIMESTAMP";
            case 181:
                return "TIMESTAMP WITH TIME ZONE";
            case 182:
                return "TIMESTAMP WITH LOCAL TIME ZONE";
            case 183:
                return "INTERVAL DAY TO SECOND";
            case 184:
                return "INTERVAL YEAR TO MONTH";
            default:
                return code.Value.ToString(CultureInfo.InvariantCulture);
        }
    }

    private static int? ReadInt(string line, string key, NumberStyles style)
    {
        string? text = TraceFields.ReadValue(line, key);
        if (string.IsNullOrEmpty(text))
        {
            return null;
        }

        int value;
        if (int.TryParse(text, style, CultureInfo.InvariantCulture, out value))
        {
            return value;
        }

        return null;
    }

    private static int SkipWhitespace(string line, int index)
    {
        while (index < line.Length && (line[index] == ' ' || line[index] == '\t'))
        {
            index++;
        }

        return index;
    }

    private static bool StartsWith(string line, int index, string value, StringComparison comparison)
    {
        if (index < 0 || index + value.Length > line.Length)
        {
            return false;
        }

        return string.Compare(line, index, value, 0, value.Length, comparison) == 0;
    }

    private static bool IsDigit(char value)
    {
        return value >= '0' && value <= '9';
    }
}

using System;
using System.Globalization;

namespace OracleTracer.Parsing;

internal static class TraceFields
{
    public static string? ExtractCursorId(string line)
    {
        int hashIndex = line.IndexOf('#');
        if (hashIndex < 0)
        {
            return null;
        }

        int start = hashIndex + 1;
        int end = start;
        while (end < line.Length && line[end] >= '0' && line[end] <= '9')
        {
            end++;
        }

        if (end == start)
        {
            return null;
        }

        return line.Substring(start, end - start);
    }

    public static string? ReadValue(string line, string key)
    {
        int i = 0;
        while (i < line.Length)
        {
            char ch = line[i];
            if (ch == '\'')
            {
                i++;
                while (i < line.Length && line[i] != '\'')
                {
                    i++;
                }

                if (i < line.Length)
                {
                    i++;
                }

                continue;
            }

            if (IsIdentifierChar(ch))
            {
                int keyStart = i;
                i++;
                while (i < line.Length && IsIdentifierChar(line[i]))
                {
                    i++;
                }

                int keyEnd = i;
                int position = i;
                while (position < line.Length && (line[position] == ' ' || line[position] == '\t'))
                {
                    position++;
                }

                if (position < line.Length && line[position] == '=')
                {
                    position++;
                    while (position < line.Length && (line[position] == ' ' || line[position] == '\t'))
                    {
                        position++;
                    }

                    string value;
                    if (position >= line.Length)
                    {
                        value = string.Empty;
                        i = position;
                    }
                    else if (line[position] == '\'')
                    {
                        position++;
                        int quotedStart = position;
                        while (position < line.Length && line[position] != '\'')
                        {
                            position++;
                        }

                        value = line.Substring(quotedStart, position - quotedStart);
                        i = position < line.Length ? position + 1 : position;
                    }
                    else
                    {
                        int valueStart = position;
                        while (position < line.Length
                            && !char.IsWhiteSpace(line[position])
                            && line[position] != ','
                            && line[position] != ';')
                        {
                            position++;
                        }

                        value = line.Substring(valueStart, position - valueStart);
                        i = position;
                    }

                    if (keyEnd - keyStart == key.Length
                        && string.Compare(line, keyStart, key, 0, key.Length, StringComparison.OrdinalIgnoreCase) == 0)
                    {
                        return value;
                    }

                    continue;
                }

                continue;
            }

            i++;
        }

        return null;
    }

    public static long? ReadLong(string line, string key)
    {
        string? value = ReadValue(line, key);
        if (value == null || value.Length == 0)
        {
            return null;
        }

        long parsed;
        if (long.TryParse(value, NumberStyles.Integer, CultureInfo.InvariantCulture, out parsed))
        {
            return parsed;
        }

        return null;
    }

    private static bool IsIdentifierChar(char value)
    {
        return char.IsLetterOrDigit(value) || value == '_';
    }
}

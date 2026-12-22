using System;

namespace OracleTracer.Parsing;

internal static class TraceLineClassifier
{
    public static TraceEventKind? Classify(string line)
    {
        string trimmed = line.TrimStart(' ', '\t');
        if (trimmed.Length == 0)
        {
            return null;
        }

        if (trimmed.TrimEnd(' ', '\t') == "END OF STMT")
        {
            return TraceEventKind.EndOfStmt;
        }

        if (IsParsingInCursor(trimmed))
        {
            return TraceEventKind.ParsingInCursor;
        }

        if (IsColonCursorRecord(trimmed, "PARSE", requireFieldAssignment: true))
        {
            return TraceEventKind.Parse;
        }

        if (IsColonCursorRecord(trimmed, "EXEC", requireFieldAssignment: true))
        {
            return TraceEventKind.Exec;
        }

        if (IsColonCursorRecord(trimmed, "FETCH", requireFieldAssignment: true))
        {
            return TraceEventKind.Fetch;
        }

        if (IsColonCursorRecord(trimmed, "WAIT", requireFieldAssignment: true))
        {
            return TraceEventKind.Wait;
        }

        if (IsColonCursorRecord(trimmed, "ERROR", requireFieldAssignment: false))
        {
            return TraceEventKind.Error;
        }

        if (IsStatRecord(trimmed))
        {
            return TraceEventKind.Stat;
        }

        if (IsColonCursorRecord(trimmed, "CLOSE", requireFieldAssignment: true))
        {
            return TraceEventKind.Close;
        }

        if (IsXctendRecord(trimmed))
        {
            return TraceEventKind.Xctend;
        }

        return null;
    }

    private static bool TryConsumeCursorPrefix(string line, string keyword, out int position)
    {
        position = 0;
        if (!line.StartsWith(keyword, StringComparison.Ordinal))
        {
            return false;
        }

        int index = keyword.Length;
        if (!TrySkipRequiredHorizontalWhitespace(line, ref index))
        {
            return false;
        }

        if (index >= line.Length || line[index] != '#')
        {
            return false;
        }

        index++;
        int digitsStart = index;
        while (index < line.Length && IsAsciiDigit(line[index]))
        {
            index++;
        }

        if (index == digitsStart)
        {
            return false;
        }

        position = index;
        return true;
    }

    private static bool IsParsingInCursor(string line)
    {
        int index;
        if (!TryConsumeCursorPrefix(line, "PARSING IN CURSOR", out index))
        {
            return false;
        }

        if (!TrySkipRequiredHorizontalWhitespace(line, ref index))
        {
            return false;
        }

        return StartsWithFieldAssignment(line, index);
    }

    private static bool IsColonCursorRecord(string line, string keyword, bool requireFieldAssignment)
    {
        int index;
        if (!TryConsumeCursorPrefix(line, keyword, out index))
        {
            return false;
        }

        if (index >= line.Length || line[index] != ':')
        {
            return false;
        }

        index++;
        SkipHorizontalWhitespace(line, ref index);
        if (requireFieldAssignment)
        {
            return StartsWithFieldAssignment(line, index);
        }

        return index < line.Length;
    }

    private static bool IsStatRecord(string line)
    {
        int index;
        if (!TryConsumeCursorPrefix(line, "STAT", out index))
        {
            return false;
        }

        if (!TrySkipRequiredHorizontalWhitespace(line, ref index))
        {
            return false;
        }

        return StartsWithFieldAssignment(line, index);
    }

    private static bool IsXctendRecord(string line)
    {
        if (!line.StartsWith("XCTEND", StringComparison.Ordinal))
        {
            return false;
        }

        int index = "XCTEND".Length;
        if (!TrySkipRequiredHorizontalWhitespace(line, ref index))
        {
            return false;
        }

        if (!TryConsumeBinaryField(line, "rlbk", ref index))
        {
            return false;
        }

        bool hasRdOnly = false;
        bool hasTim = false;
        while (true)
        {
            SkipHorizontalWhitespace(line, ref index);
            if (index >= line.Length)
            {
                return true;
            }

            if (line[index] != ',')
            {
                return false;
            }

            index++;
            SkipHorizontalWhitespace(line, ref index);
            if (!hasRdOnly && TryConsumeBinaryField(line, "rd_only", ref index))
            {
                hasRdOnly = true;
                continue;
            }

            if (!hasTim && TryConsumeUnsignedIntegerField(line, "tim", ref index))
            {
                hasTim = true;
                continue;
            }

            return false;
        }
    }

    private static bool TryConsumeBinaryField(string line, string key, ref int index)
    {
        int candidate = index;
        if (!TryConsumeKeyEquals(line, key, ref candidate))
        {
            return false;
        }

        if (candidate >= line.Length || (line[candidate] != '0' && line[candidate] != '1'))
        {
            return false;
        }

        int valueEnd = candidate + 1;
        if (valueEnd < line.Length
            && line[valueEnd] != ','
            && !IsHorizontalWhitespace(line[valueEnd]))
        {
            return false;
        }

        index = valueEnd;
        return true;
    }

    private static bool TryConsumeUnsignedIntegerField(string line, string key, ref int index)
    {
        int candidate = index;
        if (!TryConsumeKeyEquals(line, key, ref candidate))
        {
            return false;
        }

        int digitsStart = candidate;
        while (candidate < line.Length && IsAsciiDigit(line[candidate]))
        {
            candidate++;
        }

        if (candidate == digitsStart)
        {
            return false;
        }

        if (candidate < line.Length
            && line[candidate] != ','
            && !IsHorizontalWhitespace(line[candidate]))
        {
            return false;
        }

        index = candidate;
        return true;
    }

    private static bool TryConsumeKeyEquals(string line, string key, ref int index)
    {
        if (index + key.Length + 1 > line.Length)
        {
            return false;
        }

        if (string.Compare(line, index, key, 0, key.Length, StringComparison.Ordinal) != 0)
        {
            return false;
        }

        if (line[index + key.Length] != '=')
        {
            return false;
        }

        index += key.Length + 1;
        return true;
    }

    private static bool StartsWithFieldAssignment(string line, int index)
    {
        if (index >= line.Length || !IsAsciiLetterOrUnderscore(line[index]))
        {
            return false;
        }

        index++;
        while (index < line.Length && (IsAsciiLetterOrUnderscore(line[index]) || IsAsciiDigit(line[index])))
        {
            index++;
        }

        return index < line.Length && line[index] == '=';
    }

    private static bool TrySkipRequiredHorizontalWhitespace(string line, ref int index)
    {
        int start = index;
        SkipHorizontalWhitespace(line, ref index);
        return index > start;
    }

    private static void SkipHorizontalWhitespace(string line, ref int index)
    {
        while (index < line.Length && IsHorizontalWhitespace(line[index]))
        {
            index++;
        }
    }

    private static bool IsHorizontalWhitespace(char value)
    {
        return value == ' ' || value == '\t';
    }

    private static bool IsAsciiDigit(char value)
    {
        return value >= '0' && value <= '9';
    }

    private static bool IsAsciiLetterOrUnderscore(char value)
    {
        return (value >= 'a' && value <= 'z')
            || (value >= 'A' && value <= 'Z')
            || value == '_';
    }
}

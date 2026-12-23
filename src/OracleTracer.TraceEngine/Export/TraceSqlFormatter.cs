using System;
using System.Collections.Generic;
using System.Text;

namespace OracleTracer.Export;

public static class TraceSqlFormatter
{
    public const string EmptyExportComment = "-- No matching SQL statements in filtered events.\r\n";

    public static readonly Encoding Utf8NoBom =
        new UTF8Encoding(encoderShouldEmitUTF8Identifier: false, throwOnInvalidBytes: false);

    public static IReadOnlyList<string> SelectStatements(IReadOnlyList<TraceExportEventRecord> orderedEvents)
    {
        if (orderedEvents is null || orderedEvents.Count == 0)
        {
            return Array.Empty<string>();
        }

        var statements = new List<string>();
        var activeCursorStatements = new Dictionary<string, Tuple<string, string>>(StringComparer.Ordinal);

        for (int i = 0; i < orderedEvents.Count; i++)
        {
            TraceExportEventRecord ev = orderedEvents[i];
            if (ev is null)
            {
                continue;
            }

            if (string.Equals(ev.Kind, "CLOSE", StringComparison.OrdinalIgnoreCase))
            {
                if (!string.IsNullOrEmpty(ev.CursorId))
                {
                    activeCursorStatements.Remove(ev.CursorId);
                }

                continue;
            }

            if (!ev.IsSqlEvent || string.IsNullOrEmpty(ev.SqlText))
            {
                continue;
            }

            if (string.Equals(ev.Kind, "PARSING IN CURSOR", StringComparison.OrdinalIgnoreCase))
            {
                statements.Add(ev.SqlText);
                if (!string.IsNullOrEmpty(ev.CursorId))
                {
                    activeCursorStatements[ev.CursorId] = Tuple.Create(ev.SqlId, ev.SqlText);
                }

                continue;
            }

            if (!string.IsNullOrEmpty(ev.CursorId) &&
                activeCursorStatements.TryGetValue(ev.CursorId, out Tuple<string, string>? previous) &&
                string.Equals(previous.Item1, ev.SqlId, StringComparison.Ordinal) &&
                string.Equals(previous.Item2, ev.SqlText, StringComparison.Ordinal))
            {
                continue;
            }

            statements.Add(ev.SqlText);
            if (!string.IsNullOrEmpty(ev.CursorId))
            {
                activeCursorStatements[ev.CursorId] = Tuple.Create(ev.SqlId, ev.SqlText);
            }
        }

        return statements;
    }

    public static string TerminateStatement(string sqlText)
    {
        if (string.IsNullOrEmpty(sqlText))
        {
            return string.Empty;
        }

        int lastNonWhitespace = sqlText.Length - 1;
        while (lastNonWhitespace >= 0 && char.IsWhiteSpace(sqlText[lastNonWhitespace]))
        {
            lastNonWhitespace--;
        }

        if (lastNonWhitespace < 0)
        {
            return sqlText;
        }

        if (sqlText[lastNonWhitespace] == ';')
        {
            return sqlText;
        }

        if (EndsWithUnquotedLineComment(sqlText, lastNonWhitespace))
        {
            return sqlText + "\r\n;";
        }

        return sqlText + ";";
    }

    private static bool EndsWithUnquotedLineComment(string text, int lastNonWhitespace)
    {
        int lineStart = 0;
        for (int i = lastNonWhitespace; i >= 0; i--)
        {
            if (text[i] == '\n' || text[i] == '\r')
            {
                lineStart = i + 1;
                break;
            }
        }

        bool inSingleQuote = false;
        for (int i = lineStart; i <= lastNonWhitespace; i++)
        {
            char ch = text[i];
            if (ch == '\'')
            {
                if (inSingleQuote && i + 1 <= lastNonWhitespace && text[i + 1] == '\'')
                {
                    i++;
                }
                else
                {
                    inSingleQuote = !inSingleQuote;
                }
            }
            else if (!inSingleQuote && ch == '-' && i + 1 <= lastNonWhitespace && text[i + 1] == '-')
            {
                return true;
            }
        }

        return false;
    }
}

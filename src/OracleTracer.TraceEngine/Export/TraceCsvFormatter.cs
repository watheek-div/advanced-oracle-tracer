using System;
using System.Collections.Generic;
using System.Globalization;
using System.Text;
using OracleTracer.Parsing;

namespace OracleTracer.Export;

public static class TraceCsvFormatter
{
    public const string HeaderLine =
        "Number,Sequence,Type,CursorId,SqlId,Statement,ElapsedMicroseconds,ElapsedMs,CpuMicroseconds,Rows,WaitName,ErrorText,IsTruncated,Binds,RawRecord";

    public static readonly Encoding Utf8WithBom =
        new UTF8Encoding(encoderShouldEmitUTF8Identifier: true, throwOnInvalidBytes: false);

    public static string FormatHeader() => HeaderLine + "\r\n";

    public static string FormatRow(TraceExportEventRecord row)
    {
        if (row is null)
        {
            throw new ArgumentNullException(nameof(row));
        }

        string elapsedUs = row.ElapsedMicroseconds.HasValue
            ? row.ElapsedMicroseconds.Value.ToString(CultureInfo.InvariantCulture)
            : string.Empty;
        string elapsedMs = row.ElapsedMicroseconds.HasValue
            ? (row.ElapsedMicroseconds.Value / 1000.0).ToString("0.000", CultureInfo.InvariantCulture)
            : string.Empty;
        string cpuUs = row.CpuMicroseconds.HasValue
            ? row.CpuMicroseconds.Value.ToString(CultureInfo.InvariantCulture)
            : string.Empty;
        string rowsText = row.Rows.HasValue
            ? row.Rows.Value.ToString(CultureInfo.InvariantCulture)
            : string.Empty;
        string bindsText = FormatBinds(row.Binds);

        var sb = new StringBuilder(256);
        sb.Append(row.Number.ToString(CultureInfo.InvariantCulture)).Append(',');
        sb.Append(row.Sequence.ToString(CultureInfo.InvariantCulture)).Append(',');
        sb.Append(EscapeField(row.Kind, guardFormula: true)).Append(',');
        sb.Append(EscapeField(row.CursorId, guardFormula: true)).Append(',');
        sb.Append(EscapeField(row.SqlId, guardFormula: true)).Append(',');
        sb.Append(EscapeField(row.Statement, guardFormula: true)).Append(',');
        sb.Append(elapsedUs).Append(',');
        sb.Append(elapsedMs).Append(',');
        sb.Append(cpuUs).Append(',');
        sb.Append(rowsText).Append(',');
        sb.Append(EscapeField(row.WaitName, guardFormula: true)).Append(',');
        sb.Append(EscapeField(row.ErrorText, guardFormula: true)).Append(',');
        sb.Append(row.IsTruncated ? "true" : "false").Append(',');
        sb.Append(EscapeField(bindsText, guardFormula: true)).Append(',');
        sb.Append(EscapeField(row.RawBlock, guardFormula: true)).Append("\r\n");
        return sb.ToString();
    }

    public static string GuardSpreadsheetFormula(string? value)
    {
        if (string.IsNullOrEmpty(value))
        {
            return string.Empty;
        }

        string text = value!;
        char first = text[0];
        if (IsFormulaTrigger(first) || first == '\t' || first == '\r' || first == '\n' || char.IsControl(first))
        {
            return "'" + text;
        }

        for (int i = 0; i < text.Length; i++)
        {
            char ch = text[i];
            if (char.IsWhiteSpace(ch) ||
                char.IsControl(ch) ||
                CharUnicodeInfo.GetUnicodeCategory(ch) == UnicodeCategory.Format)
            {
                continue;
            }

            if (IsFormulaTrigger(ch))
            {
                return "'" + text;
            }

            break;
        }

        return text;
    }

    public static string EscapeField(string? value, bool guardFormula)
    {
        string text = guardFormula ? GuardSpreadsheetFormula(value) : (value ?? string.Empty);
        if (text.Length == 0)
        {
            return string.Empty;
        }

        bool needsQuotes = false;
        for (int i = 0; i < text.Length; i++)
        {
            char ch = text[i];
            if (ch == '"' || ch == ',' || ch == '\r' || ch == '\n')
            {
                needsQuotes = true;
                break;
            }
        }

        if (!needsQuotes)
        {
            return text;
        }

        var sb = new StringBuilder(text.Length + 4);
        sb.Append('"');
        for (int i = 0; i < text.Length; i++)
        {
            char ch = text[i];
            if (ch == '"')
            {
                sb.Append("\"\"");
            }
            else
            {
                sb.Append(ch);
            }
        }

        sb.Append('"');
        return sb.ToString();
    }

    public static string FormatBinds(IReadOnlyList<TraceExportBindRecord>? binds)
    {
        if (binds is null || binds.Count == 0)
        {
            return string.Empty;
        }

        var sb = new StringBuilder();
        for (int i = 0; i < binds.Count; i++)
        {
            if (i > 0)
            {
                sb.Append("; ");
            }

            TraceExportBindRecord bind = binds[i];
            sb.Append("bind ").Append(bind.Position.ToString(CultureInfo.InvariantCulture));
            if (!string.IsNullOrEmpty(bind.Name))
            {
                sb.Append(' ').Append(bind.Name);
            }

            if (!string.IsNullOrEmpty(bind.TypeDisplay))
            {
                sb.Append(" (").Append(bind.TypeDisplay).Append(')');
            }

            sb.Append('=');
            switch (bind.ValueState)
            {
                case TraceBindValueState.Missing:
                    sb.Append("[MISSING]");
                    break;
                case TraceBindValueState.Null:
                    sb.Append("NULL");
                    break;
                case TraceBindValueState.Empty:
                    sb.Append("\"\"");
                    break;
                default:
                    sb.Append(bind.Value);
                    break;
            }

            if (bind.IsTruncated)
            {
                sb.Append(" (truncated)");
            }
        }

        return sb.ToString();
    }

    private static bool IsFormulaTrigger(char ch) =>
        ch == '=' || ch == '+' || ch == '-' || ch == '@';
}

using System;
using System.Collections.Generic;
using System.Text;

namespace OracleTracer.Parsing;

public sealed class TraceParser
{
    private readonly bool _includeUnknownEvents;
    private readonly StringBuilder _line = new StringBuilder();
    private readonly Dictionary<string, CursorState> _cursors =
        new Dictionary<string, CursorState>(StringComparer.Ordinal);
    private readonly List<TraceEvent>? _allEvents;
    private readonly IReadOnlyList<TraceEvent> _readOnlyEvents;

    private bool _pendingCr;
    private bool _flushed;
    private long _nextSequence;
    private PendingParse? _pendingParse;

    public TraceParser(bool includeUnknownEvents = false, bool retainEvents = false)
    {
        _includeUnknownEvents = includeUnknownEvents;
        if (retainEvents)
        {
            _allEvents = new List<TraceEvent>();
            _readOnlyEvents = _allEvents.AsReadOnly();
        }
        else
        {
            _allEvents = null;
            _readOnlyEvents = Array.Empty<TraceEvent>();
        }
    }

    public IReadOnlyList<TraceEvent> Events => _readOnlyEvents;

    public IReadOnlyList<TraceEvent> Feed(string chunk)
    {
        if (chunk == null)
        {
            throw new ArgumentNullException(nameof(chunk));
        }

        if (_flushed)
        {
            throw new InvalidOperationException("The parser has already been flushed.");
        }

        var emitted = new List<TraceEvent>();
        for (int i = 0; i < chunk.Length; i++)
        {
            char value = chunk[i];
            if (_pendingCr)
            {
                _pendingCr = false;
                if (value == '\n')
                {
                    CompleteLine(_line.ToString(), "\r\n", false, emitted);
                    _line.Clear();
                    continue;
                }

                CompleteLine(_line.ToString(), "\r", false, emitted);
                _line.Clear();
            }

            if (value == '\r')
            {
                _pendingCr = true;
            }
            else if (value == '\n')
            {
                CompleteLine(_line.ToString(), "\n", false, emitted);
                _line.Clear();
            }
            else
            {
                _line.Append(value);
            }
        }

        return Wrap(emitted);
    }

    public IReadOnlyList<TraceEvent> Flush()
    {
        if (_flushed)
        {
            return Array.Empty<TraceEvent>();
        }

        _flushed = true;
        var emitted = new List<TraceEvent>();

        if (_pendingCr)
        {
            _pendingCr = false;
            CompleteLine(_line.ToString(), "\r", false, emitted);
            _line.Clear();
        }

        if (_line.Length > 0)
        {
            CompleteLine(_line.ToString(), string.Empty, true, emitted);
            _line.Clear();
        }

        FinalizePendingParse(true, emitted);
        return Wrap(emitted);
    }

    public static IReadOnlyList<TraceEvent> Parse(string text)
    {
        if (text == null)
        {
            throw new ArgumentNullException(nameof(text));
        }

        var parser = new TraceParser();
        var events = new List<TraceEvent>();
        events.AddRange(parser.Feed(text));
        events.AddRange(parser.Flush());
        return events;
    }

    private static IReadOnlyList<TraceEvent> Wrap(List<TraceEvent> events)
    {
        if (events.Count == 0)
        {
            return Array.Empty<TraceEvent>();
        }

        return events;
    }

    private void CompleteLine(string line, string terminator, bool truncated, List<TraceEvent> emitted)
    {
        TraceEventKind? kind = TraceLineClassifier.Classify(line);
        if (kind.HasValue && kind.Value == TraceEventKind.EndOfStmt)
        {
            PendingParse? finished = _pendingParse;
            if (finished != null)
            {
                FinalizePendingParse(false, emitted);
            }

            string? cursorId = finished != null ? finished.CursorId : null;
            EmitSingleLineEvent(TraceEventKind.EndOfStmt, line, truncated, cursorId, emitted);
            return;
        }

        if (kind.HasValue)
        {
            if (_pendingParse != null)
            {
                FinalizePendingParse(true, emitted);
            }

            if (kind.Value == TraceEventKind.ParsingInCursor)
            {
                StartPendingParse(line, terminator, truncated);
            }
            else
            {
                string? cursorId = kind.Value == TraceEventKind.Xctend ? null : TraceFields.ExtractCursorId(line);
                EmitSingleLineEvent(kind.Value, line, truncated, cursorId, emitted);
            }

            return;
        }

        if (_pendingParse != null)
        {
            _pendingParse.SqlLines.Add(new RawLine(line, terminator));
            return;
        }

        if (_includeUnknownEvents)
        {
            EmitEvent(
                TraceEventKind.Unknown,
                line,
                truncated,
                null,
                null,
                null,
                null,
                null,
                null,
                null,
                emitted);
        }
    }

    private void StartPendingParse(string line, string terminator, bool truncated)
    {
        string? cursorId = TraceFields.ExtractCursorId(line);
        string? sqlId = TraceFields.ReadValue(line, "sqlid");
        if (cursorId != null)
        {
            _cursors[cursorId] = new CursorState { SqlId = sqlId, SqlText = null };
        }

        _pendingParse = new PendingParse(cursorId, line, terminator, sqlId, truncated);
    }

    private void FinalizePendingParse(bool truncatedByBoundary, List<TraceEvent> emitted)
    {
        PendingParse? pending = _pendingParse;
        if (pending == null)
        {
            return;
        }

        _pendingParse = null;
        string sqlText = BuildSqlText(pending.SqlLines);
        string rawText = BuildPendingRawText(pending.HeaderText, pending.HeaderTerminator, pending.SqlLines);
        if (pending.CursorId != null)
        {
            CursorState? state;
            if (!_cursors.TryGetValue(pending.CursorId, out state) || state == null)
            {
                state = new CursorState();
                _cursors[pending.CursorId] = state;
            }

            state.SqlId = pending.SqlId;
            state.SqlText = sqlText;
        }

        EmitEvent(
            TraceEventKind.ParsingInCursor,
            rawText,
            truncatedByBoundary || pending.HeaderTruncated,
            pending.CursorId,
            pending.SqlId,
            sqlText,
            null,
            null,
            null,
            null,
            emitted);
    }

    private void EmitSingleLineEvent(
        TraceEventKind kind,
        string line,
        bool truncated,
        string? cursorId,
        List<TraceEvent> emitted)
    {
        string? sqlId = null;
        string? sqlText = null;
        if (cursorId != null)
        {
            CursorState? state;
            if (_cursors.TryGetValue(cursorId, out state) && state != null)
            {
                sqlId = state.SqlId;
                sqlText = state.SqlText;
            }
        }

        long? elapsed = null;
        long? cpu = null;
        long? rows = null;
        string? waitName = null;
        if (kind == TraceEventKind.Parse
            || kind == TraceEventKind.Exec
            || kind == TraceEventKind.Fetch
            || kind == TraceEventKind.Close)
        {
            elapsed = TraceFields.ReadLong(line, "e");
            cpu = TraceFields.ReadLong(line, "c");
            rows = TraceFields.ReadLong(line, "r");
        }
        else if (kind == TraceEventKind.Wait)
        {
            waitName = TraceFields.ReadValue(line, "nam");
            elapsed = TraceFields.ReadLong(line, "ela");
        }

        EmitEvent(
            kind,
            line,
            truncated,
            cursorId,
            sqlId,
            sqlText,
            elapsed,
            cpu,
            rows,
            waitName,
            emitted);

        if (kind == TraceEventKind.Close && cursorId != null)
        {
            _cursors.Remove(cursorId);
        }
    }

    private void EmitEvent(
        TraceEventKind kind,
        string rawText,
        bool truncated,
        string? cursorId,
        string? sqlId,
        string? sqlText,
        long? elapsedMicroseconds,
        long? cpuMicroseconds,
        long? rows,
        string? waitName,
        List<TraceEvent> emitted)
    {
        var traceEvent = new TraceEvent(
            _nextSequence++,
            kind,
            rawText,
            truncated,
            cursorId,
            sqlId,
            sqlText,
            elapsedMicroseconds,
            cpuMicroseconds,
            rows,
            waitName);

        if (_allEvents != null)
        {
            _allEvents.Add(traceEvent);
        }

        emitted.Add(traceEvent);
    }

    private static string BuildSqlText(List<RawLine> lines)
    {
        var builder = new StringBuilder();
        for (int i = 0; i < lines.Count; i++)
        {
            builder.Append(lines[i].Text);
            if (i < lines.Count - 1)
            {
                builder.Append(lines[i].Terminator);
            }
        }

        return builder.ToString();
    }

    private static string BuildPendingRawText(string headerText, string headerTerminator, List<RawLine> sqlLines)
    {
        var builder = new StringBuilder();
        builder.Append(headerText);
        if (sqlLines.Count == 0)
        {
            return builder.ToString();
        }

        builder.Append(headerTerminator);
        for (int i = 0; i < sqlLines.Count; i++)
        {
            builder.Append(sqlLines[i].Text);
            if (i < sqlLines.Count - 1)
            {
                builder.Append(sqlLines[i].Terminator);
            }
        }

        return builder.ToString();
    }

    private sealed class CursorState
    {
        public string? SqlId { get; set; }

        public string? SqlText { get; set; }
    }

    private sealed class PendingParse
    {
        public PendingParse(
            string? cursorId,
            string headerText,
            string headerTerminator,
            string? sqlId,
            bool headerTruncated)
        {
            CursorId = cursorId;
            HeaderText = headerText;
            HeaderTerminator = headerTerminator;
            SqlId = sqlId;
            HeaderTruncated = headerTruncated;
            SqlLines = new List<RawLine>();
        }

        public string? CursorId { get; }

        public string HeaderText { get; }

        public string HeaderTerminator { get; }

        public string? SqlId { get; }

        public bool HeaderTruncated { get; }

        public List<RawLine> SqlLines { get; }
    }

    private readonly struct RawLine
    {
        public RawLine(string text, string terminator)
        {
            Text = text;
            Terminator = terminator;
        }

        public string Text { get; }

        public string Terminator { get; }
    }
}

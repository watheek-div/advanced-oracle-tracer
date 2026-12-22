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
    private readonly Dictionary<string, PendingBindBlock> _pendingBinds =
        new Dictionary<string, PendingBindBlock>(StringComparer.Ordinal);
    private readonly List<TraceEvent>? _allEvents;
    private readonly IReadOnlyList<TraceEvent> _readOnlyEvents;

    private bool _pendingCr;
    private bool _flushed;
    private long _nextSequence;
    private PendingParse? _pendingParse;
    private PendingBindBlock? _activeBindBlock;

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

        EndActiveBindBlock();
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
        string bindCursorId;
        if (TraceBindSyntax.TryReadBlockHeader(line, out bindCursorId))
        {
            if (_pendingParse != null)
            {
                FinalizePendingParse(true, emitted);
            }

            StartBindBlock(bindCursorId);
            return;
        }

        TraceEventKind? kind = TraceLineClassifier.Classify(line);
        if (kind.HasValue && kind.Value == TraceEventKind.EndOfStmt)
        {
            EndActiveBindBlock();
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
            EndActiveBindBlock();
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

        if (_activeBindBlock != null)
        {
            if (TraceBindSyntax.IsBindBlockLine(line))
            {
                AppendBindLine(line, terminator, truncated);
                return;
            }

            EndActiveBindBlock();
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
            _pendingBinds.Remove(cursorId);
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

        IReadOnlyList<TraceBind> binds = Array.Empty<TraceBind>();
        if (kind == TraceEventKind.Exec && cursorId != null)
        {
            PendingBindBlock? block;
            if (_pendingBinds.TryGetValue(cursorId, out block))
            {
                _pendingBinds.Remove(cursorId);
                if (block.Binds.Count > 0)
                {
                    binds = block.Binds.ToArray();
                }
            }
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
            emitted,
            binds);

        if (kind == TraceEventKind.Close && cursorId != null)
        {
            _cursors.Remove(cursorId);
            _pendingBinds.Remove(cursorId);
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
        List<TraceEvent> emitted,
        IReadOnlyList<TraceBind>? binds = null)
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
            waitName,
            binds);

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

    private void StartBindBlock(string cursorId)
    {
        EndActiveBindBlock();
        _pendingBinds.Remove(cursorId);
        var block = new PendingBindBlock();
        _pendingBinds[cursorId] = block;
        _activeBindBlock = block;
    }

    private void EndActiveBindBlock()
    {
        PendingBindBlock? block = _activeBindBlock;
        if (block == null)
        {
            return;
        }

        CompleteCurrentBind(block);
        _activeBindBlock = null;
    }

    private void AppendBindLine(string line, string terminator, bool truncated)
    {
        PendingBindBlock? block = _activeBindBlock;
        if (block == null)
        {
            return;
        }

        int position;
        string? name;
        int? typeCode;
        if (TraceBindSyntax.TryReadBindHeader(line, out position, out name, out typeCode))
        {
            CompleteCurrentBind(block);
            block.Current = new BindRecordDraft(position, name, typeCode, line, terminator, truncated);
            return;
        }

        BindRecordDraft? current = block.Current;
        if (current == null)
        {
            return;
        }

        current.AddLine(line, terminator, truncated);
        string remainder;
        if (TraceBindSyntax.TryReadValueLine(line, out remainder))
        {
            current.ApplyValueLine(remainder);
        }
        else
        {
            current.ApplyMetadata(line);
        }
    }

    private static void CompleteCurrentBind(PendingBindBlock block)
    {
        BindRecordDraft? current = block.Current;
        if (current == null)
        {
            return;
        }

        block.Binds.Add(current.Build());
        block.Current = null;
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

    private sealed class PendingBindBlock
    {
        public List<TraceBind> Binds { get; } = new List<TraceBind>();

        public BindRecordDraft? Current { get; set; }
    }

    private sealed class BindRecordDraft
    {
        private readonly StringBuilder _raw = new StringBuilder();
        private string _lastTerminator;

        public BindRecordDraft(
            int position,
            string? name,
            int? typeCode,
            string line,
            string terminator,
            bool truncated)
        {
            Position = position;
            Name = name;
            TypeCode = typeCode;
            _raw.Append(line);
            _lastTerminator = terminator;
            IsTruncated = truncated;
            ApplyMetadata(line);
            if (Name == null && name != null)
            {
                Name = name;
            }

            if (!TypeCode.HasValue && typeCode.HasValue)
            {
                TypeCode = typeCode;
            }
        }

        public int Position { get; }

        public string? Name { get; private set; }

        public int? TypeCode { get; private set; }

        public bool IsTruncated { get; private set; }

        private int? Flag { get; set; }

        private int? AvailableLength { get; set; }

        private bool HasValueLine { get; set; }

        private bool ValueQuoted { get; set; }

        private bool ValueQuoteClosed { get; set; }

        private bool ValueEmptyUnquoted { get; set; }

        private bool ValueNullToken { get; set; }

        private string? ValueText { get; set; }

        private bool HasNullMetadata =>
            (Flag.HasValue && (Flag.Value & 1) != 0)
            || (AvailableLength.HasValue && AvailableLength.Value == 0);

        public void AddLine(string line, string terminator, bool truncated)
        {
            _raw.Append(_lastTerminator);
            _raw.Append(line);
            _lastTerminator = terminator;
            if (truncated)
            {
                IsTruncated = true;
            }
        }

        public void ApplyMetadata(string line)
        {
            if (!TypeCode.HasValue)
            {
                TypeCode = TraceBindSyntax.ReadTypeCode(line);
            }

            if (Name == null)
            {
                Name = TraceBindSyntax.ReadOptionalName(line);
            }

            int? flag = TraceBindSyntax.ReadFlag(line);
            if (flag.HasValue)
            {
                Flag = flag;
            }

            int? availableLength = TraceBindSyntax.ReadAvailableLength(line);
            if (availableLength.HasValue)
            {
                AvailableLength = availableLength;
            }
        }

        public void ApplyValueLine(string remainder)
        {
            HasValueLine = true;
            string candidate = remainder.TrimStart(' ', '\t');
            if (candidate.Length > 0 && candidate[0] == '"')
            {
                ValueQuoted = true;
                var value = new StringBuilder();
                bool closed = false;
                for (int i = 1; i < candidate.Length; i++)
                {
                    char ch = candidate[i];
                    if (ch == '"')
                    {
                        if (i + 1 < candidate.Length && candidate[i + 1] == '"')
                        {
                            value.Append('"');
                            i++;
                            continue;
                        }

                        closed = true;
                        break;
                    }

                    value.Append(ch);
                }

                ValueText = value.ToString();
                ValueQuoteClosed = closed;
                if (!closed)
                {
                    IsTruncated = true;
                }

                return;
            }

            candidate = candidate.TrimEnd(' ', '\t');
            if (candidate.Length == 0)
            {
                ValueEmptyUnquoted = true;
            }
            else if (string.Equals(candidate, "NULL", StringComparison.OrdinalIgnoreCase))
            {
                ValueNullToken = true;
            }
            else
            {
                ValueText = candidate;
            }
        }

        public TraceBind Build()
        {
            bool isNull = false;
            bool isMissing = false;
            bool isEmpty = false;
            string? value = null;
            TraceBindValueState state;

            if (HasValueLine)
            {
                if (ValueQuoted)
                {
                    if (!ValueQuoteClosed)
                    {
                        value = ValueText ?? string.Empty;
                        state = TraceBindValueState.Value;
                    }
                    else if ((ValueText ?? string.Empty).Length == 0)
                    {
                        value = string.Empty;
                        isEmpty = true;
                        state = TraceBindValueState.Empty;
                    }
                    else
                    {
                        value = ValueText;
                        state = TraceBindValueState.Value;
                    }
                }
                else if (ValueNullToken || ValueEmptyUnquoted)
                {
                    isNull = true;
                    state = TraceBindValueState.Null;
                }
                else
                {
                    value = ValueText;
                    state = TraceBindValueState.Value;
                }
            }
            else if (HasNullMetadata)
            {
                isNull = true;
                state = TraceBindValueState.Null;
            }
            else
            {
                isMissing = true;
                state = TraceBindValueState.Missing;
            }

            return new TraceBind(
                Position,
                Name,
                TraceBindSyntax.FormatOracleType(TypeCode),
                TypeCode,
                value,
                _raw.ToString(),
                isNull,
                isMissing,
                isEmpty,
                IsTruncated,
                state);
        }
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

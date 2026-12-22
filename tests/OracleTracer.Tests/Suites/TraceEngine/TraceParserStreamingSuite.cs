using System;
using System.Collections.Generic;
using OracleTracer.Parsing;
using OracleTracer.Tests.Support;

namespace OracleTracer.Tests.Suites.TraceEngine;

internal static class TraceParserStreamingSuite
{
    private const string ChunkTrace =
        "*** 2026-01-01 synthetic timestamp\n" +
        "PARSING IN CURSOR #301 len=44 dep=0 uid=1 oct=1 lid=1 tim=1 hv=2 ad='0' sqlid='chunk_sql'\r\n" +
        "select chunk_col\r\n" +
        "-- synthetic sql comment/unknown-line\r\n" +
        "from synth_chunk\r\n" +
        "END OF STMT\r\n" +
        "unexpected trace noise line\r\n" +
        "PARSE #301:c=1,e=2,r=0\r\n" +
        "EXEC #301:c=3,e=4,r=1\r\n" +
        "FETCH #301:c=5,e=6\r\n" +
        "WAIT #301: nam='synthetic chunk wait' ela= 7\r\n" +
        "CLOSE #301:c=8,e=9\r\n" +
        "XCTEND rlbk=0, rd_only=1, tim=10\r\n" +
        "ERROR #301: ORA-00002: synthetic partial\r\n" +
        "CLOSE #301:c=11,e=12";

    public static void TestArbitraryChunksMatchWholeInputIncludingSplitCrlf()
    {
        IReadOnlyList<TraceEvent> whole = TraceParser.Parse(ChunkTrace);
        TestAssert.Equal(10, whole.Count);
        TestAssert.Equal(TraceEventKind.ParsingInCursor, whole[0].Kind);
        TestAssert.Equal(TraceEventKind.EndOfStmt, whole[1].Kind);
        TestAssert.Equal("chunk_sql", whole[0].SqlId);
        TestAssert.Equal(
            "select chunk_col\r\n-- synthetic sql comment/unknown-line\r\nfrom synth_chunk",
            whole[0].SqlText);
        TestAssert.Equal(
            "PARSING IN CURSOR #301 len=44 dep=0 uid=1 oct=1 lid=1 tim=1 hv=2 ad='0' sqlid='chunk_sql'\r\n" +
            "select chunk_col\r\n" +
            "-- synthetic sql comment/unknown-line\r\n" +
            "from synth_chunk",
            whole[0].RawText);
        TestAssert.Equal(TraceEventKind.Close, whole[9].Kind);
        TestAssert.Equal("CLOSE #301:c=11,e=12", whole[9].RawText);
        TestAssert.True(whole[9].IsTruncated, "Trailing record without newline should flush as truncated.");

        int[] chunkSizes = { 1, 2, 3, 5, 17, 64 };
        for (int i = 0; i < chunkSizes.Length; i++)
        {
            IReadOnlyList<TraceEvent> chunked = ParseInChunks(ChunkTrace, chunkSizes[i]);
            AssertSameEvents(whole, chunked);
        }
    }

    public static void TestExplicitEofFlushEmitsTruncatedRecords()
    {
        IReadOnlyList<TraceEvent> partialClose = TraceParser.Parse("CLOSE #401:c=13,e=14");
        TestAssert.Equal(1, partialClose.Count);
        TestAssert.Equal(TraceEventKind.Close, partialClose[0].Kind);
        TestAssert.Equal("401", partialClose[0].CursorId);
        TestAssert.Equal((long?)13, partialClose[0].CpuMicroseconds);
        TestAssert.Equal((long?)14, partialClose[0].ElapsedMicroseconds);
        TestAssert.Equal("CLOSE #401:c=13,e=14", partialClose[0].RawText);
        TestAssert.True(partialClose[0].IsTruncated, "Partial EOF record should be truncated.");

        const string truncatedParsing =
            "PARSING IN CURSOR #402 len=20 dep=0 uid=1 oct=1 lid=1 tim=1 hv=2 ad='0' sqlid='truncated_sql'\r\n" +
            "select partial_col\r\n" +
            "from synth_partial";
        IReadOnlyList<TraceEvent> partialCursor = TraceParser.Parse(truncatedParsing);
        TestAssert.Equal(1, partialCursor.Count);
        TestAssert.Equal(TraceEventKind.ParsingInCursor, partialCursor[0].Kind);
        TestAssert.Equal("402", partialCursor[0].CursorId);
        TestAssert.Equal("truncated_sql", partialCursor[0].SqlId);
        TestAssert.Equal("select partial_col\r\nfrom synth_partial", partialCursor[0].SqlText);
        TestAssert.Equal(truncatedParsing, partialCursor[0].RawText);

        const string partialHeader = "PARSING IN CURSOR #403 len=10 sqlid='partial_header";
        IReadOnlyList<TraceEvent> headerOnly = TraceParser.Parse(partialHeader);
        TestAssert.Equal(1, headerOnly.Count);
        TestAssert.Equal(TraceEventKind.ParsingInCursor, headerOnly[0].Kind);
        TestAssert.Equal("403", headerOnly[0].CursorId);
        TestAssert.Equal("partial_header", headerOnly[0].SqlId);
        TestAssert.Equal(partialHeader, headerOnly[0].RawText);
        TestAssert.True(headerOnly[0].IsTruncated, "Truncated parse header should be truncated.");

        var parser = new TraceParser();
        IReadOnlyList<TraceEvent> beforeFlush = parser.Feed("EXEC #500:c=1,e=2");
        TestAssert.Equal(0, beforeFlush.Count);
        IReadOnlyList<TraceEvent> flushed = parser.Flush();
        TestAssert.Equal(1, flushed.Count);
        TestAssert.Equal(TraceEventKind.Exec, flushed[0].Kind);
        TestAssert.Equal((long?)1, flushed[0].CpuMicroseconds);
        TestAssert.Equal((long?)2, flushed[0].ElapsedMicroseconds);
        TestAssert.Equal("EXEC #500:c=1,e=2", flushed[0].RawText);
        TestAssert.Equal(0, parser.Flush().Count);
        TestAssert.Throws<InvalidOperationException>(() => parser.Feed("XCTEND rlbk=0"));
    }

    public static void TestUnknownLinesAreIgnoredAndOptionallyRetained()
    {
        IReadOnlyList<TraceEvent> ignored = TraceParser.Parse("noise line\n\npartial noise");
        TestAssert.Equal(0, ignored.Count);

        var parser = new TraceParser(includeUnknownEvents: true);
        var events = new List<TraceEvent>();
        events.AddRange(parser.Feed("*** synthetic noise\r\n"));
        events.AddRange(parser.Feed("XCTEND rlbk=0\n"));
        events.AddRange(parser.Flush());
        TestAssert.Equal(2, events.Count);
        TestAssert.Equal(TraceEventKind.Unknown, events[0].Kind);
        TestAssert.Equal("*** synthetic noise", events[0].RawText);
        TestAssert.Equal(TraceEventKind.Xctend, events[1].Kind);
    }

    private static IReadOnlyList<TraceEvent> ParseInChunks(string text, int chunkSize)
    {
        var parser = new TraceParser();
        var events = new List<TraceEvent>();
        int index = 0;
        while (index < text.Length)
        {
            int length = Math.Min(chunkSize, text.Length - index);
            events.AddRange(parser.Feed(text.Substring(index, length)));
            index += length;
        }

        events.AddRange(parser.Flush());
        return events;
    }

    private static void AssertSameEvents(IReadOnlyList<TraceEvent> expected, IReadOnlyList<TraceEvent> actual)
    {
        TestAssert.Equal(expected.Count, actual.Count);
        for (int i = 0; i < expected.Count; i++)
        {
            TraceEvent left = expected[i];
            TraceEvent right = actual[i];
            TestAssert.Equal(left.Sequence, right.Sequence);
            TestAssert.Equal(left.Kind, right.Kind);
            TestAssert.Equal(left.RawText, right.RawText);
            TestAssert.Equal(left.IsTruncated, right.IsTruncated);
            TestAssert.Equal(left.CursorId, right.CursorId);
            TestAssert.Equal(left.SqlId, right.SqlId);
            TestAssert.Equal(left.SqlText, right.SqlText);
            TestAssert.Equal(left.ElapsedMicroseconds, right.ElapsedMicroseconds);
            TestAssert.Equal(left.CpuMicroseconds, right.CpuMicroseconds);
            TestAssert.Equal(left.Rows, right.Rows);
            TestAssert.Equal(left.WaitName, right.WaitName);
        }
    }
}

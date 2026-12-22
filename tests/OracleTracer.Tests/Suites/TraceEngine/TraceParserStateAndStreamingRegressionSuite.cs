using System;
using System.Collections.Generic;
using OracleTracer.Parsing;
using OracleTracer.Tests.Support;

namespace OracleTracer.Tests.Suites.TraceEngine;

internal static class TraceParserStateAndStreamingRegressionSuite
{
    public static void TestCloseReleasesCursorStateWithoutAffectingOtherCursors()
    {
        const string trace =
            "PARSING IN CURSOR #901 len=35 dep=0 uid=1 oct=3 lid=1 tim=1 hv=2 ad='0' sqlid='sql_closed'\r\n" +
            "select closed_col from synth_closed\r\n" +
            "END OF STMT\r\n" +
            "PARSING IN CURSOR #902 len=31 dep=0 uid=1 oct=3 lid=1 tim=2 hv=3 ad='0' sqlid='sql_open'\r\n" +
            "select open_col from synth_open\r\n" +
            "END OF STMT\r\n" +
            "EXEC #901:c=1,e=10,r=1\r\n" +
            "EXEC #902:c=2,e=20,r=2\r\n" +
            "CLOSE #901:c=0,e=1,dep=0,type=0,tim=3\r\n" +
            "EXEC #901:c=3,e=30,r=0\r\n" +
            "FETCH #901:c=1,e=5,r=0\r\n" +
            "WAIT #901: nam='synthetic post close' ela= 7\r\n" +
            "ERROR #901: ORA-00004: synthetic post close\r\n" +
            "STAT #901 id=1 cnt=0 pid=0 pos=1 obj=0 snap=1\r\n" +
            "EXEC #902:c=4,e=40,r=3\r\n" +
            "PARSING IN CURSOR #901 len=39 dep=0 uid=1 oct=3 lid=1 tim=4 hv=5 ad='0' sqlid='sql_reopened'\r\n" +
            "select reopened_col from synth_reopened\r\n" +
            "END OF STMT\r\n" +
            "EXEC #901:c=5,e=50,r=4\r\n";

        IReadOnlyList<TraceEvent> whole = TraceParser.Parse(trace);
        TestAssert.Equal(16, whole.Count);

        TestAssert.Equal(TraceEventKind.Close, whole[6].Kind);
        TestAssert.Equal("901", whole[6].CursorId);
        TestAssert.Equal("sql_closed", whole[6].SqlId);
        TestAssert.Equal("select closed_col from synth_closed", whole[6].SqlText);

        for (int i = 7; i <= 11; i++)
        {
            TestAssert.Equal("901", whole[i].CursorId);
            TestAssert.True(whole[i].SqlId == null, "Closed cursor must not retain sqlId.");
            TestAssert.True(whole[i].SqlText == null, "Closed cursor must not retain sqlText.");
        }

        TestAssert.Equal(TraceEventKind.Exec, whole[12].Kind);
        TestAssert.Equal("902", whole[12].CursorId);
        TestAssert.Equal("sql_open", whole[12].SqlId);
        TestAssert.Equal("select open_col from synth_open", whole[12].SqlText);

        TestAssert.Equal(TraceEventKind.Exec, whole[15].Kind);
        TestAssert.Equal("901", whole[15].CursorId);
        TestAssert.Equal("sql_reopened", whole[15].SqlId);
        TestAssert.Equal("select reopened_col from synth_reopened", whole[15].SqlText);

        int[] chunkSizes = { 1, 3, 7, 19 };
        for (int i = 0; i < chunkSizes.Length; i++)
        {
            IReadOnlyList<TraceEvent> chunked = ParseInChunks(trace, chunkSizes[i]);
            AssertSameEvents(whole, chunked);
        }
    }

    public static void TestCloseAfterTruncatedParseReleasesCursorState()
    {
        const string trace =
            "PARSING IN CURSOR #905 len=29 dep=0 uid=1 oct=3 lid=1 tim=1 hv=2 ad='0' sqlid='trunc_close'\r\n" +
            "select trunc_col from synth_t\r\n" +
            "CLOSE #905:c=1,e=2\r\n" +
            "EXEC #905:c=3,e=4,r=1\r\n";

        IReadOnlyList<TraceEvent> events = TraceParser.Parse(trace);
        TestAssert.Equal(3, events.Count);

        TestAssert.Equal(TraceEventKind.ParsingInCursor, events[0].Kind);
        TestAssert.True(events[0].IsTruncated, "Parse interrupted by CLOSE should be truncated.");
        TestAssert.Equal("trunc_close", events[0].SqlId);
        TestAssert.Equal("select trunc_col from synth_t", events[0].SqlText);

        TestAssert.Equal(TraceEventKind.Close, events[1].Kind);
        TestAssert.Equal("905", events[1].CursorId);
        TestAssert.Equal("trunc_close", events[1].SqlId);
        TestAssert.Equal("select trunc_col from synth_t", events[1].SqlText);

        TestAssert.Equal(TraceEventKind.Exec, events[2].Kind);
        TestAssert.Equal("905", events[2].CursorId);
        TestAssert.True(events[2].SqlId == null, "EXEC after CLOSE must not inherit truncated parse sqlId.");
        TestAssert.True(events[2].SqlText == null, "EXEC after CLOSE must not inherit truncated parse sqlText.");
    }

    public static void TestStreamingDoesNotRetainEventHistoryByDefaultAndSupportsOptIn()
    {
        var streamingParser = new TraceParser();
        int streamedCount = 0;
        long expectedSequence = 0;

        for (int i = 0; i < 100; i++)
        {
            IReadOnlyList<TraceEvent> batch1 = streamingParser.Feed("EXEC #908:c=1,e=2,r=0\r");
            IReadOnlyList<TraceEvent> batch2 = streamingParser.Feed("\nXCTEND rlbk=0, rd_only=1, tim=" + i.ToString() + "\n");

            AssertBatchSequence(batch1, ref expectedSequence);
            AssertBatchSequence(batch2, ref expectedSequence);
            streamedCount += batch1.Count + batch2.Count;
            TestAssert.Equal(0, streamingParser.Events.Count);
        }

        IReadOnlyList<TraceEvent> tailInput = streamingParser.Feed("CLOSE #908:c=0,e=1");
        AssertBatchSequence(tailInput, ref expectedSequence);
        streamedCount += tailInput.Count;
        TestAssert.Equal(0, streamingParser.Events.Count);

        IReadOnlyList<TraceEvent> flushedTail = streamingParser.Flush();
        AssertBatchSequence(flushedTail, ref expectedSequence);
        streamedCount += flushedTail.Count;

        TestAssert.Equal(201, streamedCount);
        TestAssert.Equal(0, streamingParser.Events.Count);
        TestAssert.True(flushedTail[0].IsTruncated, "Final EOF record without newline should be truncated.");

        var unknownNoHistory = new TraceParser(includeUnknownEvents: true);
        var unknownEmitted = new List<TraceEvent>();
        unknownEmitted.AddRange(unknownNoHistory.Feed("synthetic noise line\nXCTEND rlbk=0\n"));
        unknownEmitted.AddRange(unknownNoHistory.Flush());
        TestAssert.Equal(2, unknownEmitted.Count);
        TestAssert.Equal(0, unknownNoHistory.Events.Count);

        const string historyTrace =
            "PARSING IN CURSOR #909 len=30 dep=0 uid=1 oct=3 lid=1 tim=1 hv=2 ad='0' sqlid='hist_sql'\r\n" +
            "select hist_col\r\n" +
            "FETCH FIRST 10 ROWS ONLY\r\n" +
            "END OF STMT\r\n" +
            "WAIT #909: nam='synthetic ela= 999' ela= 11\r\n" +
            "CLOSE #909:c=2,e=3\r\n" +
            "XCTEND rlbk=0, rd_only=1, tim=5\r\n";

        var optInParser = new TraceParser(retainEvents: true);
        var returnedEvents = new List<TraceEvent>();
        int index = 0;
        while (index < historyTrace.Length)
        {
            int length = Math.Min(5, historyTrace.Length - index);
            returnedEvents.AddRange(optInParser.Feed(historyTrace.Substring(index, length)));
            index += length;
        }

        returnedEvents.AddRange(optInParser.Flush());
        AssertSameEvents(returnedEvents, optInParser.Events);
        TestAssert.Equal(5, optInParser.Events.Count);
        TestAssert.Equal((long?)11, optInParser.Events[2].ElapsedMicroseconds);

        var unknownWithHistory = new TraceParser(includeUnknownEvents: true, retainEvents: true);
        var unknownHistoryReturned = new List<TraceEvent>();
        unknownHistoryReturned.AddRange(unknownWithHistory.Feed("synthetic noise\r\nXCTEND rlbk=0\r\nEXEC #910:c=1,e=2"));
        unknownHistoryReturned.AddRange(unknownWithHistory.Flush());
        AssertSameEvents(unknownHistoryReturned, unknownWithHistory.Events);
        TestAssert.Equal(3, unknownWithHistory.Events.Count);
        TestAssert.Equal(TraceEventKind.Unknown, unknownWithHistory.Events[0].Kind);
        TestAssert.Equal(TraceEventKind.Xctend, unknownWithHistory.Events[1].Kind);
        TestAssert.Equal(TraceEventKind.Exec, unknownWithHistory.Events[2].Kind);
        TestAssert.True(unknownWithHistory.Events[2].IsTruncated, "Trailing EXEC should be truncated.");
    }

    private static void AssertBatchSequence(IReadOnlyList<TraceEvent> batch, ref long expectedSequence)
    {
        for (int i = 0; i < batch.Count; i++)
        {
            TestAssert.Equal(expectedSequence++, batch[i].Sequence);
        }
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

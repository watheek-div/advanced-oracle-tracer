using System;
using System.Collections.Generic;
using OracleTracer.Parsing;
using OracleTracer.Tests.Support;

namespace OracleTracer.Tests.Suites.TraceEngine;

internal static class TraceParserCursorSuite
{
    public static void TestAssociatesInterleavedCursors()
    {
        const string trace =
            "PARSING IN CURSOR #201 len=30 dep=0 uid=1 oct=1 lid=1 tim=1 hv=2 ad='0' sqlid='sql_one'\n" +
            "select one_col from synth_a\n" +
            "END OF STMT\n" +
            "PARSING IN CURSOR #202 len=30 dep=0 uid=1 oct=1 lid=1 tim=3 hv=4 ad='0' sqlid='sql_two'\n" +
            "select two_col from synth_b\n" +
            "END OF STMT\n" +
            "EXEC #201:c=1,e=10,p=0,cr=0,cu=0,mis=0,r=1,dep=0,og=1,tim=5\n" +
            "EXEC #202:c=2,e=20,p=0,cr=0,cu=0,mis=0,r=2,dep=0,og=1,tim=6\n" +
            "FETCH #201:c=3,e=30,p=0,cr=0,cu=0,mis=0,r=3,dep=0,og=1,tim=7\n" +
            "FETCH #202:c=4,e=40,p=0,cr=0,cu=0,mis=0,r=4,dep=0,og=1,tim=8\n";

        IReadOnlyList<TraceEvent> events = TraceParser.Parse(trace);
        TestAssert.Equal(8, events.Count);

        AssertCursorEvent(events[4], "201", "sql_one", "select one_col from synth_a", (long?)1);
        AssertCursorEvent(events[5], "202", "sql_two", "select two_col from synth_b", (long?)2);
        AssertCursorEvent(events[6], "201", "sql_one", "select one_col from synth_a", (long?)3);
        AssertCursorEvent(events[7], "202", "sql_two", "select two_col from synth_b", (long?)4);
        TestAssert.Equal("201", events[1].CursorId);
        TestAssert.Equal("sql_one", events[1].SqlId);
        TestAssert.Equal("202", events[3].CursorId);
        TestAssert.Equal("sql_two", events[3].SqlId);
    }

    public static void TestClearsStaleSqlOnCursorReuse()
    {
        const string trace =
            "PARSING IN CURSOR #205 len=32 dep=0 uid=1 oct=1 lid=1 tim=1 hv=2 ad='0' sqlid='old_sql'\n" +
            "select old_col from synth_old\n" +
            "END OF STMT\n" +
            "FETCH #205:c=1,e=11,p=0,cr=0,cu=0,mis=0,r=1,dep=0,og=1,tim=2\n" +
            "PARSING IN CURSOR #205 len=32 dep=0 uid=1 oct=1 lid=1 tim=3 hv=4 ad='0' sqlid='new_sql'\n" +
            "select new_col from synth_new\n" +
            "END OF STMT\n" +
            "FETCH #205:c=2,e=22,p=0,cr=0,cu=0,mis=0,r=2,dep=0,og=1,tim=4\n";

        IReadOnlyList<TraceEvent> events = TraceParser.Parse(trace);
        TestAssert.Equal(6, events.Count);
        TestAssert.Equal("old_sql", events[2].SqlId);
        TestAssert.Equal("select old_col from synth_old", events[2].SqlText);
        TestAssert.Equal("new_sql", events[3].SqlId);
        TestAssert.Equal("select new_col from synth_new", events[3].SqlText);
        TestAssert.Equal("new_sql", events[4].SqlId);
        TestAssert.Equal("select new_col from synth_new", events[4].SqlText);
        TestAssert.Equal("new_sql", events[5].SqlId);
        TestAssert.Equal("select new_col from synth_new", events[5].SqlText);
        TestAssert.Equal("old_sql", events[2].SqlId);
        TestAssert.Equal("select old_col from synth_old", events[2].SqlText);
    }

    public static void TestKeepsRepeatedExecutionsDistinct()
    {
        const string trace =
            "PARSING IN CURSOR #207 len=38 dep=0 uid=1 oct=1 lid=1 tim=1 hv=2 ad='0' sqlid='repeat_sql'\n" +
            "select repeat_col from synth_repeat\n" +
            "END OF STMT\n" +
            "EXEC #207:c=1,e=10,p=0,cr=0,cu=0,mis=0,r=1,dep=0,og=1,tim=2\n" +
            "EXEC #207:c=2,e=20,p=0,cr=0,cu=0,mis=0,r=2,dep=0,og=1,tim=3\n" +
            "FETCH #207:c=3,e=30,p=0,cr=0,cu=0,mis=0,r=3,dep=0,og=1,tim=4\n" +
            "FETCH #207:c=4,e=40,p=0,cr=0,cu=0,mis=0,r=4,dep=0,og=1,tim=5\n";

        IReadOnlyList<TraceEvent> events = TraceParser.Parse(trace);
        TestAssert.Equal(6, events.Count);
        AssertCursorEvent(events[2], "207", "repeat_sql", "select repeat_col from synth_repeat", (long?)1);
        AssertCursorEvent(events[3], "207", "repeat_sql", "select repeat_col from synth_repeat", (long?)2);
        AssertCursorEvent(events[4], "207", "repeat_sql", "select repeat_col from synth_repeat", (long?)3);
        AssertCursorEvent(events[5], "207", "repeat_sql", "select repeat_col from synth_repeat", (long?)4);
        TestAssert.True(events[2].Sequence < events[3].Sequence, "Executions should keep input order.");
        TestAssert.True(events[3].Sequence < events[4].Sequence, "Executions should keep input order.");
        TestAssert.True(events[4].Sequence < events[5].Sequence, "Executions should keep input order.");
        TestAssert.True(events[2].RawText != events[3].RawText, "Repeated executions should retain separate raw text.");
        TestAssert.True(events[4].RawText != events[5].RawText, "Repeated fetches should retain separate raw text.");
        TestAssert.Equal((long?)1, events[2].CpuMicroseconds);
        TestAssert.Equal((long?)2, events[3].CpuMicroseconds);
        TestAssert.Equal((long?)3, events[4].CpuMicroseconds);
        TestAssert.Equal((long?)4, events[5].CpuMicroseconds);
        TestAssert.Equal((long?)10, events[2].ElapsedMicroseconds);
        TestAssert.Equal((long?)20, events[3].ElapsedMicroseconds);
        TestAssert.Equal((long?)30, events[4].ElapsedMicroseconds);
        TestAssert.Equal((long?)40, events[5].ElapsedMicroseconds);
    }

    private static void AssertCursorEvent(
        TraceEvent traceEvent,
        string expectedCursorId,
        string expectedSqlId,
        string expectedSqlText,
        long? expectedRows)
    {
        TestAssert.Equal(expectedCursorId, traceEvent.CursorId);
        TestAssert.Equal(expectedSqlId, traceEvent.SqlId);
        TestAssert.Equal(expectedSqlText, traceEvent.SqlText);
        TestAssert.Equal(expectedRows, traceEvent.Rows);
    }
}

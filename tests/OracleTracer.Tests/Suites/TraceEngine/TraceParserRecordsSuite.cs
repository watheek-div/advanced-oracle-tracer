using System;
using System.Collections.Generic;
using OracleTracer.Parsing;
using OracleTracer.Tests.Support;

namespace OracleTracer.Tests.Suites.TraceEngine;

internal static class TraceParserRecordsSuite
{
    public static void TestRecognizesRecordsAndRetainsRawTextSqlIdAndOrder()
    {
        const string trace =
            "PARSING IN CURSOR #101 len=48 dep=0 uid=7 oct=3 lid=7 tim=1000 hv=11 ad='0' sqlid='sql_a1'\r\n" +
            "select col_a\r\n" +
            "from synth_table_a\r\n" +
            "where id = 1\r\n" +
            "END OF STMT\r\n" +
            "PARSE #101:c=0,e=12,p=0,cr=0,cu=0,mis=0,r=0,dep=0,og=1,tim=1001\r\n" +
            "EXEC #101:c=3,e=41,p=0,cr=0,cu=0,mis=0,r=1,dep=0,og=1,tim=1002\r\n" +
            "FETCH #101:c=1,e=9,p=0,cr=2,cu=0,mis=0,r=0,dep=0,og=1,tim=1003\r\n" +
            "WAIT #101: nam='SQL*Net message from client' ela= 17 driver id=1 #bytes=2 p1=0 p2=0 p3=0 obj#=0 tim=1004\r\n" +
            "ERROR #101: ORA-00001: synthetic unique constraint violated\r\n" +
            "STAT #101 id=1 cnt=5 pid=0 pos=1 obj=0 snap=1\r\n" +
            "CLOSE #101:c=2,e=7,dep=0,type=0,tim=1005\r\n" +
            "XCTEND rlbk=0, rd_only=1, tim=1006\r\n";

        IReadOnlyList<TraceEvent> events = TraceParser.Parse(trace);

        TraceEventKind[] expectedKinds =
        {
            TraceEventKind.ParsingInCursor,
            TraceEventKind.EndOfStmt,
            TraceEventKind.Parse,
            TraceEventKind.Exec,
            TraceEventKind.Fetch,
            TraceEventKind.Wait,
            TraceEventKind.Error,
            TraceEventKind.Stat,
            TraceEventKind.Close,
            TraceEventKind.Xctend
        };

        TestAssert.Equal(expectedKinds.Length, events.Count);
        for (int i = 0; i < events.Count; i++)
        {
            TestAssert.Equal(expectedKinds[i], events[i].Kind);
            TestAssert.Equal((long)i, events[i].Sequence);
            TestAssert.True(!events[i].IsTruncated, "Complete records should not be truncated.");
        }

        TraceEvent parsing = events[0];
        TestAssert.Equal("101", parsing.CursorId);
        TestAssert.Equal("sql_a1", parsing.SqlId);
        TestAssert.Equal("select col_a\r\nfrom synth_table_a\r\nwhere id = 1", parsing.SqlText);
        TestAssert.Equal(
            "PARSING IN CURSOR #101 len=48 dep=0 uid=7 oct=3 lid=7 tim=1000 hv=11 ad='0' sqlid='sql_a1'\r\n" +
            "select col_a\r\n" +
            "from synth_table_a\r\n" +
            "where id = 1",
            parsing.RawText);

        TestAssert.Equal("END OF STMT", events[1].RawText);
        TestAssert.Equal("101", events[1].CursorId);
        TestAssert.Equal("sql_a1", events[1].SqlId);
        TestAssert.Equal("select col_a\r\nfrom synth_table_a\r\nwhere id = 1", events[1].SqlText);

        TestAssert.Equal(
            "PARSE #101:c=0,e=12,p=0,cr=0,cu=0,mis=0,r=0,dep=0,og=1,tim=1001",
            events[2].RawText);
        TestAssert.Equal("101", events[2].CursorId);
        TestAssert.Equal("sql_a1", events[2].SqlId);
        TestAssert.Equal((long?)0, events[2].CpuMicroseconds);
        TestAssert.Equal((long?)12, events[2].ElapsedMicroseconds);
        TestAssert.Equal((long?)0, events[2].Rows);

        TestAssert.Equal("sql_a1", events[3].SqlId);
        TestAssert.Equal((long?)3, events[3].CpuMicroseconds);
        TestAssert.Equal((long?)41, events[3].ElapsedMicroseconds);
        TestAssert.Equal((long?)1, events[3].Rows);

        TestAssert.Equal("sql_a1", events[4].SqlId);
        TestAssert.Equal((long?)1, events[4].CpuMicroseconds);
        TestAssert.Equal((long?)9, events[4].ElapsedMicroseconds);
        TestAssert.Equal((long?)0, events[4].Rows);

        TestAssert.Equal("SQL*Net message from client", events[5].WaitName);
        TestAssert.Equal((long?)17, events[5].ElapsedMicroseconds);
        TestAssert.True(events[5].CpuMicroseconds == null, "WAIT without c= should be unavailable.");
        TestAssert.True(events[5].Rows == null, "WAIT without r= should be unavailable.");

        TestAssert.Equal("101", events[6].CursorId);
        TestAssert.Equal("sql_a1", events[6].SqlId);
        TestAssert.True(events[6].ElapsedMicroseconds == null, "ERROR should not invent elapsed time.");
        TestAssert.True(events[6].CpuMicroseconds == null, "ERROR should not invent CPU time.");
        TestAssert.True(events[6].Rows == null, "ERROR should not invent rows.");

        TestAssert.Equal("101", events[7].CursorId);
        TestAssert.True(events[7].ElapsedMicroseconds == null, "STAT should not invent elapsed time.");
        TestAssert.True(events[7].CpuMicroseconds == null, "STAT should not invent CPU time.");
        TestAssert.True(events[7].Rows == null, "STAT should not invent rows.");

        TestAssert.Equal("101", events[8].CursorId);
        TestAssert.Equal((long?)2, events[8].CpuMicroseconds);
        TestAssert.Equal((long?)7, events[8].ElapsedMicroseconds);
        TestAssert.True(events[8].Rows == null, "CLOSE without r= should be unavailable.");

        TestAssert.True(events[9].CursorId == null, "XCTEND should not have a cursor id.");
        TestAssert.True(events[9].ElapsedMicroseconds == null, "XCTEND should not invent elapsed time.");
        TestAssert.True(events[9].CpuMicroseconds == null, "XCTEND should not invent CPU time.");
        TestAssert.True(events[9].Rows == null, "XCTEND should not invent rows.");
        TestAssert.Equal("XCTEND rlbk=0, rd_only=1, tim=1006", events[9].RawText);
    }

    public static void TestParsesMetricsAndDistinguishesUnavailableFromZero()
    {
        const string trace =
            "PARSING IN CURSOR #303 len=21 dep=0 uid=1 oct=1 lid=1 tim=1 hv=2 ad='0' sqlid='zero_test'\n" +
            "select 1 from dual\n" +
            "END OF STMT\n" +
            "PARSE #303:c=0,e=0,p=0,cr=0,cu=0,mis=0,r=0,dep=0,og=1,tim=2\n" +
            "EXEC #303:e=25,c=7,r=0\n" +
            "FETCH #303:c=0,e=0,p=0,cr=0,cu=0,mis=0,dep=0,og=1,tim=3\n" +
            "FETCH #303:c=5\n" +
            "WAIT #303: nam='synthetic wait' ela= 0\n" +
            "CLOSE #303:c=0,e=0\n" +
            "XCTEND rlbk=0, rd_only=1, tim=4\n";

        IReadOnlyList<TraceEvent> events = TraceParser.Parse(trace);
        TraceEvent parse = events[2];
        TestAssert.Equal((long?)0, parse.ElapsedMicroseconds);
        TestAssert.Equal((long?)0, parse.CpuMicroseconds);
        TestAssert.Equal((long?)0, parse.Rows);

        TraceEvent exec = events[3];
        TestAssert.Equal((long?)25, exec.ElapsedMicroseconds);
        TestAssert.Equal((long?)7, exec.CpuMicroseconds);
        TestAssert.Equal((long?)0, exec.Rows);

        TraceEvent fetchMissingRows = events[4];
        TestAssert.Equal((long?)0, fetchMissingRows.ElapsedMicroseconds);
        TestAssert.Equal((long?)0, fetchMissingRows.CpuMicroseconds);
        TestAssert.True(fetchMissingRows.Rows == null, "Missing r= should be unavailable, not zero.");

        TraceEvent fetchMissingElapsed = events[5];
        TestAssert.True(fetchMissingElapsed.ElapsedMicroseconds == null, "Missing e= should be unavailable, not zero.");
        TestAssert.Equal((long?)5, fetchMissingElapsed.CpuMicroseconds);
        TestAssert.True(fetchMissingElapsed.Rows == null, "Missing r= should be unavailable, not zero.");

        TraceEvent wait = events[6];
        TestAssert.Equal((long?)0, wait.ElapsedMicroseconds);
        TestAssert.True(wait.CpuMicroseconds == null, "Missing c= on WAIT should be unavailable.");
        TestAssert.True(wait.Rows == null, "Missing r= on WAIT should be unavailable.");
        TestAssert.Equal("synthetic wait", wait.WaitName);

        TraceEvent close = events[7];
        TestAssert.Equal((long?)0, close.CpuMicroseconds);
        TestAssert.Equal((long?)0, close.ElapsedMicroseconds);
        TestAssert.True(close.Rows == null, "Missing r= on CLOSE should be unavailable.");

        TraceEvent xctend = events[8];
        TestAssert.True(xctend.ElapsedMicroseconds == null, "XCTEND e= should be unavailable.");
        TestAssert.True(xctend.CpuMicroseconds == null, "XCTEND c= should be unavailable.");
        TestAssert.True(xctend.Rows == null, "XCTEND r= should be unavailable.");
    }
}

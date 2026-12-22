using System;
using System.Collections.Generic;
using OracleTracer.Parsing;
using OracleTracer.Tests.Support;

namespace OracleTracer.Tests.Suites.TraceEngine;

internal static class TraceParserSyntaxRegressionSuite
{
    public static void TestMultilineSqlKeywordsStaySqlUntilEndOfStmt()
    {
        const string expectedSql =
            "DECLARE\r\n" +
            "  rec synth_tab%ROWTYPE;\n" +
            "BEGIN\r\n" +
            "  SELECT col_a\r\n" +
            "  FROM synth_tab\r\n" +
            "  FETCH FIRST 10 ROWS ONLY;\r\n" +
            "  FETCH NEXT 5 ROWS ONLY\n" +
            "  FETCH c INTO rec;\r\n" +
            "  CLOSE c;\r\n" +
            "  EXEC synth_proc;\r\n" +
            "  WAIT\r\n" +
            "  ERROR\r\n" +
            "  STAT\r\n" +
            "  PARSING IN CURSOR\r\n" +
            "  XCTEND rlbk=9\r\n" +
            "END;";

        const string header =
            "PARSING IN CURSOR #601 len=250 dep=0 uid=1 oct=47 lid=1 tim=10 hv=20 ad='0' sqlid='multiline_sql'";

        const string trace =
            header + "\r\n" +
            expectedSql + "\r\n" +
            "END OF STMT\r\n" +
            "EXEC #601:c=4,e=15,p=0,cr=1,cu=0,mis=0,r=1,dep=0,og=1,tim=11\r\n";

        IReadOnlyList<TraceEvent> whole = TraceParser.Parse(trace);
        TestAssert.Equal(3, whole.Count);

        TestAssert.Equal(TraceEventKind.ParsingInCursor, whole[0].Kind);
        TestAssert.True(!whole[0].IsTruncated, "Multiline SQL closed by END OF STMT should not be truncated.");
        TestAssert.Equal("601", whole[0].CursorId);
        TestAssert.Equal("multiline_sql", whole[0].SqlId);
        TestAssert.Equal(expectedSql, whole[0].SqlText);
        TestAssert.Equal(header + "\r\n" + expectedSql, whole[0].RawText);

        TestAssert.Equal(TraceEventKind.EndOfStmt, whole[1].Kind);
        TestAssert.Equal("601", whole[1].CursorId);
        TestAssert.Equal("multiline_sql", whole[1].SqlId);
        TestAssert.Equal(expectedSql, whole[1].SqlText);

        TestAssert.Equal(TraceEventKind.Exec, whole[2].Kind);
        TestAssert.Equal("601", whole[2].CursorId);
        TestAssert.Equal("multiline_sql", whole[2].SqlId);
        TestAssert.Equal(expectedSql, whole[2].SqlText);
        TestAssert.Equal((long?)4, whole[2].CpuMicroseconds);
        TestAssert.Equal((long?)15, whole[2].ElapsedMicroseconds);
        TestAssert.Equal((long?)1, whole[2].Rows);

        int[] chunkSizes = { 1, 2, 3, 5, 13, 37 };
        for (int i = 0; i < chunkSizes.Length; i++)
        {
            IReadOnlyList<TraceEvent> chunked = ParseInChunks(trace, chunkSizes[i]);
            AssertSameEvents(whole, chunked);
        }
    }

    public static void TestRequiresValidTraceRecordSyntaxAndKeepsRealXctend()
    {
        string[] invalidLines =
        {
            "PARSING IN CURSOR len=10 sqlid='no_cursor'",
            "PARSING IN CURSOR #abc len=10 sqlid='alpha_cursor'",
            "PARSING IN CURSOR #701",
            "PARSING IN CURSOR #701 prose without fields",
            "PARSING IN CURSOR #701 123=456",
            "PARSE #abc:c=1,e=2",
            "PARSE#701:c=1,e=2",
            "PARSE #701 c=1,e=2",
            "PARSE #701:",
            "PARSE #701: not a field",
            "EXEC #701a:c=1,e=2",
            "EXEC synth_proc;",
            "FETCH FIRST 10 ROWS ONLY",
            "FETCH c INTO rec;",
            "WAIT #701 nam='missing colon' ela= 5",
            "WAIT #abc: nam='alpha' ela= 5",
            "WAIT #701: free text",
            "ERROR #701:",
            "ERROR #701:   ",
            "ERROR #abc: ORA-00001: bad cursor",
            "ERROR ORA-00001: missing cursor",
            "STAT #701",
            "STAT #701:id=1 cnt=2",
            "STAT #abc id=1 cnt=2",
            "STAT id=1 cnt=2",
            "CLOSE c;",
            "CLOSE #701;",
            "CLOSE #701",
            "XCTEND",
            "XCTEND foo",
            "XCTEND rlbk=",
            "XCTEND rlbk=2",
            "XCTEND rlbk=01",
            "XCTEND rlbk=0 extra",
            "XCTEND rlbk=0, foo=1",
            "XCTEND rlbk=0, rd_only=2",
            "XCTEND rlbk=0, rd_only=1, tim=abc",
            "XCTEND rlbk=0,",
            "XCTEND rlbk=0, rd_only=1, rd_only=0",
            "XCTEND rlbk=0, tim=1, tim=2",
            "END OF STMT;",
            "END OF STMT extra"
        };

        string[] validLines =
        {
            "XCTEND rlbk=0, rd_only=1, tim=9001",
            "XCTEND rlbk=1, rd_only=0",
            "XCTEND rlbk=0",
            "XCTEND rlbk=0, tim=9002",
            "WAIT #0: nam='synthetic idle wait' ela= 12",
            "STAT #702 id=1 cnt=3 pid=0 pos=1 obj=0 snap=1",
            "ERROR #702:err=1 tim=9003",
            "ERROR #702: ORA-00003: synthetic c=9 e=8 r=7 ela=6",
            "PARSE #702:c=0,e=1,r=0"
        };

        string trace = string.Join("\n", invalidLines) + "\n" + string.Join("\n", validLines) + "\n";

        IReadOnlyList<TraceEvent> ignored = TraceParser.Parse(trace);
        TestAssert.Equal(validLines.Length, ignored.Count);

        TraceEventKind[] expectedKinds =
        {
            TraceEventKind.Xctend,
            TraceEventKind.Xctend,
            TraceEventKind.Xctend,
            TraceEventKind.Xctend,
            TraceEventKind.Wait,
            TraceEventKind.Stat,
            TraceEventKind.Error,
            TraceEventKind.Error,
            TraceEventKind.Parse
        };

        for (int i = 0; i < expectedKinds.Length; i++)
        {
            TestAssert.Equal(expectedKinds[i], ignored[i].Kind);
            TestAssert.Equal(validLines[i], ignored[i].RawText);
        }

        for (int i = 0; i < 4; i++)
        {
            TestAssert.True(ignored[i].CursorId == null, "XCTEND should not carry a cursor id.");
            TestAssert.True(ignored[i].SqlId == null, "XCTEND should not carry a sql id.");
            TestAssert.True(ignored[i].SqlText == null, "XCTEND should not carry sql text.");
            TestAssert.True(ignored[i].ElapsedMicroseconds == null, "XCTEND should not invent elapsed time.");
            TestAssert.True(ignored[i].CpuMicroseconds == null, "XCTEND should not invent CPU time.");
            TestAssert.True(ignored[i].Rows == null, "XCTEND should not invent rows.");
        }

        TestAssert.Equal("0", ignored[4].CursorId);
        TestAssert.Equal("synthetic idle wait", ignored[4].WaitName);
        TestAssert.Equal((long?)12, ignored[4].ElapsedMicroseconds);

        TestAssert.Equal("702", ignored[5].CursorId);
        TestAssert.True(ignored[5].ElapsedMicroseconds == null, "STAT should not invent elapsed time.");

        TestAssert.Equal("702", ignored[7].CursorId);
        TestAssert.True(ignored[7].ElapsedMicroseconds == null, "ERROR should not invent elapsed time.");
        TestAssert.True(ignored[7].CpuMicroseconds == null, "ERROR should not invent CPU time.");
        TestAssert.True(ignored[7].Rows == null, "ERROR should not invent rows.");

        var parserWithUnknowns = new TraceParser(includeUnknownEvents: true);
        var withUnknowns = new List<TraceEvent>();
        withUnknowns.AddRange(parserWithUnknowns.Feed(trace));
        withUnknowns.AddRange(parserWithUnknowns.Flush());

        TestAssert.Equal(invalidLines.Length + validLines.Length, withUnknowns.Count);
        for (int i = 0; i < invalidLines.Length; i++)
        {
            TestAssert.Equal(TraceEventKind.Unknown, withUnknowns[i].Kind);
            TestAssert.Equal(invalidLines[i], withUnknowns[i].RawText);
        }
    }

    public static void TestQuotedFieldsDoNotLeakFakeWaitMetricsOrSqlId()
    {
        const string trace =
            "WAIT #801: nam='synthetic ela= 999 c= 88 r= 77 e= 66' ela= 17 driver id=1 #bytes=2 p1=0 p2=0 p3=0 obj#=0 tim=100\r\n" +
            "WAIT #801: nam='synthetic ela= 555 c= 44 r= 33 e= 22'\r\n" +
            "WAIT #801: nam='synthetic' p1text='ela= 777' ela= 23\r\n" +
            "WAIT #801: nam='' ela= 5\r\n" +
            "PARSING IN CURSOR #802 len=18 dep=0 uid=1 oct=3 lid=1 tim=1 hv=2 ad='sqlid=fake_id' sqlid='real_sql_id'\r\n" +
            "select synth_col from synth_t\r\n" +
            "END OF STMT\r\n" +
            "WAIT #802: nam='synthetic #999 ela= 444' ela= 19\r\n" +
            "WAIT #802: nam='unclosed ela= 888 c= 11";

        IReadOnlyList<TraceEvent> whole = TraceParser.Parse(trace);
        TestAssert.Equal(8, whole.Count);

        TraceEvent waitWithEmbeddedFakes = whole[0];
        TestAssert.Equal(TraceEventKind.Wait, waitWithEmbeddedFakes.Kind);
        TestAssert.Equal("801", waitWithEmbeddedFakes.CursorId);
        TestAssert.Equal("synthetic ela= 999 c= 88 r= 77 e= 66", waitWithEmbeddedFakes.WaitName);
        TestAssert.Equal((long?)17, waitWithEmbeddedFakes.ElapsedMicroseconds);
        TestAssert.True(waitWithEmbeddedFakes.CpuMicroseconds == null, "Quoted c= inside WAIT name must be ignored.");
        TestAssert.True(waitWithEmbeddedFakes.Rows == null, "Quoted r= inside WAIT name must be ignored.");

        TraceEvent waitOnlyEmbeddedFakes = whole[1];
        TestAssert.Equal("synthetic ela= 555 c= 44 r= 33 e= 22", waitOnlyEmbeddedFakes.WaitName);
        TestAssert.True(waitOnlyEmbeddedFakes.ElapsedMicroseconds == null, "Quoted ela= inside WAIT name must be ignored when real ela= is absent.");
        TestAssert.True(waitOnlyEmbeddedFakes.CpuMicroseconds == null, "Quoted c= inside WAIT name must be ignored.");
        TestAssert.True(waitOnlyEmbeddedFakes.Rows == null, "Quoted r= inside WAIT name must be ignored.");

        TraceEvent waitWithQuotedP1Text = whole[2];
        TestAssert.Equal("synthetic", waitWithQuotedP1Text.WaitName);
        TestAssert.Equal((long?)23, waitWithQuotedP1Text.ElapsedMicroseconds);

        TraceEvent waitWithEmptyName = whole[3];
        TestAssert.Equal(string.Empty, waitWithEmptyName.WaitName);
        TestAssert.Equal((long?)5, waitWithEmptyName.ElapsedMicroseconds);

        TraceEvent parsing = whole[4];
        TestAssert.Equal("802", parsing.CursorId);
        TestAssert.Equal("real_sql_id", parsing.SqlId);

        TraceEvent waitWithEmbeddedHash = whole[6];
        TestAssert.Equal("802", waitWithEmbeddedHash.CursorId);
        TestAssert.Equal("real_sql_id", waitWithEmbeddedHash.SqlId);
        TestAssert.Equal("synthetic #999 ela= 444", waitWithEmbeddedHash.WaitName);
        TestAssert.Equal((long?)19, waitWithEmbeddedHash.ElapsedMicroseconds);

        TraceEvent truncatedWait = whole[7];
        TestAssert.True(truncatedWait.IsTruncated, "WAIT without trailing newline should flush as truncated.");
        TestAssert.Equal("802", truncatedWait.CursorId);
        TestAssert.Equal("unclosed ela= 888 c= 11", truncatedWait.WaitName);
        TestAssert.True(truncatedWait.ElapsedMicroseconds == null, "Unclosed quoted ela= must not be parsed as elapsed time.");
        TestAssert.True(truncatedWait.CpuMicroseconds == null, "Unclosed quoted c= must not be parsed as CPU time.");

        int[] chunkSizes = { 1, 2, 4, 9, 29 };
        for (int i = 0; i < chunkSizes.Length; i++)
        {
            IReadOnlyList<TraceEvent> chunked = ParseInChunks(trace, chunkSizes[i]);
            AssertSameEvents(whole, chunked);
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

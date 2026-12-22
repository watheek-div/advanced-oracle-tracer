using System;
using System.Collections.Generic;
using OracleTracer.Parsing;
using OracleTracer.Tests.Support;

namespace OracleTracer.Tests.Suites.TraceEngine;

internal static class TraceParserBindSuite
{
    public static void TestAssociatesBindValuesWithIndividualExecsAndPreservesSqlAndRaw()
    {
        const string parseHeader = "PARSING IN CURSOR #1101 len=96 dep=0 uid=1 oct=1 lid=1 tim=1 hv=2 ad='0' sqlid='bind_sql'";
        const string sql = "select bind_col from synth_bind where id = :id and name = :name and created = :created";
        const string trace =
            parseHeader + "\n" +
            sql + "\n" +
            "END OF STMT\n" +
            "PARSE #1101:c=1,e=2,p=0,cr=0,cu=0,mis=0,r=0,dep=0,og=1,tim=3\n" +
            "BINDS #1101:\n" +
            " bind 0: dty=2 mxl=22(22) mal=00 scl=00 pre=00 acflg=03 oacflg=00 oacfl2=0 size=24 offset=0\n" +
            "   bfp=0000000000000000 bln=22 avl=04 flg=02\n" +
            "   value=42\n" +
            " bind 1: dty=1 mxl=64(30) mal=00 scl=00 pre=00 acflg=13 oacflg=08 oacfl2=1 size=64 offset=0\n" +
            "   bfp=0000000000000001 bln=64 avl=20 flg=00\n" +
            "   value=\"synthetic value\"\n" +
            " bind 2: dty=12 mxl=07(07) mal=00 scl=00 pre=00 acflg=00 oacflg=00 oacfl2=0 size=0 offset=0\n" +
            "   bfp=0000000000000002 bln=07 avl=07 flg=00\n" +
            "   value=120119123456789\n" +
            "EXEC #1101:c=5,e=50,r=1,tim=4\n";

        IReadOnlyList<TraceEvent> events = TraceParser.Parse(trace);
        TestAssert.Equal(4, events.Count);
        TraceEvent parse = events[2];
        TraceEvent exec = events[3];

        TestAssert.Equal(TraceEventKind.ParsingInCursor, events[0].Kind);
        TestAssert.True(!events[0].IsTruncated, "Complete parse record should not be truncated.");
        TestAssert.Equal(0, events[0].Binds.Count);
        TestAssert.Equal(TraceEventKind.EndOfStmt, events[1].Kind);
        TestAssert.Equal("END OF STMT", events[1].RawText);
        TestAssert.Equal(0, events[1].Binds.Count);
        TestAssert.Equal(TraceEventKind.Parse, parse.Kind);
        TestAssert.Equal(0, parse.Binds.Count);
        TestAssert.Equal(sql, parse.SqlText);
        TestAssert.Equal(TraceEventKind.Exec, exec.Kind);
        TestAssert.Equal("bind_sql", exec.SqlId);
        TestAssert.Equal(sql, exec.SqlText);
        TestAssert.Equal("EXEC #1101:c=5,e=50,r=1,tim=4", exec.RawText);
        TestAssert.Equal(3, exec.Binds.Count);

        TraceBind number = exec.Binds[0];
        TestAssert.Equal(0, number.Position);
        TestAssert.True(number.Name == null, "Unnamed binds should not invent a name.");
        TestAssert.Equal("NUMBER", number.OracleType);
        TestAssert.Equal((int?)2, number.OracleTypeCode);
        TestAssert.Equal("42", number.Value);
        TestAssert.True(!number.IsNull && !number.IsMissing && !number.IsEmpty && !number.IsTruncated, "Number bind should be a complete value.");
        TestAssert.Equal(TraceBindValueState.Value, number.ValueState);
        TestAssert.Equal(
            " bind 0: dty=2 mxl=22(22) mal=00 scl=00 pre=00 acflg=03 oacflg=00 oacfl2=0 size=24 offset=0\n" +
            "   bfp=0000000000000000 bln=22 avl=04 flg=02\n" +
            "   value=42",
            number.RawText);

        TraceBind text = exec.Binds[1];
        TestAssert.Equal(1, text.Position);
        TestAssert.True(text.Name == null, "Unnamed text bind should not invent a name.");
        TestAssert.Equal("VARCHAR2", text.OracleType);
        TestAssert.Equal((int?)1, text.OracleTypeCode);
        TestAssert.Equal("synthetic value", text.Value);
        TestAssert.True(!text.IsNull && !text.IsMissing && !text.IsEmpty && !text.IsTruncated, "Text bind should be a complete value.");
        TestAssert.Equal(TraceBindValueState.Value, text.ValueState);
        TestAssert.Equal(
            " bind 1: dty=1 mxl=64(30) mal=00 scl=00 pre=00 acflg=13 oacflg=08 oacfl2=1 size=64 offset=0\n" +
            "   bfp=0000000000000001 bln=64 avl=20 flg=00\n" +
            "   value=\"synthetic value\"",
            text.RawText);

        TraceBind date = exec.Binds[2];
        TestAssert.Equal(2, date.Position);
        TestAssert.True(date.Name == null, "Unnamed date bind should not invent a name.");
        TestAssert.Equal("DATE", date.OracleType);
        TestAssert.Equal((int?)12, date.OracleTypeCode);
        TestAssert.Equal("120119123456789", date.Value);
        TestAssert.True(!date.IsNull && !date.IsMissing && !date.IsEmpty && !date.IsTruncated, "Date bind should be a complete value.");
        TestAssert.Equal(TraceBindValueState.Value, date.ValueState);
        TestAssert.Equal(
            " bind 2: dty=12 mxl=07(07) mal=00 scl=00 pre=00 acflg=00 oacflg=00 oacfl2=0 size=0 offset=0\n" +
            "   bfp=0000000000000002 bln=07 avl=07 flg=00\n" +
            "   value=120119123456789",
            date.RawText);

        TestAssert.Equal(parseHeader + "\n" + sql, events[0].RawText);
        TestAssert.Equal(sql, events[0].SqlText);
    }

    public static void TestDistinguishesNullMissingEmptyAndTruncatedBinds()
    {
        const string trace =
            "BINDS #1201:\n" +
            " bind 0: dty=1 mxl=32(00) mal=00 scl=00 pre=00 acflg=01 oacflg=13 oacfl2=0 size=32 offset=0\n" +
            "   bfp=0000000000000010 bln=32 avl=00 flg=01\n" +
            " bind 1: dty=2 mxl=22(22) mal=00 scl=00 pre=00 acflg=03 oacflg=00 oacfl2=0 size=24 offset=0\n" +
            "   bfp=0000000000000011 bln=22 avl=00 flg=01\n" +
            "   value=\n" +
            " bind 2: dty=1 mxl=32(00) mal=00 scl=00 pre=00 acflg=13 oacflg=08 oacfl2=1 size=32 offset=0\n" +
            "   bfp=0000000000000012 bln=32 avl=00 flg=00\n" +
            "   value=\"\"\n" +
            " bind 3: dty=2 mxl=22(22) mal=00 scl=00 pre=00 acflg=03 oacflg=00 oacfl2=0 size=24 offset=0\n" +
            "   bfp=0000000000000013 bln=22 avl=04 flg=02\n" +
            " bind 4: dty=1 mxl=64(32) mal=00 scl=00 pre=00 acflg=13 oacflg=08 oacfl2=1 size=64 offset=0\n" +
            "   bfp=0000000000000014 bln=64 avl=20 flg=00\n" +
            "   value=\"partial\n" +
            " bind 5: dty=2 mxl=22(22) mal=00 scl=00 pre=00 acflg=03 oacflg=00 oacfl2=0 size=24 offset=0\n" +
            "   bfp=0000000000000015 bln=22 avl=04 flg=02\n" +
            "   value=NULL\n" +
            "EXEC #1201:c=1,e=2,r=0\n";

        IReadOnlyList<TraceEvent> events = TraceParser.Parse(trace);
        TestAssert.Equal(1, events.Count);
        IReadOnlyList<TraceBind> binds = events[0].Binds;
        TestAssert.Equal(6, binds.Count);

        TraceBind nullByMetadata = binds[0];
        TestAssert.True(nullByMetadata.IsNull, "Null metadata should identify a null bind.");
        TestAssert.True(!nullByMetadata.IsMissing, "Null bind should not be missing.");
        TestAssert.True(nullByMetadata.Value == null, "Null bind should not have a value.");
        TestAssert.Equal(TraceBindValueState.Null, nullByMetadata.ValueState);

        TraceBind nullByMarker = binds[1];
        TestAssert.True(nullByMarker.IsNull, "Empty value= marker should identify a null bind.");
        TestAssert.True(nullByMarker.Value == null, "Empty value= marker should have no value.");

        TraceBind empty = binds[2];
        TestAssert.True(empty.IsEmpty, "Explicit empty quoted value should be empty.");
        TestAssert.True(!empty.IsNull && !empty.IsMissing, "Empty bind is neither null nor missing.");
        TestAssert.Equal(string.Empty, empty.Value);
        TestAssert.Equal(TraceBindValueState.Empty, empty.ValueState);

        TraceBind missing = binds[3];
        TestAssert.True(missing.IsMissing, "Bind without value line should be missing.");
        TestAssert.True(!missing.IsNull && !missing.IsEmpty, "Missing bind is neither null nor empty.");
        TestAssert.True(missing.Value == null, "Missing bind should not invent a value.");
        TestAssert.Equal(TraceBindValueState.Missing, missing.ValueState);

        TraceBind truncated = binds[4];
        TestAssert.True(truncated.IsTruncated, "Unclosed quoted value should be truncated.");
        TestAssert.Equal("partial", truncated.Value);
        TestAssert.True(!truncated.IsMissing && !truncated.IsNull, "Truncated bind still has a partial value.");

        TraceBind nullToken = binds[5];
        TestAssert.True(nullToken.IsNull, "NULL marker should identify a null bind.");
        TestAssert.True(nullToken.Value == null, "NULL marker should have no value.");
    }

    public static void TestConsumesAndClearsBindsOnRepeatedExecutionsAndReuse()
    {
        const string trace =
            "PARSING IN CURSOR #1301 len=31 dep=0 uid=1 oct=1 lid=1 tim=1 hv=2 ad='0' sqlid='reuse_sql'\n" +
            "select reuse_col from synth_reuse\n" +
            "END OF STMT\n" +
            "BINDS #1301:\n" +
            " bind 0: dty=2 mxl=22(22) mal=00 scl=00 pre=00 acflg=03 oacflg=00 oacfl2=0 size=24 offset=0\n" +
            "   bfp=0000000000000020 bln=22 avl=02 flg=02\n" +
            "   value=11\n" +
            "EXEC #1301:c=1,e=2,r=1\n" +
            "EXEC #1301:c=2,e=3,r=1\n" +
            "BINDS #1301:\n" +
            " bind 0: dty=2 mxl=22(22) mal=00 scl=00 pre=00 acflg=03 oacflg=00 oacfl2=0 size=24 offset=0\n" +
            "   bfp=0000000000000021 bln=22 avl=02 flg=02\n" +
            "   value=22\n" +
            "EXEC #1301:c=3,e=4,r=1\n" +
            "BINDS #1301:\n" +
            " bind 0: dty=2 mxl=22(22) mal=00 scl=00 pre=00 acflg=03 oacflg=00 oacfl2=0 size=24 offset=0\n" +
            "   bfp=0000000000000022 bln=22 avl=02 flg=02\n" +
            "   value=33\n" +
            "PARSING IN CURSOR #1301 len=35 dep=0 uid=1 oct=1 lid=1 tim=2 hv=3 ad='0' sqlid='reparse_sql'\n" +
            "select reparse_col from synth_reparse\n" +
            "END OF STMT\n" +
            "EXEC #1301:c=4,e=5,r=1\n" +
            "BINDS #1301:\n" +
            " bind 0: dty=2 mxl=22(22) mal=00 scl=00 pre=00 acflg=03 oacflg=00 oacfl2=0 size=24 offset=0\n" +
            "   bfp=0000000000000023 bln=22 avl=02 flg=02\n" +
            "   value=44\n" +
            "CLOSE #1301:c=0,e=1,dep=0,type=0,tim=3\n" +
            "EXEC #1301:c=5,e=6,r=1\n";

        IReadOnlyList<TraceEvent> events = TraceParser.Parse(trace);
        List<TraceEvent> execs = EventsOfKind(events, TraceEventKind.Exec);
        TestAssert.Equal(5, execs.Count);

        TestAssert.Equal(1, execs[0].Binds.Count);
        TestAssert.Equal("11", execs[0].Binds[0].Value);

        TestAssert.Equal(0, execs[1].Binds.Count);

        TestAssert.Equal(1, execs[2].Binds.Count);
        TestAssert.Equal("22", execs[2].Binds[0].Value);

        TestAssert.Equal(0, execs[3].Binds.Count);
        TestAssert.Equal("reparse_sql", execs[3].SqlId);

        TestAssert.Equal(0, execs[4].Binds.Count);
        TestAssert.True(execs[4].SqlId == null, "Closed cursor must not retain SQL after close.");

        TestAssert.Equal(1, execs[0].Binds.Count);
        TestAssert.Equal("11", execs[0].Binds[0].Value);
        TestAssert.Equal("22", execs[2].Binds[0].Value);
    }

    public static void TestAssociatesInterleavedCursorBinds()
    {
        const string trace =
            "PARSING IN CURSOR #1401 len=26 dep=0 uid=1 oct=1 lid=1 tim=1 hv=2 ad='0' sqlid='inter_a'\n" +
            "select a_col from synth_a\n" +
            "END OF STMT\n" +
            "PARSING IN CURSOR #1402 len=26 dep=0 uid=1 oct=1 lid=1 tim=2 hv=3 ad='0' sqlid='inter_b'\n" +
            "select b_col from synth_b\n" +
            "END OF STMT\n" +
            "BINDS #1401:\n" +
            " bind 0: dty=1 mxl=32(05) mal=00 scl=00 pre=00 acflg=13 oacflg=08 oacfl2=1 size=32 offset=0\n" +
            "   bfp=0000000000000030 bln=32 avl=05 flg=00\n" +
            "   value=\"alpha\"\n" +
            "BINDS #1402:\n" +
            " bind 0: dty=2 mxl=22(22) mal=00 scl=00 pre=00 acflg=03 oacflg=00 oacfl2=0 size=24 offset=0\n" +
            "   bfp=0000000000000031 bln=22 avl=02 flg=02\n" +
            "   value=77\n" +
            "EXEC #1402:c=2,e=20,r=1\n" +
            "EXEC #1401:c=1,e=10,r=1\n" +
            "BINDS #1401:\n" +
            " bind 0: dty=1 mxl=32(04) mal=00 scl=00 pre=00 acflg=13 oacflg=08 oacfl2=1 size=32 offset=0\n" +
            "   bfp=0000000000000032 bln=32 avl=04 flg=00\n" +
            "   value=\"beta\"\n" +
            "EXEC #1401:c=3,e=30,r=1\n" +
            "EXEC #1402:c=4,e=40,r=1\n";

        IReadOnlyList<TraceEvent> events = TraceParser.Parse(trace);
        List<TraceEvent> execs = EventsOfKind(events, TraceEventKind.Exec);
        TestAssert.Equal(4, execs.Count);

        TestAssert.Equal("1402", execs[0].CursorId);
        TestAssert.Equal("inter_b", execs[0].SqlId);
        TestAssert.Equal(1, execs[0].Binds.Count);
        TestAssert.Equal("77", execs[0].Binds[0].Value);

        TestAssert.Equal("1401", execs[1].CursorId);
        TestAssert.Equal("inter_a", execs[1].SqlId);
        TestAssert.Equal(1, execs[1].Binds.Count);
        TestAssert.Equal("alpha", execs[1].Binds[0].Value);

        TestAssert.Equal("1401", execs[2].CursorId);
        TestAssert.Equal(1, execs[2].Binds.Count);
        TestAssert.Equal("beta", execs[2].Binds[0].Value);

        TestAssert.Equal("1402", execs[3].CursorId);
        TestAssert.Equal(0, execs[3].Binds.Count);
    }

    public static void TestBindsSupportNamesAlternateSyntaxAndStreamingChunksAndEof()
    {
        const string trace =
            "PARSING IN CURSOR #1501 len=26 dep=0 uid=1 oct=1 lid=1 tim=1 hv=2 ad='0' sqlid='chunk_bind'\r\n" +
            "select c_col from synth_c\r\n" +
            "END OF STMT\r\n" +
            "BINDS #1501:\r\n" +
            " bind 0: name='p_id' dty=2 mxl=22(22) mal=00 scl=00 pre=00 acflg=03 oacflg=00 oacfl2=0 size=24 offset=0\r\n" +
            "   bfp=0000000000000040 bln=22 avl=02 flg=02\r\n" +
            "   value=9\r\n" +
            " Bind#1\r\n" +
            "  oacdty=01 mxl=32(05) mxlc=00 mal=00 scl=00 pre=00 acflg=03 oacflg=00 fl2=0001 frm=00 csi=00 siz=32 off=0\r\n" +
            "  kxsbbbfp=0000000000000041 bln=32 avl=05 flg=00\r\n" +
            "  value=\"named\"\r\n" +
            "EXEC #1501:c=5,e=50,r=1\r\n";

        IReadOnlyList<TraceEvent> whole = TraceParser.Parse(trace);
        TestAssert.Equal(3, whole.Count);
        TraceEvent exec = whole[2];
        TestAssert.Equal(2, exec.Binds.Count);
        TestAssert.Equal("p_id", exec.Binds[0].Name);
        TestAssert.Equal("NUMBER", exec.Binds[0].OracleType);
        TestAssert.Equal("9", exec.Binds[0].Value);
        TestAssert.Equal(1, exec.Binds[1].Position);
        TestAssert.Equal("VARCHAR2", exec.Binds[1].OracleType);
        TestAssert.Equal("named", exec.Binds[1].Value);

        int[] chunkSizes = { 1, 2, 3, 5, 17, 64 };
        for (int i = 0; i < chunkSizes.Length; i++)
        {
            IReadOnlyList<TraceEvent> chunked = ParseInChunks(trace, chunkSizes[i]);
            AssertSameEvents(whole, chunked);
        }

        const string eofTrace =
            "BINDS #1502:\n" +
            " bind 0: dty=1 mxl=32(04) mal=00 scl=00 pre=00 acflg=13 oacflg=08 oacfl2=1 size=32 offset=0\n" +
            "   bfp=0000000000000042 bln=32 avl=04 flg=00\n" +
            "   value=\"tail\"\n" +
            "EXEC #1502:c=1,e=2,r=0";
        IReadOnlyList<TraceEvent> eof = TraceParser.Parse(eofTrace);
        TestAssert.Equal(1, eof.Count);
        TestAssert.Equal(TraceEventKind.Exec, eof[0].Kind);
        TestAssert.True(eof[0].IsTruncated, "Final record without newline should be truncated.");
        TestAssert.Equal(1, eof[0].Binds.Count);
        TestAssert.Equal("tail", eof[0].Binds[0].Value);

        var unknownParser = new TraceParser(includeUnknownEvents: true);
        var withUnknown = new List<TraceEvent>();
        withUnknown.AddRange(unknownParser.Feed(
            "BINDS #1503:\n" +
            " bind 0: dty=2 mxl=22(22) mal=00 scl=00 pre=00 acflg=03 oacflg=00 oacfl2=0 size=24 offset=0\n" +
            "   bfp=0000000000000043 bln=22 avl=02 flg=02\n" +
            "   value=5\n" +
            "EXEC #1503:c=1,e=2,r=0\n"));
        withUnknown.AddRange(unknownParser.Flush());
        TestAssert.Equal(1, withUnknown.Count);
        TestAssert.Equal(TraceEventKind.Exec, withUnknown[0].Kind);
        TestAssert.Equal(1, withUnknown[0].Binds.Count);
        TestAssert.Equal("5", withUnknown[0].Binds[0].Value);
    }

    public static void TestOracle11gSeparateMetadataLinesAndQuotedNullAndNoReuseLeakage()
    {
        const string trace =
            "PARSING IN CURSOR #1601 len=36 dep=0 uid=1 oct=3 lid=1 tim=1 hv=2 ad='0' sqlid='b11g_sql'\r\n" +
            "select c from synth_11g where k = :k\r\n" +
            "END OF STMT\r\n" +
            "BINDS #1601:\r\n" +
            " Bind#0\r\n" +
            "  oacdty=01 mxl=32(10) mxlc=00 mal=00 scl=00 pre=00\r\n" +
            "  oacflg=03 fl2=1000000 frm=01 csi=873 siz=32 off=0\r\n" +
            "  kxsbbbfp=0000000000000050  bln=32  avl=04  flg=05\r\n" +
            "  value=\"NULL\"\r\n" +
            " Bind#1\r\n" +
            "  oacdty=02\r\n" +
            "  mxlc=00\r\n" +
            "  oacflg=03\r\n" +
            "  fl2=1000000\r\n" +
            "  kxsbbbfp=0000000000000051\r\n" +
            "  bln=22 avl=02 flg=05\r\n" +
            "  value=42\r\n" +
            "EXEC #1601:c=1,e=10,r=1\r\n" +
            "EXEC #1601:c=2,e=20,r=1\r\n" +
            "BINDS #1601:\r\n" +
            " Bind#0\r\n" +
            "  oacdty=01 mxl=32(00) mxlc=00 mal=00 scl=00 pre=00\r\n" +
            "  oacflg=03 fl2=1000000 frm=01 csi=873 siz=32 off=0\r\n" +
            "  kxsbbbfp=0000000000000052  bln=32  avl=00  flg=01\r\n" +
            "  value=NULL\r\n" +
            " Bind#1\r\n" +
            "  oacdty=01 mxl=32(04) mxlc=00 mal=00 scl=00 pre=00\r\n" +
            "  oacflg=03 fl2=1000000 frm=01 csi=873 siz=32 off=0\r\n" +
            "  kxsbbbfp=0000000000000053  bln=32  avl=00  flg=01\r\n" +
            "  value=\"NULL\"\r\n" +
            " Bind#2\r\n" +
            "  oacdty=01 mxl=32(04) mxlc=00 mal=00 scl=00 pre=00\r\n" +
            "  oacflg=03 fl2=1000000 frm=01 csi=873 siz=32 off=0\r\n" +
            "  kxsbbbfp=0000000000000054  bln=32  avl=04  flg=02\r\n" +
            "EXEC #1601:c=3,e=30,r=1\r\n" +
            "BINDS #1601:\r\n" +
            " Bind#0\r\n" +
            "  oacdty=01 mxl=32(04) mxlc=00 mal=00 scl=00 pre=00\r\n" +
            "  oacflg=03 fl2=1000000 frm=01 csi=873 siz=32 off=0\r\n" +
            "  kxsbbbfp=0000000000000055  bln=32  avl=04  flg=05\r\n" +
            "  value=\"NULL\"\r\n" +
            "PARSING IN CURSOR #1601 len=38 dep=0 uid=1 oct=3 lid=1 tim=2 hv=3 ad='0' sqlid='b11g_sql2'\r\n" +
            "select c2 from synth_11g2 where k = :k\r\n" +
            "END OF STMT\r\n" +
            "EXEC #1601:c=4,e=40,r=1\r\n" +
            "BINDS #1601:\r\n" +
            " Bind#0\r\n" +
            "  oacdty=01 mxl=32(04) mxlc=00 mal=00 scl=00 pre=00\r\n" +
            "  oacflg=03 fl2=1000000 frm=01 csi=873 siz=32 off=0\r\n" +
            "  kxsbbbfp=0000000000000056  bln=32  avl=04  flg=05\r\n" +
            "  value=\"NULL\"\r\n" +
            "CLOSE #1601:c=0,e=1,dep=0,type=0,tim=3\r\n" +
            "EXEC #1601:c=5,e=50,r=1\r\n";

        IReadOnlyList<TraceEvent> whole = TraceParser.Parse(trace);
        List<TraceEvent> execs = EventsOfKind(whole, TraceEventKind.Exec);
        TestAssert.Equal(5, execs.Count);

        TestAssert.Equal(2, execs[0].Binds.Count);
        TraceBind quotedNull = execs[0].Binds[0];
        TestAssert.Equal(0, quotedNull.Position);
        TestAssert.True(quotedNull.Name == null, "Unnamed 11g bind should not invent a name.");
        TestAssert.Equal("VARCHAR2", quotedNull.OracleType);
        TestAssert.Equal((int?)1, quotedNull.OracleTypeCode);
        TestAssert.Equal("NULL", quotedNull.Value);
        TestAssert.True(!quotedNull.IsNull && !quotedNull.IsMissing && !quotedNull.IsEmpty && !quotedNull.IsTruncated, "Quoted NULL should be a literal value, not null.");
        TestAssert.Equal(TraceBindValueState.Value, quotedNull.ValueState);
        TestAssert.Equal(
            " Bind#0\r\n" +
            "  oacdty=01 mxl=32(10) mxlc=00 mal=00 scl=00 pre=00\r\n" +
            "  oacflg=03 fl2=1000000 frm=01 csi=873 siz=32 off=0\r\n" +
            "  kxsbbbfp=0000000000000050  bln=32  avl=04  flg=05\r\n" +
            "  value=\"NULL\"",
            quotedNull.RawText);

        TraceBind separateMeta = execs[0].Binds[1];
        TestAssert.Equal(1, separateMeta.Position);
        TestAssert.True(separateMeta.Name == null, "Unnamed 11g bind should not invent a name.");
        TestAssert.Equal("NUMBER", separateMeta.OracleType);
        TestAssert.Equal((int?)2, separateMeta.OracleTypeCode);
        TestAssert.Equal("42", separateMeta.Value);
        TestAssert.True(!separateMeta.IsNull && !separateMeta.IsMissing && !separateMeta.IsEmpty && !separateMeta.IsTruncated, "11g bind with separate metadata lines should parse completely.");
        TestAssert.Equal(TraceBindValueState.Value, separateMeta.ValueState);
        TestAssert.Equal(
            " Bind#1\r\n" +
            "  oacdty=02\r\n" +
            "  mxlc=00\r\n" +
            "  oacflg=03\r\n" +
            "  fl2=1000000\r\n" +
            "  kxsbbbfp=0000000000000051\r\n" +
            "  bln=22 avl=02 flg=05\r\n" +
            "  value=42",
            separateMeta.RawText);

        TestAssert.Equal(0, execs[1].Binds.Count);

        TestAssert.Equal(3, execs[2].Binds.Count);
        TraceBind unquotedNull = execs[2].Binds[0];
        TestAssert.Equal(0, unquotedNull.Position);
        TestAssert.Equal("VARCHAR2", unquotedNull.OracleType);
        TestAssert.Equal((int?)1, unquotedNull.OracleTypeCode);
        TestAssert.True(unquotedNull.Value == null, "Unquoted NULL must not have a string value.");
        TestAssert.True(unquotedNull.IsNull && !unquotedNull.IsMissing && !unquotedNull.IsEmpty && !unquotedNull.IsTruncated, "Unquoted NULL should be null.");
        TestAssert.Equal(TraceBindValueState.Null, unquotedNull.ValueState);

        TraceBind quotedNullWithNullMeta = execs[2].Binds[1];
        TestAssert.Equal(1, quotedNullWithNullMeta.Position);
        TestAssert.Equal("NULL", quotedNullWithNullMeta.Value);
        TestAssert.True(!quotedNullWithNullMeta.IsNull && !quotedNullWithNullMeta.IsMissing && !quotedNullWithNullMeta.IsEmpty && !quotedNullWithNullMeta.IsTruncated, "Quoted NULL must remain a literal value even with null metadata.");
        TestAssert.Equal(TraceBindValueState.Value, quotedNullWithNullMeta.ValueState);

        TraceBind missingAfterQuotedNull = execs[2].Binds[2];
        TestAssert.Equal(2, missingAfterQuotedNull.Position);
        TestAssert.True(missingAfterQuotedNull.Value == null, "Missing bind after quoted NULL must not inherit a value.");
        TestAssert.True(missingAfterQuotedNull.IsMissing && !missingAfterQuotedNull.IsNull && !missingAfterQuotedNull.IsEmpty && !missingAfterQuotedNull.IsTruncated, "Missing bind after quoted NULL should remain missing.");
        TestAssert.Equal(TraceBindValueState.Missing, missingAfterQuotedNull.ValueState);

        TestAssert.Equal(0, execs[3].Binds.Count);
        TestAssert.Equal("b11g_sql2", execs[3].SqlId);

        TestAssert.Equal(0, execs[4].Binds.Count);
        TestAssert.True(execs[4].SqlId == null, "Closed cursor must not retain SQL after close.");

        TestAssert.Equal(2, execs[0].Binds.Count);
        TestAssert.Equal("NULL", execs[0].Binds[0].Value);
        TestAssert.True(!execs[0].Binds[0].IsNull, "Earlier quoted NULL bind must remain unchanged after reuse.");
        TestAssert.Equal(TraceBindValueState.Value, execs[0].Binds[0].ValueState);

        int[] chunkSizes = { 1, 2, 5, 19 };
        for (int i = 0; i < chunkSizes.Length; i++)
        {
            IReadOnlyList<TraceEvent> chunked = ParseInChunks(trace, chunkSizes[i]);
            AssertSameEvents(whole, chunked);
        }
    }

    private static List<TraceEvent> EventsOfKind(IReadOnlyList<TraceEvent> events, TraceEventKind kind)
    {
        var result = new List<TraceEvent>();
        for (int i = 0; i < events.Count; i++)
        {
            if (events[i].Kind == kind)
            {
                result.Add(events[i]);
            }
        }

        return result;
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
            TestAssert.Equal(left.Binds.Count, right.Binds.Count);
            for (int b = 0; b < left.Binds.Count; b++)
            {
                TraceBind leftBind = left.Binds[b];
                TraceBind rightBind = right.Binds[b];
                TestAssert.Equal(leftBind.Position, rightBind.Position);
                TestAssert.Equal(leftBind.Name, rightBind.Name);
                TestAssert.Equal(leftBind.OracleType, rightBind.OracleType);
                TestAssert.Equal(leftBind.OracleTypeCode, rightBind.OracleTypeCode);
                TestAssert.Equal(leftBind.Value, rightBind.Value);
                TestAssert.Equal(leftBind.RawText, rightBind.RawText);
                TestAssert.Equal(leftBind.IsNull, rightBind.IsNull);
                TestAssert.Equal(leftBind.IsMissing, rightBind.IsMissing);
                TestAssert.Equal(leftBind.IsEmpty, rightBind.IsEmpty);
                TestAssert.Equal(leftBind.IsTruncated, rightBind.IsTruncated);
                TestAssert.Equal(leftBind.ValueState, rightBind.ValueState);
            }
        }
    }
}

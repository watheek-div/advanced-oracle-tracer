using System;
using System.Collections.Generic;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using OracleTracer.Export;
using OracleTracer.Parsing;
using OracleTracer.Reading;
using OracleTracer.Tests.Support;
using OracleTracer.Tracing;

namespace OracleTracer.Tests.Suites.TraceEngine;

internal static class TraceExportEngineSuite
{
    private static readonly Encoding Utf8NoBom =
        new UTF8Encoding(encoderShouldEmitUTF8Identifier: false, throwOnInvalidBytes: false);
    private static readonly Encoding Utf8WithBom =
        new UTF8Encoding(encoderShouldEmitUTF8Identifier: true, throwOnInvalidBytes: false);

    public static async Task TestOfflineOriginalTraceExportByteForByteAndSubsequentGrowth()
    {
        string tempDir = CreateTempDirectory();
        try
        {
            string sourcePath = Path.Combine(tempDir, "source_import.trc");
            string destPath = Path.Combine(tempDir, "exported_import.trc");

            // Include UTF-8 BOM, mixed CRLF/LF, Unicode, invalid UTF-8 bytes, unknown line, and trailing incomplete line.
            byte[] preamble = Encoding.UTF8.GetPreamble();
            byte[] body = Utf8NoBom.GetBytes(
                "*** synthetic unknown header\n" +
                "PARSING IN CURSOR #1 len=42 dep=0 uid=1 oct=3 lid=1 tim=1 hv=1 ad='0' sqlid='imp_1'\r\n" +
                "select 'café € س 😀 中文' from synth_t\n" +
                "END OF STMT\r\n" +
                "EXEC #1:c=1,e=2,r=1\r\n" +
                "WAIT #1: nam='trailing no newline' ela= 5");
            byte[] invalidUtf8 = new byte[] { 0x20, 0xFF, 0xFE, 0x20 };
            byte[] tail = Utf8NoBom.GetBytes("END");
            byte[] originalBytes = Combine(preamble, body, invalidUtf8, tail);
            File.WriteAllBytes(sourcePath, originalBytes);

            var loader = new OfflineTraceFileLoader(readBufferSize: 19);
            OfflineTraceLoadResult loaded = await loader.LoadAsync(sourcePath);
            TestAssert.Equal(OfflineTraceLoadStatus.Completed, loaded.Status);
            TestAssert.True(loaded.ExportMetadata is not null, "Offline load must capture export metadata.");
            TestAssert.True(loaded.ExportMetadata!.CanExportRawTrace, "Completed offline load must permit raw export.");

            var exporter = new TraceExporter(copyBufferSize: 17);
            TraceExportResult exported = await exporter.ExportAsync(
                new TraceExportRequest(TraceExportKind.RawTrace, destPath, loaded.ExportMetadata, null));
            TestAssert.Equal(TraceExportStatus.Completed, exported.Status);
            TestAssert.Equal((long)originalBytes.Length, exported.BytesWritten);
            AssertBytesEqual(originalBytes, File.ReadAllBytes(destPath));
            AssertNoTempFiles(tempDir);

            // Grow source after import -> export must STILL produce the exact original imported snapshot only.
            byte[] growth = Utf8NoBom.GetBytes("\r\nEXEC #1:c=9,e=99,r=9\r\nPOST_LOAD_GROWTH\r\n");
            AppendBytes(sourcePath, growth);

            TraceExportResult exportedAfterGrowth = await exporter.ExportAsync(
                new TraceExportRequest(TraceExportKind.RawTrace, destPath, loaded.ExportMetadata, null, allowOverwrite: true));
            TestAssert.Equal(TraceExportStatus.Completed, exportedAfterGrowth.Status);
            TestAssert.Equal((long)originalBytes.Length, exportedAfterGrowth.BytesWritten);
            AssertBytesEqual(originalBytes, File.ReadAllBytes(destPath));
            AssertNoTempFiles(tempDir);
        }
        finally
        {
            CleanupTempDirectory(tempDir);
        }
    }

    public static async Task TestLiveCapturedIntervalByteExactNoOlderOrSubsequentBytes()
    {
        string tempDir = CreateTempDirectory();
        try
        {
            string sourcePath = Path.Combine(tempDir, "live_interval.trc");
            string destPath = Path.Combine(tempDir, "exported_interval.trc");

            byte[] preEnableBytes = Utf8NoBom.GetBytes(
                "*** synthetic pre-enable header padding line exceeding 256 bytes for fingerprint checks " +
                new string('P', 220) + "\r\n" +
                "PARSING IN CURSOR #1 len=30 dep=0 uid=1 oct=3 lid=1 tim=1 hv=1 ad='0' sqlid='pre_1'\r\n" +
                "select PRE_ENABLE_DO_NOT_EXPORT from synth_pre\r\n" +
                "END OF STMT\r\n" +
                "EXEC #1:c=1,e=10,r=1\r\n");
            File.WriteAllBytes(sourcePath, preEnableBytes);

            using var reader = new IncrementalTraceReader(sourcePath, new TraceFileReaderOptions(readBufferSize: 13, maxBytesPerRead: 29));
            using var session = new IncrementalTraceSession(reader, new TraceParser());

            TraceReadResult baseline = await session.CaptureBaselineAsync();
            TestAssert.Equal(TraceReadStatus.BaselineRecorded, baseline.Status);
            TestAssert.Equal((long)preEnableBytes.Length, baseline.InitialOffset);

            byte[] capturedIntervalBytes = Utf8NoBom.GetBytes(
                "PARSING IN CURSOR #2 len=40 dep=0 uid=1 oct=3 lid=1 tim=2 hv=2 ad='0' sqlid='live_2'\r\n" +
                "select 'café € س 😀 中文' from synth_live where id = :id\r\n" +
                "END OF STMT\r\n" +
                "EXEC #2:c=3,e=150,r=1\r\n" +
                "WAIT #2: nam='partial live tail' ela= 7");
            AppendBytes(sourcePath, capturedIntervalBytes);

            // Consume across multiple small reads plus final drain.
            while (true)
            {
                TraceParserReadResult step = await session.ReadOnceAsync();
                if (step.ReadResult.Status == TraceReadStatus.NoNewData)
                {
                    break;
                }

                TestAssert.Equal(TraceReadStatus.Data, step.ReadResult.Status);
            }

            TraceParserReadResult drained = await session.DrainAndFlushAsync();
            TestAssert.Equal(TraceReadStatus.Completed, drained.ReadResult.Status);

            TraceExportSourceMetadata metadata = reader.CaptureExportMetadata(
                originalPath: sourcePath,
                fileWasAbsentAtBaseline: false,
                isComplete: true,
                incompleteReason: null,
                bindsMayBePresent: false);
            TestAssert.Equal((long)preEnableBytes.Length, metadata.StartOffset);
            TestAssert.Equal((long)(preEnableBytes.Length + capturedIntervalBytes.Length), metadata.EndOffset);
            TestAssert.True(metadata.CanExportRawTrace, "Finalized live capture metadata must permit raw export.");

            // Append subsequent bytes AFTER stop.
            byte[] postStopBytes = Utf8NoBom.GetBytes("\r\nPOST_STOP_DO_NOT_EXPORT\r\nEXEC #2:c=9,e=99,r=9\r\n");
            AppendBytes(sourcePath, postStopBytes);

            var exporter = new TraceExporter(copyBufferSize: 11);
            TraceExportResult exported = await exporter.ExportAsync(
                new TraceExportRequest(TraceExportKind.RawTrace, destPath, metadata, null));
            TestAssert.Equal(TraceExportStatus.Completed, exported.Status);
            TestAssert.Equal((long)capturedIntervalBytes.Length, exported.BytesWritten);
            AssertBytesEqual(capturedIntervalBytes, File.ReadAllBytes(destPath));
            AssertNoTempFiles(tempDir);
        }
        finally
        {
            CleanupTempDirectory(tempDir);
        }
    }

    public static async Task TestInitiallyAbsentLiveTraceCreatedLaterAndNeverCreated()
    {
        string tempDir = CreateTempDirectory();
        try
        {
            // Subcase A: absent before enable -> created later with UTF-8 BOM + growth after stop.
            string createdPath = Path.Combine(tempDir, "absent_then_created.trc");
            string createdDest = Path.Combine(tempDir, "absent_then_created_export.trc");
            using (var readerA = new IncrementalTraceReader(createdPath))
            using (var sessionA = new IncrementalTraceSession(readerA, new TraceParser()))
            {
                TraceReadResult baseline = await sessionA.CaptureBaselineAsync();
                TestAssert.Equal(TraceReadStatus.WaitingForFile, baseline.Status);

                byte[] captured = Combine(
                    Encoding.UTF8.GetPreamble(),
                    Utf8NoBom.GetBytes("EXEC #10:c=1,e=20,r=1\r\n"));
                File.WriteAllBytes(createdPath, captured);

                await sessionA.ReadOnceAsync();
                TraceParserReadResult drained = await sessionA.DrainAndFlushAsync();
                TestAssert.Equal(TraceReadStatus.Completed, drained.ReadResult.Status);

                AppendBytes(createdPath, Utf8NoBom.GetBytes("AFTER_STOP\r\n"));

                TraceExportSourceMetadata metadata = readerA.CaptureExportMetadata(createdPath, true, true);
                TraceExportResult result = await new TraceExporter().ExportAsync(
                    new TraceExportRequest(TraceExportKind.RawTrace, createdDest, metadata, null));
                TestAssert.Equal(TraceExportStatus.Completed, result.Status);
                AssertBytesEqual(captured, File.ReadAllBytes(createdDest));
            }

            // Subcase B: absent before enable -> never created -> file created AFTER stop must NOT be read.
            string neverPath = Path.Combine(tempDir, "never_created.trc");
            string neverDest = Path.Combine(tempDir, "never_created_export.trc");
            using (var readerB = new IncrementalTraceReader(neverPath))
            using (var sessionB = new IncrementalTraceSession(readerB, new TraceParser()))
            {
                TraceReadResult baseline = await sessionB.CaptureBaselineAsync();
                TestAssert.Equal(TraceReadStatus.WaitingForFile, baseline.Status);

                TraceParserReadResult drained = await sessionB.DrainAndFlushAsync();
                TestAssert.Equal(TraceReadStatus.Completed, drained.ReadResult.Status);

                File.WriteAllBytes(neverPath, Utf8NoBom.GetBytes("CREATED_AFTER_STOP_DO_NOT_EXPORT\r\n"));

                TraceExportSourceMetadata metadata = readerB.CaptureExportMetadata(neverPath, true, true);
                TestAssert.True(metadata.WasNeverCreated, "Never-created flag must be preserved.");
                TraceExportResult result = await new TraceExporter().ExportAsync(
                    new TraceExportRequest(TraceExportKind.RawTrace, neverDest, metadata, null));
                TestAssert.Equal(TraceExportStatus.Completed, result.Status);
                TestAssert.Equal(0L, result.BytesWritten);
                TestAssert.Equal(0, File.ReadAllBytes(neverDest).Length);
            }

            // Subcase C: existing file with 0 new bytes captured still checks source integrity and exports 0 bytes.
            string zeroGrowthPath = Path.Combine(tempDir, "zero_growth.trc");
            string zeroGrowthDest = Path.Combine(tempDir, "zero_growth_export.trc");
            byte[] existingHeader = Utf8NoBom.GetBytes(new string('H', 300) + "\r\n");
            File.WriteAllBytes(zeroGrowthPath, existingHeader);
            using (var readerC = new IncrementalTraceReader(zeroGrowthPath))
            using (var sessionC = new IncrementalTraceSession(readerC, new TraceParser()))
            {
                await sessionC.CaptureBaselineAsync();
                await sessionC.DrainAndFlushAsync();
                TraceExportSourceMetadata metadata = readerC.CaptureExportMetadata(zeroGrowthPath, false, true);
                TraceExportResult ok = await new TraceExporter().ExportAsync(
                    new TraceExportRequest(TraceExportKind.RawTrace, zeroGrowthDest, metadata, null));
                TestAssert.Equal(TraceExportStatus.Completed, ok.Status);
                TestAssert.Equal(0L, ok.BytesWritten);
                TestAssert.Equal(0, File.ReadAllBytes(zeroGrowthDest).Length);
            }
        }
        finally
        {
            CleanupTempDirectory(tempDir);
        }
    }

    public static async Task TestDetectsReplacementTruncationMidModificationDeletionAndIncompleteSource()
    {
        string tempDir = CreateTempDirectory();
        try
        {
            string sourcePath = Path.Combine(tempDir, "integrity_source.trc");
            string destPath = Path.Combine(tempDir, "existing_dest.trc");
            byte[] sentinel = Utf8NoBom.GetBytes("KEEP_EXISTING_DESTINATION_BYTES");
            File.WriteAllBytes(destPath, sentinel);

            // Build > 512 bytes so prefix (0..256), middle byte, and tail anchor (last 64) are all distinct.
            byte[] original = Utf8NoBom.GetBytes(
                new string('A', 260) + "MIDDLE_MARKER_ORIGINAL" + new string('Z', 260));
            File.WriteAllBytes(sourcePath, original);

            OfflineTraceLoadResult loaded = await new OfflineTraceFileLoader().LoadAsync(sourcePath);
            TraceExportSourceMetadata meta = loaded.ExportMetadata!;
            var exporter = new TraceExporter();

            // 1. Mid-file single-byte in-place change (same identity, same length, same prefix & tail anchor).
            byte[] modified = (byte[])original.Clone();
            modified[270] = (byte)'X';
            File.WriteAllBytes(sourcePath, modified);
            TraceExportResult midChanged = await exporter.ExportAsync(
                new TraceExportRequest(TraceExportKind.RawTrace, destPath, meta, null, allowOverwrite: true));
            TestAssert.Equal(TraceExportStatus.SourceTruncated, midChanged.Status);
            AssertBytesEqual(sentinel, File.ReadAllBytes(destPath));

            // 2. Truncated below EndOffset.
            File.WriteAllBytes(sourcePath, Utf8NoBom.GetBytes("short"));
            TraceExportResult truncated = await exporter.ExportAsync(
                new TraceExportRequest(TraceExportKind.RawTrace, destPath, meta, null, allowOverwrite: true));
            TestAssert.Equal(TraceExportStatus.SourceTruncated, truncated.Status);
            AssertBytesEqual(sentinel, File.ReadAllBytes(destPath));

            // 3. Replaced by a different file (new FileId) with identical bytes!
            string replacementTemp = Path.Combine(tempDir, "replacement_new.trc");
            File.WriteAllBytes(replacementTemp, original);
            File.Delete(sourcePath);
            File.Move(replacementTemp, sourcePath);
            TraceExportResult replaced = await exporter.ExportAsync(
                new TraceExportRequest(TraceExportKind.RawTrace, destPath, meta, null, allowOverwrite: true));
            TestAssert.Equal(TraceExportStatus.SourceReplaced, replaced.Status);
            AssertBytesEqual(sentinel, File.ReadAllBytes(destPath));

            // 4. Deleted source.
            File.Delete(sourcePath);
            TraceExportResult missing = await exporter.ExportAsync(
                new TraceExportRequest(TraceExportKind.RawTrace, destPath, meta, null, allowOverwrite: true));
            TestAssert.Equal(TraceExportStatus.SourceMissing, missing.Status);
            AssertBytesEqual(sentinel, File.ReadAllBytes(destPath));

            // 5. Unsafe incomplete live capture metadata (unfinalized & discontinuity).
            var incompleteMeta = new TraceExportSourceMetadata(
                TraceExportSourceKind.LiveCapture,
                "incomplete.trc",
                sourcePath,
                sourcePath,
                0,
                10,
                false,
                false,
                true,
                null,
                0,
                null,
                0,
                0,
                null,
                null,
                isFinalized: true,
                isComplete: false,
                hasDiscontinuity: true,
                incompleteReason: "Trace file was replaced by a different file.");
            TraceExportResult unsafeResult = await exporter.ExportAsync(
                new TraceExportRequest(TraceExportKind.RawTrace, destPath, incompleteMeta, null, allowOverwrite: true));
            TestAssert.Equal(TraceExportStatus.SourceReplaced, unsafeResult.Status);
            AssertBytesEqual(sentinel, File.ReadAllBytes(destPath));
            AssertNoTempFiles(tempDir);
        }
        finally
        {
            CleanupTempDirectory(tempDir);
        }
    }

    public static async Task TestSourceOverwritePreventionIncludingAliasesAndCsvSql()
    {
        string tempDir = CreateTempDirectory();
        try
        {
            string sourcePath = Path.Combine(tempDir, "LongTraceSourceName.trc");
            byte[] originalBytes = Utf8NoBom.GetBytes("EXEC #1:c=1,e=2,r=1\r\n");
            File.WriteAllBytes(sourcePath, originalBytes);

            OfflineTraceLoadResult loaded = await new OfflineTraceFileLoader().LoadAsync(sourcePath);
            TraceExportSourceMetadata meta = loaded.ExportMetadata!;
            var exporter = new TraceExporter();

            var sampleEvents = new[]
            {
                new TraceExportEventRecord(0, 1, "EXEC", true, false, "#1", "s1", "select 1 from dual", "select 1 from dual", null, "", 2, 1, 1, "EXEC #1:c=1,e=2,r=1")
            };

            var aliasCandidates = new List<string>
            {
                sourcePath,
                sourcePath.ToUpperInvariant(),
                sourcePath.Replace('\\', '/'),
                Path.Combine(tempDir, "sub", "..", "LongTraceSourceName.trc"),
                @"\\?\" + sourcePath,
                sourcePath + "."
            };

            string? shortPath = TryGetShortPath(sourcePath);
            if (!string.IsNullOrEmpty(shortPath) && !string.Equals(shortPath, sourcePath, StringComparison.OrdinalIgnoreCase))
            {
                aliasCandidates.Add(shortPath!);
            }

            string hardLinkPath = Path.Combine(tempDir, "hardlink_alias.trc");
            if (CreateHardLinkW(hardLinkPath, sourcePath, IntPtr.Zero))
            {
                aliasCandidates.Add(hardLinkPath);
            }

            foreach (string candidate in aliasCandidates)
            {
                TraceExportResult rawBlocked = await exporter.ExportAsync(
                    new TraceExportRequest(TraceExportKind.RawTrace, candidate, meta, null, allowOverwrite: true));
                TestAssert.Equal(TraceExportStatus.SourceOverwriteBlocked, rawBlocked.Status);

                TraceExportResult csvBlocked = await exporter.ExportAsync(
                    new TraceExportRequest(TraceExportKind.CsvEvents, candidate, meta, sampleEvents, allowOverwrite: true));
                TestAssert.Equal(TraceExportStatus.SourceOverwriteBlocked, csvBlocked.Status);

                TraceExportResult sqlBlocked = await exporter.ExportAsync(
                    new TraceExportRequest(TraceExportKind.SqlStatements, candidate, meta, sampleEvents, allowOverwrite: true));
                TestAssert.Equal(TraceExportStatus.SourceOverwriteBlocked, sqlBlocked.Status);
            }

            AssertBytesEqual(originalBytes, File.ReadAllBytes(sourcePath));
            AssertNoTempFiles(tempDir);
        }
        finally
        {
            CleanupTempDirectory(tempDir);
        }
    }

    public static async Task TestCsvEscapingUnicodeRoundTripMissingVsZeroAndFormulaInjection()
    {
        string tempDir = CreateTempDirectory();
        try
        {
            string destPath = Path.Combine(tempDir, "events_export.csv");
            string multilineQuotedSql = "select \"COL_A\", 'a,b'\r\nfrom synth_u where note = 'café € س 😀 中文' and id = :id";

            var events = new[]
            {
                // Deliberately out of Sequence order to confirm Sequence ordering.
                new TraceExportEventRecord(
                    sequence: 2,
                    number: 3,
                    kind: "WAIT",
                    isSqlEvent: false,
                    isTruncated: false,
                    cursorId: "#1",
                    sqlId: "",
                    sqlText: "",
                    statement: "\t=CMD|' /C calc'!A0",
                    waitName: "   +1+2",
                    errorText: "",
                    elapsedMicroseconds: 0,
                    cpuMicroseconds: null,
                    rows: null,
                    rawBlock: "\r\n-1+2"),
                new TraceExportEventRecord(
                    sequence: 0,
                    number: 1,
                    kind: "PARSING IN CURSOR",
                    isSqlEvent: true,
                    isTruncated: false,
                    cursorId: "#1",
                    sqlId: "sql_u1",
                    sqlText: multilineQuotedSql,
                    statement: multilineQuotedSql,
                    waitName: null,
                    errorText: "",
                    elapsedMicroseconds: 1250,
                    cpuMicroseconds: 0,
                    rows: 0,
                    rawBlock: "RAW \"LINE\",1\r\nLINE2",
                    binds: new[]
                    {
                        new TraceExportBindRecord(0, "p_id", "NUMBER (2)", "42", TraceBindValueState.Value, false),
                        new TraceExportBindRecord(1, "p_null", "VARCHAR2 (1)", "", TraceBindValueState.Null, false),
                        new TraceExportBindRecord(2, "p_empty", "VARCHAR2 (1)", "", TraceBindValueState.Empty, false),
                        new TraceExportBindRecord(3, "p_missing", "NUMBER (2)", "", TraceBindValueState.Missing, true)
                    }),
                new TraceExportEventRecord(
                    sequence: 1,
                    number: 2,
                    kind: "ERROR",
                    isSqlEvent: false,
                    isTruncated: true,
                    cursorId: "#1",
                    sqlId: "sql_u1",
                    sqlText: "",
                    statement: "@SUM(A1:A2)",
                    waitName: null,
                    errorText: "\u0001=1+1",
                    elapsedMicroseconds: null,
                    cpuMicroseconds: null,
                    rows: null,
                    rawBlock: "\u00A0=2+2")
            };

            // Verify formula guard across leading whitespace, control chars, and Unicode format characters.
            string[] dangerous =
            {
                "=1+1", "+1+1", "-1+1", "@SUM(1)",
                "\t=1+1", "\r\n+1", "\n-1",
                "   =CMD|' /C calc'!A0", "  \t  -9",
                "\u0000=1", "\u0001+2", "\u001B@SUM(1)",
                "\u00A0=3", "\u200B=4", "\uFEFF=5"
            };
            foreach (string payload in dangerous)
            {
                string guarded = TraceCsvFormatter.GuardSpreadsheetFormula(payload);
                TestAssert.True(guarded.StartsWith("'", StringComparison.Ordinal),
                    "Formula payload must be prefixed with apostrophe. Actual: " + guarded);
            }

            TestAssert.Equal("SELECT 1 FROM dual", TraceCsvFormatter.GuardSpreadsheetFormula("SELECT 1 FROM dual"));
            TestAssert.Equal("  SELECT 1", TraceCsvFormatter.GuardSpreadsheetFormula("  SELECT 1"));

            TraceExportResult result = await new TraceExporter().ExportAsync(
                new TraceExportRequest(TraceExportKind.CsvEvents, destPath, null, events));
            TestAssert.Equal(TraceExportStatus.Completed, result.Status);
            TestAssert.Equal(3, result.EventCount);

            byte[] rawBytes = File.ReadAllBytes(destPath);
            byte[] bom = Encoding.UTF8.GetPreamble();
            TestAssert.True(rawBytes.Length >= bom.Length && rawBytes[0] == bom[0] && rawBytes[1] == bom[1] && rawBytes[2] == bom[2],
                "CSV must start with UTF-8 BOM for Unicode spreadsheet compatibility.");

            string text = File.ReadAllText(destPath, Utf8WithBom);
            List<List<string>> rows = ParseRfc4180Csv(text);
            TestAssert.Equal(4, rows.Count);
            TestAssert.Equal(TraceCsvFormatter.HeaderLine, string.Join(",", rows[0]));

            // Row 1 = sequence 0 (SQL with multiline, quotes, commas, Unicode, original :id, zero rows vs null).
            TestAssert.Equal("0", rows[1][1]);
            TestAssert.Equal(multilineQuotedSql, rows[1][5]);
            TestAssert.True(rows[1][5].Contains(":id"), "SQL bind placeholder must not be substituted.");
            TestAssert.Equal("1250", rows[1][6]);
            TestAssert.Equal("1.250", rows[1][7]);
            TestAssert.Equal("0", rows[1][8]);
            TestAssert.Equal("0", rows[1][9]);
            TestAssert.True(rows[1][13].Contains("[MISSING]") && rows[1][13].Contains("NULL") && rows[1][13].Contains("\"\""),
                "Binds summary must distinguish missing, null, and empty.");
            TestAssert.Equal("RAW \"LINE\",1\r\nLINE2", rows[1][14]);

            // Row 2 = sequence 1 (formula-guarded ERROR, missing metrics).
            TestAssert.Equal("1", rows[2][1]);
            TestAssert.Equal("'@SUM(A1:A2)", rows[2][5]);
            TestAssert.Equal(string.Empty, rows[2][6]);
            TestAssert.Equal(string.Empty, rows[2][9]);
            TestAssert.Equal("'\u0001=1+1", rows[2][11]);
            TestAssert.Equal("true", rows[2][12]);
            TestAssert.Equal("'\u00A0=2+2", rows[2][14]);

            // Row 3 = sequence 2 (formula-guarded WAIT, zero elapsed vs missing rows).
            TestAssert.Equal("2", rows[3][1]);
            TestAssert.Equal("'\t=CMD|' /C calc'!A0", rows[3][5]);
            TestAssert.Equal("0", rows[3][6]);
            TestAssert.Equal("0.000", rows[3][7]);
            TestAssert.Equal(string.Empty, rows[3][9]);
            TestAssert.Equal("'   +1+2", rows[3][10]);
            TestAssert.Equal("'\r\n-1+2", rows[3][14]);
            AssertNoTempFiles(tempDir);
        }
        finally
        {
            CleanupTempDirectory(tempDir);
        }
    }

    public static async Task TestSqlExportOrderDedupNoBindSubstitutionUnicodeAndTerminators()
    {
        string tempDir = CreateTempDirectory();
        try
        {
            string destPath = Path.Combine(tempDir, "statements.sql");
            string emptyDestPath = Path.Combine(tempDir, "empty_statements.sql");

            string sql1 = "select 'café € س 😀 中文' from synth_1 where id = :id";
            string sql2 = "BEGIN\r\n  synth_pkg.run(:p_val);\r\nEND;";
            string sql3 = "select * from synth_3 -- trailing comment";

            var events = new[]
            {
                // Deliberately scrambled order.
                new TraceExportEventRecord(4, 5, "CLOSE", false, false, "#1", "s1", sql1, sql1, null, "", 1, 0, 0, "CLOSE #1"),
                new TraceExportEventRecord(1, 2, "EXEC", true, false, "#1", "s1", sql1, sql1, null, "", 5, 1, 1, "EXEC #1",
                    new[] { new TraceExportBindRecord(0, "id", "NUMBER", "999", TraceBindValueState.Value, false) }),
                new TraceExportEventRecord(6, 7, "EXEC", true, false, "#2", "s2", sql2, sql2, null, "", 2, 1, 0, "EXEC #2"),
                new TraceExportEventRecord(0, 1, "PARSING IN CURSOR", true, false, "#1", "s1", sql1, sql1, null, "", null, null, null, "PARSING #1"),
                new TraceExportEventRecord(2, 3, "FETCH", true, false, "#1", "s1", sql1, sql1, null, "", 1, 0, 1, "FETCH #1"),
                new TraceExportEventRecord(5, 6, "PARSING IN CURSOR", true, false, "#2", "s2", sql2, sql2, null, "", null, null, null, "PARSING #2"),
                new TraceExportEventRecord(7, 8, "EXEC", true, false, "#3", "s3", sql3, sql3, null, "", 4, 1, 1, "EXEC #3"),
                new TraceExportEventRecord(3, 4, "WAIT", false, false, "#1", "", "", "ignored wait", "ignored wait", "", 1, null, null, "WAIT #1")
            };

            TraceExportResult result = await new TraceExporter().ExportAsync(
                new TraceExportRequest(TraceExportKind.SqlStatements, destPath, null, events));
            TestAssert.Equal(TraceExportStatus.Completed, result.Status);
            TestAssert.Equal(3, result.SqlStatementCount);

            byte[] bytes = File.ReadAllBytes(destPath);
            TestAssert.True(!(bytes.Length >= 3 && bytes[0] == 0xEF && bytes[1] == 0xBB && bytes[2] == 0xBF),
                "SQL export must use UTF-8 without BOM.");

            string actual = File.ReadAllText(destPath, Utf8NoBom);
            string expected =
                sql1 + ";\r\n\r\n" +
                sql2 + "\r\n\r\n" +
                sql3 + "\r\n;\r\n";
            TestAssert.Equal(expected, actual);
            TestAssert.True(!actual.Contains("999"), "SQL export must never substitute bind values.");

            TraceExportResult emptyResult = await new TraceExporter().ExportAsync(
                new TraceExportRequest(TraceExportKind.SqlStatements, emptyDestPath, null, Array.Empty<TraceExportEventRecord>()));
            TestAssert.Equal(TraceExportStatus.Completed, emptyResult.Status);
            TestAssert.Equal(0, emptyResult.SqlStatementCount);
            TestAssert.Equal(TraceSqlFormatter.EmptyExportComment, File.ReadAllText(emptyDestPath, Utf8NoBom));
            AssertNoTempFiles(tempDir);
        }
        finally
        {
            CleanupTempDirectory(tempDir);
        }
    }

    public static async Task TestCancellationWriteFailuresOverwriteProtectionAndSanitizedErrors()
    {
        string tempDir = CreateTempDirectory();
        try
        {
            string sourcePath = Path.Combine(tempDir, "cancel_src.trc");
            string destPath = Path.Combine(tempDir, "protected_dest.trc");
            byte[] sourceBytes = Utf8NoBom.GetBytes(new string('S', 2000));
            byte[] sentinel = Utf8NoBom.GetBytes("KEEP_EXISTING_DESTINATION_BYTES");
            File.WriteAllBytes(sourcePath, sourceBytes);
            File.WriteAllBytes(destPath, sentinel);

            OfflineTraceLoadResult loaded = await new OfflineTraceFileLoader().LoadAsync(sourcePath);
            TraceExportSourceMetadata meta = loaded.ExportMetadata!;

            // 1. Unconfirmed overwrite leaves existing file untouched.
            TraceExportResult confirmNeeded = await new TraceExporter().ExportAsync(
                new TraceExportRequest(TraceExportKind.RawTrace, destPath, meta, null, allowOverwrite: false));
            TestAssert.Equal(TraceExportStatus.OverwriteConfirmationRequired, confirmNeeded.Status);
            AssertBytesEqual(sentinel, File.ReadAllBytes(destPath));
            AssertNoTempFiles(tempDir);

            // 2. Pre-canceled token leaves existing file untouched.
            using (var preCanceled = new CancellationTokenSource())
            {
                preCanceled.Cancel();
                TraceExportResult canceled = await new TraceExporter().ExportAsync(
                    new TraceExportRequest(TraceExportKind.RawTrace, destPath, meta, null, allowOverwrite: true),
                    cancellationToken: preCanceled.Token);
                TestAssert.Equal(TraceExportStatus.Canceled, canceled.Status);
                AssertBytesEqual(sentinel, File.ReadAllBytes(destPath));
                AssertNoTempFiles(tempDir);
            }

            // 3. Mid-copy cancellation leaves existing file untouched and deletes temp file.
            using (var midCts = new CancellationTokenSource())
            {
                int readCount = 0;
                var fakeSource = new FakeTraceFileSource();
                fakeSource.SetOpenHandler((_, _) =>
                    TraceFileOpenResult.Opened(fakeSource.CreateHandle(
                        sourceBytes,
                        new TraceFileIdentity(meta.BoundIdentity!.Value.VolumeSerialNumber, meta.BoundIdentity.Value.FileId, meta.BoundIdentity.Value.CreationTimeUtcTicks),
                        readOverride: (offset, buf, idx, count, _) =>
                        {
                            if (Interlocked.Increment(ref readCount) == 2)
                            {
                                midCts.Cancel();
                            }

                            int n = (int)Math.Min(100, Math.Min(count, sourceBytes.Length - offset));
                            Buffer.BlockCopy(sourceBytes, (int)offset, buf, idx, n);
                            return n;
                        })));

                TraceExportResult canceledMid = await new TraceExporter(fakeSource, copyBufferSize: 100).ExportAsync(
                    new TraceExportRequest(TraceExportKind.RawTrace, destPath, meta, null, allowOverwrite: true),
                    cancellationToken: midCts.Token);
                TestAssert.Equal(TraceExportStatus.Canceled, canceledMid.Status);
                AssertBytesEqual(sentinel, File.ReadAllBytes(destPath));
                AssertNoTempFiles(tempDir);
            }

            // 4. Write failure mid-stream with secret in exception text -> sanitized error, temp deleted, dest preserved.
            var throwingWriteFs = new FaultingExportFileSystem(
                destPath,
                onWrite: () => throw FakeTraceFileSource.CreateIoException(112, "password=TopS3cretDiskFull"));
            TraceExportResult diskFull = await new TraceExporter(exportFileSystem: throwingWriteFs).ExportAsync(
                new TraceExportRequest(TraceExportKind.RawTrace, destPath, meta, null, allowOverwrite: true));
            TestAssert.Equal(TraceExportStatus.WriteFailed, diskFull.Status);
            TestAssert.True(diskFull.Message.IndexOf("TopS3cret", StringComparison.OrdinalIgnoreCase) < 0,
                "Error must not echo raw exception text.");
            TestAssert.True(diskFull.Message.IndexOf("disk space", StringComparison.OrdinalIgnoreCase) >= 0,
                "Win32 112 should report disk space clearly.");
            TestAssert.True(throwingWriteFs.TempDeleted, "Temp file must be deleted after write failure.");
            AssertBytesEqual(sentinel, File.ReadAllBytes(destPath));

            // 5. Commit/replace failure -> sanitized error, temp deleted, dest preserved.
            var throwingCommitFs = new FaultingExportFileSystem(
                destPath,
                onCommit: () => throw FakeTraceFileSource.CreateIoException(32, "password=TopS3cretLocked"));
            TraceExportResult lockedCommit = await new TraceExporter(exportFileSystem: throwingCommitFs).ExportAsync(
                new TraceExportRequest(TraceExportKind.RawTrace, destPath, meta, null, allowOverwrite: true));
            TestAssert.Equal(TraceExportStatus.WriteFailed, lockedCommit.Status);
            TestAssert.True(lockedCommit.Message.IndexOf("TopS3cret", StringComparison.OrdinalIgnoreCase) < 0,
                "Commit error must stay sanitized.");
            TestAssert.True(throwingCommitFs.TempDeleted, "Temp file must be deleted after commit failure.");
            AssertBytesEqual(sentinel, File.ReadAllBytes(destPath));

            // 6. Access denied -> sanitized error, dest preserved.
            var deniedFs = new FaultingExportFileSystem(
                destPath,
                onCommit: () => throw new UnauthorizedAccessException("secret=TopS3cretDenied"));
            TraceExportResult denied = await new TraceExporter(exportFileSystem: deniedFs).ExportAsync(
                new TraceExportRequest(TraceExportKind.RawTrace, destPath, meta, null, allowOverwrite: true));
            TestAssert.Equal(TraceExportStatus.AccessDenied, denied.Status);
            TestAssert.True(denied.Message.IndexOf("TopS3cret", StringComparison.OrdinalIgnoreCase) < 0,
                "AccessDenied error must stay sanitized.");
            TestAssert.True(deniedFs.TempDeleted, "Temp file must be deleted after access denied.");
            AssertBytesEqual(sentinel, File.ReadAllBytes(destPath));

            // 7. Confirmed overwrite succeeds atomically and leaves no temp files.
            TraceExportResult overwritten = await new TraceExporter().ExportAsync(
                new TraceExportRequest(TraceExportKind.RawTrace, destPath, meta, null, allowOverwrite: true));
            TestAssert.Equal(TraceExportStatus.Completed, overwritten.Status);
            AssertBytesEqual(sourceBytes, File.ReadAllBytes(destPath));
            AssertNoTempFiles(tempDir);
        }
        finally
        {
            CleanupTempDirectory(tempDir);
        }
    }

    public static async Task TestCommitRefusesUnexpectedlyCreatedTargetAndPreservesAliasProtection()
    {
        string tempDir = CreateTempDirectory();
        try
        {
            string sourcePath = Path.Combine(tempDir, "race_source.trc");
            byte[] sourceBytes = Utf8NoBom.GetBytes("EXEC #1:c=1,e=2,r=1\r\n");
            byte[] unexpectedTargetBytes = Utf8NoBom.GetBytes("UNEXPECTED_NEW_TARGET");
            File.WriteAllBytes(sourcePath, sourceBytes);

            OfflineTraceLoadResult loaded = await new OfflineTraceFileLoader().LoadAsync(sourcePath);
            TestAssert.Equal(OfflineTraceLoadStatus.Completed, loaded.Status);
            TraceExportSourceMetadata meta = loaded.ExportMetadata!;

            var sampleEvents = new[]
            {
                new TraceExportEventRecord(0, 1, "EXEC", true, false, "#1", "s1", "select 1 from dual", "select 1 from dual", null, "", 2, 1, 1, "EXEC #1:c=1,e=2,r=1")
            };

            // 1. Target file created after pre-check and before commit must be refused for RawTrace, CsvEvents, and SqlStatements.
            string raceRawDest = Path.Combine(tempDir, "race_raw.trc");
            var rawRaceFs = new RaceCreatingExportFileSystem(() => File.WriteAllBytes(raceRawDest, unexpectedTargetBytes));
            TraceExportResult rawRace = await new TraceExporter(exportFileSystem: rawRaceFs).ExportAsync(
                new TraceExportRequest(TraceExportKind.RawTrace, raceRawDest, meta, null, allowOverwrite: false));
            TestAssert.Equal(TraceExportStatus.OverwriteConfirmationRequired, rawRace.Status);
            TestAssert.True(rawRaceFs.TempDeleted, "Temp file must be deleted when raw commit refuses unexpected target.");
            AssertBytesEqual(unexpectedTargetBytes, File.ReadAllBytes(raceRawDest));
            AssertNoTempFiles(tempDir);

            // Explicit retry with allowOverwrite: true replaces the target atomically.
            TraceExportResult rawRetry = await new TraceExporter().ExportAsync(
                new TraceExportRequest(TraceExportKind.RawTrace, raceRawDest, meta, null, allowOverwrite: true));
            TestAssert.Equal(TraceExportStatus.Completed, rawRetry.Status);
            AssertBytesEqual(sourceBytes, File.ReadAllBytes(raceRawDest));
            AssertNoTempFiles(tempDir);

            string raceCsvDest = Path.Combine(tempDir, "race_events.csv");
            var csvRaceFs = new RaceCreatingExportFileSystem(() => File.WriteAllBytes(raceCsvDest, unexpectedTargetBytes));
            TraceExportResult csvRace = await new TraceExporter(exportFileSystem: csvRaceFs).ExportAsync(
                new TraceExportRequest(TraceExportKind.CsvEvents, raceCsvDest, meta, sampleEvents, allowOverwrite: false));
            TestAssert.Equal(TraceExportStatus.OverwriteConfirmationRequired, csvRace.Status);
            TestAssert.True(csvRaceFs.TempDeleted, "Temp file must be deleted when CSV commit refuses unexpected target.");
            AssertBytesEqual(unexpectedTargetBytes, File.ReadAllBytes(raceCsvDest));
            AssertNoTempFiles(tempDir);

            string raceSqlDest = Path.Combine(tempDir, "race_statements.sql");
            var sqlRaceFs = new RaceCreatingExportFileSystem(() => File.WriteAllBytes(raceSqlDest, unexpectedTargetBytes));
            TraceExportResult sqlRace = await new TraceExporter(exportFileSystem: sqlRaceFs).ExportAsync(
                new TraceExportRequest(TraceExportKind.SqlStatements, raceSqlDest, meta, sampleEvents, allowOverwrite: false));
            TestAssert.Equal(TraceExportStatus.OverwriteConfirmationRequired, sqlRace.Status);
            TestAssert.True(sqlRaceFs.TempDeleted, "Temp file must be deleted when SQL commit refuses unexpected target.");
            AssertBytesEqual(unexpectedTargetBytes, File.ReadAllBytes(raceSqlDest));
            AssertNoTempFiles(tempDir);

            // 2. Hard-link alias created after pre-check must remain blocked on both initial and retry calls.
            string hardLinkRaceDest = Path.Combine(tempDir, "race_hardlink.trc");
            bool hardLinkCreated = false;
            var aliasRaceFs = new RaceCreatingExportFileSystem(() =>
            {
                hardLinkCreated = CreateHardLinkW(hardLinkRaceDest, sourcePath, IntPtr.Zero);
            });
            TraceExportResult aliasInitial = await new TraceExporter(exportFileSystem: aliasRaceFs).ExportAsync(
                new TraceExportRequest(TraceExportKind.RawTrace, hardLinkRaceDest, meta, null, allowOverwrite: false));
            if (hardLinkCreated)
            {
                TestAssert.Equal(TraceExportStatus.SourceOverwriteBlocked, aliasInitial.Status);
                TestAssert.True(aliasRaceFs.TempDeleted, "Temp file must be deleted when late hard-link alias is blocked.");
                TraceExportResult aliasRetry = await new TraceExporter().ExportAsync(
                    new TraceExportRequest(TraceExportKind.RawTrace, hardLinkRaceDest, meta, null, allowOverwrite: true));
                TestAssert.Equal(TraceExportStatus.SourceOverwriteBlocked, aliasRetry.Status);
            }

            AssertBytesEqual(sourceBytes, File.ReadAllBytes(sourcePath));
            AssertNoTempFiles(tempDir);

            // 3. Directory created after pre-check must not be reported as Completed or OverwriteConfirmationRequired.
            string raceDirDest = Path.Combine(tempDir, "race_dir.trc");
            var dirRaceFs = new RaceCreatingExportFileSystem(() => Directory.CreateDirectory(raceDirDest));
            TraceExportResult dirRace = await new TraceExporter(exportFileSystem: dirRaceFs).ExportAsync(
                new TraceExportRequest(TraceExportKind.RawTrace, raceDirDest, meta, null, allowOverwrite: false));
            TestAssert.True(dirRace.Status != TraceExportStatus.Completed &&
                            dirRace.Status != TraceExportStatus.OverwriteConfirmationRequired,
                "Directory appearing before commit must fail instead of succeeding or prompting to overwrite.");
            TestAssert.True(dirRaceFs.TempDeleted, "Temp file must be deleted when directory appears before commit.");
            TestAssert.True(Directory.Exists(raceDirDest), "Unexpected directory must remain intact.");
            AssertNoTempFiles(tempDir);

            // 4. Direct FileSystemTraceExportFileSystem.CommitTempFile refuses unexpected target when allowOverwrite is false.
            string directTemp = Path.Combine(tempDir, ".aot-export-direct-" + Guid.NewGuid().ToString("N") + ".tmp");
            string directDest = Path.Combine(tempDir, "direct_late_target.trc");
            File.WriteAllBytes(directTemp, sourceBytes);
            File.WriteAllBytes(directDest, unexpectedTargetBytes);
            var realFs = new FileSystemTraceExportFileSystem();
            TestAssert.Throws<IOException>(() => realFs.CommitTempFile(directTemp, directDest, allowOverwrite: false));
            AssertBytesEqual(unexpectedTargetBytes, File.ReadAllBytes(directDest));
            realFs.DeleteTempFile(directTemp);
            AssertNoTempFiles(tempDir);
        }
        finally
        {
            CleanupTempDirectory(tempDir);
        }
    }

    private static List<List<string>> ParseRfc4180Csv(string text)
    {
        var rows = new List<List<string>>();
        var row = new List<string>();
        var field = new StringBuilder();
        bool inQuotes = false;

        for (int i = 0; i < text.Length; i++)
        {
            char ch = text[i];
            if (inQuotes)
            {
                if (ch == '"')
                {
                    if (i + 1 < text.Length && text[i + 1] == '"')
                    {
                        field.Append('"');
                        i++;
                    }
                    else
                    {
                        inQuotes = false;
                    }
                }
                else
                {
                    field.Append(ch);
                }
            }
            else if (ch == '"')
            {
                inQuotes = true;
            }
            else if (ch == ',')
            {
                row.Add(field.ToString());
                field.Clear();
            }
            else if (ch == '\r')
            {
                if (i + 1 < text.Length && text[i + 1] == '\n')
                {
                    i++;
                }

                row.Add(field.ToString());
                field.Clear();
                rows.Add(row);
                row = new List<string>();
            }
            else if (ch == '\n')
            {
                row.Add(field.ToString());
                field.Clear();
                rows.Add(row);
                row = new List<string>();
            }
            else
            {
                field.Append(ch);
            }
        }

        if (field.Length > 0 || row.Count > 0)
        {
            row.Add(field.ToString());
            rows.Add(row);
        }

        return rows;
    }

    private static void AssertBytesEqual(byte[] expected, byte[] actual)
    {
        TestAssert.Equal(expected.Length, actual.Length);
        for (int i = 0; i < expected.Length; i++)
        {
            if (expected[i] != actual[i])
            {
                throw new Exception("Byte mismatch at offset " + i + ": expected 0x" +
                                    expected[i].ToString("X2") + ", actual 0x" + actual[i].ToString("X2"));
            }
        }
    }

    private static void AssertNoTempFiles(string directory)
    {
        string[] leftovers = Directory.GetFiles(directory, ".aot-export-*.tmp");
        TestAssert.Equal(0, leftovers.Length);
    }

    private static byte[] Combine(params byte[][] parts)
    {
        int total = 0;
        for (int i = 0; i < parts.Length; i++)
        {
            total += parts[i].Length;
        }

        byte[] result = new byte[total];
        int offset = 0;
        for (int i = 0; i < parts.Length; i++)
        {
            Buffer.BlockCopy(parts[i], 0, result, offset, parts[i].Length);
            offset += parts[i].Length;
        }

        return result;
    }

    private static void AppendBytes(string path, byte[] bytes)
    {
        using var stream = new FileStream(path, FileMode.OpenOrCreate, FileAccess.Write, FileShare.ReadWrite);
        stream.Seek(0, SeekOrigin.End);
        stream.Write(bytes, 0, bytes.Length);
        stream.Flush();
    }

    private static string? TryGetShortPath(string path)
    {
        var sb = new StringBuilder(260);
        uint len = GetShortPathNameW(path, sb, (uint)sb.Capacity);
        if (len == 0 || len >= sb.Capacity)
        {
            return null;
        }

        return sb.ToString();
    }

    private static string CreateTempDirectory()
    {
        string path = Path.Combine(Path.GetTempPath(), "aot-issue14-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(path);
        return path;
    }

    private static void CleanupTempDirectory(string path)
    {
        try
        {
            if (Directory.Exists(path))
            {
                Directory.Delete(path, recursive: true);
            }
        }
        catch (IOException)
        {
        }
        catch (UnauthorizedAccessException)
        {
        }
    }

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool CreateHardLinkW(
        string lpFileName,
        string lpExistingFileName,
        IntPtr lpSecurityAttributes);

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern uint GetShortPathNameW(
        string lpszLongPath,
        StringBuilder lpszShortPath,
        uint cchBuffer);

    private sealed class FaultingExportFileSystem : ITraceExportFileSystem
    {
        private readonly FileSystemTraceExportFileSystem _inner = new();
        private readonly string _targetPath;
        private readonly Action? _onWrite;
        private readonly Action? _onCommit;

        public FaultingExportFileSystem(string targetPath, Action? onWrite = null, Action? onCommit = null)
        {
            _targetPath = targetPath;
            _onWrite = onWrite;
            _onCommit = onCommit;
        }

        public bool TempDeleted { get; private set; }

        public bool FileExists(string path) => _inner.FileExists(path);

        public bool DirectoryExists(string path) => _inner.DirectoryExists(path);

        public TraceExportAliasCheck CheckSourceAlias(
            string destinationPath,
            TraceExportSourceMetadata? source,
            ITraceFileHandle? openSourceHandle) =>
            _inner.CheckSourceAlias(destinationPath, source, openSourceHandle);

        public Stream CreateTempFile(string destinationPath, out string tempPath)
        {
            tempPath = Path.Combine(Path.GetDirectoryName(_targetPath)!, ".aot-export-fault-" + Guid.NewGuid().ToString("N") + ".tmp");
            return new FaultingStream(_onWrite);
        }

        public void CommitTempFile(string tempPath, string destinationPath, bool allowOverwrite)
        {
            _onCommit?.Invoke();
            _inner.CommitTempFile(tempPath, destinationPath, allowOverwrite);
        }

        public void DeleteTempFile(string tempPath)
        {
            TempDeleted = true;
            _inner.DeleteTempFile(tempPath);
        }
    }

    private sealed class FaultingStream : MemoryStream
    {
        private readonly Action? _onWrite;

        public FaultingStream(Action? onWrite)
        {
            _onWrite = onWrite;
        }

        public override void Write(byte[] buffer, int offset, int count)
        {
            _onWrite?.Invoke();
            base.Write(buffer, offset, count);
        }
    }

    private sealed class RaceCreatingExportFileSystem : ITraceExportFileSystem
    {
        private readonly FileSystemTraceExportFileSystem _inner = new();
        private readonly Action _onCreateTemp;
        private bool _triggered;

        public RaceCreatingExportFileSystem(Action onCreateTemp)
        {
            _onCreateTemp = onCreateTemp;
        }

        public bool TempDeleted { get; private set; }

        public bool FileExists(string path) => _inner.FileExists(path);

        public bool DirectoryExists(string path) => _inner.DirectoryExists(path);

        public TraceExportAliasCheck CheckSourceAlias(
            string destinationPath,
            TraceExportSourceMetadata? source,
            ITraceFileHandle? openSourceHandle) =>
            _inner.CheckSourceAlias(destinationPath, source, openSourceHandle);

        public Stream CreateTempFile(string destinationPath, out string tempPath)
        {
            Stream stream = _inner.CreateTempFile(destinationPath, out tempPath);
            if (!_triggered)
            {
                _triggered = true;
                _onCreateTemp();
            }

            return stream;
        }

        public void CommitTempFile(string tempPath, string destinationPath, bool allowOverwrite) =>
            _inner.CommitTempFile(tempPath, destinationPath, allowOverwrite);

        public void DeleteTempFile(string tempPath)
        {
            TempDeleted = true;
            _inner.DeleteTempFile(tempPath);
        }
    }
}

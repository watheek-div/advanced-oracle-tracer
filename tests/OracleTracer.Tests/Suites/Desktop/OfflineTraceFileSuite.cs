using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;
using System.Windows.Threading;
using OracleTracer.Connection;
using OracleTracer.Features.EventDetails;
using OracleTracer.Features.Toolbar;
using OracleTracer.Features.TraceEvents;
using OracleTracer.Parsing;
using OracleTracer.Paths;
using OracleTracer.Reading;
using OracleTracer.Sessions;
using OracleTracer.Tests.Suites.TraceEngine;
using OracleTracer.Tests.Support;
using OracleTracer.Tests.TestDoubles.Desktop;
using OracleTracer.Tests.TestDoubles.Oracle;
using OracleTracer.Tests.TestDoubles.Paths;

namespace OracleTracer.Tests.Suites.Desktop;

internal static class OfflineTraceFileSuite
{
    private const string SyntheticTracePathA = @"C:\synthetic\offline\trace_a.trc";
    private const string SyntheticTracePathB = @"C:\synthetic\offline\trace_b.trc";
    private static readonly Encoding Utf8NoBom =
        new UTF8Encoding(encoderShouldEmitUTF8Identifier: false, throwOnInvalidBytes: false);

    private const string RichSyntheticTrace =
        "PARSING IN CURSOR #101 len=84 dep=0 uid=1 oct=3 lid=1 tim=10 hv=1 ad='0' sqlid='sql_rich_1'\r\n" +
        "select id, label\r\n" +
        "from synth_items\r\n" +
        "where id = :id and note = :note\r\n" +
        "END OF STMT\r\n" +
        "PARSE #101:c=0,e=0,p=0,cr=0,cu=0,mis=0,r=0,dep=0,og=1,tim=11\r\n" +
        "BINDS #101:\r\n" +
        " bind 0: dty=2 mxl=22(22) mal=00 scl=00 pre=00 acflg=03 oacflg=00 oacfl2=0 size=24 offset=0\r\n" +
        "   bfp=0000000000000001 bln=22 avl=04 flg=02\r\n" +
        "   value=42\r\n" +
        " bind 1: name='p_literal_null' dty=1 mxl=32(04) mal=00 scl=00 pre=00 acflg=13 oacflg=08 oacfl2=1 size=32 offset=0\r\n" +
        "   bfp=0000000000000002 bln=32 avl=04 flg=00\r\n" +
        "   value=\"NULL\"\r\n" +
        " bind 2: dty=1 mxl=32(00) mal=00 scl=00 pre=00 acflg=01 oacflg=13 oacfl2=0 size=32 offset=0\r\n" +
        "   bfp=0000000000000003 bln=32 avl=00 flg=01\r\n" +
        "   value=NULL\r\n" +
        " bind 3: dty=1 mxl=32(00) mal=00 scl=00 pre=00 acflg=13 oacflg=08 oacfl2=1 size=32 offset=0\r\n" +
        "   bfp=0000000000000004 bln=32 avl=00 flg=00\r\n" +
        "   value=\"\"\r\n" +
        " bind 4: dty=2 mxl=22(22) mal=00 scl=00 pre=00 acflg=03 oacflg=00 oacfl2=0 size=24 offset=0\r\n" +
        "   bfp=0000000000000005 bln=22 avl=04 flg=02\r\n" +
        " bind 5: dty=1 mxl=64(32) mal=00 scl=00 pre=00 acflg=13 oacflg=08 oacfl2=1 size=64 offset=0\r\n" +
        "   bfp=0000000000000006 bln=64 avl=20 flg=00\r\n" +
        "   value=\"partial\r\n" +
        "EXEC #101:c=50,e=1250,r=1,tim=12\r\n" +
        "FETCH #101:c=7\r\n" +
        "WAIT #101: nam='synthetic zero wait' ela= 0\r\n" +
        "WAIT #101: nam='' ela= 19\r\n" +
        "ERROR #101: ORA-00001: synthetic unique constraint\r\n" +
        "STAT #101 id=1 cnt=1 pid=0 pos=1 obj=0 snap=1\r\n" +
        "CLOSE #101:c=1,e=3\r\n" +
        "XCTEND rlbk=0, rd_only=1, tim=20\r\n" +
        "EXEC #102:c=2,e=5,r=0";

    public static async Task TestLoaderReadsFromStartIncrementallyWithBomAndSplitUtf8()
    {
        string tempDir = CreateTempDirectory();
        try
        {
            string payload =
                "PARSING IN CURSOR #10 len=40 dep=0 uid=1 oct=3 lid=1 tim=1 hv=1 ad='0' sqlid='bom_sql'\r\n" +
                "select 'café € س 😀'\r\n" +
                "from synth_utf8\r\n" +
                "END OF STMT\r\n" +
                "EXEC #10:c=4,e=25,r=1\r\n" +
                "CLOSE #10:c=0,e=1";

            string tracePath = Path.Combine(tempDir, "bom_sample.trc");
            byte[] preamble = Encoding.UTF8.GetPreamble();
            byte[] body = Utf8NoBom.GetBytes(payload);
            byte[] combined = new byte[preamble.Length + body.Length];
            Buffer.BlockCopy(preamble, 0, combined, 0, preamble.Length);
            Buffer.BlockCopy(body, 0, combined, preamble.Length, body.Length);
            File.WriteAllBytes(tracePath, combined);

            var loader = new OfflineTraceFileLoader(readBufferSize: 13);
            var streamed = new List<TraceEvent>();
            long lastBytesRead = -1;
            int progressCalls = 0;

            OfflineTraceLoadResult result = await loader.LoadAsync(
                tracePath,
                (batch, progress) =>
                {
                    TestAssert.True(progress.BytesRead >= lastBytesRead, "Progress bytes must be monotonic.");
                    lastBytesRead = progress.BytesRead;
                    streamed.AddRange(batch);
                },
                progress =>
                {
                    progressCalls++;
                    TestAssert.True(progress.BytesRead >= lastBytesRead, "Progress bytes must not move backward.");
                    lastBytesRead = progress.BytesRead;
                });

            TestAssert.Equal(OfflineTraceLoadStatus.Completed, result.Status);
            TestAssert.Equal((long)combined.Length, result.BytesRead);
            TestAssert.Equal((long?)combined.Length, result.TotalBytes);
            TestAssert.Equal(1, result.TruncatedEventCount);
            TestAssert.True(progressCalls >= 0, "Progress callback count should be non-negative.");

            IReadOnlyList<TraceEvent> expected = TraceParser.Parse(payload);
            IncrementalTraceReaderFileSuite.AssertSameEvents(expected, streamed);
            TestAssert.Equal("select 'café € س 😀'\r\nfrom synth_utf8", streamed[0].SqlText);
            TestAssert.True(streamed[streamed.Count - 1].IsTruncated, "Trailing record without newline should be truncated.");

            using (var exclusive = new FileStream(tracePath, FileMode.Open, FileAccess.ReadWrite, FileShare.None))
            {
                TestAssert.True(exclusive.CanRead, "Loader must release read handle immediately.");
            }

            // Empty file.
            string emptyPath = Path.Combine(tempDir, "empty.trc");
            File.WriteAllBytes(emptyPath, Array.Empty<byte>());
            OfflineTraceLoadResult emptyResult = await loader.LoadAsync(emptyPath);
            TestAssert.Equal(OfflineTraceLoadStatus.Completed, emptyResult.Status);
            TestAssert.True(emptyResult.IsEmptyFile, "Zero-byte file must report IsEmptyFile.");
            TestAssert.True(!emptyResult.HasNoRecognizedRecords, "Zero-byte file should be empty rather than invalid.");
            TestAssert.Equal(0, emptyResult.EventCount);

            // Non-empty unrecognized text.
            string textNoisePath = Path.Combine(tempDir, "noise.txt");
            File.WriteAllText(textNoisePath, "not an oracle trace file\r\njust synthetic prose\r\n", Utf8NoBom);
            OfflineTraceLoadResult noiseResult = await loader.LoadAsync(textNoisePath);
            TestAssert.Equal(OfflineTraceLoadStatus.Completed, noiseResult.Status);
            TestAssert.True(noiseResult.HasNoRecognizedRecords, "Unrecognized file must report HasNoRecognizedRecords.");
            TestAssert.True(!noiseResult.ContainsNullBytes, "Plain text noise should not report null bytes.");

            // Binary file with null bytes.
            string binaryPath = Path.Combine(tempDir, "binary.trc");
            File.WriteAllBytes(binaryPath, new byte[] { 0x4D, 0x5A, 0x00, 0x90, 0x00, 0xFF });
            OfflineTraceLoadResult binaryResult = await loader.LoadAsync(binaryPath);
            TestAssert.Equal(OfflineTraceLoadStatus.Completed, binaryResult.Status);
            TestAssert.True(binaryResult.HasNoRecognizedRecords, "Binary file must report HasNoRecognizedRecords.");
            TestAssert.True(binaryResult.ContainsNullBytes, "Binary file should detect null bytes.");

            // Missing file, directory path, and invalid path.
            OfflineTraceLoadResult missingResult = await loader.LoadAsync(Path.Combine(tempDir, "missing.trc"));
            TestAssert.Equal(OfflineTraceLoadStatus.Missing, missingResult.Status);
            TestAssert.True(missingResult.IsError, "Missing file must be an error state.");

            OfflineTraceLoadResult dirResult = await loader.LoadAsync(tempDir);
            TestAssert.Equal(OfflineTraceLoadStatus.NotAFile, dirResult.Status);

            OfflineTraceLoadResult invalidResult = await loader.LoadAsync(@"C:\synthetic\..\invalid.trc");
            TestAssert.Equal(OfflineTraceLoadStatus.InvalidPath, invalidResult.Status);

            // Safe exception mapping (never echo raw secrets).
            var accessSource = new FakeTraceFileSource((_, _) =>
                throw new UnauthorizedAccessException("secret=SuperS3cretPath"));
            OfflineTraceLoadResult denied = await new OfflineTraceFileLoader(accessSource).LoadAsync(SyntheticTracePathA);
            TestAssert.Equal(OfflineTraceLoadStatus.AccessDenied, denied.Status);
            TestAssert.True(denied.Message.IndexOf("S3cret", StringComparison.OrdinalIgnoreCase) < 0,
                "AccessDenied message must not echo raw exception text.");

            var crashSource = new FakeTraceFileSource((_, _) =>
                throw new InvalidOperationException("password=TopS3cretValue"));
            OfflineTraceLoadResult failed = await new OfflineTraceFileLoader(crashSource).LoadAsync(SyntheticTracePathA);
            TestAssert.Equal(OfflineTraceLoadStatus.Unavailable, failed.Status);
            TestAssert.True(failed.Message.IndexOf("S3cret", StringComparison.OrdinalIgnoreCase) < 0,
                "Unexpected error message must not echo raw exception text.");
        }
        finally
        {
            CleanupTempDirectory(tempDir);
        }
    }

    public static async Task TestLoaderReadsConcurrentlyWithSharedWriter()
    {
        string tempDir = CreateTempDirectory();
        try
        {
            string tracePath = Path.Combine(tempDir, "shared_read.trc");
            string content =
                "PARSING IN CURSOR #20 len=25 dep=0 uid=1 oct=3 lid=1 tim=1 hv=1 ad='0' sqlid='shared_sql'\r\n" +
                "select col_s from synth_s\r\n" +
                "END OF STMT\r\n" +
                "EXEC #20:c=1,e=10,r=1\r\n";
            byte[] bytes = Utf8NoBom.GetBytes(content);
            File.WriteAllBytes(tracePath, bytes);

            using (var writerHandle = new FileStream(tracePath, FileMode.Open, FileAccess.Write, FileShare.Read))
            {
                TestAssert.True(writerHandle.CanWrite, "Writer handle should stay open.");
                OfflineTraceLoadResult result = await new OfflineTraceFileLoader(readBufferSize: 17).LoadAsync(tracePath);
                TestAssert.Equal(OfflineTraceLoadStatus.Completed, result.Status);
                TestAssert.Equal(3, result.EventCount);
            }
        }
        finally
        {
            CleanupTempDirectory(tempDir);
        }
    }

    public static async Task TestLoaderCancelsSlowFakeAndDisposesHandlesDeterministically()
    {
        // Pre-canceled token must never open source.
        var untouched = new FakeTraceFileSource();
        using (var preCanceled = new CancellationTokenSource())
        {
            preCanceled.Cancel();
            OfflineTraceLoadResult canceled = await new OfflineTraceFileLoader(untouched)
                .LoadAsync(SyntheticTracePathA, cancellationToken: preCanceled.Token);
            TestAssert.Equal(OfflineTraceLoadStatus.Canceled, canceled.Status);
        }

        TestAssert.Equal(0, untouched.OpenCallCount);

        // Slow blocked ReadAt returns Canceled immediately and disposes handle when unblocked.
        byte[] firstChunk = Utf8NoBom.GetBytes("EXEC #1:c=1,e=2,r=0\r\n");
        using var readStarted = new ManualResetEventSlim(false);
        using var releaseRead = new ManualResetEventSlim(false);
        int readCall = 0;

        var slowSource = new FakeTraceFileSource();
        slowSource.SetOpenHandler((_, _) =>
            TraceFileOpenResult.Opened(slowSource.CreateHandle(
                firstChunk,
                new TraceFileIdentity(1, 10),
                readOverride: (offset, buffer, index, count, _) =>
                {
                    int current = Interlocked.Increment(ref readCall);
                    if (current == 1)
                    {
                        int n = Math.Min(firstChunk.Length, count);
                        Buffer.BlockCopy(firstChunk, 0, buffer, index, n);
                        return n;
                    }

                    readStarted.Set();
                    releaseRead.Wait(5000);
                    return 0;
                })));

        using (var cts = new CancellationTokenSource())
        {
            var stopwatch = Stopwatch.StartNew();
            Task<OfflineTraceLoadResult> loadTask = new OfflineTraceFileLoader(slowSource)
                .LoadAsync(SyntheticTracePathA, cancellationToken: cts.Token);
            TestAssert.True(readStarted.Wait(2000), "Second read should block on background thread.");

            cts.Cancel();
            OfflineTraceLoadResult canceled = await TestWait.WithTimeout(loadTask, 2000);
            stopwatch.Stop();

            TestAssert.Equal(OfflineTraceLoadStatus.Canceled, canceled.Status);
            TestAssert.True(stopwatch.ElapsedMilliseconds < 1500, "Cancel must return promptly.");
        }

        releaseRead.Set();
        await WaitForHandlesReleasedAsync(slowSource, 2000);
        TestAssert.Equal(0, slowSource.ActiveHandleCount);
        TestAssert.Equal(slowSource.OpenCallCount, slowSource.DisposedHandleCount);

        // Handle returned right as token is canceled must still be disposed.
        using var raceCts = new CancellationTokenSource();
        var raceSource = new FakeTraceFileSource();
        raceSource.SetOpenHandler((_, _) =>
        {
            var handle = raceSource.CreateHandle(firstChunk, new TraceFileIdentity(1, 11));
            raceCts.Cancel();
            return TraceFileOpenResult.Opened(handle);
        });

        OfflineTraceLoadResult raceResult = await new OfflineTraceFileLoader(raceSource)
            .LoadAsync(SyntheticTracePathA, cancellationToken: raceCts.Token);
        TestAssert.Equal(OfflineTraceLoadStatus.Canceled, raceResult.Status);
        TestAssert.Equal(0, raceSource.ActiveHandleCount);
        TestAssert.Equal(raceSource.OpenCallCount, raceSource.DisposedHandleCount);
    }

    public static void TestViewModelOrderMissingVsZeroAndBindDetails()
    {
        SingleThreadTestContext.Run(async () =>
        {
            byte[] content = Utf8NoBom.GetBytes(RichSyntheticTrace);
            var source = new FakeTraceFileSource();
            source.SetOpenHandler((_, _) =>
                TraceFileOpenResult.Opened(source.CreateHandle(content, new TraceFileIdentity(1, 100))));

            using var vm = new MainViewModel(traceFileSource: source);
            OfflineTraceLoadResult result = await TestWait.WithTimeout(vm.OpenTraceFileAsync(SyntheticTracePathA), 2000);
            TestAssert.Equal(OfflineTraceLoadStatus.Completed, result.Status);

            // Ordered events.
            TestAssert.Equal(12, vm.TraceEvents.Count);
            for (int i = 0; i < vm.TraceEvents.Count; i++)
            {
                TestAssert.Equal((long)i, vm.TraceEvents[i].Sequence);
                TestAssert.Equal(i + 1, vm.TraceEvents[i].Number);
            }

            // PARSE with explicit zero values.
            TraceEventRow parse = vm.TraceEvents[2];
            TestAssert.Equal("PARSE", parse.Kind);
            TestAssert.Equal("0.000 ms", parse.ElapsedDisplay);
            TestAssert.Equal("0.000 ms (0 µs)", parse.ElapsedDetailDisplay);
            TestAssert.Equal("0.000 ms (0 µs)", parse.CpuDetailDisplay);
            TestAssert.Equal("0", parse.RowsDisplay);
            TestAssert.Equal("select id, label\r\nfrom synth_items\r\nwhere id = :id and note = :note", parse.SqlText);
            TestAssert.Equal("select id, label from synth_items where id = :id and note = :note", parse.Summary);

            // EXEC with rich bind states.
            TraceEventRow exec = vm.TraceEvents[3];
            TestAssert.Equal("EXEC", exec.Kind);
            TestAssert.Equal("1.250 ms", exec.ElapsedDisplay);
            TestAssert.Equal("1", exec.RowsDisplay);
            TestAssert.Equal(6, exec.BindVariables.Count);

            BindVariableRow b0 = exec.BindVariables[0];
            TestAssert.Equal("—", b0.NameDisplay);
            TestAssert.Equal("NUMBER (2)", b0.TypeDisplay);
            TestAssert.Equal("Value", b0.StateDisplay);
            TestAssert.Equal("42", b0.ValueDisplay);

            BindVariableRow b1 = exec.BindVariables[1];
            TestAssert.Equal("p_literal_null", b1.NameDisplay);
            TestAssert.Equal("VARCHAR2 (1)", b1.TypeDisplay);
            TestAssert.Equal("Value", b1.StateDisplay);
            TestAssert.Equal("NULL", b1.ValueDisplay);

            BindVariableRow b2 = exec.BindVariables[2];
            TestAssert.Equal("Null", b2.StateDisplay);
            TestAssert.Equal("—", b2.ValueDisplay);

            BindVariableRow b3 = exec.BindVariables[3];
            TestAssert.Equal("Empty", b3.StateDisplay);
            TestAssert.Equal("\"\"", b3.ValueDisplay);

            BindVariableRow b4 = exec.BindVariables[4];
            TestAssert.Equal("Missing", b4.StateDisplay);
            TestAssert.Equal("—", b4.ValueDisplay);

            BindVariableRow b5 = exec.BindVariables[5];
            TestAssert.Equal("Value (truncated)", b5.StateDisplay);
            TestAssert.Equal("partial", b5.ValueDisplay);

            // FETCH with missing elapsed and rows.
            TraceEventRow fetch = vm.TraceEvents[4];
            TestAssert.Equal("—", fetch.ElapsedDisplay);
            TestAssert.Equal("—", fetch.RowsDisplay);
            TestAssert.Equal("0.007 ms (7 µs)", fetch.CpuDetailDisplay);

            // WAIT zero vs empty name.
            TraceEventRow waitZero = vm.TraceEvents[5];
            TestAssert.Equal("WAIT", waitZero.Kind);
            TestAssert.Equal("0.000 ms", waitZero.ElapsedDisplay);
            TestAssert.Equal("—", waitZero.RowsDisplay);
            TestAssert.Equal("synthetic zero wait", waitZero.WaitDisplay);

            TraceEventRow waitEmpty = vm.TraceEvents[6];
            TestAssert.Equal("(empty wait name)", waitEmpty.WaitDisplay);

            // ERROR detail.
            TraceEventRow error = vm.TraceEvents[7];
            TestAssert.Equal("ERROR", error.Kind);
            TestAssert.Equal("ORA-00001: synthetic unique constraint", error.ErrorDisplay);
            TestAssert.Equal("—", error.ElapsedDisplay);
            TestAssert.Equal("—", error.RowsDisplay);

            // Trailing truncated EXEC.
            TraceEventRow truncatedExec = vm.TraceEvents[11];
            TestAssert.True(truncatedExec.IsTruncated, "Last record without newline must be truncated.");
            TestAssert.Equal("Truncated", truncatedExec.RecordStateDisplay);

            // Selection updates EventDetailsPanel and copy text on both tabs.
            vm.TraceEventsPanel.SelectedEvent = exec;
            TestAssert.True(vm.EventDetailsPanel.HasSelectedEvent, "Details panel should reflect selected event.");
            TestAssert.True(vm.EventDetailsPanel.SelectedEventHasBinds, "Details panel should report binds.");
            TestAssert.Equal("Bind variables (6)", vm.EventDetailsPanel.SelectedEventBindHeading);
            TestAssert.Equal(exec.SqlText, vm.GetCopyText());
            vm.EventDetailsPanel.DetailsTabIndex = 1;
            string rawCopy = vm.GetCopyText();
            TestAssert.True(rawCopy.IndexOf("EXEC #101:", StringComparison.Ordinal) >= 0, "Raw copy must include event record.");
            TestAssert.True(rawCopy.IndexOf("p_literal_null", StringComparison.Ordinal) >= 0, "Raw copy must include bind records.");

            // No stale parser pending labels.
            TestAssert.True(vm.FooterSourceText.IndexOf("pending", StringComparison.OrdinalIgnoreCase) < 0,
                "Footer source text must not say parser pending.");
            TestAssert.True(vm.FooterMetricsText.IndexOf("Not parsed", StringComparison.OrdinalIgnoreCase) < 0,
                "Footer metrics text must not say Not parsed.");
            TestAssert.True(vm.TraceEventsPanel.TraceFileStatusText.IndexOf("pending", StringComparison.OrdinalIgnoreCase) < 0,
                "Trace file status must not say parser pending.");
        });
    }

    public static void TestViewModelFilteringSearchAndSelectionClearing()
    {
        SingleThreadTestContext.Run(async () =>
        {
            byte[] content = Utf8NoBom.GetBytes(RichSyntheticTrace);
            var source = new FakeTraceFileSource();
            source.SetOpenHandler((_, _) =>
                TraceFileOpenResult.Opened(source.CreateHandle(content, new TraceFileIdentity(1, 101))));

            using var vm = new MainViewModel(traceFileSource: source);
            await TestWait.WithTimeout(vm.OpenTraceFileAsync(SyntheticTracePathA), 2000);
            TestAssert.Equal(12, vm.TraceEventsPanel.VisibleEventCount);

            // Filter by type WAIT.
            vm.TraceEventsPanel.SelectedEvent = vm.TraceEvents[3];
            vm.TraceEventsPanel.SelectedEventKind = "WAIT";
            TestAssert.Equal(2, vm.TraceEventsPanel.VisibleEventCount);
            TestAssert.True(vm.TraceEventsPanel.SelectedEvent is null, "Filtering out selected event must clear selection.");
            TestAssert.True(!vm.EventDetailsPanel.HasSelectedEvent, "Details panel must clear when selected event is filtered out.");

            // Filter by type ERROR.
            vm.TraceEventsPanel.SelectedEventKind = "ERROR";
            TestAssert.Equal(1, vm.TraceEventsPanel.VisibleEventCount);

            // Filter by type SQL.
            vm.TraceEventsPanel.SelectedEventKind = "SQL";
            TestAssert.Equal(5, vm.TraceEventsPanel.VisibleEventCount);

            // Search by bind value / name across all events.
            vm.TraceEventsPanel.SelectedEventKind = "All events";
            vm.TraceEventsPanel.EventSearchText = "p_literal_null";
            TestAssert.Equal(1, vm.TraceEventsPanel.VisibleEventCount);
            TestAssert.Equal("EXEC", vm.TraceEvents[3].Kind);

            // Search by ORA error code.
            vm.TraceEventsPanel.EventSearchText = "ORA-00001";
            TestAssert.Equal(1, vm.TraceEventsPanel.VisibleEventCount);

            // Non-matching search keeps filters enabled.
            vm.TraceEventsPanel.EventSearchText = "no-such-token-xyz";
            TestAssert.Equal(0, vm.TraceEventsPanel.VisibleEventCount);
            TestAssert.True(vm.CanFilterEvents, "Filters must remain enabled when loaded rows exist.");
            TestAssert.Equal("No matching events", vm.TraceEventsPanel.EventsEmptyTitle);

            // Clear resets everything.
            vm.ClearSelectedTraceFile();
            TestAssert.Equal(0, vm.TraceEvents.Count);
            TestAssert.Equal(string.Empty, vm.SelectedTraceFileName);
            TestAssert.Equal(string.Empty, vm.TraceEventsPanel.EventSearchText);
            TestAssert.Equal("All events", vm.TraceEventsPanel.SelectedEventKind);
        });
    }

    public static void TestViewModelSwitchFilesDuringLoadIgnoresStaleResults()
    {
        SingleThreadTestContext.Run(async () =>
        {
            byte[] fileAChunk1 = Utf8NoBom.GetBytes(
                "PARSING IN CURSOR #1 len=30 dep=0 uid=1 oct=3 lid=1 tim=1 hv=1 ad='0' sqlid='stale_a'\r\n" +
                "select STALE_FILE_A_SQL from synth_a\r\n" +
                "END OF STMT\r\n" +
                "EXEC #1:c=1,e=10,r=1\r\n");
            byte[] fileAChunk2 = Utf8NoBom.GetBytes("EXEC #1:c=2,e=20,r=2\r\n");
            byte[] fileBBytes = Utf8NoBom.GetBytes(
                "PARSING IN CURSOR #2 len=24 dep=0 uid=1 oct=3 lid=1 tim=1 hv=2 ad='0' sqlid='fresh_b'\r\n" +
                "select FILE_B_SQL from synth_b\r\n" +
                "END OF STMT\r\n" +
                "EXEC #2:c=3,e=30,r=3\r\n");

            using var fileABlocked = new ManualResetEventSlim(false);
            using var releaseFileA = new ManualResetEventSlim(false);
            int fileAReads = 0;

            var source = new FakeTraceFileSource();
            source.SetOpenHandler((path, _) =>
            {
                if (path.IndexOf("trace_a.trc", StringComparison.OrdinalIgnoreCase) >= 0)
                {
                    return TraceFileOpenResult.Opened(source.CreateHandle(
                        fileAChunk1,
                        new TraceFileIdentity(1, 200),
                        readOverride: (offset, buffer, index, count, _) =>
                        {
                            int step = Interlocked.Increment(ref fileAReads);
                            if (step == 1)
                            {
                                int n = Math.Min(fileAChunk1.Length, count);
                                Buffer.BlockCopy(fileAChunk1, 0, buffer, index, n);
                                return n;
                            }

                            if (step == 2)
                            {
                                fileABlocked.Set();
                                releaseFileA.Wait(5000);
                                int n = Math.Min(fileAChunk2.Length, count);
                                Buffer.BlockCopy(fileAChunk2, 0, buffer, index, n);
                                return n;
                            }

                            return 0;
                        }));
                }

                return TraceFileOpenResult.Opened(source.CreateHandle(fileBBytes, new TraceFileIdentity(1, 201)));
            });

            using var vm = new MainViewModel(traceFileSource: source);
            Task<OfflineTraceLoadResult> taskA = vm.OpenTraceFileAsync(SyntheticTracePathA);
            TestAssert.True(fileABlocked.Wait(2000), "File A should pause on second read.");

            DateTime batchDeadline = DateTime.UtcNow.AddSeconds(2);
            while (vm.TraceEvents.Count == 0 && DateTime.UtcNow < batchDeadline)
            {
                await Task.Delay(5);
            }

            TestAssert.True(vm.TraceEvents.Count > 0, "File A initial batch should appear before switching files.");
            vm.TraceEventsPanel.SelectedEvent = vm.TraceEvents[0];
            TestAssert.True(vm.EventDetailsPanel.HasSelectedEvent, "File A event should be selected before switch.");

            // Switch to File B while File A is still loading.
            OfflineTraceLoadResult resultB = await TestWait.WithTimeout(vm.OpenTraceFileAsync(SyntheticTracePathB), 2000);
            TestAssert.Equal(OfflineTraceLoadStatus.Completed, resultB.Status);
            TestAssert.Equal("trace_b.trc", vm.SelectedTraceFileName);
            TestAssert.Equal(3, vm.TraceEvents.Count);
            TestAssert.Equal("fresh_b", vm.TraceEvents[0].SqlId);
            TestAssert.True(!vm.EventDetailsPanel.HasSelectedEvent, "Switching files must clear stale event details.");

            // Release File A; stale callbacks must not pollute File B.
            releaseFileA.Set();
            OfflineTraceLoadResult staleA = await TestWait.WithTimeout(taskA, 2000);
            TestAssert.Equal(OfflineTraceLoadStatus.Canceled, staleA.Status);

            await WaitForHandlesReleasedAsync(source, 2000);
            TestAssert.Equal("trace_b.trc", vm.SelectedTraceFileName);
            TestAssert.Equal(3, vm.TraceEvents.Count);
            for (int i = 0; i < vm.TraceEvents.Count; i++)
            {
                TestAssert.True(vm.TraceEvents[i].Statement.IndexOf("STALE_FILE_A_SQL", StringComparison.Ordinal) < 0,
                    "Stale File A events must never appear after switching to File B.");
            }

            TestAssert.Equal(0, source.ActiveHandleCount);
        });
    }

    public static void TestViewModelCancelAndDisposePreventStaleCallbacks()
    {
        SingleThreadTestContext.Run(async () =>
        {
            byte[] chunk1 = Utf8NoBom.GetBytes(
                "PARSING IN CURSOR #9 len=25 dep=0 uid=1 oct=3 lid=1 tim=1 hv=1 ad='0' sqlid='cancel_sql'\r\n" +
                "select CANCEL_ROW from synth_c\r\n" +
                "END OF STMT\r\n");
            byte[] chunk2 = Utf8NoBom.GetBytes("EXEC #9:c=1,e=10,r=1\r\n");

            using var blocked = new ManualResetEventSlim(false);
            using var release = new ManualResetEventSlim(false);
            int readStep = 0;

            var source = new FakeTraceFileSource();
            source.SetOpenHandler((_, _) =>
                TraceFileOpenResult.Opened(source.CreateHandle(
                    chunk1,
                    new TraceFileIdentity(1, 300),
                    readOverride: (offset, buffer, index, count, _) =>
                    {
                        int step = Interlocked.Increment(ref readStep);
                        if (step == 1)
                        {
                            int n = Math.Min(chunk1.Length, count);
                            Buffer.BlockCopy(chunk1, 0, buffer, index, n);
                            return n;
                        }

                        if (step == 2)
                        {
                            blocked.Set();
                            release.Wait(5000);
                            int n = Math.Min(chunk2.Length, count);
                            Buffer.BlockCopy(chunk2, 0, buffer, index, n);
                            return n;
                        }

                        return 0;
                    })));

            using var vm = new MainViewModel(traceFileSource: source);
            Task<OfflineTraceLoadResult> loadTask = vm.OpenTraceFileAsync(SyntheticTracePathA);
            TestAssert.True(blocked.Wait(2000), "Load should block on second read.");

            TestAssert.True(vm.CancelTraceFileLoad(), "CancelTraceFileLoad should cancel active load.");
            OfflineTraceLoadResult canceled = await TestWait.WithTimeout(loadTask, 2000);
            TestAssert.Equal(OfflineTraceLoadStatus.Canceled, canceled.Status);
            TestAssert.Equal(0, vm.TraceEvents.Count);
            TestAssert.True(!vm.EventDetailsPanel.HasSelectedEvent, "Cancel must clear event details.");
            TestAssert.Equal("Canceled", vm.TraceEventsPanel.TraceFileStatusText);

            release.Set();
            await WaitForHandlesReleasedAsync(source, 2000);
            TestAssert.Equal(0, vm.TraceEvents.Count);
            TestAssert.Equal(0, source.ActiveHandleCount);

            // Dispose during active load must suppress late completion callbacks.
            blocked.Reset();
            release.Reset();
            readStep = 0;
            int completedAfterDispose = 0;
            var disposingVm = new MainViewModel(traceFileSource: source);
            disposingVm.TraceEventsPanel.TraceFileLoadCompleted += (_, _) => Interlocked.Increment(ref completedAfterDispose);

            Task<OfflineTraceLoadResult> closingTask = disposingVm.OpenTraceFileAsync(SyntheticTracePathA);
            TestAssert.True(blocked.Wait(2000), "Closing load should block on second read.");

            disposingVm.Dispose();
            OfflineTraceLoadResult closingResult = await TestWait.WithTimeout(closingTask, 2000);
            TestAssert.Equal(OfflineTraceLoadStatus.Canceled, closingResult.Status);

            release.Set();
            await WaitForHandlesReleasedAsync(source, 2000);
            TestAssert.Equal(0, Volatile.Read(ref completedAfterDispose));
            TestAssert.Equal(0, source.ActiveHandleCount);
        });
    }

    public static void TestViewModelEmptyInvalidAndInaccessibleStatesSafely()
    {
        SingleThreadTestContext.Run(async () =>
        {
            var source = new FakeTraceFileSource();
            using var vm = new MainViewModel(traceFileSource: source);

            // Empty.
            source.SetOpenHandler((_, _) =>
                TraceFileOpenResult.Opened(source.CreateHandle(Array.Empty<byte>(), new TraceFileIdentity(1, 400))));
            OfflineTraceLoadResult empty = await TestWait.WithTimeout(vm.OpenTraceFileAsync(SyntheticTracePathA), 2000);
            TestAssert.True(empty.IsEmptyFile, "Empty file should report IsEmptyFile.");
            TestAssert.True(!vm.TraceEventsPanel.IsTraceFileError, "Empty file is not an error state.");
            TestAssert.Equal("Empty trace file", vm.TraceEventsPanel.EventsEmptyTitle);
            TestAssert.True(!vm.CanFilterEvents, "Filter should be disabled with zero events.");

            // Non-empty unrecognized.
            source.SetOpenHandler((_, _) =>
                TraceFileOpenResult.Opened(source.CreateHandle(Utf8NoBom.GetBytes("garbage text"), new TraceFileIdentity(1, 401))));
            OfflineTraceLoadResult invalid = await TestWait.WithTimeout(vm.OpenTraceFileAsync(SyntheticTracePathA), 2000);
            TestAssert.True(invalid.HasNoRecognizedRecords, "Invalid text should report HasNoRecognizedRecords.");
            TestAssert.True(!vm.TraceEventsPanel.IsTraceFileError, "Unrecognized file uses honest pending state.");
            TestAssert.Equal("No recognized trace records", vm.TraceEventsPanel.EventsEmptyTitle);

            // Access denied.
            source.SetOpenHandler((_, _) => throw new UnauthorizedAccessException("secret=S3cret"));
            OfflineTraceLoadResult denied = await TestWait.WithTimeout(vm.OpenTraceFileAsync(SyntheticTracePathA), 2000);
            TestAssert.Equal(OfflineTraceLoadStatus.AccessDenied, denied.Status);
            TestAssert.True(vm.TraceEventsPanel.IsTraceFileError, "Access denied must set error state.");
            TestAssert.True(vm.TraceEventsPanel.IsEmptyErrorState, "Empty error state must be active.");
            TestAssert.True(vm.TraceEventsPanel.TraceFileStatusText.IndexOf("S3cret", StringComparison.OrdinalIgnoreCase) < 0,
                "Status text must stay safe.");
        });
    }

    public static void TestOfflineOpenWorksWithoutLoginAndPreservesSessionsAndPaths()
    {
        SingleThreadTestContext.Run(async () =>
        {
            var probe = new FakeTraceFileProbe((_, _) => TraceFileProbeResult.Accessible(512));
            var source = new FakeTraceFileSource();
            source.SetOpenHandler((_, _) =>
                TraceFileOpenResult.Opened(source.CreateHandle(Utf8NoBom.GetBytes(RichSyntheticTrace), new TraceFileIdentity(1, 500))));
            var connection = new FakeOracleConnection(
                new DatabaseIdentity("TESTDB", "INST1"),
                _ => Task.FromResult<IReadOnlyList<OracleSessionInfo>>(new[]
                {
                    new OracleSessionInfo(
                        44, 440, "APP", "ws-1", "app.exe", "ACTIVE", "sql44", "ENABLED",
                        "/u01/trace/ora_44.trc", "DEDICATED")
                }));
            var connector = new FakeOracleConnector((_, _) => Task.FromResult<IOracleDatabaseConnection>(connection));

            using var vm = new MainViewModel(connector, probe, source);
            TestAssert.True(!vm.IsConnected, "Should start disconnected.");
            TestAssert.True(vm.CanOpenTraceFile, "Open .trc must work without connecting.");

            OfflineTraceLoadResult loaded = await TestWait.WithTimeout(vm.OpenTraceFileAsync(SyntheticTracePathA), 2000);
            TestAssert.Equal(OfflineTraceLoadStatus.Completed, loaded.Status);
            TestAssert.Equal(12, vm.TraceEvents.Count);
            vm.TraceEventsPanel.SelectedEvent = vm.TraceEvents[3];

            await TestWait.WithTimeout(vm.ApplyTracePathPolicyAsync(
                new TracePathAccessPolicy(false, new[] { TracePathMapping.Create("/u01/trace", @"Z:\trace") })), 2000);
            await TestWait.WithTimeout(vm.ConnectAsync(SyntheticConnectionData.CreateSettings(), TimeSpan.FromSeconds(2)), 2000);
            await TestWait.WithTimeout(vm.LastRefreshTask, 2000);

            vm.SessionsPanel.SelectedSession = vm.Sessions[0];
            TracePathResolutionResult resolved = await TestWait.WithTimeout(vm.SessionsPanel.TracePathPanel.LastResolutionTask, 2000);
            TestAssert.Equal(TracePathResolutionStatus.Resolved, resolved.Status);
            TestAssert.Equal("/u01/trace/ora_44.trc", vm.GetSelectedOriginalTracePath());
            TestAssert.Equal("trace_a.trc", vm.SelectedTraceFileName);
            TestAssert.Equal(12, vm.TraceEvents.Count);
            TestAssert.Equal("EXEC", vm.TraceEventsPanel.SelectedEvent!.Kind);

            await TestWait.WithTimeout(vm.DisconnectAsync(), 2000);
            TestAssert.Equal(0, vm.Sessions.Count);
            TestAssert.Equal("trace_a.trc", vm.SelectedTraceFileName);
            TestAssert.Equal(12, vm.TraceEvents.Count);
            TestAssert.Equal("EXEC", vm.TraceEventsPanel.SelectedEvent!.Kind);
        });
    }

    public static void TestOfflineTraceViewsBindAndSelectTextOnSta()
    {
        WpfStaHost.EnsureApplication();
        SynchronizationContext? previousContext = SynchronizationContext.Current;
        SynchronizationContext.SetSynchronizationContext(
            new DispatcherSynchronizationContext(Dispatcher.CurrentDispatcher));
        try
        {
            RunOfflineTraceViewsBindAndSelectTextOnSta();
        }
        finally
        {
            SynchronizationContext.SetSynchronizationContext(previousContext);
        }
    }

    private static void RunOfflineTraceViewsBindAndSelectTextOnSta()
    {

        byte[] content = Utf8NoBom.GetBytes(RichSyntheticTrace);
        using var gateStarted = new ManualResetEventSlim(false);
        using var releaseGate = new ManualResetEventSlim(false);
        bool gateFirstLoad = true;

        var source = new FakeTraceFileSource();
        source.SetOpenHandler((_, _) =>
        {
            if (gateFirstLoad)
            {
                gateFirstLoad = false;
                return TraceFileOpenResult.Opened(source.CreateHandle(
                    content,
                    new TraceFileIdentity(1, 600),
                    readOverride: (offset, buffer, index, count, _) =>
                    {
                        gateStarted.Set();
                        releaseGate.Wait(5000);
                        int available = (int)Math.Min(count, content.Length - offset);
                        if (available <= 0)
                        {
                            return 0;
                        }

                        Buffer.BlockCopy(content, (int)offset, buffer, index, available);
                        return available;
                    }));
            }

            return TraceFileOpenResult.Opened(source.CreateHandle(content, new TraceFileIdentity(1, 601)));
        });

        using var vm = new MainViewModel(traceFileSource: source);
        var toolbarView = new ToolbarView { DataContext = vm.Toolbar };
        var headerView = new TraceEventsHeaderView { DataContext = vm.TraceEventsPanel };
        var eventsView = new TraceEventsView { DataContext = vm.TraceEventsPanel };
        var detailsView = new EventDetailsView { DataContext = vm.EventDetailsPanel };
        WpfStaHost.PumpDispatcher();

        // Toolbar Open .trc enabled disconnected with updated tooltip.
        Button openButton = WpfStaHost.RequireControl<Button>(toolbarView, "OpenTraceFileButton");
        TestAssert.True(openButton.IsEnabled, "Open .trc must be enabled without login.");
        string openToolTip = openButton.ToolTip as string ?? string.Empty;
        TestAssert.True(openToolTip.IndexOf("pending", StringComparison.OrdinalIgnoreCase) < 0,
            "Open .trc tooltip must not say parsing is pending.");

        // Start gated load to verify Cancel button visibility while loading.
        Task<OfflineTraceLoadResult> loadTask = vm.OpenTraceFileAsync(SyntheticTracePathA);
        TestAssert.True(gateStarted.Wait(2000), "Load should start on background thread.");
        WpfStaHost.PumpDispatcher();

        Button cancelButton = WpfStaHost.RequireControl<Button>(headerView, "CancelTraceFileButton");
        TextBlock fileNameBlock = WpfStaHost.RequireControl<TextBlock>(headerView, "TraceFileNameTextBlock");
        TextBlock statusBlock = WpfStaHost.RequireControl<TextBlock>(headerView, "TraceFileStatusTextBlock");
        TestAssert.Equal("trace_a.trc", fileNameBlock.Text);
        TestAssert.Equal(Visibility.Visible, cancelButton.Visibility);
        TestAssert.True(statusBlock.Text.IndexOf("Reading", StringComparison.OrdinalIgnoreCase) >= 0,
            "Status strip should display reading progress while loading.");

        releaseGate.Set();
        DateTime deadline = DateTime.UtcNow.AddSeconds(2);
        while (!loadTask.IsCompleted)
        {
            if (DateTime.UtcNow >= deadline)
            {
                throw new Exception("Timed out waiting for trace load on STA.");
            }

            WpfStaHost.PumpDispatcher(DispatcherPriority.Background);
            Thread.Sleep(5);
        }

        OfflineTraceLoadResult completed = loadTask.GetAwaiter().GetResult();
        TestAssert.Equal(OfflineTraceLoadStatus.Completed, completed.Status);
        WpfStaHost.PumpDispatcher();

        TestAssert.Equal(Visibility.Collapsed, cancelButton.Visibility);
        TestAssert.True(statusBlock.Text.IndexOf("Loaded 12 events", StringComparison.Ordinal) >= 0,
            "Status strip should report loaded count.");
        TestAssert.True(statusBlock.Text.IndexOf("pending", StringComparison.OrdinalIgnoreCase) < 0,
            "Status strip must not say parser pending.");

        // Header bindings active.
        TextBox searchBox = WpfStaHost.RequireControl<TextBox>(headerView, "EventsSearchTextBox");
        ComboBox kindCombo = WpfStaHost.RequireControl<ComboBox>(headerView, "EventKindComboBox");
        BindingExpression? searchBinding = BindingOperations.GetBindingExpression(searchBox, TextBox.TextProperty);
        TestAssert.True(searchBinding is not null && searchBinding.Status == BindingStatus.Active, "Search binding must be active.");
        TestAssert.True(searchBox.IsEnabled, "Search box should enable once events load.");
        TestAssert.True(kindCombo.IsEnabled, "Event kind filter should enable once events load.");

        // Grid columns.
        DataGrid grid = WpfStaHost.RequireControl<DataGrid>(eventsView, "TraceEventsDataGrid");
        TestAssert.Equal(5, grid.Columns.Count);
        TestAssert.Equal("#", grid.Columns[0].Header);
        TestAssert.Equal("Type", grid.Columns[1].Header);
        TestAssert.Equal("Statement / Event", grid.Columns[2].Header);
        TestAssert.Equal("Elapsed", grid.Columns[3].Header);
        TestAssert.Equal("Rows", grid.Columns[4].Header);
        TestAssert.Equal(12, grid.Items.Count);

        // Select EXEC with binds and verify details bindings and copy selection.
        vm.TraceEventsPanel.SelectedEvent = vm.TraceEvents[3];
        WpfStaHost.PumpDispatcher();

        DataGrid bindGrid = WpfStaHost.RequireControl<DataGrid>(detailsView, "BindVariablesDataGrid");
        TestAssert.Equal(5, bindGrid.Columns.Count);
        TestAssert.Equal("Pos", bindGrid.Columns[0].Header);
        TestAssert.Equal("Name", bindGrid.Columns[1].Header);
        TestAssert.Equal("Type", bindGrid.Columns[2].Header);
        TestAssert.Equal("State", bindGrid.Columns[3].Header);
        TestAssert.Equal("Value", bindGrid.Columns[4].Header);
        TestAssert.Equal(6, bindGrid.Items.Count);

        TextBox sqlBox = WpfStaHost.RequireControl<TextBox>(detailsView, "StatementTextBox");
        TextBox rawEventBox = WpfStaHost.RequireControl<TextBox>(detailsView, "RawEventTextBox");
        TextBox rawBindsBox = WpfStaHost.RequireControl<TextBox>(detailsView, "RawBindsTextBox");
        TextBlock elapsedBlock = WpfStaHost.RequireControl<TextBlock>(detailsView, "ElapsedValueTextBlock");
        TextBlock cpuBlock = WpfStaHost.RequireControl<TextBlock>(detailsView, "CpuValueTextBlock");
        TextBlock rowsBlock = WpfStaHost.RequireControl<TextBlock>(detailsView, "RowsValueTextBlock");
        TextBlock stateBlock = WpfStaHost.RequireControl<TextBlock>(detailsView, "RecordStateValueTextBlock");

        TestAssert.True(sqlBox.IsReadOnly && rawEventBox.IsReadOnly && rawBindsBox.IsReadOnly,
            "SQL and raw record text boxes must be read-only and selectable.");
        TestAssert.Equal("1.250 ms (1250 µs)", elapsedBlock.Text);
        TestAssert.Equal("0.050 ms (50 µs)", cpuBlock.Text);
        TestAssert.Equal("1", rowsBlock.Text);
        TestAssert.Equal("Complete", stateBlock.Text);

        // Measure/arrange so IsVisible evaluates cleanly on selected text checks.
        detailsView.Measure(new Size(420, 600));
        detailsView.Arrange(new Rect(0, 0, 420, 600));
        detailsView.UpdateLayout();
        WpfStaHost.PumpDispatcher();

        sqlBox.Select(0, 6);
        TestAssert.Equal("select", detailsView.GetSelectedText());

        vm.EventDetailsPanel.DetailsTabIndex = 1;
        detailsView.UpdateLayout();
        WpfStaHost.PumpDispatcher();
        rawBindsBox.Select(0, 7);
        TestAssert.Equal(rawBindsBox.Text.Substring(0, 7), detailsView.GetSelectedText());

        // MainWindow layout check at minimum size without opening any DB connection.
        var window = new MainWindow();
        try
        {
            window.Measure(new Size(760, 460));
            window.Arrange(new Rect(0, 0, 760, 460));
            window.UpdateLayout();
        }
        finally
        {
            window.Close();
        }
    }

    private static async Task WaitForHandlesReleasedAsync(FakeTraceFileSource source, int timeoutMs)
    {
        DateTime deadline = DateTime.UtcNow.AddMilliseconds(timeoutMs);
        while (source.ActiveHandleCount > 0 && DateTime.UtcNow < deadline)
        {
            await Task.Delay(5);
        }
    }

    private static string CreateTempDirectory()
    {
        string path = Path.Combine(Path.GetTempPath(), "aot-issue10-" + Guid.NewGuid().ToString("N"));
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
}

using System;
using System.Collections.Generic;
using System.IO;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using OracleTracer.Parsing;
using OracleTracer.Reading;
using OracleTracer.Tests.Support;

namespace OracleTracer.Tests.Suites.TraceEngine;

internal static class IncrementalTraceReaderFileSuite
{
    private static readonly Encoding Utf8NoBom = new UTF8Encoding(encoderShouldEmitUTF8Identifier: false, throwOnInvalidBytes: false);

    public static async Task TestBaselineOffsetReadsOnlyAppendedDataAndReleasesHandles()
    {
        string tempDir = CreateTempDirectory();
        try
        {
            string tracePath = Path.Combine(tempDir, "session_baseline.trc");
            string preCapture =
                "*** 2026-01-01 synthetic pre-capture header padding line to exceed 256 bytes for fingerprint checks\r\n" +
                "PARSING IN CURSOR #1 len=30 dep=0 uid=1 oct=1 lid=1 tim=1 hv=1 ad='0' sqlid='pre_sql_1'\r\n" +
                "select pre_capture_col from synth_pre_table where pre_capture_flag = 'BEFORE_START_0001'\r\n" +
                "END OF STMT\r\n" +
                "PARSE #1:c=1,e=2,r=0\r\n" +
                "EXEC #1:c=3,e=4,r=1\r\n";
            byte[] preBytes = Utf8NoBom.GetBytes(preCapture);
            TestAssert.True(preBytes.Length > 256, "Pre-capture content should exceed prefix fingerprint size.");
            File.WriteAllBytes(tracePath, preBytes);

            using var session = new IncrementalTraceSession(new IncrementalTraceReader(tracePath), new TraceParser());
            TraceReadResult baseline = await session.CaptureBaselineAsync();
            TestAssert.Equal(TraceReadStatus.BaselineRecorded, baseline.Status);
            TestAssert.Equal((long)preBytes.Length, baseline.InitialOffset);
            TestAssert.Equal((long)preBytes.Length, baseline.Offset);
            TestAssert.True(!baseline.HasText, "Baseline must not emit pre-capture text.");

            // No new bytes yet.
            TraceParserReadResult idle = await session.ReadOnceAsync();
            TestAssert.Equal(TraceReadStatus.NoNewData, idle.ReadResult.Status);
            TestAssert.Equal(0, idle.Events.Count);

            string appended =
                "PARSING IN CURSOR #2 len=36 dep=0 uid=1 oct=3 lid=1 tim=2 hv=2 ad='0' sqlid='post_sql_2'\r\n" +
                "select 'café' from synth_post\r\n" +
                "END OF STMT\r\n" +
                "EXEC #2:c=5,e=10,r=2\r\n" +
                "CLOSE #2:c=1,e=2";
            AppendBytes(tracePath, Utf8NoBom.GetBytes(appended));

            TraceParserReadResult read = await session.ReadOnceAsync();
            TestAssert.Equal(TraceReadStatus.Data, read.ReadResult.Status);
            TestAssert.Equal((long)Utf8NoBom.GetByteCount(appended), read.ReadResult.BytesRead);
            TestAssert.Equal((long)preBytes.Length + Utf8NoBom.GetByteCount(appended), read.ReadResult.Offset);

            var actualEvents = new List<TraceEvent>(read.Events);
            TraceParserReadResult drained = await session.DrainAndFlushAsync();
            TestAssert.Equal(TraceReadStatus.Completed, drained.ReadResult.Status);
            TestAssert.True(drained.ReadResult.IsFinalized, "Final drain should finalize cleanly.");
            actualEvents.AddRange(drained.Events);

            IReadOnlyList<TraceEvent> expectedEvents = TraceParser.Parse(appended);
            AssertSameEvents(expectedEvents, actualEvents);
            TestAssert.True(actualEvents[3].IsTruncated, "Trailing record without newline should flush as truncated.");

            // Second drain must be a safe no-op without duplicating events.
            TraceParserReadResult secondDrain = await session.DrainAndFlushAsync();
            TestAssert.Equal(TraceReadStatus.AlreadyFinalized, secondDrain.ReadResult.Status);
            TestAssert.Equal(0, secondDrain.Events.Count);

            AssertExclusiveOpenSucceeds(tracePath);
        }
        finally
        {
            CleanupTempDirectory(tempDir);
        }
    }

    public static async Task TestInitiallyAbsentFileHandlesDelayedSplitWritesAndUtf8Bom()
    {
        string tempDir = CreateTempDirectory();
        try
        {
            string tracePath = Path.Combine(tempDir, "session_absent.trc");
            var options = new TraceFileReaderOptions(readBufferSize: 1, maxBytesPerRead: 1);
            using var session = new IncrementalTraceSession(new IncrementalTraceReader(tracePath, options), new TraceParser());

            TraceReadResult baseline = await session.CaptureBaselineAsync();
            TestAssert.Equal(TraceReadStatus.WaitingForFile, baseline.Status);
            TestAssert.Equal(0L, baseline.InitialOffset);
            TestAssert.Equal(0L, baseline.Offset);

            TraceParserReadResult stillWaiting = await session.ReadOnceAsync();
            TestAssert.Equal(TraceReadStatus.WaitingForFile, stillWaiting.ReadResult.Status);
            TestAssert.Equal(0, stillWaiting.Events.Count);

            string payloadWithoutBom =
                "PARSING IN CURSOR #101 len=40 dep=0 uid=1 oct=3 lid=1 tim=10 hv=3 ad='0' sqlid='bom_utf8'\r\n" +
                "select 'café € س 😀'\r\n" +
                "from synth_utf8\r\n" +
                "END OF STMT\r\n" +
                "EXEC #101:c=4,e=9,r=1\r\n" +
                "WAIT #101: nam='synthetic utf8 wait' ela= 12";

            byte[] preamble = Encoding.UTF8.GetPreamble();
            byte[] payloadBytes = Utf8NoBom.GetBytes(payloadWithoutBom);
            byte[] fullBytes = new byte[preamble.Length + payloadBytes.Length];
            Buffer.BlockCopy(preamble, 0, fullBytes, 0, preamble.Length);
            Buffer.BlockCopy(payloadBytes, 0, fullBytes, preamble.Length, payloadBytes.Length);

            var actualEvents = new List<TraceEvent>();
            for (int i = 0; i < fullBytes.Length; i++)
            {
                AppendSingleByte(tracePath, fullBytes[i]);
                TraceParserReadResult step = await session.ReadOnceAsync();
                TestAssert.Equal(TraceReadStatus.Data, step.ReadResult.Status);
                TestAssert.Equal(1L, step.ReadResult.BytesRead);
                actualEvents.AddRange(step.Events);
            }

            TraceParserReadResult finalDrain = await session.DrainAndFlushAsync();
            TestAssert.Equal(TraceReadStatus.Completed, finalDrain.ReadResult.Status);
            TestAssert.True(finalDrain.ReadResult.IsFinalized, "Final drain should complete cleanly.");
            actualEvents.AddRange(finalDrain.Events);

            IReadOnlyList<TraceEvent> expected = TraceParser.Parse(payloadWithoutBom);
            AssertSameEvents(expected, actualEvents);
            TestAssert.Equal("select 'café € س 😀'\r\nfrom synth_utf8", actualEvents[0].SqlText);
            TestAssert.Equal(TraceEventKind.Wait, actualEvents[3].Kind);
            TestAssert.True(actualEvents[3].IsTruncated, "Trailing WAIT line should flush as truncated.");

            AssertExclusiveOpenSucceeds(tracePath);
        }
        finally
        {
            CleanupTempDirectory(tempDir);
        }
    }

    public static async Task TestConcurrentWriterWithStrictReadSharingMatchesWholeParse()
    {
        string tempDir = CreateTempDirectory();
        try
        {
            string tracePath = Path.Combine(tempDir, "session_concurrent.trc");
            string preCapture =
                "*** 2026-01-01 synthetic baseline marker before concurrent capture\r\n" +
                "PARSING IN CURSOR #10 len=20 dep=0 uid=1 oct=1 lid=1 tim=1 hv=1 ad='0' sqlid='ignore_me'\r\n" +
                "select old_row from synth_old\r\n" +
                "END OF STMT\r\n" +
                "EXEC #10:c=1,e=1,r=1\r\n";
            File.WriteAllBytes(tracePath, Utf8NoBom.GetBytes(preCapture));

            var options = new TraceFileReaderOptions(readBufferSize: 23, maxBytesPerRead: 53);
            using var session = new IncrementalTraceSession(new IncrementalTraceReader(tracePath, options), new TraceParser());
            TraceReadResult baseline = await session.CaptureBaselineAsync();
            TestAssert.Equal(TraceReadStatus.BaselineRecorded, baseline.Status);

            var expectedBuilder = new StringBuilder();
            for (int i = 1; i <= 25; i++)
            {
                string cursor = (200 + i).ToString();
                expectedBuilder.Append("PARSING IN CURSOR #").Append(cursor)
                    .Append(" len=32 dep=0 uid=1 oct=3 lid=1 tim=").Append(i)
                    .Append(" hv=5 ad='0' sqlid='conc_").Append(i).Append("'\r\n")
                    .Append("select 'row_").Append(i).Append("_é_€_س_😀'\r\n")
                    .Append("from synth_concurrent\r\n")
                    .Append("END OF STMT\r\n")
                    .Append("PARSE #").Append(cursor).Append(":c=1,e=2,r=0\r\n")
                    .Append("EXEC #").Append(cursor).Append(":c=").Append(i).Append(",e=").Append(i * 2).Append(",r=1\r\n")
                    .Append("CLOSE #").Append(cursor).Append(":c=0,e=1\r\n");
            }

            string allAppended = expectedBuilder.ToString();
            byte[] allAppendedBytes = Utf8NoBom.GetBytes(allAppended);

            using var writerDone = new ManualResetEventSlim(false);
            Task writerTask = Task.Run(() =>
            {
                try
                {
                    // FileShare.Read intentionally denies other writers/deleters while allowing read-only tailing.
                    using var stream = new FileStream(
                        tracePath,
                        FileMode.Append,
                        FileAccess.Write,
                        FileShare.Read,
                        bufferSize: 128,
                        useAsync: false);

                    int position = 0;
                    int[] sliceSizes = { 1, 2, 3, 7, 13, 19, 31 };
                    int stepIndex = 0;
                    while (position < allAppendedBytes.Length)
                    {
                        int count = Math.Min(sliceSizes[stepIndex % sliceSizes.Length], allAppendedBytes.Length - position);
                        stream.Write(allAppendedBytes, position, count);
                        stream.Flush();
                        position += count;
                        stepIndex++;
                        if (stepIndex % 5 == 0)
                        {
                            Thread.Sleep(2);
                        }
                    }
                }
                finally
                {
                    writerDone.Set();
                }
            });

            var actualEvents = new List<TraceEvent>();
            int pollCount = 0;
            while (!writerDone.IsSet && pollCount < 2000)
            {
                TraceParserReadResult step = await session.ReadOnceAsync();
                TestAssert.True(
                    step.ReadResult.Status == TraceReadStatus.Data || step.ReadResult.Status == TraceReadStatus.NoNewData,
                    "Concurrent read should not fail under FileShare.Read writer, got: " + step.ReadResult.Status);
                actualEvents.AddRange(step.Events);
                pollCount++;
                if (step.ReadResult.Status == TraceReadStatus.NoNewData)
                {
                    await Task.Delay(2);
                }
            }

            await TestWait.WithTimeout(writerTask, 5000);

            TraceParserReadResult finalDrain = await session.DrainAndFlushAsync();
            TestAssert.Equal(TraceReadStatus.Completed, finalDrain.ReadResult.Status);
            TestAssert.True(finalDrain.ReadResult.IsFinalized, "Final drain should finalize after writer finishes.");
            actualEvents.AddRange(finalDrain.Events);

            IReadOnlyList<TraceEvent> expectedEvents = TraceParser.Parse(allAppended);
            AssertSameEvents(expectedEvents, actualEvents);
            AssertExclusiveOpenSucceeds(tracePath);
        }
        finally
        {
            CleanupTempDirectory(tempDir);
        }
    }

    public static async Task TestRealFileTruncationAndInPlaceOverwriteAreDetected()
    {
        string tempDir = CreateTempDirectory();
        try
        {
            // Case A: shrink truncation in place.
            string shrinkPath = Path.Combine(tempDir, "shrink.trc");
            string initialText = new string('A', 320) + "\r\nEXEC #1:c=1,e=1,r=0\r\n";
            File.WriteAllBytes(shrinkPath, Utf8NoBom.GetBytes(initialText));

            using (var shrinkReader = new IncrementalTraceReader(shrinkPath))
            {
                TestAssert.Equal(TraceReadStatus.BaselineRecorded, (await shrinkReader.CaptureBaselineAsync()).Status);
                AppendBytes(shrinkPath, Utf8NoBom.GetBytes("EXEC #2:c=2,e=3,r=1\r\n"));
                TraceReadResult first = await shrinkReader.ReadOnceAsync();
                TestAssert.Equal(TraceReadStatus.Data, first.Status);
                long savedOffset = first.Offset;

                using (var fs = new FileStream(shrinkPath, FileMode.Open, FileAccess.Write, FileShare.ReadWrite))
                {
                    fs.SetLength(10);
                }

                TraceReadResult truncated = await shrinkReader.ReadOnceAsync();
                TestAssert.Equal(TraceReadStatus.Truncated, truncated.Status);
                TestAssert.True(truncated.IsDiscontinuity, "Truncated should mark discontinuity.");
                TestAssert.Equal(string.Empty, truncated.Text);
                TestAssert.Equal(savedOffset, truncated.Offset);

                // Even if the file grows larger than savedOffset again, reader stays terminally Truncated.
                AppendBytes(shrinkPath, Utf8NoBom.GetBytes(new string('Z', 1024)));
                TraceReadResult stayedTruncated = await shrinkReader.ReadOnceAsync();
                TestAssert.Equal(TraceReadStatus.Truncated, stayedTruncated.Status);
                TestAssert.Equal(string.Empty, stayedTruncated.Text);
            }

            // Case B: truncate to 0 and rewrite longer with different prefix (same FileId).
            string rewritePrefixPath = Path.Combine(tempDir, "rewrite_prefix.trc");
            byte[] originalBytes = Utf8NoBom.GetBytes(new string('B', 320));
            File.WriteAllBytes(rewritePrefixPath, originalBytes);

            using (var reader = new IncrementalTraceReader(rewritePrefixPath))
            {
                TestAssert.Equal(TraceReadStatus.BaselineRecorded, (await reader.CaptureBaselineAsync()).Status);
                using (var fs = new FileStream(rewritePrefixPath, FileMode.Open, FileAccess.Write, FileShare.ReadWrite))
                {
                    fs.SetLength(0);
                    byte[] rewritten = Utf8NoBom.GetBytes(new string('C', 500));
                    fs.Write(rewritten, 0, rewritten.Length);
                }

                TraceReadResult result = await reader.ReadOnceAsync();
                TestAssert.Equal(TraceReadStatus.Truncated, result.Status);
                TestAssert.Equal(string.Empty, result.Text);
            }

            // Case C: same prefix, same FileId, longer length, changed tail anchor region.
            string rewriteTailPath = Path.Combine(tempDir, "rewrite_tail.trc");
            string samePrefix = new string('P', 256);
            File.WriteAllBytes(rewriteTailPath, Utf8NoBom.GetBytes(samePrefix + new string('X', 80)));

            using (var reader = new IncrementalTraceReader(rewriteTailPath))
            {
                TestAssert.Equal(TraceReadStatus.BaselineRecorded, (await reader.CaptureBaselineAsync()).Status);
                using (var fs = new FileStream(rewriteTailPath, FileMode.Open, FileAccess.Write, FileShare.ReadWrite))
                {
                    fs.SetLength(0);
                    byte[] rewritten = Utf8NoBom.GetBytes(samePrefix + new string('Y', 180));
                    fs.Write(rewritten, 0, rewritten.Length);
                }

                TraceReadResult result = await reader.ReadOnceAsync();
                TestAssert.Equal(TraceReadStatus.Truncated, result.Status);
                TestAssert.Equal(string.Empty, result.Text);
            }

            AssertExclusiveOpenSucceeds(shrinkPath);
            AssertExclusiveOpenSucceeds(rewritePrefixPath);
            AssertExclusiveOpenSucceeds(rewriteTailPath);
        }
        finally
        {
            CleanupTempDirectory(tempDir);
        }
    }

    public static async Task TestRealFileReplacementDeletionAndNeverCreatedDrain()
    {
        string tempDir = CreateTempDirectory();
        try
        {
            // Case A: rename-away + create new larger file.
            string renamePath = Path.Combine(tempDir, "replace_rename.trc");
            string backupPath = Path.Combine(tempDir, "replace_rename.old.trc");
            File.WriteAllBytes(renamePath, Utf8NoBom.GetBytes(new string('R', 128)));

            using (var session = new IncrementalTraceSession(new IncrementalTraceReader(renamePath), new TraceParser()))
            {
                TestAssert.Equal(TraceReadStatus.BaselineRecorded, (await session.CaptureBaselineAsync()).Status);
                AppendBytes(renamePath, Utf8NoBom.GetBytes("EXEC #50:c=1,e=2,r=0\r\n"));
                TraceParserReadResult first = await session.ReadOnceAsync();
                TestAssert.Equal(TraceReadStatus.Data, first.ReadResult.Status);
                TestAssert.Equal(1, first.Events.Count);

                File.Move(renamePath, backupPath);
                File.WriteAllBytes(renamePath, Utf8NoBom.GetBytes(new string('N', 512) + "\r\nEXEC #99:c=9,e=9,r=9\r\n"));

                TraceParserReadResult replaced = await session.DrainAndFlushAsync();
                TestAssert.Equal(TraceReadStatus.Replaced, replaced.ReadResult.Status);
                TestAssert.True(replaced.ReadResult.IsDiscontinuity, "Replaced should mark discontinuity.");
                TestAssert.True(!replaced.ReadResult.IsFinalized, "Replaced drain must not mark finalized.");
                TestAssert.Equal(0, replaced.Events.Count);
            }

            // Case B: delete + create new larger file (must not hit STATUS_DELETE_PENDING because handle is released).
            string deleteReplacePath = Path.Combine(tempDir, "replace_delete.trc");
            File.WriteAllBytes(deleteReplacePath, Utf8NoBom.GetBytes(new string('D', 128)));

            using (var reader = new IncrementalTraceReader(deleteReplacePath))
            {
                TestAssert.Equal(TraceReadStatus.BaselineRecorded, (await reader.CaptureBaselineAsync()).Status);
                TestAssert.Equal(TraceReadStatus.NoNewData, (await reader.ReadOnceAsync()).Status);

                File.Delete(deleteReplacePath);
                File.WriteAllBytes(deleteReplacePath, Utf8NoBom.GetBytes(new string('E', 512)));

                TraceReadResult replaced = await reader.ReadOnceAsync();
                TestAssert.Equal(TraceReadStatus.Replaced, replaced.Status);
                TestAssert.Equal(string.Empty, replaced.Text);
            }

            // Case C: delete without recreate transitions terminally to Missing and never re-binds.
            string deletedPath = Path.Combine(tempDir, "deleted_only.trc");
            File.WriteAllBytes(deletedPath, Utf8NoBom.GetBytes("EXEC #60:c=1,e=1,r=0\r\n"));

            using (var reader = new IncrementalTraceReader(deletedPath))
            {
                TestAssert.Equal(TraceReadStatus.BaselineRecorded, (await reader.CaptureBaselineAsync()).Status);
                File.Delete(deletedPath);
                TraceReadResult missing = await reader.ReadOnceAsync();
                TestAssert.Equal(TraceReadStatus.Missing, missing.Status);

                File.WriteAllBytes(deletedPath, Utf8NoBom.GetBytes("EXEC #61:c=2,e=2,r=0\r\n"));
                TraceReadResult stillMissing = await reader.ReadOnceAsync();
                TestAssert.Equal(TraceReadStatus.Missing, stillMissing.Status);
                TestAssert.Equal(string.Empty, stillMissing.Text);
            }

            // Case D: initially absent file that is never created drains cleanly.
            string neverCreatedPath = Path.Combine(tempDir, "never_created.trc");
            using (var session = new IncrementalTraceSession(new IncrementalTraceReader(neverCreatedPath), new TraceParser()))
            {
                TestAssert.Equal(TraceReadStatus.WaitingForFile, (await session.CaptureBaselineAsync()).Status);
                TraceParserReadResult drained = await session.DrainAndFlushAsync();
                TestAssert.Equal(TraceReadStatus.Completed, drained.ReadResult.Status);
                TestAssert.True(drained.ReadResult.IsFinalized, "Drain on never-created file should finalize cleanly.");
                TestAssert.Equal(0, drained.Events.Count);
            }
        }
        finally
        {
            CleanupTempDirectory(tempDir);
        }
    }

    private static string CreateTempDirectory()
    {
        string path = Path.Combine(Path.GetTempPath(), "aot-issue11-" + Guid.NewGuid().ToString("N"));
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

    private static void AppendBytes(string path, byte[] bytes)
    {
        using var stream = new FileStream(path, FileMode.OpenOrCreate, FileAccess.Write, FileShare.ReadWrite);
        stream.Seek(0, SeekOrigin.End);
        stream.Write(bytes, 0, bytes.Length);
        stream.Flush();
    }

    private static void AppendSingleByte(string path, byte value)
    {
        using var stream = new FileStream(path, FileMode.OpenOrCreate, FileAccess.Write, FileShare.ReadWrite);
        stream.Seek(0, SeekOrigin.End);
        stream.WriteByte(value);
        stream.Flush();
    }

    private static void AssertExclusiveOpenSucceeds(string path)
    {
        using var stream = new FileStream(path, FileMode.Open, FileAccess.ReadWrite, FileShare.None);
        TestAssert.True(stream.CanRead, "File should have no lingering reader handles.");
    }

    internal static void AssertSameEvents(IReadOnlyList<TraceEvent> expected, IReadOnlyList<TraceEvent> actual)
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

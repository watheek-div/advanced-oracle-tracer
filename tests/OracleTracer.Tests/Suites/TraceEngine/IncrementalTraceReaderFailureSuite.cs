using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using OracleTracer.Parsing;
using OracleTracer.Reading;
using OracleTracer.Tests.Support;

namespace OracleTracer.Tests.Suites.TraceEngine;

internal static class IncrementalTraceReaderFailureSuite
{
    private const string SyntheticPath = @"C:\synthetic\trace\issue11.trc";
    private static readonly Encoding Utf8NoBom = new UTF8Encoding(encoderShouldEmitUTF8Identifier: false, throwOnInvalidBytes: false);

    public static async Task TestSplitMultibyteUtf8AndIncompleteSequenceAtEof()
    {
        // Case 1: complete 2-, 3-, and 4-byte UTF-8 characters split one byte per read.
        string expectedText = "EXEC #1:c=1,e=2 -- café € س 😀\r\nEXEC #2:c=3,e=4";
        byte[] content = Utf8NoBom.GetBytes(expectedText);
        var identity = new TraceFileIdentity(1, 100);
        int visibleLength = 0;

        var source = new FakeTraceFileSource();
        source.SetOpenHandler((_, _) =>
        {
            byte[] slice = new byte[visibleLength];
            Buffer.BlockCopy(content, 0, slice, 0, visibleLength);
            return TraceFileOpenResult.Opened(source.CreateHandle(slice, identity));
        });

        var options = new TraceFileReaderOptions(readBufferSize: 1, maxBytesPerRead: 1);
        using (var session = new IncrementalTraceSession(new IncrementalTraceReader(SyntheticPath, options, source), new TraceParser()))
        {
            TestAssert.Equal(TraceReadStatus.BaselineRecorded, (await session.CaptureBaselineAsync()).Status);

            var decoded = new StringBuilder();
            var events = new List<TraceEvent>();
            int pendingTextReads = 0;

            for (int i = 1; i <= content.Length; i++)
            {
                visibleLength = i;
                TraceParserReadResult step = await session.ReadOnceAsync();
                TestAssert.Equal(TraceReadStatus.Data, step.ReadResult.Status);
                TestAssert.Equal(1L, step.ReadResult.BytesRead);
                if (!step.ReadResult.HasText)
                {
                    pendingTextReads++;
                    TestAssert.Equal(0, step.Events.Count);
                }
                else
                {
                    decoded.Append(step.ReadResult.Text);
                    events.AddRange(step.Events);
                }
            }

            TestAssert.True(pendingTextReads > 0, "Split multibyte UTF-8 should buffer incomplete bytes.");
            TraceParserReadResult drained = await session.DrainAndFlushAsync();
            TestAssert.Equal(TraceReadStatus.Completed, drained.ReadResult.Status);
            TestAssert.True(drained.ReadResult.IsFinalized, "Drain should finalize cleanly.");
            events.AddRange(drained.Events);

            TestAssert.Equal(expectedText, decoded.ToString());
            IncrementalTraceReaderFileSuite.AssertSameEvents(TraceParser.Parse(expectedText), events);
            TestAssert.Equal(0, source.ActiveHandleCount);
            TestAssert.Equal(source.OpenCallCount, source.DisposedHandleCount);
        }

        // Case 2: truncated 3-byte UTF-8 sequence at true EOF stays buffered until DrainAsync flushes.
        byte[] truncatedUtf8 = { (byte)'A', 0xE2, 0x82 };
        var waitingSource = new FakeTraceFileSource();
        waitingSource.SetOpenHandler((_, _) => TraceFileOpenResult.FileNotYetCreated());
        using (var absentReader = new IncrementalTraceReader(SyntheticPath, TraceFileReaderOptions.Default, waitingSource))
        {
            TestAssert.Equal(TraceReadStatus.WaitingForFile, (await absentReader.CaptureBaselineAsync()).Status);

            waitingSource.SetOpenHandler((_, _) => TraceFileOpenResult.Opened(waitingSource.CreateHandle(truncatedUtf8, new TraceFileIdentity(1, 201))));
            TraceReadResult beforeFlush = await absentReader.ReadOnceAsync();
            TestAssert.Equal(TraceReadStatus.Data, beforeFlush.Status);
            TestAssert.Equal(3L, beforeFlush.BytesRead);
            TestAssert.Equal("A", beforeFlush.Text);

            TraceReadResult flushed = await absentReader.DrainAsync();
            TestAssert.Equal(TraceReadStatus.Completed, flushed.Status);
            TestAssert.True(flushed.IsFinalized, "Drain should flush incomplete trailing multibyte sequence.");
            TestAssert.Equal("\uFFFD", flushed.Text);
            TestAssert.Equal(0, waitingSource.ActiveHandleCount);
        }
    }

    public static async Task TestTransientNetworkAndSharingErrorsRecoverWithoutDuplicationOrLoss()
    {
        var identity = new TraceFileIdentity(7, 700);
        byte[] pre = Utf8NoBom.GetBytes("HEADER1234");
        byte[] chunk1 = Utf8NoBom.GetBytes("PARSE #10:c=1,e=2,r=0\r\n");
        byte[] chunk2 = Utf8NoBom.GetBytes("EXEC #10:c=3,e=4,r=1\r\n");

        byte[] state0 = pre;
        byte[] state1 = Combine(pre, chunk1);
        byte[] state2 = Combine(pre, chunk1, chunk2);
        byte[] currentBytes = state0;

        int attempt = 0;
        var source = new FakeTraceFileSource();
        source.SetOpenHandler((_, _) =>
        {
            attempt++;
            return attempt switch
            {
                // Transient error during baseline must NOT default offset to 0.
                1 => throw FakeTraceFileSource.CreateIoException(64, "simulated netname deleted on baseline"),
                2 => TraceFileOpenResult.Opened(source.CreateHandle(currentBytes, identity)),
                3 => throw FakeTraceFileSource.CreateIoException(32, "simulated sharing violation"),
                4 => TraceFileOpenResult.TransientError("simulated transient network drop"),
                5 => TraceFileOpenResult.Opened(source.CreateHandle(currentBytes, identity)),
                6 => throw FakeTraceFileSource.CreateIoException(53, "simulated bad netpath"),
                7 => throw FakeTraceFileSource.CreateIoException(1231, "simulated network unreachable"),
                _ => TraceFileOpenResult.Opened(source.CreateHandle(currentBytes, identity))
            };
        });

        var options = new TraceFileReaderOptions(
            maxTransientRetries: 2,
            transientRetryDelay: TimeSpan.FromMilliseconds(1));

        using var session = new IncrementalTraceSession(new IncrementalTraceReader(SyntheticPath, options, source), new TraceParser());

        // Baseline attempt 1 fails transiently -> reader stays Uninitialized.
        TraceReadResult badBaseline = await session.CaptureBaselineAsync();
        TestAssert.Equal(TraceReadStatus.TransientError, badBaseline.Status);
        TestAssert.Equal(TraceReaderState.Uninitialized, session.Reader.State);
        TestAssert.Equal(TraceReadStatus.NotInitialized, (await session.ReadOnceAsync()).ReadResult.Status);

        // Baseline attempt 2 records real offset = 10.
        TraceReadResult goodBaseline = await session.CaptureBaselineAsync();
        TestAssert.Equal(TraceReadStatus.BaselineRecorded, goodBaseline.Status);
        TestAssert.Equal((long)pre.Length, goodBaseline.InitialOffset);

        currentBytes = state1;
        TestAssert.Equal(TraceReadStatus.TransientError, (await session.ReadOnceAsync()).ReadResult.Status);
        TestAssert.Equal(TraceReadStatus.TransientError, (await session.ReadOnceAsync()).ReadResult.Status);
        TestAssert.Equal((long)pre.Length, session.Reader.CurrentOffset);

        TraceParserReadResult firstRead = await session.ReadOnceAsync();
        TestAssert.Equal(TraceReadStatus.Data, firstRead.ReadResult.Status);
        TestAssert.Equal(1, firstRead.Events.Count);
        TestAssert.Equal(TraceEventKind.Parse, firstRead.Events[0].Kind);
        TestAssert.Equal((long)state1.Length, firstRead.ReadResult.Offset);

        // Drain encounters 2 transient errors (attempts 6 & 7) and recovers within MaxTransientRetries = 2.
        currentBytes = state2;
        TraceParserReadResult drained = await session.DrainAndFlushAsync();
        TestAssert.Equal(TraceReadStatus.Completed, drained.ReadResult.Status);
        TestAssert.True(drained.ReadResult.IsFinalized, "Drain should complete after transient retries recover.");
        TestAssert.Equal(1, drained.Events.Count);
        TestAssert.Equal(TraceEventKind.Exec, drained.Events[0].Kind);
        TestAssert.Equal(1L, drained.Events[0].Sequence);
        TestAssert.Equal(0, source.ActiveHandleCount);

        // Exhausted retries leave IsFinalized = false and allow later retry to finish cleanly.
        int exhaustedCalls = 0;
        var exhaustedSource = new FakeTraceFileSource();
        exhaustedSource.SetOpenHandler((_, _) =>
        {
            exhaustedCalls++;
            if (exhaustedCalls == 1)
            {
                return TraceFileOpenResult.Opened(exhaustedSource.CreateHandle(state0, identity));
            }

            if (exhaustedCalls <= 4)
            {
                throw FakeTraceFileSource.CreateIoException(121, "simulated semaphore timeout");
            }

            return TraceFileOpenResult.Opened(exhaustedSource.CreateHandle(state2, identity));
        });

        using var retrySession = new IncrementalTraceSession(
            new IncrementalTraceReader(SyntheticPath, new TraceFileReaderOptions(maxTransientRetries: 1, transientRetryDelay: TimeSpan.FromMilliseconds(1)), exhaustedSource),
            new TraceParser());
        TestAssert.Equal(TraceReadStatus.BaselineRecorded, (await retrySession.CaptureBaselineAsync()).Status);

        TraceParserReadResult failedDrain = await retrySession.DrainAndFlushAsync();
        TestAssert.Equal(TraceReadStatus.TransientError, failedDrain.ReadResult.Status);
        TestAssert.True(!failedDrain.ReadResult.IsFinalized, "Exhausted transient retries must not finalize parser.");
        TestAssert.Equal(0, failedDrain.Events.Count);

        // Next call recovers (call 5 fails once, retry call 6 succeeds).
        TraceParserReadResult recoveredDrain = await retrySession.DrainAndFlushAsync();
        TestAssert.Equal(TraceReadStatus.Completed, recoveredDrain.ReadResult.Status);
        TestAssert.True(recoveredDrain.ReadResult.IsFinalized, "Recovered drain should finalize cleanly.");
        TestAssert.Equal(2, recoveredDrain.Events.Count);
        TestAssert.Equal(0, exhaustedSource.ActiveHandleCount);
    }

    public static async Task TestMidReadErrorsSafeMessagesAndInvalidPaths()
    {
        var identity = new TraceFileIdentity(3, 300);
        byte[] chunk = Utf8NoBom.GetBytes("PARSE #20:c=1,e=2\r\n");
        byte[] full = Combine(chunk, Utf8NoBom.GetBytes("EXEC #20:c=3,e=4\r\n"));

        int readStep = 0;
        var midReadSource = new FakeTraceFileSource();
        midReadSource.SetOpenHandler((_, _) =>
        {
            if (readStep == 0)
            {
                readStep++;
                return TraceFileOpenResult.FileNotYetCreated();
            }

            return TraceFileOpenResult.Opened(midReadSource.CreateHandle(
                full,
                identity,
                readOverride: (offset, buffer, index, count, _) =>
                {
                    if (offset == 0)
                    {
                        int n = Math.Min(chunk.Length, count);
                        Buffer.BlockCopy(chunk, 0, buffer, index, n);
                        return n;
                    }

                    throw FakeTraceFileSource.CreateIoException(121, "simulated timeout mid-read");
                }));
        });

        using (var reader = new IncrementalTraceReader(SyntheticPath, new TraceFileReaderOptions(readBufferSize: 19, maxBytesPerRead: 64), midReadSource))
        {
            TestAssert.Equal(TraceReadStatus.WaitingForFile, (await reader.CaptureBaselineAsync()).Status);

            TraceReadResult first = await reader.ReadOnceAsync();
            TestAssert.Equal(TraceReadStatus.Data, first.Status);
            TestAssert.Equal("PARSE #20:c=1,e=2\r\n", first.Text);
            TestAssert.Equal((long)chunk.Length, first.Offset);

            TraceReadResult second = await reader.ReadOnceAsync();
            TestAssert.Equal(TraceReadStatus.TransientError, second.Status);
            TestAssert.Equal(string.Empty, second.Text);
            TestAssert.Equal(0L, second.BytesRead);
            TestAssert.Equal((long)chunk.Length, second.Offset);
        }

        // Safe error messages and AccessDenied retryability.
        int authStep = 0;
        var errorSource = new FakeTraceFileSource();
        errorSource.SetOpenHandler((_, _) =>
        {
            authStep++;
            return authStep switch
            {
                1 => TraceFileOpenResult.Opened(errorSource.CreateHandle(chunk, identity)),
                2 => throw new UnauthorizedAccessException("secret=SuperS3cretPath"),
                3 => throw new InvalidOperationException("password=TopS3cretValue"),
                _ => TraceFileOpenResult.Opened(errorSource.CreateHandle(full, identity))
            };
        });

        using (var reader = new IncrementalTraceReader(SyntheticPath, TraceFileReaderOptions.Default, errorSource))
        {
            TestAssert.Equal(TraceReadStatus.BaselineRecorded, (await reader.CaptureBaselineAsync()).Status);

            TraceReadResult denied = await reader.ReadOnceAsync();
            TestAssert.Equal(TraceReadStatus.AccessDenied, denied.Status);
            TestAssert.True(denied.Message.IndexOf("SuperS3cret", StringComparison.OrdinalIgnoreCase) < 0,
                "AccessDenied message must not echo raw exception details.");

            TraceReadResult unavailable = await reader.ReadOnceAsync();
            TestAssert.Equal(TraceReadStatus.Unavailable, unavailable.Status);
            TestAssert.True(unavailable.Message.IndexOf("TopS3cret", StringComparison.OrdinalIgnoreCase) < 0,
                "Unexpected error message must not echo raw exception details.");

            TraceReadResult recovered = await reader.ReadOnceAsync();
            TestAssert.Equal(TraceReadStatus.Data, recovered.Status);
            TestAssert.Equal("EXEC #20:c=3,e=4\r\n", recovered.Text);
        }

        // Live truncation detected when ReadAt returns 0 and handle.Length shrinks below offset.
        long liveLength = chunk.Length + 10;
        int liveOpenCount = 0;
        var liveTruncSource = new FakeTraceFileSource();
        liveTruncSource.SetOpenHandler((_, _) =>
        {
            liveOpenCount++;
            if (liveOpenCount == 2)
            {
                liveLength = chunk.Length + 20;
            }

            return TraceFileOpenResult.Opened(liveTruncSource.CreateHandle(
                chunk,
                identity,
                supportRangeHashing: false,
                readOverride: (_, _, _, _, _) =>
                {
                    liveLength = 2;
                    return 0;
                },
                lengthOverride: () => liveLength));
        });

        using (var reader = new IncrementalTraceReader(SyntheticPath, TraceFileReaderOptions.Default, liveTruncSource))
        {
            TestAssert.Equal(TraceReadStatus.BaselineRecorded, (await reader.CaptureBaselineAsync()).Status);
            TraceReadResult truncated = await reader.ReadOnceAsync();
            TestAssert.Equal(TraceReadStatus.Truncated, truncated.Status);
            TestAssert.Equal(string.Empty, truncated.Text);
        }

        // Defense-in-depth path validation never invokes the source.
        var untouchedSource = new FakeTraceFileSource();
        using (var badDevice = new IncrementalTraceReader(@"\\?\C:\synthetic\a.trc", TraceFileReaderOptions.Default, untouchedSource))
        {
            TestAssert.Equal(TraceReadStatus.InvalidPath, (await badDevice.CaptureBaselineAsync()).Status);
        }

        using (var badTraversal = new IncrementalTraceReader(@"C:\synthetic\..\a.trc", TraceFileReaderOptions.Default, untouchedSource))
        {
            TestAssert.Equal(TraceReadStatus.InvalidPath, (await badTraversal.CaptureBaselineAsync()).Status);
        }

        TestAssert.Equal(0, untouchedSource.OpenCallCount);
    }

    public static async Task TestResponsiveCancellationAndDeterministicHandleReleaseOnSlowFake()
    {
        var identity = new TraceFileIdentity(9, 900);
        byte[] baselineBytes = Utf8NoBom.GetBytes("BASE");
        byte[] fullBytes = Combine(baselineBytes, Utf8NoBom.GetBytes("EXEC #77:c=1,e=2\r\n"));

        // Pre-canceled tokens must never touch the source.
        var neverCalled = new FakeTraceFileSource();
        using (var preCancelReader = new IncrementalTraceReader(SyntheticPath, TraceFileReaderOptions.Default, neverCalled))
        using (var alreadyCanceled = new CancellationTokenSource())
        {
            alreadyCanceled.Cancel();
            TestAssert.Equal(TraceReadStatus.Canceled, (await preCancelReader.CaptureBaselineAsync(alreadyCanceled.Token)).Status);
            TestAssert.Equal(TraceReadStatus.Canceled, (await preCancelReader.ReadOnceAsync(alreadyCanceled.Token)).Status);
            TestAssert.Equal(TraceReadStatus.Canceled, (await preCancelReader.DrainAsync(alreadyCanceled.Token)).Status);
        }

        TestAssert.Equal(0, neverCalled.OpenCallCount);

        // Slow blocked read: cancel returns quickly, overlapping read reports Busy, Dispose does not block,
        // and late completion discards data without mutating state and disposes handle.
        using var readStarted = new ManualResetEventSlim(false);
        using var releaseRead = new ManualResetEventSlim(false);
        int blockRead = 0;

        var slowReadSource = new FakeTraceFileSource();
        slowReadSource.SetOpenHandler((_, _) =>
        {
            bool shouldBlock = Volatile.Read(ref blockRead) != 0;
            byte[] payload = shouldBlock ? fullBytes : baselineBytes;
            return TraceFileOpenResult.Opened(slowReadSource.CreateHandle(
                payload,
                identity,
                readOverride: (offset, buffer, index, count, _) =>
                {
                    if (shouldBlock)
                    {
                        readStarted.Set();
                        releaseRead.Wait(5000);
                    }

                    int available = (int)Math.Min(count, payload.Length - offset);
                    if (available <= 0)
                    {
                        return 0;
                    }

                    Buffer.BlockCopy(payload, (int)offset, buffer, index, available);
                    return available;
                }));
        });

        var reader = new IncrementalTraceReader(SyntheticPath, TraceFileReaderOptions.Default, slowReadSource);
        TestAssert.Equal(TraceReadStatus.BaselineRecorded, (await reader.CaptureBaselineAsync()).Status);
        long baselineOffset = reader.CurrentOffset;

        Volatile.Write(ref blockRead, 1);
        using var cts = new CancellationTokenSource();
        var stopwatch = Stopwatch.StartNew();
        Task<TraceReadResult> readTask = reader.ReadOnceAsync(cts.Token);
        TestAssert.True(readStarted.Wait(2000), "Slow read should start on background thread.");

        TraceReadResult busy = await reader.ReadOnceAsync();
        TestAssert.Equal(TraceReadStatus.Busy, busy.Status);

        cts.Cancel();
        TraceReadResult canceled = await TestWait.WithTimeout(readTask, 2000);
        stopwatch.Stop();

        TestAssert.Equal(TraceReadStatus.Canceled, canceled.Status);
        TestAssert.True(stopwatch.ElapsedMilliseconds < 1500, "Cancellation must return promptly on slow read.");
        TestAssert.Equal(baselineOffset, reader.CurrentOffset);

        Task pending = reader.WhenIdleAsync();
        reader.Dispose();
        TestAssert.Equal(TraceReaderState.Disposed, reader.State);

        releaseRead.Set();
        await TestWait.WithTimeout(pending, 2000);

        TestAssert.Equal(baselineOffset, reader.CurrentOffset);
        TestAssert.Equal(0, slowReadSource.ActiveHandleCount);
        TestAssert.Equal(slowReadSource.OpenCallCount, slowReadSource.DisposedHandleCount);

        // Slow blocked open on non-disposed reader resumes cleanly after background call finishes.
        using var openStarted = new ManualResetEventSlim(false);
        using var releaseOpen = new ManualResetEventSlim(false);
        int blockOpen = 0;
        var slowOpenSource = new FakeTraceFileSource();
        slowOpenSource.SetOpenHandler((_, _) =>
        {
            bool shouldBlock = Volatile.Read(ref blockOpen) != 0;
            if (shouldBlock)
            {
                openStarted.Set();
                releaseOpen.Wait(5000);
            }

            return TraceFileOpenResult.Opened(slowOpenSource.CreateHandle(shouldBlock ? fullBytes : baselineBytes, identity));
        });

        using var resumeReader = new IncrementalTraceReader(SyntheticPath, TraceFileReaderOptions.Default, slowOpenSource);
        TestAssert.Equal(TraceReadStatus.BaselineRecorded, (await resumeReader.CaptureBaselineAsync()).Status);

        Volatile.Write(ref blockOpen, 1);
        using var openCts = new CancellationTokenSource();
        Task<TraceReadResult> blockedOpenTask = resumeReader.ReadOnceAsync(openCts.Token);
        TestAssert.True(openStarted.Wait(2000), "Slow open should start on background thread.");

        openCts.Cancel();
        TraceReadResult openCanceled = await TestWait.WithTimeout(blockedOpenTask, 2000);
        TestAssert.Equal(TraceReadStatus.Canceled, openCanceled.Status);

        Task idleTask = resumeReader.WhenIdleAsync();
        releaseOpen.Set();
        await TestWait.WithTimeout(idleTask, 2000);

        TestAssert.Equal(baselineOffset, resumeReader.CurrentOffset);
        TestAssert.Equal(0, slowOpenSource.ActiveHandleCount);
        TestAssert.Equal(slowOpenSource.OpenCallCount, slowOpenSource.DisposedHandleCount);

        slowOpenSource.SetOpenHandler((_, _) => TraceFileOpenResult.Opened(slowOpenSource.CreateHandle(fullBytes, identity)));
        TraceReadResult resumed = await resumeReader.ReadOnceAsync();
        TestAssert.Equal(TraceReadStatus.Data, resumed.Status);
        TestAssert.Equal("EXEC #77:c=1,e=2\r\n", resumed.Text);
    }

    public static async Task TestIdentityMismatchDirectoryReplacementAndOptionsValidation()
    {
        // Identity mismatch without range hashing catches replacement cleanly.
        byte[] firstBytes = Utf8NoBom.GetBytes(new string('A', 64));
        byte[] secondBytes = Utf8NoBom.GetBytes(new string('B', 256));
        int step = 0;
        var idSource = new FakeTraceFileSource();
        idSource.SetOpenHandler((_, _) =>
        {
            step++;
            return step switch
            {
                1 => TraceFileOpenResult.Opened(idSource.CreateHandle(firstBytes, new TraceFileIdentity(1, 500), supportRangeHashing: false)),
                _ => TraceFileOpenResult.Opened(idSource.CreateHandle(secondBytes, new TraceFileIdentity(1, 501), supportRangeHashing: false))
            };
        });

        using (var reader = new IncrementalTraceReader(SyntheticPath, TraceFileReaderOptions.Default, idSource))
        {
            TestAssert.Equal(TraceReadStatus.BaselineRecorded, (await reader.CaptureBaselineAsync()).Status);
            TraceReadResult replaced = await reader.ReadOnceAsync();
            TestAssert.Equal(TraceReadStatus.Replaced, replaced.Status);
            TestAssert.Equal(string.Empty, replaced.Text);
            TestAssert.Equal(0, idSource.ActiveHandleCount);
        }

        // Identity presence changing from null to non-null is treated conservatively as Replaced.
        int presenceStep = 0;
        var presenceSource = new FakeTraceFileSource();
        presenceSource.SetOpenHandler((_, _) =>
        {
            presenceStep++;
            TraceFileIdentity? id = presenceStep == 1 ? null : new TraceFileIdentity(1, 600);
            return TraceFileOpenResult.Opened(presenceSource.CreateHandle(secondBytes, id, supportRangeHashing: false));
        });

        using (var reader = new IncrementalTraceReader(SyntheticPath, TraceFileReaderOptions.Default, presenceSource))
        {
            TestAssert.Equal(TraceReadStatus.BaselineRecorded, (await reader.CaptureBaselineAsync()).Status);
            TestAssert.Equal(TraceReadStatus.Replaced, (await reader.ReadOnceAsync()).Status);
        }

        // File replaced by directory after binding transitions terminally to Replaced.
        int dirStep = 0;
        var dirSource = new FakeTraceFileSource();
        dirSource.SetOpenHandler((_, _) =>
        {
            dirStep++;
            return dirStep == 1
                ? TraceFileOpenResult.Opened(dirSource.CreateHandle(firstBytes, new TraceFileIdentity(1, 700)))
                : TraceFileOpenResult.NotAFile();
        });

        using (var reader = new IncrementalTraceReader(SyntheticPath, TraceFileReaderOptions.Default, dirSource))
        {
            TestAssert.Equal(TraceReadStatus.BaselineRecorded, (await reader.CaptureBaselineAsync()).Status);
            TestAssert.Equal(TraceReadStatus.Replaced, (await reader.ReadOnceAsync()).Status);
            TestAssert.Equal(TraceReadStatus.Replaced, (await reader.ReadOnceAsync()).Status);
            TestAssert.Equal(2, dirSource.OpenCallCount);
        }

        // Options validation.
        TestAssert.Throws<ArgumentOutOfRangeException>(() => new TraceFileReaderOptions(readBufferSize: 0));
        TestAssert.Throws<ArgumentOutOfRangeException>(() => new TraceFileReaderOptions(maxBytesPerRead: 0));
        TestAssert.Throws<ArgumentOutOfRangeException>(() => new TraceFileReaderOptions(maxTransientRetries: -1));
        TestAssert.Throws<ArgumentOutOfRangeException>(() => new TraceFileReaderOptions(transientRetryDelay: TimeSpan.FromMilliseconds(-1)));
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
}

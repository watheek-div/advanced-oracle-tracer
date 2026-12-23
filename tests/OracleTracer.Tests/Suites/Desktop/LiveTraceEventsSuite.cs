using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Threading;
using OracleTracer.Connection;
using OracleTracer.Features.EventDetails;
using OracleTracer.Features.Toolbar;
using OracleTracer.Features.TraceControl;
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
using OracleTracer.Tracing;

namespace OracleTracer.Tests.Suites.Desktop;

internal static class LiveTraceEventsSuite
{
    private const string ServerTracePath = "/u01/trace/inst1_ora_42.trc";
    private const string SecondServerTracePath = "/u01/trace/inst1_ora_77.trc";
    private static readonly DatabaseIdentity TestIdentity = new("TESTDB", "INST1");
    private static readonly Encoding Utf8NoBom =
        new UTF8Encoding(encoderShouldEmitUTF8Identifier: false, throwOnInvalidBytes: false);
    private static readonly TracePathAccessPolicy MappedPolicy = new(
        allowDirectLocalAccess: false,
        mappings: new[] { TracePathMapping.Create("/u01/trace", @"Z:\trace") });

    private static OracleSessionInfo MakeSession(
        int sid = 42,
        int serial = 1001,
        string status = "ACTIVE",
        string sqlTrace = "DISABLED",
        string? traceFile = ServerTracePath,
        string server = "DEDICATED") =>
        new(sid, serial, "APP_USER", "ws-1", "app.exe", status, "sql42", sqlTrace, traceFile, server);

    private static OracleSessionStateRow MakeStateRow(
        int sid = 42,
        int serial = 1001,
        string sessionType = "USER",
        string server = "DEDICATED",
        string status = "ACTIVE",
        string sqlTrace = "DISABLED",
        string? traceFile = ServerTracePath) =>
        new(sid, serial, sessionType, server, "APP_USER", "ws-1", "app.exe", status, "sql42", sqlTrace, traceFile);

    private static SessionServerSnapshot MakeSnapshot(
        DatabaseIdentity? identity = null,
        params OracleSessionStateRow[] rows) =>
        new(identity ?? TestIdentity, rows);

    public static void TestConfirmedEnableOnlyAndExactPreEnableBaselineNoEarlierBytes()
    {
        SingleThreadTestContext.Run(async () =>
        {
            string preEnable =
                "PARSING IN CURSOR #1 len=30 dep=0 uid=1 oct=3 lid=1 tim=1 hv=1 ad='0' sqlid='pre_sql'\r\n" +
                "select PRE_ENABLE_SQL_DO_NOT_SHOW from synth_pre\r\n" +
                "END OF STMT\r\n" +
                "EXEC #1:c=1,e=10,r=1\r\n";
            string postEnable =
                "PARSING IN CURSOR #2 len=36 dep=0 uid=1 oct=3 lid=1 tim=2 hv=2 ad='0' sqlid='live_sql_2'\r\n" +
                "select id, label from synth_live where id = :id\r\n" +
                "END OF STMT\r\n" +
                "PARSE #2:c=0,e=0,r=0\r\n" +
                "BINDS #2:\r\n" +
                " bind 0: name='p_id' dty=2 mxl=22(22) mal=00 scl=00 pre=00 acflg=03 oacflg=00 oacfl2=0 size=24 offset=0\r\n" +
                "   bfp=0000000000000001 bln=22 avl=04 flg=02\r\n" +
                "   value=99\r\n" +
                "EXEC #2:c=10,e=500,r=1\r\n" +
                "WAIT #2: nam='synthetic live wait' ela= 42\r\n" +
                "ERROR #2: ORA-00001: synthetic live unique error\r\n" +
                "CLOSE #2:c=1,e=2\r\n";

            byte[] fileBytes = Utf8NoBom.GetBytes(preEnable);
            var fileIdentity = new TraceFileIdentity(1, 1001);
            bool serverTraceEnabled = false;
            bool throwOnEnable = true;
            DateTimeOffset clock = new(2026, 12, 23, 12, 0, 0, TimeSpan.Zero);

            var source = new FakeTraceFileSource();
            source.SetOpenHandler((_, _) =>
                TraceFileOpenResult.Opened(source.CreateHandle(fileBytes, fileIdentity)));
            var probe = new FakeTraceFileProbe((_, _) => TraceFileProbeResult.Accessible(fileBytes.Length));
            var connection = new FakeOracleConnection(
                TestIdentity,
                _ => Task.FromResult<IReadOnlyList<OracleSessionInfo>>(new[]
                {
                    MakeSession(42, 1001, sqlTrace: serverTraceEnabled ? "ENABLED" : "DISABLED", traceFile: ServerTracePath),
                    MakeSession(77, 2002, sqlTrace: "DISABLED", traceFile: SecondServerTracePath)
                }),
                (sid, _) => Task.FromResult(MakeSnapshot(
                    TestIdentity,
                    MakeStateRow(sid, sid == 42 ? 1001 : 2002, sqlTrace: serverTraceEnabled ? "ENABLED" : "DISABLED", traceFile: sid == 42 ? ServerTracePath : SecondServerTracePath))),
                (_, _, _, _, _) =>
                {
                    if (throwOnEnable)
                    {
                        return Task.FromException(new IOException("synthetic uncertain enable"));
                    }

                    serverTraceEnabled = true;
                    return Task.CompletedTask;
                },
                (_, _, _) =>
                {
                    serverTraceEnabled = false;
                    return Task.CompletedTask;
                });

            var pollGate = new AsyncManualResetGate();
            using var vm = new MainViewModel(
                new FakeOracleConnector((_, _) => Task.FromResult<IOracleDatabaseConnection>(connection)),
                probe,
                source,
                livePollDelayAsync: (_, ct) => pollGate.WaitNextAsync(ct),
                livePollInterval: TimeSpan.FromMilliseconds(5),
                traceUtcNow: () => clock);

            await TestWait.WithTimeout(vm.ApplyTracePathPolicyAsync(MappedPolicy), 2000);
            await TestWait.WithTimeout(vm.ConnectAsync(SyntheticConnectionData.CreateSettings(), TimeSpan.FromSeconds(2)), 2000);
            await TestWait.WithTimeout(vm.LastRefreshTask, 2000);
            vm.SessionsPanel.SelectedSession = vm.Sessions[0];

            // Unconfirmed enable MUST NOT start consuming or display any events.
            TraceControlOperationResult uncertain = await TestWait.WithTimeout(vm.StartTraceAsync(), 2000);
            TestAssert.Equal(TraceControlOperationStatus.Unconfirmed, uncertain.Status);
            TestAssert.True(vm.LiveStreamSnapshot is null, "Unconfirmed enable must not start live stream.");
            TestAssert.Equal(0, vm.TraceEvents.Count);
            TestAssert.Equal(1, source.OpenCallCount);
            TestAssert.Equal(TraceControlOperationStatus.Cleared, vm.ClearTraceWarning().Status);

            // Confirmed enable continues from exact pre-enable baseline reader (never recaptures offset!).
            throwOnEnable = false;
            TraceControlOperationResult started = await TestWait.WithTimeout(vm.StartTraceAsync(), 2000);
            TestAssert.Equal(TraceControlOperationStatus.Started, started.Status);
            TestAssert.Equal(2, source.OpenCallCount);
            TestAssert.True(vm.LiveStreamSnapshot is not null, "Live stream must start after confirmed enable.");
            TestAssert.Equal(LiveTraceStreamStatus.WaitingForEvents, vm.LiveStreamSnapshot!.Status);
            TestAssert.Equal((long)fileBytes.Length, vm.LiveStreamSnapshot.Baseline.InitialOffset);

            // Change current session selection to SID 77 and advance clock; pinned target and elapsed must stay independent.
            vm.SessionsPanel.SelectedSession = vm.Sessions[1];
            clock = clock.AddSeconds(5);
            vm.TraceEventsPanel.RefreshLiveElapsed();
            string summary = vm.TraceEventsPanel.LiveCaptureSummaryText;
            TestAssert.True(summary.Contains("TESTDB (INST1)") && summary.Contains("SID 42, Serial# 1001") && summary.Contains("00:05") && summary.Contains("inst1_ora_42.trc"),
                "Summary must pin instance, SID, serial#, elapsed time, and source file independently of selection. Actual: " + summary);

            // Append post-enable data and release one poll tick.
            fileBytes = Utf8NoBom.GetBytes(preEnable + postEnable);
            pollGate.ReleaseOne();
            await WaitUntilAsync(() => vm.TraceEvents.Count == 7, 2000, "Expected 7 live events after poll.");

            for (int i = 0; i < vm.TraceEvents.Count; i++)
            {
                TestAssert.True(vm.TraceEvents[i].Statement.IndexOf("PRE_ENABLE_SQL_DO_NOT_SHOW", StringComparison.Ordinal) < 0,
                    "Pre-enable bytes must never be emitted.");
            }

            TraceEventRow exec = vm.TraceEvents[3];
            TestAssert.Equal("EXEC", exec.Kind);
            TestAssert.Equal(1, exec.BindVariables.Count);
            TestAssert.Equal("p_id", exec.BindVariables[0].NameDisplay);
            TestAssert.Equal("99", exec.BindVariables[0].ValueDisplay);
            TestAssert.Equal("0.500 ms", exec.ElapsedDisplay);
            TestAssert.Equal("1", exec.RowsDisplay);
            TestAssert.Equal("WAIT", vm.TraceEvents[4].Kind);
            TestAssert.Equal("synthetic live wait", vm.TraceEvents[4].WaitDisplay);
            TestAssert.Equal("ERROR", vm.TraceEvents[5].Kind);
            TestAssert.True(vm.TraceEvents[5].ErrorDisplay.Contains("ORA-00001"), "Error detail must be preserved.");

            // Details & copy work on live events.
            vm.TraceEventsPanel.SelectedEvent = exec;
            TestAssert.Equal(exec.SqlText, vm.GetCopyText());
            vm.EventDetailsPanel.DetailsTabIndex = 1;
            TestAssert.True(vm.GetCopyText().Contains("EXEC #2:") && vm.GetCopyText().Contains("p_id"),
                "Raw copy must include live event and bind records.");

            // Stop cleanly and confirm events stay retained.
            TraceControlOperationResult stopped = await TestWait.WithTimeout(vm.StopTraceAsync(), 2000);
            TestAssert.Equal(TraceControlOperationStatus.Stopped, stopped.Status);
            TestAssert.Equal(LiveTraceStreamStatus.Completed, vm.LiveStreamSnapshot!.Status);
            TestAssert.Equal(7, vm.TraceEvents.Count);
            TestAssert.Equal(0, source.ActiveHandleCount);
        });
    }

    public static void TestInitiallyMissingFileWaitingStateDelayedSplitWritesAndUtf8()
    {
        string tempDir = CreateTempDirectory();
        try
        {
            string localTracePath = Path.Combine(tempDir, "inst1_ora_42.trc");
            var localPolicy = new TracePathAccessPolicy(allowDirectLocalAccess: true, mappings: null);

            SingleThreadTestContext.Run(async () =>
            {
                bool serverTraceEnabled = false;
                var connection = new FakeOracleConnection(
                    TestIdentity,
                    _ => Task.FromResult<IReadOnlyList<OracleSessionInfo>>(new[]
                    {
                        MakeSession(traceFile: localTracePath, sqlTrace: serverTraceEnabled ? "ENABLED" : "DISABLED")
                    }),
                    (_, _) => Task.FromResult(MakeSnapshot(
                        TestIdentity,
                        MakeStateRow(traceFile: localTracePath, sqlTrace: serverTraceEnabled ? "ENABLED" : "DISABLED"))),
                    (_, _, _, _, _) => { serverTraceEnabled = true; return Task.CompletedTask; },
                    (_, _, _) => { serverTraceEnabled = false; return Task.CompletedTask; });

                var pollGate = new AsyncManualResetGate();
                using var vm = new MainViewModel(
                    new FakeOracleConnector((_, _) => Task.FromResult<IOracleDatabaseConnection>(connection)),
                    livePollDelayAsync: (_, ct) => pollGate.WaitNextAsync(ct),
                    livePollInterval: TimeSpan.FromMilliseconds(5));

                await TestWait.WithTimeout(vm.ApplyTracePathPolicyAsync(localPolicy), 2000);
                await TestWait.WithTimeout(vm.ConnectAsync(SyntheticConnectionData.CreateSettings(), TimeSpan.FromSeconds(2)), 2000);
                await TestWait.WithTimeout(vm.LastRefreshTask, 2000);
                vm.SessionsPanel.SelectedSession = vm.Sessions[0];

                TraceControlOperationResult started = await TestWait.WithTimeout(vm.StartTraceAsync(), 2000);
                TestAssert.Equal(TraceControlOperationStatus.Started, started.Status);
                TestAssert.Equal(LiveTraceStreamStatus.WaitingForFile, vm.LiveStreamSnapshot!.Status);
                TestAssert.True(vm.LiveStreamSnapshot.Baseline.FileWasAbsent, "Absent file baseline must be flagged.");
                TestAssert.Equal(0L, vm.LiveStreamSnapshot.Baseline.InitialOffset);
                TestAssert.Equal("Waiting for trace file", vm.TraceEventsPanel.EventsEmptyTitle);

                // Poll while still absent -> remains WaitingForFile.
                pollGate.ReleaseOne();
                await Task.Delay(30);
                TestAssert.Equal(LiveTraceStreamStatus.WaitingForFile, vm.LiveStreamSnapshot.Status);
                TestAssert.Equal(0, vm.TraceEvents.Count);

                // Write UTF-8 BOM + split multibyte characters across separate delayed writes.
                string payload =
                    "PARSING IN CURSOR #10 len=40 dep=0 uid=1 oct=3 lid=1 tim=10 hv=3 ad='0' sqlid='utf8_live'\r\n" +
                    "select 'café € س 😀' from synth_utf8\r\n" +
                    "END OF STMT\r\n" +
                    "EXEC #10:c=4,e=25,r=1\r\n" +
                    "WAIT #10: nam='delayed trailing wait' ela= 7";
                byte[] preamble = Encoding.UTF8.GetPreamble();
                byte[] body = Utf8NoBom.GetBytes(payload);
                byte[] full = new byte[preamble.Length + body.Length];
                Buffer.BlockCopy(preamble, 0, full, 0, preamble.Length);
                Buffer.BlockCopy(body, 0, full, preamble.Length, body.Length);

                int split1 = preamble.Length +
                             Utf8NoBom.GetByteCount(payload.Substring(0, payload.IndexOf("€", StringComparison.Ordinal))) +
                             1;
                byte[] part1 = new byte[split1];
                Buffer.BlockCopy(full, 0, part1, 0, part1.Length);
                File.WriteAllBytes(localTracePath, part1);
                pollGate.ReleaseOne();
                await WaitUntilAsync(() => vm.LiveStreamSnapshot.BytesRead >= part1.Length, 2000, "First split chunk should be read.");
                TestAssert.Equal(0, vm.TraceEvents.Count);

                byte[] part2 = new byte[full.Length - split1];
                Buffer.BlockCopy(full, split1, part2, 0, part2.Length);
                AppendBytes(localTracePath, part2);
                pollGate.ReleaseOne();
                await WaitUntilAsync(() => vm.TraceEvents.Count == 3, 2000, "Completed records should emit after second chunk.");
                TestAssert.Equal("select 'café € س 😀' from synth_utf8", vm.TraceEvents[0].SqlText);

                // Stop flushes trailing incomplete WAIT record once with IsTruncated = true.
                TraceControlOperationResult stopped = await TestWait.WithTimeout(vm.StopTraceAsync(), 2000);
                TestAssert.Equal(TraceControlOperationStatus.Stopped, stopped.Status);
                TestAssert.Equal(4, vm.TraceEvents.Count);
                TestAssert.Equal("WAIT", vm.TraceEvents[3].Kind);
                TestAssert.True(vm.TraceEvents[3].IsTruncated, "Trailing incomplete line must flush as truncated.");
                TestAssert.Equal(LiveTraceStreamStatus.Completed, vm.LiveStreamSnapshot.Status);

                using var exclusive = new FileStream(localTracePath, FileMode.Open, FileAccess.ReadWrite, FileShare.None);
                TestAssert.True(exclusive.CanRead, "File handle must be released after stop.");
            });
        }
        finally
        {
            CleanupTempDirectory(tempDir);
        }
    }

    public static void TestTransientAndPartialAccessFailuresRecoverAndNeverOrphanServerTracing()
    {
        SingleThreadTestContext.Run(async () =>
        {
            var identity = new TraceFileIdentity(2, 2002);
            byte[] pre = Utf8NoBom.GetBytes("HEADER\r\n");
            byte[] ev1 = Utf8NoBom.GetBytes("EXEC #1:c=1,e=10,r=1\r\n");
            byte[] ev2 = Utf8NoBom.GetBytes("EXEC #1:c=2,e=20,r=2\r\n");
            byte[] partial = Utf8NoBom.GetBytes("EXEC #1:c=3,e=30,r=3");
            byte[] current = pre;
            int mode = 0; // 0=ok, 1=accessDenied, 2=transient

            var source = new FakeTraceFileSource();
            source.SetOpenHandler((_, _) =>
            {
                if (mode == 1)
                {
                    return TraceFileOpenResult.AccessDenied("Access denied while opening synthetic trace file.");
                }

                if (mode == 2)
                {
                    throw FakeTraceFileSource.CreateIoException(64, "simulated transient netname error");
                }

                return TraceFileOpenResult.Opened(source.CreateHandle(current, identity));
            });
            var probe = new FakeTraceFileProbe((_, _) => TraceFileProbeResult.Accessible(pre.Length));
            bool serverTraceEnabled = false;
            var connection = new FakeOracleConnection(
                TestIdentity,
                _ => Task.FromResult<IReadOnlyList<OracleSessionInfo>>(new[]
                {
                    MakeSession(sqlTrace: serverTraceEnabled ? "ENABLED" : "DISABLED")
                }),
                (_, _) => Task.FromResult(MakeSnapshot(TestIdentity, MakeStateRow(sqlTrace: serverTraceEnabled ? "ENABLED" : "DISABLED"))),
                (_, _, _, _, _) => { serverTraceEnabled = true; return Task.CompletedTask; },
                (_, _, _) => { serverTraceEnabled = false; return Task.CompletedTask; });

            var pollGate = new AsyncManualResetGate();
            using var vm = new MainViewModel(
                new FakeOracleConnector((_, _) => Task.FromResult<IOracleDatabaseConnection>(connection)),
                probe,
                source,
                livePollDelayAsync: (_, ct) => pollGate.WaitNextAsync(ct),
                livePollInterval: TimeSpan.FromMilliseconds(5),
                finalDrainTimeout: TimeSpan.FromMilliseconds(400));

            await TestWait.WithTimeout(vm.ApplyTracePathPolicyAsync(MappedPolicy), 2000);
            await TestWait.WithTimeout(vm.ConnectAsync(SyntheticConnectionData.CreateSettings(), TimeSpan.FromSeconds(2)), 2000);
            await TestWait.WithTimeout(vm.LastRefreshTask, 2000);
            vm.SessionsPanel.SelectedSession = vm.Sessions[0];
            await TestWait.WithTimeout(vm.StartTraceAsync(), 2000);

            // Read 1: event 1 arrives.
            current = Combine(pre, ev1);
            pollGate.ReleaseOne();
            await WaitUntilAsync(() => vm.TraceEvents.Count == 1, 2000, "Event 1 should arrive.");

            // Read 2: AccessDenied -> RetryingRead, server trace stays active & stoppable.
            mode = 1;
            pollGate.ReleaseOne();
            await WaitUntilAsync(() => vm.LiveStreamSnapshot?.Status == LiveTraceStreamStatus.RetryingRead && vm.LiveStreamSnapshot.IsError,
                2000, "AccessDenied should surface RetryingRead error warning.");
            TestAssert.Equal(TraceControlPhase.Tracing, vm.TraceController.Phase);
            TestAssert.True(vm.CanStopTrace, "AccessDenied must never orphan server tracing.");

            // Read 3: TransientError -> stays RetryingRead without advancing or duplicating.
            mode = 2;
            pollGate.ReleaseOne();
            await WaitUntilAsync(() => vm.LiveStreamSnapshot?.Status == LiveTraceStreamStatus.RetryingRead && !vm.LiveStreamSnapshot.IsError,
                2000, "TransientError should keep retrying.");

            // Read 4: recovers with event 2 -> zero duplication.
            mode = 0;
            current = Combine(pre, ev1, ev2, partial);
            pollGate.ReleaseOne();
            await WaitUntilAsync(() => vm.TraceEvents.Count == 2, 2000, "Event 2 should arrive after recovery.");
            TestAssert.Equal(LiveTraceStreamStatus.Reading, vm.LiveStreamSnapshot!.Status);
            TestAssert.Equal(0L, vm.TraceEvents[0].Sequence);
            TestAssert.Equal(1L, vm.TraceEvents[1].Sequence);

            // Read 5: AccessDenied persists at stop time -> Oracle trace still disabled, partial buffered event flushed once, Incomplete reported.
            mode = 1;
            TraceControlOperationResult stopped = await TestWait.WithTimeout(vm.StopTraceAsync(), 2000);
            TestAssert.Equal(TraceControlOperationStatus.Stopped, stopped.Status);
            TestAssert.Equal(TraceControlPhase.Idle, vm.TraceController.Phase);
            TestAssert.Equal(1, connection.DisableCallCount);
            TestAssert.Equal(LiveTraceStreamStatus.Incomplete, vm.LiveStreamSnapshot.Status);
            TestAssert.True(vm.LiveStreamSnapshot.IsError && vm.LiveStreamSnapshot.IsFinalized, "Denied stop drain must report finalized Incomplete error.");
            TestAssert.Equal(3, vm.TraceEvents.Count);
            TestAssert.True(vm.TraceEvents[2].IsTruncated, "Buffered partial record must flush once as truncated.");
            TestAssert.True(stopped.Message.IndexOf("incomplete", StringComparison.OrdinalIgnoreCase) >= 0,
                "Stop message should note incomplete live capture.");
        });
    }

    public static void TestTruncationAndReplacementStopWithoutMixingOrDuplicationAndDoNotOrphanTrace()
    {
        SingleThreadTestContext.Run(async () =>
        {
            byte[] pre = Utf8NoBom.GetBytes(new string('A', 300) + "\r\n");
            byte[] ev1 = Utf8NoBom.GetBytes("EXEC #1:c=1,e=10,r=1\r\n");
            byte[] replacement = Utf8NoBom.GetBytes(new string('B', 600) + "\r\nEXEC #99:c=9,e=99,r=9\r\n");
            byte[] current = pre;
            var currentId = new TraceFileIdentity(1, 3001);
            bool serverTraceEnabled = false;

            var source = new FakeTraceFileSource();
            source.SetOpenHandler((_, _) =>
                TraceFileOpenResult.Opened(source.CreateHandle(current, currentId)));
            var probe = new FakeTraceFileProbe((_, _) => TraceFileProbeResult.Accessible(pre.Length));
            var connection = new FakeOracleConnection(
                TestIdentity,
                _ => Task.FromResult<IReadOnlyList<OracleSessionInfo>>(new[]
                {
                    MakeSession(sqlTrace: serverTraceEnabled ? "ENABLED" : "DISABLED")
                }),
                (_, _) => Task.FromResult(MakeSnapshot(TestIdentity, MakeStateRow(sqlTrace: serverTraceEnabled ? "ENABLED" : "DISABLED"))),
                (_, _, _, _, _) => { serverTraceEnabled = true; return Task.CompletedTask; },
                (_, _, _) => { serverTraceEnabled = false; return Task.CompletedTask; });

            var pollGate = new AsyncManualResetGate();
            using var vm = new MainViewModel(
                new FakeOracleConnector((_, _) => Task.FromResult<IOracleDatabaseConnection>(connection)),
                probe,
                source,
                livePollDelayAsync: (_, ct) => pollGate.WaitNextAsync(ct),
                livePollInterval: TimeSpan.FromMilliseconds(5));

            await TestWait.WithTimeout(vm.ApplyTracePathPolicyAsync(MappedPolicy), 2000);
            await TestWait.WithTimeout(vm.ConnectAsync(SyntheticConnectionData.CreateSettings(), TimeSpan.FromSeconds(2)), 2000);
            await TestWait.WithTimeout(vm.LastRefreshTask, 2000);
            vm.SessionsPanel.SelectedSession = vm.Sessions[0];
            await TestWait.WithTimeout(vm.StartTraceAsync(), 2000);

            // Event 1 from original file.
            current = Combine(pre, ev1);
            pollGate.ReleaseOne();
            await WaitUntilAsync(() => vm.TraceEvents.Count == 1, 2000, "Event 1 should be read.");

            // Replace file with larger file of different identity containing EXEC #99.
            current = replacement;
            currentId = new TraceFileIdentity(1, 9999);
            pollGate.ReleaseOne();
            await WaitUntilAsync(() => vm.LiveStreamSnapshot?.Status == LiveTraceStreamStatus.Incomplete,
                2000, "Replacement must transition live stream to Incomplete.");

            TestAssert.Equal(1, vm.TraceEvents.Count);
            TestAssert.True(vm.TraceEvents[0].RawBlock.Contains("EXEC #1:"), "Original event must be retained.");
            TestAssert.Equal(TraceControlPhase.Tracing, vm.TraceController.Phase);
            TestAssert.True(vm.CanStopTrace, "Replacement discontinuity must not orphan server trace.");

            TraceControlOperationResult stopped = await TestWait.WithTimeout(vm.StopTraceAsync(), 2000);
            TestAssert.Equal(TraceControlOperationStatus.Stopped, stopped.Status);
            TestAssert.Equal(1, connection.DisableCallCount);
            TestAssert.Equal(LiveTraceStreamStatus.Incomplete, vm.LiveStreamSnapshot!.Status);
            TestAssert.Equal(1, vm.TraceEvents.Count);

            // Repeat test with in-place truncation (same FileId, shorter length).
            current = pre;
            currentId = new TraceFileIdentity(1, 3002);
            await TestWait.WithTimeout(vm.StartTraceAsync(), 2000);
            current = Combine(pre, ev1);
            pollGate.ReleaseOne();
            await WaitUntilAsync(() => vm.TraceEvents.Count == 1, 2000, "Capture 2 event 1 should arrive.");
            current = Utf8NoBom.GetBytes("short");
            pollGate.ReleaseOne();
            await WaitUntilAsync(() => vm.LiveStreamSnapshot?.Status == LiveTraceStreamStatus.Incomplete,
                2000, "Truncation must transition live stream to Incomplete.");
            TestAssert.Equal(TraceControlPhase.Tracing, vm.TraceController.Phase);
            TestAssert.Equal(TraceControlOperationStatus.Stopped, (await TestWait.WithTimeout(vm.StopTraceAsync(), 2000)).Status);
            TestAssert.Equal(1, vm.TraceEvents.Count);
        });
    }

    public static void TestRepeatedCapturesResetParserAndIsolateStaleCallbacksAndConflicts()
    {
        SingleThreadTestContext.Run(async () =>
        {
            var identity = new TraceFileIdentity(4, 4004);
            string cap1Pre = "HEADER1\r\n";
            string cap1Body =
                "PARSING IN CURSOR #10 len=28 dep=0 uid=1 oct=3 lid=1 tim=1 hv=1 ad='0' sqlid='cap1_sql'\r\n" +
                "select CAP1_SQL from synth_1\r\n" +
                "END OF STMT\r\n" +
                "BINDS #10:\r\n" +
                " bind 0: name='p_cap1' dty=1 mxl=32(06) avl=06 flg=00\r\n" +
                "   value=\"SECRET1\"\r\n" +
                "EXEC #10:c=1,e=10,r=1\r\n";
            string betweenCaptures =
                "PARSING IN CURSOR #99 len=28 dep=0 uid=1 oct=3 lid=1 tim=2 hv=2 ad='0' sqlid='between_sql'\r\n" +
                "select INTER_CAPTURE_SQL from synth_mid\r\n" +
                "END OF STMT\r\n" +
                "EXEC #99:c=2,e=20,r=1\r\n";
            string cap2Body = "EXEC #10:c=5,e=50,r=3\r\n";

            byte[] current = Utf8NoBom.GetBytes(cap1Pre);
            bool serverTraceEnabled = false;
            var source = new FakeTraceFileSource();
            source.SetOpenHandler((_, _) =>
                TraceFileOpenResult.Opened(source.CreateHandle(current, identity)));
            var probe = new FakeTraceFileProbe((_, _) => TraceFileProbeResult.Accessible(current.Length));
            var connection = new FakeOracleConnection(
                TestIdentity,
                _ => Task.FromResult<IReadOnlyList<OracleSessionInfo>>(new[]
                {
                    MakeSession(sqlTrace: serverTraceEnabled ? "ENABLED" : "DISABLED")
                }),
                (_, _) => Task.FromResult(MakeSnapshot(TestIdentity, MakeStateRow(sqlTrace: serverTraceEnabled ? "ENABLED" : "DISABLED"))),
                (_, _, _, _, _) => { serverTraceEnabled = true; return Task.CompletedTask; },
                (_, _, _) => { serverTraceEnabled = false; return Task.CompletedTask; });

            var pollGate = new AsyncManualResetGate();
            using var vm = new MainViewModel(
                new FakeOracleConnector((_, _) => Task.FromResult<IOracleDatabaseConnection>(connection)),
                probe,
                source,
                livePollDelayAsync: (_, ct) => pollGate.WaitNextAsync(ct),
                livePollInterval: TimeSpan.FromMilliseconds(5));

            await TestWait.WithTimeout(vm.ApplyTracePathPolicyAsync(MappedPolicy), 2000);
            await TestWait.WithTimeout(vm.ConnectAsync(SyntheticConnectionData.CreateSettings(), TimeSpan.FromSeconds(2)), 2000);
            await TestWait.WithTimeout(vm.LastRefreshTask, 2000);
            vm.SessionsPanel.SelectedSession = vm.Sessions[0];

            // Capture 1.
            await TestWait.WithTimeout(vm.StartTraceAsync(), 2000);
            long cap1Id = vm.LiveStreamSnapshot!.CaptureId;

            // Conflicting actions blocked while tracing.
            TestAssert.True(!vm.CanOpenTraceFile, "Open .trc must be disabled while live trace is active.");
            TestAssert.True(!vm.TraceEventsPanel.CanClearTrace, "Clear must be disabled while live trace is active.");
            OfflineTraceLoadResult blockedOpen = await TestWait.WithTimeout(vm.OpenTraceFileAsync(@"C:\synthetic\blocked.trc"), 2000);
            TestAssert.Equal(OfflineTraceLoadStatus.Unavailable, blockedOpen.Status);
            TestAssert.True(!vm.TraceEventsPanel.ClearSelectedTraceFile(), "Clear must refuse during active live capture.");
            TestAssert.Equal(TraceControlOperationStatus.Rejected, (await TestWait.WithTimeout(vm.StartTraceAsync(), 2000)).Status);

            current = Utf8NoBom.GetBytes(cap1Pre + cap1Body);
            pollGate.ReleaseOne();
            await WaitUntilAsync(() => vm.TraceEvents.Count == 3, 2000, "Capture 1 events should load.");
            TestAssert.Equal("SECRET1", vm.TraceEvents[2].BindVariables[0].ValueDisplay);

            await TestWait.WithTimeout(vm.StopTraceAsync(), 2000);
            TestAssert.Equal(3, vm.TraceEvents.Count);
            TestAssert.True(vm.CanOpenTraceFile, "Open .trc should re-enable after stop.");

            // Append unrelated events while stopped; capture 2 must exclude them and reset parser state.
            current = Utf8NoBom.GetBytes(cap1Pre + cap1Body + betweenCaptures);
            await TestWait.WithTimeout(vm.StartTraceAsync(), 2000);
            long cap2Id = vm.LiveStreamSnapshot!.CaptureId;
            TestAssert.True(cap2Id > cap1Id, "Capture 2 must have a new capture ID.");
            TestAssert.Equal(0, vm.TraceEvents.Count);

            current = Utf8NoBom.GetBytes(cap1Pre + cap1Body + betweenCaptures + cap2Body);
            pollGate.ReleaseOne();
            await WaitUntilAsync(() => vm.TraceEvents.Count == 1, 2000, "Capture 2 event should load.");

            TraceEventRow cap2Exec = vm.TraceEvents[0];
            TestAssert.Equal(0L, cap2Exec.Sequence);
            TestAssert.Equal(string.Empty, cap2Exec.SqlText);
            TestAssert.Equal(0, cap2Exec.BindVariables.Count);

            // Inject stale batch and stale snapshot from capture 1; must be ignored cleanly.
            var staleEvent = TraceParser.Parse("EXEC #55:c=1,e=1,r=1\r\n")[0];
            var staleSnapshot = new LiveTraceStreamSnapshot(
                cap1Id,
                LiveTraceStreamStatus.Reading,
                new TraceTargetPin(1, TestIdentity, 42, 1001, ServerTracePath),
                vm.LiveStreamSnapshot.Baseline,
                DateTimeOffset.UtcNow,
                null,
                10,
                10,
                1,
                0,
                false,
                false,
                false,
                "stale");
            vm.TraceEventsPanel.ApplyLiveStreamState(staleSnapshot);
            vm.TraceEventsPanel.EnqueueLiveBatch(new LiveTraceBatch(cap1Id, new[] { staleEvent }, staleSnapshot));
            TestAssert.Equal(1, vm.TraceEvents.Count);
            TestAssert.Equal(cap2Id, vm.TraceEventsPanel.LiveSnapshot!.CaptureId);

            await TestWait.WithTimeout(vm.StopTraceAsync(), 2000);
            TestAssert.Equal(1, vm.TraceEvents.Count);

            // Verify starting live trace while offline file load is blocked/pending is rejected.
            using var loadStarted = new ManualResetEventSlim(false);
            using var releaseLoad = new ManualResetEventSlim(false);
            source.SetOpenHandler((path, _) =>
            {
                if (path.IndexOf("slow_offline", StringComparison.OrdinalIgnoreCase) >= 0)
                {
                    return TraceFileOpenResult.Opened(source.CreateHandle(
                        Utf8NoBom.GetBytes("EXEC #1:c=1,e=1,r=1\r\n"),
                        new TraceFileIdentity(9, 9),
                        readOverride: (_, _, _, _, _) =>
                        {
                            loadStarted.Set();
                            releaseLoad.Wait(5000);
                            return 0;
                        }));
                }

                return TraceFileOpenResult.Opened(source.CreateHandle(current, identity));
            });

            Task<OfflineTraceLoadResult> slowOffline = vm.OpenTraceFileAsync(@"C:\synthetic\slow_offline.trc");
            TestAssert.True(loadStarted.Wait(2000), "Offline load should start.");
            TestAssert.True(!vm.CanStartTrace, "Start trace must disable while offline file is loading.");
            TraceControlOperationResult rejectedStart = await TestWait.WithTimeout(vm.StartTraceAsync(), 2000);
            TestAssert.Equal(TraceControlOperationStatus.Rejected, rejectedStart.Status);
            releaseLoad.Set();
            await TestWait.WithTimeout(slowOffline, 2000);
        });
    }

    public static void TestStopReadRacesFinalDrainOnceOnAutoStopSessionExitDisconnectAndClose()
    {
        SingleThreadTestContext.Run(async () =>
        {
            byte[] pre = Utf8NoBom.GetBytes("HEADER\r\n");
            byte[] ev1 = Utf8NoBom.GetBytes("EXEC #1:c=1,e=10,r=1\r\n");
            byte[] ev2 = Utf8NoBom.GetBytes("EXEC #2:c=2,e=20,r=2\r\n");
            var identity = new TraceFileIdentity(5, 5005);

            // Case A: hung in-flight read times out cleanly during bounded StopTraceAsync without hanging or losing buffered event.
            var readBlocked = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
            using (var releaseRead = new ManualResetEventSlim(false))
            {
                int blockNextRead = 0;
                byte[] bytesA = pre;
                bool enabledA = false;
                var sourceA = new FakeTraceFileSource();
                sourceA.SetOpenHandler((_, _) =>
                {
                    byte[] snapshot = Volatile.Read(ref bytesA);
                    return TraceFileOpenResult.Opened(sourceA.CreateHandle(
                        snapshot,
                        identity,
                        readOverride: (offset, buffer, index, count, _) =>
                        {
                            if (Interlocked.CompareExchange(ref blockNextRead, 0, 1) == 1)
                            {
                                readBlocked.TrySetResult(true);
                                releaseRead.Wait(5000);
                                return 0;
                            }

                            int available = (int)Math.Min(count, snapshot.Length - offset);
                            if (available <= 0)
                            {
                                return 0;
                            }

                            Buffer.BlockCopy(snapshot, (int)offset, buffer, index, available);
                            return available;
                        }));
                });
                var probe = new FakeTraceFileProbe((_, _) => TraceFileProbeResult.Accessible(pre.Length));
                var connA = new FakeOracleConnection(
                    TestIdentity,
                    _ => Task.FromResult<IReadOnlyList<OracleSessionInfo>>(new[] { MakeSession(sqlTrace: enabledA ? "ENABLED" : "DISABLED") }),
                    (_, _) => Task.FromResult(MakeSnapshot(TestIdentity, MakeStateRow(sqlTrace: enabledA ? "ENABLED" : "DISABLED"))),
                    (_, _, _, _, _) => { enabledA = true; return Task.CompletedTask; },
                    (_, _, _) => { enabledA = false; return Task.CompletedTask; });

                var pollGate = new AsyncManualResetGate();
                using var vmA = new MainViewModel(
                    new FakeOracleConnector((_, _) => Task.FromResult<IOracleDatabaseConnection>(connA)),
                    probe,
                    sourceA,
                    livePollDelayAsync: (_, ct) => pollGate.WaitNextAsync(ct),
                    livePollInterval: TimeSpan.FromMilliseconds(5),
                    finalDrainTimeout: TimeSpan.FromMilliseconds(120));
                try
                {
                    await TestWait.WithTimeout(vmA.ApplyTracePathPolicyAsync(MappedPolicy), 2000);
                    await TestWait.WithTimeout(vmA.ConnectAsync(SyntheticConnectionData.CreateSettings(), TimeSpan.FromSeconds(2)), 2000);
                    await TestWait.WithTimeout(vmA.LastRefreshTask, 2000);
                    vmA.SessionsPanel.SelectedSession = vmA.Sessions[0];
                    await TestWait.WithTimeout(vmA.StartTraceAsync(), 2000);

                    Volatile.Write(ref bytesA, Combine(pre, ev1));
                    pollGate.ReleaseOne();
                    await WaitUntilAsync(() => vmA.TraceEvents.Count == 1, 2000, "Event 1 should arrive before hung read.");

                    // Append new bytes so the second poll enters ReadAt, then gate it so it genuinely hangs.
                    Volatile.Write(ref bytesA, Combine(pre, ev1, ev2));
                    Volatile.Write(ref blockNextRead, 1);
                    pollGate.ReleaseOne();
                    using (var waitCts = new CancellationTokenSource())
                    {
                        Task completed = await Task.WhenAny(readBlocked.Task, Task.Delay(2000, waitCts.Token));
                        waitCts.Cancel();
                        TestAssert.True(ReferenceEquals(completed, readBlocked.Task), "Second read should block.");
                    }

                    // Clearing retained baseline while live stream is active must not dispose reader prematurely.
                    vmA.TraceController.ClearRetainedBaseline();
                    TestAssert.True(vmA.RetainedTraceBaseline is not null, "Retained baseline must not dispose while stream active.");

                    var sw = Stopwatch.StartNew();
                    TraceControlOperationResult stopped = await TestWait.WithTimeout(vmA.StopTraceAsync(), 2000);
                    sw.Stop();
                    TestAssert.True(sw.ElapsedMilliseconds < 1500, "Bounded drain timeout must keep stop responsive.");
                    TestAssert.Equal(TraceControlOperationStatus.Stopped, stopped.Status);
                    TestAssert.Equal(LiveTraceStreamStatus.Incomplete, vmA.LiveStreamSnapshot!.Status);
                    TestAssert.Equal(1, vmA.TraceEvents.Count);
                    TestAssert.Equal(1, connA.DisableCallCount);
                }
                finally
                {
                    releaseRead.Set();
                }

                await WaitUntilAsync(() => sourceA.ActiveHandleCount == 0, 2000, "Late hung handle must dispose cleanly.");
            }

            // Case B: Auto-stop, session exit, disconnect, close, and unconfirmed stop preserving recovery warning.
            {
                byte[] bytesB = pre;
                bool enabledB = false;
                bool sessionGone = false;
                bool failDisable = false;
                var timerGate = new TaskCompletionSource<object?>(TaskCreationOptions.RunContinuationsAsynchronously);
                var timerStarted = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
                var sourceB = new FakeTraceFileSource();
                sourceB.SetOpenHandler((_, _) =>
                    TraceFileOpenResult.Opened(sourceB.CreateHandle(bytesB, identity)));
                var probe = new FakeTraceFileProbe((_, _) => TraceFileProbeResult.Accessible(pre.Length));
                var connB = new FakeOracleConnection(
                    TestIdentity,
                    _ => Task.FromResult<IReadOnlyList<OracleSessionInfo>>(
                        sessionGone ? Array.Empty<OracleSessionInfo>() : new[] { MakeSession(sqlTrace: enabledB ? "ENABLED" : "DISABLED") }),
                    (_, _) => Task.FromResult(sessionGone
                        ? MakeSnapshot(TestIdentity)
                        : MakeSnapshot(TestIdentity, MakeStateRow(sqlTrace: enabledB ? "ENABLED" : "DISABLED"))),
                    (_, _, _, _, _) => { enabledB = true; return Task.CompletedTask; },
                    (_, _, _) =>
                    {
                        if (failDisable)
                        {
                            return Task.FromException(new IOException("synthetic disable failure"));
                        }

                        enabledB = false;
                        return Task.CompletedTask;
                    });

                using var vmB = new MainViewModel(
                    new FakeOracleConnector((_, _) => Task.FromResult<IOracleDatabaseConnection>(connB)),
                    probe,
                    sourceB,
                    traceDelayAsync: (_, ct) =>
                    {
                        timerStarted.TrySetResult(true);
                        var tcs = new TaskCompletionSource<object?>(TaskCreationOptions.RunContinuationsAsynchronously);
                        ct.Register(() => tcs.TrySetCanceled(ct));
                        timerGate.Task.ContinueWith(_ => tcs.TrySetResult(null), TaskScheduler.Default);
                        return tcs.Task;
                    },
                    livePollDelayAsync: (_, ct) => new AsyncManualResetGate().WaitNextAsync(ct),
                    finalDrainTimeout: TimeSpan.FromMilliseconds(500));

                await TestWait.WithTimeout(vmB.ApplyTracePathPolicyAsync(MappedPolicy), 2000);
                await TestWait.WithTimeout(vmB.ConnectAsync(SyntheticConnectionData.CreateSettings(), TimeSpan.FromSeconds(2)), 2000);
                await TestWait.WithTimeout(vmB.LastRefreshTask, 2000);
                vmB.SessionsPanel.SelectedSession = vmB.Sessions[0];

                // B1: Auto-stop drains final bytes cleanly.
                await TestWait.WithTimeout(vmB.StartTraceAsync(new TraceStartOptions(true, false, TimeSpan.FromMinutes(1))), 2000);
                await TestWait.WithTimeout(timerStarted.Task, 2000);
                bytesB = Combine(pre, ev1);
                timerGate.SetResult(null);
                await WaitUntilAsync(() => vmB.TraceController.Phase == TraceControlPhase.Idle && vmB.LiveStreamSnapshot?.IsFinalized == true,
                    2000, "Auto-stop must disable and finalize drain.");
                vmB.TraceEventsPanel.FlushPendingLiveNowIfOnUi();
                TestAssert.Equal(LiveTraceStreamStatus.Completed, vmB.LiveStreamSnapshot!.Status);
                TestAssert.Equal(1, vmB.TraceEvents.Count);

                // B2: Session exit drains final bytes cleanly.
                bytesB = Combine(pre, ev1);
                await TestWait.WithTimeout(vmB.StartTraceAsync(new TraceStartOptions(true, false, null)), 2000);
                bytesB = Combine(pre, ev1, ev2);
                sessionGone = true;
                await TestWait.WithTimeout(vmB.RefreshSessionsAsync(), 2000);
                await WaitUntilAsync(() => vmB.TraceController.Phase == TraceControlPhase.Idle && vmB.LiveStreamSnapshot?.IsFinalized == true,
                    2000, "Session exit must finalize drain.");
                vmB.TraceEventsPanel.FlushPendingLiveNowIfOnUi();
                TestAssert.Equal(1, vmB.TraceEvents.Count);

                // B3: Close cleanup drains final bytes cleanly and retains events.
                sessionGone = false;
                enabledB = false;
                await TestWait.WithTimeout(vmB.RefreshSessionsAsync(), 2000);
                vmB.SessionsPanel.SelectedSession = vmB.Sessions[0];
                bytesB = pre;
                await TestWait.WithTimeout(vmB.StartTraceAsync(new TraceStartOptions(true, false, null)), 2000);
                bytesB = Combine(pre, ev1);
                TraceControlOperationResult closed = await TestWait.WithTimeout(vmB.StopTraceForCloseAsync(), 2000);
                TestAssert.Equal(TraceControlOperationStatus.Stopped, closed.Status);
                TestAssert.Equal(1, vmB.TraceEvents.Count);

                // B4: Reading failure must NOT hide uncertain stop recovery warning.
                failDisable = true;
                await TestWait.WithTimeout(vmB.StartTraceAsync(new TraceStartOptions(true, false, null)), 2000);
                sourceB.SetOpenHandler((_, _) => TraceFileOpenResult.AccessDenied("denied"));
                TraceControlOperationResult unconfirmed = await TestWait.WithTimeout(vmB.StopTraceAsync(), 2000);
                TestAssert.Equal(TraceControlOperationStatus.Unconfirmed, unconfirmed.Status);
                TestAssert.Equal(TraceControlPhase.Unconfirmed, vmB.TraceController.Phase);
                TestAssert.True(vmB.TraceControlPanel.HasRecoveryGuidance &&
                                vmB.TraceControlPanel.RecoveryGuidance.Contains("SESSION_TRACE_DISABLE"),
                    "Reading failure must never hide unconfirmed stop recovery guidance.");

                // Disconnect drains/stops stream cleanly while preserving Unconfirmed recovery guidance.
                await TestWait.WithTimeout(vmB.DisconnectAsync(), 2000);
                TestAssert.Equal(TraceControlPhase.Unconfirmed, vmB.TraceController.Phase);
                TestAssert.True(vmB.TraceControlPanel.HasRecoveryGuidance, "Recovery guidance must stay visible after disconnect.");
                TestAssert.Equal(LiveTraceStreamStatus.Incomplete, vmB.LiveStreamSnapshot!.Status);
            }
        });
    }

    public static void TestOfflineSwitchAndNoMixingAfterLiveCapture()
    {
        SingleThreadTestContext.Run(async () =>
        {
            byte[] offlineBytes = Utf8NoBom.GetBytes("EXEC #7:c=1,e=1,r=7\r\n");
            byte[] livePre = Utf8NoBom.GetBytes("HEADER\r\n");
            byte[] liveNew = Utf8NoBom.GetBytes("EXEC #8:c=2,e=2,r=8\r\n");
            byte[] currentLive = livePre;
            bool enabled = false;

            var source = new FakeTraceFileSource();
            source.SetOpenHandler((path, _) =>
            {
                byte[] bytes = path.IndexOf("offline_src", StringComparison.OrdinalIgnoreCase) >= 0
                    ? offlineBytes
                    : currentLive;
                return TraceFileOpenResult.Opened(source.CreateHandle(bytes, new TraceFileIdentity(1, 6001)));
            });
            var probe = new FakeTraceFileProbe((_, _) => TraceFileProbeResult.Accessible(livePre.Length));
            var conn = new FakeOracleConnection(
                TestIdentity,
                _ => Task.FromResult<IReadOnlyList<OracleSessionInfo>>(new[] { MakeSession(sqlTrace: enabled ? "ENABLED" : "DISABLED") }),
                (_, _) => Task.FromResult(MakeSnapshot(TestIdentity, MakeStateRow(sqlTrace: enabled ? "ENABLED" : "DISABLED"))),
                (_, _, _, _, _) => { enabled = true; return Task.CompletedTask; },
                (_, _, _) => { enabled = false; return Task.CompletedTask; });

            var pollGate = new AsyncManualResetGate();
            using var vm = new MainViewModel(
                new FakeOracleConnector((_, _) => Task.FromResult<IOracleDatabaseConnection>(conn)),
                probe,
                source,
                livePollDelayAsync: (_, ct) => pollGate.WaitNextAsync(ct),
                livePollInterval: TimeSpan.FromMilliseconds(5));

            await TestWait.WithTimeout(vm.OpenTraceFileAsync(@"C:\synthetic\offline_src.trc"), 2000);
            TestAssert.Equal(1, vm.TraceEvents.Count);
            TestAssert.True(vm.TraceEvents[0].RawBlock.Contains("EXEC #7:"), "Offline event should be visible first.");

            await TestWait.WithTimeout(vm.ApplyTracePathPolicyAsync(MappedPolicy), 2000);
            await TestWait.WithTimeout(vm.ConnectAsync(SyntheticConnectionData.CreateSettings(), TimeSpan.FromSeconds(2)), 2000);
            await TestWait.WithTimeout(vm.LastRefreshTask, 2000);
            vm.SessionsPanel.SelectedSession = vm.Sessions[0];

            // Start live trace while offline file is open -> no mixing before live events arrive.
            await TestWait.WithTimeout(vm.StartTraceAsync(), 2000);
            TestAssert.Equal("offline_src.trc", vm.SelectedTraceFileName);
            TestAssert.True(vm.TraceEventsPanel.LiveCaptureStatusText.Contains("offline_src.trc"),
                "Live status must honestly note offline file is still shown until live events arrive.");

            // As soon as first live event arrives, grid switches cleanly to live mode without mixing offline rows!
            currentLive = Combine(livePre, liveNew);
            pollGate.ReleaseOne();
            await WaitUntilAsync(() => vm.TraceEventsPanel.IsDisplayingLiveCapture && vm.TraceEvents.Count == 1,
                2000, "Grid must switch to live mode when first live event arrives.");
            TestAssert.Equal(string.Empty, vm.SelectedTraceFileName);
            TestAssert.True(vm.TraceEvents[0].RawBlock.Contains("EXEC #8:"), "Only live event may be displayed.");

            await TestWait.WithTimeout(vm.StopTraceAsync(), 2000);

            // Re-opening offline file after stop clears retained live capture cleanly.
            await TestWait.WithTimeout(vm.OpenTraceFileAsync(@"C:\synthetic\offline_src.trc"), 2000);
            TestAssert.True(!vm.TraceEventsPanel.IsDisplayingLiveCapture && !vm.TraceEventsPanel.HasLiveCapture,
                "Opening offline file must clear retained live capture.");
            TestAssert.Equal(1, vm.TraceEvents.Count);
            TestAssert.True(vm.TraceEvents[0].RawBlock.Contains("EXEC #7:"), "Offline event must load cleanly.");
        });
    }

    public static void TestDispatcherBatchingPreservesSelectionDetailsFiltersAndScrollPositionOnSta()
    {
        WpfStaHost.EnsureApplication();
        SynchronizationContext? previous = SynchronizationContext.Current;
        SynchronizationContext.SetSynchronizationContext(
            new DispatcherSynchronizationContext(Dispatcher.CurrentDispatcher));
        try
        {
            RunDispatcherBatchingSta();
        }
        finally
        {
            SynchronizationContext.SetSynchronizationContext(previous);
        }
    }

    private static void RunDispatcherBatchingSta()
    {
        var identity = new TraceFileIdentity(8, 8008);
        var builder = new StringBuilder();
        builder.Append("HEADER\r\n");
        string initialPayload = BuildManyExecRecords(1, 25);
        byte[] current = Utf8NoBom.GetBytes(builder.ToString());
        bool enabled = false;

        var source = new FakeTraceFileSource();
        source.SetOpenHandler((_, _) =>
            TraceFileOpenResult.Opened(source.CreateHandle(current, identity)));
        var probe = new FakeTraceFileProbe((_, _) => TraceFileProbeResult.Accessible(current.Length));
        var conn = new FakeOracleConnection(
            TestIdentity,
            _ => Task.FromResult<IReadOnlyList<OracleSessionInfo>>(new[]
            {
                MakeSession(42, 1001, sqlTrace: enabled ? "ENABLED" : "DISABLED"),
                MakeSession(77, 2002, sqlTrace: "DISABLED", traceFile: SecondServerTracePath)
            }),
            (sid, _) => Task.FromResult(MakeSnapshot(TestIdentity, MakeStateRow(sid, sid == 42 ? 1001 : 2002, sqlTrace: enabled ? "ENABLED" : "DISABLED"))),
            (_, _, _, _, _) => { enabled = true; return Task.CompletedTask; },
            (_, _, _) => { enabled = false; return Task.CompletedTask; });

        var pollGate = new AsyncManualResetGate();
        using var vm = new MainViewModel(
            new FakeOracleConnector((_, _) => Task.FromResult<IOracleDatabaseConnection>(conn)),
            probe,
            source,
            livePollDelayAsync: (_, ct) => pollGate.WaitNextAsync(ct),
            livePollInterval: TimeSpan.FromMilliseconds(5));

        var toolbar = new ToolbarView { DataContext = vm.Toolbar };
        var header = new TraceEventsHeaderView { DataContext = vm.TraceEventsPanel };
        var eventsView = new TraceEventsView { DataContext = vm.TraceEventsPanel };
        var detailsView = new EventDetailsView { DataContext = vm.EventDetailsPanel };
        eventsView.Measure(new Size(620, 220));
        eventsView.Arrange(new Rect(0, 0, 620, 220));
        eventsView.UpdateLayout();
        WpfStaHost.PumpDispatcher();

        Button openBtn = WpfStaHost.RequireControl<Button>(toolbar, "OpenTraceFileButton");
        Button clearBtn = WpfStaHost.RequireControl<Button>(header, "ClearTraceFileButton");
        TextBox liveSummaryBox = WpfStaHost.RequireControl<TextBox>(header, "LiveCaptureSummaryTextBox");
        TextBox liveStatusBox = WpfStaHost.RequireControl<TextBox>(header, "LiveCaptureStatusTextBox");
        DataGrid grid = WpfStaHost.RequireControl<DataGrid>(eventsView, "TraceEventsDataGrid");

        TestAssert.True(liveSummaryBox.IsReadOnly && liveStatusBox.IsReadOnly, "Live capture strip must be read-only selectable plain text.");

        WaitOnDispatcher(vm.ApplyTracePathPolicyAsync(MappedPolicy));
        WaitOnDispatcher(vm.ConnectAsync(SyntheticConnectionData.CreateSettings(), TimeSpan.FromSeconds(2)));
        WaitOnDispatcher(vm.LastRefreshTask);
        vm.SessionsPanel.SelectedSession = vm.Sessions[0];
        WaitOnDispatcher(vm.StartTraceAsync());
        WpfStaHost.PumpDispatcher();

        TestAssert.True(!openBtn.IsEnabled, "Open .trc must disable during active live trace.");
        TestAssert.True(!clearBtn.IsEnabled, "Clear must disable during active live trace.");
        TestAssert.True(liveSummaryBox.Text.Contains("SID 42, Serial# 1001"), "Pinned target must show in live summary.");

        // Switch session row selection; live summary remains pinned.
        vm.SessionsPanel.SelectedSession = vm.Sessions[1];
        WpfStaHost.PumpDispatcher();
        TestAssert.True(liveSummaryBox.Text.Contains("SID 42, Serial# 1001"), "Summary must stay pinned when selection changes.");

        // Emit first 25 live events and select row #2 while scrolled down slightly.
        current = Utf8NoBom.GetBytes("HEADER\r\n" + initialPayload);
        pollGate.ReleaseOne();
        PumpUntil(() => vm.TraceEvents.Count == 25, 2000, "Expected first 25 live events.");
        WpfStaHost.PumpDispatcher();

        TraceEventRow inspected = vm.TraceEvents[2];
        vm.TraceEventsPanel.SelectedEvent = inspected;
        vm.EventDetailsPanel.DetailsTabIndex = 1;
        vm.TraceEventsPanel.EventSearchText = "EXEC";
        eventsView.UpdateLayout();
        WpfStaHost.PumpDispatcher();

        ScrollViewer? scrollViewer = FindVisualChild<ScrollViewer>(grid);
        TestAssert.True(scrollViewer is not null, "DataGrid should contain a ScrollViewer.");
        scrollViewer!.ScrollToVerticalOffset(5);
        eventsView.UpdateLayout();
        WpfStaHost.PumpDispatcher();
        double savedOffset = scrollViewer.VerticalOffset;
        TestAssert.True(savedOffset > 0, "Expected non-zero vertical scroll offset before appending live batches.");

        // Emit 260 more EXEC events plus 1 WAIT event filtered out (exceeds MaxLiveRowsPerUiFlush = 200).
        string burstPayload = initialPayload + BuildManyExecRecords(26, 285) + "WAIT #286: nam='hidden wait' ela= 5\r\n";
        current = Utf8NoBom.GetBytes("HEADER\r\n" + burstPayload);
        pollGate.ReleaseOne();
        PumpUntil(() => vm.TraceEvents.Count == 286, 3000, "Expected all 286 live events via bounded batches.");
        WpfStaHost.PumpDispatcher();

        TestAssert.True(ReferenceEquals(inspected, vm.TraceEventsPanel.SelectedEvent),
            "Selected live event must be preserved across incoming batches.");
        TestAssert.Equal(1, vm.EventDetailsPanel.DetailsTabIndex);
        TestAssert.Equal("EXEC", vm.TraceEventsPanel.EventSearchText);
        TestAssert.Equal(savedOffset, scrollViewer.VerticalOffset);
        TestAssert.Equal(285, vm.TraceEventsPanel.VisibleEventCount);
        TestAssert.Equal(inspected.RawBlock, vm.GetCopyText());

        // Stop, verify Clear re-enables and clears retained capture cleanly.
        WaitOnDispatcher(vm.StopTraceAsync());
        WpfStaHost.PumpDispatcher();
        TestAssert.True(openBtn.IsEnabled, "Open .trc must re-enable after stop.");
        TestAssert.True(clearBtn.IsEnabled, "Clear must re-enable after stop.");
        TestAssert.Equal(286, vm.TraceEvents.Count);

        vm.ClearSelectedTraceFile();
        WpfStaHost.PumpDispatcher();
        TestAssert.Equal(0, vm.TraceEvents.Count);
        TestAssert.True(!vm.TraceEventsPanel.HasLiveCapture, "Clear must dismiss retained live capture.");

        // MainWindow minimum-size layout check with live header controls present.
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

    private static string BuildManyExecRecords(int startInclusive, int endInclusive)
    {
        var sb = new StringBuilder();
        for (int i = startInclusive; i <= endInclusive; i++)
        {
            sb.Append("EXEC #").Append(i).Append(":c=1,e=").Append(i).Append(",r=1\r\n");
        }

        return sb.ToString();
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

    private static async Task WaitUntilAsync(Func<bool> condition, int timeoutMs, string message)
    {
        DateTime deadline = DateTime.UtcNow.AddMilliseconds(timeoutMs);
        while (!condition())
        {
            if (DateTime.UtcNow >= deadline)
            {
                throw new Exception(message);
            }

            await Task.Delay(5);
        }
    }

    private static T WaitOnDispatcher<T>(Task<T> task, int timeoutMs = 3000)
    {
        PumpUntil(() => task.IsCompleted, timeoutMs, "Timed out waiting for task on WPF dispatcher.");
        return task.GetAwaiter().GetResult();
    }

    private static void PumpUntil(Func<bool> condition, int timeoutMs, string message)
    {
        DateTime deadline = DateTime.UtcNow.AddMilliseconds(timeoutMs);
        while (!condition())
        {
            if (DateTime.UtcNow >= deadline)
            {
                throw new Exception(message);
            }

            WpfStaHost.PumpDispatcher();
            if (!condition())
            {
                Thread.Sleep(5);
            }
        }
    }

    private static T? FindVisualChild<T>(DependencyObject root) where T : DependencyObject
    {
        int count = VisualTreeHelper.GetChildrenCount(root);
        for (int i = 0; i < count; i++)
        {
            DependencyObject child = VisualTreeHelper.GetChild(root, i);
            if (child is T match)
            {
                return match;
            }

            T? nested = FindVisualChild<T>(child);
            if (nested is not null)
            {
                return nested;
            }
        }

        return null;
    }

    private static string CreateTempDirectory()
    {
        string path = Path.Combine(Path.GetTempPath(), "aot-issue13-" + Guid.NewGuid().ToString("N"));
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

    private sealed class AsyncManualResetGate
    {
        private readonly object _gate = new();
        private readonly Queue<TaskCompletionSource<bool>> _waiters = new();
        private int _permits;

        public Task WaitNextAsync(CancellationToken cancellationToken)
        {
            if (cancellationToken.IsCancellationRequested)
            {
                return Task.FromCanceled(cancellationToken);
            }

            TaskCompletionSource<bool> tcs;
            lock (_gate)
            {
                if (_permits > 0)
                {
                    _permits--;
                    return Task.CompletedTask;
                }

                tcs = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
                _waiters.Enqueue(tcs);
            }

            if (cancellationToken.CanBeCanceled)
            {
                cancellationToken.Register(
                    static state => ((TaskCompletionSource<bool>)state!).TrySetCanceled(),
                    tcs);
            }

            return tcs.Task;
        }

        public void ReleaseOne()
        {
            TaskCompletionSource<bool>? waiter = null;
            lock (_gate)
            {
                while (_waiters.Count > 0)
                {
                    TaskCompletionSource<bool> candidate = _waiters.Dequeue();
                    if (!candidate.Task.IsCompleted)
                    {
                        waiter = candidate;
                        break;
                    }
                }

                if (waiter is null)
                {
                    _permits++;
                }
            }

            waiter?.TrySetResult(true);
        }
    }
}

using System;
using OracleTracer.Tests.Suites.Core;
using OracleTracer.Tests.Suites.Desktop;
using OracleTracer.Tests.Suites.Oracle;
using OracleTracer.Tests.Support;

namespace OracleTracer.Tests;

internal static class Program
{
    [STAThread]
    private static int Main()
    {
        var runner = new TestRunner();

        runner.Add("Trace parser binds attach values with type and raw records to individual EXEC", OracleTracer.Tests.Suites.TraceEngine.TraceParserBindSuite.TestAssociatesBindValuesWithIndividualExecsAndPreservesSqlAndRaw);
        runner.Add("Trace parser binds distinguish null, missing, empty and truncated values", OracleTracer.Tests.Suites.TraceEngine.TraceParserBindSuite.TestDistinguishesNullMissingEmptyAndTruncatedBinds);
        runner.Add("Trace parser binds clear after execution and reset on reparse and close", OracleTracer.Tests.Suites.TraceEngine.TraceParserBindSuite.TestConsumesAndClearsBindsOnRepeatedExecutionsAndReuse);
        runner.Add("Trace parser binds associate interleaved cursors without mixing values", OracleTracer.Tests.Suites.TraceEngine.TraceParserBindSuite.TestAssociatesInterleavedCursorBinds);
        runner.Add("Trace parser binds support names, alternate syntax, chunks and EOF", OracleTracer.Tests.Suites.TraceEngine.TraceParserBindSuite.TestBindsSupportNamesAlternateSyntaxAndStreamingChunksAndEof);
        runner.Add("Trace parser binds handle 11g separate metadata, quoted NULL and reuse without leakage", OracleTracer.Tests.Suites.TraceEngine.TraceParserBindSuite.TestOracle11gSeparateMetadataLinesAndQuotedNullAndNoReuseLeakage);
        runner.Add("Trace parser keeps multiline SQL keywords until END OF STMT", OracleTracer.Tests.Suites.TraceEngine.TraceParserSyntaxRegressionSuite.TestMultilineSqlKeywordsStaySqlUntilEndOfStmt);
        runner.Add("Trace parser requires valid record syntax and keeps real XCTEND", OracleTracer.Tests.Suites.TraceEngine.TraceParserSyntaxRegressionSuite.TestRequiresValidTraceRecordSyntaxAndKeepsRealXctend);
        runner.Add("Trace parser ignores fake fields inside quoted values", OracleTracer.Tests.Suites.TraceEngine.TraceParserSyntaxRegressionSuite.TestQuotedFieldsDoNotLeakFakeWaitMetricsOrSqlId);
        runner.Add("Trace parser releases cursor state after CLOSE without affecting other cursors", OracleTracer.Tests.Suites.TraceEngine.TraceParserStateAndStreamingRegressionSuite.TestCloseReleasesCursorStateWithoutAffectingOtherCursors);
        runner.Add("Trace parser releases cursor state when CLOSE interrupts truncated parse", OracleTracer.Tests.Suites.TraceEngine.TraceParserStateAndStreamingRegressionSuite.TestCloseAfterTruncatedParseReleasesCursorState);
        runner.Add("Trace parser does not retain streaming event history by default and supports opt-in", OracleTracer.Tests.Suites.TraceEngine.TraceParserStateAndStreamingRegressionSuite.TestStreamingDoesNotRetainEventHistoryByDefaultAndSupportsOptIn);
        runner.Add("Trace parser recognizes records and retains raw text, SQL ID and order", OracleTracer.Tests.Suites.TraceEngine.TraceParserRecordsSuite.TestRecognizesRecordsAndRetainsRawTextSqlIdAndOrder);
        runner.Add("Trace parser parses metrics and distinguishes unavailable from zero", OracleTracer.Tests.Suites.TraceEngine.TraceParserRecordsSuite.TestParsesMetricsAndDistinguishesUnavailableFromZero);
        runner.Add("Trace parser associates interleaved cursors", OracleTracer.Tests.Suites.TraceEngine.TraceParserCursorSuite.TestAssociatesInterleavedCursors);
        runner.Add("Trace parser clears stale SQL on cursor reuse", OracleTracer.Tests.Suites.TraceEngine.TraceParserCursorSuite.TestClearsStaleSqlOnCursorReuse);
        runner.Add("Trace parser keeps repeated executions distinct", OracleTracer.Tests.Suites.TraceEngine.TraceParserCursorSuite.TestKeepsRepeatedExecutionsDistinct);
        runner.Add("Trace parser handles arbitrary chunks including split CRLF", OracleTracer.Tests.Suites.TraceEngine.TraceParserStreamingSuite.TestArbitraryChunksMatchWholeInputIncludingSplitCrlf);
        runner.Add("Trace parser flushes truncated records at EOF", OracleTracer.Tests.Suites.TraceEngine.TraceParserStreamingSuite.TestExplicitEofFlushEmitsTruncatedRecords);
        runner.Add("Trace parser handles unknown lines", OracleTracer.Tests.Suites.TraceEngine.TraceParserStreamingSuite.TestUnknownLinesAreIgnoredAndOptionallyRetained);
        runner.Add("Service name descriptor", DataSourceDescriptorSuite.TestServiceNameDescriptor);
        runner.Add("SID descriptor", DataSourceDescriptorSuite.TestSidDescriptor);
        runner.Add("Injection inputs are rejected", InputValidationSuite.TestInjectionInputsRejected);
        runner.Add("Port range is validated", InputValidationSuite.TestPortValidation);
        runner.Add("Settings text omits password", SettingsSafetySuite.TestSettingsTextOmitsPassword);
        runner.Add("Password stays data in the connection string", ConnectionStringSafetySuite.TestPasswordStaysData);
        runner.Add("Oracle error numbers map to safe text", ErrorMappingSuite.TestOracleErrorMapping);
        runner.Add("Unexpected errors do not echo their message", ErrorMappingSuite.TestUnexpectedErrorIsSafe);
        runner.Add("Connect dialog creates and validates on STA", ConnectDialogStaSuite.TestConnectDialogCreationAndValidation);
        runner.AddAsync("Connect success exposes identity and disconnect disposes", ConnectionLifecycleSuite.TestConnectSuccess);
        runner.AddAsync("Connection failure stays safe", ConnectionLifecycleSuite.TestConnectionFailure);
        runner.AddAsync("Cancel during pending open disposes late connection", ConnectionLifecycleSuite.TestCancelDuringPendingOpen);
        runner.AddAsync("Timeout during pending open disposes late connection", ConnectionLifecycleSuite.TestTimeoutDuringPendingOpen);
        runner.AddAsync("Disconnect during pending open cancels and disposes late connection", ConnectionLifecycleSuite.TestDisconnectDuringPendingOpen);
        runner.AddAsync("Concurrent connect reports busy", ConnectionLifecycleSuite.TestConcurrentConnect);
        runner.AddAsync("Dispose while connected releases the connection", ConnectionLifecycleSuite.TestDisposeWhileConnected);
        runner.AddAsync("Synchronous blocking open times out without blocking caller", ConnectionLifecycleSuite.TestSynchronousBlockingOpenTimesOut);
        runner.AddAsync("Cancel during synchronous blocking open disposes late connection", ConnectionLifecycleSuite.TestCancelDuringSynchronousBlockingOpen);
        runner.AddAsync("Pre-canceled token cancels without timeout", ConnectionLifecycleSuite.TestPreCanceledToken);
        runner.AddAsync("Dispose does not synchronously close database connection", ConnectionLifecycleSuite.TestDisposeDoesNotBlockOnSynchronousClose);
        runner.AddAsync("Connect is rejected while disconnecting", ConnectionLifecycleSuite.TestConnectRejectedWhileDisconnecting);
        runner.Add("Session query error codes map to safe text", SessionQuerySuite.TestSessionQueryErrorMapping);
        runner.AddAsync("Session refresh returns normalized rows including missing process data", SessionQuerySuite.TestSessionRefreshSuccessAndMissingProcessData);
        runner.AddAsync("Session refresh failure stays safe", SessionQuerySuite.TestSessionRefreshFailureIsSafe);
        runner.AddAsync("Overlapping session refresh reports busy", SessionQuerySuite.TestOverlappingSessionRefreshReportsBusy);
        runner.AddAsync("Synchronous blocking session query times out without blocking caller", SessionQuerySuite.TestSynchronousBlockingSessionQueryTimesOutWithoutBlocking);
        runner.AddAsync("Disconnect during blocking session query defers disposal", SessionQuerySuite.TestDisconnectDuringBlockingSessionQueryDefersDispose);
        runner.AddAsync("Stale session refresh after reconnect is rejected", SessionQuerySuite.TestStaleRefreshAfterReconnectIsRejected);
        runner.AddAsync("Dispose during blocking session query does not block or race", SessionQuerySuite.TestDisposeDuringBlockingSessionQueryDoesNotBlockOrRace);
        runner.AddAsync("Pre-canceled session refresh cancels without querying", SessionQuerySuite.TestPreCanceledSessionRefreshCancelsWithoutQuery);
        runner.AddAsync("Session refresh while disconnected returns not connected", SessionQuerySuite.TestSessionRefreshWhenDisconnectedReturnsNotConnected);
        runner.Add("Blocking session cancellation callback does not block disconnect or race dispose", SessionQuerySuite.TestBlockingCancellationCallbackDoesNotBlockDisconnectOrRaceDispose);
        runner.Add("Blocking session cancellation callback does not block cancel or race subsequent query", SessionQuerySuite.TestBlockingCancellationCallbackDoesNotBlockCancelOrRaceSubsequentQuery);
        runner.Add("Blocking session cancellation callback does not block dispose", SessionQuerySuite.TestBlockingCancellationCallbackDoesNotBlockDispose);
        runner.Add("Sessions view model preserves missing process data and display fields", SessionsViewModelSuite.TestMissingProcessDataAndDisplayFields);
        runner.Add("Sessions view model filters and counts sessions", SessionsViewModelSuite.TestSearchAndStatusFiltersAndCounts);
        runner.Add("Sessions view model handles empty results and safe errors", SessionsViewModelSuite.TestEmptyResultsAndErrorStates);
        runner.Add("Sessions view model restores selection and clears on SID reuse or instance mismatch", SessionsViewModelSuite.TestSelectionRestoreAndSidReuseAndInstanceMismatch);
        runner.Add("Sessions view model uses latest selection changed during refresh", SessionsViewModelSuite.TestSelectionChangeDuringRefreshUsesLatestSelection);
        runner.Add("Sessions view model ignores stale refresh after disconnect and reconnect", SessionsViewModelSuite.TestStaleRefreshAfterDisconnectAndReconnectIsIgnored);
        runner.Add("Offline trace file selection stays preserved during session refresh flow", SessionsViewModelSuite.TestOfflineTraceFileSelectionPreservedDuringSessionsFlow);
        runner.Add("Sessions grid columns and toolbar refresh bind on STA", SessionsViewModelSuite.TestSessionGridColumnsAndToolbarRefreshOnSta);
        runner.Add("Trace path resolver verifies server mode and missing process data", OracleTracer.Tests.Suites.TraceEngine.TracePathResolutionSuite.TestServerModeVerificationAndMissingProcessData);
        runner.Add("Trace path resolver enforces explicit direct access and rejects untrusted UNC", OracleTracer.Tests.Suites.TraceEngine.TracePathResolutionSuite.TestDirectLocalAccessAndUntrustedUncRejection);
        runner.Add("Trace path resolver maps Linux, Windows, and explicit UNC paths with case rules", OracleTracer.Tests.Suites.TraceEngine.TracePathResolutionSuite.TestLinuxWindowsAndUncMappingsAndCaseSensitivity);
        runner.Add("Trace path resolver validates boundaries, traversal, similar folders, and invalid inputs", OracleTracer.Tests.Suites.TraceEngine.TracePathResolutionSuite.TestBoundariesTraversalSimilarFoldersAndInvalidInputs);
        runner.Add("Trace path resolver rejects ambiguous mappings and uses unique longest prefix", OracleTracer.Tests.Suites.TraceEngine.TracePathResolutionSuite.TestAmbiguousMappingsAndLongestPrefixNoFallback);
        runner.Add("Trace path resolver maps permission, missing, and not-yet-created probe states safely", OracleTracer.Tests.Suites.TraceEngine.TracePathResolutionSuite.TestProbePermissionMissingAndNotYetCreatedOutcomes);
        runner.AddAsync("Trace path resolver cancels slow probe without blocking", OracleTracer.Tests.Suites.TraceEngine.TracePathResolutionSuite.TestResolveAsyncCancelsWithoutBlockingOnSlowProbe);
        runner.Add("Session trace path view model ignores stale selections and supports retry", OracleTracer.Tests.Suites.Desktop.SessionTracePathViewModelSuite.TestStaleSelectionDisconnectAndRetryWithoutBlocking);
        runner.Add("Manual Open .trc stays preserved during session trace path resolution", OracleTracer.Tests.Suites.Desktop.SessionTracePathViewModelSuite.TestManualOpenTrcPreservedWithSessionTraceResolution);
        runner.Add("Trace path mapping dialog view model validates mappings and pending entries", OracleTracer.Tests.Suites.Desktop.SessionTracePathViewModelSuite.TestMappingDialogViewModelValidation);
        runner.Add("Sessions trace path strip and mapping dialog bind and validate on STA", OracleTracer.Tests.Suites.Desktop.SessionTracePathViewModelSuite.TestSessionsTracePathStripAndMappingDialogOnSta);
        runner.AddAsync("Incremental trace reader records baseline offset, reads only appended data and releases handles", OracleTracer.Tests.Suites.TraceEngine.IncrementalTraceReaderFileSuite.TestBaselineOffsetReadsOnlyAppendedDataAndReleasesHandles);
        runner.AddAsync("Incremental trace reader handles initially absent file, delayed split writes and UTF-8 BOM", OracleTracer.Tests.Suites.TraceEngine.IncrementalTraceReaderFileSuite.TestInitiallyAbsentFileHandlesDelayedSplitWritesAndUtf8Bom);
        runner.AddAsync("Incremental trace reader matches whole parse with concurrent FileShare.Read writer", OracleTracer.Tests.Suites.TraceEngine.IncrementalTraceReaderFileSuite.TestConcurrentWriterWithStrictReadSharingMatchesWholeParse);
        runner.AddAsync("Incremental trace reader detects truncation and in-place overwrite without mixing files", OracleTracer.Tests.Suites.TraceEngine.IncrementalTraceReaderFileSuite.TestRealFileTruncationAndInPlaceOverwriteAreDetected);
        runner.AddAsync("Incremental trace reader detects replacement, deletion and never-created drain cleanly", OracleTracer.Tests.Suites.TraceEngine.IncrementalTraceReaderFileSuite.TestRealFileReplacementDeletionAndNeverCreatedDrain);
        runner.AddAsync("Incremental trace reader decodes split multibyte UTF-8 and flushes incomplete EOF sequence", OracleTracer.Tests.Suites.TraceEngine.IncrementalTraceReaderFailureSuite.TestSplitMultibyteUtf8AndIncompleteSequenceAtEof);
        runner.AddAsync("Incremental trace reader recovers from transient network and sharing errors without duplication", OracleTracer.Tests.Suites.TraceEngine.IncrementalTraceReaderFailureSuite.TestTransientNetworkAndSharingErrorsRecoverWithoutDuplicationOrLoss);
        runner.AddAsync("Incremental trace reader preserves committed data on mid-read errors and validates paths safely", OracleTracer.Tests.Suites.TraceEngine.IncrementalTraceReaderFailureSuite.TestMidReadErrorsSafeMessagesAndInvalidPaths);
        runner.AddAsync("Incremental trace reader cancels slow operations responsively and releases handles deterministically", OracleTracer.Tests.Suites.TraceEngine.IncrementalTraceReaderFailureSuite.TestResponsiveCancellationAndDeterministicHandleReleaseOnSlowFake);
        runner.AddAsync("Incremental trace reader detects identity mismatch, directory replacement and invalid options", OracleTracer.Tests.Suites.TraceEngine.IncrementalTraceReaderFailureSuite.TestIdentityMismatchDirectoryReplacementAndOptionsValidation);
        runner.AddAsync("Offline trace loader reads from start incrementally with BOM and split UTF-8", OfflineTraceFileSuite.TestLoaderReadsFromStartIncrementallyWithBomAndSplitUtf8);
        runner.AddAsync("Offline trace loader reads concurrently with shared writer", OfflineTraceFileSuite.TestLoaderReadsConcurrentlyWithSharedWriter);
        runner.AddAsync("Offline trace loader cancels slow fake and disposes handles deterministically", OfflineTraceFileSuite.TestLoaderCancelsSlowFakeAndDisposesHandlesDeterministically);
        runner.Add("Offline trace view model preserves order, missing vs zero and bind details", OfflineTraceFileSuite.TestViewModelOrderMissingVsZeroAndBindDetails);
        runner.Add("Offline trace view model filters, searches and clears filtered selection", OfflineTraceFileSuite.TestViewModelFilteringSearchAndSelectionClearing);
        runner.Add("Offline trace view model switching files during load ignores stale results", OfflineTraceFileSuite.TestViewModelSwitchFilesDuringLoadIgnoresStaleResults);
        runner.Add("Offline trace view model cancel and dispose prevent stale callbacks", OfflineTraceFileSuite.TestViewModelCancelAndDisposePreventStaleCallbacks);
        runner.Add("Offline trace view model handles empty, invalid and inaccessible states safely", OfflineTraceFileSuite.TestViewModelEmptyInvalidAndInaccessibleStatesSafely);
        runner.Add("Offline trace open works without login and preserves sessions and paths", OfflineTraceFileSuite.TestOfflineOpenWorksWithoutLoginAndPreservesSessionsAndPaths);
        runner.Add("Offline trace views bind and copy selected text on STA", OfflineTraceFileSuite.TestOfflineTraceViewsBindAndSelectTextOnSta);

        return runner.RunAll();
    }
}

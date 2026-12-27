using System;
using System.Diagnostics;
using System.Threading;
using System.Threading.Tasks;
using OracleTracer.Paths;
using OracleTracer.Sessions;
using OracleTracer.Tests.Support;
using OracleTracer.Tests.TestDoubles.Paths;

namespace OracleTracer.Tests.Suites.TraceEngine;

internal static class TracePathResolutionSuite
{
    public static void TestServerModeVerificationAndMissingProcessData()
    {
        var probe = new FakeTraceFileProbe();
        var resolver = new TracePathResolver(probe);
        var policy = TracePathAccessPolicy.ForPathMapping(
            new[] { TracePathMapping.Create("/u01/oracle/trace", @"Z:\trace") });

        TracePathResolutionResult noSession = resolver.Resolve(null, policy);
        TestAssert.Equal(TracePathResolutionStatus.NoSessionSelected, noSession.Status);
        TestAssert.True(!noSession.CanRetry, "No session should not be retryable.");

        // 9-arg OracleSessionInfo defaults Server to Unknown and must never probe.
        var unknownLegacy = new OracleSessionInfo(1, 10, "APP", "ws", "app.exe", "ACTIVE", null, "ENABLED", "/u01/oracle/trace/a.trc");
        TracePathResolutionResult unknownResult = resolver.Resolve(unknownLegacy, policy);
        TestAssert.Equal(TracePathResolutionStatus.ServerModeUnknown, unknownResult.Status);
        TestAssert.Equal(TraceServerMode.Unknown, unknownResult.ServerMode);
        TestAssert.Equal("/u01/oracle/trace/a.trc", unknownResult.OriginalPath);
        TestAssert.True(unknownResult.ResolvedPath is null, "Unknown server mode must not produce a resolved path.");
        TestAssert.True(!unknownResult.CanRetry, "Unknown server mode should not be retryable.");

        string[] nonDedicatedModes = { "SHARED", "POOLED", "PSEUDO", "NONE" };
        foreach (string mode in nonDedicatedModes)
        {
            var session = new OracleSessionInfo(2, 20, "APP", "ws", "app.exe", "ACTIVE", null, "ENABLED", "/u01/oracle/trace/s000.trc", mode);
            TracePathResolutionResult result = resolver.Resolve(session, policy);
            TestAssert.Equal(TracePathResolutionStatus.NonDedicatedSession, result.Status);
            TestAssert.Equal("/u01/oracle/trace/s000.trc", result.OriginalPath);
            TestAssert.True(result.ResolvedPath is null, "Non-dedicated session must not resolve a path.");
        }

        var missingTraceFile = new OracleSessionInfo(3, 30, "APP", "ws", "app.exe", "ACTIVE", null, "DISABLED", null, "DEDICATED");
        TracePathResolutionResult missingResult = resolver.Resolve(missingTraceFile, policy);
        TestAssert.Equal(TracePathResolutionStatus.MissingProcessTracePath, missingResult.Status);
        TestAssert.Equal(TraceServerMode.Dedicated, missingResult.ServerMode);
        TestAssert.Equal(string.Empty, missingResult.OriginalPath);

        TestAssert.Equal(0, probe.CallCount);
    }

    public static void TestDirectLocalAccessAndUntrustedUncRejection()
    {
        var probe = new FakeTraceFileProbe((path, _) => TraceFileProbeResult.Accessible(2048));
        var resolver = new TracePathResolver(probe);

        var windowsSession = new OracleSessionInfo(
            10, 100, "APP", "ws", "app.exe", "ACTIVE", null, "ENABLED",
            @"C:/oracle/diag/trace\orcl_ora_10.trc",
            "DEDICATED");

        // Unselected by default: never probes.
        TracePathResolutionResult disabledResult = resolver.Resolve(windowsSession, TracePathAccessPolicy.Disabled);
        TestAssert.Equal(TracePathResolutionStatus.NotConfigured, disabledResult.Status);
        TestAssert.Equal(@"C:/oracle/diag/trace\orcl_ora_10.trc", disabledResult.OriginalPath);
        TestAssert.Equal(0, probe.CallCount);

        // Explicit local access normalizes mixed separators on local Windows paths.
        var directPolicy = TracePathAccessPolicy.ForLocalAccess();
        TracePathResolutionResult directResult = resolver.Resolve(windowsSession, directPolicy);
        TestAssert.Equal(TracePathResolutionStatus.Resolved, directResult.Status);
        TestAssert.True(directResult.UsedDirectAccess, "Direct access flag should be set.");
        TestAssert.Equal(@"C:/oracle/diag/trace\orcl_ora_10.trc", directResult.OriginalPath);
        TestAssert.Equal(@"C:\oracle\diag\trace\orcl_ora_10.trc", directResult.ResolvedPath);
        TestAssert.Equal(2048L, directResult.FileSizeBytes);
        TestAssert.Equal(1, probe.CallCount);

        // Path mapping mode with no mappings never probes or falls back to local access.
        TracePathResolutionResult emptyMappingWin = resolver.Resolve(
            windowsSession,
            TracePathAccessPolicy.ForPathMapping(null));
        TestAssert.Equal(TracePathResolutionStatus.MappingRequired, emptyMappingWin.Status);
        TestAssert.Equal(1, probe.CallCount);

        // Linux path in local access mode requires mapping and must never probe.
        var linuxSession = new OracleSessionInfo(
            11, 101, "APP", "ws", "app.exe", "ACTIVE", null, "ENABLED",
            "/u01/oracle/diag/trace/orcl_ora_11.trc",
            "DEDICATED");
        TracePathResolutionResult linuxResult = resolver.Resolve(linuxSession, directPolicy);
        TestAssert.Equal(TracePathResolutionStatus.MappingRequired, linuxResult.Status);
        TestAssert.Equal(1, probe.CallCount);

        // Untrusted UNC paths (backslash or forward-slash) must never be probed automatically even in local access mode.
        var uncSession = new OracleSessionInfo(
            12, 102, "APP", "ws", "app.exe", "ACTIVE", null, "ENABLED",
            @"\\untrusted.example.test\diag\trace\orcl_ora_12.trc",
            "DEDICATED");
        TracePathResolutionResult uncResult = resolver.Resolve(uncSession, directPolicy);
        TestAssert.Equal(TracePathResolutionStatus.UntrustedUncRejected, uncResult.Status);
        TestAssert.Equal(@"\\untrusted.example.test\diag\trace\orcl_ora_12.trc", uncResult.OriginalPath);

        var forwardUncSession = new OracleSessionInfo(
            13, 103, "APP", "ws", "app.exe", "ACTIVE", null, "ENABLED",
            "//untrusted.example.test/diag/trace/orcl_ora_13.trc",
            "DEDICATED");
        TracePathResolutionResult forwardUncResult = resolver.Resolve(forwardUncSession, directPolicy);
        TestAssert.Equal(TracePathResolutionStatus.UntrustedUncRejected, forwardUncResult.Status);

        // Administrative shares are always rejected without probing.
        var adminShareSession = new OracleSessionInfo(
            14, 104, "APP", "ws", "app.exe", "ACTIVE", null, "ENABLED",
            @"\\server.example.test\C$\oracle\diag\ora_14.trc",
            "DEDICATED");
        TracePathResolutionResult adminShareResult = resolver.Resolve(adminShareSession, directPolicy);
        TestAssert.Equal(TracePathResolutionStatus.InvalidSourcePath, adminShareResult.Status);

        TestAssert.Equal(1, probe.CallCount);
    }

    public static void TestLinuxWindowsAndUncMappingsAndCaseSensitivity()
    {
        var probe = new FakeTraceFileProbe((_, _) => TraceFileProbeResult.Accessible(1024));
        var resolver = new TracePathResolver(probe);

        var policy = new TracePathAccessPolicy(
            allowDirectLocalAccess: false,
            new[]
            {
                TracePathMapping.Create("/u01/oracle/diag/trace", @"Z:\oracle\trace"),
                TracePathMapping.Create("/u02/oracle/diag/trace/", @"\\fileserver.example.test\diag\orcl"),
                TracePathMapping.Create(@"D:\app\oracle\diag\trace", @"C:\local_traces\win"),
                TracePathMapping.Create(@"\\trusted.example.test\oracle_diag", @"\\fileserver.example.test\mirror")
            });

        // Linux -> local
        var linuxLocal = new OracleSessionInfo(1, 1, "U", "ws", "p", "ACTIVE", null, "ENABLED", "/u01/oracle/diag/trace/sub/ora_1.trc", "DEDICATED");
        TracePathResolutionResult r1 = resolver.Resolve(linuxLocal, policy);
        TestAssert.Equal(TracePathResolutionStatus.Resolved, r1.Status);
        TestAssert.True(!r1.UsedDirectAccess, "Mapped result must not mark direct access.");
        TestAssert.Equal(@"Z:\oracle\trace\sub\ora_1.trc", r1.ResolvedPath);
        TestAssert.Equal("/u01/oracle/diag/trace/sub/ora_1.trc", r1.OriginalPath);

        // Linux -> explicit user-configured UNC
        var linuxUnc = new OracleSessionInfo(2, 2, "U", "ws", "p", "ACTIVE", null, "ENABLED", "/u02/oracle/diag/trace/ora_2.trc", "DEDICATED");
        TracePathResolutionResult r2 = resolver.Resolve(linuxUnc, policy);
        TestAssert.Equal(TracePathResolutionStatus.Resolved, r2.Status);
        TestAssert.Equal(@"\\fileserver.example.test\diag\orcl\ora_2.trc", r2.ResolvedPath);

        // Linux matching is case-sensitive.
        var linuxWrongCase = new OracleSessionInfo(3, 3, "U", "ws", "p", "ACTIVE", null, "ENABLED", "/u01/oracle/Diag/trace/ora_3.trc", "DEDICATED");
        TracePathResolutionResult r3 = resolver.Resolve(linuxWrongCase, policy);
        TestAssert.Equal(TracePathResolutionStatus.MappingRequired, r3.Status);

        // Windows source matching is case-insensitive and normalizes mixed separators.
        var winMixed = new OracleSessionInfo(4, 4, "U", "ws", "p", "ACTIVE", null, "ENABLED", @"d:/app/ORACLE/diag\trace/ora_4.trc", "DEDICATED");
        TracePathResolutionResult r4 = resolver.Resolve(winMixed, policy);
        TestAssert.Equal(TracePathResolutionStatus.Resolved, r4.Status);
        TestAssert.Equal(@"C:\local_traces\win\ora_4.trc", r4.ResolvedPath);

        // Explicit UNC source mapping matches case-insensitively across forward/back slashes.
        var trustedUnc = new OracleSessionInfo(5, 5, "U", "ws", "p", "ACTIVE", null, "ENABLED", "//TRUSTED.EXAMPLE.TEST/ORACLE_DIAG/ora_5.trc", "DEDICATED");
        TracePathResolutionResult r5 = resolver.Resolve(trustedUnc, policy);
        TestAssert.Equal(TracePathResolutionStatus.Resolved, r5.Status);
        TestAssert.Equal(@"\\fileserver.example.test\mirror\ora_5.trc", r5.ResolvedPath);

        // Linux source path with mixed separator normalizes safely inside target boundary.
        var linuxMixed = new OracleSessionInfo(6, 6, "U", "ws", "p", "ACTIVE", null, "ENABLED", @"/u01/oracle/diag/trace\ora_6.trc", "DEDICATED");
        TracePathResolutionResult r6 = resolver.Resolve(linuxMixed, policy);
        TestAssert.Equal(TracePathResolutionStatus.Resolved, r6.Status);
        TestAssert.Equal(@"Z:\oracle\trace\ora_6.trc", r6.ResolvedPath);

        TestAssert.Equal(5, probe.CallCount);
    }

    public static void TestBoundariesTraversalSimilarFoldersAndInvalidInputs()
    {
        var probe = new FakeTraceFileProbe();
        var resolver = new TracePathResolver(probe);
        var policy = TracePathAccessPolicy.ForPathMapping(
            new[]
            {
                TracePathMapping.Create("/u01/oracle/trace", @"Z:\trace"),
                TracePathMapping.Create(@"C:\oracle\trace", @"Y:\trace")
            });

        // Mixing direct local access and mappings in one policy must be rejected.
        bool mixedRejected = false;
        try
        {
            _ = new TracePathAccessPolicy(true, new[] { TracePathMapping.Create("/u01/oracle/trace", @"Z:\trace") });
        }
        catch (ArgumentException)
        {
            mixedRejected = true;
        }

        TestAssert.True(mixedRejected, "Mixed local access and path mappings must be rejected.");

        // Similar folder names must NOT match prefix mappings.
        var similarLinux = new OracleSessionInfo(1, 1, "U", "ws", "p", "ACTIVE", null, "ENABLED", "/u01/oracle/trace2/ora_1.trc", "DEDICATED");
        TestAssert.Equal(TracePathResolutionStatus.MappingRequired, resolver.Resolve(similarLinux, policy).Status);

        var similarLinuxUnderscore = new OracleSessionInfo(2, 2, "U", "ws", "p", "ACTIVE", null, "ENABLED", "/u01/oracle/trace_old/ora_2.trc", "DEDICATED");
        TestAssert.Equal(TracePathResolutionStatus.MappingRequired, resolver.Resolve(similarLinuxUnderscore, policy).Status);

        // Directory equals mapping root (no filename segment) must NOT match or probe.
        var dirOnly = new OracleSessionInfo(3, 3, "U", "ws", "p", "ACTIVE", null, "ENABLED", "/u01/oracle/trace", "DEDICATED");
        TestAssert.Equal(TracePathResolutionStatus.MappingRequired, resolver.Resolve(dirOnly, policy).Status);

        // Similar Windows folder must NOT match mapping C:\oracle\trace and must NOT fall back to local access in PathMapping mode.
        var similarWin = new OracleSessionInfo(4, 4, "U", "ws", "p", "ACTIVE", null, "ENABLED", @"C:\oracle\trace_backup\ora_4.trc", "DEDICATED");
        TracePathResolutionResult similarWinMapped = resolver.Resolve(similarWin, policy);
        TestAssert.Equal(TracePathResolutionStatus.MappingRequired, similarWinMapped.Status);
        TestAssert.True(
            !similarWinMapped.UsedDirectAccess && similarWinMapped.ResolvedPath is null,
            "PathMapping mode must never fall back to direct local access.");
        TestAssert.Equal(0, probe.CallCount);

        // In LocalAccess mode, local Windows paths resolve directly without using mappings.
        var mappedWin = new OracleSessionInfo(5, 5, "U", "ws", "p", "ACTIVE", null, "ENABLED", @"C:\oracle\trace\ora_5.trc", "DEDICATED");
        TracePathResolutionResult localAccessPolicyIgnore = resolver.Resolve(
            mappedWin,
            new TracePathAccessPolicy(TracePathAccessMode.LocalAccess, policy.Mappings));
        TestAssert.Equal(TracePathResolutionStatus.Resolved, localAccessPolicyIgnore.Status);
        TestAssert.True(localAccessPolicyIgnore.UsedDirectAccess, "LocalAccess mode must resolve directly.");
        TestAssert.Equal(@"C:\oracle\trace\ora_5.trc", localAccessPolicyIgnore.ResolvedPath);

        string[] invalidSourcePaths =
        {
            "/u01/oracle/trace/../secret/ora.trc",
            @"/u01/oracle/trace\..\secret\ora.trc",
            "/u01/oracle/trace/./ora.trc",
            @"C:\oracle\trace/../secret/ora.trc",
            @"C:\oracle\trace\ora.trc:stream",
            "/u01/oracle/trace/ora:bad.trc",
            @"\\?\C:\oracle\trace\ora.trc",
            @"\\.\pipe\oracle",
            @"\??\C:\oracle\trace\ora.trc",
            @"\/server/share/ora.trc",
            @"/\server/share/ora.trc",
            @"\u01\oracle\trace\ora.trc",
            "///server/share/ora.trc",
            @"C:ora.trc",
            "ora_1234.trc",
            "/u01/oracle/trace/",
            @"C:\oracle\trace\",
            @"C:\oracle\trace\NUL.trc",
            "/u01/oracle/trace/CON",
            @"C:\oracle\trace\COM1.trc",
            @"C:\oracle\trace\ora.trc.",
            @"C:\oracle\trace\sub \ora.trc",
            @"C:\oracle\trace\ora*.trc",
            @"C:\oracle\trace\ora?.trc",
            "/u01/oracle/trace/bad\nname.trc"
        };

        foreach (string badPath in invalidSourcePaths)
        {
            var session = new OracleSessionInfo(9, 9, "U", "ws", "p", "ACTIVE", null, "ENABLED", badPath, "DEDICATED");
            TracePathResolutionResult result = resolver.Resolve(session, policy);
            TestAssert.Equal(TracePathResolutionStatus.InvalidSourcePath, result.Status);
            TestAssert.Equal(badPath.Trim(), result.OriginalPath);
        }

        // Only similarWin should have been probed once.
        TestAssert.Equal(1, probe.CallCount);

        // Mapping configuration rejects Linux targets, relative targets, incomplete UNC, admin shares, traversal, and device prefixes.
        TestAssert.True(!TracePathMapping.TryCreate("/u01/trace", "/mnt/trace", out _, out _, out bool serverBad1) && !serverBad1, "Linux target must be rejected.");
        TestAssert.True(!TracePathMapping.TryCreate("/u01/trace", @"relative\trace", out _, out _, out _), "Relative target must be rejected.");
        TestAssert.True(!TracePathMapping.TryCreate("/u01/trace", @"\\fileserver", out _, out _, out _), "UNC target without share must be rejected.");
        TestAssert.True(!TracePathMapping.TryCreate("/u01/trace", @"\\fileserver\C$\traces", out _, out _, out _), "Drive admin share target must be rejected.");
        TestAssert.True(!TracePathMapping.TryCreate("/u01/trace", @"\\fileserver\ADMIN$\traces", out _, out _, out _), "ADMIN$ share target must be rejected.");
        TestAssert.True(!TracePathMapping.TryCreate("/u01/trace", @"\\fileserver\IPC$\traces", out _, out _, out _), "IPC$ share target must be rejected.");
        TestAssert.True(!TracePathMapping.TryCreate("/u01/trace", @"\\fileserver\PRINT$\traces", out _, out _, out _), "PRINT$ share target must be rejected.");
        TestAssert.True(!TracePathMapping.TryCreate(@"\\fileserver\c$\traces", @"Z:\trace", out _, out _, out _), "Admin share server directory must be rejected.");
        TestAssert.True(!TracePathMapping.TryCreate("/u01/trace/../other", @"Z:\trace", out _, out _, out bool serverBad2) && serverBad2, "Traversal in server directory must be rejected.");
        TestAssert.True(!TracePathMapping.TryCreate("/u01/trace", @"Z:\trace\..", out _, out _, out _), "Traversal in target directory must be rejected.");
        TestAssert.True(!TracePathMapping.TryCreate("/u01/trace", @"\\?\Z:\trace", out _, out _, out _), "Device prefix in target must be rejected.");
        TestAssert.True(!TracePathMapping.TryCreate("/u01/trace", @"Z:trace", out _, out _, out _), "Drive-relative target must be rejected.");

        // Root target Z:\ and UNC share root \\srv\share are supported safely.
        TracePathMapping rootLocal = TracePathMapping.Create("/u01/root", @"Z:\");
        TracePathMapping rootUnc = TracePathMapping.Create("/u02/root", @"\\fileserver.example.test\traces");
        var rootPolicy = new TracePathAccessPolicy(false, new[] { rootLocal, rootUnc });

        var rootLocalSession = new OracleSessionInfo(20, 1, "U", "ws", "p", "ACTIVE", null, "ENABLED", "/u01/root/ora_20.trc", "DEDICATED");
        TracePathResolutionResult rootLocalRes = resolver.Resolve(rootLocalSession, rootPolicy);
        TestAssert.Equal(TracePathResolutionStatus.Resolved, rootLocalRes.Status);
        TestAssert.Equal(@"Z:\ora_20.trc", rootLocalRes.ResolvedPath);

        var rootUncSession = new OracleSessionInfo(21, 1, "U", "ws", "p", "ACTIVE", null, "ENABLED", "/u02/root/ora_21.trc", "DEDICATED");
        TracePathResolutionResult rootUncRes = resolver.Resolve(rootUncSession, rootPolicy);
        TestAssert.Equal(TracePathResolutionStatus.Resolved, rootUncRes.Status);
        TestAssert.Equal(@"\\fileserver.example.test\traces\ora_21.trc", rootUncRes.ResolvedPath);
    }

    public static void TestAmbiguousMappingsAndLongestPrefixNoFallback()
    {
        var probe = new FakeTraceFileProbe((_, _) => TraceFileProbeResult.Missing());
        var resolver = new TracePathResolver(probe);

        // Conflicting normalized Windows mappings (case + slash differences) must be rejected without probing.
        var ambiguousWinPolicy = TracePathAccessPolicy.ForPathMapping(
            new[]
            {
                TracePathMapping.Create(@"C:\Diag\Trace", @"Z:\a"),
                TracePathMapping.Create("c:/diag/trace/", @"Z:\b")
            });
        var winSession = new OracleSessionInfo(1, 1, "U", "ws", "p", "ACTIVE", null, "ENABLED", @"C:\diag\trace\ora_1.trc", "DEDICATED");
        TestAssert.Equal(TracePathResolutionStatus.AmbiguousMapping, resolver.Resolve(winSession, ambiguousWinPolicy).Status);
        TestAssert.Equal(0, probe.CallCount);

        // Conflicting normalized Linux mappings must be rejected without probing.
        var ambiguousLinuxPolicy = new TracePathAccessPolicy(
            allowDirectLocalAccess: false,
            new[]
            {
                TracePathMapping.Create("/u01/diag/trace", @"Z:\a"),
                TracePathMapping.Create("/u01/diag/trace/", @"Z:\b")
            });
        var linuxSession = new OracleSessionInfo(2, 2, "U", "ws", "p", "ACTIVE", null, "ENABLED", "/u01/diag/trace/ora_2.trc", "DEDICATED");
        TestAssert.Equal(TracePathResolutionStatus.AmbiguousMapping, resolver.Resolve(linuxSession, ambiguousLinuxPolicy).Status);
        TestAssert.Equal(0, probe.CallCount);

        // Duplicate mappings pointing to the exact same normalized target are not ambiguous.
        var identicalTargetPolicy = new TracePathAccessPolicy(
            allowDirectLocalAccess: false,
            new[]
            {
                TracePathMapping.Create("/u01/diag/trace", @"Z:\same"),
                TracePathMapping.Create("/u01/diag/trace/", @"z:/SAME/")
            });
        TracePathResolutionResult identicalResult = resolver.Resolve(linuxSession, identicalTargetPolicy);
        TestAssert.Equal(TracePathResolutionStatus.Missing, identicalResult.Status);
        TestAssert.Equal(@"Z:\same\ora_2.trc", identicalResult.ResolvedPath);
        TestAssert.Equal(1, probe.CallCount);

        // Nested prefix selects unique longest match and does NOT fall back when missing.
        var nestedPolicy = new TracePathAccessPolicy(
            allowDirectLocalAccess: false,
            new[]
            {
                TracePathMapping.Create("/u01/diag", @"Z:\diag_root"),
                TracePathMapping.Create("/u01/diag/trace", @"Z:\diag_trace")
            });
        TracePathResolutionResult nestedResult = resolver.Resolve(linuxSession, nestedPolicy);
        TestAssert.Equal(TracePathResolutionStatus.Missing, nestedResult.Status);
        TestAssert.Equal(@"Z:\diag_trace\ora_2.trc", nestedResult.ResolvedPath);
        TestAssert.Equal(2, probe.CallCount);
    }

    public static void TestProbePermissionMissingAndNotYetCreatedOutcomes()
    {
        var probe = new FakeTraceFileProbe();
        var resolver = new TracePathResolver(probe);
        var policy = new TracePathAccessPolicy(
            false,
            new[] { TracePathMapping.Create("/u01/trace", @"Z:\trace") });
        var session = new OracleSessionInfo(5, 50, "U", "ws", "p", "ACTIVE", null, "ENABLED", "/u01/trace/ora_5.trc", "DEDICATED");

        probe.SetHandler((_, _) => TraceFileProbeResult.AccessDenied());
        TracePathResolutionResult denied = resolver.Resolve(session, policy);
        TestAssert.Equal(TracePathResolutionStatus.AccessDenied, denied.Status);
        TestAssert.True(denied.CanRetry, "Access denied should allow retry.");
        TestAssert.Equal(@"Z:\trace\ora_5.trc", denied.ResolvedPath);

        probe.SetHandler((_, _) => TraceFileProbeResult.NotYetCreated());
        TracePathResolutionResult notCreated = resolver.Resolve(session, policy);
        TestAssert.Equal(TracePathResolutionStatus.NotYetCreated, notCreated.Status);
        TestAssert.True(notCreated.CanRetry, "Not yet created should allow retry.");

        probe.SetHandler((_, _) => TraceFileProbeResult.Missing());
        TracePathResolutionResult missing = resolver.Resolve(session, policy);
        TestAssert.Equal(TracePathResolutionStatus.Missing, missing.Status);
        TestAssert.True(missing.CanRetry, "Missing should allow retry.");

        probe.SetHandler((_, _) => TraceFileProbeResult.NotAFile());
        TracePathResolutionResult notAFile = resolver.Resolve(session, policy);
        TestAssert.Equal(TracePathResolutionStatus.InvalidSourcePath, notAFile.Status);
        TestAssert.True(!notAFile.CanRetry, "Directory target should not report retryable.");

        probe.SetHandler((_, _) => throw new InvalidOperationException("password=S3cret!Value"));
        TracePathResolutionResult failed = resolver.Resolve(session, policy);
        TestAssert.Equal(TracePathResolutionStatus.Unavailable, failed.Status);
        TestAssert.True(failed.CanRetry, "Unavailable should allow retry.");
        TestAssert.True(failed.Message.IndexOf("S3cret", StringComparison.OrdinalIgnoreCase) < 0,
            "Probe error message must never leak raw exception text.");

        probe.SetHandler((_, _) => TraceFileProbeResult.Accessible(512));
        TracePathResolutionResult recovered = resolver.Resolve(session, policy);
        TestAssert.Equal(TracePathResolutionStatus.Resolved, recovered.Status);
        TestAssert.Equal(512L, recovered.FileSizeBytes);
        TestAssert.True(recovered.CanRetry, "Resolved result should remain retryable.");

        // Defense-in-depth: ReadOnlyTraceFileProbe rejects invalid paths without touching disk.
        var realProbe = new ReadOnlyTraceFileProbe();
        TraceFileProbeResult invalidDevice = realProbe.ProbeReadOnly(@"\\?\C:\synthetic\ora.trc", CancellationToken.None);
        TestAssert.Equal(TraceFileProbeStatus.InvalidPath, invalidDevice.Status);
        TraceFileProbeResult invalidTraversal = realProbe.ProbeReadOnly(@"C:\synthetic\..\ora.trc", CancellationToken.None);
        TestAssert.Equal(TraceFileProbeStatus.InvalidPath, invalidTraversal.Status);
    }

    public static async Task TestResolveAsyncCancelsWithoutBlockingOnSlowProbe()
    {
        using var started = new ManualResetEventSlim(false);
        using var release = new ManualResetEventSlim(false);
        var probe = new FakeTraceFileProbe((_, _) =>
        {
            started.Set();
            release.Wait(5000);
            return TraceFileProbeResult.Accessible(100);
        });
        var resolver = new TracePathResolver(probe);
        var policy = new TracePathAccessPolicy(
            false,
            new[] { TracePathMapping.Create("/u01/trace", @"\\slow.example.test\trace") });
        var session = new OracleSessionInfo(7, 70, "U", "ws", "p", "ACTIVE", null, "ENABLED", "/u01/trace/ora_7.trc", "DEDICATED");

        using var cts = new CancellationTokenSource();
        var stopwatch = Stopwatch.StartNew();
        Task<TracePathResolutionResult> task = resolver.ResolveAsync(session, policy, cts.Token);
        TestAssert.True(started.Wait(2000), "Probe should start on background thread.");

        cts.Cancel();
        TracePathResolutionResult result = await TestWait.WithTimeout(task, 2000);
        stopwatch.Stop();

        TestAssert.Equal(TracePathResolutionStatus.Canceled, result.Status);
        TestAssert.True(stopwatch.ElapsedMilliseconds < 1500, "Cancellation must not block on a slow probe.");
        release.Set();
    }
}

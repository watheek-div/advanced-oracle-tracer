using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using OracleTracer.Sessions;

namespace OracleTracer.Paths;

public sealed class TracePathResolver
{
    private readonly ITraceFileProbe _probe;

    public TracePathResolver(ITraceFileProbe? probe = null)
    {
        _probe = probe ?? new ReadOnlyTraceFileProbe();
    }

    public TracePathResolutionResult Resolve(
        OracleSessionInfo? session,
        TracePathAccessPolicy? policy,
        CancellationToken cancellationToken = default)
    {
        if (cancellationToken.IsCancellationRequested)
        {
            return TracePathResolutionResult.Canceled(
                TracePathValidator.ClassifyServerMode(session?.Server),
                session?.TraceFile ?? string.Empty,
                null,
                null,
                false);
        }

        ResolutionPlan plan = BuildPlan(session, policy);
        if (plan.TerminalResult is not null)
        {
            return plan.TerminalResult;
        }

        return ExecuteProbe(plan, cancellationToken);
    }

    public Task<TracePathResolutionResult> ResolveAsync(
        OracleSessionInfo? session,
        TracePathAccessPolicy? policy,
        CancellationToken cancellationToken = default)
    {
        if (cancellationToken.IsCancellationRequested)
        {
            return Task.FromResult(TracePathResolutionResult.Canceled(
                TracePathValidator.ClassifyServerMode(session?.Server),
                session?.TraceFile ?? string.Empty,
                null,
                null,
                false));
        }

        ResolutionPlan plan = BuildPlan(session, policy);
        if (plan.TerminalResult is not null)
        {
            return Task.FromResult(plan.TerminalResult);
        }

        Task<TracePathResolutionResult> probeTask = Task.Factory.StartNew(
            () => ExecuteProbe(plan, cancellationToken),
            CancellationToken.None,
            TaskCreationOptions.LongRunning,
            TaskScheduler.Default);

        if (!cancellationToken.CanBeCanceled)
        {
            return probeTask;
        }

        return WaitWithCancellationAsync(probeTask, plan, cancellationToken);
    }

    private TracePathResolutionResult ExecuteProbe(ResolutionPlan plan, CancellationToken cancellationToken)
    {
        if (cancellationToken.IsCancellationRequested)
        {
            return TracePathResolutionResult.Canceled(
                plan.ServerMode,
                plan.OriginalPath,
                plan.ResolvedPath,
                plan.MatchedMapping,
                plan.UsedDirectAccess);
        }

        TraceFileProbeResult probeResult;
        try
        {
            probeResult = _probe.ProbeReadOnly(plan.ResolvedPath!, cancellationToken);
        }
        catch (OperationCanceledException)
        {
            return TracePathResolutionResult.Canceled(
                plan.ServerMode,
                plan.OriginalPath,
                plan.ResolvedPath,
                plan.MatchedMapping,
                plan.UsedDirectAccess);
        }
        catch
        {
            probeResult = TraceFileProbeResult.Unavailable("Could not check the trace file path. Try Retry again.");
        }

        if (cancellationToken.IsCancellationRequested)
        {
            return TracePathResolutionResult.Canceled(
                plan.ServerMode,
                plan.OriginalPath,
                plan.ResolvedPath,
                plan.MatchedMapping,
                plan.UsedDirectAccess);
        }

        return TracePathResolutionResult.FromProbe(
            plan.ServerMode,
            plan.OriginalPath,
            plan.ResolvedPath!,
            plan.MatchedMapping,
            plan.UsedDirectAccess,
            probeResult);
    }

    private static async Task<TracePathResolutionResult> WaitWithCancellationAsync(
        Task<TracePathResolutionResult> probeTask,
        ResolutionPlan plan,
        CancellationToken cancellationToken)
    {
        using var delayCts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        Task delayTask = Task.Delay(Timeout.InfiniteTimeSpan, delayCts.Token);

        Task completed = await Task.WhenAny(probeTask, delayTask).ConfigureAwait(false);
        if (completed == probeTask)
        {
            delayCts.Cancel();
            return await probeTask.ConfigureAwait(false);
        }

        return TracePathResolutionResult.Canceled(
            plan.ServerMode,
            plan.OriginalPath,
            plan.ResolvedPath,
            plan.MatchedMapping,
            plan.UsedDirectAccess);
    }

    private static ResolutionPlan BuildPlan(OracleSessionInfo? session, TracePathAccessPolicy? policy)
    {
        if (session is null)
        {
            return ResolutionPlan.Terminal(TracePathResolutionResult.NoSessionSelected());
        }

        string originalPath = session.TraceFile ?? string.Empty;
        TraceServerMode serverMode = TracePathValidator.ClassifyServerMode(session.Server);

        if (serverMode == TraceServerMode.Unknown)
        {
            return ResolutionPlan.Terminal(TracePathResolutionResult.ServerModeUnknown(originalPath));
        }

        if (serverMode != TraceServerMode.Dedicated)
        {
            return ResolutionPlan.Terminal(TracePathResolutionResult.NonDedicatedSession(serverMode, originalPath));
        }

        if (string.IsNullOrWhiteSpace(originalPath))
        {
            return ResolutionPlan.Terminal(TracePathResolutionResult.MissingProcessTracePath());
        }

        if (!TracePathValidator.TryParseSourcePath(
                originalPath,
                allowTrailingSeparator: false,
                out NormalizedTracePath? source,
                out string? sourceError))
        {
            return ResolutionPlan.Terminal(TracePathResolutionResult.InvalidSourcePath(
                serverMode,
                originalPath,
                sourceError ?? "Trace file path is not valid."));
        }

        TracePathAccessPolicy effectivePolicy = policy ?? TracePathAccessPolicy.Disabled;

        if (effectivePolicy.Mode == TracePathAccessMode.PathMapping)
        {
            if (effectivePolicy.Mappings.Count == 0)
            {
                if (source!.Kind == TracePathKind.Unc)
                {
                    return ResolutionPlan.Terminal(TracePathResolutionResult.UntrustedUncRejected(originalPath));
                }

                return ResolutionPlan.Terminal(TracePathResolutionResult.MappingRequired(
                    originalPath,
                    "No directory mappings are configured for Path mapping. Click Configure to add a directory mapping for this trace path."));
            }

            MatchResult match = FindBestMapping(source!, effectivePolicy.Mappings);
            if (match.IsAmbiguous)
            {
                return ResolutionPlan.Terminal(TracePathResolutionResult.AmbiguousMapping(originalPath));
            }

            if (match.Mapping is not null)
            {
                var relativeSegments = new List<string>(source!.Segments.Count - match.Mapping.ParsedServer.Segments.Count);
                for (int i = match.Mapping.ParsedServer.Segments.Count; i < source.Segments.Count; i++)
                {
                    relativeSegments.Add(source.Segments[i]);
                }

                if (!TracePathValidator.TryCombineAndVerifyWithinTarget(
                        match.Mapping.ParsedTarget,
                        relativeSegments,
                        out string? mappedPath,
                        out string? boundaryError))
                {
                    return ResolutionPlan.Terminal(TracePathResolutionResult.PathBoundaryViolation(
                        originalPath,
                        match.Mapping,
                        boundaryError ?? "Resolved trace path failed boundary validation."));
                }

                return ResolutionPlan.Probe(serverMode, originalPath, mappedPath!, match.Mapping, usedDirectAccess: false);
            }

            // Path mapping never falls back to direct local access or probes untrusted UNC paths.
            if (source!.Kind == TracePathKind.Unc)
            {
                return ResolutionPlan.Terminal(TracePathResolutionResult.UntrustedUncRejected(originalPath));
            }

            if (source.Kind == TracePathKind.LinuxAbsolute)
            {
                return ResolutionPlan.Terminal(TracePathResolutionResult.MappingRequired(
                    originalPath,
                    "No configured mapping matched this Linux server trace path. Linux server paths require a configured directory mapping on Windows."));
            }

            return ResolutionPlan.Terminal(TracePathResolutionResult.MappingRequired(
                originalPath,
                "No configured mapping matched this trace path. Path mapping does not fall back to direct local access."));
        }

        // Outside Path mapping mode, never probe untrusted UNC paths or Linux paths automatically.
        if (source!.Kind == TracePathKind.Unc)
        {
            return ResolutionPlan.Terminal(TracePathResolutionResult.UntrustedUncRejected(originalPath));
        }

        if (source.Kind == TracePathKind.LinuxAbsolute)
        {
            return ResolutionPlan.Terminal(TracePathResolutionResult.MappingRequired(
                originalPath,
                "Linux server paths require Path mapping with a configured directory mapping on Windows."));
        }

        if (!TracePathValidator.TryParseWindowsFilePath(
                source.CanonicalPath,
                out NormalizedTracePath? directPath,
                out string? directError) ||
            directPath!.Kind != TracePathKind.WindowsAbsolute)
        {
            return ResolutionPlan.Terminal(TracePathResolutionResult.InvalidSourcePath(
                serverMode,
                originalPath,
                directError ?? "Local access supports local Windows drive paths only."));
        }

        if (effectivePolicy.Mode != TracePathAccessMode.LocalAccess)
        {
            return ResolutionPlan.Terminal(TracePathResolutionResult.NotConfigured(originalPath));
        }

        return ResolutionPlan.Probe(serverMode, originalPath, directPath.CanonicalPath, null, usedDirectAccess: true);
    }

    private static MatchResult FindBestMapping(
        NormalizedTracePath source,
        IReadOnlyList<TracePathMapping> mappings)
    {
        int bestDepth = -1;
        List<TracePathMapping>? bestMatches = null;

        for (int i = 0; i < mappings.Count; i++)
        {
            TracePathMapping mapping = mappings[i];
            if (mapping is null)
            {
                continue;
            }

            if (!TracePathValidator.IsStrictlyWithin(source, mapping.ParsedServer))
            {
                continue;
            }

            int depth = mapping.ParsedServer.Segments.Count;
            if (depth > bestDepth)
            {
                bestDepth = depth;
                bestMatches = new List<TracePathMapping> { mapping };
            }
            else if (depth == bestDepth)
            {
                bestMatches!.Add(mapping);
            }
        }

        if (bestMatches is null || bestMatches.Count == 0)
        {
            return MatchResult.None;
        }

        TracePathMapping first = bestMatches[0];
        for (int i = 1; i < bestMatches.Count; i++)
        {
            if (!first.HasSameTargetDirectory(bestMatches[i]))
            {
                return MatchResult.Ambiguous;
            }
        }

        return new MatchResult(first, isAmbiguous: false);
    }

    private readonly struct MatchResult
    {
        public static readonly MatchResult None = new(null, false);
        public static readonly MatchResult Ambiguous = new(null, true);

        public MatchResult(TracePathMapping? mapping, bool isAmbiguous)
        {
            Mapping = mapping;
            IsAmbiguous = isAmbiguous;
        }

        public TracePathMapping? Mapping { get; }
        public bool IsAmbiguous { get; }
    }

    private sealed class ResolutionPlan
    {
        private ResolutionPlan(
            TracePathResolutionResult? terminalResult,
            TraceServerMode serverMode,
            string originalPath,
            string? resolvedPath,
            TracePathMapping? matchedMapping,
            bool usedDirectAccess)
        {
            TerminalResult = terminalResult;
            ServerMode = serverMode;
            OriginalPath = originalPath;
            ResolvedPath = resolvedPath;
            MatchedMapping = matchedMapping;
            UsedDirectAccess = usedDirectAccess;
        }

        public TracePathResolutionResult? TerminalResult { get; }
        public TraceServerMode ServerMode { get; }
        public string OriginalPath { get; }
        public string? ResolvedPath { get; }
        public TracePathMapping? MatchedMapping { get; }
        public bool UsedDirectAccess { get; }

        public static ResolutionPlan Terminal(TracePathResolutionResult result) =>
            new(result, result.ServerMode, result.OriginalPath, result.ResolvedPath, result.MatchedMapping, result.UsedDirectAccess);

        public static ResolutionPlan Probe(
            TraceServerMode serverMode,
            string originalPath,
            string resolvedPath,
            TracePathMapping? matchedMapping,
            bool usedDirectAccess) =>
            new(null, serverMode, originalPath, resolvedPath, matchedMapping, usedDirectAccess);
    }
}

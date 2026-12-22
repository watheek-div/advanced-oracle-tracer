using System;
using System.Collections.Generic;
using System.Threading;
using OracleTracer.Paths;

namespace OracleTracer.Tests.TestDoubles.Paths;

internal sealed class FakeTraceFileProbe : ITraceFileProbe
{
    private readonly object _gate = new();
    private readonly List<string> _probedPaths = new();
    private Func<string, CancellationToken, TraceFileProbeResult> _handler;

    public FakeTraceFileProbe(Func<string, CancellationToken, TraceFileProbeResult>? handler = null)
    {
        _handler = handler ?? ((_, _) => TraceFileProbeResult.Accessible(4096));
    }

    public int CallCount
    {
        get
        {
            lock (_gate)
            {
                return _probedPaths.Count;
            }
        }
    }

    public IReadOnlyList<string> ProbedPaths
    {
        get
        {
            lock (_gate)
            {
                return _probedPaths.ToArray();
            }
        }
    }

    public void SetHandler(Func<string, CancellationToken, TraceFileProbeResult> handler)
    {
        if (handler is null)
        {
            throw new ArgumentNullException(nameof(handler));
        }

        lock (_gate)
        {
            _handler = handler;
        }
    }

    public TraceFileProbeResult ProbeReadOnly(string resolvedPath, CancellationToken cancellationToken)
    {
        Func<string, CancellationToken, TraceFileProbeResult> handler;
        lock (_gate)
        {
            _probedPaths.Add(resolvedPath);
            handler = _handler;
        }

        return handler(resolvedPath, cancellationToken);
    }
}

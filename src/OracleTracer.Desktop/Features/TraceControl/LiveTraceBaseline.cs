using System;
using OracleTracer.Reading;
using OracleTracer.Tracing;

namespace OracleTracer.Features.TraceControl;

public sealed class LiveTraceBaseline : IDisposable
{
    private int _disposed;

    public LiveTraceBaseline(TraceBaselineInfo info, IncrementalTraceReader reader)
    {
        Info = info ?? throw new ArgumentNullException(nameof(info));
        Reader = reader ?? throw new ArgumentNullException(nameof(reader));
    }

    public TraceBaselineInfo Info { get; }

    /// <summary>
    /// Retained incremental reader positioned at the pre-enable baseline offset
    /// (or WaitingForFile at offset 0 when absent) for future live-display (#13) consumption.
    /// </summary>
    public IncrementalTraceReader Reader { get; }

    public bool IsDisposed => System.Threading.Volatile.Read(ref _disposed) == 1;

    public void Dispose()
    {
        if (System.Threading.Interlocked.Exchange(ref _disposed, 1) == 0)
        {
            Reader.Dispose();
        }
    }
}

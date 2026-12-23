using System;
using OracleTracer.Reading;
using OracleTracer.Tracing;

namespace OracleTracer.Features.TraceControl;

public sealed class LiveTraceBaseline : IDisposable
{
    private int _disposed;

    public LiveTraceBaseline(TraceBaselineInfo info, IncrementalTraceReader reader, bool bindsMayBePresent = false)
    {
        Info = info ?? throw new ArgumentNullException(nameof(info));
        Reader = reader ?? throw new ArgumentNullException(nameof(reader));
        BindsMayBePresent = bindsMayBePresent;
    }

    public TraceBaselineInfo Info { get; }

    public bool BindsMayBePresent { get; }

    /// <summary>
    /// Retained incremental reader positioned at the pre-enable baseline offset
    /// (or WaitingForFile at offset 0 when absent) consumed by live event streaming (#13).
    /// </summary>
    public IncrementalTraceReader Reader { get; }

    public TraceExportSourceMetadata CaptureExportMetadata(bool isComplete, string? incompleteReason = null) =>
        Reader.CaptureExportMetadata(
            Info.OriginalTracePath,
            Info.FileWasAbsent,
            isComplete,
            incompleteReason,
            BindsMayBePresent);

    public bool IsDisposed => System.Threading.Volatile.Read(ref _disposed) == 1;

    public void Dispose()
    {
        if (System.Threading.Interlocked.Exchange(ref _disposed, 1) == 0)
        {
            Reader.Dispose();
        }
    }
}

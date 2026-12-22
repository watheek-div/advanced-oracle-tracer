using System;
using System.Threading;

namespace OracleTracer.Reading;

public interface ITraceFileHandle : IDisposable
{
    long Length { get; }

    TraceFileIdentity? Identity { get; }

    int ReadAt(long offset, byte[] buffer, int index, int count, CancellationToken cancellationToken);

    bool TryComputeRangeHash(long offset, int length, out byte[]? sha256Hash);
}

public interface ITraceFileSource
{
    TraceFileOpenResult OpenReadOnly(string resolvedPath, CancellationToken cancellationToken);
}

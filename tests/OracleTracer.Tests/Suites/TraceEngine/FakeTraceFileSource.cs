using System;
using System.Collections.Generic;
using System.IO;
using System.Security.Cryptography;
using System.Threading;
using OracleTracer.Reading;

namespace OracleTracer.Tests.Suites.TraceEngine;

internal sealed class FakeTraceFileSource : ITraceFileSource
{
    private readonly object _gate = new();
    private readonly List<string> _requestedPaths = new();
    private Func<string, CancellationToken, TraceFileOpenResult> _openHandler;
    private int _activeHandles;
    private int _disposedHandles;

    public FakeTraceFileSource(Func<string, CancellationToken, TraceFileOpenResult>? openHandler = null)
    {
        _openHandler = openHandler ?? ((_, _) => TraceFileOpenResult.FileNotYetCreated());
    }

    public int OpenCallCount
    {
        get
        {
            lock (_gate)
            {
                return _requestedPaths.Count;
            }
        }
    }

    public int ActiveHandleCount => Volatile.Read(ref _activeHandles);

    public int DisposedHandleCount => Volatile.Read(ref _disposedHandles);

    public void SetOpenHandler(Func<string, CancellationToken, TraceFileOpenResult> openHandler)
    {
        if (openHandler is null)
        {
            throw new ArgumentNullException(nameof(openHandler));
        }

        lock (_gate)
        {
            _openHandler = openHandler;
        }
    }

    public FakeTraceFileHandle CreateHandle(
        byte[] content,
        TraceFileIdentity? identity,
        bool supportRangeHashing = true,
        Func<long, byte[], int, int, CancellationToken, int>? readOverride = null,
        Func<long>? lengthOverride = null)
    {
        Interlocked.Increment(ref _activeHandles);
        return new FakeTraceFileHandle(
            content,
            identity,
            supportRangeHashing,
            readOverride,
            lengthOverride,
            OnHandleDisposed);
    }

    public TraceFileOpenResult OpenReadOnly(string resolvedPath, CancellationToken cancellationToken)
    {
        Func<string, CancellationToken, TraceFileOpenResult> handler;
        lock (_gate)
        {
            _requestedPaths.Add(resolvedPath);
            handler = _openHandler;
        }

        return handler(resolvedPath, cancellationToken);
    }

    public static IOException CreateIoException(int win32Code, string message) =>
        new(message, unchecked((int)0x80070000) | (win32Code & 0xFFFF));

    private void OnHandleDisposed()
    {
        Interlocked.Decrement(ref _activeHandles);
        Interlocked.Increment(ref _disposedHandles);
    }
}

internal sealed class FakeTraceFileHandle : ITraceFileHandle
{
    private readonly byte[] _content;
    private readonly bool _supportRangeHashing;
    private readonly Func<long, byte[], int, int, CancellationToken, int>? _readOverride;
    private readonly Func<long>? _lengthOverride;
    private readonly Action _onDisposed;
    private int _disposed;

    public FakeTraceFileHandle(
        byte[] content,
        TraceFileIdentity? identity,
        bool supportRangeHashing,
        Func<long, byte[], int, int, CancellationToken, int>? readOverride,
        Func<long>? lengthOverride,
        Action onDisposed)
    {
        _content = content ?? Array.Empty<byte>();
        Identity = identity;
        _supportRangeHashing = supportRangeHashing;
        _readOverride = readOverride;
        _lengthOverride = lengthOverride;
        _onDisposed = onDisposed;
    }

    public long Length => _lengthOverride is not null ? _lengthOverride() : _content.Length;

    public TraceFileIdentity? Identity { get; }

    public int ReadAt(long offset, byte[] buffer, int index, int count, CancellationToken cancellationToken)
    {
        if (_readOverride is not null)
        {
            return _readOverride(offset, buffer, index, count, cancellationToken);
        }

        cancellationToken.ThrowIfCancellationRequested();
        if (offset < 0 || offset >= _content.Length || count == 0)
        {
            return 0;
        }

        int available = (int)Math.Min(count, _content.Length - offset);
        Buffer.BlockCopy(_content, (int)offset, buffer, index, available);
        return available;
    }

    public bool TryComputeRangeHash(long offset, int length, out byte[]? sha256Hash)
    {
        if (!_supportRangeHashing)
        {
            sha256Hash = null;
            return false;
        }

        long currentLength = Length;
        if (offset < 0 || length <= 0 || length > currentLength || offset > currentLength - length ||
            length > _content.Length || offset > _content.Length - length)
        {
            sha256Hash = null;
            return true;
        }

        using var sha256 = SHA256.Create();
        sha256Hash = sha256.ComputeHash(_content, (int)offset, length);
        return true;
    }

    public void Dispose()
    {
        if (Interlocked.Exchange(ref _disposed, 1) == 0)
        {
            _onDisposed();
        }
    }
}

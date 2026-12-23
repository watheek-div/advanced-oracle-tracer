using System;
using System.Security.Cryptography;

namespace OracleTracer.Reading;

internal sealed class StreamingSha256 : IDisposable
{
    private static readonly byte[] EmptyDigest = ComputeEmptyDigest();

    private SHA256? _algorithm;
    private byte[]? _finalHash;
    private bool _disposed;

    public StreamingSha256()
    {
        _algorithm = SHA256.Create();
    }

    public long TotalBytesHashed { get; private set; }

    public void Append(byte[] buffer, int offset, int count)
    {
        if (_disposed || _finalHash is not null || count <= 0)
        {
            return;
        }

        if (buffer is null)
        {
            throw new ArgumentNullException(nameof(buffer));
        }

        // Pass buffer/offset as outputBuffer/outputOffset so HashAlgorithm skips Buffer.BlockCopy
        // and never throws ArgumentNullException on net48 while leaving buffer unmodified.
        _algorithm!.TransformBlock(buffer, offset, count, buffer, offset);
        TotalBytesHashed += count;
    }

    public byte[] CompleteAndGetHash()
    {
        if (_finalHash is not null)
        {
            return Clone(_finalHash);
        }

        if (_disposed || _algorithm is null)
        {
            return Clone(EmptyDigest);
        }

        _algorithm.TransformFinalBlock(Array.Empty<byte>(), 0, 0);
        byte[]? computed = _algorithm.Hash;
        _finalHash = computed is not null ? Clone(computed) : Clone(EmptyDigest);
        _algorithm.Dispose();
        _algorithm = null;
        return Clone(_finalHash);
    }

    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }

        _disposed = true;
        _algorithm?.Dispose();
        _algorithm = null;
    }

    public static byte[] GetEmptyHash() => Clone(EmptyDigest);

    private static byte[] ComputeEmptyDigest()
    {
        using var sha256 = SHA256.Create();
        return sha256.ComputeHash(Array.Empty<byte>(), 0, 0);
    }

    private static byte[] Clone(byte[] source)
    {
        byte[] copy = new byte[source.Length];
        if (source.Length > 0)
        {
            Buffer.BlockCopy(source, 0, copy, 0, source.Length);
        }

        return copy;
    }
}

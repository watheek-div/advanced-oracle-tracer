using System;
using System.Text;

namespace OracleTracer.Reading;

public sealed class TraceFileReaderOptions
{
    public const int DefaultReadBufferSize = 16 * 1024;
    public const int DefaultMaxBytesPerRead = 256 * 1024;
    public const int DefaultMaxTransientRetries = 3;
    public const int MaxAllowedReadBufferSize = 1024 * 1024;
    public const int MaxAllowedBytesPerRead = 16 * 1024 * 1024;
    public const int MaxAllowedTransientRetries = 100;

    public static readonly TraceFileReaderOptions Default = new();

    public TraceFileReaderOptions(
        Encoding? encoding = null,
        int readBufferSize = DefaultReadBufferSize,
        int maxBytesPerRead = DefaultMaxBytesPerRead,
        int maxTransientRetries = DefaultMaxTransientRetries,
        TimeSpan? transientRetryDelay = null,
        bool stripLeadingUtf8Bom = true,
        bool verifyFingerprints = true)
    {
        if (readBufferSize < 1 || readBufferSize > MaxAllowedReadBufferSize)
        {
            throw new ArgumentOutOfRangeException(
                nameof(readBufferSize),
                "Read buffer size must be between 1 and " + MaxAllowedReadBufferSize + " bytes.");
        }

        if (maxBytesPerRead < 1 || maxBytesPerRead > MaxAllowedBytesPerRead)
        {
            throw new ArgumentOutOfRangeException(
                nameof(maxBytesPerRead),
                "Max bytes per read must be between 1 and " + MaxAllowedBytesPerRead + " bytes.");
        }

        if (maxTransientRetries < 0 || maxTransientRetries > MaxAllowedTransientRetries)
        {
            throw new ArgumentOutOfRangeException(
                nameof(maxTransientRetries),
                "Max transient retries must be between 0 and " + MaxAllowedTransientRetries + ".");
        }

        TimeSpan effectiveDelay = transientRetryDelay ?? TimeSpan.FromMilliseconds(50);
        if (effectiveDelay < TimeSpan.Zero || effectiveDelay > TimeSpan.FromSeconds(30))
        {
            throw new ArgumentOutOfRangeException(
                nameof(transientRetryDelay),
                "Transient retry delay must be between 0 and 30 seconds.");
        }

        Encoding = encoding ?? new UTF8Encoding(encoderShouldEmitUTF8Identifier: false, throwOnInvalidBytes: false);
        ReadBufferSize = readBufferSize;
        MaxBytesPerRead = maxBytesPerRead;
        MaxTransientRetries = maxTransientRetries;
        TransientRetryDelay = effectiveDelay;
        StripLeadingUtf8Bom = stripLeadingUtf8Bom;
        VerifyFingerprints = verifyFingerprints;
    }

    public Encoding Encoding { get; }

    public int ReadBufferSize { get; }

    public int MaxBytesPerRead { get; }

    public int MaxTransientRetries { get; }

    public TimeSpan TransientRetryDelay { get; }

    public bool StripLeadingUtf8Bom { get; }

    public bool VerifyFingerprints { get; }
}

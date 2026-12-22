using System;
using System.IO;
using System.Runtime.InteropServices;
using System.Security;
using System.Security.Cryptography;
using System.Threading;
using Microsoft.Win32.SafeHandles;
using OracleTracer.Paths;

namespace OracleTracer.Reading;

public sealed class FileSystemTraceFileSource : ITraceFileSource
{
    private const int HResultWin32FacilityMask = unchecked((int)0xFFFF0000);
    private const int HResultWin32Facility = unchecked((int)0x80070000);
    private const int StreamBufferSize = 4096;

    public TraceFileOpenResult OpenReadOnly(string resolvedPath, CancellationToken cancellationToken)
    {
        if (cancellationToken.IsCancellationRequested)
        {
            return TraceFileOpenResult.TransientError("Trace file open was canceled.");
        }

        if (!TracePathValidator.TryParseWindowsFilePath(
                resolvedPath,
                out NormalizedTracePath? parsedPath,
                out string? validationError))
        {
            return TraceFileOpenResult.InvalidPath(validationError ?? "The resolved trace file path is not valid.");
        }

        string path = parsedPath!.CanonicalPath;

        FileStream? stream = null;
        try
        {
            FileAttributes attributes = File.GetAttributes(path);
            if ((attributes & FileAttributes.Directory) == FileAttributes.Directory)
            {
                return TraceFileOpenResult.NotAFile();
            }

            if (cancellationToken.IsCancellationRequested)
            {
                return TraceFileOpenResult.TransientError("Trace file open was canceled.");
            }

            stream = new FileStream(
                path,
                FileMode.Open,
                FileAccess.Read,
                FileShare.ReadWrite | FileShare.Delete,
                StreamBufferSize,
                useAsync: false);

            TraceFileIdentity? identity = TryReadIdentity(stream);
            FileStream opened = stream;
            stream = null;
            return TraceFileOpenResult.Opened(new FileSystemTraceFileHandle(opened, identity));
        }
        catch (FileNotFoundException)
        {
            return ClassifyMissingFile(path);
        }
        catch (DirectoryNotFoundException)
        {
            return TraceFileOpenResult.Missing();
        }
        catch (UnauthorizedAccessException)
        {
            return TraceFileOpenResult.AccessDenied();
        }
        catch (SecurityException)
        {
            return TraceFileOpenResult.AccessDenied();
        }
        catch (PathTooLongException)
        {
            return TraceFileOpenResult.InvalidPath("The resolved trace file path exceeds the maximum supported path length.");
        }
        catch (IOException ex)
        {
            return MapIoException(path, ex, checkParentOnNotFound: true);
        }
        catch (Exception ex) when (ex is ArgumentException || ex is NotSupportedException)
        {
            return TraceFileOpenResult.InvalidPath("The resolved trace file path is not supported.");
        }
        finally
        {
            stream?.Dispose();
        }
    }

    internal static TraceFileOpenResult MapIoException(
        string path,
        IOException exception,
        bool checkParentOnNotFound)
    {
        if ((exception.HResult & HResultWin32FacilityMask) != HResultWin32Facility)
        {
            return TraceFileOpenResult.Unavailable("Could not read the trace file due to an I/O error.");
        }

        int win32Code = exception.HResult & 0xFFFF;
        return win32Code switch
        {
            2 => checkParentOnNotFound ? ClassifyMissingFile(path) : TraceFileOpenResult.Missing(),
            3 => TraceFileOpenResult.Missing(),
            5 => TraceFileOpenResult.AccessDenied(),
            32 or 33 => TraceFileOpenResult.TransientError("The trace file is temporarily locked or shared by another process."),
            53 or 54 or 55 or 59 or 64 or 67 or 88 or 121 or 995 or 1222 or 1225 or 1231 or 1232 or 1236 or 1450 or 1460 or 2250
                => TraceFileOpenResult.TransientError("A transient network or I/O error occurred while reading the trace file."),
            123 or 161 or 206 => TraceFileOpenResult.InvalidPath("The resolved trace file path is not valid."),
            _ => TraceFileOpenResult.Unavailable("Could not read the trace file due to an I/O error.")
        };
    }

    private static TraceFileOpenResult ClassifyMissingFile(string filePath)
    {
        string? parentDirectory;
        try
        {
            parentDirectory = Path.GetDirectoryName(filePath);
        }
        catch (Exception ex) when (ex is ArgumentException || ex is PathTooLongException)
        {
            return TraceFileOpenResult.Missing();
        }

        if (string.IsNullOrWhiteSpace(parentDirectory))
        {
            return TraceFileOpenResult.Missing();
        }

        try
        {
            FileAttributes parentAttributes = File.GetAttributes(parentDirectory!);
            if ((parentAttributes & FileAttributes.Directory) == FileAttributes.Directory)
            {
                return TraceFileOpenResult.FileNotYetCreated();
            }

            return TraceFileOpenResult.Missing();
        }
        catch (UnauthorizedAccessException)
        {
            return TraceFileOpenResult.AccessDenied();
        }
        catch (SecurityException)
        {
            return TraceFileOpenResult.AccessDenied();
        }
        catch (FileNotFoundException)
        {
            return TraceFileOpenResult.Missing();
        }
        catch (DirectoryNotFoundException)
        {
            return TraceFileOpenResult.Missing();
        }
        catch (PathTooLongException)
        {
            return TraceFileOpenResult.InvalidPath("The trace directory path exceeds the maximum supported path length.");
        }
        catch (IOException ex)
        {
            return MapIoException(parentDirectory!, ex, checkParentOnNotFound: false);
        }
        catch (Exception ex) when (ex is ArgumentException || ex is NotSupportedException)
        {
            return TraceFileOpenResult.Missing();
        }
    }

    private static TraceFileIdentity? TryReadIdentity(FileStream stream)
    {
        SafeFileHandle? handle = stream.SafeFileHandle;
        if (handle is null || handle.IsInvalid || handle.IsClosed)
        {
            return null;
        }

        if (!GetFileInformationByHandle(handle, out ByHandleFileInformation info))
        {
            return null;
        }

        ulong fileId = ((ulong)info.FileIndexHigh << 32) | info.FileIndexLow;
        long? creationTicks = TryConvertFileTimeUtcTicks(info.CreationTime);
        return new TraceFileIdentity(info.VolumeSerialNumber, fileId, creationTicks);
    }

    private static long? TryConvertFileTimeUtcTicks(FileTimeNative fileTime)
    {
        long raw = ((long)fileTime.HighDateTime << 32) | fileTime.LowDateTime;
        if (raw <= 0)
        {
            return null;
        }

        try
        {
            return DateTime.FromFileTimeUtc(raw).Ticks;
        }
        catch (ArgumentOutOfRangeException)
        {
            return null;
        }
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct FileTimeNative
    {
        public uint LowDateTime;
        public uint HighDateTime;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct ByHandleFileInformation
    {
        public uint FileAttributes;
        public FileTimeNative CreationTime;
        public FileTimeNative LastAccessTime;
        public FileTimeNative LastWriteTime;
        public uint VolumeSerialNumber;
        public uint FileSizeHigh;
        public uint FileSizeLow;
        public uint NumberOfLinks;
        public uint FileIndexHigh;
        public uint FileIndexLow;
    }

    [DllImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GetFileInformationByHandle(
        SafeFileHandle hFile,
        out ByHandleFileInformation lpFileInformation);

    private sealed class FileSystemTraceFileHandle : ITraceFileHandle
    {
        private readonly FileStream _stream;
        private bool _disposed;

        public FileSystemTraceFileHandle(FileStream stream, TraceFileIdentity? identity)
        {
            _stream = stream;
            Identity = identity;
        }

        public long Length => _stream.Length;

        public TraceFileIdentity? Identity { get; }

        public int ReadAt(long offset, byte[] buffer, int index, int count, CancellationToken cancellationToken)
        {
            if (offset < 0)
            {
                throw new ArgumentOutOfRangeException(nameof(offset));
            }

            if (buffer is null)
            {
                throw new ArgumentNullException(nameof(buffer));
            }

            if (index < 0 || count < 0 || index > buffer.Length - count)
            {
                throw new ArgumentOutOfRangeException(nameof(count));
            }

            if (count == 0)
            {
                return 0;
            }

            cancellationToken.ThrowIfCancellationRequested();
            _stream.Seek(offset, SeekOrigin.Begin);
            return _stream.Read(buffer, index, count);
        }

        public bool TryComputeRangeHash(long offset, int length, out byte[]? sha256Hash)
        {
            if (offset < 0)
            {
                throw new ArgumentOutOfRangeException(nameof(offset));
            }

            if (length <= 0)
            {
                throw new ArgumentOutOfRangeException(nameof(length));
            }

            long currentLength = _stream.Length;
            if (length > currentLength || offset > currentLength - length)
            {
                sha256Hash = null;
                return true;
            }

            byte[] data = new byte[length];
            _stream.Seek(offset, SeekOrigin.Begin);

            int totalRead = 0;
            while (totalRead < length)
            {
                int read = _stream.Read(data, totalRead, length - totalRead);
                if (read == 0)
                {
                    sha256Hash = null;
                    return true;
                }

                totalRead += read;
            }

            using var sha256 = SHA256.Create();
            sha256Hash = sha256.ComputeHash(data, 0, length);
            return true;
        }

        public void Dispose()
        {
            if (_disposed)
            {
                return;
            }

            _disposed = true;
            _stream.Dispose();
        }
    }
}

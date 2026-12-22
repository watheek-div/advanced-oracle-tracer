using System;
using System.IO;
using System.Security;
using System.Threading;

namespace OracleTracer.Paths;

public sealed class ReadOnlyTraceFileProbe : ITraceFileProbe
{
    public TraceFileProbeResult ProbeReadOnly(string resolvedPath, CancellationToken cancellationToken)
    {
        if (cancellationToken.IsCancellationRequested)
        {
            return TraceFileProbeResult.Unavailable("The trace file check was canceled.");
        }

        if (!TracePathValidator.TryParseWindowsFilePath(
                resolvedPath,
                out NormalizedTracePath? parsedPath,
                out string? validationError))
        {
            return TraceFileProbeResult.InvalidPath(validationError ?? "The resolved trace file path is not valid.");
        }

        string path = parsedPath!.CanonicalPath;

        try
        {
            FileAttributes attributes = File.GetAttributes(path);
            if ((attributes & FileAttributes.Directory) == FileAttributes.Directory)
            {
                return TraceFileProbeResult.NotAFile();
            }

            if (cancellationToken.IsCancellationRequested)
            {
                return TraceFileProbeResult.Unavailable("The trace file check was canceled.");
            }

            // Read-only metadata/permission probe; never creates, modifies, or locks out Oracle.
            using var stream = new FileStream(
                path,
                FileMode.Open,
                FileAccess.Read,
                FileShare.ReadWrite | FileShare.Delete);
            return TraceFileProbeResult.Accessible(stream.Length);
        }
        catch (FileNotFoundException)
        {
            return ClassifyMissingFile(path);
        }
        catch (DirectoryNotFoundException)
        {
            return TraceFileProbeResult.Missing();
        }
        catch (UnauthorizedAccessException)
        {
            return TraceFileProbeResult.AccessDenied();
        }
        catch (SecurityException)
        {
            return TraceFileProbeResult.AccessDenied();
        }
        catch (PathTooLongException)
        {
            return TraceFileProbeResult.InvalidPath("The resolved trace file path exceeds the maximum supported path length.");
        }
        catch (IOException ex)
        {
            return MapIoException(path, ex);
        }
        catch (Exception ex) when (ex is ArgumentException || ex is NotSupportedException)
        {
            return TraceFileProbeResult.InvalidPath("The resolved trace file path is not supported.");
        }
    }

    private static TraceFileProbeResult ClassifyMissingFile(string filePath)
    {
        string? parentDirectory;
        try
        {
            parentDirectory = Path.GetDirectoryName(filePath);
        }
        catch (Exception ex) when (ex is ArgumentException || ex is PathTooLongException)
        {
            return TraceFileProbeResult.Missing();
        }

        if (string.IsNullOrWhiteSpace(parentDirectory))
        {
            return TraceFileProbeResult.Missing();
        }

        try
        {
            FileAttributes parentAttributes = File.GetAttributes(parentDirectory!);
            if ((parentAttributes & FileAttributes.Directory) == FileAttributes.Directory)
            {
                return TraceFileProbeResult.NotYetCreated();
            }

            return TraceFileProbeResult.Missing();
        }
        catch (UnauthorizedAccessException)
        {
            return TraceFileProbeResult.AccessDenied();
        }
        catch (SecurityException)
        {
            return TraceFileProbeResult.AccessDenied();
        }
        catch (FileNotFoundException)
        {
            return TraceFileProbeResult.Missing();
        }
        catch (DirectoryNotFoundException)
        {
            return TraceFileProbeResult.Missing();
        }
        catch (PathTooLongException)
        {
            return TraceFileProbeResult.InvalidPath("The trace directory path exceeds the maximum supported path length.");
        }
        catch (IOException ex)
        {
            return MapIoException(parentDirectory!, ex);
        }
        catch (Exception ex) when (ex is ArgumentException || ex is NotSupportedException)
        {
            return TraceFileProbeResult.Missing();
        }
    }

    private static TraceFileProbeResult MapIoException(string path, IOException exception)
    {
        int win32Code = exception.HResult & 0xFFFF;
        return win32Code switch
        {
            2 => ClassifyMissingFile(path),
            3 => TraceFileProbeResult.Missing(),
            5 => TraceFileProbeResult.AccessDenied(),
            32 or 33 => TraceFileProbeResult.Unavailable("The trace file is currently locked by another process. Try Retry again."),
            53 or 64 or 67 or 1231 => TraceFileProbeResult.Unavailable("The network share is unreachable. Verify network connectivity and try Retry."),
            _ => TraceFileProbeResult.Unavailable("Could not read the trace file path due to an I/O error. Verify access and try Retry.")
        };
    }
}

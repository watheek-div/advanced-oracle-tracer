using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Security;
using System.Threading;
using System.Threading.Tasks;
using OracleTracer.Paths;
using OracleTracer.Reading;
using OracleTracer.Tracing;

namespace OracleTracer.Export;

public sealed class TraceExporter
{
    public const int DefaultCopyBufferSize = 32 * 1024;
    private const int HResultWin32FacilityMask = unchecked((int)0xFFFF0000);
    private const int HResultWin32Facility = unchecked((int)0x80070000);

    private readonly ITraceFileSource _sourceFileSystem;
    private readonly ITraceExportFileSystem _exportFileSystem;
    private readonly int _copyBufferSize;

    public TraceExporter(
        ITraceFileSource? sourceFileSystem = null,
        ITraceExportFileSystem? exportFileSystem = null,
        int copyBufferSize = DefaultCopyBufferSize)
    {
        if (copyBufferSize < 1 || copyBufferSize > 1024 * 1024)
        {
            throw new ArgumentOutOfRangeException(nameof(copyBufferSize));
        }

        _sourceFileSystem = sourceFileSystem ?? new FileSystemTraceFileSource();
        _exportFileSystem = exportFileSystem ?? new FileSystemTraceExportFileSystem();
        _copyBufferSize = copyBufferSize;
    }

    public Task<TraceExportResult> ExportAsync(
        TraceExportRequest request,
        Action<TraceExportProgress>? onProgress = null,
        CancellationToken cancellationToken = default)
    {
        if (request is null)
        {
            throw new ArgumentNullException(nameof(request));
        }

        if (cancellationToken.IsCancellationRequested)
        {
            return Task.FromResult(TraceExportResult.Create(
                TraceExportStatus.Canceled,
                "Export was canceled. Any existing destination file was left unchanged.",
                request.DestinationPath));
        }

        return Task.Factory.StartNew(
            () => ExecuteExport(request, onProgress, cancellationToken),
            CancellationToken.None,
            TaskCreationOptions.LongRunning,
            TaskScheduler.Default);
    }

    private TraceExportResult ExecuteExport(
        TraceExportRequest request,
        Action<TraceExportProgress>? onProgress,
        CancellationToken cancellationToken)
    {
        string rawDestination = request.DestinationPath;
        if (string.IsNullOrWhiteSpace(rawDestination))
        {
            return TraceExportResult.Create(
                TraceExportStatus.InvalidPath,
                "Choose a valid destination file path.",
                rawDestination);
        }

        if (cancellationToken.IsCancellationRequested)
        {
            return TraceExportResult.Create(
                TraceExportStatus.Canceled,
                "Export was canceled. Any existing destination file was left unchanged.",
                rawDestination);
        }

        // Check source aliasing before rejecting prefixes like \\?\ so alias attempts report clearly.
        TraceExportAliasCheck preAliasCheck = _exportFileSystem.CheckSourceAlias(
            rawDestination,
            request.SourceMetadata,
            openSourceHandle: null);
        if (preAliasCheck == TraceExportAliasCheck.IsAlias)
        {
            return TraceExportResult.Create(
                TraceExportStatus.SourceOverwriteBlocked,
                "Cannot overwrite the source trace file or an alias pointing to it. Choose a different destination path.",
                rawDestination);
        }

        if (preAliasCheck == TraceExportAliasCheck.VerificationFailed)
        {
            return TraceExportResult.Create(
                TraceExportStatus.AccessDenied,
                "Cannot verify that the destination path is distinct from the source trace file. Choose a different path.",
                rawDestination);
        }

        if (!TracePathValidator.TryParseWindowsFilePath(
                rawDestination,
                out NormalizedTracePath? parsedDestination,
                out string? validationError))
        {
            return TraceExportResult.Create(
                TraceExportStatus.InvalidPath,
                validationError ?? "The destination file path is not valid.",
                rawDestination);
        }

        string destinationPath = parsedDestination!.CanonicalPath;

        try
        {
            if (_exportFileSystem.DirectoryExists(destinationPath))
            {
                return TraceExportResult.Create(
                    TraceExportStatus.InvalidPath,
                    "The destination path points to a directory rather than a file.",
                    destinationPath);
            }

            string? destDir = Path.GetDirectoryName(destinationPath);
            if (string.IsNullOrWhiteSpace(destDir) || !_exportFileSystem.DirectoryExists(destDir!))
            {
                return TraceExportResult.Create(
                    TraceExportStatus.InvalidPath,
                    "The destination directory does not exist.",
                    destinationPath);
            }

            if (!request.AllowOverwrite && _exportFileSystem.FileExists(destinationPath))
            {
                return TraceExportResult.Create(
                    TraceExportStatus.OverwriteConfirmationRequired,
                    "The destination file already exists. Confirm replacement before overwriting.",
                    destinationPath);
            }
        }
        catch (UnauthorizedAccessException)
        {
            return TraceExportResult.Create(
                TraceExportStatus.AccessDenied,
                "Access denied while checking the destination path.",
                destinationPath);
        }
        catch (SecurityException)
        {
            return TraceExportResult.Create(
                TraceExportStatus.AccessDenied,
                "Access denied while checking the destination path.",
                destinationPath);
        }
        catch (Exception)
        {
            return TraceExportResult.Create(
                TraceExportStatus.WriteFailed,
                "Could not validate the destination path.",
                destinationPath);
        }

        return request.Kind switch
        {
            TraceExportKind.RawTrace => ExportRawTrace(request, destinationPath, onProgress, cancellationToken),
            TraceExportKind.CsvEvents => ExportCsvEvents(request, destinationPath, onProgress, cancellationToken),
            TraceExportKind.SqlStatements => ExportSqlStatements(request, destinationPath, onProgress, cancellationToken),
            _ => TraceExportResult.Create(
                TraceExportStatus.Unavailable,
                "Unsupported export format.",
                destinationPath)
        };
    }

    private TraceExportResult ExportRawTrace(
        TraceExportRequest request,
        string destinationPath,
        Action<TraceExportProgress>? onProgress,
        CancellationToken cancellationToken)
    {
        TraceExportSourceMetadata? metadata = request.SourceMetadata;
        if (metadata is null)
        {
            return TraceExportResult.Create(
                TraceExportStatus.SourceUnsafe,
                "No loaded trace file or finalized live capture is available to export.",
                destinationPath);
        }

        if (metadata.HasDiscontinuity)
        {
            TraceExportStatus discontinuityStatus = ClassifyDiscontinuityStatus(metadata.IncompleteReason);
            string detail = string.IsNullOrWhiteSpace(metadata.IncompleteReason)
                ? "The source trace file changed during capture, so an exact .trc export is not safe."
                : metadata.IncompleteReason!;
            return TraceExportResult.Create(discontinuityStatus, detail, destinationPath);
        }

        if (!metadata.IsFinalized || !metadata.IsComplete)
        {
            string reason = string.IsNullOrWhiteSpace(metadata.IncompleteReason)
                ? "The live capture did not finish cleanly, so an exact .trc export is unavailable."
                : metadata.IncompleteReason!;
            return TraceExportResult.Create(
                TraceExportStatus.SourceUnsafe,
                "Cannot export .trc from an incomplete capture: " + reason,
                destinationPath);
        }

        if (metadata.StartOffset < 0 || metadata.EndOffset < metadata.StartOffset)
        {
            return TraceExportResult.Create(
                TraceExportStatus.SourceUnsafe,
                "Recorded trace byte offsets are invalid. Refusing to export .trc.",
                destinationPath);
        }

        long expectedByteCount = metadata.ExpectedByteCount;
        ITraceFileHandle? sourceHandle = null;
        Stream? tempStream = null;
        StreamingSha256? rangeHasher = null;
        string? tempPath = null;
        bool committed = false;

        try
        {
            if (metadata.WasNeverCreated)
            {
                if (expectedByteCount != 0)
                {
                    return TraceExportResult.Create(
                        TraceExportStatus.SourceUnsafe,
                        "Trace metadata is inconsistent for a never-created file.",
                        destinationPath);
                }

                cancellationToken.ThrowIfCancellationRequested();
                tempStream = _exportFileSystem.CreateTempFile(destinationPath, out tempPath);
                FlushStream(tempStream);
                tempStream.Dispose();
                tempStream = null;

                cancellationToken.ThrowIfCancellationRequested();
                TraceExportAliasCheck finalNeverCreatedAlias = _exportFileSystem.CheckSourceAlias(
                    destinationPath,
                    metadata,
                    openSourceHandle: null);
                if (finalNeverCreatedAlias == TraceExportAliasCheck.IsAlias)
                {
                    return TraceExportResult.Create(
                        TraceExportStatus.SourceOverwriteBlocked,
                        "Cannot overwrite the source trace file or an alias pointing to it. Choose a different destination path.",
                        destinationPath);
                }

                if (finalNeverCreatedAlias == TraceExportAliasCheck.VerificationFailed)
                {
                    return TraceExportResult.Create(
                        TraceExportStatus.AccessDenied,
                        "Cannot verify that the destination path is distinct from the source trace file.",
                        destinationPath);
                }

                _exportFileSystem.CommitTempFile(tempPath, destinationPath, request.AllowOverwrite);
                committed = true;
                onProgress?.Invoke(new TraceExportProgress(0, 0, 0));
                return TraceExportResult.Completed(
                    destinationPath,
                    "Exported 0 bytes (trace file was never created during live capture).",
                    0);
            }

            if (string.IsNullOrWhiteSpace(metadata.ResolvedPath))
            {
                return TraceExportResult.Create(
                    TraceExportStatus.SourceUnsafe,
                    "No source trace file path is recorded for .trc export.",
                    destinationPath);
            }

            TraceFileOpenResult openResult = _sourceFileSystem.OpenReadOnly(metadata.ResolvedPath, cancellationToken);
            if (openResult.Status != TraceFileOpenStatus.Opened || openResult.Handle is null)
            {
                return MapSourceOpenFailure(openResult, destinationPath);
            }

            sourceHandle = openResult.Handle;

            TraceExportAliasCheck aliasCheck = _exportFileSystem.CheckSourceAlias(
                destinationPath,
                metadata,
                sourceHandle);
            if (aliasCheck == TraceExportAliasCheck.IsAlias)
            {
                return TraceExportResult.Create(
                    TraceExportStatus.SourceOverwriteBlocked,
                    "Cannot overwrite the source trace file or an alias pointing to it. Choose a different destination path.",
                    destinationPath);
            }

            if (aliasCheck == TraceExportAliasCheck.VerificationFailed)
            {
                return TraceExportResult.Create(
                    TraceExportStatus.AccessDenied,
                    "Cannot verify that the destination path is distinct from the source trace file. Choose a different path.",
                    destinationPath);
            }

            TraceExportResult? sourceValidationError = ValidateSourceHandle(sourceHandle, metadata, destinationPath);
            if (sourceValidationError is not null)
            {
                return sourceValidationError;
            }

            cancellationToken.ThrowIfCancellationRequested();
            tempStream = _exportFileSystem.CreateTempFile(destinationPath, out tempPath);
            rangeHasher = new StreamingSha256();

            byte[] buffer = new byte[_copyBufferSize];
            long readOffset = metadata.StartOffset;
            long bytesWritten = 0;

            while (bytesWritten < expectedByteCount)
            {
                cancellationToken.ThrowIfCancellationRequested();
                int toRead = (int)Math.Min(buffer.Length, expectedByteCount - bytesWritten);
                int read = sourceHandle.ReadAt(readOffset, buffer, 0, toRead, cancellationToken);
                if (read <= 0)
                {
                    return TraceExportResult.Create(
                        TraceExportStatus.SourceTruncated,
                        "Source trace file ended before the expected captured interval finished. Any existing destination file was left unchanged.",
                        destinationPath);
                }

                if (read > toRead)
                {
                    return TraceExportResult.Create(
                        TraceExportStatus.SourceUnsafe,
                        "Source trace reader returned an invalid byte count. Any existing destination file was left unchanged.",
                        destinationPath);
                }

                rangeHasher.Append(buffer, 0, read);
                tempStream.Write(buffer, 0, read);
                readOffset += read;
                bytesWritten += read;
                onProgress?.Invoke(new TraceExportProgress(bytesWritten, expectedByteCount, 0));
            }

            if (metadata.RangeHash is not null && metadata.RangeHash.Length > 0)
            {
                byte[] copiedHash = rangeHasher.CompleteAndGetHash();
                if (!BytesEqual(metadata.RangeHash, copiedHash))
                {
                    return TraceExportResult.Create(
                        TraceExportStatus.SourceTruncated,
                        "Source trace file content changed compared to the captured interval. Any existing destination file was left unchanged.",
                        destinationPath);
                }
            }

            TraceExportResult? postValidationError = ValidateSourceHandle(sourceHandle, metadata, destinationPath);
            if (postValidationError is not null)
            {
                return postValidationError;
            }

            FlushStream(tempStream);
            tempStream.Dispose();
            tempStream = null;

            cancellationToken.ThrowIfCancellationRequested();
            TraceExportAliasCheck finalAliasCheck = _exportFileSystem.CheckSourceAlias(
                destinationPath,
                metadata,
                sourceHandle);
            if (finalAliasCheck == TraceExportAliasCheck.IsAlias)
            {
                return TraceExportResult.Create(
                    TraceExportStatus.SourceOverwriteBlocked,
                    "Cannot overwrite the source trace file or an alias pointing to it. Choose a different destination path.",
                    destinationPath);
            }

            if (finalAliasCheck == TraceExportAliasCheck.VerificationFailed)
            {
                return TraceExportResult.Create(
                    TraceExportStatus.AccessDenied,
                    "Cannot verify that the destination path is distinct from the source trace file. Choose a different path.",
                    destinationPath);
            }

            _exportFileSystem.CommitTempFile(tempPath, destinationPath, request.AllowOverwrite);
            committed = true;

            string message = metadata.SourceKind == TraceExportSourceKind.LiveCapture
                ? "Exported exact captured trace interval (" + bytesWritten.ToString(CultureInfo.InvariantCulture) + " bytes)."
                : "Exported original trace file (" + bytesWritten.ToString(CultureInfo.InvariantCulture) + " bytes).";
            return TraceExportResult.Completed(destinationPath, message, bytesWritten);
        }
        catch (OperationCanceledException)
        {
            return TraceExportResult.Create(
                TraceExportStatus.Canceled,
                "Export was canceled. Any existing destination file was left unchanged.",
                destinationPath);
        }
        catch (ExportOverwriteRequiredException)
        {
            return TraceExportResult.Create(
                TraceExportStatus.OverwriteConfirmationRequired,
                "The destination file already exists. Confirm replacement before overwriting.",
                destinationPath);
        }
        catch (UnauthorizedAccessException)
        {
            return TraceExportResult.Create(
                TraceExportStatus.AccessDenied,
                "Access denied while exporting the trace file. Any existing destination file was left unchanged.",
                destinationPath);
        }
        catch (SecurityException)
        {
            return TraceExportResult.Create(
                TraceExportStatus.AccessDenied,
                "Access denied while exporting the trace file. Any existing destination file was left unchanged.",
                destinationPath);
        }
        catch (FileNotFoundException)
        {
            return TraceExportResult.Create(
                TraceExportStatus.SourceMissing,
                "Source trace file was not found. Any existing destination file was left unchanged.",
                destinationPath);
        }
        catch (DirectoryNotFoundException)
        {
            return TraceExportResult.Create(
                TraceExportStatus.WriteFailed,
                "Destination directory was not found. Any existing destination file was left unchanged.",
                destinationPath);
        }
        catch (IOException ex)
        {
            return MapWriteIoException(ex, destinationPath);
        }
        catch (Exception)
        {
            return TraceExportResult.Create(
                TraceExportStatus.WriteFailed,
                "Export failed due to an unexpected error. Any existing destination file was left unchanged.",
                destinationPath);
        }
        finally
        {
            rangeHasher?.Dispose();
            DisposeStreamSafely(tempStream);
            if (!committed && tempPath is not null)
            {
                _exportFileSystem.DeleteTempFile(tempPath);
            }

            DisposeHandleSafely(sourceHandle);
        }
    }

    private TraceExportResult ExportCsvEvents(
        TraceExportRequest request,
        string destinationPath,
        Action<TraceExportProgress>? onProgress,
        CancellationToken cancellationToken)
    {
        IReadOnlyList<TraceExportEventRecord> ordered = SortBySourceOrder(request.FilteredEvents);
        Stream? tempStream = null;
        StreamWriter? writer = null;
        string? tempPath = null;
        bool committed = false;

        try
        {
            cancellationToken.ThrowIfCancellationRequested();
            tempStream = _exportFileSystem.CreateTempFile(destinationPath, out tempPath);
            writer = new StreamWriter(tempStream, TraceCsvFormatter.Utf8WithBom, _copyBufferSize, leaveOpen: true);

            writer.Write(TraceCsvFormatter.FormatHeader());
            for (int i = 0; i < ordered.Count; i++)
            {
                cancellationToken.ThrowIfCancellationRequested();
                writer.Write(TraceCsvFormatter.FormatRow(ordered[i]));
                if ((i + 1) % 64 == 0 || i + 1 == ordered.Count)
                {
                    writer.Flush();
                    onProgress?.Invoke(new TraceExportProgress(tempStream.Position, null, i + 1));
                }
            }

            writer.Flush();
            long bytesWritten = tempStream.Position;
            writer.Dispose();
            writer = null;
            FlushStream(tempStream);
            tempStream.Dispose();
            tempStream = null;

            cancellationToken.ThrowIfCancellationRequested();
            TraceExportAliasCheck finalAliasCheck = _exportFileSystem.CheckSourceAlias(
                destinationPath,
                request.SourceMetadata,
                openSourceHandle: null);
            if (finalAliasCheck == TraceExportAliasCheck.IsAlias)
            {
                return TraceExportResult.Create(
                    TraceExportStatus.SourceOverwriteBlocked,
                    "Cannot overwrite the source trace file or an alias pointing to it. Choose a different destination path.",
                    destinationPath);
            }

            if (finalAliasCheck == TraceExportAliasCheck.VerificationFailed)
            {
                return TraceExportResult.Create(
                    TraceExportStatus.AccessDenied,
                    "Cannot verify that the destination path is distinct from the source trace file. Choose a different path.",
                    destinationPath);
            }

            _exportFileSystem.CommitTempFile(tempPath, destinationPath, request.AllowOverwrite);
            committed = true;

            string suffix = request.SourceIsIncomplete ? " (from incomplete capture)" : string.Empty;
            string message = "Exported " + ordered.Count.ToString(CultureInfo.InvariantCulture) +
                             " filtered event(s) to CSV" + suffix + ".";
            return TraceExportResult.Completed(destinationPath, message, bytesWritten, eventCount: ordered.Count);
        }
        catch (OperationCanceledException)
        {
            return TraceExportResult.Create(
                TraceExportStatus.Canceled,
                "Export was canceled. Any existing destination file was left unchanged.",
                destinationPath);
        }
        catch (ExportOverwriteRequiredException)
        {
            return TraceExportResult.Create(
                TraceExportStatus.OverwriteConfirmationRequired,
                "The destination file already exists. Confirm replacement before overwriting.",
                destinationPath);
        }
        catch (UnauthorizedAccessException)
        {
            return TraceExportResult.Create(
                TraceExportStatus.AccessDenied,
                "Access denied while writing the CSV export file. Any existing destination file was left unchanged.",
                destinationPath);
        }
        catch (SecurityException)
        {
            return TraceExportResult.Create(
                TraceExportStatus.AccessDenied,
                "Access denied while writing the CSV export file. Any existing destination file was left unchanged.",
                destinationPath);
        }
        catch (DirectoryNotFoundException)
        {
            return TraceExportResult.Create(
                TraceExportStatus.WriteFailed,
                "Destination directory was not found. Any existing destination file was left unchanged.",
                destinationPath);
        }
        catch (IOException ex)
        {
            return MapWriteIoException(ex, destinationPath);
        }
        catch (Exception)
        {
            return TraceExportResult.Create(
                TraceExportStatus.WriteFailed,
                "Export failed due to an unexpected error. Any existing destination file was left unchanged.",
                destinationPath);
        }
        finally
        {
            DisposeWriterSafely(writer);
            DisposeStreamSafely(tempStream);
            if (!committed && tempPath is not null)
            {
                _exportFileSystem.DeleteTempFile(tempPath);
            }
        }
    }

    private TraceExportResult ExportSqlStatements(
        TraceExportRequest request,
        string destinationPath,
        Action<TraceExportProgress>? onProgress,
        CancellationToken cancellationToken)
    {
        IReadOnlyList<TraceExportEventRecord> ordered = SortBySourceOrder(request.FilteredEvents);
        IReadOnlyList<string> statements = TraceSqlFormatter.SelectStatements(ordered);

        Stream? tempStream = null;
        StreamWriter? writer = null;
        string? tempPath = null;
        bool committed = false;

        try
        {
            cancellationToken.ThrowIfCancellationRequested();
            tempStream = _exportFileSystem.CreateTempFile(destinationPath, out tempPath);
            writer = new StreamWriter(tempStream, TraceSqlFormatter.Utf8NoBom, _copyBufferSize, leaveOpen: true);

            if (statements.Count == 0)
            {
                writer.Write(TraceSqlFormatter.EmptyExportComment);
            }
            else
            {
                for (int i = 0; i < statements.Count; i++)
                {
                    cancellationToken.ThrowIfCancellationRequested();
                    if (i > 0)
                    {
                        writer.Write("\r\n\r\n");
                    }

                    writer.Write(TraceSqlFormatter.TerminateStatement(statements[i]));
                    if ((i + 1) % 64 == 0 || i + 1 == statements.Count)
                    {
                        writer.Flush();
                        onProgress?.Invoke(new TraceExportProgress(tempStream.Position, null, i + 1));
                    }
                }

                writer.Write("\r\n");
            }

            writer.Flush();
            long bytesWritten = tempStream.Position;
            writer.Dispose();
            writer = null;
            FlushStream(tempStream);
            tempStream.Dispose();
            tempStream = null;

            cancellationToken.ThrowIfCancellationRequested();
            TraceExportAliasCheck finalAliasCheck = _exportFileSystem.CheckSourceAlias(
                destinationPath,
                request.SourceMetadata,
                openSourceHandle: null);
            if (finalAliasCheck == TraceExportAliasCheck.IsAlias)
            {
                return TraceExportResult.Create(
                    TraceExportStatus.SourceOverwriteBlocked,
                    "Cannot overwrite the source trace file or an alias pointing to it. Choose a different destination path.",
                    destinationPath);
            }

            if (finalAliasCheck == TraceExportAliasCheck.VerificationFailed)
            {
                return TraceExportResult.Create(
                    TraceExportStatus.AccessDenied,
                    "Cannot verify that the destination path is distinct from the source trace file. Choose a different path.",
                    destinationPath);
            }

            _exportFileSystem.CommitTempFile(tempPath, destinationPath, request.AllowOverwrite);
            committed = true;

            string suffix = request.SourceIsIncomplete ? " (from incomplete capture)" : string.Empty;
            string message = "Exported " + statements.Count.ToString(CultureInfo.InvariantCulture) +
                             " SQL statement(s)" + suffix + ".";
            return TraceExportResult.Completed(
                destinationPath,
                message,
                bytesWritten,
                eventCount: ordered.Count,
                sqlStatementCount: statements.Count);
        }
        catch (OperationCanceledException)
        {
            return TraceExportResult.Create(
                TraceExportStatus.Canceled,
                "Export was canceled. Any existing destination file was left unchanged.",
                destinationPath);
        }
        catch (ExportOverwriteRequiredException)
        {
            return TraceExportResult.Create(
                TraceExportStatus.OverwriteConfirmationRequired,
                "The destination file already exists. Confirm replacement before overwriting.",
                destinationPath);
        }
        catch (UnauthorizedAccessException)
        {
            return TraceExportResult.Create(
                TraceExportStatus.AccessDenied,
                "Access denied while writing the SQL export file. Any existing destination file was left unchanged.",
                destinationPath);
        }
        catch (SecurityException)
        {
            return TraceExportResult.Create(
                TraceExportStatus.AccessDenied,
                "Access denied while writing the SQL export file. Any existing destination file was left unchanged.",
                destinationPath);
        }
        catch (DirectoryNotFoundException)
        {
            return TraceExportResult.Create(
                TraceExportStatus.WriteFailed,
                "Destination directory was not found. Any existing destination file was left unchanged.",
                destinationPath);
        }
        catch (IOException ex)
        {
            return MapWriteIoException(ex, destinationPath);
        }
        catch (Exception)
        {
            return TraceExportResult.Create(
                TraceExportStatus.WriteFailed,
                "Export failed due to an unexpected error. Any existing destination file was left unchanged.",
                destinationPath);
        }
        finally
        {
            DisposeWriterSafely(writer);
            DisposeStreamSafely(tempStream);
            if (!committed && tempPath is not null)
            {
                _exportFileSystem.DeleteTempFile(tempPath);
            }
        }
    }

    private static TraceExportResult? ValidateSourceHandle(
        ITraceFileHandle handle,
        TraceExportSourceMetadata metadata,
        string destinationPath)
    {
        long length;
        try
        {
            length = handle.Length;
        }
        catch (Exception)
        {
            return TraceExportResult.Create(
                TraceExportStatus.SourceUnsafe,
                "Could not verify the source trace file length. Any existing destination file was left unchanged.",
                destinationPath);
        }

        if (length < 0)
        {
            return TraceExportResult.Create(
                TraceExportStatus.SourceUnsafe,
                "Source trace file reported an invalid length.",
                destinationPath);
        }

        if (metadata.HasBoundFile)
        {
            TraceFileIdentity? currentRawIdentity = handle.Identity;
            TraceExportFileIdentity? currentIdentity = currentRawIdentity.HasValue
                ? new TraceExportFileIdentity(
                    currentRawIdentity.Value.VolumeSerialNumber,
                    currentRawIdentity.Value.FileId,
                    currentRawIdentity.Value.CreationTimeUtcTicks)
                : (TraceExportFileIdentity?)null;

            if (IsIdentityMismatch(metadata.BoundIdentity, currentIdentity))
            {
                return TraceExportResult.Create(
                    TraceExportStatus.SourceReplaced,
                    "Source trace file was replaced by a different file. Refusing to export mismatched bytes.",
                    destinationPath);
            }
        }

        if (length < metadata.EndOffset)
        {
            return TraceExportResult.Create(
                TraceExportStatus.SourceTruncated,
                "Source trace file was truncated below the expected byte offset. Refusing to export incomplete or wrong bytes.",
                destinationPath);
        }

        if (metadata.PrefixHash is not null && metadata.PrefixLength > 0)
        {
            if (handle.TryComputeRangeHash(0, metadata.PrefixLength, out byte[]? actualPrefix))
            {
                if (actualPrefix is null || !BytesEqual(metadata.PrefixHash, actualPrefix))
                {
                    return TraceExportResult.Create(
                        TraceExportStatus.SourceReplaced,
                        "Source trace file header changed since load/capture. Refusing to export mismatched bytes.",
                        destinationPath);
                }
            }
        }

        if (metadata.AnchorHash is not null && metadata.AnchorLength > 0)
        {
            if (handle.TryComputeRangeHash(metadata.AnchorOffset, metadata.AnchorLength, out byte[]? actualAnchor))
            {
                if (actualAnchor is null || !BytesEqual(metadata.AnchorHash, actualAnchor))
                {
                    return TraceExportResult.Create(
                        TraceExportStatus.SourceTruncated,
                        "Source trace file content changed since load/capture. Refusing to export mismatched bytes.",
                        destinationPath);
                }
            }
        }

        return null;
    }

    private static IReadOnlyList<TraceExportEventRecord> SortBySourceOrder(
        IReadOnlyList<TraceExportEventRecord> events)
    {
        if (events.Count <= 1)
        {
            return events;
        }

        bool alreadyOrdered = true;
        for (int i = 1; i < events.Count; i++)
        {
            if (events[i].Sequence < events[i - 1].Sequence)
            {
                alreadyOrdered = false;
                break;
            }
        }

        if (alreadyOrdered)
        {
            return events;
        }

        return events.OrderBy(static e => e.Sequence).ToArray();
    }

    private static TraceExportStatus ClassifyDiscontinuityStatus(string? reason)
    {
        if (string.IsNullOrWhiteSpace(reason))
        {
            return TraceExportStatus.SourceUnsafe;
        }

        if (reason!.IndexOf("replaced", StringComparison.OrdinalIgnoreCase) >= 0)
        {
            return TraceExportStatus.SourceReplaced;
        }

        if (reason.IndexOf("truncated", StringComparison.OrdinalIgnoreCase) >= 0 ||
            reason.IndexOf("changed", StringComparison.OrdinalIgnoreCase) >= 0)
        {
            return TraceExportStatus.SourceTruncated;
        }

        if (reason.IndexOf("no longer present", StringComparison.OrdinalIgnoreCase) >= 0 ||
            reason.IndexOf("not found", StringComparison.OrdinalIgnoreCase) >= 0 ||
            reason.IndexOf("missing", StringComparison.OrdinalIgnoreCase) >= 0)
        {
            return TraceExportStatus.SourceMissing;
        }

        return TraceExportStatus.SourceUnsafe;
    }

    private static TraceExportResult MapSourceOpenFailure(TraceFileOpenResult openResult, string destinationPath)
    {
        TraceExportStatus status = openResult.Status switch
        {
            TraceFileOpenStatus.FileNotYetCreated or TraceFileOpenStatus.Missing => TraceExportStatus.SourceMissing,
            TraceFileOpenStatus.AccessDenied => TraceExportStatus.AccessDenied,
            TraceFileOpenStatus.NotAFile => TraceExportStatus.SourceReplaced,
            TraceFileOpenStatus.InvalidPath => TraceExportStatus.SourceUnsafe,
            _ => TraceExportStatus.Unavailable
        };

        string message = status switch
        {
            TraceExportStatus.SourceMissing =>
                "Source trace file is no longer available. Any existing destination file was left unchanged.",
            TraceExportStatus.SourceReplaced =>
                "Source trace path no longer points to the original file. Refusing to export.",
            TraceExportStatus.AccessDenied =>
                "Access denied while reading the source trace file. Any existing destination file was left unchanged.",
            _ =>
                "Could not read the source trace file. Any existing destination file was left unchanged."
        };

        return TraceExportResult.Create(status, message, destinationPath);
    }

    private static TraceExportResult MapWriteIoException(IOException exception, string destinationPath)
    {
        if ((exception.HResult & HResultWin32FacilityMask) != HResultWin32Facility)
        {
            return TraceExportResult.Create(
                TraceExportStatus.WriteFailed,
                "Could not write the export file due to an I/O error. Any existing destination file was left unchanged.",
                destinationPath);
        }

        int win32Code = exception.HResult & 0xFFFF;
        return win32Code switch
        {
            5 => TraceExportResult.Create(
                TraceExportStatus.AccessDenied,
                "Access denied while writing the export file. Any existing destination file was left unchanged.",
                destinationPath),
            32 or 33 => TraceExportResult.Create(
                TraceExportStatus.WriteFailed,
                "The destination file is currently in use by another process. Existing file was left unchanged.",
                destinationPath),
            39 or 112 => TraceExportResult.Create(
                TraceExportStatus.WriteFailed,
                "Insufficient disk space to write the export file. Any existing destination file was left unchanged.",
                destinationPath),
            123 or 161 or 206 => TraceExportResult.Create(
                TraceExportStatus.InvalidPath,
                "The destination file path is not valid.",
                destinationPath),
            _ => TraceExportResult.Create(
                TraceExportStatus.WriteFailed,
                "Could not write the export file due to an I/O error. Any existing destination file was left unchanged.",
                destinationPath)
        };
    }

    private static bool IsIdentityMismatch(TraceExportFileIdentity? bound, TraceExportFileIdentity? current)
    {
        if (!bound.HasValue && !current.HasValue)
        {
            return false;
        }

        if (bound.HasValue != current.HasValue)
        {
            return true;
        }

        return !bound!.Value.MatchesSameFile(current!.Value);
    }

    private static bool BytesEqual(byte[] left, byte[] right)
    {
        if (left.Length != right.Length)
        {
            return false;
        }

        for (int i = 0; i < left.Length; i++)
        {
            if (left[i] != right[i])
            {
                return false;
            }
        }

        return true;
    }

    private static void FlushStream(Stream stream)
    {
        if (stream is FileStream fileStream)
        {
            fileStream.Flush(flushToDisk: true);
        }
        else
        {
            stream.Flush();
        }
    }

    private static void DisposeWriterSafely(StreamWriter? writer)
    {
        if (writer is null)
        {
            return;
        }

        try
        {
            writer.Dispose();
        }
        catch
        {
        }
    }

    private static void DisposeStreamSafely(Stream? stream)
    {
        if (stream is null)
        {
            return;
        }

        try
        {
            stream.Dispose();
        }
        catch
        {
        }
    }

    private static void DisposeHandleSafely(ITraceFileHandle? handle)
    {
        if (handle is null)
        {
            return;
        }

        try
        {
            handle.Dispose();
        }
        catch
        {
        }
    }
}

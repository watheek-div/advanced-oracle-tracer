using System;
using System.IO;
using System.Runtime.InteropServices;
using System.Security;
using System.Text;
using Microsoft.Win32.SafeHandles;
using OracleTracer.Paths;
using OracleTracer.Reading;
using OracleTracer.Tracing;

namespace OracleTracer.Export;

public enum TraceExportAliasCheck
{
    Distinct = 0,
    IsAlias = 1,
    VerificationFailed = 2
}

public interface ITraceExportFileSystem
{
    bool FileExists(string path);

    bool DirectoryExists(string path);

    TraceExportAliasCheck CheckSourceAlias(
        string destinationPath,
        TraceExportSourceMetadata? source,
        ITraceFileHandle? openSourceHandle);

    Stream CreateTempFile(string destinationPath, out string tempPath);

    void CommitTempFile(string tempPath, string destinationPath, bool allowOverwrite);

    void DeleteTempFile(string tempPath);
}

internal sealed class ExportOverwriteRequiredException : IOException
{
    public ExportOverwriteRequiredException()
        : base("Destination file already exists and replacement was not confirmed.")
    {
    }
}

public sealed class FileSystemTraceExportFileSystem : ITraceExportFileSystem
{
    private const uint FileShareRead = 0x00000001;
    private const uint FileShareWrite = 0x00000002;
    private const uint FileShareDelete = 0x00000004;
    private const uint OpenExisting = 3;
    private const uint FileFlagBackupSemantics = 0x02000000;
    private const uint VolumeNameDos = 0x0;
    private const int TempBufferSize = 32 * 1024;
    private const int HResultWin32FacilityMask = unchecked((int)0xFFFF0000);
    private const int HResultWin32Facility = unchecked((int)0x80070000);
    private const int Win32ErrorFileExists = 80;
    private const int Win32ErrorAlreadyExists = 183;

    public bool FileExists(string path) => !string.IsNullOrWhiteSpace(path) && File.Exists(path);

    public bool DirectoryExists(string path) => !string.IsNullOrWhiteSpace(path) && Directory.Exists(path);

    public TraceExportAliasCheck CheckSourceAlias(
        string destinationPath,
        TraceExportSourceMetadata? source,
        ITraceFileHandle? openSourceHandle)
    {
        if (source is null || string.IsNullOrWhiteSpace(destinationPath))
        {
            return TraceExportAliasCheck.Distinct;
        }

        string? destCanonical = NormalizePathForComparison(destinationPath);
        string? sourceResolvedCanonical = NormalizePathForComparison(source.ResolvedPath);
        string? sourceOriginalCanonical = !string.IsNullOrWhiteSpace(source.OriginalPath) &&
                                          LooksLikeWindowsPath(source.OriginalPath)
            ? NormalizePathForComparison(source.OriginalPath)
            : null;

        if (destCanonical is not null &&
            (EqualsOrdinalIgnoreCase(destCanonical, sourceResolvedCanonical) ||
             EqualsOrdinalIgnoreCase(destCanonical, sourceOriginalCanonical)))
        {
            return TraceExportAliasCheck.IsAlias;
        }

        string? sourceFinalPath = TryResolveFinalPathByHandle(source.ResolvedPath);
        if (destCanonical is not null && EqualsOrdinalIgnoreCase(destCanonical, sourceFinalPath))
        {
            return TraceExportAliasCheck.IsAlias;
        }

        TraceExportFileIdentity? sourceIdentity = source.BoundIdentity;
        if (openSourceHandle?.Identity is { } openId)
        {
            sourceIdentity = new TraceExportFileIdentity(
                openId.VolumeSerialNumber,
                openId.FileId,
                openId.CreationTimeUtcTicks);
        }

        string inspectPath = StripDevicePrefix(destinationPath.Trim());
        string fullInspectPath;
        try
        {
            fullInspectPath = Path.GetFullPath(inspectPath);
        }
        catch (Exception ex) when (ex is ArgumentException || ex is NotSupportedException || ex is PathTooLongException)
        {
            return TraceExportAliasCheck.Distinct;
        }

        // Compare file handle identity and final NT path if destination already exists as a file.
        try
        {
            using var destStream = new FileStream(
                fullInspectPath,
                FileMode.Open,
                FileAccess.Read,
                FileShare.ReadWrite | FileShare.Delete,
                4096,
                useAsync: false);

            TraceExportFileIdentity? destIdentity = TryReadFileIdentity(destStream.SafeFileHandle);
            if (destIdentity.HasValue && sourceIdentity.HasValue &&
                destIdentity.Value.MatchesSameFileIgnoreCreation(sourceIdentity.Value))
            {
                return TraceExportAliasCheck.IsAlias;
            }

            if (destIdentity.HasValue && source.ResolvedPath.Length > 0 && !sourceIdentity.HasValue)
            {
                TraceExportFileIdentity? liveSourceIdentity = TryReadPathIdentity(source.ResolvedPath);
                if (liveSourceIdentity.HasValue &&
                    destIdentity.Value.MatchesSameFileIgnoreCreation(liveSourceIdentity.Value))
                {
                    return TraceExportAliasCheck.IsAlias;
                }
            }

            string? destFinalPath = TryGetFinalPathName(destStream.SafeFileHandle);
            if (destFinalPath is not null &&
                (EqualsOrdinalIgnoreCase(destFinalPath, sourceFinalPath) ||
                 EqualsOrdinalIgnoreCase(destFinalPath, sourceResolvedCanonical) ||
                 EqualsOrdinalIgnoreCase(destFinalPath, sourceOriginalCanonical)))
            {
                return TraceExportAliasCheck.IsAlias;
            }

            return TraceExportAliasCheck.Distinct;
        }
        catch (FileNotFoundException)
        {
            // Destination file does not exist yet; check parent directory alias below.
        }
        catch (DirectoryNotFoundException)
        {
            return TraceExportAliasCheck.Distinct;
        }
        catch (UnauthorizedAccessException)
        {
            if (DirectoryExists(fullInspectPath))
            {
                return TraceExportAliasCheck.Distinct;
            }

            return TraceExportAliasCheck.VerificationFailed;
        }
        catch (SecurityException)
        {
            return TraceExportAliasCheck.VerificationFailed;
        }
        catch (IOException)
        {
            if (DirectoryExists(fullInspectPath))
            {
                return TraceExportAliasCheck.Distinct;
            }

            return TraceExportAliasCheck.VerificationFailed;
        }
        catch (Exception ex) when (ex is ArgumentException || ex is NotSupportedException)
        {
            return TraceExportAliasCheck.Distinct;
        }

        // Check parent directory final path + leaf name to catch junctions/symlinks/subst/UNC loopback even when file does not exist yet.
        string? destParentCombined = TryResolveParentFinalPlusLeaf(fullInspectPath);
        if (destParentCombined is not null)
        {
            string? sourceParentCombined = sourceFinalPath ?? TryResolveParentFinalPlusLeaf(source.ResolvedPath);
            if (EqualsOrdinalIgnoreCase(destParentCombined, sourceParentCombined) ||
                EqualsOrdinalIgnoreCase(destParentCombined, sourceResolvedCanonical) ||
                EqualsOrdinalIgnoreCase(destParentCombined, sourceOriginalCanonical))
            {
                return TraceExportAliasCheck.IsAlias;
            }
        }

        return TraceExportAliasCheck.Distinct;
    }

    public Stream CreateTempFile(string destinationPath, out string tempPath)
    {
        string? destDirectory = Path.GetDirectoryName(destinationPath);
        if (string.IsNullOrWhiteSpace(destDirectory) || !Directory.Exists(destDirectory))
        {
            throw new DirectoryNotFoundException("Destination directory was not found.");
        }

        tempPath = Path.Combine(destDirectory, ".aot-export-" + Guid.NewGuid().ToString("N") + ".tmp");
        return new FileStream(
            tempPath,
            FileMode.CreateNew,
            FileAccess.Write,
            FileShare.None,
            TempBufferSize,
            useAsync: false);
    }

    public void CommitTempFile(string tempPath, string destinationPath, bool allowOverwrite)
    {
        if (!allowOverwrite)
        {
            if (File.Exists(destinationPath))
            {
                throw new ExportOverwriteRequiredException();
            }

            MoveWithoutOverwrite(tempPath, destinationPath);
            return;
        }

        if (File.Exists(destinationPath))
        {
            FileAttributes attrs = File.GetAttributes(destinationPath);
            if ((attrs & FileAttributes.Directory) == FileAttributes.Directory)
            {
                throw new IOException("Destination path points to a directory.");
            }

            File.Replace(tempPath, destinationPath, destinationBackupFileName: null, ignoreMetadataErrors: true);
            return;
        }

        MoveWithoutOverwrite(tempPath, destinationPath);
    }

    private static void MoveWithoutOverwrite(string tempPath, string destinationPath)
    {
        try
        {
            File.Move(tempPath, destinationPath);
        }
        catch (IOException ex) when (IsAlreadyExistsIoException(ex) || File.Exists(destinationPath))
        {
            if (Directory.Exists(destinationPath))
            {
                throw;
            }

            throw new ExportOverwriteRequiredException();
        }
    }

    private static bool IsAlreadyExistsIoException(IOException exception)
    {
        if ((exception.HResult & HResultWin32FacilityMask) != HResultWin32Facility)
        {
            return false;
        }

        int win32Code = exception.HResult & 0xFFFF;
        return win32Code == Win32ErrorFileExists || win32Code == Win32ErrorAlreadyExists;
    }

    public void DeleteTempFile(string tempPath)
    {
        if (string.IsNullOrWhiteSpace(tempPath))
        {
            return;
        }

        try
        {
            if (File.Exists(tempPath))
            {
                File.Delete(tempPath);
            }
        }
        catch
        {
            // Ignore temp cleanup errors to preserve original cancellation or write failure result.
        }
    }

    internal static string? NormalizePathForComparison(string? rawPath)
    {
        if (string.IsNullOrWhiteSpace(rawPath))
        {
            return null;
        }

        string candidate = rawPath!.Trim();
        if (candidate.Length == 0)
        {
            return null;
        }

        candidate = StripDevicePrefix(candidate);
        candidate = candidate.Replace('/', '\\');

        string full;
        try
        {
            full = Path.GetFullPath(candidate);
        }
        catch (Exception ex) when (ex is ArgumentException || ex is NotSupportedException || ex is PathTooLongException)
        {
            return null;
        }

        full = StripDevicePrefix(full);
        full = TrimTrailingDotsAndSpacesFromFileName(full);
        string? expanded = TryGetLongPathName(full);
        if (!string.IsNullOrEmpty(expanded))
        {
            full = StripDevicePrefix(expanded!);
            full = TrimTrailingDotsAndSpacesFromFileName(full);
        }

        return full.TrimEnd('\\');
    }

    private static bool LooksLikeWindowsPath(string path)
    {
        string trimmed = StripDevicePrefix(path.Trim());
        if (trimmed.Length >= 2 &&
            ((trimmed[0] >= 'A' && trimmed[0] <= 'Z') || (trimmed[0] >= 'a' && trimmed[0] <= 'z')) &&
            trimmed[1] == ':')
        {
            return true;
        }

        return trimmed.StartsWith(@"\\", StringComparison.Ordinal);
    }

    private static string StripDevicePrefix(string path)
    {
        if (path.StartsWith(@"\\?\UNC\", StringComparison.OrdinalIgnoreCase) ||
            path.StartsWith(@"//?/UNC/", StringComparison.OrdinalIgnoreCase))
        {
            return @"\\" + path.Substring(8);
        }

        if (path.StartsWith(@"\\?\", StringComparison.Ordinal) ||
            path.StartsWith(@"\\.\", StringComparison.Ordinal) ||
            path.StartsWith(@"//?/", StringComparison.Ordinal) ||
            path.StartsWith(@"//./", StringComparison.Ordinal))
        {
            return path.Substring(4);
        }

        return path;
    }

    private static string TrimTrailingDotsAndSpacesFromFileName(string fullPath)
    {
        int lastSep = fullPath.LastIndexOf('\\');
        if (lastSep < 0 || lastSep == fullPath.Length - 1)
        {
            return fullPath;
        }

        string dir = fullPath.Substring(0, lastSep + 1);
        string leaf = fullPath.Substring(lastSep + 1).TrimEnd(' ', '.');
        return leaf.Length == 0 ? fullPath : dir + leaf;
    }

    private static bool EqualsOrdinalIgnoreCase(string? left, string? right) =>
        left is not null && right is not null && string.Equals(left, right, StringComparison.OrdinalIgnoreCase);

    private static TraceExportFileIdentity? TryReadPathIdentity(string path)
    {
        try
        {
            using var stream = new FileStream(
                path,
                FileMode.Open,
                FileAccess.Read,
                FileShare.ReadWrite | FileShare.Delete,
                4096,
                useAsync: false);
            return TryReadFileIdentity(stream.SafeFileHandle);
        }
        catch
        {
            return null;
        }
    }

    private static string? TryResolveFinalPathByHandle(string path)
    {
        if (string.IsNullOrWhiteSpace(path) || !LooksLikeWindowsPath(path))
        {
            return null;
        }

        try
        {
            using var handle = CreateFileW(
                path,
                0,
                FileShareRead | FileShareWrite | FileShareDelete,
                IntPtr.Zero,
                OpenExisting,
                FileFlagBackupSemantics,
                IntPtr.Zero);
            if (handle.IsInvalid)
            {
                return null;
            }

            return TryGetFinalPathName(handle);
        }
        catch
        {
            return null;
        }
    }

    private static string? TryResolveParentFinalPlusLeaf(string fullPath)
    {
        if (string.IsNullOrWhiteSpace(fullPath))
        {
            return null;
        }

        string? parentDir;
        string? leaf;
        try
        {
            parentDir = Path.GetDirectoryName(fullPath);
            leaf = Path.GetFileName(fullPath);
        }
        catch
        {
            return null;
        }

        if (string.IsNullOrWhiteSpace(parentDir) || string.IsNullOrWhiteSpace(leaf))
        {
            return null;
        }

        string? parentFinal = TryResolveFinalPathByHandle(parentDir!);
        if (parentFinal is null)
        {
            return null;
        }

        string cleanLeaf = leaf!.TrimEnd(' ', '.');
        return cleanLeaf.Length == 0
            ? null
            : parentFinal.TrimEnd('\\') + "\\" + cleanLeaf;
    }

    private static string? TryGetLongPathName(string path)
    {
        try
        {
            var buffer = new StringBuilder(Math.Max(260, path.Length + 64));
            uint length = GetLongPathNameW(path, buffer, (uint)buffer.Capacity);
            if (length == 0)
            {
                return null;
            }

            if (length >= buffer.Capacity)
            {
                buffer = new StringBuilder((int)length + 1);
                length = GetLongPathNameW(path, buffer, (uint)buffer.Capacity);
                if (length == 0 || length >= buffer.Capacity)
                {
                    return null;
                }
            }

            return buffer.ToString();
        }
        catch
        {
            return null;
        }
    }

    private static string? TryGetFinalPathName(SafeFileHandle? handle)
    {
        if (handle is null || handle.IsInvalid || handle.IsClosed)
        {
            return null;
        }

        try
        {
            var buffer = new StringBuilder(260);
            uint length = GetFinalPathNameByHandleW(handle, buffer, (uint)buffer.Capacity, VolumeNameDos);
            if (length == 0)
            {
                return null;
            }

            if (length >= buffer.Capacity)
            {
                buffer = new StringBuilder((int)length + 1);
                length = GetFinalPathNameByHandleW(handle, buffer, (uint)buffer.Capacity, VolumeNameDos);
                if (length == 0 || length >= buffer.Capacity)
                {
                    return null;
                }
            }

            string result = StripDevicePrefix(buffer.ToString());
            return result.TrimEnd('\\');
        }
        catch
        {
            return null;
        }
    }

    private static TraceExportFileIdentity? TryReadFileIdentity(SafeFileHandle? handle)
    {
        if (handle is null || handle.IsInvalid || handle.IsClosed)
        {
            return null;
        }

        if (!GetFileInformationByHandle(handle, out ByHandleFileInformation info))
        {
            return null;
        }

        ulong fileId = ((ulong)info.FileIndexHigh << 32) | info.FileIndexLow;
        long rawTicks = ((long)info.CreationTime.HighDateTime << 32) | info.CreationTime.LowDateTime;
        long? creationTicks = null;
        if (rawTicks > 0)
        {
            try
            {
                creationTicks = DateTime.FromFileTimeUtc(rawTicks).Ticks;
            }
            catch (ArgumentOutOfRangeException)
            {
                creationTicks = null;
            }
        }

        return new TraceExportFileIdentity(info.VolumeSerialNumber, fileId, creationTicks);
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

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern uint GetFinalPathNameByHandleW(
        SafeFileHandle hFile,
        StringBuilder lpszFilePath,
        uint cchFilePath,
        uint dwFlags);

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern uint GetLongPathNameW(
        string lpszShortPath,
        StringBuilder lpszLongPath,
        uint cchBuffer);

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern SafeFileHandle CreateFileW(
        string lpFileName,
        uint dwDesiredAccess,
        uint dwShareMode,
        IntPtr lpSecurityAttributes,
        uint dwCreationDisposition,
        uint dwFlagsAndAttributes,
        IntPtr hTemplateFile);
}

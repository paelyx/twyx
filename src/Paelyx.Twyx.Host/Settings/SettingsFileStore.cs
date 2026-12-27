using System.Globalization;
using System.Runtime.InteropServices;
using Microsoft.Win32.SafeHandles;

namespace Paelyx.Twyx.Host.Settings;

internal sealed class SettingsFileStore
{
    public static SettingsFileStore Default { get; } = new();

    private readonly Func<string, bool> _fileExists;
    private readonly Action<string> _createDirectory;
    private readonly Func<string, byte[]> _readAllBytes;
    private readonly bool _hasCustomReadAllBytes;
    private readonly Action<string, byte[]> _writeTempFile;
    private readonly Action<string, string> _moveNewFile;
    private readonly Action<string, string> _replaceExistingFile;
    private readonly Action<string> _deleteFile;
    private readonly Action<string>? _beforeReplace;

    internal SettingsFileStore(
        Func<string, bool>? fileExists = null,
        Action<string>? createDirectory = null,
        Func<string, byte[]>? readAllBytes = null,
        Action<string, byte[]>? writeTempFile = null,
        Action<string, string>? moveNewFile = null,
        Action<string, string>? replaceExistingFile = null,
        Action<string>? deleteFile = null,
        Action<string>? beforeReplace = null)
    {
        _fileExists = fileExists ?? File.Exists;
        _createDirectory = createDirectory ?? (dir => Directory.CreateDirectory(dir));
        _hasCustomReadAllBytes = readAllBytes is not null;
        _readAllBytes = readAllBytes ?? File.ReadAllBytes;
        _writeTempFile = writeTempFile ?? WriteAndFlushFile;
        _moveNewFile = moveNewFile ?? ((src, dst) => File.Move(src, dst, overwrite: false));
        _replaceExistingFile = replaceExistingFile ?? ((src, dst) => File.Move(src, dst, overwrite: true));
        _deleteFile = deleteFile ?? File.Delete;
        _beforeReplace = beforeReplace;
    }

    public bool TryEnsureSettingsFileExists(string path, byte[] defaultBytes, out string? error)
    {
        error = null;
        if (_fileExists(path))
            return true;

        var tempPath = CreateTempPath(path);
        try
        {
            var directory = Path.GetDirectoryName(path);
            if (!string.IsNullOrEmpty(directory))
                _createDirectory(directory);

            _writeTempFile(tempPath, defaultBytes);
            _moveNewFile(tempPath, path);
            return true;
        }
        catch (IOException) when (_fileExists(path))
        {
            TryDeleteQuietly(tempPath);
            // Another instance created the file concurrently.
            return true;
        }
        catch (UnauthorizedAccessException)
        {
            TryDeleteQuietly(tempPath);
            error = "Access denied while creating settings file.";
            return false;
        }
        catch (Exception ex) when (ex is IOException or NotSupportedException or ArgumentException)
        {
            TryDeleteQuietly(tempPath);
            error = FormatEnglishIoReason("create", ex);
            return false;
        }
    }

    public bool TryCreateNewAtomically(string path, byte[] content, out string? error)
    {
        var tempPath = CreateTempPath(path);
        try
        {
            var directory = Path.GetDirectoryName(path);
            if (!string.IsNullOrEmpty(directory))
                _createDirectory(directory);

            _writeTempFile(tempPath, content);
            _moveNewFile(tempPath, path);
            error = null;
            return true;
        }
        catch (UnauthorizedAccessException)
        {
            TryDeleteQuietly(tempPath);
            error = "Access denied while creating settings file.";
            return false;
        }
        catch (IOException ex) when (_fileExists(path))
        {
            TryDeleteQuietly(tempPath);
            error = FormatEnglishIoReason("create", ex, "The settings file was created concurrently by another process.");
            return false;
        }
        catch (Exception ex) when (ex is IOException or NotSupportedException or ArgumentException)
        {
            TryDeleteQuietly(tempPath);
            error = FormatEnglishIoReason("create", ex);
            return false;
        }
    }

    public bool TryUpdateExistingAtomically(
        string path,
        Func<byte[], (bool Succeeded, byte[]? UpdatedBytes, string? Error)> transform,
        out bool notFound,
        out string? stage,
        out string? error,
        out string? remediation)
    {
        notFound = false;
        stage = null;
        error = null;
        remediation = null;

        FileStream? lockStream = null;
        string? tempPath = null;
        try
        {
            byte[] originalBytes;
            FileIdentity? originalIdentity = null;

            try
            {
                if (!_hasCustomReadAllBytes)
                {
                    // Hold an exclusive handle (no write/delete sharing) during read, transform, and temp staging
                    // so concurrent in-place edits, deletes, and atomic-replacing editors cannot race with us.
                    lockStream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.None);
                    originalIdentity = TryGetFileIdentity(lockStream.SafeFileHandle);
                    originalBytes = ReadAllBytesFromStream(lockStream);
                }
                else
                {
                    originalBytes = _readAllBytes(path);
                }
            }
            catch (Exception ex) when (ex is FileNotFoundException or DirectoryNotFoundException)
            {
                notFound = true;
                return false;
            }
            catch (UnauthorizedAccessException)
            {
                stage = "read settings file";
                error = "Access denied while reading settings file.";
                remediation = "Verify file permissions or close programs locking the file, then retry 'twyx --reset-keybindings'.";
                return false;
            }
            catch (Exception ex) when (ex is IOException or NotSupportedException or ArgumentException)
            {
                stage = "read settings file";
                error = FormatEnglishIoReason("read", ex);
                remediation = "Verify file permissions or close programs locking the file, then retry 'twyx --reset-keybindings'.";
                return false;
            }

            var (transformed, updatedBytes, parseError) = transform(originalBytes);
            if (!transformed || updatedBytes is null)
            {
                stage = "parse settings file";
                error = parseError ?? "Failed to parse settings file.";
                remediation = "Fix the JSON syntax, duplicate properties, or schemaVersion in the settings file, or move/delete the file and re-run 'twyx --reset-keybindings' to recreate defaults.";
                return false;
            }

            if (updatedBytes.AsSpan().SequenceEqual(originalBytes))
                return true;

            tempPath = CreateTempPath(path);
            try
            {
                var directory = Path.GetDirectoryName(path);
                if (!string.IsNullOrEmpty(directory))
                    _createDirectory(directory);

                _writeTempFile(tempPath, updatedBytes);
            }
            catch (UnauthorizedAccessException)
            {
                TryDeleteQuietly(tempPath);
                stage = "write settings file";
                error = "Access denied while replacing settings file.";
                remediation = "Verify file permissions and disk space, then retry 'twyx --reset-keybindings'.";
                return false;
            }
            catch (Exception ex) when (ex is IOException or NotSupportedException or ArgumentException)
            {
                TryDeleteQuietly(tempPath);
                stage = "write settings file";
                error = FormatEnglishIoReason("replace", ex);
                remediation = "Verify file permissions and disk space, then retry 'twyx --reset-keybindings'.";
                return false;
            }

            lockStream?.Dispose();
            lockStream = null;

            _beforeReplace?.Invoke(path);

            if (!VerifyTargetUnchanged(path, originalBytes, originalIdentity, out var conflictError))
            {
                TryDeleteQuietly(tempPath);
                stage = "write settings file";
                error = conflictError;
                remediation = "Close any editor or sync tool modifying settings.json and retry 'twyx --reset-keybindings'.";
                return false;
            }

            try
            {
                _replaceExistingFile(tempPath, path);
                tempPath = null;
                return true;
            }
            catch (UnauthorizedAccessException)
            {
                stage = "write settings file";
                error = "Access denied while replacing settings file.";
                remediation = "Verify file permissions and disk space, then retry 'twyx --reset-keybindings'.";
                return false;
            }
            catch (Exception ex) when (ex is IOException or NotSupportedException or ArgumentException)
            {
                stage = "write settings file";
                error = FormatEnglishIoReason("replace", ex);
                remediation = "Verify file permissions and disk space, then retry 'twyx --reset-keybindings'.";
                return false;
            }
        }
        finally
        {
            lockStream?.Dispose();
            if (tempPath is not null)
                TryDeleteQuietly(tempPath);
        }
    }

    public bool TryReplaceAtomically(string path, byte[] content, out string? error)
    {
        var tempPath = CreateTempPath(path);
        try
        {
            var directory = Path.GetDirectoryName(path);
            if (!string.IsNullOrEmpty(directory))
                _createDirectory(directory);

            _writeTempFile(tempPath, content);
            _replaceExistingFile(tempPath, path);
            error = null;
            return true;
        }
        catch (UnauthorizedAccessException)
        {
            TryDeleteQuietly(tempPath);
            error = "Access denied while replacing settings file.";
            return false;
        }
        catch (Exception ex) when (ex is IOException or NotSupportedException or ArgumentException)
        {
            TryDeleteQuietly(tempPath);
            error = FormatEnglishIoReason("replace", ex);
            return false;
        }
    }

    public bool TryReadBytes(string path, out byte[]? bytes, out bool notFound, out string? error)
    {
        try
        {
            bytes = _readAllBytes(path);
            notFound = false;
            error = null;
            return true;
        }
        catch (Exception ex) when (ex is FileNotFoundException or DirectoryNotFoundException)
        {
            bytes = null;
            notFound = true;
            error = null;
            return false;
        }
        catch (UnauthorizedAccessException)
        {
            bytes = null;
            notFound = false;
            error = "Access denied while reading settings file.";
            return false;
        }
        catch (Exception ex) when (ex is IOException or NotSupportedException or ArgumentException)
        {
            bytes = null;
            notFound = false;
            error = FormatEnglishIoReason("read", ex);
            return false;
        }
    }

    private static string CreateTempPath(string targetPath)
    {
        var directory = Path.GetDirectoryName(targetPath);
        var fileName = $"{Path.GetFileName(targetPath)}.{Guid.NewGuid():N}.tmp";
        return string.IsNullOrEmpty(directory) ? fileName : Path.Combine(directory, fileName);
    }

    private static void WriteAndFlushFile(string path, byte[] content)
    {
        using var stream = new FileStream(path, FileMode.CreateNew, FileAccess.Write, FileShare.None);
        stream.Write(content);
        stream.Flush(flushToDisk: true);
    }

    private void TryDeleteQuietly(string tempPath)
    {
        try
        {
            if (_fileExists(tempPath))
                _deleteFile(tempPath);
        }
        catch
        {
            // Ignore cleanup errors for our own temporary file.
        }
    }

    private static bool VerifyTargetUnchanged(
        string path,
        byte[] expectedBytes,
        FileIdentity? expectedIdentity,
        out string? error)
    {
        try
        {
            using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read);
            if (expectedIdentity is { } expectedId &&
                TryGetFileIdentity(stream.SafeFileHandle) is { } currentId)
            {
                if (currentId.VolumeSerialNumber != expectedId.VolumeSerialNumber ||
                    currentId.FileIndex != expectedId.FileIndex)
                {
                    error = "The settings file was replaced concurrently before the reset could be published.";
                    return false;
                }

                if (currentId.LastWriteTime != expectedId.LastWriteTime ||
                    currentId.FileSize != expectedId.FileSize)
                {
                    error = "The settings file was modified concurrently before the reset could be published.";
                    return false;
                }
            }

            var currentBytes = ReadAllBytesFromStream(stream);
            if (!currentBytes.AsSpan().SequenceEqual(expectedBytes))
            {
                error = "The settings file was modified concurrently before the reset could be published.";
                return false;
            }

            error = null;
            return true;
        }
        catch (Exception ex) when (ex is FileNotFoundException or DirectoryNotFoundException)
        {
            error = "The settings file was removed or moved before the reset could be published.";
            return false;
        }
        catch (Exception ex) when (ex is UnauthorizedAccessException or IOException)
        {
            error = FormatEnglishIoReason("verify", ex, "The settings file was locked or changed concurrently.");
            return false;
        }
    }

    private static byte[] ReadAllBytesFromStream(FileStream stream)
    {
        if (stream.CanSeek)
        {
            var length = stream.Length;
            if (length <= int.MaxValue)
            {
                var buffer = new byte[length];
                var offset = 0;
                while (offset < buffer.Length)
                {
                    var read = stream.Read(buffer, offset, buffer.Length - offset);
                    if (read == 0)
                        break;
                    offset += read;
                }

                return offset == buffer.Length ? buffer : buffer[..offset];
            }
        }

        using var ms = new MemoryStream();
        stream.CopyTo(ms);
        return ms.ToArray();
    }

    private static FileIdentity? TryGetFileIdentity(SafeFileHandle handle)
    {
        if (!OperatingSystem.IsWindows())
            return null;

        if (!GetFileInformationByHandle(handle, out var info))
            return null;

        var fileIndex = ((ulong)info.FileIndexHigh << 32) | info.FileIndexLow;
        var lastWrite = ((ulong)info.LastWriteTimeHigh << 32) | info.LastWriteTimeLow;
        var fileSize = ((ulong)info.FileSizeHigh << 32) | info.FileSizeLow;
        return new FileIdentity(info.VolumeSerialNumber, fileIndex, lastWrite, fileSize);
    }

    private readonly record struct FileIdentity(
        uint VolumeSerialNumber,
        ulong FileIndex,
        ulong LastWriteTime,
        ulong FileSize);

    [StructLayout(LayoutKind.Sequential)]
    private struct ByHandleFileInformation
    {
        public uint FileAttributes;
        public uint CreationTimeLow;
        public uint CreationTimeHigh;
        public uint LastAccessTimeLow;
        public uint LastAccessTimeHigh;
        public uint LastWriteTimeLow;
        public uint LastWriteTimeHigh;
        public uint VolumeSerialNumber;
        public uint FileSizeHigh;
        public uint FileSizeLow;
        public uint NumberOfLinks;
        public uint FileIndexHigh;
        public uint FileIndexLow;
    }

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool GetFileInformationByHandle(
        SafeFileHandle hFile,
        out ByHandleFileInformation lpFileInformation);

    private static string FormatEnglishIoReason(string verb, Exception ex, string? detail = null) =>
        detail is not null
            ? string.Create(CultureInfo.InvariantCulture, $"Failed to {verb} settings file: {detail} (error 0x{ex.HResult:X8}).")
            : string.Create(CultureInfo.InvariantCulture, $"Failed to {verb} settings file (error 0x{ex.HResult:X8}).");
}

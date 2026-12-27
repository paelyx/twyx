using System.Globalization;

namespace Paelyx.Twyx.Host.Settings;

internal sealed class SettingsFileStore
{
    public static SettingsFileStore Default { get; } = new();

    private readonly Func<string, bool> _fileExists;
    private readonly Action<string> _createDirectory;
    private readonly Func<string, byte[]> _readAllBytes;
    private readonly Action<string, byte[]> _writeTempFile;
    private readonly Action<string, string> _moveNewFile;
    private readonly Action<string, string> _replaceExistingFile;
    private readonly Action<string> _deleteFile;

    internal SettingsFileStore(
        Func<string, bool>? fileExists = null,
        Action<string>? createDirectory = null,
        Func<string, byte[]>? readAllBytes = null,
        Action<string, byte[]>? writeTempFile = null,
        Action<string, string>? moveNewFile = null,
        Action<string, string>? replaceExistingFile = null,
        Action<string>? deleteFile = null)
    {
        _fileExists = fileExists ?? File.Exists;
        _createDirectory = createDirectory ?? (dir => Directory.CreateDirectory(dir));
        _readAllBytes = readAllBytes ?? File.ReadAllBytes;
        _writeTempFile = writeTempFile ?? WriteAndFlushFile;
        _moveNewFile = moveNewFile ?? ((src, dst) => File.Move(src, dst, overwrite: false));
        _replaceExistingFile = replaceExistingFile ?? ((src, dst) => File.Move(src, dst, overwrite: true));
        _deleteFile = deleteFile ?? File.Delete;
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

    private static string FormatEnglishIoReason(string verb, Exception ex, string? detail = null) =>
        detail is not null
            ? string.Create(CultureInfo.InvariantCulture, $"Failed to {verb} settings file: {detail} (error 0x{ex.HResult:X8}).")
            : string.Create(CultureInfo.InvariantCulture, $"Failed to {verb} settings file (error 0x{ex.HResult:X8}).");
}

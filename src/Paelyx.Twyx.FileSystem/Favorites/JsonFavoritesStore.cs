using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;
using Paelyx.Twyx.Application.Favorites;

namespace Paelyx.Twyx.FileSystem.Favorites;

public sealed class JsonFavoritesStore : IFavoritesStore
{
    public const string DefaultFileName = "favorites.json";
    public const int SupportedSchemaVersion = 1;
    private const string AbsentVersion = "absent";
    private const string ConflictDetail = "Favorites file was modified by another session. Reload and try again.";
    private const int HResultSharingViolation = unchecked((int)0x80070020);
    private const int HResultLockViolation = unchecked((int)0x80070021);
    private const int LockRetryDelayMs = 15;
    private static readonly TimeSpan LockTimeout = TimeSpan.FromSeconds(5);

    private static readonly UTF8Encoding StrictUtf8 = new(encoderShouldEmitUTF8Identifier: false, throwOnInvalidBytes: true);
    private static readonly JsonDocumentOptions DocumentOptions = new()
    {
        CommentHandling = JsonCommentHandling.Skip,
        AllowTrailingCommas = true,
        AllowDuplicateProperties = false
    };
    private static readonly JsonWriterOptions WriterOptions = new()
    {
        Indented = true,
        Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping
    };

    private readonly string _path;
    private readonly string _lockPath;
    private readonly Func<string, bool> _fileExists;
    private readonly Action<string> _createDirectory;
    private readonly Func<string, byte[]> _readAllBytes;
    private readonly Action<string, byte[]> _writeTempFile;
    private readonly Action<string, string> _moveNewFile;
    private readonly Action<string, string> _replaceExistingFile;
    private readonly Action<string> _deleteFile;
    private readonly Func<string, FileMode, FileAccess, FileShare, FileStream> _openLockFile;

    public JsonFavoritesStore(string path)
        : this(path, null, null, null, null, null, null, null)
    {
    }

    internal JsonFavoritesStore(
        string path,
        Func<string, bool>? fileExists = null,
        Action<string>? createDirectory = null,
        Func<string, byte[]>? readAllBytes = null,
        Action<string, byte[]>? writeTempFile = null,
        Action<string, string>? moveNewFile = null,
        Action<string, string>? replaceExistingFile = null,
        Action<string>? deleteFile = null,
        Func<string, FileMode, FileAccess, FileShare, FileStream>? openLockFile = null)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(path);
        _path = path;
        _lockPath = path + ".lock";
        _fileExists = fileExists ?? File.Exists;
        _createDirectory = createDirectory ?? (dir => Directory.CreateDirectory(dir));
        _readAllBytes = readAllBytes ?? File.ReadAllBytes;
        _writeTempFile = writeTempFile ?? WriteAndFlushFile;
        _moveNewFile = moveNewFile ?? ((src, dst) => File.Move(src, dst, overwrite: false));
        _replaceExistingFile = replaceExistingFile ?? ((src, dst) => File.Replace(src, dst, destinationBackupFileName: null, ignoreMetadataErrors: true));
        _deleteFile = deleteFile ?? File.Delete;
        _openLockFile = openLockFile ?? File.Open;
    }

    public FavoriteStoreLoadResult Load(CancellationToken cancellationToken = default)
    {
        var deadline = Environment.TickCount64 + (long)LockTimeout.TotalMilliseconds;
        while (true)
        {
            if (!TryAcquireLock(createIfMissing: false, deadline, cancellationToken,
                    out var lockStream, out var lockError, out var lockDetail))
                return new(null, lockError, lockDetail);

            try
            {
                cancellationToken.ThrowIfCancellationRequested();
                var (bytes, missing, readError, readDetail, isLockContention) = TryReadBytes();
                if (isLockContention && lockStream is null)
                {
                    var remainingMs = deadline - Environment.TickCount64;
                    if (remainingMs > 0)
                    {
                        WaitForRetry(remainingMs, cancellationToken);
                        continue;
                    }
                }

                if (missing)
                {
                    if (lockStream is null && _fileExists(_lockPath) && Environment.TickCount64 < deadline)
                        continue;

                    return new([], null, Version: AbsentVersion);
                }

                if (readError is not null)
                    return new(null, readError, readDetail);

                cancellationToken.ThrowIfCancellationRequested();
                var version = ComputeVersion(bytes!);
                var parsed = Parse(bytes!);
                return parsed with { Version = version };
            }
            finally
            {
                lockStream?.Dispose();
            }
        }
    }

    public FavoriteStoreSaveResult Save(IReadOnlyList<Favorite> favorites, string? expectedVersion)
    {
        ArgumentNullException.ThrowIfNull(favorites);

        byte[] payload;
        try
        {
            payload = Serialize(favorites);
        }
        catch (Exception ex) when (ex is ArgumentException or InvalidOperationException)
        {
            return new(FavoriteError.IoError, $"Failed to serialize favorites ({ex.Message}).");
        }

        try
        {
            var directory = Path.GetDirectoryName(_path);
            if (!string.IsNullOrEmpty(directory))
                _createDirectory(directory);
        }
        catch (UnauthorizedAccessException)
        {
            return new(FavoriteError.AccessDenied, "Access denied while saving favorites file.");
        }
        catch (Exception ex) when (ex is IOException or NotSupportedException or ArgumentException or PathTooLongException)
        {
            return new(FavoriteError.IoError, FormatIoError("save", ex));
        }

        var deadline = Environment.TickCount64 + (long)LockTimeout.TotalMilliseconds;
        if (!TryAcquireLock(createIfMissing: true, deadline, CancellationToken.None,
                out var lockStream, out var lockError, out var lockDetail))
            return new(lockError, lockDetail);

        string? tempPath = null;
        try
        {
            bool targetExisted;
            if (expectedVersion is not null)
            {
                var (currentBytes, missing, readError, readDetail, _) = TryReadBytes();
                if (readError is not null)
                    return new(readError, readDetail);

                var currentVersion = missing ? AbsentVersion : ComputeVersion(currentBytes!);
                if (!string.Equals(currentVersion, expectedVersion, StringComparison.Ordinal))
                    return new(FavoriteError.Conflict, ConflictDetail);

                targetExisted = !missing;
            }
            else
            {
                targetExisted = _fileExists(_path);
            }

            tempPath = CreateTempPath(_path);
            _writeTempFile(tempPath, payload);

            if (targetExisted)
            {
                try
                {
                    _replaceExistingFile(tempPath, _path);
                }
                catch (FileNotFoundException)
                {
                    if (expectedVersion is not null)
                        return new(FavoriteError.Conflict, ConflictDetail);

                    _moveNewFile(tempPath, _path);
                }
            }
            else
            {
                try
                {
                    _moveNewFile(tempPath, _path);
                }
                catch (IOException) when (_fileExists(_path))
                {
                    if (expectedVersion is not null)
                        return new(FavoriteError.Conflict, ConflictDetail);

                    _replaceExistingFile(tempPath, _path);
                }
            }

            tempPath = null;
            return new(Version: ComputeVersion(payload));
        }
        catch (UnauthorizedAccessException)
        {
            return new(FavoriteError.AccessDenied, "Access denied while saving favorites file.");
        }
        catch (Exception ex) when (ex is IOException or NotSupportedException or ArgumentException or PathTooLongException)
        {
            return new(FavoriteError.IoError, FormatIoError("save", ex));
        }
        finally
        {
            if (tempPath is not null)
                TryDeleteQuietly(tempPath);

            lockStream?.Dispose();
        }
    }

    private (byte[]? Bytes, bool Missing, FavoriteError? Error, string? Detail, bool IsLockContention) TryReadBytes()
    {
        try
        {
            return (_readAllBytes(_path), false, null, null, false);
        }
        catch (Exception ex) when (ex is FileNotFoundException or DirectoryNotFoundException)
        {
            return (null, true, null, null, false);
        }
        catch (UnauthorizedAccessException)
        {
            return (null, false, FavoriteError.AccessDenied, "Access denied while reading favorites file.", false);
        }
        catch (IOException ex)
        {
            return (null, false, FavoriteError.IoError, FormatIoError("read", ex), IsLockContention(ex));
        }
        catch (Exception ex) when (ex is NotSupportedException or ArgumentException or PathTooLongException)
        {
            return (null, false, FavoriteError.IoError, FormatIoError("read", ex), false);
        }
    }

    private bool TryAcquireLock(
        bool createIfMissing,
        long deadline,
        CancellationToken cancellationToken,
        out FileStream? lockStream,
        out FavoriteError? error,
        out string? detail)
    {
        var mode = createIfMissing ? FileMode.OpenOrCreate : FileMode.Open;
        var access = createIfMissing ? FileAccess.ReadWrite : FileAccess.Read;

        while (true)
        {
            try
            {
                cancellationToken.ThrowIfCancellationRequested();
                lockStream = _openLockFile(_lockPath, mode, access, FileShare.None);
                error = null;
                detail = null;
                return true;
            }
            catch (Exception ex) when (!createIfMissing && ex is FileNotFoundException or DirectoryNotFoundException)
            {
                lockStream = null;
                error = null;
                detail = null;
                return true;
            }
            catch (IOException ex) when (IsLockContention(ex))
            {
                var remainingMs = deadline - Environment.TickCount64;
                if (remainingMs <= 0)
                {
                    lockStream = null;
                    error = FavoriteError.IoError;
                    detail = "Favorites file is locked by another process.";
                    return false;
                }

                WaitForRetry(remainingMs, cancellationToken);
            }
            catch (UnauthorizedAccessException)
            {
                lockStream = null;
                error = FavoriteError.AccessDenied;
                detail = "Access denied while locking favorites file.";
                return false;
            }
            catch (Exception ex) when (ex is IOException or NotSupportedException or ArgumentException or PathTooLongException)
            {
                lockStream = null;
                error = FavoriteError.IoError;
                detail = FormatIoError("lock", ex);
                return false;
            }
        }
    }

    private static void WaitForRetry(long remainingMs, CancellationToken cancellationToken)
    {
        var delay = (int)Math.Min(LockRetryDelayMs, remainingMs);
        if (cancellationToken.CanBeCanceled)
            cancellationToken.WaitHandle.WaitOne(delay);
        else
            Thread.Sleep(delay);
    }

    private static bool IsLockContention(IOException ex) =>
        ex.HResult is HResultSharingViolation or HResultLockViolation;

    private static string ComputeVersion(byte[] bytes) =>
        Convert.ToHexStringLower(SHA256.HashData(bytes));

    private static FavoriteStoreLoadResult Parse(byte[] bytes)
    {
        ReadOnlySpan<byte> body = bytes;
        if (body.StartsWith(Encoding.UTF8.Preamble))
            body = body[Encoding.UTF8.Preamble.Length..];

        string text;
        try
        {
            text = StrictUtf8.GetString(body);
        }
        catch (DecoderFallbackException)
        {
            return new(null, FavoriteError.CorruptData, "Invalid UTF-8 encoding in favorites file.");
        }

        try
        {
            using var document = JsonDocument.Parse(text, DocumentOptions);
            var root = document.RootElement;
            if (root.ValueKind != JsonValueKind.Object)
                return new(null, FavoriteError.CorruptData, "Favorites root must be a JSON object.");

            if (!root.TryGetProperty("schemaVersion", out var versionElement) ||
                versionElement.ValueKind != JsonValueKind.Number ||
                !versionElement.TryGetInt32(out var version))
            {
                return new(null, FavoriteError.CorruptData, "Missing or invalid 'schemaVersion' in favorites file.");
            }

            if (version != SupportedSchemaVersion)
            {
                return new(
                    null,
                    FavoriteError.UnsupportedSchemaVersion,
                    string.Create(CultureInfo.InvariantCulture, $"Unsupported schemaVersion {version}. Expected {SupportedSchemaVersion}."));
            }

            if (!root.TryGetProperty("favorites", out var itemsElement) || itemsElement.ValueKind != JsonValueKind.Array)
                return new(null, FavoriteError.CorruptData, "Missing or invalid 'favorites' array in favorites file.");

            var favorites = new List<Favorite>();
            var seenKeys = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
            foreach (var item in itemsElement.EnumerateArray())
            {
                if (item.ValueKind != JsonValueKind.Object)
                    return new(null, FavoriteError.CorruptData, "Each favorite entry must be a JSON object.");

                if (!item.TryGetProperty("name", out var nameElement) || nameElement.ValueKind != JsonValueKind.String ||
                    !item.TryGetProperty("path", out var pathElement) || pathElement.ValueKind != JsonValueKind.String)
                {
                    return new(null, FavoriteError.CorruptData, "Each favorite entry must have string 'name' and 'path' properties.");
                }

                var name = nameElement.GetString();
                var path = pathElement.GetString();
                if (FavoriteNameValidator.Validate(name) is not null)
                    return new(null, FavoriteError.CorruptData, "Favorites file contains an invalid favorite name.");

                if (!FavoriteTargetResolver.TryCanonicalizePath(path, out _))
                    return new(null, FavoriteError.CorruptData, "Favorites file contains an invalid favorite path.");

                var entryNumber = favorites.Count + 1;
                var comparisonKey = FavoriteTargetResolver.GetComparisonKey(path!);
                if (!seenKeys.TryAdd(comparisonKey, entryNumber))
                {
                    return new(
                        null,
                        FavoriteError.CorruptData,
                        string.Create(
                            CultureInfo.InvariantCulture,
                            $"Favorites file contains duplicate paths at entries {seenKeys[comparisonKey]} and {entryNumber}."));
                }

                favorites.Add(new Favorite(name!, path!));
            }

            return new(favorites.ToArray(), null);
        }
        catch (JsonException ex)
        {
            var location = ex.LineNumber is long line && ex.BytePositionInLine is long col
                ? string.Create(CultureInfo.InvariantCulture, $" at line {line + 1}, position {col + 1}")
                : "";
            return new(null, FavoriteError.CorruptData, $"Invalid JSON syntax or duplicate property{location}.");
        }
        catch (InvalidOperationException)
        {
            return new(null, FavoriteError.CorruptData, "Invalid Unicode in favorites file.");
        }
    }

    private static byte[] Serialize(IReadOnlyList<Favorite> favorites)
    {
        using var stream = new MemoryStream();
        using (var writer = new Utf8JsonWriter(stream, WriterOptions))
        {
            writer.WriteStartObject();
            writer.WriteNumber("schemaVersion", SupportedSchemaVersion);
            writer.WriteStartArray("favorites");
            foreach (var favorite in favorites)
            {
                writer.WriteStartObject();
                writer.WriteString("name", favorite.Name);
                writer.WriteString("path", favorite.Path);
                writer.WriteEndObject();
            }

            writer.WriteEndArray();
            writer.WriteEndObject();
        }

        return stream.ToArray();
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

    private void TryDeleteQuietly(string path)
    {
        try
        {
            if (_fileExists(path))
                _deleteFile(path);
        }
        catch
        {
            // Ignore cleanup errors for our own temporary file.
        }
    }

    private static string FormatIoError(string verb, Exception ex) =>
        string.Create(CultureInfo.InvariantCulture, $"Failed to {verb} favorites file (error 0x{ex.HResult:X8}).");
}

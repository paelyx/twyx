using System.Globalization;
using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;
using Paelyx.Twyx.Application.Favorites;

namespace Paelyx.Twyx.FileSystem.Favorites;

public sealed class JsonFavoritesStore : IFavoritesStore
{
    public const string DefaultFileName = "favorites.json";
    public const int SupportedSchemaVersion = 1;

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
    private readonly Func<string, bool> _fileExists;
    private readonly Action<string> _createDirectory;
    private readonly Func<string, byte[]> _readAllBytes;
    private readonly Action<string, byte[]> _writeTempFile;
    private readonly Action<string, string> _moveNewFile;
    private readonly Action<string, string> _replaceExistingFile;
    private readonly Action<string> _deleteFile;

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
        Action<string>? deleteFile = null)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(path);
        _path = path;
        _fileExists = fileExists ?? File.Exists;
        _createDirectory = createDirectory ?? (dir => Directory.CreateDirectory(dir));
        _readAllBytes = readAllBytes ?? File.ReadAllBytes;
        _writeTempFile = writeTempFile ?? WriteAndFlushFile;
        _moveNewFile = moveNewFile ?? ((src, dst) => File.Move(src, dst, overwrite: false));
        _replaceExistingFile = replaceExistingFile ?? ((src, dst) => File.Replace(src, dst, destinationBackupFileName: null, ignoreMetadataErrors: true));
        _deleteFile = deleteFile ?? File.Delete;
    }

    public string FilePath => _path;

    public FavoriteStoreLoadResult Load()
    {
        byte[] bytes;
        try
        {
            bytes = _readAllBytes(_path);
        }
        catch (Exception ex) when (ex is FileNotFoundException or DirectoryNotFoundException)
        {
            return new([], null);
        }
        catch (UnauthorizedAccessException)
        {
            return new(null, FavoriteError.AccessDenied, "Access denied while reading favorites file.");
        }
        catch (Exception ex) when (ex is IOException or NotSupportedException or ArgumentException or PathTooLongException)
        {
            return new(null, FavoriteError.IoError, FormatIoError("read", ex));
        }

        return Parse(bytes);
    }

    public FavoriteStoreSaveResult Save(IReadOnlyList<Favorite> favorites)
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

        var tempPath = CreateTempPath(_path);
        try
        {
            var directory = Path.GetDirectoryName(_path);
            if (!string.IsNullOrEmpty(directory))
                _createDirectory(directory);

            _writeTempFile(tempPath, payload);

            if (_fileExists(_path))
            {
                try
                {
                    _replaceExistingFile(tempPath, _path);
                }
                catch (FileNotFoundException)
                {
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
                    _replaceExistingFile(tempPath, _path);
                }
            }

            tempPath = null;
            return FavoriteStoreSaveResult.Success;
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
        }
    }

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

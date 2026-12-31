using System.Collections.Immutable;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Paelyx.Twyx.Application.Navigation;
using Paelyx.Twyx.Application.Paths;

namespace Paelyx.Twyx.FileSystem.Navigation;

public sealed class JsonTabStore(string path) : ITabStore
{
    public const string DefaultFileName = "tabs.json";
    private const int SchemaVersion = 1;
    private static readonly JsonSerializerOptions Options = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        AllowDuplicateProperties = false,
        RespectRequiredConstructorParameters = true,
        RespectNullableAnnotations = true,
        WriteIndented = true
    };

    private sealed record Document(int SchemaVersion, ImmutableArray<PaneTab> Left, ImmutableArray<PaneTab> Right);

    public TabLoadResult Load()
    {
        try
        {
            var bytes = ReadFile();
            if (bytes is null)
                return new(TabSnapshot.Empty);

            ReadOnlySpan<byte> json = bytes;
            if (json.StartsWith(Encoding.UTF8.Preamble))
                json = json[Encoding.UTF8.Preamble.Length..];

            var document = JsonSerializer.Deserialize<Document>(json, Options);
            if (document is null)
                return new(TabSnapshot.Empty, Error: TabStoreError.InvalidData);
            if (document.SchemaVersion != SchemaVersion)
                return new(TabSnapshot.Empty, Error: TabStoreError.UnsupportedVersion);
            if (!IsValid(document.Left) || !IsValid(document.Right))
                return new(TabSnapshot.Empty, Error: TabStoreError.InvalidData);

            return new(new TabSnapshot(document.Left, document.Right), VersionOf(bytes));
        }
        catch (JsonException)
        {
            return new(TabSnapshot.Empty, Error: TabStoreError.InvalidData);
        }
        catch (UnauthorizedAccessException)
        {
            return new(TabSnapshot.Empty, Error: TabStoreError.AccessDenied);
        }
        catch (Exception ex) when (ex is IOException or NotSupportedException or ArgumentException)
        {
            return new(TabSnapshot.Empty, Error: TabStoreError.IoError);
        }
    }

    private static bool IsValid(ImmutableArray<PaneTab> tabs) =>
        !tabs.IsDefault && tabs.All(tab =>
            tab is not null && PathComparison.IsValidAbsolutePath(tab.HomePath) &&
            !string.IsNullOrWhiteSpace(tab.Label) &&
            !tab.Label.Any(c => char.IsControl(c) || c is '\u2028' or '\u2029'));

    public TabStoreError? Save(TabSnapshot tabs, string? expectedVersion)
    {
        if (!IsValid(tabs.Left) || !IsValid(tabs.Right))
            return TabStoreError.InvalidData;

        var bytes = JsonSerializer.SerializeToUtf8Bytes(new Document(SchemaVersion, tabs.Left, tabs.Right), Options);
        try
        {
            if (Path.GetDirectoryName(path) is { Length: > 0 } directory)
                Directory.CreateDirectory(directory);

            var temp = $"{path}.{Guid.NewGuid():N}.tmp";
            var stream = new FileStream(temp, FileMode.CreateNew, FileAccess.Write, FileShare.None);
            var committed = false;
            try
            {
                using (stream)
                {
                    stream.Write(bytes);
                    stream.Flush(flushToDisk: true);
                }

                using var writeLock = AcquireWriteLock();
                if (VersionOf(ReadFile()) != expectedVersion)
                    return TabStoreError.Conflict;

                if (expectedVersion is null)
                    File.Move(temp, path);
                else
                    File.Replace(temp, path, destinationBackupFileName: null);
                committed = true;
                return null;
            }
            finally
            {
                if (!committed)
                    File.Delete(temp);
            }
        }
        catch (UnauthorizedAccessException)
        {
            return TabStoreError.AccessDenied;
        }
        catch (Exception ex) when (ex is IOException or NotSupportedException or ArgumentException)
        {
            return TabStoreError.IoError;
        }
    }

    private FileStream AcquireWriteLock()
    {
        const int sharingViolation = unchecked((int)0x80070020);
        var deadline = Environment.TickCount64 + 1000;
        while (true)
        {
            try
            {
                return File.Open(path + ".lock", FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None);
            }
            catch (IOException ex) when (ex.HResult == sharingViolation && Environment.TickCount64 < deadline)
            {
                Thread.Sleep(15);
            }
        }
    }

    private byte[]? ReadFile()
    {
        try
        {
            // An atomic replacement can proceed while a reader finishes with the old file.
            using var stream = File.Open(path, FileMode.Open, FileAccess.Read, FileShare.Read | FileShare.Delete);
            if (stream.Length > Array.MaxLength)
                throw new IOException("The tab file is too large.");
            var bytes = new byte[stream.Length];
            stream.ReadExactly(bytes);
            return bytes;
        }
        catch (Exception ex) when (ex is FileNotFoundException or DirectoryNotFoundException)
        {
            return null;
        }
    }

    private static string? VersionOf(byte[]? bytes) =>
        bytes is null ? null : Convert.ToHexString(SHA256.HashData(bytes));
}

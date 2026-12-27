using System.Collections.Immutable;
using System.IO.Enumeration;
using System.Security;
using Paelyx.Twyx.Application.Navigation;
using Paelyx.Twyx.FileSystem.Interop;

namespace Paelyx.Twyx.FileSystem.Navigation;

public static class DirectoryReader
{
    public static PathProbeResult Probe(string path, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        try
        {
            var extended = Win32PathHelper.ToExtendedPath(path);
            // Windows can reject attribute queries on a share root. Enumeration verifies access.
            if (extended.StartsWith(@"\\?\UNC\", StringComparison.OrdinalIgnoreCase) &&
                Path.GetDirectoryName(Path.TrimEndingDirectorySeparator(extended)) is null)
                return new(PathTarget.Directory, path);

            var attributes = File.GetAttributes(extended);
            var target = (attributes & FileAttributes.Directory) != 0 ? PathTarget.Directory : PathTarget.File;
            return new(target, GetStoredPath(extended, target, token));
        }
        catch (Exception ex) when (ex is FileNotFoundException or DirectoryNotFoundException or DriveNotFoundException)
        {
            return new(PathTarget.NotFound);
        }
        catch (Exception ex) when (ex is UnauthorizedAccessException or SecurityException)
        {
            return new(PathTarget.AccessDenied);
        }
        catch (Exception ex) when (ex is IOException or ArgumentException or NotSupportedException)
        {
            return new(PathTarget.ReadFailed);
        }
    }

    // Query the names of the entries themselves so a junction stays in the displayed path.
    // A user may have traversal rights without permission to list an ancestor.
    private static string GetStoredPath(string extended, PathTarget target, CancellationToken token)
    {
        var root = Path.GetPathRoot(extended)!;
        var path = root;
        var segments = extended[root.Length..].Split('\\', StringSplitOptions.RemoveEmptyEntries);
        for (var i = 0; i < segments.Length; i++)
        {
            token.ThrowIfCancellationRequested();
            var segment = segments[i];
            var candidate = Path.Join(path, segment);
            var handle = Kernel32.FindFirstFileExW(candidate, Win32Constants.FindExInfoBasic,
                out var entry, Win32Constants.FindExSearchNameMatch, 0, 0);
            if (handle == Win32Constants.InvalidHandleValue)
            {
                path = candidate;
                continue;
            }

            Kernel32.FindClose(handle);
            var stored = entry.GetFileName();
            // The parent listing uses long file names. Keep directory aliases shared with the other pane.
            var isFileName = target == PathTarget.File && i == segments.Length - 1;
            path = stored != segment && (isFileName || stored.Equals(segment, StringComparison.OrdinalIgnoreCase))
                ? Path.Join(path, stored)
                : candidate;
        }

        return Win32PathHelper.ToDisplayPath(path);
    }

    public static DirectoryListing Read(string path, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        try
        {
            var items = new FileSystemEnumerable<DirectoryEntry>(
                Win32PathHelper.ToExtendedPath(path),
                static (ref FileSystemEntry item) => new DirectoryEntry(
                    item.FileName.ToString(),
                    item.IsDirectory,
                    item.CreationTimeUtc,
                    item.IsDirectory ? null : item.Length,
                    (item.Attributes & FileAttributes.Hidden) != 0),
                new EnumerationOptions { AttributesToSkip = 0, IgnoreInaccessible = false });

            var entries = ImmutableArray.CreateBuilder<DirectoryEntry>();
            foreach (var item in items)
            {
                token.ThrowIfCancellationRequested();
                entries.Add(item);
            }

            return new DirectoryListing(entries.DrainToImmutable());
        }
        catch (Exception ex) when (ex is UnauthorizedAccessException or SecurityException)
        {
            return DirectoryListing.Failure(DirectoryReadError.AccessDenied);
        }
        catch (Exception ex) when (ex is IOException or ArgumentException or NotSupportedException)
        {
            return DirectoryListing.Failure(DirectoryReadError.ReadFailed);
        }
    }
}

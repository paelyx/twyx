using System.Collections.Immutable;
using System.IO.Enumeration;
using System.Security;
using Paelyx.Twyx.Application.Navigation;
using Paelyx.Twyx.FileSystem.Interop;

namespace Paelyx.Twyx.FileSystem.Navigation;

public static class DirectoryReader
{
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

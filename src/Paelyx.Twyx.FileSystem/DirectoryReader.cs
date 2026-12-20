using System.Collections.Immutable;
using Paelyx.Twyx.Application.Navigation;

namespace Paelyx.Twyx.FileSystem;

public static class DirectoryReader
{
    public static DirectoryListing Read(string path, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        try
        {
            var entries = ImmutableArray.CreateBuilder<DirectoryEntry>();
            foreach (var item in new DirectoryInfo(path).EnumerateFileSystemInfos())
            {
                token.ThrowIfCancellationRequested();
                entries.Add(new DirectoryEntry(item.Name, item is DirectoryInfo));
            }

            return new DirectoryListing(entries.DrainToImmutable());
        }
        catch (UnauthorizedAccessException)
        {
            return new DirectoryListing([], DirectoryReadError.AccessDenied);
        }
        catch (IOException)
        {
            return new DirectoryListing([], DirectoryReadError.ReadFailed);
        }
    }
}

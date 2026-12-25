using System.Collections.Immutable;

namespace Paelyx.Twyx.Application.Navigation;

public sealed record DirectoryListing
{
    public ImmutableArray<DirectoryEntry> Entries { get; }
    public DirectoryReadError? Error { get; }

    public DirectoryListing(ImmutableArray<DirectoryEntry> entries)
    {
        Entries = entries.IsDefault ? [] : entries;
    }

    private DirectoryListing(DirectoryReadError error)
    {
        Entries = [];
        Error = error;
    }

    public static DirectoryListing Failure(DirectoryReadError error) => new(error);
}

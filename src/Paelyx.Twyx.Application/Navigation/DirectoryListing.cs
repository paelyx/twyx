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

    internal int? FindEntryIndex(string name)
    {
        int? candidate = null;
        for (var i = 0; i < Entries.Length; i++)
        {
            var entry = Entries[i].Name;
            if (string.Equals(entry, name, StringComparison.Ordinal))
                return i;
            if (string.Equals(entry, name, StringComparison.OrdinalIgnoreCase))
                candidate = candidate is null ? i : -1;
        }

        return candidate >= 0 ? candidate : null;
    }

    public static DirectoryListing Failure(DirectoryReadError error) => new(error);
}

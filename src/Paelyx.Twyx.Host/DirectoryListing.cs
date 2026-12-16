using System.Collections.Immutable;

namespace Paelyx.Twyx.Host;

internal sealed record DirectoryListing(ImmutableArray<DirectoryEntry> Entries, string? Error = null);

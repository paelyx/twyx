using System.Collections.Immutable;

namespace Paelyx.Twyx.Application.Navigation;

public sealed record DirectoryListing(ImmutableArray<DirectoryEntry> Entries, DirectoryReadError? Error = null);

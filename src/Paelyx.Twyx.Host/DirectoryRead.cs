namespace Paelyx.Twyx.Host;

internal sealed record DirectoryRead(string Path, Action<DirectoryListing> Complete);

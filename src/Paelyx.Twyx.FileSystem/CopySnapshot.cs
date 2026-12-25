namespace Paelyx.Twyx.FileSystem;

internal sealed record CopySnapshot(
    bool SourceIsDirectory,
    string SourceRootPath,
    string DestinationRootPath,
    IReadOnlyList<CopiedDirectoryRecord> DirectoriesBottomUp,
    IReadOnlyList<CopiedFileRecord> Files);

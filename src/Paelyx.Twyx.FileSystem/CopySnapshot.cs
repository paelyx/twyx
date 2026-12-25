namespace Paelyx.Twyx.FileSystem;

internal sealed record CopySnapshot(
    bool SourceIsDirectory,
    string SourceRootPath,
    string DestinationRootPath,
    IReadOnlyList<string> SourceDirectoriesBottomUp,
    IReadOnlyList<CopiedFileRecord> Files);

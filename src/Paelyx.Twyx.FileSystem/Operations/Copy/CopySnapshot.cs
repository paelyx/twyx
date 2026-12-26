using Paelyx.Twyx.FileSystem.Interop;

namespace Paelyx.Twyx.FileSystem.Operations.Copy;

internal sealed record CopySnapshot(
    bool SourceIsDirectory,
    string SourceRootPath,
    string DestinationRootPath,
    FileObjectId SourceParentId,
    FileObjectId DestinationParentId,
    IReadOnlyList<CopiedDirectoryRecord> DirectoriesBottomUp,
    IReadOnlyList<CopiedFileRecord> Files);

using Paelyx.Twyx.FileSystem.Interop;

namespace Paelyx.Twyx.FileSystem.Operations.Copy;

internal sealed record CopiedFileRecord(
    string SourcePath,
    string RelativePath,
    string DestinationPath,
    long Size,
    DateTime LastWriteTimeUtc,
    FileObjectId SourceId,
    FileObjectId DestinationId,
    CopiedDirectoryRecord? Parent = null);

using Paelyx.Twyx.FileSystem.Interop;

namespace Paelyx.Twyx.FileSystem.Operations.Copy;

internal sealed record CopiedDirectoryRecord(
    string SourcePath,
    string DestinationPath,
    FileObjectId SourceId,
    FileObjectId DestinationId,
    int Depth);

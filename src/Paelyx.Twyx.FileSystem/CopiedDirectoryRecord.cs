namespace Paelyx.Twyx.FileSystem;

internal sealed record CopiedDirectoryRecord(
    string SourcePath,
    string DestinationPath,
    FileObjectId SourceId,
    FileObjectId DestinationId,
    int Depth);

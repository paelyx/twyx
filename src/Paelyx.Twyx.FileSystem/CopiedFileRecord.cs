namespace Paelyx.Twyx.FileSystem;

internal sealed record CopiedFileRecord(
    string SourcePath,
    string RelativePath,
    string DestinationPath,
    long Size,
    DateTime LastWriteTimeUtc,
    FileObjectId SourceId,
    FileObjectId DestinationId);

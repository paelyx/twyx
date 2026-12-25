using Paelyx.Twyx.FileSystem.Interop;

namespace Paelyx.Twyx.FileSystem.Operations.Copy;

internal sealed record ScannedFile(
    string FullPath,
    string RelativePath,
    string Name,
    long Size,
    DateTime LastWriteTimeUtc,
    FileObjectId Id,
    bool IsReadOnly,
    ScannedDirectory? Parent = null);

using Paelyx.Twyx.FileSystem.Interop;

namespace Paelyx.Twyx.FileSystem.Operations.Copy;

internal sealed record ScannedDirectory(
    string FullPath,
    string RelativePath,
    string Name,
    int Depth,
    FileObjectId Id);

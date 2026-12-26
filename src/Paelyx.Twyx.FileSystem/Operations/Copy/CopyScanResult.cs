using Paelyx.Twyx.Application.Operations;

namespace Paelyx.Twyx.FileSystem.Operations.Copy;

internal sealed record CopyScanResult(
    IReadOnlyList<ScannedFile> Files,
    IReadOnlyList<ScannedDirectory> Directories,
    long TotalBytes,
    FileOperationResult? Error)
{
    public static CopyScanResult Failed(FileOperationResult error) => new([], [], 0, error);
}

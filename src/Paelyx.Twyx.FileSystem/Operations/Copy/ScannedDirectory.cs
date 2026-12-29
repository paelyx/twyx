using Paelyx.Twyx.Application.Operations;
using Paelyx.Twyx.FileSystem.Inspection;
using Paelyx.Twyx.FileSystem.Interop;

namespace Paelyx.Twyx.FileSystem.Operations.Copy;

internal sealed record ScannedDirectory(
    string FullPath,
    string RelativePath,
    string Name,
    int Depth,
    FileObjectId Id,
    ScannedDirectory? Parent = null)
{
    public FileOperationResult? VerifyAndHold(DirectoryGuard guard, FileOperationKind kind, FileOperationPhase phase)
    {
        var chain = new Stack<ScannedDirectory>();
        for (var dir = this; dir is not null; dir = dir.Parent)
            chain.Push(dir);

        while (chain.TryPop(out var dir))
        {
            var error = guard.HoldExpected(dir.FullPath, dir.Id, out var invalidated);
            if (error != FileOperationErrorCode.None)
                return FileOperationResult.Failure(kind, error, sourcePath: dir.FullPath, failedPhase: phase)
                    .WithInvalidatedSource(invalidated ? dir.FullPath : null, dir.Parent is null);
        }

        return null;
    }
}

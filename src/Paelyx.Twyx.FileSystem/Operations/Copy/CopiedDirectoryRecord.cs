using Paelyx.Twyx.Application.Operations;
using Paelyx.Twyx.FileSystem.Inspection;
using Paelyx.Twyx.FileSystem.Interop;

namespace Paelyx.Twyx.FileSystem.Operations.Copy;

internal sealed record CopiedDirectoryRecord(
    string SourcePath,
    string DestinationPath,
    FileObjectId SourceId,
    FileObjectId DestinationId,
    int Depth,
    CopiedDirectoryRecord? Parent = null)
{
    public string? VerifyAndHold(DirectoryGuard guard, bool destination, out string? invalidatedSource)
    {
        invalidatedSource = null;
        var chain = new Stack<CopiedDirectoryRecord>();
        for (var dir = this; dir is not null; dir = dir.Parent)
            chain.Push(dir);

        while (chain.TryPop(out var dir))
        {
            var path = destination ? dir.DestinationPath : dir.SourcePath;
            var expected = destination ? dir.DestinationId : dir.SourceId;
            if (guard.HoldExpected(path, expected, out var invalidated) != FileOperationErrorCode.None)
            {
                if (!destination && invalidated)
                    invalidatedSource = path;
                return path;
            }
        }

        return null;
    }
}

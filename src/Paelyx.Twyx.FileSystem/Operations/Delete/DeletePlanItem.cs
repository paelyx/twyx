using Paelyx.Twyx.Application.Operations;
using Paelyx.Twyx.FileSystem.Inspection;
using Paelyx.Twyx.FileSystem.Interop;

namespace Paelyx.Twyx.FileSystem.Operations.Delete;

internal sealed record DeletePlanItem(
    string FullPath,
    string ParentPath,
    bool IsDirectory,
    FileObjectId ExpectedId,
    FileObjectId ExpectedParentId,
    DeletePlanItem? Parent = null)
{
    public DeletePlanItem Child(string path, bool isDirectory, FileObjectId id) =>
        new(path, FullPath, isDirectory, id, ExpectedId, this);

    public FileOperationErrorCode HoldChain(DirectoryGuard guard, bool includeSelf, out string? invalidatedPath)
    {
        invalidatedPath = null;
        var chain = new Stack<DeletePlanItem>();
        if (includeSelf)
            chain.Push(this);
        var root = this;
        while (root.Parent is { } parent)
        {
            chain.Push(parent);
            root = parent;
        }

        // Only components inside the selected tree can invalidate its marks.
        var error = guard.HoldChain(root.ParentPath, expected: root.ExpectedParentId);
        while (error == FileOperationErrorCode.None && chain.TryPop(out var dir))
        {
            error = guard.HoldExpected(dir.FullPath, dir.ExpectedId, out var changed);
            if (changed)
                invalidatedPath = dir.FullPath;
        }

        return error;
    }
}

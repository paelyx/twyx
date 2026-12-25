using Paelyx.Twyx.Application.Operations;
using Paelyx.Twyx.Application.Paths;
using Paelyx.Twyx.FileSystem.Inspection;
using Paelyx.Twyx.FileSystem.Interop;

namespace Paelyx.Twyx.FileSystem.Operations;

internal static class TransferPreconditions
{
    public static FileOperationResult? Validate(
        FileOperationKind kind,
        string displaySource,
        string displayDest,
        out PathInspection sourceInspection)
    {
        sourceInspection = ReparsePointInspector.Inspect(displaySource);
        if (!sourceInspection.Exists)
        {
            return FileOperationResult.Failure(
                kind,
                sourceInspection.Win32Error == Win32Constants.ErrorAccessDenied
                    ? FileOperationErrorCode.AccessDenied
                    : FileOperationErrorCode.NotFound,
                sourcePath: displaySource,
                targetPath: displayDest,
                win32Error: sourceInspection.Win32Error);
        }

        if (sourceInspection.IsUnsupportedReparsePoint)
        {
            return FileOperationResult.Failure(
                kind,
                FileOperationErrorCode.UnsupportedReparsePoint,
                sourcePath: displaySource,
                targetPath: displayDest);
        }

        var destParent = PathComparison.GetParentPath(displayDest);
        if (string.IsNullOrEmpty(destParent))
        {
            return FileOperationResult.Failure(
                kind,
                FileOperationErrorCode.InvalidPath,
                sourcePath: displaySource,
                targetPath: displayDest);
        }

        var parentInspection = ReparsePointInspector.Inspect(destParent);
        if (!parentInspection.Exists || !parentInspection.IsDirectory)
        {
            return FileOperationResult.Failure(
                kind,
                FileOperationErrorCode.ParentNotFound,
                sourcePath: displaySource,
                targetPath: displayDest);
        }

        if (PathComparison.AreEqual(displaySource, displayDest) ||
            FileIdentity.AreSameObject(displaySource, displayDest))
        {
            return FileOperationResult.Failure(
                kind,
                FileOperationErrorCode.SameObject,
                sourcePath: displaySource,
                targetPath: displayDest);
        }

        if (sourceInspection.IsDirectory &&
            (PathComparison.IsSameOrDescendant(displayDest, displaySource) ||
             IsDestinationInsideSourceByIdentity(displaySource, destParent)))
        {
            return FileOperationResult.Failure(
                kind,
                FileOperationErrorCode.DestinationInsideSource,
                sourcePath: displaySource,
                targetPath: displayDest);
        }

        if (ReparsePointInspector.Inspect(displayDest).Exists)
        {
            return FileOperationResult.Failure(
                kind,
                FileOperationErrorCode.NameAlreadyExists,
                sourcePath: displaySource,
                targetPath: displayDest);
        }

        return null;
    }

    private static bool IsDestinationInsideSourceByIdentity(string sourceDir, string destParent)
    {
        if (!FileIdentity.TryGet(sourceDir, out var sourceId))
            return false;

        var current = destParent;
        while (!string.IsNullOrEmpty(current))
        {
            if (FileIdentity.TryGet(current, out var candidateId) &&
                FileIdentity.SameId(candidateId, sourceId))
            {
                return true;
            }

            var next = PathComparison.GetParentPath(current);
            if (next is null || PathComparison.AreEqual(next, current))
                break;
            current = next;
        }

        return false;
    }
}

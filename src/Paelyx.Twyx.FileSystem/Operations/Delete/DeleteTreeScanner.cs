using Paelyx.Twyx.Application.Navigation.Refresh;
using Paelyx.Twyx.Application.Operations;
using Paelyx.Twyx.FileSystem.Inspection;
using Paelyx.Twyx.FileSystem.Interop;

namespace Paelyx.Twyx.FileSystem.Operations.Delete;

internal static class DeleteTreeScanner
{
    public static FileOperationResult? Scan(
        string rootDir,
        string rootParentDir,
        FileObjectId rootId,
        FileObjectId rootParentId,
        List<DeletePlanItem> orderedTargets,
        Action<FileOperationProgress> reportProgress,
        CancellationToken token)
    {
        var files = new List<DeletePlanItem>();
        var dirs = new List<(DeletePlanItem Target, int Depth)>();
        dirs.Add((new DeletePlanItem(rootDir, rootParentDir, IsDirectory: true, rootId, rootParentId), 0));

        for (var i = 0; i < dirs.Count; i++)
        {
            token.ThrowIfCancellationRequested();
            var (current, depth) = dirs[i];
            var currentDir = current.FullPath;
            using var guard = new DirectoryGuard();
            var guardError = current.HoldChain(guard, includeSelf: true, out var invalidatedPath);
            if (guardError != FileOperationErrorCode.None)
            {
                return FileOperationResult.Failure(
                    FileOperationKind.DeletePermanently,
                    guardError,
                    sourcePath: currentDir,
                    failedPhase: FileOperationPhase.Scanning,
                    refreshPlan: new OperationRefreshPlan([rootParentDir]))
                    .WithInvalidatedSource(invalidatedPath, invalidatedPath == rootDir);
            }

            FileOperationResult? entryError = null;

            var enumErr = Win32DirectoryEnumerator.Enumerate(currentDir, data =>
            {
                var name = data.GetFileName();
                var fullChild = Path.Combine(currentDir, name);
                var attrs = data.dwFileAttributes;

                if (ReparsePointInspector.IsUnsupportedReparseEntry(in data))
                {
                    entryError = FileOperationResult.Failure(
                        FileOperationKind.DeletePermanently,
                        FileOperationErrorCode.UnsupportedReparsePoint,
                        sourcePath: fullChild,
                        failedPhase: FileOperationPhase.Scanning);
                    return false;
                }

                if (!FileIdentity.TryGet(fullChild, out var childId, out var idErr))
                {
                    entryError = Win32ErrorMapper.MapFailure(
                        FileOperationKind.DeletePermanently,
                        idErr == 0 ? Win32Constants.ErrorAccessDenied : idErr,
                        fullChild,
                        null,
                        FileOperationPhase.Scanning)
                        .WithInvalidatedSource(Win32ErrorMapper.IsMissing(idErr) ? fullChild : null, isRoot: false);
                    return false;
                }

                if (((attrs ^ childId.Attributes) & Win32Constants.FileAttributeDirectory) != 0 ||
                    !DirectoryGuard.IsSupported(fullChild, childId))
                {
                    entryError = FileOperationResult.Failure(
                        FileOperationKind.DeletePermanently, FileOperationErrorCode.VerificationMismatch,
                        sourcePath: fullChild, failedPhase: FileOperationPhase.Scanning);
                    return false;
                }

                if ((attrs & Win32Constants.FileAttributeDirectory) != 0)
                {
                    dirs.Add((current.Child(fullChild, true, childId), depth + 1));
                }
                else
                {
                    if ((attrs & Win32Constants.FileAttributeReadOnly) != 0)
                    {
                        entryError = FileOperationResult.Failure(
                            FileOperationKind.DeletePermanently,
                            FileOperationErrorCode.ReadOnlyProtected,
                            sourcePath: fullChild,
                            failedPhase: FileOperationPhase.Scanning);
                        return false;
                    }

                    files.Add(current.Child(fullChild, false, childId));
                }

                reportProgress(new FileOperationProgress(
                    FileOperationKind.DeletePermanently,
                    FileOperationPhase.Scanning,
                    TotalItems: files.Count + dirs.Count,
                    IsIndeterminate: true,
                    CanCancel: true));
                return true;
            }, token);

            if (entryError is not null)
                return entryError;

            if (enumErr != 0)
            {
                return Win32ErrorMapper.MapFailure(
                    FileOperationKind.DeletePermanently,
                    enumErr,
                    currentDir,
                    null,
                    FileOperationPhase.Scanning);
            }
        }

        // Order: all files first, then directories from deepest leaves up to root.
        orderedTargets.AddRange(files);
        foreach (var (target, _) in dirs.OrderByDescending(static d => d.Depth))
            orderedTargets.Add(target);

        return null;
    }
}

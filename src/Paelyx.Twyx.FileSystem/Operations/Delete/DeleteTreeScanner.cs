using System.Runtime.InteropServices;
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
        var queue = new Queue<(string Path, FileObjectId Id, int Depth)>();

        dirs.Add((new DeletePlanItem(rootDir, rootParentDir, IsDirectory: true, rootId, rootParentId), 0));
        queue.Enqueue((rootDir, rootId, 0));

        while (queue.Count > 0)
        {
            token.ThrowIfCancellationRequested();
            var (currentDir, currentDirId, depth) = queue.Dequeue();
            using var guard = new DirectoryGuard();
            var guardError = guard.HoldChain(currentDir, expected: currentDirId);
            if (guardError != FileOperationErrorCode.None)
            {
                return FileOperationResult.Failure(
                    FileOperationKind.DeletePermanently,
                    guardError,
                    sourcePath: currentDir,
                    failedPhase: FileOperationPhase.Scanning,
                    refreshPlan: new OperationRefreshPlan([rootParentDir]));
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

                if (!FileIdentity.TryGet(fullChild, out var childId))
                {
                    var idErr = Marshal.GetLastPInvokeError();
                    entryError = Win32ErrorMapper.MapFailure(
                        FileOperationKind.DeletePermanently,
                        idErr == 0 ? Win32Constants.ErrorAccessDenied : idErr,
                        fullChild,
                        null,
                        FileOperationPhase.Scanning);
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
                    dirs.Add((new DeletePlanItem(fullChild, currentDir, IsDirectory: true, childId, currentDirId), depth + 1));
                    queue.Enqueue((fullChild, childId, depth + 1));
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

                    files.Add(new DeletePlanItem(fullChild, currentDir, IsDirectory: false, childId, currentDirId));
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

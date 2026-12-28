using System.Runtime.InteropServices;
using Paelyx.Twyx.Application.Navigation.Refresh;
using Paelyx.Twyx.Application.Operations;
using Paelyx.Twyx.Application.Paths;
using Paelyx.Twyx.FileSystem.Inspection;
using Paelyx.Twyx.FileSystem.Interop;

namespace Paelyx.Twyx.FileSystem.Operations.Delete;

internal static class DeleteEngine
{
    public static FileOperationResult ExecuteDeletePermanently(
        DeletionTarget target,
        Action<FileOperationProgress> reportProgress,
        CancellationToken token,
        Action? beforeDeleteHookForTest = null)
    {
        token.ThrowIfCancellationRequested();
        if (DeletionTargetValidator.Verify(target, FileOperationKind.DeletePermanently) is { } failure)
            return failure;

        bool RootInvalidated() =>
            DeletionTargetValidator.Verify(target, FileOperationKind.DeletePermanently)?.SourceInvalidated == true;

        var displayTarget = target.Path;
        var parentDir = PathComparison.GetParentPath(displayTarget)!;
        if (!FileIdentity.TryGet(parentDir, out var rootParentId))
        {
            var err = Marshal.GetLastPInvokeError();
            return Win32ErrorMapper.MapFailure(
                FileOperationKind.DeletePermanently,
                err == 0 ? Win32Constants.ErrorAccessDenied : err,
                parentDir,
                null,
                FileOperationPhase.Scanning);
        }

        var rootTargetId = new FileObjectId(
            target.VolumeSerialNumber,
            (uint)(target.FileIndex >> 32),
            (uint)target.FileIndex,
            target.IsDirectory ? Win32Constants.FileAttributeDirectory : 0);

        // 1. Collect deletion plan from leaves to root with exact (ExpectedId, ExpectedParentId),
        // checking traversal, links, and ReadOnly before modifying anything.
        reportProgress(new FileOperationProgress(
            FileOperationKind.DeletePermanently,
            FileOperationPhase.Scanning,
            IsIndeterminate: true,
            CanCancel: true));

        var items = new List<DeletePlanItem>();
        if (!target.IsDirectory)
        {
            items.Add(new DeletePlanItem(displayTarget, parentDir, IsDirectory: false, rootTargetId, rootParentId));
        }
        else
        {
            var scanErr = DeleteTreeScanner.Scan(displayTarget, parentDir, rootTargetId, rootParentId, items, reportProgress, token);
            if (scanErr is not null)
                return scanErr with { SourceInvalidated = RootInvalidated() };
        }

        beforeDeleteHookForTest?.Invoke();

        // Verify the target and its parent before deleting even the first descendant.
        using var parents = new DirectoryGuard();
        var error = parents.HoldChain(parentDir, expected: rootParentId);
        if (error != FileOperationErrorCode.None)
            return FileOperationResult.Failure(FileOperationKind.DeletePermanently, error, sourcePath: displayTarget,
                sourceInvalidated: RootInvalidated());

        if (DeletionTargetValidator.Verify(target, FileOperationKind.DeletePermanently) is { } changed)
            return changed;

        // 2. Delete one verified item at a time from leaves to root by open handle, checking cancellation between items.
        var total = items.Count;
        var deletedCount = 0;
        var modifiedDirs = new HashSet<string>(StringComparer.OrdinalIgnoreCase) { parentDir };

        for (var i = 0; i < total; i++)
        {
            var item = items[i];
            if (token.IsCancellationRequested)
            {
                if (deletedCount == 0)
                {
                    return FileOperationResult.Failure(
                        FileOperationKind.DeletePermanently,
                        FileOperationErrorCode.Cancelled,
                        sourcePath: displayTarget,
                        cancelled: true,
                        failedPhase: FileOperationPhase.Deleting);
                }

                return FileOperationResult.Failure(
                    FileOperationKind.DeletePermanently,
                    FileOperationErrorCode.PartialCompletion,
                    sourcePath: displayTarget,
                    refreshPlan: new OperationRefreshPlan(
                        [.. modifiedDirs],
                        SelectionKind: RefreshSelectionKind.PreserveCurrent,
                        DeletedPaths: items.Take(deletedCount).Select(static entry => entry.FullPath).ToArray()),
                    deletedCount: deletedCount,
                    stoppedPath: item.FullPath,
                    cancelled: true,
                    sourceInvalidated: RootInvalidated(),
                    failedPhase: FileOperationPhase.Deleting);
            }

            if (!VerifiedItemDeleter.TryDelete(item, out var itemErrCode, out var itemWin32, out var invalidated))
            {
                var code = deletedCount > 0 ? FileOperationErrorCode.PartialCompletion : itemErrCode;

                return FileOperationResult.Failure(
                    FileOperationKind.DeletePermanently,
                    code,
                    sourcePath: displayTarget,
                    refreshPlan: new OperationRefreshPlan(
                        [.. modifiedDirs, item.ParentPath],
                        SelectionKind: RefreshSelectionKind.PreserveCurrent,
                        DeletedPaths: items.Take(deletedCount).Select(static entry => entry.FullPath).ToArray(),
                        InvalidatedMarkPaths: invalidated && item.FullPath != displayTarget ? [item.FullPath] : null),
                    deletedCount: deletedCount,
                    stoppedPath: item.FullPath,
                    win32Error: itemWin32,
                    sourceInvalidated: (item.FullPath == displayTarget && invalidated) || RootInvalidated(),
                    failedPhase: FileOperationPhase.Deleting);
            }

            modifiedDirs.Add(item.ParentPath);

            deletedCount++;
            reportProgress(new FileOperationProgress(
                FileOperationKind.DeletePermanently,
                FileOperationPhase.Deleting,
                Path.GetFileName(item.FullPath),
                ItemsProcessed: deletedCount,
                TotalItems: total,
                IsIndeterminate: false,
                CanCancel: true));
        }

        return FileOperationResult.Success(
            FileOperationKind.DeletePermanently,
            sourcePath: displayTarget,
            refreshPlan: new OperationRefreshPlan(
                [parentDir],
                SelectionKind: RefreshSelectionKind.KeepPositionAfterRemoval,
                DeletedPath: displayTarget),
            deletedCount: deletedCount);
    }
}

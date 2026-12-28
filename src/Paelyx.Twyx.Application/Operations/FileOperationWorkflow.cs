using System.Diagnostics.CodeAnalysis;
using Paelyx.Twyx.Application.Navigation;
using Paelyx.Twyx.Application.Navigation.Refresh;

namespace Paelyx.Twyx.Application.Operations;

public static class FileOperationWorkflow
{
    public static bool TryPlanSingleTransfer(
        NavigationSession session,
        FileOperationKind kind,
        [NotNullWhen(true)] out TransferRequestPlan? plan)
    {
        plan = null;
        var active = session.Active;
        var inactive = session.Inactive;
        if (!active.IsReadyForEntryOperation || !inactive.IsReadyForDirectoryOperation)
            return false;

        if (active.SelectedEntry is not { } selected)
            return false;

        plan = new TransferRequestPlan(
            kind,
            active.CaptureAnchor(),
            selected.FullPath,
            selected.Entry.IsDirectory,
            inactive.Path);
        return true;
    }

    public static bool TryPlanSingleDeletion(
        NavigationSession session,
        FileOperationKind kind,
        bool recycleAvailable,
        [NotNullWhen(true)] out DeletionPreparationPlan? plan)
    {
        plan = null;
        var active = session.Active;
        if ((kind == FileOperationKind.Recycle && !recycleAvailable) ||
            !active.IsReadyForEntryOperation ||
            active.SelectedEntry is not { } selected)
        {
            return false;
        }

        plan = new DeletionPreparationPlan(
            kind,
            active.CaptureAnchor(),
            selected.FullPath,
            selected.Entry.IsDirectory);
        return true;
    }

    public static FileOperationResult PrepareDeletion(
        IFileOperations operations,
        DeletionPreparationPlan plan,
        CancellationToken token) =>
        operations.PrepareDeletion(plan.SourcePath, plan.SourceIsDirectory, plan.Kind, token);

    public static FileOperationResult ExecuteTransfer(
        IFileOperations operations,
        FileOperationKind kind,
        string sourcePath,
        string resolvedDestination,
        Action<FileOperationProgress> reportProgress,
        CancellationToken token) =>
        kind == FileOperationKind.Copy
            ? operations.Copy(sourcePath, resolvedDestination, reportProgress, token)
            : operations.Move(sourcePath, resolvedDestination, reportProgress, token);

    public static FileOperationResult ExecuteDeletion(
        IFileOperations operations,
        IRecycleBin? recycleBin,
        FileOperationKind kind,
        DeletionTarget target,
        Action<FileOperationProgress> reportProgress,
        CancellationToken token) =>
        kind == FileOperationKind.Recycle
            ? recycleBin is not null
                ? recycleBin.Recycle(target, token)
                : FileOperationResult.Failure(kind, FileOperationErrorCode.RecycleBinUnavailable, sourcePath: target.Path)
            : operations.DeletePermanently(target, reportProgress, token);

    public static OperationRefreshPlan? BuildRefreshPlan(FileOperationResult result, PaneSelectionAnchor? anchor)
    {
        if (result.RefreshPlan is not { } plan)
            return null;

        return anchor is not null && plan.OriginAnchor is null
            ? plan with { OriginAnchor = anchor }
            : plan;
    }

    public static bool IsCleanSuccessOrCancellation(FileOperationResult result) =>
        result.Succeeded ||
        (result.Cancelled &&
         result.ErrorCode == FileOperationErrorCode.Cancelled &&
         result.DeletedCount == 0 &&
         result.RemainingPaths is null &&
         result.CleanupFailedPath is null);
}

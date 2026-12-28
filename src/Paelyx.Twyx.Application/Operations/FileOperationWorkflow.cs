using Paelyx.Twyx.Application.Navigation;
using Paelyx.Twyx.Application.Navigation.Refresh;
using Paelyx.Twyx.Application.Operations.Batch;

namespace Paelyx.Twyx.Application.Operations;

public static class FileOperationWorkflow
{
    public static (TransferRequestPlan? Single, BatchOperationSnapshot? Batch) PlanTransfer(
        NavigationSession session, FileOperationKind kind)
    {
        if (kind is not (FileOperationKind.Copy or FileOperationKind.Move))
            return default;

        var active = session.Active;
        if (active.HasMarks)
        {
            BatchOperationPlanner.TryCreateTransferSnapshot(session, kind, out var snapshot);
            return (null, snapshot);
        }

        if (!active.IsReadyForEntryOperation || !session.Inactive.IsReadyForDirectoryOperation ||
            active.SelectedEntry is not { } selected)
            return default;

        return (new TransferRequestPlan(session.CaptureOperationAnchor(), selected.FullPath, session.Inactive.Path), null);
    }

    public static (DeletionPreparationPlan? Single, BatchOperationSnapshot? Batch) PlanDeletion(
        NavigationSession session, FileOperationKind kind, bool recycleAvailable)
    {
        if (kind is not (FileOperationKind.Recycle or FileOperationKind.DeletePermanently))
            return default;

        var active = session.Active;
        if (active.HasMarks)
        {
            BatchOperationPlanner.TryCreateDeletionSnapshot(session, kind, recycleAvailable, out var snapshot);
            return (null, snapshot);
        }

        if ((kind == FileOperationKind.Recycle && !recycleAvailable) ||
            !active.IsReadyForEntryOperation || active.SelectedEntry is not { } selected)
            return default;

        return (new DeletionPreparationPlan(kind, session.CaptureOperationAnchor(), selected.FullPath,
            selected.Entry.IsDirectory), null);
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

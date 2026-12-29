using Paelyx.Twyx.Application.Navigation;
using Paelyx.Twyx.Application.Navigation.Refresh;
using Paelyx.Twyx.Application.Operations.Batch;

namespace Paelyx.Twyx.Application.Operations;

public static class FileOperationWorkflow
{
    public static (TransferRequestPlan? Single, BatchSelection? Batch) PlanTransfer(
        NavigationSession session, FileOperationKind kind)
    {
        if (kind is not (FileOperationKind.Copy or FileOperationKind.Move))
            return default;

        var active = session.Active;
        if (active.HasMarks)
            return active.IsReadyForDirectoryOperation && session.Inactive.IsReadyForDirectoryOperation
                ? (null, new BatchSelection(kind, session.CaptureOperationAnchor(), session.Inactive.Path))
                : default;

        if (!active.IsReadyForEntryOperation || !session.Inactive.IsReadyForDirectoryOperation ||
            active.SelectedEntry is not { } selected)
            return default;

        return (new TransferRequestPlan(session.CaptureOperationAnchor(), selected.FullPath, session.Inactive.Path), null);
    }

    public static (DeletionPreparationPlan? Single, BatchSelection? Batch) PlanDeletion(
        NavigationSession session, FileOperationKind kind, bool recycleAvailable)
    {
        if (kind is not (FileOperationKind.Recycle or FileOperationKind.DeletePermanently))
            return default;

        var active = session.Active;
        if ((kind == FileOperationKind.Recycle && !recycleAvailable) || !active.IsReadyForDirectoryOperation)
            return default;

        if (active.HasMarks)
            return (null, new BatchSelection(kind, session.CaptureOperationAnchor(), null));

        if (!active.IsReadyForEntryOperation || active.SelectedEntry is not { } selected)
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
        var plan = result.RefreshPlan;
        if (result.SourceInvalidated)
        {
            // A scan failure can report the child where it stopped instead of the selected root.
            var source = anchor?.EntryName is { } name ? Path.Combine(anchor.ParentPath, name) : result.SourcePath;
            if (source is { Length: > 0 })
            {
                plan ??= new OperationRefreshPlan([]);
                plan = plan with { InvalidatedMarkPaths = [source] };
            }
        }

        if (plan is null)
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

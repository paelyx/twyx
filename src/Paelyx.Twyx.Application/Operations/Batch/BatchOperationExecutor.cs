using Paelyx.Twyx.Application.Navigation.Refresh;
using Paelyx.Twyx.Application.Paths;

namespace Paelyx.Twyx.Application.Operations.Batch;

public static class BatchOperationExecutor
{
    public static FileOperationResult ExecuteTransfer(
        BatchTransferPlan plan,
        IFileOperations operations,
        Action<FileOperationProgress> reportProgress,
        CancellationToken token)
    {
        var snapshot = plan.Snapshot;
        var total = plan.Targets.Count;
        var outcomes = new List<BatchItemOutcome>(total);

        // Phase 1: Sequentially revalidate EVERY confirmed target BEFORE the first write.
        var revalidation = RevalidateAllTransfers(plan, operations, reportProgress, token);
        if (revalidation is { FailedIndex: int failIdx, FailureResult: var failRes, Cancelled: var cancelled })
        {
            for (var i = 0; i < total; i++)
            {
                var t = plan.Targets[i];
                if (i == failIdx)
                {
                    outcomes.Add(new BatchItemOutcome(
                        t.Target,
                        t.DestinationPath,
                        cancelled ? BatchItemStatus.Cancelled : BatchItemStatus.Failed,
                        failRes));
                }
                else
                {
                    outcomes.Add(new BatchItemOutcome(
                        t.Target,
                        t.DestinationPath,
                        BatchItemStatus.NotStarted,
                        SkipReason: cancelled
                            ? "Cancelled during pre-write validation."
                            : "Stopped before writing because a batch precheck failed."));
                }
            }

            return BuildFinalResult(
                snapshot.Kind,
                snapshot,
                outcomes,
                stoppedEarly: true,
                cancelled: cancelled,
                stopReason: cancelled
                    ? "Operation cancelled before writing."
                    : "Pre-write validation failed; no items were modified.");
        }

        // Phase 2: Execute targets sequentially, stopping on first failure, partial completion, or cancellation.
        var stoppedEarly = false;
        var wasCancelled = false;
        string? stopReason = null;

        for (var i = 0; i < total; i++)
        {
            var item = plan.Targets[i];
            if (token.IsCancellationRequested)
            {
                wasCancelled = true;
                stoppedEarly = true;
                stopReason = "Operation cancelled by user.";
                AppendNotStarted(outcomes, plan.Targets, i, "Cancelled before starting.");
                break;
            }

            var currentNumber = i + 1;
            void ReportItemProgress(FileOperationProgress progress) =>
                reportProgress(progress with
                {
                    BatchCurrentTarget = currentNumber,
                    BatchTotalTargets = total
                });

            ReportItemProgress(new FileOperationProgress(
                snapshot.Kind,
                snapshot.Kind == FileOperationKind.Copy ? FileOperationPhase.Scanning : FileOperationPhase.Moving,
                item.Target.RootMark.Name,
                IsIndeterminate: true,
                CanCancel: true));

            FileOperationResult itemResult;
            try
            {
                itemResult = snapshot.Kind == FileOperationKind.Copy
                    ? operations.Copy(item.SourcePath, item.DestinationPath, ReportItemProgress, item.IsDirectory, item.SourceIdentity, token)
                    : operations.Move(item.SourcePath, item.DestinationPath, ReportItemProgress, item.IsDirectory, item.SourceIdentity, token);
            }
            catch (OperationCanceledException) when (token.IsCancellationRequested)
            {
                itemResult = FileOperationResult.Failure(
                    snapshot.Kind,
                    FileOperationErrorCode.Cancelled,
                    sourcePath: item.SourcePath,
                    targetPath: item.DestinationPath,
                    cancelled: true);
            }
            catch (Exception ex) when (ex is not OutOfMemoryException)
            {
                itemResult = FileOperationResult.Failure(
                    snapshot.Kind,
                    FileOperationErrorCode.IoError,
                    sourcePath: item.SourcePath,
                    targetPath: item.DestinationPath,
                    win32Error: FileOperationResult.GetSystemErrorCode(ex));
            }

            var status = ClassifyResult(itemResult);
            outcomes.Add(new BatchItemOutcome(item.Target, item.DestinationPath, status, itemResult));

            if (status != BatchItemStatus.Succeeded)
            {
                stoppedEarly = true;
                wasCancelled = status == BatchItemStatus.Cancelled || itemResult.Cancelled;
                stopReason = wasCancelled
                    ? "Operation cancelled."
                    : status == BatchItemStatus.Partial
                        ? "Stopped after partial completion."
                        : "Stopped after an error.";
                AppendNotStarted(
                    outcomes,
                    plan.Targets,
                    i + 1,
                    wasCancelled ? "Cancelled before starting." : "Skipped after earlier failure.");
                break;
            }
        }

        return BuildFinalResult(snapshot.Kind, snapshot, outcomes, stoppedEarly, wasCancelled, stopReason);
    }

    public static FileOperationResult ExecuteDeletion(
        BatchDeletionPlan plan,
        IFileOperations operations,
        IRecycleBin? recycleBin,
        Action<FileOperationProgress> reportProgress,
        CancellationToken token)
    {
        var snapshot = plan.Snapshot;
        var total = plan.Targets.Count;
        var outcomes = new List<BatchItemOutcome>(total);

        // Phase 1: Sequentially revalidate EVERY prepared DeletionTarget BEFORE deleting the first item.
        var revalidation = RevalidateAllDeletions(plan, operations, reportProgress, token);
        if (revalidation is { FailedIndex: int failIdx, FailureResult: var failRes, Cancelled: var cancelled })
        {
            for (var i = 0; i < total; i++)
            {
                var t = plan.Targets[i];
                if (i == failIdx)
                {
                    outcomes.Add(new BatchItemOutcome(
                        t.Target,
                        DestinationPath: null,
                        cancelled ? BatchItemStatus.Cancelled : BatchItemStatus.Failed,
                        failRes));
                }
                else
                {
                    outcomes.Add(new BatchItemOutcome(
                        t.Target,
                        DestinationPath: null,
                        BatchItemStatus.NotStarted,
                        SkipReason: cancelled
                            ? "Cancelled during pre-delete validation."
                            : "Stopped before deleting because a target changed or could not be verified."));
                }
            }

            return BuildFinalResult(
                snapshot.Kind,
                snapshot,
                outcomes,
                stoppedEarly: true,
                cancelled: cancelled,
                stopReason: cancelled
                    ? "Operation cancelled before deleting."
                    : "Pre-delete verification failed; no items were deleted.");
        }

        // Phase 2: Execute deletions sequentially.
        var stoppedEarly = false;
        var wasCancelled = false;
        string? stopReason = null;

        for (var i = 0; i < total; i++)
        {
            var item = plan.Targets[i];
            if (token.IsCancellationRequested)
            {
                wasCancelled = true;
                stoppedEarly = true;
                stopReason = "Operation cancelled by user.";
                AppendNotStartedDeletions(outcomes, plan.Targets, i, "Cancelled before starting.");
                break;
            }

            var currentNumber = i + 1;
            var isRecycle = snapshot.Kind == FileOperationKind.Recycle;
            void ReportItemProgress(FileOperationProgress progress) =>
                reportProgress(progress with
                {
                    BatchCurrentTarget = currentNumber,
                    BatchTotalTargets = total
                });

            ReportItemProgress(new FileOperationProgress(
                snapshot.Kind,
                isRecycle ? FileOperationPhase.Recycling : FileOperationPhase.Scanning,
                item.Target.RootMark.Name,
                IsIndeterminate: true,
                CanCancel: !isRecycle || i < total - 1));

            FileOperationResult itemResult;
            try
            {
                itemResult = FileOperationWorkflow.ExecuteDeletion(
                    operations,
                    recycleBin,
                    snapshot.Kind,
                    item.DeletionTarget,
                    ReportItemProgress,
                    token);
            }
            catch (OperationCanceledException) when (token.IsCancellationRequested)
            {
                itemResult = FileOperationResult.Failure(
                    snapshot.Kind,
                    FileOperationErrorCode.Cancelled,
                    sourcePath: item.DeletionTarget.Path,
                    cancelled: true);
            }
            catch (Exception ex) when (ex is not OutOfMemoryException)
            {
                itemResult = FileOperationResult.Failure(
                    snapshot.Kind,
                    FileOperationErrorCode.IoError,
                    sourcePath: item.DeletionTarget.Path,
                    win32Error: FileOperationResult.GetSystemErrorCode(ex));
            }

            var status = ClassifyResult(itemResult);
            outcomes.Add(new BatchItemOutcome(item.Target, DestinationPath: null, status, itemResult));

            if (status != BatchItemStatus.Succeeded)
            {
                stoppedEarly = true;
                wasCancelled = status == BatchItemStatus.Cancelled || itemResult.Cancelled;
                stopReason = wasCancelled
                    ? "Operation cancelled."
                    : status == BatchItemStatus.Partial
                        ? "Stopped after partial completion."
                        : "Stopped after an error.";
                AppendNotStartedDeletions(
                    outcomes,
                    plan.Targets,
                    i + 1,
                    wasCancelled ? "Cancelled before starting." : "Skipped after earlier failure.");
                break;
            }
        }

        return BuildFinalResult(snapshot.Kind, snapshot, outcomes, stoppedEarly, wasCancelled, stopReason);
    }

    private static (int FailedIndex, FileOperationResult FailureResult, bool Cancelled)? RevalidateAllTransfers(
        BatchTransferPlan plan,
        IFileOperations operations,
        Action<FileOperationProgress> reportProgress,
        CancellationToken token)
    {
        var seenDestinations = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var total = plan.Targets.Count;

        for (var i = 0; i < total; i++)
        {
            var item = plan.Targets[i];
            if (token.IsCancellationRequested)
            {
                return (i, FileOperationResult.Failure(
                    plan.Snapshot.Kind,
                    FileOperationErrorCode.Cancelled,
                    sourcePath: item.SourcePath,
                    targetPath: item.DestinationPath,
                    cancelled: true), true);
            }

            reportProgress(new FileOperationProgress(
                plan.Snapshot.Kind,
                FileOperationPhase.Scanning,
                item.Target.RootMark.Name,
                ItemsProcessed: i,
                TotalItems: total,
                IsIndeterminate: true,
                CanCancel: true,
                BatchCurrentTarget: i + 1,
                BatchTotalTargets: total));

            if (!seenDestinations.Add(item.DestinationPath))
            {
                return (i, FileOperationResult.Failure(
                    plan.Snapshot.Kind,
                    FileOperationErrorCode.NameAlreadyExists,
                    sourcePath: item.SourcePath,
                    targetPath: item.DestinationPath), false);
            }

            TransferPrecheckResult precheck;
            try
            {
                precheck = operations.ValidateTransferTarget(
                    plan.Snapshot.Kind,
                    item.SourcePath,
                    item.IsDirectory,
                    item.DestinationPath,
                    token);
            }
            catch (OperationCanceledException) when (token.IsCancellationRequested)
            {
                return (i, FileOperationResult.Failure(
                    plan.Snapshot.Kind,
                    FileOperationErrorCode.Cancelled,
                    sourcePath: item.SourcePath,
                    targetPath: item.DestinationPath,
                    cancelled: true), true);
            }

            if (!precheck.IsValid)
            {
                var parent = PathComparison.GetParentPath(item.SourcePath);
                var dstParent = PathComparison.GetParentPath(item.DestinationPath);
                var dirs = new List<string>(2);
                if (!string.IsNullOrEmpty(parent))
                    dirs.Add(parent);
                if (!string.IsNullOrEmpty(dstParent))
                    dirs.Add(dstParent);

                return (i, FileOperationResult.Failure(
                    plan.Snapshot.Kind,
                    precheck.ErrorCode,
                    sourcePath: item.SourcePath,
                    targetPath: item.DestinationPath,
                    refreshPlan: dirs.Count > 0 ? new OperationRefreshPlan(dirs) : null,
                    win32Error: precheck.Win32Error), false);
            }

            if (item.SourceIdentity is { } expectedId &&
                precheck.SourceIdentity is { } currentId &&
                expectedId != currentId)
            {
                var parent = PathComparison.GetParentPath(item.SourcePath);
                return (i, FileOperationResult.Failure(
                    plan.Snapshot.Kind,
                    FileOperationErrorCode.VerificationMismatch,
                    sourcePath: item.SourcePath,
                    targetPath: item.DestinationPath,
                    refreshPlan: !string.IsNullOrEmpty(parent) ? new OperationRefreshPlan([parent]) : null), false);
            }
        }

        return null;
    }

    private static (int FailedIndex, FileOperationResult FailureResult, bool Cancelled)? RevalidateAllDeletions(
        BatchDeletionPlan plan,
        IFileOperations operations,
        Action<FileOperationProgress> reportProgress,
        CancellationToken token)
    {
        var total = plan.Targets.Count;
        for (var i = 0; i < total; i++)
        {
            var item = plan.Targets[i];
            if (token.IsCancellationRequested)
            {
                return (i, FileOperationResult.Failure(
                    plan.Snapshot.Kind,
                    FileOperationErrorCode.Cancelled,
                    sourcePath: item.DeletionTarget.Path,
                    cancelled: true), true);
            }

            reportProgress(new FileOperationProgress(
                plan.Snapshot.Kind,
                FileOperationPhase.Scanning,
                item.Target.RootMark.Name,
                ItemsProcessed: i,
                TotalItems: total,
                IsIndeterminate: true,
                CanCancel: true,
                BatchCurrentTarget: i + 1,
                BatchTotalTargets: total));

            FileOperationResult check;
            try
            {
                check = operations.PrepareDeletion(
                    item.DeletionTarget.Path,
                    item.DeletionTarget.IsDirectory,
                    plan.Snapshot.Kind,
                    token);
            }
            catch (OperationCanceledException) when (token.IsCancellationRequested)
            {
                return (i, FileOperationResult.Failure(
                    plan.Snapshot.Kind,
                    FileOperationErrorCode.Cancelled,
                    sourcePath: item.DeletionTarget.Path,
                    cancelled: true), true);
            }

            if (!check.Succeeded || check.PreparedDeletion is null)
                return (i, check, false);

            if (check.PreparedDeletion != item.DeletionTarget)
            {
                var parent = PathComparison.GetParentPath(item.DeletionTarget.Path);
                return (i, FileOperationResult.Failure(
                    plan.Snapshot.Kind,
                    FileOperationErrorCode.VerificationMismatch,
                    sourcePath: item.DeletionTarget.Path,
                    refreshPlan: !string.IsNullOrEmpty(parent) ? new OperationRefreshPlan([parent]) : null), false);
            }
        }

        return null;
    }

    private static BatchItemStatus ClassifyResult(FileOperationResult result)
    {
        if (result.Succeeded)
            return BatchItemStatus.Succeeded;
        if (result.ErrorCode == FileOperationErrorCode.PartialCompletion)
            return BatchItemStatus.Partial;
        if (result.Cancelled || result.ErrorCode == FileOperationErrorCode.Cancelled)
            return BatchItemStatus.Cancelled;
        return BatchItemStatus.Failed;
    }

    private static void AppendNotStarted(
        List<BatchItemOutcome> outcomes,
        IReadOnlyList<BatchTransferTarget> targets,
        int startIndex,
        string reason)
    {
        for (var i = startIndex; i < targets.Count; i++)
            outcomes.Add(new BatchItemOutcome(targets[i].Target, targets[i].DestinationPath, BatchItemStatus.NotStarted, SkipReason: reason));
    }

    private static void AppendNotStartedDeletions(
        List<BatchItemOutcome> outcomes,
        IReadOnlyList<BatchPreparedDeletionTarget> targets,
        int startIndex,
        string reason)
    {
        for (var i = startIndex; i < targets.Count; i++)
            outcomes.Add(new BatchItemOutcome(targets[i].Target, DestinationPath: null, BatchItemStatus.NotStarted, SkipReason: reason));
    }

    private static FileOperationResult BuildFinalResult(
        FileOperationKind kind,
        BatchOperationSnapshot snapshot,
        List<BatchItemOutcome> outcomes,
        bool stoppedEarly,
        bool cancelled,
        string? stopReason)
    {
        var refreshPlan = MergeRefreshPlans(kind, snapshot, outcomes);
        var batchResult = new BatchExecutionResult(kind, snapshot, outcomes, stoppedEarly, cancelled, stopReason, refreshPlan);

        var deletedTotal = outcomes.Sum(static o => o.Result?.DeletedCount ?? 0);
        if (batchResult.AllSucceeded)
        {
            return new FileOperationResult(
                kind,
                Succeeded: true,
                RefreshPlan: refreshPlan,
                DeletedCount: deletedTotal,
                BatchResult: batchResult);
        }

        if (batchResult.IsCleanCancellation)
        {
            return new FileOperationResult(
                kind,
                Succeeded: false,
                Cancelled: true,
                ErrorCode: FileOperationErrorCode.Cancelled,
                RefreshPlan: refreshPlan,
                BatchResult: batchResult);
        }

        var errorCode = batchResult.SucceededCount > 0 || batchResult.PartialCount > 0
            ? FileOperationErrorCode.PartialCompletion
            : outcomes.FirstOrDefault(static o => o.Status is BatchItemStatus.Failed or BatchItemStatus.Partial)?.Result?.ErrorCode
              ?? FileOperationErrorCode.IoError;

        return new FileOperationResult(
            kind,
            Succeeded: false,
            Cancelled: cancelled,
            ErrorCode: errorCode,
            RefreshPlan: refreshPlan,
            DeletedCount: deletedTotal,
            BatchResult: batchResult);
    }

    public static OperationRefreshPlan? MergeRefreshPlans(
        FileOperationKind kind,
        BatchOperationSnapshot snapshot,
        IReadOnlyList<BatchItemOutcome> outcomes)
    {
        var affectedDirs = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var deletedPaths = new HashSet<string>(StringComparer.Ordinal);
        var renames = new List<PathRename>();
        var anyRemovedFromSource = false;

        foreach (var outcome in outcomes)
        {
            var plan = outcome.Result?.RefreshPlan;
            if (plan is null)
                continue;

            foreach (var dir in plan.AffectedDirectories)
            {
                var norm = PathComparison.Normalize(dir);
                if (norm.Length > 0)
                    affectedDirs.Add(norm);
            }

            if (plan.DeletedPath is { Length: > 0 } deleted)
                deletedPaths.Add(PathComparison.Normalize(deleted));

            if (plan.DeletedPaths is not null)
            {
                foreach (var path in plan.DeletedPaths)
                {
                    var norm = PathComparison.Normalize(path);
                    if (norm.Length > 0)
                        deletedPaths.Add(norm);
                }
            }

            foreach (var rename in plan.GetAllRenames())
                renames.Add(rename);

            if (outcome.Status == BatchItemStatus.Succeeded &&
                kind is FileOperationKind.Move or FileOperationKind.Recycle or FileOperationKind.DeletePermanently)
            {
                anyRemovedFromSource = true;
            }
        }

        if (affectedDirs.Count == 0 && deletedPaths.Count == 0 && renames.Count == 0)
            return null;

        return new OperationRefreshPlan(
            [.. affectedDirs],
            OriginAnchor: snapshot.Anchor,
            SelectionKind: anyRemovedFromSource ? RefreshSelectionKind.KeepPositionAfterRemoval : RefreshSelectionKind.PreserveCurrent,
            RenamedPath: renames.Count == 1 ? renames[0] : null,
            RenamedPaths: renames.Count > 1 ? renames : null,
            DeletedPaths: deletedPaths.Count > 0 ? [.. deletedPaths] : null);
    }
}

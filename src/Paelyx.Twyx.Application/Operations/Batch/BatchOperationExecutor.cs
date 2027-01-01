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
        var failure = RevalidateAllTransfers(plan, operations, reportProgress, token);
        if (failure is { } stop)
            return ValidationFailure(plan.Snapshot, stop.FailedIndex, stop.FailureResult, i => plan.Targets[i].DestinationPath);

        var copy = plan.Snapshot.Kind == FileOperationKind.Copy;
        return Execute(plan.Snapshot, copy ? FileOperationPhase.Scanning : FileOperationPhase.Moving,
            i => plan.Targets[i].DestinationPath, (i, report) =>
            {
                var item = plan.Targets[i];
                if (!copy && item.MoveRemainder is { } remainder)
                    return remainder.ResumeMove(item.DestinationPath, report, token);
                return copy
                    ? operations.Copy(item.SourcePath, item.DestinationPath, report, item.IsDirectory, item.SourceIdentity, token)
                    : operations.Move(item.SourcePath, item.DestinationPath, report, item.IsDirectory, item.SourceIdentity, token);
            }, reportProgress, token);
    }

    public static FileOperationResult ExecuteDeletion(
        BatchDeletionPlan plan,
        IFileOperations operations,
        IRecycleBin? recycleBin,
        Action<FileOperationProgress> reportProgress,
        CancellationToken token)
    {
        var failure = RevalidateAllDeletions(plan, operations, reportProgress, token);
        if (failure is { } stop)
            return ValidationFailure(plan.Snapshot, stop.FailedIndex, stop.FailureResult);

        var kind = plan.Snapshot.Kind;
        return Execute(plan.Snapshot, kind == FileOperationKind.Recycle ? FileOperationPhase.Recycling : FileOperationPhase.Scanning,
            static _ => null, (i, report) => FileOperationWorkflow.ExecuteDeletion(
                operations, recycleBin, kind, plan.Targets[i].DeletionTarget, report, token), reportProgress, token);
    }

    internal static FileOperationResult ValidationFailure(
        BatchOperationSnapshot snapshot, int failedIndex, FileOperationResult failure, Func<int, string?>? destination = null)
    {
        var status = ClassifyResult(failure);
        var outcomes = snapshot.EffectiveTargets.Select((target, i) => i == failedIndex
            ? new BatchItemOutcome(target, destination?.Invoke(i), status, failure)
            : new BatchItemOutcome(target, destination?.Invoke(i), BatchItemStatus.NotStarted)).ToList();
        return BuildFinalResult(snapshot, outcomes, status == BatchItemStatus.Cancelled
            ? BatchStopReason.ValidationCancelled
            : BatchStopReason.ValidationFailed);
    }

    private static FileOperationResult Execute(
        BatchOperationSnapshot snapshot,
        FileOperationPhase phase,
        Func<int, string?> destination,
        Func<int, Action<FileOperationProgress>, FileOperationResult> run,
        Action<FileOperationProgress> reportProgress,
        CancellationToken token)
    {
        var total = snapshot.EffectiveTargetCount;
        var outcomes = new List<BatchItemOutcome>(total);
        BatchStopReason? stop = null;
        for (var i = 0; i < total; i++)
        {
            var target = snapshot.EffectiveTargets[i];
            var path = destination(i);
            if (token.IsCancellationRequested)
                stop ??= BatchStopReason.Cancelled;
            if (stop is not null)
            {
                outcomes.Add(new BatchItemOutcome(target, path, BatchItemStatus.NotStarted));
                continue;
            }

            var number = i + 1;
            void Report(FileOperationProgress progress) =>
                reportProgress(progress with { BatchCurrentTarget = number, BatchTotalTargets = total });

            FileOperationResult result;
            try
            {
                Report(new FileOperationProgress(snapshot.Kind, phase, target.Name,
                    IsIndeterminate: true, CanCancel: phase != FileOperationPhase.Recycling || number < total));
                token.ThrowIfCancellationRequested();
                result = run(i, Report);
            }
            catch (OperationCanceledException) when (token.IsCancellationRequested)
            {
                result = FileOperationResult.Failure(snapshot.Kind, FileOperationErrorCode.Cancelled,
                    sourcePath: target.SourcePath, targetPath: path, cancelled: true);
            }
            catch (Exception ex) when (ex is not OutOfMemoryException)
            {
                result = FileOperationResult.Failure(snapshot.Kind, FileOperationErrorCode.IoError,
                    sourcePath: target.SourcePath, targetPath: path, win32Error: FileOperationResult.GetSystemErrorCode(ex));
            }

            var status = ClassifyResult(result);
            outcomes.Add(new BatchItemOutcome(target, path, status, result));
            stop = status switch
            {
                BatchItemStatus.Succeeded => null,
                BatchItemStatus.Cancelled => BatchStopReason.Cancelled,
                BatchItemStatus.Partial when result.Cancelled => BatchStopReason.Cancelled,
                BatchItemStatus.Partial => BatchStopReason.PartialCompletion,
                _ => BatchStopReason.Failed
            };
        }

        return BuildFinalResult(snapshot, outcomes, stop);
    }

    private static (int FailedIndex, FileOperationResult FailureResult)? RevalidateAllTransfers(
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
                    cancelled: true));
            }

            reportProgress(new FileOperationProgress(
                plan.Snapshot.Kind,
                FileOperationPhase.Scanning,
                item.Target.Name,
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
                    targetPath: item.DestinationPath));
            }

            TransferPrecheckResult precheck;
            try
            {
                if (item.MoveRemainder?.Verify(token) is { } changed)
                    return (i, changed);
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
                    cancelled: true));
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
                    win32Error: precheck.Win32Error,
                    sourceInvalidated: precheck.SourceInvalidated));
            }

            if (item.SourceIdentity is null || item.SourceIdentity != precheck.SourceIdentity)
            {
                var parent = PathComparison.GetParentPath(item.SourcePath);
                return (i, FileOperationResult.Failure(
                    plan.Snapshot.Kind,
                    FileOperationErrorCode.VerificationMismatch,
                    sourcePath: item.SourcePath,
                    targetPath: item.DestinationPath,
                    sourceInvalidated: item.SourceIdentity is not null && precheck.SourceIdentity is not null,
                    refreshPlan: !string.IsNullOrEmpty(parent) ? new OperationRefreshPlan([parent]) : null));
            }
        }

        return null;
    }

    private static (int FailedIndex, FileOperationResult FailureResult)? RevalidateAllDeletions(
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
                    cancelled: true));
            }

            reportProgress(new FileOperationProgress(
                plan.Snapshot.Kind,
                FileOperationPhase.Scanning,
                item.Target.Name,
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
                    cancelled: true));
            }

            if (!check.Succeeded || check.PreparedDeletion is null)
                return (i, BatchDeletionPreparer.PreparationFailure(check, item.Target));

            if (check.PreparedDeletion != item.DeletionTarget)
            {
                var parent = PathComparison.GetParentPath(item.DeletionTarget.Path);
                return (i, FileOperationResult.Failure(
                    plan.Snapshot.Kind,
                    FileOperationErrorCode.VerificationMismatch,
                    sourcePath: item.DeletionTarget.Path,
                    sourceInvalidated: true,
                    refreshPlan: !string.IsNullOrEmpty(parent) ? new OperationRefreshPlan([parent]) : null));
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

    private static FileOperationResult BuildFinalResult(
        BatchOperationSnapshot snapshot, List<BatchItemOutcome> outcomes, BatchStopReason? stopReason)
    {
        var kind = snapshot.Kind;
        var cancelled = stopReason is BatchStopReason.Cancelled or BatchStopReason.ValidationCancelled;
        var refreshPlan = MergeRefreshPlans(kind, snapshot, outcomes);
        var batchResult = new BatchExecutionResult(kind, snapshot, outcomes, cancelled, stopReason);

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
            : outcomes.FirstOrDefault(static o => o.Status is BatchItemStatus.Failed or BatchItemStatus.Partial or BatchItemStatus.Cancelled)?.Result?.ErrorCode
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

    private static OperationRefreshPlan? MergeRefreshPlans(
        FileOperationKind kind,
        BatchOperationSnapshot snapshot,
        IReadOnlyList<BatchItemOutcome> outcomes)
    {
        var affectedDirs = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var deletedPaths = new HashSet<string>(StringComparer.Ordinal);
        List<string>? invalidatedMarkPaths = null;
        var renames = new List<PathRename>();
        var anchor = snapshot.Anchor;
        var selectedPath = anchor.EntryName is null ? null : Path.Combine(anchor.ParentPath, anchor.EntryName);
        var selectionRemoved = false;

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

            if (plan.InvalidatedMarkPaths is { Count: > 0 } invalidated)
                (invalidatedMarkPaths ??= []).AddRange(invalidated);

            foreach (var rename in plan.GetAllRenames())
                renames.Add(rename);

            if (selectedPath is not null && outcome.Status == BatchItemStatus.Succeeded &&
                kind is FileOperationKind.Move or FileOperationKind.Recycle or FileOperationKind.DeletePermanently &&
                PathComparison.IsExactSameOrDescendant(selectedPath, outcome.SourcePath))
            {
                selectionRemoved = true;
            }
        }

        if (affectedDirs.Count == 0 && deletedPaths.Count == 0 && renames.Count == 0 && invalidatedMarkPaths is null)
            return null;

        return new OperationRefreshPlan(
            [.. affectedDirs],
            OriginAnchor: snapshot.Anchor,
            SelectionKind: selectionRemoved ? RefreshSelectionKind.KeepPositionAfterRemoval : RefreshSelectionKind.PreserveCurrent,
            RenamedPath: renames.Count == 1 ? renames[0] : null,
            RenamedPaths: renames.Count > 1 ? renames : null,
            DeletedPaths: deletedPaths.Count > 0 ? [.. deletedPaths] : null,
            InvalidatedMarkPaths: invalidatedMarkPaths);
    }
}

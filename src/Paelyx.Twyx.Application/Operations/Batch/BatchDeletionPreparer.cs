namespace Paelyx.Twyx.Application.Operations.Batch;

public static class BatchDeletionPreparer
{
    public static FileOperationResult Prepare(
        BatchOperationSnapshot snapshot,
        IFileOperations operations,
        Action<FileOperationProgress> reportProgress,
        CancellationToken token)
    {
        var total = snapshot.EffectiveTargets.Count;
        var prepared = new List<BatchPreparedDeletionTarget>(total);

        for (var i = 0; i < total; i++)
        {
            token.ThrowIfCancellationRequested();

            var effective = snapshot.EffectiveTargets[i];
            reportProgress(new FileOperationProgress(
                snapshot.Kind,
                FileOperationPhase.Scanning,
                effective.RootMark.Name,
                ItemsProcessed: i,
                TotalItems: total,
                IsIndeterminate: true,
                CanCancel: true,
                BatchCurrentTarget: i + 1,
                BatchTotalTargets: total));

            var result = operations.PrepareDeletion(effective.SourcePath, effective.IsDirectory, snapshot.Kind, token);
            if (!result.Succeeded || result.PreparedDeletion is null)
                return BatchOperationExecutor.ValidationFailure(snapshot, i, PreparationFailure(result, effective));

            prepared.Add(new BatchPreparedDeletionTarget(effective, result.PreparedDeletion));
        }

        var plan = new BatchDeletionPlan(snapshot, prepared);
        return new FileOperationResult(
            snapshot.Kind,
            Succeeded: true,
            PreparedBatchDeletion: plan);
    }

    internal static FileOperationResult PreparationFailure(FileOperationResult result, BatchEffectiveTarget target)
    {
        if (result.Succeeded)
            return FileOperationResult.Failure(result.Kind, FileOperationErrorCode.VerificationMismatch, sourcePath: target.SourcePath);

        return result.ErrorCode == FileOperationErrorCode.NotFound && (result.SourcePath is null || result.SourcePath == target.SourcePath)
            ? result with { SourceInvalidated = true }
            : result;
    }
}

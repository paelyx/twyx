using Paelyx.Twyx.Application.Navigation;
using Paelyx.Twyx.Application.Paths;

namespace Paelyx.Twyx.Application.Operations.Batch;

public static class BatchMarkReconciler
{
    public static bool ReconcileAfterBatch(NavigationSession session, BatchExecutionResult batchResult)
    {
        var snapshot = batchResult.Snapshot;
        var sourcePane = snapshot.SourcePane;
        var changed = false;

        // 1. In the source pane, clear successful and invalidated snapshot marks (including covered descendants).
        //    Mark IDs ensure user re-marks or root switches are never clobbered.
        if (PathComparison.AreEqual(sourcePane.Path, snapshot.SourceRootPath))
        {
            var clearedIds = new HashSet<long>();
            foreach (var outcome in batchResult.Items)
            {
                if (outcome.Status != BatchItemStatus.Succeeded && outcome.Result?.SourceInvalidated != true)
                    continue;

                foreach (var covered in outcome.Target.CoveredMarks)
                    clearedIds.Add(covered.MarkId);
            }

            if (clearedIds.Count > 0 && sourcePane.ClearMarksByIds(clearedIds))
                changed = true;
        }

        // 2. For partial or successful removals, also reconcile confirmed deleted paths across BOTH panes
        //    (including hidden marks inside collapsed branches that will not be re-read until expanded).
        var confirmedDeleted = CollectConfirmedDeletedPaths(batchResult);
        if (confirmedDeleted.Count > 0)
        {
            if (session.Left.ReconcileDeletedPaths(confirmedDeleted))
                changed = true;
            if (session.Right.ReconcileDeletedPaths(confirmedDeleted))
                changed = true;
        }

        return changed;
    }

    private static List<string> CollectConfirmedDeletedPaths(BatchExecutionResult batchResult)
    {
        var deleted = new HashSet<string>(StringComparer.Ordinal);
        foreach (var outcome in batchResult.Items)
        {
            var result = outcome.Result;
            if (result is null)
                continue;

            if (outcome.Status == BatchItemStatus.Succeeded &&
                batchResult.Kind is FileOperationKind.Recycle or FileOperationKind.DeletePermanently)
            {
                deleted.Add(PathComparison.Normalize(outcome.SourcePath));
            }

            if (result.RefreshPlan?.DeletedPath is { Length: > 0 } singleDeleted)
                deleted.Add(PathComparison.Normalize(singleDeleted));

            if (result.RefreshPlan?.DeletedPaths is { Count: > 0 } multiDeleted)
            {
                foreach (var path in multiDeleted)
                    deleted.Add(PathComparison.Normalize(path));
            }

            // For partial cross-volume moves, any covered mark not listed in RemainingPaths (and not an ancestor of one) was deleted.
            if (outcome.Status == BatchItemStatus.Partial &&
                batchResult.Kind == FileOperationKind.Move &&
                result.RemainingPaths is { Count: > 0 } remaining)
            {
                var remainingNorm = remaining.Select(PathComparison.Normalize).ToArray();
                foreach (var covered in outcome.Target.CoveredMarks)
                {
                    var stillPresent = remainingNorm.Any(rem =>
                        PathComparison.IsSameOrDescendant(rem, covered.NormalizedPath) ||
                        PathComparison.AreEqual(rem, covered.NormalizedPath));
                    if (!stillPresent)
                        deleted.Add(covered.NormalizedPath);
                }
            }
        }

        return [.. deleted];
    }
}

using Paelyx.Twyx.Application.Navigation;

namespace Paelyx.Twyx.Application.Operations.Batch;

public static class BatchMarkReconciler
{
    public static bool ReconcileAfterBatch(NavigationSession session, BatchExecutionResult batchResult)
    {
        var snapshot = batchResult.Snapshot;
        var source = snapshot.SourcePane;
        var other = source == session.Left ? session.Right : session.Left;
        var clearedIds = new HashSet<long>();
        var invalidated = new HashSet<string>(StringComparer.Ordinal);
        foreach (var outcome in batchResult.Items)
        {
            if (outcome.Result?.SourceInvalidated == true)
                invalidated.Add(outcome.SourcePath);
            else if (outcome.Status != BatchItemStatus.Succeeded)
                continue;

            foreach (var covered in outcome.Target.CoveredMarks)
                clearedIds.Add(covered.MarkId);
        }

        // Confirmed deletions and moves are applied once by the shared refresh path.
        var changed = source.ClearMarksByIds(clearedIds);
        changed |= other.ReconcileDeletedPaths(invalidated, snapshot.Anchor.MarkLimitFor(other));
        return changed;
    }
}

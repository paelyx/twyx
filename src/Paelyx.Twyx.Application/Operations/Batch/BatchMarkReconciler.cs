using Paelyx.Twyx.Application.Navigation;

namespace Paelyx.Twyx.Application.Operations.Batch;

public static class BatchMarkReconciler
{
    internal static bool ReconcilePreview(NavigationSession session, BatchOperationSnapshot snapshot, IReadOnlySet<long> ids)
    {
        var roots = snapshot.EffectiveTargets
            .Where(target => target.CoveredMarks.Count > 0 && ids.Contains(target.CoveredMarks[0].MarkId))
            .Select(target => target.SourcePath)
            .ToHashSet(StringComparer.Ordinal);
        return ClearInvalidated(session, snapshot, ids, roots);
    }

    public static bool ReconcileAfterBatch(NavigationSession session, BatchExecutionResult batchResult)
    {
        var snapshot = batchResult.Snapshot;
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
        return ClearInvalidated(session, snapshot, clearedIds, invalidated);
    }

    private static bool ClearInvalidated(NavigationSession session, BatchOperationSnapshot snapshot,
        IReadOnlySet<long> clearedIds, IReadOnlySet<string> invalidated)
    {
        var source = snapshot.SourcePane;
        var keys = invalidated.Count == 0 ? invalidated : PaneMarks.BuildInvalidationKeys(invalidated);
        var changed = false;
        foreach (var pane in session.EnumerateOpenPanes())
        {
            if (ReferenceEquals(pane, source))
                changed |= pane.ClearMarksByIds(clearedIds);
            else
                changed |= pane.ReconcileInvalidatedPaths(keys, snapshot.Anchor.MarkLimitFor(pane));
        }

        return changed;
    }
}

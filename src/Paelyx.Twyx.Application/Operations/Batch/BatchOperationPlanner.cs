using System.Diagnostics.CodeAnalysis;
using Paelyx.Twyx.Application.Navigation;
using Paelyx.Twyx.Application.Paths;

namespace Paelyx.Twyx.Application.Operations.Batch;

public static class BatchOperationPlanner
{
    public static bool TryCreateTransferSnapshot(
        NavigationSession session,
        FileOperationKind kind,
        [NotNullWhen(true)] out BatchOperationSnapshot? snapshot)
    {
        snapshot = FileOperationWorkflow.PlanTransfer(session, kind).Batch?.Prepare();
        return snapshot is not null;
    }

    public static bool TryCreateDeletionSnapshot(
        NavigationSession session,
        FileOperationKind kind,
        bool recycleAvailable,
        [NotNullWhen(true)] out BatchOperationSnapshot? snapshot)
    {
        snapshot = FileOperationWorkflow.PlanDeletion(session, kind, recycleAvailable).Batch?.Prepare();
        return snapshot is not null;
    }

    public static IReadOnlyList<BatchEffectiveTarget> DeduplicateTargets(
        IReadOnlyList<BatchMarkedItem> orderedItems, CancellationToken token = default)
    {
        if (orderedItems.Count == 0)
            return [];

        // Unmarked case variants may exist. Only exact tree paths establish ancestry.
        var exactDirs = new Dictionary<string, BatchMarkedItem>(StringComparer.Ordinal);
        foreach (var item in orderedItems)
        {
            token.ThrowIfCancellationRequested();
            if (item.IsDirectory)
                exactDirs.Add(item.NormalizedPath, item);
        }

        var targets = new List<BatchEffectiveTarget>(orderedItems.Count);
        if (exactDirs.Count == 0)
        {
            foreach (var item in orderedItems)
            {
                token.ThrowIfCancellationRequested();
                targets.Add(new BatchEffectiveTarget(item.Mark, [item]));
            }
            return targets;
        }

        var coveredByRoot = new Dictionary<long, List<BatchMarkedItem>>();
        var roots = new List<BatchMarkedItem>();
        foreach (var item in orderedItems)
        {
            token.ThrowIfCancellationRequested();
            BatchMarkedItem? highestAncestor = null;
            for (var parent = PathComparison.GetParentPath(item.NormalizedPath);
                 !string.IsNullOrEmpty(parent);
                 parent = PathComparison.GetParentPath(parent))
            {
                if (exactDirs.TryGetValue(parent, out var exactDir))
                    highestAncestor = exactDir;
            }

            if (highestAncestor is not null)
            {
                if (!coveredByRoot.TryGetValue(highestAncestor.MarkId, out var list))
                {
                    list = [highestAncestor];
                    coveredByRoot[highestAncestor.MarkId] = list;
                }

                list.Add(item);
            }
            else
            {
                roots.Add(item);
            }
        }

        foreach (var root in roots)
        {
            token.ThrowIfCancellationRequested();
            targets.Add(new BatchEffectiveTarget(root.Mark,
                coveredByRoot.TryGetValue(root.MarkId, out var group) ? group : [root]));
        }

        return targets;
    }
}

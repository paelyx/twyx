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
        snapshot = null;
        if (kind is not (FileOperationKind.Copy or FileOperationKind.Move))
            return false;

        var active = session.Active;
        var inactive = session.Inactive;
        if (!active.HasMarks || !active.IsReadyForDirectoryOperation || !inactive.IsReadyForDirectoryOperation)
            return false;

        snapshot = CreateSnapshotCore(kind, active, inactive.Path);
        return snapshot is not null;
    }

    public static bool TryCreateDeletionSnapshot(
        NavigationSession session,
        FileOperationKind kind,
        bool recycleAvailable,
        [NotNullWhen(true)] out BatchOperationSnapshot? snapshot)
    {
        snapshot = null;
        if (kind is not (FileOperationKind.Recycle or FileOperationKind.DeletePermanently))
            return false;

        var active = session.Active;
        if ((kind == FileOperationKind.Recycle && !recycleAvailable) ||
            !active.HasMarks ||
            !active.IsReadyForDirectoryOperation)
        {
            return false;
        }

        snapshot = CreateSnapshotCore(kind, active, baseDestinationDirectory: null);
        return snapshot is not null;
    }

    internal static BatchOperationSnapshot? CreateSnapshotCore(
        FileOperationKind kind,
        DirectoryPane sourcePane,
        string? baseDestinationDirectory)
    {
        var marks = sourcePane.GetMarksSnapshot();
        if (marks.Count == 0)
            return null;

        var visibleIds = sourcePane.GetVisibleMarkIds();
        var orderedItems = marks
            .Select(m => new BatchMarkedItem(m, IsHidden: !visibleIds.Contains(m.Id)))
            .OrderBy(static m => m.NormalizedPath, StringComparer.OrdinalIgnoreCase)
            .ThenBy(static m => m.NormalizedPath, StringComparer.Ordinal)
            .ToArray();

        var effectiveTargets = DeduplicateTargets(orderedItems);
        return new BatchOperationSnapshot(
            kind,
            sourcePane,
            PathComparison.Normalize(sourcePane.Path),
            sourcePane.CaptureAnchor(),
            orderedItems,
            effectiveTargets,
            baseDestinationDirectory is null ? null : PathComparison.Normalize(baseDestinationDirectory));
    }

    public static IReadOnlyList<BatchEffectiveTarget> DeduplicateTargets(IReadOnlyList<BatchMarkedItem> orderedItems)
    {
        if (orderedItems.Count == 0)
            return [];

        // Index marked directories by exact normalized path and unambiguous case-folded path.
        var exactDirs = new Dictionary<string, BatchMarkedItem>(StringComparer.Ordinal);
        var foldedDirs = new Dictionary<string, BatchMarkedItem?>(StringComparer.OrdinalIgnoreCase);

        foreach (var item in orderedItems)
        {
            if (!item.IsDirectory)
                continue;

            exactDirs[item.NormalizedPath] = item;
            if (!foldedDirs.TryAdd(item.NormalizedPath, item))
                foldedDirs[item.NormalizedPath] = null; // Ambiguous case variants: exact match only.
        }

        // For each mark, walk path-component parents to find the highest marked directory ancestor.
        var coveredByRoot = new Dictionary<long, List<BatchMarkedItem>>();
        var roots = new List<BatchMarkedItem>();

        foreach (var item in orderedItems)
        {
            BatchMarkedItem? highestAncestor = null;
            for (var parent = PathComparison.GetParentPath(item.NormalizedPath);
                 !string.IsNullOrEmpty(parent);
                 parent = PathComparison.GetParentPath(parent))
            {
                if (exactDirs.TryGetValue(parent, out var exactDir))
                    highestAncestor = exactDir;
                else if (foldedDirs.TryGetValue(parent, out var foldedDir) && foldedDir is not null)
                    highestAncestor = foldedDir;
            }

            if (highestAncestor is not null)
            {
                if (!coveredByRoot.TryGetValue(highestAncestor.MarkId, out var list))
                {
                    list = [];
                    coveredByRoot[highestAncestor.MarkId] = list;
                }

                list.Add(item);
            }
            else
            {
                roots.Add(item);
                if (!coveredByRoot.ContainsKey(item.MarkId))
                    coveredByRoot[item.MarkId] = [];
            }
        }

        var targets = new List<BatchEffectiveTarget>(roots.Count);
        foreach (var root in roots)
        {
            var covered = new List<BatchMarkedItem> { root };
            if (coveredByRoot.TryGetValue(root.MarkId, out var descendants) && descendants.Count > 0)
                covered.AddRange(descendants);

            targets.Add(new BatchEffectiveTarget(root.Mark, root.IsHidden, covered));
        }

        return targets;
    }
}

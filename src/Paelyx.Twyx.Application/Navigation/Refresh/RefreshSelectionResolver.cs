using Paelyx.Twyx.Application.Navigation.Tree;
using Paelyx.Twyx.Application.Paths;

namespace Paelyx.Twyx.Application.Navigation.Refresh;

internal static class RefreshSelectionResolver
{
    public static (int? Cursor, int Top) Resolve(
        DirectoryPane pane,
        DirectoryTree tree,
        OperationRefreshPlan plan,
        PaneEntry? previousEntry,
        int? oldCursor,
        int oldTop,
        string? refreshedPath)
    {
        if (tree.Count == 0)
            return (null, 0);

        var isUnchangedOrigin =
            plan.OriginAnchor is { } anchor &&
            ReferenceEquals(anchor.Pane, pane) &&
            pane.UserNavigationVersion == anchor.UserNavigationVersion;

        var pathRename = plan.RenamedPath;
        if (isUnchangedOrigin)
        {
            if (plan.SelectionKind == RefreshSelectionKind.SelectName &&
                plan.TargetParentPath is not null &&
                plan.TargetEntryName is not null &&
                tree.FindRow(plan.TargetParentPath, plan.TargetEntryName) is int targetRow)
            {
                return (targetRow, oldTop);
            }

            if (plan.SelectionKind == RefreshSelectionKind.KeepPositionAfterRemoval)
            {
                if (refreshedPath == plan.OriginAnchor!.ParentPath)
                    return (Math.Clamp(oldCursor ?? 0, 0, tree.Count - 1), oldTop);

                // Refreshing the destination must not move selection away from the source branch.
                pathRename = null;
            }
        }

        if (previousEntry is { } current)
        {
            var lookupParent = current.ParentPath;
            var lookupName = current.Entry.Name;

            if (pathRename is { } rename &&
                current.FullPath == rename.OldPath)
            {
                lookupParent = PathComparison.GetParentPath(rename.NewPath) ?? lookupParent;
                lookupName = PathComparison.GetEntryName(rename.NewPath);
            }
            else if (pathRename is { } prefixRename &&
                     PathComparison.TryRewritePrefix(lookupParent, prefixRename.OldPath, prefixRename.NewPath, out var newParent))
            {
                lookupParent = newParent;
            }

            if (tree.FindRow(lookupParent, lookupName) is int preservedRow)
            {
                var nextTop = oldCursor is int prevIndex
                    ? Math.Max(0, oldTop + (preservedRow - prevIndex))
                    : oldTop;
                return (preservedRow, nextTop);
            }
        }

        return (Math.Clamp(oldCursor ?? 0, 0, tree.Count - 1), oldTop);
    }
}

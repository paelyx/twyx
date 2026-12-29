using Paelyx.Twyx.Application.Navigation.Tree;
using Paelyx.Twyx.Application.Paths;

namespace Paelyx.Twyx.Application.Navigation.Refresh;

internal static class RefreshSelectionResolver
{
    public static void ResolveOrigin(
        DirectoryPane pane,
        OperationRefreshPlan plan,
        string? refreshedPath,
        out bool isUnchangedOrigin,
        out bool keepPositionAfterRemoval,
        out bool allowRenameTracking)
    {
        keepPositionAfterRemoval = false;
        allowRenameTracking = true;
        isUnchangedOrigin =
            plan.OriginAnchor is { } anchor &&
            ReferenceEquals(anchor.Pane, pane) &&
            pane.UserNavigationVersion == anchor.UserNavigationVersion;

        if (!isUnchangedOrigin || plan.SelectionKind != RefreshSelectionKind.KeepPositionAfterRemoval)
            return;

        if (refreshedPath == plan.OriginAnchor!.ParentPath)
            keepPositionAfterRemoval = true;
        else
            allowRenameTracking = false;
    }

    public static (int? Cursor, int Top) Resolve(
        DirectoryPane pane,
        DirectoryTree tree,
        OperationRefreshPlan plan,
        PaneEntry? previousEntry,
        int? oldCursor,
        int oldTop,
        string? refreshedPath,
        PathRewriteIndex? rewrites)
    {
        if (tree.Count == 0)
            return (null, 0);

        ResolveOrigin(pane, plan, refreshedPath, out var isUnchangedOrigin, out var keepPositionAfterRemoval, out var allowRenameTracking);
        if (isUnchangedOrigin)
        {
            if (plan.SelectionKind == RefreshSelectionKind.SelectName &&
                plan.TargetParentPath is not null &&
                plan.TargetEntryName is not null &&
                tree.FindRow(plan.TargetParentPath, plan.TargetEntryName) is int targetRow)
            {
                return (targetRow, oldTop);
            }

            if (keepPositionAfterRemoval)
                return (Math.Clamp(oldCursor ?? 0, 0, tree.Count - 1), oldTop);
        }

        if (previousEntry is { } current)
        {
            var lookupParent = current.ParentPath;
            var lookupName = current.Entry.Name;

            if (allowRenameTracking && rewrites is not null && rewrites.TryRewrite(current.FullPath, out var updated))
            {
                lookupParent = PathComparison.GetParentPath(updated) ?? lookupParent;
                lookupName = PathComparison.GetEntryName(updated);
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

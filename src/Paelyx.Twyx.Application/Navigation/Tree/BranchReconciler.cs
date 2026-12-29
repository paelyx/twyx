using Paelyx.Twyx.Application.Navigation.Refresh;
using Paelyx.Twyx.Application.Paths;

namespace Paelyx.Twyx.Application.Navigation.Tree;

internal static class BranchReconciler
{
    public static IEnumerable<BranchNode> FindRefreshTargets(BranchNode root, RefreshScope? scope = null)
    {
        var pending = new Stack<BranchNode>();
        pending.Push(root);
        while (pending.TryPop(out var node))
        {
            if (!node.IsAttached)
                continue;

            if (scope is null || scope.Affects(node.Path))
            {
                if (node.State == BranchState.Loading)
                {
                    if (scope is null)
                        yield return node;
                    else
                        node.NeedsRefreshAfterLoad = true;
                }
                else if (node.Listing is not null && node.State is BranchState.Expanded or BranchState.Empty)
                {
                    yield return node;
                }
            }

            foreach (var child in node.Children)
                pending.Push(child);
        }
    }

    public static bool ApplyPathRewrites(BranchNode root, PathRewriteIndex index)
    {
        if (index.TryRewrite(root.Path, out var newRoot))
            return root.RewritePaths(root.Path, newRoot);

        return RewriteChildren(root, index);
    }

    private static bool RewriteChildren(BranchNode parent, PathRewriteIndex index)
    {
        var changed = false;
        foreach (var child in parent.Children)
        {
            if (!child.IsAttached)
                continue;

            if (!index.TryGetDestination(child.Path, out var destination))
            {
                changed |= RewriteChildren(child, index);
                continue;
            }

            if (PathComparison.GetParentPath(destination) == PathComparison.Normalize(parent.Path))
                changed |= child.RewritePaths(child.Path, destination);
            else
            {
                child.CancelAndDetach();
                changed = true;
            }
        }

        if (changed)
            parent.Children.RemoveAll(static child => !child.IsAttached);
        return changed;
    }

    public static bool TryReconcileNode(
        BranchNode root,
        BranchNode node,
        DirectoryListing newListing)
    {
        if (!node.IsAttached)
            return false;

        if (newListing.Error is { } error)
        {
            if (node == root)
                return false;

            node.MarkFailed(error, cancelChildren: true);
            return true;
        }

        var oldListing = node.Listing!;
        var oldChildren = new List<BranchNode>(node.Children);
        node.Children.Clear();
        node.Listing = newListing;
        node.Error = null;

        var newEntries = newListing.Entries;
        if (oldChildren.Count != 0)
            ReattachChildren(node, oldListing, newListing, oldChildren);

        if (node != root)
            node.State = newEntries.IsEmpty ? BranchState.Empty : BranchState.Expanded;

        return true;
    }

    private static void ReattachChildren(
        BranchNode node, DirectoryListing oldListing, DirectoryListing newListing, List<BranchNode> oldChildren)
    {
        var newEntries = newListing.Entries;
        // Index only expanded names, even when the parent contains hundreds of thousands of entries.
        var exact = new Dictionary<string, int>(StringComparer.Ordinal);
        var folded = new Dictionary<string, (int PreviousCount, int? Index)>(StringComparer.OrdinalIgnoreCase);
        foreach (var child in oldChildren)
        {
            var name = PathComparison.GetEntryName(child.Path);
            exact[name] = -1;
            folded[name] = default;
        }

        // Do not transfer a disappearing sibling's expansion to a surviving case variant.
        foreach (var entry in oldListing.Entries)
        {
            if (folded.TryGetValue(entry.Name, out var seen))
                folded[entry.Name] = (seen.PreviousCount + 1, null);
        }

        for (var i = 0; i < newEntries.Length; i++)
        {
            var name = newEntries[i].Name;
            if (exact.ContainsKey(name))
                exact[name] = i;
            if (folded.TryGetValue(name, out var seen))
                folded[name] = (seen.PreviousCount, seen.PreviousCount <= 1 && seen.Index is null ? i : -1);
        }

        foreach (var child in oldChildren)
        {
            var name = PathComparison.GetEntryName(child.Path);
            var newIndex = exact[name];
            if (newIndex < 0)
                newIndex = folded[name].Index ?? -1;

            if (newIndex < 0 || !newEntries[newIndex].IsDirectory || node.FindChild(newIndex) is not null)
            {
                child.CancelAndDetach();
                continue;
            }

            var matchedName = newEntries[newIndex].Name;
            var newChildPath = Path.Combine(node.Path, matchedName);
            var oldChildPath = child.Path;
            child.IndexInParent = newIndex;
            if (!string.Equals(oldChildPath, newChildPath, StringComparison.Ordinal))
                child.RewritePaths(oldChildPath, newChildPath);

            node.InsertChild(child);
        }
    }
}

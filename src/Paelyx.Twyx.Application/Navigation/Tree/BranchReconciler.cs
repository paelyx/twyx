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

    /// <summary>
    /// Applies a rename or move to the tree. If the root itself is inside OldPath, rewrites the whole tree.
    /// If a child branch moved to a different parent directory, detaches it from its old parent so reconciliation
    /// never confuses its new name with a sibling under the old parent.
    /// </summary>
    public static bool ApplyPathRename(BranchNode root, PathRename rename, out bool structureChanged)
    {
        if (PathComparison.TryRewritePrefix(root.Path, rename.OldPath, rename.NewPath, out _))
        {
            structureChanged = false;
            return root.RewritePaths(rename.OldPath, rename.NewPath);
        }

        var oldParent = PathComparison.GetParentPath(rename.OldPath);
        var newParent = PathComparison.GetParentPath(rename.NewPath);
        var sameParent = oldParent is not null && newParent is not null && oldParent == newParent;

        structureChanged = ApplyRenameToChildren(root, rename, sameParent);
        return structureChanged;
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

    private static bool ApplyRenameToChildren(BranchNode parent, PathRename rename, bool sameParent)
    {
        if (parent.Listing is null || !PathComparison.IsSameOrDescendant(rename.OldPath, parent.Path))
            return false;

        var suffix = PathComparison.Normalize(rename.OldPath)[PathComparison.Normalize(parent.Path).Length..].TrimStart('\\');
        var separator = suffix.IndexOf('\\');
        var name = separator < 0 ? suffix : suffix[..separator];
        if (parent.Listing.FindEntryIndex(name) is not int index || parent.FindChild(index) is not { } child)
            return false;

        if (separator >= 0)
            return ApplyRenameToChildren(child, rename, sameParent);

        if (PathComparison.Normalize(child.Path) != PathComparison.Normalize(rename.OldPath))
            return false;

        if (sameParent)
            return child.RewritePaths(rename.OldPath, rename.NewPath);

        child.CancelAndDetach();
        parent.RemoveChild(child);
        return true;
    }
}

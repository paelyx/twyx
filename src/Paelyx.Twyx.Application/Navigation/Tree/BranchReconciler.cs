using System.Collections.Immutable;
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
        if (PathComparison.IsSameOrDescendant(root.Path, rename.OldPath))
        {
            structureChanged = false;
            return root.RewritePaths(rename.OldPath, rename.NewPath);
        }

        var oldParent = PathComparison.GetParentPath(rename.OldPath);
        var newParent = PathComparison.GetParentPath(rename.NewPath);
        var sameParent = oldParent is not null && newParent is not null && PathComparison.AreEqual(oldParent, newParent);

        structureChanged = ApplyRenameToChildren(root, rename, sameParent);
        return structureChanged;
    }

    public static bool TryReconcileNode(
        BranchNode root,
        BranchNode node,
        DirectoryListing newListing,
        PathRename? renamedPath)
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

        var oldChildren = new List<BranchNode>(node.Children);
        node.Children.Clear();
        node.Listing = newListing;
        node.Error = null;

        var newEntries = newListing.Entries;
        var indexByName = BuildDirectoryIndex(newEntries);

        foreach (var child in oldChildren)
        {
            if (!TryResolveChildLookupName(child, node.Path, renamedPath, out var lookupName) ||
                !indexByName.TryGetValue(lookupName, out var newIndex))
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

        if (node != root)
            node.State = newEntries.IsEmpty ? BranchState.Empty : BranchState.Expanded;

        return true;
    }

    private static bool ApplyRenameToChildren(BranchNode parent, PathRename rename, bool sameParent)
    {
        var changed = false;
        for (var i = parent.Children.Count - 1; i >= 0; i--)
        {
            var child = parent.Children[i];
            if (PathComparison.AreEqual(child.Path, rename.OldPath))
            {
                if (sameParent)
                {
                    changed |= child.RewritePaths(rename.OldPath, rename.NewPath);
                }
                else
                {
                    child.CancelAndDetach();
                    parent.Children.RemoveAt(i);
                    changed = true;
                }
            }
            else if (PathComparison.IsSameOrDescendant(rename.OldPath, child.Path))
            {
                changed |= ApplyRenameToChildren(child, rename, sameParent);
            }
        }

        return changed;
    }

    private static Dictionary<string, int> BuildDirectoryIndex(ImmutableArray<DirectoryEntry> entries)
    {
        var indexByName = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
        for (var i = 0; i < entries.Length; i++)
        {
            if (entries[i].IsDirectory)
                indexByName.TryAdd(entries[i].Name, i);
        }

        return indexByName;
    }

    private static bool TryResolveChildLookupName(
        BranchNode child,
        string parentPath,
        PathRename? renamedPath,
        out string lookupName)
    {
        // Never match a child whose path no longer belongs under this parent directory.
        var childParent = PathComparison.GetParentPath(child.Path);
        if (childParent is null || !PathComparison.AreEqual(childParent, parentPath))
        {
            lookupName = "";
            return false;
        }

        if (renamedPath is not null && PathComparison.AreEqual(child.Path, renamedPath.OldPath))
        {
            var renamedNewParent = PathComparison.GetParentPath(renamedPath.NewPath);
            if (renamedNewParent is null || !PathComparison.AreEqual(renamedNewParent, parentPath))
            {
                lookupName = "";
                return false;
            }

            lookupName = PathComparison.GetEntryName(renamedPath.NewPath);
            return true;
        }

        lookupName = PathComparison.GetEntryName(child.Path);
        return true;
    }
}

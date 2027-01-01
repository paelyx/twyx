using Paelyx.Twyx.Application.Navigation.Loading;
using Paelyx.Twyx.Application.Navigation.Refresh;
using Paelyx.Twyx.Application.Navigation.Sorting;
using Paelyx.Twyx.Application.Paths;

namespace Paelyx.Twyx.Application.Navigation.Tree;

internal sealed class DirectoryTree
{
    private readonly BranchNode _root;
    private readonly TreeRowIndex _index;
    private readonly Action<BranchNode> _restartRead;

    public DirectoryTree(string rootPath, DirectoryListing listing, Action<BranchNode> restartRead)
    {
        _restartRead = restartRead;
        _root = new BranchNode(parent: null, indexInParent: -1, rootPath, childDepth: 0, restartRead)
        {
            Listing = listing,
            State = BranchState.Expanded
        };
        _index = new TreeRowIndex(listing.Entries.Length);
    }

    public BranchNode Root => _root;
    public DirectoryListing Listing => _root.Listing!;
    public int Count => _index.Count;
    public bool HasExpandedBranches => _index.HasExpandedBranches;
    private bool IsFlat => _root.Children.Count == 0;

    public PaneEntry EntryAt(int row)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(row);
        ArgumentOutOfRangeException.ThrowIfGreaterThanOrEqual(row, Count);

        if (IsFlat)
            return new PaneEntry(_root.Path, Listing.Entries[row]);

        var (owner, entryIndex) = _index.Locate(row, _root);
        var entry = owner.Listing!.Entries[entryIndex];
        var branch = owner.FindChild(entryIndex);
        return branch is null
            ? new PaneEntry(owner.Path, entry, owner.ChildDepth)
            : new PaneEntry(owner.Path, entry, owner.ChildDepth, branch.State, branch.Error);
    }

    public (BranchNode Owner, string EntryName) LocateEntry(int row)
    {
        var (owner, entryIndex) = _index.Locate(row, _root);
        return (owner, owner.Listing!.Entries[entryIndex].Name);
    }

    public (int RootEntryIndex, DirectoryEntry Entry) LocateTopLevelEntry(int row)
    {
        var (owner, entryIndex) = _index.Locate(row, _root);
        while (owner.Parent is not null)
        {
            entryIndex = owner.IndexInParent;
            owner = owner.Parent;
        }

        return (entryIndex, _root.Listing!.Entries[entryIndex]);
    }

    public int? FindRow(string parentPath, string entryName) =>
        _index.FindRow(_root, parentPath, entryName);

    public int? FindRow(BranchNode owner, string entryName) =>
        _index.FindRow(_root, owner, entryName);

    public int? FindRowByPath(string fullPath, bool? isDirectory = null)
    {
        var parentPath = PathComparison.GetParentPath(fullPath);
        if (parentPath is null)
            return null;

        var entryName = PathComparison.GetEntryName(fullPath);
        if (entryName.Length == 0)
            return null;

        if (FindRow(parentPath, entryName) is not int row)
            return null;

        if (isDirectory is bool expected && EntryAt(row).Entry.IsDirectory != expected)
            return null;

        return row;
    }

    public int BuildFilterProjection(
        string query,
        List<int> treeRows,
        List<bool> isDirectMatch)
    {
        treeRows.Clear();
        isDirectMatch.Clear();
        if (string.IsNullOrEmpty(query) || Count == 0)
            return 0;

        var matchCount = 0;
        if (IsFlat)
        {
            var entries = Listing.Entries;
            for (var i = 0; i < entries.Length; i++)
            {
                if (!entries[i].Name.StartsWith(query, StringComparison.OrdinalIgnoreCase))
                    continue;

                treeRows.Add(i);
                isDirectMatch.Add(true);
                matchCount++;
            }

            return matchCount;
        }

        var row = 0;
        var ancestors = new List<(int TreeRow, bool Emitted)>();
        AppendFilterRows(_root, query, ref row, ancestors, treeRows, isDirectMatch, ref matchCount);
        return matchCount;
    }

    private static void AppendFilterRows(
        BranchNode node,
        string query,
        ref int row,
        List<(int TreeRow, bool Emitted)> ancestors,
        List<int> treeRows,
        List<bool> isDirectMatch,
        ref int matchCount)
    {
        var entries = node.Listing!.Entries;
        var children = node.Children;
        var childPtr = 0;

        for (var i = 0; i < entries.Length; i++)
        {
            BranchNode? child = null;
            if (childPtr < children.Count && children[childPtr].IndexInParent == i)
                child = children[childPtr++];

            var myRow = row++;
            var matches = entries[i].Name.StartsWith(query, StringComparison.OrdinalIgnoreCase);
            if (matches)
            {
                for (var a = 0; a < ancestors.Count; a++)
                {
                    if (ancestors[a].Emitted)
                        continue;

                    treeRows.Add(ancestors[a].TreeRow);
                    isDirectMatch.Add(false);
                    ancestors[a] = (ancestors[a].TreeRow, true);
                }

                treeRows.Add(myRow);
                isDirectMatch.Add(true);
                matchCount++;
            }

            if (child is { State: BranchState.Expanded, Listing.Entries.Length: > 0 })
            {
                ancestors.Add((myRow, matches));
                AppendFilterRows(child, query, ref row, ancestors, treeRows, isDirectMatch, ref matchCount);
                ancestors.RemoveAt(ancestors.Count - 1);
            }
        }
    }

    public IEnumerable<BranchNode> FindRefreshTargets(RefreshScope? scope = null) =>
        BranchReconciler.FindRefreshTargets(_root, scope);

    public bool ApplyPathRewrites(PathRewriteIndex index)
    {
        if (!BranchReconciler.ApplyPathRewrites(_root, index))
            return false;

        _index.Rebuild(_root);
        return true;
    }

    public bool TryReconcileNode(BranchNode node, DirectoryListing newListing)
    {
        if (!BranchReconciler.TryReconcileNode(_root, node, newListing))
            return false;

        _index.Rebuild(_root);
        return true;
    }

    public ExpandOutcome Expand(int row, Func<BranchNode, DirectoryReadRequest> createRequest)
    {
        var (owner, entryIndex) = _index.Locate(row, _root);
        var entry = owner.Listing!.Entries[entryIndex];
        if (!entry.IsDirectory)
            return ExpandOutcome.None;

        var existing = owner.FindChild(entryIndex);
        if (existing is not null)
        {
            switch (existing.State)
            {
                case BranchState.Loading:
                case BranchState.Empty:
                    return ExpandOutcome.None;
                case BranchState.Expanded:
                    return ExpandOutcome.EnterFirstChild;
                case BranchState.Collapsed:
                    existing.State = BranchState.Loading;
                    existing.Error = null;
                    existing.NeedsRefreshAfterLoad = false;
                    existing.PendingRead = createRequest(existing);
                    _index.Rebuild(_root);
                    return ExpandOutcome.Started(existing.PendingRead);
            }
        }

        var child = new BranchNode(
            owner,
            entryIndex,
            Path.Combine(owner.Path, entry.Name),
            owner.ChildDepth + 1, _restartRead)
        {
            State = BranchState.Loading
        };

        owner.InsertChild(child);
        child.PendingRead = createRequest(child);
        _index.Rebuild(_root);
        return ExpandOutcome.Started(child.PendingRead);
    }

    public bool TryCollapse(int row, out int targetRow)
    {
        var (owner, entryIndex) = _index.Locate(row, _root);
        var branch = owner.FindChild(entryIndex);
        var target = branch is { IsExpanded: true }
            ? branch
            : owner != _root ? owner : null;

        if (target is null)
        {
            targetRow = row;
            return false;
        }

        targetRow = target.RowIndex;
        target.CancelAndDetach();
        target.Parent!.RemoveChild(target);
        _index.Rebuild(_root);
        return true;
    }

    public bool TryCollapseAll(int? row, out int? targetRow)
    {
        targetRow = row;
        if (!_index.HasExpandedBranches)
            return false;

        if (row is int currentRow)
        {
            var (owner, entryIndex) = _index.Locate(currentRow, _root);
            targetRow = owner == _root
                ? entryIndex
                : TopLevelBranch(owner).IndexInParent;
        }
        else
        {
            targetRow = null;
        }

        var children = _root.Children;
        var write = 0;
        for (var i = 0; i < children.Count; i++)
        {
            var child = children[i];
            if (child.IsExpanded)
            {
                child.CancelAndDetach();
                continue;
            }

            children[write++] = child;
        }

        if (write < children.Count)
            children.RemoveRange(write, children.Count - write);

        _index.Rebuild(_root);
        return true;
    }

    private BranchNode TopLevelBranch(BranchNode node)
    {
        var current = node;
        while (current.Parent is { } parent && parent != _root)
            current = parent;

        return current;
    }

    public bool TryCompleteBranch(
        BranchNode node,
        DirectoryReadRequest request,
        DirectoryListing listing,
        out int branchRow,
        out int insertedRows)
    {
        if (!node.IsCurrentRequest(request))
        {
            branchRow = 0;
            insertedRows = 0;
            return false;
        }

        node.PendingRead = null;
        branchRow = node.RowIndex;

        if (listing.Error is { } error)
        {
            node.MarkFailed(error, cancelChildren: false);
            insertedRows = 0;
        }
        else
        {
            node.MarkLoaded(listing);
            insertedRows = listing.Entries.Length;
        }

        _index.Rebuild(_root);
        return true;
    }

    public int? FindBranchUp(int row) => _index.FindBranchUp(row, _root);

    public int? FindBranchDown(int row) => _index.FindBranchDown(row);

    public List<NodeSortInput> CollectSortInputs()
    {
        var inputs = new List<NodeSortInput>();
        var pending = new Stack<BranchNode>();
        pending.Push(_root);

        while (pending.TryPop(out var node))
        {
            if (node.Listing is { Error: null, Entries.Length: > 1 } listing)
            {
                var childIndices = node.Children.Count == 0
                    ? []
                    : new int[node.Children.Count];
                for (var i = 0; i < node.Children.Count; i++)
                    childIndices[i] = node.Children[i].IndexInParent;

                inputs.Add(new NodeSortInput(node, listing, childIndices));
            }

            foreach (var child in node.Children)
                pending.Push(child);
        }

        return inputs;
    }

    public bool ApplySort(IReadOnlyList<NodeSortResult> results)
    {
        if (results.Count == 0)
            return false;

        foreach (var result in results)
        {
            var node = result.Node;
            node.Listing = result.Listing;

            if (result.NewChildIndices.Length > 0)
            {
                for (var i = 0; i < result.NewChildIndices.Length; i++)
                    node.Children[i].IndexInParent = result.NewChildIndices[i];

                node.Children.Sort(static (a, b) => a.IndexInParent.CompareTo(b.IndexInParent));
            }
        }

        _index.Rebuild(_root);
        return true;
    }

    public void CancelAllPendingReads()
    {
        _root.CancelAllRefreshes();
        _root.CancelChildren();
        _index.Clear(Listing.Entries.Length);
    }
}

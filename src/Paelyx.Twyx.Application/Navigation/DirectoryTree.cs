namespace Paelyx.Twyx.Application.Navigation;

internal sealed class DirectoryTree
{
    private readonly BranchNode _root;
    private readonly List<RowSegment> _segments = [];
    private readonly List<int> _expandedRows = [];

    public DirectoryTree(string rootPath, DirectoryListing listing)
    {
        _root = new BranchNode(parent: null, indexInParent: -1, rootPath, childDepth: 0)
        {
            Listing = listing,
            State = BranchState.Expanded
        };
        Count = listing.Entries.Length;
    }

    public BranchNode Root => _root;
    public DirectoryListing Listing => _root.Listing!;
    public int Count { get; private set; }
    public bool HasExpandedBranches => _expandedRows.Count > 0;
    private bool IsFlat => _root.Children.Count == 0;

    public PaneEntry EntryAt(int row)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(row);
        ArgumentOutOfRangeException.ThrowIfGreaterThanOrEqual(row, Count);

        if (IsFlat)
            return new PaneEntry(_root.Path, Listing.Entries[row]);

        var (owner, entryIndex) = Locate(row);
        var entry = owner.Listing!.Entries[entryIndex];
        var branch = owner.FindChild(entryIndex);
        return branch is null
            ? new PaneEntry(owner.Path, entry, owner.ChildDepth)
            : new PaneEntry(owner.Path, entry, owner.ChildDepth, branch.State, branch.Error);
    }

    public int? FindRow(string parentPath, string entryName)
    {
        for (var row = 0; row < Count; row++)
        {
            var paneEntry = EntryAt(row);
            if (PathComparison.AreEqual(paneEntry.ParentPath, parentPath) &&
                string.Equals(paneEntry.Entry.Name, entryName, StringComparison.OrdinalIgnoreCase))
            {
                return row;
            }
        }

        return null;
    }

    public List<BranchNode> FindRefreshTargets(IReadOnlyCollection<string> affectedDirectories)
    {
        var targets = new List<BranchNode>();
        CollectRefreshTargets(_root, affectedDirectories, targets);
        return targets;
    }

    private static void CollectRefreshTargets(
        BranchNode node,
        IReadOnlyCollection<string> affectedDirectories,
        List<BranchNode> targets)
    {
        if (!node.IsAttached || node.Listing is null)
            return;

        if (node.State is BranchState.Expanded or BranchState.Empty)
        {
            foreach (var dir in affectedDirectories)
            {
                if (PathComparison.AreEqual(node.Path, dir))
                {
                    targets.Add(node);
                    break;
                }
            }
        }

        foreach (var child in node.Children)
            CollectRefreshTargets(child, affectedDirectories, targets);
    }

    public bool TryReconcileNode(BranchNode node, DirectoryListing newListing, PathRename? renamedPath)
    {
        if (!node.IsAttached)
            return false;

        if (newListing.Error is { } error)
        {
            if (node == _root)
                return false;

            node.Error = error;
            node.State = BranchState.Collapsed;
            node.Listing = null;
            node.CancelChildren();
            RebuildIndex();
            return true;
        }

        var oldChildren = new List<BranchNode>(node.Children);
        node.Children.Clear();
        node.Listing = newListing;
        node.Error = null;

        var newEntries = newListing.Entries;
        var indexByName = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
        for (var i = 0; i < newEntries.Length; i++)
        {
            if (newEntries[i].IsDirectory)
                indexByName.TryAdd(newEntries[i].Name, i);
        }

        foreach (var child in oldChildren)
        {
            var oldName = Path.GetFileName(Path.TrimEndingDirectorySeparator(child.Path));
            var lookupName = oldName;

            if (renamedPath is not null &&
                PathComparison.AreEqual(child.Path, renamedPath.OldPath) &&
                PathComparison.AreEqual(PathComparison.GetParentPath(renamedPath.NewPath), node.Path))
            {
                lookupName = Path.GetFileName(Path.TrimEndingDirectorySeparator(renamedPath.NewPath));
            }

            if (indexByName.TryGetValue(lookupName, out var newIndex))
            {
                var matchedName = newEntries[newIndex].Name;
                var newChildPath = Path.Combine(node.Path, matchedName);
                var oldChildPath = child.Path;
                child.IndexInParent = newIndex;
                if (!string.Equals(oldChildPath, newChildPath, StringComparison.Ordinal))
                    child.RewritePaths(oldChildPath, newChildPath);

                node.InsertChild(child);
            }
            else
            {
                child.CancelAndDetach();
            }
        }

        if (node != _root)
            node.State = newEntries.IsEmpty ? BranchState.Empty : BranchState.Expanded;

        RebuildIndex();
        return true;
    }

    public bool RewritePaths(string oldPrefix, string newPrefix) =>
        _root.RewritePaths(oldPrefix, newPrefix);

    public ExpandOutcome Expand(int row, Func<BranchNode, DirectoryReadRequest> createRequest)
    {
        var (owner, entryIndex) = Locate(row);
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
                    existing.PendingRead = createRequest(existing);
                    RebuildIndex();
                    return ExpandOutcome.Started(existing.PendingRead);
            }
        }

        var child = new BranchNode(
            owner,
            entryIndex,
            Path.Combine(owner.Path, entry.Name),
            owner.ChildDepth + 1)
        {
            State = BranchState.Loading
        };

        owner.InsertChild(child);
        child.PendingRead = createRequest(child);
        RebuildIndex();
        return ExpandOutcome.Started(child.PendingRead);
    }

    public bool TryCollapse(int row, out int targetRow)
    {
        var (owner, entryIndex) = Locate(row);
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
        RebuildIndex();
        return true;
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
            node.State = BranchState.Collapsed;
            node.Error = error;
            node.Listing = null;
            insertedRows = 0;
        }
        else if (listing.Entries.IsEmpty)
        {
            node.State = BranchState.Empty;
            node.Error = null;
            node.Listing = listing;
            insertedRows = 0;
        }
        else
        {
            node.State = BranchState.Expanded;
            node.Error = null;
            node.Listing = listing;
            insertedRows = listing.Entries.Length;
        }

        RebuildIndex();
        return true;
    }

    public int? FindBranchUp(int row)
    {
        if (!HasExpandedBranches)
            return null;

        var (owner, _) = Locate(row);
        if (owner != _root)
            return owner.RowIndex;

        var pos = _expandedRows.BinarySearch(row);
        var insertAt = pos >= 0 ? pos : ~pos;
        return insertAt > 0 ? _expandedRows[insertAt - 1] : row;
    }

    public int? FindBranchDown(int row)
    {
        if (!HasExpandedBranches)
            return null;

        var pos = _expandedRows.BinarySearch(row);
        var nextIndex = pos >= 0 ? pos + 1 : ~pos;
        return nextIndex < _expandedRows.Count ? _expandedRows[nextIndex] : row;
    }

    public void CancelAllPendingReads()
    {
        _root.CancelAllRefreshes();
        _root.CancelChildren();
        _segments.Clear();
        _expandedRows.Clear();
        Count = Listing.Entries.Length;
    }

    private (BranchNode Owner, int EntryIndex) Locate(int row)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(row);
        ArgumentOutOfRangeException.ThrowIfGreaterThanOrEqual(row, Count);

        if (IsFlat)
            return (_root, row);

        var low = 0;
        var high = _segments.Count - 1;
        while (low <= high)
        {
            var mid = low + ((high - low) >> 1);
            var segment = _segments[mid];
            if (row < segment.StartRow)
                high = mid - 1;
            else if (row >= segment.EndRow)
                low = mid + 1;
            else
                return (segment.Owner, segment.EntryOffset + (row - segment.StartRow));
        }

        throw new ArgumentOutOfRangeException(nameof(row));
    }

    private void RebuildIndex()
    {
        _segments.Clear();
        _expandedRows.Clear();

        if (IsFlat)
        {
            Count = Listing.Entries.Length;
            return;
        }

        var row = 0;
        AppendSegments(_root, ref row);
        Count = row;
    }

    private void AppendSegments(BranchNode node, ref int row)
    {
        var entries = node.Listing!.Entries;
        var cursor = 0;

        foreach (var child in node.Children)
        {
            var childIndex = child.IndexInParent;
            child.RowIndex = row + (childIndex - cursor);
            if (child.IsExpanded)
                _expandedRows.Add(child.RowIndex);

            if (child.State != BranchState.Expanded || child.Listing is not { Entries.Length: > 0 })
                continue;

            var sliceCount = childIndex - cursor + 1;
            _segments.Add(new RowSegment(row, node, cursor, sliceCount));
            row += sliceCount;
            cursor = childIndex + 1;

            AppendSegments(child, ref row);
        }

        var remaining = entries.Length - cursor;
        if (remaining > 0)
        {
            _segments.Add(new RowSegment(row, node, cursor, remaining));
            row += remaining;
        }
    }

    private readonly record struct RowSegment(int StartRow, BranchNode Owner, int EntryOffset, int Count)
    {
        public int EndRow => StartRow + Count;
    }
}

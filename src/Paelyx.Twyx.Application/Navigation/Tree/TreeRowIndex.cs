using Paelyx.Twyx.Application.Paths;

namespace Paelyx.Twyx.Application.Navigation.Tree;

internal sealed class TreeRowIndex(int initialCount)
{
    private readonly List<RowSegment> _segments = [];
    private readonly List<int> _expandedRows = [];

    public int Count { get; private set; } = initialCount;
    public bool HasExpandedBranches => _expandedRows.Count > 0;

    public void Clear(int flatCount)
    {
        _segments.Clear();
        _expandedRows.Clear();
        Count = flatCount;
    }

    public void Rebuild(BranchNode root)
    {
        _segments.Clear();
        _expandedRows.Clear();

        if (root.Children.Count == 0)
        {
            Count = root.Listing!.Entries.Length;
            return;
        }

        var row = 0;
        AppendSegments(root, ref row);
        Count = row;
    }

    public (BranchNode Owner, int EntryIndex) Locate(int row, BranchNode root)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(row);
        ArgumentOutOfRangeException.ThrowIfGreaterThanOrEqual(row, Count);

        if (root.Children.Count == 0)
            return (root, row);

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

    public int? FindRow(BranchNode root, string parentPath, string entryName)
    {
        if (!PathComparison.IsSameOrDescendant(parentPath, root.Path))
            return null;

        var owner = root;
        if (!PathComparison.AreEqual(parentPath, root.Path))
        {
            var suffix = PathComparison.Normalize(parentPath)[PathComparison.Normalize(root.Path).Length..];
            foreach (var name in suffix.Split('\\', StringSplitOptions.RemoveEmptyEntries))
            {
                if (owner.Listing?.FindEntryIndex(name) is not int index || owner.FindChild(index) is not { } child)
                    return null;
                owner = child;
            }
        }

        return FindRow(root, owner, entryName);
    }

    public int? FindRow(BranchNode root, BranchNode owner, string entryName)
    {
        if (owner.Listing?.FindEntryIndex(entryName) is not int entryIndex)
            return null;
        if (root.Children.Count == 0)
            return owner == root ? entryIndex : null;

        foreach (var segment in _segments)
        {
            var offset = entryIndex - segment.EntryOffset;
            if (segment.Owner == owner && offset >= 0 && offset < segment.Count)
                return segment.StartRow + offset;
        }

        return null;
    }

    public int? FindBranchUp(int row, BranchNode root)
    {
        if (!HasExpandedBranches)
            return null;

        var (owner, _) = Locate(row, root);
        if (owner != root)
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

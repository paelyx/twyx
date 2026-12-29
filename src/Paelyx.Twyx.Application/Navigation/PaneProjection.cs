using Paelyx.Twyx.Application.Navigation.Tree;

namespace Paelyx.Twyx.Application.Navigation;

internal sealed class PaneProjection
{
    private readonly Func<int, bool> _isEligible;
    private readonly List<int> _treeRows = [];
    private readonly List<bool> _isDirectMatch = [];
    private Dictionary<int, int>? _treeToProjection;
    private DirectoryTree? _tree;
    private string _query = "";
    private int _matchCount;

    public PaneProjection() => _isEligible = IsEligible;

    public bool IsFiltered => _query.Length > 0;

    public int Count => IsFiltered ? _treeRows.Count : _tree?.Count ?? 0;

    public int MatchCount => IsFiltered ? _matchCount : _tree?.Count ?? 0;

    public void BindTree(DirectoryTree tree)
    {
        _tree = tree;
        if (IsFiltered)
            Rebuild();
    }

    public void SetQuery(string query)
    {
        if (string.Equals(_query, query, StringComparison.Ordinal))
            return;

        _query = query;
        if (!IsFiltered)
        {
            _treeRows.Clear();
            _isDirectMatch.Clear();
            _treeToProjection = null;
            _matchCount = 0;
            return;
        }

        Rebuild();
    }

    public void Rebuild()
    {
        if (!IsFiltered || _tree is null)
        {
            _treeRows.Clear();
            _isDirectMatch.Clear();
            _treeToProjection = null;
            _matchCount = 0;
            return;
        }

        _matchCount = _tree.BuildFilterProjection(_query, _treeRows, _isDirectMatch);
        if (_treeRows.Count == 0)
        {
            _treeToProjection?.Clear();
            return;
        }

        _treeToProjection ??= new Dictionary<int, int>(_treeRows.Count);
        _treeToProjection.Clear();
        for (var i = 0; i < _treeRows.Count; i++)
            _treeToProjection[_treeRows[i]] = i;
    }

    public int ToTreeRow(int projectionIndex)
    {
        if (!IsFiltered)
            return projectionIndex;

        ArgumentOutOfRangeException.ThrowIfNegative(projectionIndex);
        ArgumentOutOfRangeException.ThrowIfGreaterThanOrEqual(projectionIndex, _treeRows.Count);
        return _treeRows[projectionIndex];
    }

    public int? FromTreeRow(int treeRow)
    {
        if (!IsFiltered)
            return _tree is not null && (uint)treeRow < (uint)_tree.Count ? treeRow : null;

        return _treeToProjection is not null && _treeToProjection.TryGetValue(treeRow, out var index)
            ? index
            : null;
    }

    public PaneEntry EntryAt(int index) =>
        _tree?.EntryAt(ToTreeRow(index)) ?? throw new ArgumentOutOfRangeException(nameof(index));

    public (BranchNode Owner, string EntryName) LocateEntry(int index) =>
        _tree?.LocateEntry(ToTreeRow(index)) ?? throw new ArgumentOutOfRangeException(nameof(index));

    public int? FindRow(string parentPath, string entryName) =>
        _tree?.FindRow(parentPath, entryName) is int treeRow ? FromTreeRow(treeRow) : null;

    public int? FindRow(BranchNode owner, string entryName) =>
        _tree?.FindRow(owner, entryName) is int treeRow ? FromTreeRow(treeRow) : null;

    public int? FindEligibleRowByPath(string fullPath, bool? isDirectory = null)
    {
        if (_tree?.FindRowByPath(fullPath, isDirectory) is not int treeRow)
            return null;

        if (FromTreeRow(treeRow) is not int row || !IsEligible(row))
            return null;

        return row;
    }

    public bool IsEligible(int index)
    {
        if (!IsFiltered)
            return (uint)index < (uint)Count;

        return (uint)index < (uint)_isDirectMatch.Count && _isDirectMatch[index];
    }

    public bool IsContextRow(int index) =>
        IsFiltered && (uint)index < (uint)_isDirectMatch.Count && !_isDirectMatch[index];

    public int? FindNextEligible(int fromIndex, int step) =>
        FindNextEligible(Count, fromIndex, step, _isEligible);

    public int? FindNearestEligible(int preferredIndex)
    {
        var count = Count;
        if (count == 0)
            return null;

        if (!IsFiltered)
            return Math.Clamp(preferredIndex, 0, count - 1);

        var clamped = Math.Clamp(preferredIndex, 0, count - 1);
        if (IsEligible(clamped))
            return clamped;

        return FindNextEligible(clamped, 1) ?? FindNextEligible(clamped, -1);
    }

    public int FindContextStart(int eligibleIndex)
    {
        if (!IsFiltered || eligibleIndex <= 0)
            return Math.Max(0, eligibleIndex);

        var start = eligibleIndex;
        while (start > 0 && IsContextRow(start - 1))
            start--;
        return start;
    }

    public static int? FindNextEligible(int count, int fromIndex, int step, Func<int, bool> isEligible)
    {
        if (step == 0 || count <= 0)
            return null;

        for (var next = fromIndex + step; (uint)next < (uint)count; next += step)
        {
            if (isEligible(next))
                return next;
        }

        return null;
    }

    public IEnumerable<(string FullPath, bool IsDirectory)> EligibleEntries() =>
        EligibleEntries(Count, IsEligible, EntryAt);

    public static IEnumerable<(string FullPath, bool IsDirectory)> EligibleEntries(
        int count, Func<int, bool> isEligible, Func<int, PaneEntry> entryAt)
    {
        for (var i = 0; i < count; i++)
        {
            if (!isEligible(i))
                continue;

            var entry = entryAt(i);
            yield return (entry.FullPath, entry.Entry.IsDirectory);
        }
    }
}

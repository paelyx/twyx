using Paelyx.Twyx.Application.Navigation.Tree;

namespace Paelyx.Twyx.Application.Navigation;

internal sealed class PaneProjection
{
    private DirectoryTree? _tree;
    private IReadOnlyList<ProjectedPaneRow>? _overrideRows;

    public bool HasOverride => _overrideRows is not null;

    public int Count => _overrideRows?.Count ?? _tree?.Count ?? 0;

    public void BindTree(DirectoryTree? tree)
    {
        _tree = tree;
        _overrideRows = null;
    }

    public void SetOverride(IReadOnlyList<ProjectedPaneRow>? rows) =>
        _overrideRows = rows;

    public PaneEntry EntryAt(int index)
    {
        if (_overrideRows is { } rows)
            return rows[index].Entry;

        return _tree is { } tree
            ? tree.EntryAt(index)
            : throw new ArgumentOutOfRangeException(nameof(index));
    }

    public bool IsEligible(int index)
    {
        if ((uint)index >= (uint)Count)
            return false;

        return _overrideRows is null || _overrideRows[index].IsEligible;
    }
}

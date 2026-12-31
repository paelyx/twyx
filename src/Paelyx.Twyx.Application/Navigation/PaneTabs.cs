using Paelyx.Twyx.Application.Navigation.Loading;
using Paelyx.Twyx.Application.Paths;

namespace Paelyx.Twyx.Application.Navigation;

internal sealed class PaneTabs
{
    private static readonly IReadOnlyList<PaneTab> EmptyTabs = [];

    private readonly List<TabSlot> _slots = [];
    private readonly List<PaneTab> _tabInfos = [];
    private DirectoryPane? _unpinnedPane;
    private int _activeIndex = -1;
    private long _version;

    private readonly record struct TabSlot(PaneTab Info, DirectoryPane Pane);

    public PaneTabs(DirectoryPane initialPane)
    {
        _unpinnedPane = initialPane;
    }

    public DirectoryPane Active => _unpinnedPane ?? _slots[_activeIndex].Pane;
    public PaneTabStrip Strip => new(_slots.Count == 0 ? EmptyTabs : _tabInfos, _activeIndex, _version);

    public IEnumerable<DirectoryPane> EnumeratePanes()
    {
        if (_unpinnedPane is not null)
        {
            yield return _unpinnedPane;
            yield break;
        }

        foreach (var slot in _slots)
            yield return slot.Pane;
    }

    public TabCommandResult PinCurrent(int rows)
    {
        var current = Active;
        if (!current.IsReadyForDirectoryOperation)
            return default;

        var homePath = current.Path;
        var tab = new PaneTab(homePath, FolderDisplayName.FromPath(homePath));

        if (_unpinnedPane is not null)
        {
            _slots.Add(new(tab, _unpinnedPane));
            _tabInfos.Add(tab);
            _unpinnedPane = null;
            _activeIndex = 0;
            _version++;
            return new(Changed: true);
        }

        var newPane = DirectoryPane.CreateForTab(homePath, current.Sort, rows, out var readRequest);
        _slots.Add(new(tab, newPane));
        _tabInfos.Add(tab);
        _activeIndex = _slots.Count - 1;
        _version++;
        return new(Changed: true, ReadRequest: readRequest, NewPane: newPane);
    }

    public TabCommandResult Switch(int delta, int rows)
    {
        if (_slots.Count <= 1)
            return default;

        _activeIndex = (_activeIndex + delta + _slots.Count) % _slots.Count;
        _version++;
        ActivateCurrent(rows);
        return new(Changed: true);
    }

    public TabCommandResult GoToHome(int rows)
    {
        if (_slots.Count == 0)
            return default;

        var slot = _slots[_activeIndex];
        var pane = slot.Pane;
        var isAtHome = string.Equals(
            PathComparison.Normalize(pane.Path),
            PathComparison.Normalize(slot.Info.HomePath),
            StringComparison.Ordinal);
        var isHealthyWithoutTransition =
            pane.LoadingPath is null &&
            pane.VisibleListing is { Error: null } &&
            pane.RefreshError is null;

        if (isAtHome && isHealthyWithoutTransition)
            return default;

        if (rows > 0)
            pane.EnsureVisibleAfterTabShow(rows);

        var request = pane.OpenPath(slot.Info.HomePath);
        return new(Changed: true, ReadRequest: request);
    }

    public TabCommandResult CloseActive(int rows)
    {
        if (_slots.Count == 0)
            return default;

        if (_slots.Count == 1)
        {
            _unpinnedPane = _slots[0].Pane;
            _slots.Clear();
            _tabInfos.Clear();
            _activeIndex = -1;
            _version++;
            return new(Changed: true);
        }

        var closedPane = _slots[_activeIndex].Pane;
        _slots.RemoveAt(_activeIndex);
        _tabInfos.RemoveAt(_activeIndex);
        if (_activeIndex >= _slots.Count)
            _activeIndex = _slots.Count - 1;

        _version++;
        closedPane.Close();
        ActivateCurrent(rows);
        return new(Changed: true);
    }

    private void ActivateCurrent(int rows)
    {
        Active.ClearInactiveHighlight();
        Active.EnsureVisibleAfterTabShow(rows);
    }

    public void Resize(int rows)
    {
        Active.EnsureVisible(rows);
    }
}

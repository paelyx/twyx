using Paelyx.Twyx.Application.Navigation.Loading;
using Paelyx.Twyx.Application.Paths;

namespace Paelyx.Twyx.Application.Navigation;

internal sealed class PaneTabs
{
    // A restored tab has no pane until it is first shown.
    private readonly List<DirectoryPane?> _panes = [];
    private readonly List<PaneTab> _tabInfos = [];
    private int _activeIndex = -1;
    private long _version;

    public PaneTabs(DirectoryPane initialPane)
    {
        Active = initialPane;
    }

    public PaneTabs(string path, IReadOnlyList<PaneTab> tabs, out DirectoryReadRequest read)
    {
        Active = DirectoryPane.CreateForTab(tabs.Count == 0 ? path : tabs[0].NavigationPath, PaneSort.Default, 0, out read);
        if (tabs.Count == 0)
            return;

        _tabInfos.AddRange(tabs);
        _panes.Add(Active);
        for (var i = 1; i < tabs.Count; i++)
            _panes.Add(null);
        _activeIndex = 0;
    }

    public DirectoryPane Active { get; private set; }
    public PaneTabStrip Strip => new(_tabInfos, _activeIndex, _version);

    public IEnumerable<DirectoryPane> EnumeratePanes()
    {
        if (_panes.Count == 0)
        {
            yield return Active;
            yield break;
        }

        foreach (var pane in _panes)
            if (pane is not null)
                yield return pane;
    }

    public TabCommandResult PinCurrent(int rows)
    {
        var current = Active;
        if (!current.IsReadyForDirectoryOperation)
            return default;

        if (current.PinTarget is not { } tab)
            return new(Changed: false, PinRejected: true);

        if (_panes.Count == 0)
        {
            _panes.Add(current);
            _tabInfos.Add(tab);
            _activeIndex = 0;
            _version++;
            return new(Changed: true);
        }

        var newPane = DirectoryPane.CreateForTab(tab.NavigationPath, current.Sort, rows, out var readRequest);
        Active = newPane;
        _panes.Add(newPane);
        _tabInfos.Add(tab);
        _activeIndex = _panes.Count - 1;
        _version++;
        return new(Changed: true, ReadRequest: readRequest, NewPane: newPane);
    }

    public TabCommandResult Switch(int delta, int rows)
    {
        if (_panes.Count <= 1)
            return default;

        _activeIndex = (_activeIndex + delta + _panes.Count) % _panes.Count;
        _version++;
        return ActivateCurrent(rows);
    }

    public TabCommandResult GoToHome(int rows)
    {
        if (_panes.Count == 0)
            return default;

        var homePath = _tabInfos[_activeIndex].NavigationPath;
        var pane = Active;
        var isAtHome = string.Equals(
            PathComparison.Normalize(pane.Path),
            PathComparison.Normalize(homePath),
            StringComparison.Ordinal);
        var isHealthyWithoutTransition =
            pane.LoadingPath is null &&
            pane.VisibleListing is { Error: null } &&
            pane.RefreshError is null;

        if (isAtHome && isHealthyWithoutTransition)
            return default;

        if (rows > 0)
            pane.EnsureVisibleAfterTabShow(rows);

        var request = pane.OpenPath(homePath);
        return new(Changed: true, ReadRequest: request);
    }

    public TabCommandResult CloseActive(int rows)
    {
        if (_panes.Count == 0)
            return default;

        _panes.RemoveAt(_activeIndex);
        _tabInfos.RemoveAt(_activeIndex);
        _activeIndex = Math.Min(_activeIndex, _panes.Count - 1);
        _version++;
        if (_panes.Count == 0)
            return new(Changed: true);

        Active.Close();
        return ActivateCurrent(rows);
    }

    private TabCommandResult ActivateCurrent(int rows)
    {
        if (_panes[_activeIndex] is not { } pane)
        {
            Active = DirectoryPane.CreateForTab(_tabInfos[_activeIndex].NavigationPath, PaneSort.Default, rows, out var read);
            _panes[_activeIndex] = Active;
            return new(Changed: true, ReadRequest: read, NewPane: Active);
        }

        Active = pane;
        Active.ClearInactiveHighlight();
        Active.EnsureVisibleAfterTabShow(rows);
        return new(Changed: true);
    }

    public void Resize(int rows)
    {
        Active.EnsureVisible(rows);
    }
}

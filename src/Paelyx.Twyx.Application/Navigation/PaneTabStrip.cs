namespace Paelyx.Twyx.Application.Navigation;

public readonly record struct PaneTabStrip(IReadOnlyList<PaneTab> Tabs, int ActiveIndex, long Version)
{
    public bool HasTabs => Tabs.Count > 0;
}

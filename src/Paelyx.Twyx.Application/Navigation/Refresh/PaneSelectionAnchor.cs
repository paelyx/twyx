namespace Paelyx.Twyx.Application.Navigation.Refresh;

public sealed record PaneSelectionAnchor(
    DirectoryPane Pane,
    string ParentPath,
    string? EntryName,
    long UserNavigationVersion)
{
    // IDs increase monotonically within each pane, even across clears and root switches.
    internal long LastMarkId { get; init; } = Pane.LastMarkId;
    internal IReadOnlyDictionary<object, long>? PaneMarkLimits { get; init; }

    internal long MarkLimitFor(DirectoryPane pane)
    {
        if (ReferenceEquals(pane, Pane))
            return LastMarkId;

        if (PaneMarkLimits is not null)
            return PaneMarkLimits.TryGetValue(pane.MarkScope, out var limit) ? limit : 0;

        return long.MaxValue;
    }
}

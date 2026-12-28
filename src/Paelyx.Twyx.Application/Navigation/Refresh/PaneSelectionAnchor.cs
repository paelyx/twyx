namespace Paelyx.Twyx.Application.Navigation.Refresh;

public sealed record PaneSelectionAnchor(
    DirectoryPane Pane,
    string ParentPath,
    string? EntryName,
    int? CursorIndex,
    long UserNavigationVersion)
{
    // IDs increase monotonically within each pane, even across clears and root switches.
    internal long LastMarkId { get; init; } = Pane.LastMarkId;
    internal long OtherPaneLastMarkId { get; init; } = long.MaxValue;

    internal long MarkLimitFor(DirectoryPane pane) => pane == Pane ? LastMarkId : OtherPaneLastMarkId;
}

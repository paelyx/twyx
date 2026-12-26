namespace Paelyx.Twyx.Application.Navigation.Refresh;

public sealed record PaneSelectionAnchor(
    DirectoryPane Pane,
    string ParentPath,
    string? EntryName,
    int? CursorIndex,
    long UserNavigationVersion);

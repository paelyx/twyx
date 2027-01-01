namespace Paelyx.Twyx.Application.Navigation;

internal readonly record struct FolderHistoryEntry(
    string Path,
    string? SelectedName,
    bool SelectedIsDirectory,
    bool ParentSelected,
    int? Cursor,
    int Top)
{
    public static FolderHistoryEntry ForPath(string path) =>
        new(path, SelectedName: null, SelectedIsDirectory: false, ParentSelected: false, Cursor: null, Top: 0);
}

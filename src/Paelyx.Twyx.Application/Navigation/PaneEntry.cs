namespace Paelyx.Twyx.Application.Navigation;

public readonly record struct PaneEntry(
    string ParentPath,
    DirectoryEntry Entry,
    int Depth = 0,
    BranchState BranchState = BranchState.Collapsed,
    DirectoryReadError? BranchError = null)
{
    public bool IsExpanded => BranchState != BranchState.Collapsed;
    public string FullPath => Path.Combine(ParentPath, Entry.Name);
}

namespace Paelyx.Twyx.Application.Navigation;

public readonly record struct PaneEntry(string ParentPath, DirectoryEntry Entry)
{
    public string FullPath => Path.Combine(ParentPath, Entry.Name);
}

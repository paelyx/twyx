namespace Paelyx.Twyx.Application.Navigation;

internal readonly record struct RootSelectionTarget(string EntryName, RootSelectionKind Kind)
{
    public static RootSelectionTarget OptionalDirectory(string name) =>
        new(name, RootSelectionKind.OptionalDirectory);

    public static RootSelectionTarget RequiredFile(string name) =>
        new(name, RootSelectionKind.RequiredFile);

    public bool TryResolve(DirectoryListing listing, out int? index)
    {
        var match = listing.FindEntryIndex(EntryName);
        if (Kind == RootSelectionKind.OptionalDirectory)
        {
            index = match is int dirIndex && listing.Entries[dirIndex].IsDirectory ? dirIndex : null;
            return true;
        }

        // A focused row supplies the stored spelling. A case variant can be a different file.
        if (match is int fileIndex && listing.Entries[fileIndex] is { IsDirectory: false } file && file.Name == EntryName)
        {
            index = fileIndex;
            return true;
        }

        index = null;
        return false;
    }
}

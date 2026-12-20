namespace Paelyx.Twyx.Host;

internal sealed class DirectoryPane(string path)
{
    public string Path { get; private set; } = path;
    public DirectoryListing? Listing { get; private set; }
    public string? LoadingPath { get; private set; } = path;
    public string? OpenError { get; private set; }
    public int? Cursor { get; private set; }
    public int Top { get; private set; }

    public void Complete(DirectoryListing listing)
    {
        var target = LoadingPath;
        if (target is null)
            return;

        LoadingPath = null;
        if (listing.Error is not null && Listing is not null)
        {
            OpenError = listing.Error;
            return;
        }

        Path = target;
        Listing = listing;
        Cursor = listing.Entries.IsEmpty ? null : 0;
        Top = 0;
    }

    public DirectoryRead? Navigate(NavigationCommand command, int rows)
    {
        if (LoadingPath is not null)
            return null;

        OpenError = null;
        if (command == NavigationCommand.Parent)
            return OpenParent(rows);

        if (Cursor is not int index || Listing is null)
            return null;

        var entries = Listing.Entries;

        if (command == NavigationCommand.Open)
        {
            var entry = entries[index];
            if (!entry.IsDirectory)
                return null;

            LoadingPath = System.IO.Path.Combine(Path, entry.Name);
            return new DirectoryRead(LoadingPath, Complete);
        }

        if (rows <= 0)
            return null;

        var last = entries.Length - 1;

        var delta = command switch
        {
            NavigationCommand.Up => -1,
            NavigationCommand.Down => 1,
            NavigationCommand.Home => -index,
            NavigationCommand.End => last - index,
            NavigationCommand.PageUp => -rows,
            NavigationCommand.PageDown => rows,
            _ => 0
        };
        Cursor = Math.Clamp(index + delta, 0, last);

        if (command is NavigationCommand.PageUp or NavigationCommand.PageDown)
            Top += delta;

        EnsureVisible(rows);

        return null;
    }

    private DirectoryRead? OpenParent(int rows)
    {
        var current = System.IO.Path.TrimEndingDirectorySeparator(Path);
        var parent = System.IO.Path.GetDirectoryName(current);
        if (string.IsNullOrEmpty(parent))
            return null;

        LoadingPath = parent;
        var child = System.IO.Path.GetFileName(current);
        return new DirectoryRead(parent, listing =>
        {
            Complete(listing);
            if (listing.Error is not null)
                return;

            for (var i = 0; i < listing.Entries.Length; i++)
            {
                var entry = listing.Entries[i];
                if (entry.IsDirectory && string.Equals(entry.Name, child, StringComparison.OrdinalIgnoreCase))
                {
                    Cursor = i;
                    EnsureVisible(rows);
                    break;
                }
            }
        });
    }

    public void EnsureVisible(int rows)
    {
        if (rows <= 0 || Cursor is not int index || Listing is null)
            return;

        var first = Math.Max(0, index - rows + 1);
        var last = Math.Min(index, Math.Max(0, Listing.Entries.Length - rows));

        Top = Math.Clamp(Top, first, last);
    }
}

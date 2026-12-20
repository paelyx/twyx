using System.Collections.Immutable;

namespace Paelyx.Twyx.Application.Navigation;

public sealed class DirectoryPane
{
    private DirectoryReadRequest? _pendingRead;

    internal DirectoryPane(DirectoryReadRequest initialRead)
    {
        _pendingRead = initialRead;
        Path = initialRead.Path;
    }

    public string Path { get; private set; }
    public DirectoryListing? Listing { get; private set; }
    public string? LoadingPath => _pendingRead?.Path;
    public DirectoryReadError? OpenError { get; private set; }
    public int? Cursor { get; private set; }
    public int Top { get; private set; }

    private ImmutableArray<DirectoryEntry> Entries => Listing?.Entries ?? [];
    public int EntryCount => Entries.Length;
    public PaneEntry? SelectedEntry => _pendingRead is null && Cursor is int index ? EntryAt(index) : null;

    public PaneEntry EntryAt(int index) => new(Path, Entries[index]);

    internal void Complete(DirectoryReadRequest request, DirectoryListing listing) => Complete(request, listing, null, 0);

    private void Complete(DirectoryReadRequest request, DirectoryListing listing, string? child, int rows)
    {
        if (_pendingRead != request)
            return;

        _pendingRead = null;
        if (listing.Error is not null && Listing is not null)
        {
            OpenError = listing.Error;
            return;
        }

        Path = request.Path;
        Listing = listing;
        Cursor = listing.Entries.IsEmpty ? null : 0;
        Top = 0;

        if (child is not null)
            SelectChild(child, rows);
    }

    internal DirectoryReadRequest? Navigate(NavigationCommand command, int rows)
    {
        if (LoadingPath is not null)
            return null;

        OpenError = null;
        if (command == NavigationCommand.Parent)
            return OpenParent(rows);

        if (command == NavigationCommand.Open)
        {
            if (SelectedEntry is not { Entry.IsDirectory: true } selected)
                return null;

            _pendingRead = new DirectoryReadRequest(selected.FullPath, Complete);
            return _pendingRead;
        }

        if (rows <= 0 || Cursor is not int index)
            return null;

        var last = EntryCount - 1;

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

    private DirectoryReadRequest? OpenParent(int rows)
    {
        var current = System.IO.Path.TrimEndingDirectorySeparator(Path);
        var parent = System.IO.Path.GetDirectoryName(current);
        if (string.IsNullOrEmpty(parent))
            return null;

        var child = System.IO.Path.GetFileName(current);
        _pendingRead = new DirectoryReadRequest(parent, (request, listing) => Complete(request, listing, child, rows));
        return _pendingRead;
    }

    private void SelectChild(string child, int rows)
    {
        var entries = Entries;
        for (var i = 0; i < entries.Length; i++)
        {
            var entry = entries[i];
            if (entry.IsDirectory && string.Equals(entry.Name, child, StringComparison.OrdinalIgnoreCase))
            {
                Cursor = i;
                EnsureVisible(rows);
                break;
            }
        }
    }

    internal void EnsureVisible(int rows)
    {
        if (rows <= 0 || Cursor is not int index || Listing is null)
            return;

        var first = Math.Max(0, index - rows + 1);
        var last = Math.Min(index, Math.Max(0, EntryCount - rows));

        Top = Math.Clamp(Top, first, last);
    }
}

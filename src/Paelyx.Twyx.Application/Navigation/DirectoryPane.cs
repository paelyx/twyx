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
    public string? LoadingPath => _pendingRead?.Path;
    public DirectoryReadError? OpenError { get; private set; }

    // Keep the last directory and position for recovery, but expose only the current rows.
    internal DirectoryListing? Listing { get; private set; }
    public DirectoryListing? VisibleListing => _pendingRead is null ? Listing : null;
    private ImmutableArray<DirectoryEntry> Entries => VisibleListing?.Entries ?? [];

    public DirectoryReadError? ReadError => VisibleListing?.Error;
    public int? Cursor { get => _pendingRead is null ? field : null; private set; }
    public int Top { get => _pendingRead is null ? field : 0; private set; }
    public int EntryCount => Entries.Length;
    public PaneEntry? SelectedEntry => Cursor is int index ? EntryAt(index) : null;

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

        switch (command)
        {
            case NavigationCommand.Parent:
                return OpenParent(rows);
            case NavigationCommand.Open:
                return OpenSelected();
            default:
                MoveCursor(command, rows);
                return null;
        }
    }

    private DirectoryReadRequest? OpenSelected()
    {
        if (SelectedEntry is not { Entry.IsDirectory: true } selected)
            return null;

        _pendingRead = new DirectoryReadRequest(selected.FullPath, Complete);
        return _pendingRead;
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

    private void MoveCursor(NavigationCommand command, int rows)
    {
        if (rows <= 0 || Cursor is not int index)
            return;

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

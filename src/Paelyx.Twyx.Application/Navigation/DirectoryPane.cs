namespace Paelyx.Twyx.Application.Navigation;

public sealed class DirectoryPane
{
    private readonly List<DeferredBranchCompletion> _deferredBranchCompletions = [];
    private DirectoryReadRequest? _pendingRead;
    private DirectoryTree? _tree;
    private int _rows;

    internal DirectoryPane(DirectoryReadRequest initialRead)
    {
        _pendingRead = initialRead;
        Path = initialRead.Path;
    }

    public string Path { get; private set; }
    public string? LoadingPath => _pendingRead?.Path;
    public DirectoryReadError? OpenError { get; private set; }
    public long ContentVersion { get; private set; }

    // Keep the last directory, tree and position for recovery, but expose only the current rows.
    internal DirectoryListing? Listing => _tree?.Listing;
    public DirectoryListing? VisibleListing => _pendingRead is null ? Listing : null;
    private DirectoryTree? VisibleTree => _pendingRead is null ? _tree : null;

    public DirectoryReadError? ReadError => VisibleListing?.Error;
    public int? Cursor { get => _pendingRead is null ? field : null; private set; }
    public int Top { get => _pendingRead is null ? field : 0; private set; }
    public int EntryCount => VisibleTree?.Count ?? 0;
    public PaneEntry? SelectedEntry => Cursor is int index ? EntryAt(index) : null;

    public PaneEntry EntryAt(int index) =>
        VisibleTree is { } tree ? tree.EntryAt(index) : throw new ArgumentOutOfRangeException(nameof(index));

    internal bool Complete(DirectoryReadRequest request, DirectoryListing listing) =>
        Complete(request, listing, child: null);

    private bool Complete(DirectoryReadRequest request, DirectoryListing listing, string? child)
    {
        if (_pendingRead != request)
            return false;

        _pendingRead = null;
        if (listing.Error is not null && _tree is not null)
        {
            OpenError = listing.Error;
            ApplyDeferredBranchCompletions();
            EnsureCursorInView(_rows);
            ContentVersion++;
            return true;
        }

        _tree?.CancelAllPendingReads();
        _deferredBranchCompletions.Clear();

        Path = request.Path;
        _tree = new DirectoryTree(request.Path, listing);
        Cursor = listing.Entries.IsEmpty ? null : 0;
        Top = 0;

        if (child is not null)
            SelectChild(child, _rows);

        ContentVersion++;
        return true;
    }

    internal DirectoryReadRequest? Navigate(NavigationCommand command, int rows)
    {
        if (rows > 0)
            _rows = rows;

        if (LoadingPath is not null)
            return null;

        OpenError = null;

        switch (command)
        {
            case NavigationCommand.Parent:
                return OpenParent();
            case NavigationCommand.Open:
                return OpenSelected();
            case NavigationCommand.Expand:
                return ExpandSelected(rows);
            case NavigationCommand.Collapse:
                CollapseSelected(rows);
                return null;
            case NavigationCommand.BranchUp:
                JumpBranch(up: true, rows);
                return null;
            case NavigationCommand.BranchDown:
                JumpBranch(up: false, rows);
                return null;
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

    private DirectoryReadRequest? OpenParent()
    {
        var current = System.IO.Path.TrimEndingDirectorySeparator(Path);
        var parent = System.IO.Path.GetDirectoryName(current);
        if (string.IsNullOrEmpty(parent))
            return null;

        var child = System.IO.Path.GetFileName(current);
        _pendingRead = new DirectoryReadRequest(parent, (request, listing) => Complete(request, listing, child));
        return _pendingRead;
    }

    private DirectoryReadRequest? ExpandSelected(int rows)
    {
        if (_tree is null || Cursor is not int index)
            return null;

        var tree = _tree;
        var outcome = tree.Expand(index, node =>
            new DirectoryReadRequest(node.Path, (request, listing) => CompleteBranch(tree, node, request, listing)));

        if (outcome.MoveToFirstChild)
        {
            if (rows > 0)
            {
                Cursor = index + 1;
                EnsureCursorInView(rows);
            }
            return null;
        }

        if (outcome.Request is not null)
            ContentVersion++;

        return outcome.Request;
    }

    private void CollapseSelected(int rows)
    {
        if (_tree is null || Cursor is not int index)
            return;

        if (!_tree.TryCollapse(index, out var targetRow))
            return;

        Cursor = targetRow;
        EnsureVisible(rows);
        ContentVersion++;
    }

    private void JumpBranch(bool up, int rows)
    {
        if (_tree is null || rows <= 0 || Cursor is not int index)
            return;

        var target = up ? _tree.FindBranchUp(index) : _tree.FindBranchDown(index);
        if (target is null)
        {
            MoveCursor(up ? NavigationCommand.Up : NavigationCommand.Down, rows);
            return;
        }

        if (target.Value == index)
            return;

        Cursor = target.Value;
        EnsureCursorInView(rows);
    }

    private bool CompleteBranch(
        DirectoryTree tree,
        BranchNode node,
        DirectoryReadRequest request,
        DirectoryListing listing)
    {
        if (tree != _tree || request.IsCancelled || !node.IsCurrentRequest(request))
            return false;

        if (_pendingRead is not null)
        {
            _deferredBranchCompletions.Add(new(node, request, listing));
            return false;
        }

        return ApplyBranchCompletion(node, request, listing);
    }

    private void ApplyDeferredBranchCompletions()
    {
        if (_deferredBranchCompletions.Count == 0)
            return;

        foreach (var deferred in _deferredBranchCompletions)
            ApplyBranchCompletion(deferred.Node, deferred.Request, deferred.Listing);

        _deferredBranchCompletions.Clear();
    }

    private bool ApplyBranchCompletion(
        BranchNode node,
        DirectoryReadRequest request,
        DirectoryListing listing)
    {
        if (_tree is null || !_tree.TryCompleteBranch(node, request, listing, out var branchRow, out var insertedRows))
            return false;

        if (insertedRows > 0 && Cursor is int cursor)
        {
            if (branchRow < cursor)
            {
                Cursor = cursor + insertedRows;
                Top += insertedRows;
                EnsureCursorInView(_rows);
            }
            else if (branchRow == cursor)
            {
                if (_rows >= 2 && cursor + 1 >= Top + _rows)
                    Top = cursor + 2 - _rows;
                EnsureCursorInView(_rows);
            }
        }

        ContentVersion++;
        return true;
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

        if (command is NavigationCommand.Up or NavigationCommand.Down)
            EnsureCursorInView(rows);
        else
            EnsureVisible(rows);
    }

    private void EnsureCursorInView(int rows)
    {
        if (rows <= 0 || Cursor is not int index || _tree is null)
            return;

        var first = Math.Max(0, index - rows + 1);
        Top = Math.Clamp(Top, first, index);
    }

    private void SelectChild(string child, int rows)
    {
        if (Listing is null)
            return;

        var entries = Listing.Entries;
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
        _rows = rows;
        if (rows <= 0 || Cursor is not int index || _tree is null)
            return;

        var first = Math.Max(0, index - rows + 1);
        var last = Math.Min(index, Math.Max(0, EntryCount - rows));

        Top = Math.Clamp(Top, first, last);
    }

    private readonly record struct DeferredBranchCompletion(
        BranchNode Node,
        DirectoryReadRequest Request,
        DirectoryListing Listing);
}

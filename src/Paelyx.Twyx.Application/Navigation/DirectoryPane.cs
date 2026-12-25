namespace Paelyx.Twyx.Application.Navigation;

public sealed class DirectoryPane
{
    private readonly List<DeferredBranchCompletion> _deferredBranchCompletions = [];
    private readonly List<OperationRefreshPlan> _deferredRefreshes = [];
    private Action<DirectoryReadRequest>? _enqueueFollowUp;
    private DirectoryReadRequest? _pendingRead;
    private DirectoryReadRequest? _pendingFallbackRead;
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
    public DirectoryReadError? RefreshError { get; private set; }
    public long ContentVersion { get; private set; }
    public long UserNavigationVersion { get; private set; }

    // Keep the last directory, tree and position for recovery, but expose only the current rows.
    internal DirectoryListing? Listing => _tree?.Listing;
    public DirectoryListing? VisibleListing => _pendingRead is null ? Listing : null;
    private DirectoryTree? VisibleTree => _pendingRead is null ? _tree : null;

    public DirectoryReadError? ReadError => VisibleListing?.Error;
    public int? Cursor { get => _pendingRead is null ? field : null; private set; }
    public int Top { get => _pendingRead is null ? field : 0; private set; }
    public int EntryCount => VisibleTree?.Count ?? 0;
    public PaneEntry? SelectedEntry => Cursor is int index ? EntryAt(index) : null;

    public bool IsReadyForDirectoryOperation =>
        LoadingPath is null && VisibleListing is { Error: null };

    public bool IsReadyForEntryOperation =>
        IsReadyForDirectoryOperation && SelectedEntry is not null;

    public PaneEntry EntryAt(int index) =>
        VisibleTree is { } tree ? tree.EntryAt(index) : throw new ArgumentOutOfRangeException(nameof(index));

    public PaneSelectionAnchor CaptureAnchor() =>
        new(
            this,
            SelectedEntry?.ParentPath ?? Path,
            SelectedEntry?.Entry.Name,
            Cursor,
            UserNavigationVersion);

    internal void SetFollowUpEnqueuer(Action<DirectoryReadRequest> enqueueFollowUp) =>
        _enqueueFollowUp = enqueueFollowUp;

    internal bool Complete(DirectoryReadRequest request, DirectoryListing listing) =>
        Complete(request, listing, child: null);

    private bool Complete(DirectoryReadRequest request, DirectoryListing listing, string? child)
    {
        if (_pendingRead != request)
            return false;

        _pendingRead = null;
        CancelPendingFallbackRead();

        if (listing.Error is not null && _tree is not null)
        {
            OpenError = listing.Error;
            ApplyDeferredBranchCompletions();
            EnsureCursorInView(_rows);
            ContentVersion++;
            FlushDeferredRefreshes();
            return true;
        }

        _tree?.CancelAllPendingReads();
        _deferredBranchCompletions.Clear();

        RefreshError = null;
        Path = request.Path;
        _tree = new DirectoryTree(request.Path, listing);
        Cursor = listing.Entries.IsEmpty ? null : 0;
        Top = 0;

        if (child is not null)
            SelectChild(child, _rows);

        ContentVersion++;
        FlushDeferredRefreshes();
        return true;
    }

    internal bool ApplyPathRewrite(PathRename rename)
    {
        if (_pendingRead is not null || _tree is null)
            return false;

        var changed = false;
        if (PathComparison.TryRewritePrefix(Path, rename.OldPath, rename.NewPath, out var updatedRoot))
        {
            Path = updatedRoot;
            changed = true;
        }

        if (_tree.ApplyPathRename(rename))
            changed = true;

        if (changed)
        {
            if (Cursor is int index && _tree.Count > 0)
                Cursor = Math.Clamp(index, 0, _tree.Count - 1);
            else if (_tree.Count == 0)
                Cursor = null;

            EnsureVisible(_rows);
            ContentVersion++;
        }

        return changed;
    }

    internal List<DirectoryReadRequest> PrepareSilentRefresh(
        OperationRefreshPlan plan,
        Action<DirectoryReadRequest> enqueueFollowUp)
    {
        _enqueueFollowUp = enqueueFollowUp;
        var requests = new List<DirectoryReadRequest>();

        // If a directory transition read is currently in flight, defer this refresh until Complete() finishes
        // so neither the newly loaded listing nor a restored listing on error becomes stale!
        if (_pendingRead is not null)
        {
            _deferredRefreshes.Add(plan);
            return requests;
        }

        if (_tree is null)
            return requests;

        var deletedList = CollectDeletedPaths(plan);
        if (FindDeletedAncestor(Path, deletedList) is { } deletedAncestor)
        {
            var ancestor = PathComparison.GetParentPath(deletedAncestor);
            if (!string.IsNullOrEmpty(ancestor))
            {
                var fallbackRequest = StartFallbackAncestorRead(_tree, ancestor, enqueueFollowUp);
                requests.Add(fallbackRequest);
                return requests;
            }
        }

        var tree = _tree;
        var targets = tree.FindRefreshTargets(plan.AffectedDirectories, deletedList);
        foreach (var node in targets)
        {
            node.CancelRefresh();
            var request = new DirectoryReadRequest(
                node.Path,
                (req, listing) => CompleteSilentRefresh(tree, node, req, listing, plan));
            node.PendingRefresh = request;
            requests.Add(request);
        }

        return requests;
    }

    internal DirectoryReadRequest? PrepareFullRefresh()
    {
        if (_pendingRead is not null || _tree is null)
            return null;

        var tree = _tree;
        var node = tree.Root;
        node.CancelRefresh();
        var plan = new OperationRefreshPlan([Path]);
        var request = new DirectoryReadRequest(
            Path,
            (req, listing) => CompleteSilentRefresh(tree, node, req, listing, plan));
        node.PendingRefresh = request;
        return request;
    }

    private void FlushDeferredRefreshes()
    {
        if (_deferredRefreshes.Count == 0 || _enqueueFollowUp is null || _tree is null)
        {
            _deferredRefreshes.Clear();
            return;
        }

        var pending = _deferredRefreshes.ToList();
        _deferredRefreshes.Clear();

        foreach (var plan in pending)
        {
            if (plan.RenamedPath is { } rename)
                ApplyPathRewrite(rename);

            var requests = PrepareSilentRefresh(plan, _enqueueFollowUp);
            foreach (var request in requests)
                _enqueueFollowUp(request);
        }
    }

    private static List<string>? CollectDeletedPaths(OperationRefreshPlan plan)
    {
        if (plan.DeletedPath is null && (plan.DeletedPaths is null || plan.DeletedPaths.Count == 0))
            return null;

        var list = new List<string>();
        if (plan.DeletedPath is not null)
            list.Add(plan.DeletedPath);
        if (plan.DeletedPaths is not null)
            list.AddRange(plan.DeletedPaths);
        return list;
    }

    private static string? FindDeletedAncestor(string currentPath, List<string>? deletedPaths)
    {
        if (deletedPaths is null)
            return null;

        string? highestAncestor = null;
        foreach (var deleted in deletedPaths)
        {
            if (!PathComparison.IsSameOrDescendant(currentPath, deleted))
                continue;

            if (highestAncestor is null || deleted.Length < highestAncestor.Length)
                highestAncestor = deleted;
        }

        return highestAncestor;
    }

    private DirectoryReadRequest StartFallbackAncestorRead(
        DirectoryTree expectedTree,
        string candidatePath,
        Action<DirectoryReadRequest> enqueueFollowUp)
    {
        CancelPendingFallbackRead();
        var request = new DirectoryReadRequest(
            candidatePath,
            (req, listing) => CompleteFallbackAncestorRead(expectedTree, req, listing, enqueueFollowUp));
        _pendingFallbackRead = request;
        return request;
    }

    private bool CompleteFallbackAncestorRead(
        DirectoryTree expectedTree,
        DirectoryReadRequest request,
        DirectoryListing listing,
        Action<DirectoryReadRequest> enqueueFollowUp)
    {
        if (expectedTree != _tree || _pendingRead is not null || _pendingFallbackRead != request || request.IsCancelled)
            return false;

        _pendingFallbackRead = null;

        if (listing.Error is not null)
        {
            var parent = PathComparison.GetParentPath(request.Path);
            if (!string.IsNullOrEmpty(parent))
            {
                var next = StartFallbackAncestorRead(expectedTree, parent, enqueueFollowUp);
                enqueueFollowUp(next);
                return false;
            }

            RefreshError = listing.Error;
            ContentVersion++;
            return true;
        }

        _tree?.CancelAllPendingReads();
        _deferredBranchCompletions.Clear();
        RefreshError = null;
        OpenError = null;
        Path = request.Path;
        _tree = new DirectoryTree(request.Path, listing);
        Cursor = listing.Entries.IsEmpty ? null : 0;
        Top = 0;
        ContentVersion++;
        return true;
    }

    private bool CompleteSilentRefresh(
        DirectoryTree tree,
        BranchNode node,
        DirectoryReadRequest request,
        DirectoryListing listing,
        OperationRefreshPlan plan)
    {
        if (tree != _tree || _pendingRead is not null || request.IsCancelled || !node.IsCurrentRefresh(request))
            return false;

        node.PendingRefresh = null;

        if (node == tree.Root && listing.Error is { } error)
        {
            RefreshError = error;
            ContentVersion++;
            return true;
        }

        var currentEntry = SelectedEntry;
        var oldCursor = Cursor;
        var oldTop = Top;

        if (!tree.TryReconcileNode(node, listing, plan.RenamedPath))
            return false;

        if (node == tree.Root)
            RefreshError = null;

        UpdateSelectionAfterRefresh(tree, plan, currentEntry, oldCursor, oldTop);
        ContentVersion++;
        return true;
    }

    private void UpdateSelectionAfterRefresh(
        DirectoryTree tree,
        OperationRefreshPlan plan,
        PaneEntry? previousEntry,
        int? oldCursor,
        int oldTop)
    {
        if (tree.Count == 0)
        {
            Cursor = null;
            Top = 0;
            return;
        }

        var isUnchangedOrigin =
            plan.OriginAnchor is { } anchor &&
            ReferenceEquals(anchor.Pane, this) &&
            UserNavigationVersion == anchor.UserNavigationVersion;

        if (isUnchangedOrigin)
        {
            if (plan.SelectionKind == RefreshSelectionKind.SelectName &&
                plan.TargetParentPath is not null &&
                plan.TargetEntryName is not null &&
                tree.FindRow(plan.TargetParentPath, plan.TargetEntryName) is int targetRow)
            {
                Cursor = targetRow;
                EnsureVisible(_rows);
                return;
            }

            if (plan.SelectionKind == RefreshSelectionKind.KeepPositionAfterRemoval)
            {
                var desiredIndex = plan.OriginAnchor!.CursorIndex ?? oldCursor ?? 0;
                Cursor = Math.Clamp(desiredIndex, 0, tree.Count - 1);
                EnsureVisible(_rows);
                return;
            }
        }

        if (previousEntry is { } current)
        {
            var lookupParent = current.ParentPath;
            var lookupName = current.Entry.Name;

            if (plan.RenamedPath is { } rename &&
                PathComparison.AreEqual(current.FullPath, rename.OldPath))
            {
                lookupParent = PathComparison.GetParentPath(rename.NewPath) ?? lookupParent;
                lookupName = System.IO.Path.GetFileName(System.IO.Path.TrimEndingDirectorySeparator(rename.NewPath));
            }
            else if (plan.RenamedPath is { } prefixRename &&
                     PathComparison.TryRewritePrefix(lookupParent, prefixRename.OldPath, prefixRename.NewPath, out var newParent))
            {
                lookupParent = newParent;
            }

            if (tree.FindRow(lookupParent, lookupName) is int preservedRow)
            {
                Cursor = preservedRow;
                if (oldCursor is int prevIndex)
                    Top = Math.Max(0, oldTop + (preservedRow - prevIndex));
                EnsureVisible(_rows);
                return;
            }
        }

        Cursor = Math.Clamp(oldCursor ?? 0, 0, tree.Count - 1);
        EnsureVisible(_rows);
    }

    private void CancelPendingFallbackRead()
    {
        var pending = _pendingFallbackRead;
        _pendingFallbackRead = null;
        pending?.Cancel();
    }

    internal DirectoryReadRequest? Navigate(NavigationCommand command, int rows)
    {
        if (rows > 0)
            _rows = rows;

        if (LoadingPath is not null)
            return null;

        OpenError = null;
        // Keep RefreshError visible across local cursor/scroll moves until an explicit refresh succeeds or directory changes!

        var prevCursor = Cursor;
        var prevTop = Top;
        var prevContent = ContentVersion;

        DirectoryReadRequest? request = null;
        switch (command)
        {
            case NavigationCommand.Refresh:
                return PrepareFullRefresh();
            case NavigationCommand.Parent:
                request = OpenParent();
                break;
            case NavigationCommand.Open:
                request = OpenSelected();
                break;
            case NavigationCommand.Expand:
                request = ExpandSelected(rows);
                break;
            case NavigationCommand.Collapse:
                CollapseSelected(rows);
                break;
            case NavigationCommand.BranchUp:
                JumpBranch(up: true, rows);
                break;
            case NavigationCommand.BranchDown:
                JumpBranch(up: false, rows);
                break;
            default:
                MoveCursor(command, rows);
                break;
        }

        if (request is not null || Cursor != prevCursor || Top != prevTop || ContentVersion != prevContent)
            UserNavigationVersion++;

        return request;
    }

    private DirectoryReadRequest? OpenSelected()
    {
        if (SelectedEntry is not { Entry.IsDirectory: true } selected)
            return null;

        CancelPendingFallbackRead();
        _tree?.Root.CancelAllRefreshes();
        _pendingRead = new DirectoryReadRequest(selected.FullPath, Complete);
        return _pendingRead;
    }

    private DirectoryReadRequest? OpenParent()
    {
        var current = System.IO.Path.TrimEndingDirectorySeparator(Path);
        var parent = System.IO.Path.GetDirectoryName(current);
        if (string.IsNullOrEmpty(parent))
            return null;

        CancelPendingFallbackRead();
        _tree?.Root.CancelAllRefreshes();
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

        // If an operation modified this branch while its initial load was still in flight, refresh it now!
        if (node.NeedsRefreshAfterLoad && node.IsAttached && _enqueueFollowUp is not null)
        {
            node.NeedsRefreshAfterLoad = false;
            var tree = _tree;
            var plan = new OperationRefreshPlan([node.Path]);
            var refreshReq = new DirectoryReadRequest(
                node.Path,
                (req, updated) => CompleteSilentRefresh(tree, node, req, updated, plan));
            node.PendingRefresh = refreshReq;
            _enqueueFollowUp(refreshReq);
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

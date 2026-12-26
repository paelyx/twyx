using Paelyx.Twyx.Application.Navigation.Loading;
using Paelyx.Twyx.Application.Navigation.Refresh;
using Paelyx.Twyx.Application.Navigation.Tree;
using Paelyx.Twyx.Application.Paths;

namespace Paelyx.Twyx.Application.Navigation;

public sealed class DirectoryPane
{
    private readonly List<Action> _deferredCompletions = [];
    private readonly List<RefreshScope> _deferredRefreshes = [];
    private readonly PaneViewport _viewport = new();
    private Action<DirectoryReadRequest>? _enqueueFollowUp;
    private DirectoryReadRequest? _pendingRead;
    private string? _pendingChild;
    private DirectoryReadRequest? _pendingFallbackRead;
    private DirectoryTree? _tree;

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
    public int? Cursor => _pendingRead is null ? _viewport.Cursor : null;
    public int Top => _pendingRead is null ? _viewport.Top : 0;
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

    internal bool Complete(DirectoryReadRequest request, DirectoryListing listing)
    {
        if (_pendingRead != request)
            return false;

        var child = _pendingChild;
        _pendingChild = null;
        _pendingRead = null;

        if (listing.Error is not null && _tree is not null)
        {
            OpenError = listing.Error;
            // Redirect pending reads before accepting any queued results from the old paths.
            FlushDeferredRefreshes(restoredTree: true);
            foreach (var complete in _deferredCompletions.ToArray())
                complete();
            _deferredCompletions.Clear();
            _viewport.EnsureCursorInView(_viewport.Rows);
            ContentVersion++;
            return true;
        }

        ReplaceTree(request.Path, listing);

        if (child is not null)
            SelectChild(child, _viewport.Rows);

        ContentVersion++;
        FlushDeferredRefreshes(restoredTree: false);
        return true;
    }

    internal bool ApplyPathRewrite(PathRename rename)
    {
        if (_pendingRead is not null || _tree is null)
            return false;

        var selection = SelectedEntry;
        var oldCursor = Cursor;
        var oldTop = Top;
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
            ApplyResolvedSelection(_tree, new OperationRefreshPlan([], RenamedPath: rename), selection, oldCursor, oldTop);
            ContentVersion++;
        }

        return changed;
    }

    internal List<DirectoryReadRequest> PrepareSilentRefresh(
        RefreshScope scope,
        Action<DirectoryReadRequest> enqueueFollowUp)
    {
        _enqueueFollowUp = enqueueFollowUp;

        // Defer refreshes while a directory transition read is in flight so neither the new listing
        // nor a restored listing on error becomes stale.
        if (_pendingRead is not null)
        {
            _deferredRefreshes.Add(scope);
            if (scope.Plan.RenamedPath is { } rename &&
                PathComparison.TryRewritePrefix(_pendingRead.Path, rename.OldPath, rename.NewPath, out var redirected))
            {
                _pendingRead.Cancel();
                _pendingRead = new DirectoryReadRequest(redirected, Complete);
                ContentVersion++;
                return [_pendingRead];
            }

            return [];
        }

        if (_tree is null)
            return [];

        if (scope.FindDeletedAncestor(Path) is { } deletedAncestor)
        {
            var ancestor = PathComparison.GetParentPath(deletedAncestor);
            if (!string.IsNullOrEmpty(ancestor))
                return [StartFallbackAncestorRead(_tree, ancestor, enqueueFollowUp)];
        }

        if (_pendingFallbackRead is { } fallback)
        {
            if (scope.Plan.RenamedPath is { } moved &&
                PathComparison.TryRewritePrefix(fallback.Path, moved.OldPath, moved.NewPath, out var target))
                return [StartFallbackAncestorRead(_tree, target, enqueueFollowUp)];

            if (scope.Affects(fallback.Path))
                return [StartFallbackAncestorRead(_tree, fallback.Path, enqueueFollowUp)];
        }

        return PrepareRefreshRequests(_tree, scope.Plan, scope);
    }

    internal List<DirectoryReadRequest> PrepareFullRefresh()
    {
        if (_pendingRead is not null || _tree is null)
            return [];

        OpenError = null;
        return PrepareRefreshRequests(_tree, new OperationRefreshPlan([Path]), null);
    }

    internal DirectoryReadRequest? Navigate(NavigationCommand command, int rows)
    {
        if (rows > 0)
            _viewport.Rows = rows;

        if (LoadingPath is not null)
            return null;

        OpenError = null;
        // Keep RefreshError visible across local cursor/scroll moves until an explicit refresh succeeds or directory changes.

        var prevCursor = Cursor;
        var prevTop = Top;
        var prevContent = ContentVersion;

        DirectoryReadRequest? request = null;
        switch (command)
        {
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
                if (_tree is not null)
                    _viewport.Move(command, EntryCount, rows);
                break;
        }

        if (request is not null || Cursor != prevCursor || Top != prevTop || ContentVersion != prevContent)
            UserNavigationVersion++;

        return request;
    }

    internal void EnsureVisible(int rows)
    {
        _viewport.Rows = rows;
        if (VisibleTree is { } tree)
            _viewport.EnsureVisible(tree.Count, rows);
    }

    private void ReplaceTree(string path, DirectoryListing listing, bool clearOpenError = false)
    {
        CancelPendingFallbackRead();
        _tree?.CancelAllPendingReads();
        _deferredCompletions.Clear();
        RefreshError = null;
        if (clearOpenError)
            OpenError = null;

        Path = path;
        _tree = new DirectoryTree(path, listing, RestartRead);
        _viewport.Reset(!listing.Entries.IsEmpty);
    }

    private List<DirectoryReadRequest> PrepareRefreshRequests(DirectoryTree tree, OperationRefreshPlan plan, RefreshScope? scope)
    {
        var requests = new List<DirectoryReadRequest>();
        foreach (var node in tree.FindRefreshTargets(scope))
        {
            if (node.State == BranchState.Loading)
            {
                node.PendingRead?.Cancel();
                node.NeedsRefreshAfterLoad = false;
                node.PendingRead = new DirectoryReadRequest(
                    node.Path,
                    (req, listing) => CompleteBranch(tree, node, req, listing));
                requests.Add(node.PendingRead);
                continue;
            }

            node.CancelRefresh();
            requests.Add(CreateBranchRefreshRequest(tree, node, plan));
        }

        return requests;
    }

    private DirectoryReadRequest CreateBranchRefreshRequest(DirectoryTree tree, BranchNode node, OperationRefreshPlan plan)
    {
        var request = new DirectoryReadRequest(
            node.Path,
            (req, listing) => CompleteSilentRefresh(tree, node, req, listing, plan));
        node.PendingRefresh = request;
        return request;
    }

    private void FlushDeferredRefreshes(bool restoredTree)
    {
        if (_deferredRefreshes.Count == 0 || _enqueueFollowUp is null || _tree is null)
        {
            _deferredRefreshes.Clear();
            return;
        }

        var pending = _deferredRefreshes.ToList();
        _deferredRefreshes.Clear();

        foreach (var scope in pending)
        {
            // A successful transition already read the redirected path.
            if (restoredTree && scope.Plan.RenamedPath is { } rename)
                ApplyPathRewrite(rename);

            foreach (var request in PrepareSilentRefresh(scope, _enqueueFollowUp))
                _enqueueFollowUp(request);
        }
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
        if (expectedTree != _tree || _pendingFallbackRead != request || request.IsCancelled)
            return false;

        if (_pendingRead is not null)
        {
            _deferredCompletions.Add(() => CompleteFallbackAncestorRead(expectedTree, request, listing, enqueueFollowUp));
            return false;
        }

        _pendingFallbackRead = null;

        if (listing.Error is not null)
        {
            var parent = PathComparison.GetParentPath(request.Path);
            if (!string.IsNullOrEmpty(parent))
            {
                enqueueFollowUp(StartFallbackAncestorRead(expectedTree, parent, enqueueFollowUp));
                return false;
            }

            RefreshError = listing.Error;
            ContentVersion++;
            return true;
        }

        ReplaceTree(request.Path, listing, clearOpenError: true);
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
        if (tree != _tree || request.IsCancelled || !node.IsCurrentRefresh(request))
            return false;

        if (_pendingRead is not null)
        {
            _deferredCompletions.Add(() => CompleteSilentRefresh(tree, node, request, listing, plan));
            return false;
        }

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

        if (!tree.TryReconcileNode(node, listing))
            return false;

        if (node == tree.Root)
            RefreshError = null;

        ApplyResolvedSelection(tree, plan, currentEntry, oldCursor, oldTop, node.Path);
        ContentVersion++;
        return true;
    }

    private void ApplyResolvedSelection(
        DirectoryTree tree,
        OperationRefreshPlan plan,
        PaneEntry? previousEntry,
        int? oldCursor,
        int oldTop,
        string? refreshedPath = null)
    {
        var (cursor, top) = RefreshSelectionResolver.Resolve(this, tree, plan, previousEntry, oldCursor, oldTop, refreshedPath);
        _viewport.SetSelection(cursor, top);
        if (cursor is not null)
            _viewport.EnsureVisible(tree.Count, _viewport.Rows);
    }

    private void CancelPendingFallbackRead()
    {
        var pending = _pendingFallbackRead;
        _pendingFallbackRead = null;
        pending?.Cancel();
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

        _pendingChild = PathComparison.GetEntryName(current);
        _pendingRead = new DirectoryReadRequest(parent, Complete);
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
                _viewport.MoveTo(index + 1, rows);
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

        _viewport.MoveToAndEnsureVisible(targetRow, EntryCount, rows);
        ContentVersion++;
    }

    private void JumpBranch(bool up, int rows)
    {
        if (_tree is null || rows <= 0 || Cursor is not int index)
            return;

        var target = up ? _tree.FindBranchUp(index) : _tree.FindBranchDown(index);
        if (target is null)
        {
            _viewport.Move(up ? NavigationCommand.Up : NavigationCommand.Down, EntryCount, rows);
            return;
        }

        if (target.Value == index)
            return;

        _viewport.MoveTo(target.Value, rows);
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
            _deferredCompletions.Add(() => ApplyBranchCompletion(node, request, listing));
            return false;
        }

        return ApplyBranchCompletion(node, request, listing);
    }

    private bool ApplyBranchCompletion(
        BranchNode node,
        DirectoryReadRequest request,
        DirectoryListing listing)
    {
        if (_tree is null || !_tree.TryCompleteBranch(node, request, listing, out var branchRow, out var insertedRows))
            return false;

        _viewport.AdjustForBranchInsertion(branchRow, insertedRows);

        // If an operation modified this branch while its initial load was still in flight, refresh it now.
        if (node.NeedsRefreshAfterLoad && node.IsAttached && _enqueueFollowUp is not null)
        {
            node.NeedsRefreshAfterLoad = false;
            var refreshReq = CreateBranchRefreshRequest(_tree, node, new OperationRefreshPlan([node.Path]));
            _enqueueFollowUp(refreshReq);
        }

        ContentVersion++;
        return true;
    }

    private void SelectChild(string child, int rows)
    {
        if (Listing?.FindEntryIndex(child) is int index && Listing.Entries[index].IsDirectory)
            _viewport.MoveToAndEnsureVisible(index, EntryCount, rows);
    }

    private void RestartRead(BranchNode node)
    {
        if (_tree is not { } tree || _enqueueFollowUp is null)
            return;

        if (node.PendingRead is { } pending)
        {
            pending.Cancel();
            node.PendingRead = new DirectoryReadRequest(node.Path, (req, listing) => CompleteBranch(tree, node, req, listing));
            _enqueueFollowUp(node.PendingRead);
        }

        if (node.PendingRefresh is not null)
        {
            node.CancelRefresh();
            _enqueueFollowUp(CreateBranchRefreshRequest(tree, node, new OperationRefreshPlan([node.Path])));
        }
    }
}

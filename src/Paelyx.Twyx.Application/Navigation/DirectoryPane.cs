using Paelyx.Twyx.Application.Navigation.Loading;
using Paelyx.Twyx.Application.Navigation.Refresh;
using Paelyx.Twyx.Application.Navigation.Sorting;
using Paelyx.Twyx.Application.Navigation.Tree;
using Paelyx.Twyx.Application.Paths;

namespace Paelyx.Twyx.Application.Navigation;

public sealed class DirectoryPane
{
    private readonly List<Action> _deferredCompletions = [];
    private readonly List<RefreshScope> _deferredRefreshes = [];
    private readonly PaneViewport _viewport = new();
    private readonly PaneProjection _projection = new();
    private readonly PaneMarks _marks = new();
    private readonly DirectoryReadRequest _initialRead;
    private int? _lastSingleToggledRow;
    private long _lastSingleToggledMarkVersion = -1;
    private long _cachedHiddenMarkVersion = -1;
    private long _cachedHiddenContentVersion = -1;
    private int _cachedHiddenMarkCount;
    private Action<DirectoryReadRequest>? _enqueueFollowUp;
    private Action<TreeSortRequest>? _enqueueTreeSort;
    private Action<ListingSortRequest>? _enqueueListingSort;
    private DirectoryReadRequest? _pendingRead;
    private ListingSortRequest? _pendingReadSort;
    private string? _pendingChild;
    private DirectoryReadRequest? _pendingFallbackRead;
    private TreeSortRequest? _pendingSort;
    private DirectoryTree? _tree;
    private PaneSort? _appliedSort = PaneSort.Default;
    private string? _parentPath;

    internal DirectoryPane(DirectoryReadRequest initialRead)
    {
        _initialRead = initialRead;
        _pendingRead = initialRead;
        SetPath(initialRead.Path);
    }

    public string Path { get; private set; } = "";
    public string? LoadingPath => _pendingRead?.Path;
    public DirectoryReadError? OpenError { get; private set; }
    public DirectoryReadError? RefreshError { get; private set; }
    public PaneSort Sort { get; private set; } = PaneSort.Default;
    public long ContentVersion { get; private set; }
    public long MarkVersion => _marks.Version;
    public int MarkCount => _marks.Count;
    public bool HasMarks => !_marks.IsEmpty;
    public int HiddenMarkCount => GetHiddenMarkCount();
    public int? LastSingleToggledRow => _lastSingleToggledMarkVersion == _marks.Version ? _lastSingleToggledRow : null;
    public long UserNavigationVersion { get; private set; }

    // Keep the last directory, tree and position for recovery, but expose only the current rows.
    internal DirectoryListing? Listing => _tree?.Listing;
    public DirectoryListing? VisibleListing => _pendingRead is null ? Listing : null;
    private DirectoryTree? VisibleTree => _pendingRead is null ? _tree : null;

    public DirectoryReadError? ReadError => VisibleListing?.Error;
    public bool HasParent => _pendingRead is null && _tree is not null && !string.IsNullOrEmpty(_parentPath);
    public bool IsParentSelected => _pendingRead is null && _viewport.ParentSelected;
    public int? Cursor => _pendingRead is null ? _viewport.Cursor : null;
    public int Top => _pendingRead is null ? _viewport.Top : 0;
    public int EntryCount => _pendingRead is null ? _projection.Count : 0;
    public PaneEntry? SelectedEntry => Cursor is int index ? EntryAt(index) : null;

    public bool IsReadyForDirectoryOperation =>
        LoadingPath is null && VisibleListing is { Error: null };

    public bool IsReadyForEntryOperation =>
        IsReadyForDirectoryOperation && SelectedEntry is not null && IsEntryEligible(Cursor!.Value);

    public PaneEntry EntryAt(int index) =>
        _pendingRead is null ? _projection.EntryAt(index) : throw new ArgumentOutOfRangeException(nameof(index));

    public bool IsEntryEligible(int index) =>
        _pendingRead is null && _projection.IsEligible(index);

    public bool IsMarked(PaneEntry entry) =>
        _marks.Contains(entry.FullPath, entry.Entry.IsDirectory);

    public bool IsMarked(int index) =>
        (uint)index < (uint)EntryCount && IsMarked(EntryAt(index));

    public IReadOnlyList<PaneMark> GetMarksSnapshot() =>
        _marks.Snapshot();

    internal HashSet<long> GetVisibleMarkIds()
    {
        if (_marks.IsEmpty || _pendingRead is not null)
            return [];

        return _projection.HasOverride
            ? _marks.CollectVisibleMarkIdsInProjection(_projection)
            : _marks.CollectVisibleMarkIdsInTree(_tree);
    }

    internal bool ClearMarksByIds(IReadOnlySet<long> markIds)
    {
        if (!_marks.RemoveByIds(markIds))
            return false;

        _lastSingleToggledRow = null;
        return true;
    }

    internal bool ReconcileDeletedPaths(IReadOnlyCollection<string> deletedPaths)
    {
        if (!_marks.RemoveConfirmedDeletedSubtrees(deletedPaths))
            return false;

        _lastSingleToggledRow = null;
        return true;
    }

    internal void SetProjectionOverride(IReadOnlyList<ProjectedPaneRow>? rows)
    {
        _projection.SetOverride(rows);
        if (_pendingRead is null)
            EnsureVisible(_viewport.ContentRows);
        ContentVersion++;
    }

    private int GetHiddenMarkCount()
    {
        if (_marks.IsEmpty)
            return 0;

        if (_pendingRead is not null)
            return _marks.Count;

        if (_cachedHiddenMarkVersion == _marks.Version && _cachedHiddenContentVersion == ContentVersion)
            return _cachedHiddenMarkCount;

        var hidden = _projection.HasOverride
            ? _marks.CountHiddenInProjection(_projection)
            : _marks.CountHiddenInTree(_tree);
        _cachedHiddenMarkCount = hidden;
        _cachedHiddenMarkVersion = _marks.Version;
        _cachedHiddenContentVersion = ContentVersion;
        return hidden;
    }

    public PaneSelectionAnchor CaptureAnchor() =>
        new(
            this,
            SelectedEntry?.ParentPath ?? Path,
            SelectedEntry?.Entry.Name,
            Cursor,
            UserNavigationVersion);

    internal void SetFollowUpEnqueuer(Action<DirectoryReadRequest> enqueueFollowUp) =>
        _enqueueFollowUp = enqueueFollowUp;

    internal void SetBackgroundEnqueuers(
        Action<DirectoryReadRequest> enqueueFollowUp,
        Action<TreeSortRequest> enqueueTreeSort,
        Action<ListingSortRequest> enqueueListingSort)
    {
        _enqueueFollowUp = enqueueFollowUp;
        _enqueueTreeSort = enqueueTreeSort;
        _enqueueListingSort = enqueueListingSort;
    }

    internal TreeSortRequest? ChangeSort(PaneSortColumn column)
    {
        Sort = Sort.Next(column);
        CancelPendingSort();

        if (_pendingRead is not null)
        {
            if (_pendingReadSort is { } readSort && _enqueueListingSort is not null)
            {
                var request = _pendingRead;
                var listing = readSort.Listing;
                CancelPendingReadSort();
                var nextSort = new ListingSortRequest(listing, Sort, (sorted, usedSort) => Complete(request, sorted, usedSort));
                _pendingReadSort = nextSort;
                _enqueueListingSort(nextSort);
            }

            return null;
        }

        if (_tree is null || _appliedSort == Sort)
            return null;

        var inputs = _tree.CollectSortInputs();
        if (inputs.Count == 0)
        {
            _appliedSort = Sort;
            return null;
        }

        if (_enqueueTreeSort is null)
        {
            var results = DirectoryEntrySorter.SortTree(inputs, Sort);
            ApplyTreeSortCore(results, Sort);
            return null;
        }

        var sortRequest = new TreeSortRequest(_tree, ContentVersion, Sort, inputs, ApplyTreeSort);
        _pendingSort = sortRequest;
        return sortRequest;
    }

    internal bool Complete(DirectoryReadRequest request, DirectoryListing listing, PaneSort sortedWith)
    {
        if (_pendingRead != request)
            return false;

        if (listing.Error is null && sortedWith != Sort)
        {
            if (_enqueueListingSort is null)
            {
                listing = DirectoryEntrySorter.Sort(listing, Sort);
                sortedWith = Sort;
            }
            else
            {
                CancelPendingReadSort();
                var sortRequest = new ListingSortRequest(listing, Sort, (sorted, usedSort) => Complete(request, sorted, usedSort));
                _pendingReadSort = sortRequest;
                _enqueueListingSort(sortRequest);
                return false;
            }
        }

        CancelPendingReadSort();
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
            if (_viewport.ParentSelected && HasParent)
                _viewport.EnsureParentSelected();
            else
                _viewport.EnsureCursorInView(EffectiveEntryRows(_viewport.ContentRows, HasParent));
            ContentVersion++;
            EnsureTreeSortScheduled();
            return true;
        }

        ReplaceTree(request.Path, listing, listing.Error is null ? sortedWith : Sort);

        if (child is not null)
            SelectChild(child, _viewport.ContentRows);

        ContentVersion++;
        FlushDeferredRefreshes(restoredTree: false);
        return true;
    }

    internal DirectoryReadRequest OpenPath(string path)
    {
        CancelTransition();
        CancelPendingSort();
        OpenError = null;

        var request = new DirectoryReadRequest(path, Sort, Complete);
        _pendingRead = request;
        ContentVersion++;
        UserNavigationVersion++;
        return request;
    }

    internal void ApplyPath(string path, DirectoryListing listing, int? fileIndex)
    {
        CancelTransition();
        ReplaceTree(path, listing, Sort, clearOpenError: true);
        if (fileIndex is int index)
            _viewport.MoveToAndEnsureVisible(index, EntryCount, EffectiveEntryRows(_viewport.ContentRows, HasParent));

        ContentVersion++;
        UserNavigationVersion++;
        FlushDeferredRefreshes(restoredTree: false);
    }

    private void CancelTransition()
    {
        CancelPendingReadSort();
        _pendingChild = null;
        if (_pendingRead is not null && _pendingRead != _initialRead)
            _pendingRead.Cancel();
        _pendingRead = null;
    }

    internal static int EffectiveEntryRows(int contentRows, bool hasParent)
    {
        if (!hasParent)
            return Math.Max(0, contentRows);

        return contentRows == 1 ? 1 : Math.Max(0, contentRows - 1);
    }

    internal bool ApplyPathRewrite(PathRename rename) =>
        ApplyPathRewrites([rename]);

    internal bool ApplyPathRewrites(IReadOnlyList<PathRename> renames)
    {
        if (_pendingRead is not null || _tree is null || renames.Count == 0)
            return false;

        var selection = SelectedEntry;
        var wasParentSelected = IsParentSelected;
        var oldCursor = Cursor;
        var oldTop = Top;
        var changed = false;
        var marksChanged = false;

        foreach (var rename in renames)
        {
            if (PathComparison.TryRewritePrefix(Path, rename.OldPath, rename.NewPath, out var updatedRoot))
            {
                SetPath(updatedRoot);
                changed = true;
            }

            if (_tree.ApplyPathRename(rename))
                changed = true;

            if (_marks.ApplyPathRename(rename))
                marksChanged = true;
        }

        if (marksChanged)
            _lastSingleToggledRow = null;

        if (changed)
        {
            var plan = renames.Count == 1
                ? new OperationRefreshPlan([], RenamedPath: renames[0])
                : new OperationRefreshPlan([], RenamedPaths: renames);
            ApplyResolvedSelection(_tree, plan, selection, wasParentSelected, oldCursor, oldTop);
            ContentVersion++;
            EnsureTreeSortScheduled();
        }

        return changed || marksChanged;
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
            foreach (var rename in scope.Plan.GetAllRenames())
            {
                if (PathComparison.TryRewritePrefix(_pendingRead.Path, rename.OldPath, rename.NewPath, out var redirected))
                {
                    CancelPendingReadSort();
                    if (_pendingRead != _initialRead)
                        _pendingRead.Cancel();
                    _pendingRead = new DirectoryReadRequest(redirected, Sort, Complete);
                    ContentVersion++;
                    return [_pendingRead];
                }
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
            foreach (var moved in scope.Plan.GetAllRenames())
            {
                if (PathComparison.TryRewritePrefix(fallback.Path, moved.OldPath, moved.NewPath, out var target))
                    return [StartFallbackAncestorRead(_tree, target, enqueueFollowUp)];
            }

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
            _viewport.ContentRows = rows;

        switch (command)
        {
            case NavigationCommand.SortByName:
                ChangeSort(PaneSortColumn.Name);
                return null;
            case NavigationCommand.SortByType:
                ChangeSort(PaneSortColumn.Type);
                return null;
            case NavigationCommand.SortByDate:
                ChangeSort(PaneSortColumn.Date);
                return null;
            case NavigationCommand.SortBySize:
                ChangeSort(PaneSortColumn.Size);
                return null;
        }

        if (LoadingPath is not null)
            return null;

        OpenError = null;
        // Keep RefreshError visible across local cursor/scroll moves until an explicit refresh succeeds or directory changes.

        var prevParentSelected = IsParentSelected;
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
            case NavigationCommand.ToggleMark:
                ToggleMarkAtCursor(advance: false, rows);
                break;
            case NavigationCommand.ToggleMarkAndAdvance:
                ToggleMarkAtCursor(advance: true, rows);
                break;
            case NavigationCommand.MarkAll:
                MarkAllVisibleEligible();
                break;
            case NavigationCommand.ClearMarks:
                ClearAllMarks();
                break;
            default:
                if (_tree is not null)
                    _viewport.Move(command, EntryCount, HasParent, rows > 0 ? rows : _viewport.ContentRows);
                break;
        }

        if (request is not null || IsParentSelected != prevParentSelected || Cursor != prevCursor || Top != prevTop || ContentVersion != prevContent)
            UserNavigationVersion++;

        return request;
    }

    internal void EnsureVisible(int rows)
    {
        _viewport.ContentRows = rows;
        if (VisibleTree is not { } tree)
            return;

        var hasParent = HasParent;
        if (_viewport.ParentSelected)
        {
            if (hasParent)
                _viewport.EnsureParentSelected();
            else
                _viewport.Reset(EntryCount > 0, hasParent: false);
            return;
        }

        if (EntryCount == 0)
        {
            _viewport.Reset(hasEntries: false, hasParent);
            return;
        }

        if (_viewport.Cursor is null)
            _viewport.Reset(hasEntries: true, hasParent);

        _viewport.EnsureVisible(EntryCount, EffectiveEntryRows(rows, hasParent));
    }

    private void ReplaceTree(string path, DirectoryListing listing, PaneSort appliedSort, bool clearOpenError = false)
    {
        var hadPreviousTree = _tree is not null;
        var previousPath = Path;
        var previousListing = _tree?.Listing;

        CancelPendingSort();
        CancelPendingFallbackRead();
        _tree?.CancelAllPendingReads();
        _deferredCompletions.Clear();
        RefreshError = null;
        if (clearOpenError)
            OpenError = null;

        SetPath(path);
        _tree = new DirectoryTree(path, listing, RestartRead);
        _projection.BindTree(_tree);
        _appliedSort = appliedSort;

        if (!hadPreviousTree || !PathComparison.AreEqual(previousPath, path))
        {
            if (_marks.Clear())
                _lastSingleToggledRow = null;
        }
        else
        {
            var marksChanged = _marks.RewriteRootCasing(previousPath, path);
            if (listing.Error is null)
                marksChanged |= _marks.ReconcileDirectory(path, previousListing, listing);
            if (marksChanged)
                _lastSingleToggledRow = null;
        }

        var hasParent = !string.IsNullOrEmpty(_parentPath);
        _viewport.Reset(!listing.Entries.IsEmpty, hasParent);
    }

    private void SetPath(string path)
    {
        Path = path;
        _parentPath = PathComparison.GetParentPath(path);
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
                    Sort,
                    (req, listing, sortedWith) => CompleteBranch(tree, node, req, listing, sortedWith));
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
            Sort,
            (req, listing, sortedWith) => CompleteSilentRefresh(tree, node, req, listing, sortedWith, plan));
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
            if (restoredTree)
            {
                var renames = scope.Plan.GetAllRenames().ToArray();
                if (renames.Length > 0)
                    ApplyPathRewrites(renames);
            }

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
            Sort,
            (req, listing, sortedWith) => CompleteFallbackAncestorRead(expectedTree, req, listing, sortedWith, enqueueFollowUp));
        _pendingFallbackRead = request;
        return request;
    }

    private bool CompleteFallbackAncestorRead(
        DirectoryTree expectedTree,
        DirectoryReadRequest request,
        DirectoryListing listing,
        PaneSort sortedWith,
        Action<DirectoryReadRequest> enqueueFollowUp)
    {
        if (expectedTree != _tree || _pendingFallbackRead != request || request.IsCancelled)
            return false;

        if (_pendingRead is not null)
        {
            _deferredCompletions.Add(() => CompleteFallbackAncestorRead(expectedTree, request, listing, sortedWith, enqueueFollowUp));
            return false;
        }

        if (!EnsureSortedForRequest(
                request,
                listing,
                sortedWith,
                (sorted, usedSort) => CompleteFallbackAncestorRead(expectedTree, request, sorted, usedSort, enqueueFollowUp),
                out listing,
                out sortedWith))
        {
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

        ReplaceTree(request.Path, listing, sortedWith, clearOpenError: true);
        ContentVersion++;
        return true;
    }

    private bool CompleteSilentRefresh(
        DirectoryTree tree,
        BranchNode node,
        DirectoryReadRequest request,
        DirectoryListing listing,
        PaneSort sortedWith,
        OperationRefreshPlan plan)
    {
        if (tree != _tree || request.IsCancelled || !node.IsCurrentRefresh(request))
            return false;

        if (_pendingRead is not null)
        {
            _deferredCompletions.Add(() => CompleteSilentRefresh(tree, node, request, listing, sortedWith, plan));
            return false;
        }

        if (!EnsureSortedForRequest(
                request,
                listing,
                sortedWith,
                (sorted, usedSort) => CompleteSilentRefresh(tree, node, request, sorted, usedSort, plan),
                out listing,
                out sortedWith))
        {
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
        var wasParentSelected = IsParentSelected;
        var oldCursor = Cursor;
        var oldTop = Top;
        var oldListing = node.Listing;

        if (!tree.TryReconcileNode(node, listing))
            return false;

        if (listing.Error is null && _marks.ReconcileDirectory(node.Path, oldListing, listing))
            _lastSingleToggledRow = null;

        if (node == tree.Root)
            RefreshError = null;

        if (listing.Error is null && sortedWith != _appliedSort)
            _appliedSort = node == tree.Root && tree.Root.Children.Count == 0 ? sortedWith : null;

        ApplyResolvedSelection(tree, plan, currentEntry, wasParentSelected, oldCursor, oldTop, node.Path);
        ContentVersion++;
        EnsureTreeSortScheduled();
        return true;
    }

    private void ApplyResolvedSelection(
        DirectoryTree tree,
        OperationRefreshPlan plan,
        PaneEntry? previousEntry,
        bool wasParentSelected,
        int? oldCursor,
        int oldTop,
        string? refreshedPath = null)
    {
        var hasParent = !string.IsNullOrEmpty(_parentPath);
        if (wasParentSelected && hasParent)
        {
            var isUnchangedOrigin =
                plan.OriginAnchor is { } anchor &&
                ReferenceEquals(anchor.Pane, this) &&
                UserNavigationVersion == anchor.UserNavigationVersion;

            if (isUnchangedOrigin &&
                plan.SelectionKind == RefreshSelectionKind.SelectName &&
                plan.TargetParentPath is not null &&
                plan.TargetEntryName is not null &&
                tree.FindRow(plan.TargetParentPath, plan.TargetEntryName) is int targetRow)
            {
                _viewport.MoveToAndEnsureVisible(targetRow, tree.Count, EffectiveEntryRows(_viewport.ContentRows, hasParent));
                return;
            }

            _viewport.EnsureParentSelected();
            return;
        }

        if (tree.Count == 0)
        {
            _viewport.Reset(hasEntries: false, hasParent);
            return;
        }

        var (cursor, top) = RefreshSelectionResolver.Resolve(this, tree, plan, previousEntry, oldCursor, oldTop, refreshedPath);
        _viewport.SetSelection(cursor, top);
        if (cursor is not null)
            _viewport.EnsureVisible(tree.Count, EffectiveEntryRows(_viewport.ContentRows, hasParent));
    }

    private bool EnsureSortedForRequest(
        DirectoryReadRequest request,
        DirectoryListing listing,
        PaneSort sortedWith,
        Func<DirectoryListing, PaneSort, bool> onSorted,
        out DirectoryListing effectiveListing,
        out PaneSort effectiveSort)
    {
        if (listing.Error is not null || sortedWith == Sort)
        {
            effectiveListing = listing;
            effectiveSort = sortedWith;
            return true;
        }

        if (_enqueueListingSort is null)
        {
            effectiveListing = DirectoryEntrySorter.Sort(listing, Sort);
            effectiveSort = Sort;
            return true;
        }

        var sortRequest = new ListingSortRequest(listing, Sort, onSorted);
        if (request.AttachCancel(sortRequest.Cancel))
            _enqueueListingSort(sortRequest);

        effectiveListing = listing;
        effectiveSort = sortedWith;
        return false;
    }

    private void EnsureTreeSortScheduled()
    {
        if (_pendingRead is not null || _tree is null || _appliedSort == Sort)
            return;

        CancelPendingSort();
        var inputs = _tree.CollectSortInputs();
        if (inputs.Count == 0)
        {
            _appliedSort = Sort;
            return;
        }

        if (_enqueueTreeSort is null)
        {
            var results = DirectoryEntrySorter.SortTree(inputs, Sort);
            ApplyTreeSortCore(results, Sort);
            return;
        }

        var sortRequest = new TreeSortRequest(_tree, ContentVersion, Sort, inputs, ApplyTreeSort);
        _pendingSort = sortRequest;
        _enqueueTreeSort(sortRequest);
    }

    private bool ApplyTreeSort(TreeSortRequest request, IReadOnlyList<NodeSortResult> results)
    {
        if (_pendingSort != request || request.IsCancelled)
            return false;

        _pendingSort = null;

        if (_pendingRead is not null || _tree != request.Tree || Sort != request.Sort)
            return false;

        if (ContentVersion != request.ContentVersion)
        {
            EnsureTreeSortScheduled();
            return false;
        }

        return ApplyTreeSortCore(results, request.Sort);
    }

    private bool ApplyTreeSortCore(IReadOnlyList<NodeSortResult> results, PaneSort appliedSort)
    {
        if (_tree is null)
            return false;

        if (_viewport.ParentSelected)
        {
            var changedWhileParent = _tree.ApplySort(results);
            _appliedSort = appliedSort;
            if (!changedWhileParent)
                return false;

            _viewport.EnsureParentSelected();
            ContentVersion++;
            return true;
        }

        (BranchNode Owner, string EntryName)? selected = Cursor is int cursor
            ? _tree.LocateEntry(cursor)
            : null;
        var changed = _tree.ApplySort(results);
        _appliedSort = appliedSort;

        if (!changed)
            return false;

        if (selected is { } current &&
            _tree.FindRow(current.Owner, current.EntryName) is int newRow)
        {
            _viewport.MoveToAndEnsureVisible(newRow, _tree.Count, EffectiveEntryRows(_viewport.ContentRows, HasParent));
        }

        ContentVersion++;
        return true;
    }

    private void CancelPendingSort()
    {
        var pending = _pendingSort;
        _pendingSort = null;
        pending?.Cancel();
    }

    private void CancelPendingReadSort()
    {
        var pending = _pendingReadSort;
        _pendingReadSort = null;
        pending?.Cancel();
    }

    private void CancelPendingFallbackRead()
    {
        var pending = _pendingFallbackRead;
        _pendingFallbackRead = null;
        pending?.Cancel();
    }

    private DirectoryReadRequest? OpenSelected()
    {
        if (IsParentSelected)
            return OpenParent();

        if (SelectedEntry is not { Entry.IsDirectory: true } selected)
            return null;

        CancelPendingSort();
        _pendingRead = new DirectoryReadRequest(selected.FullPath, Sort, Complete);
        return _pendingRead;
    }

    private DirectoryReadRequest? OpenParent()
    {
        if (string.IsNullOrEmpty(_parentPath))
            return null;

        CancelPendingSort();
        _pendingChild = PathComparison.GetEntryName(PathComparison.Normalize(Path));
        _pendingRead = new DirectoryReadRequest(_parentPath, Sort, Complete);
        return _pendingRead;
    }

    private DirectoryReadRequest? ExpandSelected(int rows)
    {
        if (_tree is null || Cursor is not int index)
            return null;

        var tree = _tree;
        var outcome = tree.Expand(index, node =>
            new DirectoryReadRequest(node.Path, Sort, (request, listing, sortedWith) => CompleteBranch(tree, node, request, listing, sortedWith)));

        if (outcome.MoveToFirstChild)
        {
            if (rows > 0)
                _viewport.MoveTo(index + 1, EffectiveEntryRows(rows, HasParent));
            return null;
        }

        if (outcome.Request is not null)
        {
            ContentVersion++;
            EnsureTreeSortScheduled();
        }

        return outcome.Request;
    }

    private void CollapseSelected(int rows)
    {
        if (_tree is null || Cursor is not int index)
            return;

        if (!_tree.TryCollapse(index, out var targetRow))
            return;

        _viewport.MoveToAndEnsureVisible(targetRow, EntryCount, EffectiveEntryRows(rows, HasParent));
        ContentVersion++;
        EnsureTreeSortScheduled();
    }

    private void JumpBranch(bool up, int rows)
    {
        if (_tree is null || rows <= 0)
            return;

        if (IsParentSelected)
        {
            if (up || EntryCount <= 0)
                return;

            var firstBranch = _tree.FindBranchDown(-1);
            if (firstBranch is int branchRow)
                _viewport.MoveTo(branchRow, EffectiveEntryRows(rows, HasParent));
            else
                _viewport.Move(NavigationCommand.Down, EntryCount, HasParent, rows);
            return;
        }

        if (Cursor is not int index)
            return;

        var target = up ? _tree.FindBranchUp(index) : _tree.FindBranchDown(index);
        if (target is null)
        {
            _viewport.Move(up ? NavigationCommand.Up : NavigationCommand.Down, EntryCount, HasParent, rows);
            return;
        }

        if (target.Value == index)
            return;

        _viewport.MoveTo(target.Value, EffectiveEntryRows(rows, HasParent));
    }

    private bool CompleteBranch(
        DirectoryTree tree,
        BranchNode node,
        DirectoryReadRequest request,
        DirectoryListing listing,
        PaneSort sortedWith)
    {
        if (tree != _tree || request.IsCancelled || !node.IsCurrentRequest(request))
            return false;

        if (_pendingRead is not null)
        {
            _deferredCompletions.Add(() => CompleteBranch(tree, node, request, listing, sortedWith));
            return false;
        }

        if (!EnsureSortedForRequest(
                request,
                listing,
                sortedWith,
                (sorted, usedSort) => CompleteBranch(tree, node, request, sorted, usedSort),
                out listing,
                out sortedWith))
        {
            return false;
        }

        return ApplyBranchCompletion(node, request, listing, sortedWith);
    }

    private bool ApplyBranchCompletion(
        BranchNode node,
        DirectoryReadRequest request,
        DirectoryListing listing,
        PaneSort sortedWith)
    {
        if (_tree is null || !_tree.TryCompleteBranch(node, request, listing, out var branchRow, out var insertedRows))
            return false;

        if (listing.Error is null && _marks.ReconcileDirectory(node.Path, oldListing: null, listing))
            _lastSingleToggledRow = null;

        if (listing.Error is null && sortedWith != _appliedSort)
            _appliedSort = null;

        _viewport.AdjustForBranchInsertion(branchRow, insertedRows, EffectiveEntryRows(_viewport.ContentRows, HasParent));

        // If an operation modified this branch while its initial load was still in flight, refresh it now.
        if (node.NeedsRefreshAfterLoad && node.IsAttached && _enqueueFollowUp is not null)
        {
            node.NeedsRefreshAfterLoad = false;
            var refreshReq = CreateBranchRefreshRequest(_tree, node, new OperationRefreshPlan([node.Path]));
            _enqueueFollowUp(refreshReq);
        }

        ContentVersion++;
        EnsureTreeSortScheduled();
        return true;
    }

    private void ToggleMarkAtCursor(bool advance, int rows)
    {
        if (_tree is null || VisibleListing is not { Error: null } || IsParentSelected || Cursor is not int index)
            return;

        if (!IsEntryEligible(index))
            return;

        var entry = EntryAt(index);
        var hadCachedHidden = _cachedHiddenMarkVersion == _marks.Version && _cachedHiddenContentVersion == ContentVersion;
        if (!_marks.Toggle(entry.FullPath, entry.Entry.IsDirectory))
            return;

        if (hadCachedHidden)
            _cachedHiddenMarkVersion = _marks.Version;
        _lastSingleToggledRow = index;
        _lastSingleToggledMarkVersion = _marks.Version;

        if (!advance)
            return;

        var count = EntryCount;
        for (var next = index + 1; next < count; next++)
        {
            if (IsEntryEligible(next))
            {
                _viewport.MoveTo(next, EffectiveEntryRows(rows > 0 ? rows : _viewport.ContentRows, HasParent));
                break;
            }
        }
    }

    private void MarkAllVisibleEligible()
    {
        if (_tree is null || VisibleListing is not { Error: null } || EntryCount == 0)
            return;

        var hadCachedHidden = _cachedHiddenMarkVersion == _marks.Version && _cachedHiddenContentVersion == ContentVersion;
        var count = EntryCount;
        var entries = new List<(string FullPath, bool IsDirectory)>(count);
        for (var i = 0; i < count; i++)
        {
            if (!IsEntryEligible(i))
                continue;

            var entry = EntryAt(i);
            entries.Add((entry.FullPath, entry.Entry.IsDirectory));
        }

        if (_marks.AddRange(entries))
        {
            if (hadCachedHidden)
                _cachedHiddenMarkVersion = _marks.Version;
            _lastSingleToggledRow = null;
        }
    }

    private void ClearAllMarks()
    {
        if (!_marks.Clear())
            return;

        _cachedHiddenMarkCount = 0;
        _cachedHiddenMarkVersion = _marks.Version;
        _cachedHiddenContentVersion = ContentVersion;
        _lastSingleToggledRow = null;
    }

    private void SelectChild(string child, int rows)
    {
        var effectiveRows = EffectiveEntryRows(rows > 0 ? rows : _viewport.ContentRows, HasParent);
        if (Listing?.FindEntryIndex(child) is int index && Listing.Entries[index].IsDirectory)
            _viewport.MoveToAndEnsureVisible(index, EntryCount, effectiveRows);
    }

    private void RestartRead(BranchNode node)
    {
        if (_tree is not { } tree || _enqueueFollowUp is null)
            return;

        if (node.PendingRead is { } pending)
        {
            pending.Cancel();
            node.PendingRead = new DirectoryReadRequest(node.Path, Sort, (req, listing, sortedWith) => CompleteBranch(tree, node, req, listing, sortedWith));
            _enqueueFollowUp(node.PendingRead);
        }

        if (node.PendingRefresh is not null)
        {
            node.CancelRefresh();
            _enqueueFollowUp(CreateBranchRefreshRequest(tree, node, new OperationRefreshPlan([node.Path])));
        }
    }
}

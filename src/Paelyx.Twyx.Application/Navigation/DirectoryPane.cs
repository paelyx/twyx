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
    private readonly PaneFilterState _filter = new();
    private readonly PaneMarks _marks = new();
    private readonly FolderHistory _history = new();
    private readonly DirectoryReadRequest? _sharedInitialRead;
    private DirectoryReadRequest? _interruptedInitialRead;
    private bool _closed;
    private int? _lastSingleToggledRow;
    private long _lastSingleToggledMarkVersion = -1;
    private long _cachedTreeMarkVersion = -1;
    private long _cachedTreeContentVersion = -1;
    private (long Id, string Name)[] _cachedTreeVisibleMarks = [];
    private IReadOnlySet<long>? _cachedTreeHiddenIds;
    private long _cachedFilterCountMarkVersion = -1;
    private long _cachedFilterCountContentVersion = -1;
    private long _cachedFilterCountViewVersion = -1;
    private int _cachedFilterHiddenCount;
    private long _cachedHiddenMarkVersion = -1;
    private long _cachedHiddenContentVersion = -1;
    private long _cachedHiddenViewVersion = -1;
    private IReadOnlySet<long>? _cachedHiddenMarkIds;
    private Action<DirectoryReadRequest>? _enqueueFollowUp;
    private Action<TreeSortRequest>? _enqueueTreeSort;
    private Action<ListingSortRequest>? _enqueueListingSort;
    private DirectoryReadRequest? _pendingRead;
    private ListingSortRequest? _pendingReadSort;
    private Func<bool>? _pendingReadIsInactive;
    private DirectoryReadRequest? _pendingFallbackRead;
    private TreeSortRequest? _pendingSort;
    private DirectoryTree? _tree;
    private PaneSort? _appliedSort = PaneSort.Default;
    private string? _parentPath;

    internal DirectoryPane(DirectoryReadRequest initialRead)
    {
        _sharedInitialRead = initialRead;
        _pendingRead = initialRead;
        SetPath(initialRead.Path);
    }

    private DirectoryPane(string path, PaneSort initialSort, int rows)
    {
        Sort = initialSort;
        _appliedSort = initialSort;
        if (rows > 0)
            _viewport.ContentRows = rows;
        SetPath(path);
    }

    internal static DirectoryPane CreateForTab(string path, PaneSort initialSort, int rows, out DirectoryReadRequest readRequest)
    {
        var pane = new DirectoryPane(path, initialSort, rows);
        readRequest = new DirectoryReadRequest(path, initialSort, pane.Complete);
        pane._pendingRead = readRequest;
        return pane;
    }

    internal void Close()
    {
        if (_closed)
            return;

        _closed = true;
        CancelTransition();
        CancelInterruptedInitialRead();
        CancelPendingSort();
        CancelPendingFallbackRead();
        _tree?.CancelAllPendingReads();
        _deferredCompletions.Clear();
        _deferredRefreshes.Clear();
        _enqueueFollowUp = null;
        _enqueueTreeSort = null;
        _enqueueListingSort = null;
    }

    public string Path { get; private set; } = "";
    internal PaneTab? PinTarget { get; private set; }
    public string? LoadingPath => _pendingRead?.Path;
    public DirectoryReadError? OpenError { get; private set; }
    public DirectoryReadError? RefreshError { get; private set; }
    public PaneSort Sort { get; private set; } = PaneSort.Default;
    internal long RootVersion { get; private set; }
    public long ContentVersion { get; private set; }
    public long ViewVersion { get; private set; }
    public string FilterQuery => _filter.Query;
    public bool IsFilterActive => _filter.IsActive;
    public int FilterMatchCount => _pendingRead is null ? _projection.MatchCount : 0;
    public bool HighlightWhenInactive { get; private set; }
    // A cut may outlive a tab. Keep its mark boundary without retaining the directory tree.
    internal object MarkScope { get; } = new();
    internal long LastMarkId => _marks.LastId;
    public long MarkVersion => _marks.Version;
    public int MarkCount => _marks.Count;
    public bool HasMarks => !_marks.IsEmpty;
    public int HiddenMarkCount => _pendingRead is not null ? MarkCount : GetHiddenMarkCount();
    public int? LastSingleToggledRow => _lastSingleToggledMarkVersion == _marks.Version ? _lastSingleToggledRow : null;
    public long UserNavigationVersion { get; private set; }

    // Keep the last directory, tree and position for recovery, but expose only the current rows.
    internal DirectoryListing? Listing => _tree?.Listing;
    public DirectoryListing? VisibleListing => _pendingRead is null ? Listing : null;
    private DirectoryTree? VisibleTree => _pendingRead is null ? _tree : null;

    public DirectoryReadError? ReadError => VisibleListing?.Error;
    public bool HasParent => _pendingRead is null && !_filter.IsActive && _tree is not null && !string.IsNullOrEmpty(_parentPath);
    public bool IsParentSelected => _pendingRead is null && !_filter.IsActive && _viewport.ParentSelected;
    public int? Cursor => _pendingRead is null ? _viewport.Cursor : null;
    public int Top => _pendingRead is null ? _viewport.Top : 0;
    public int EntryCount => _pendingRead is null ? _projection.Count : 0;
    public PaneEntry? SelectedEntry => _pendingRead is null && Cursor is int index ? EntryAt(index) : null;

    public bool IsReadyForDirectoryOperation =>
        LoadingPath is null && VisibleListing is { Error: null };

    public bool IsReadyForEntryOperation =>
        IsReadyForDirectoryOperation && SelectedEntry is not null && IsEntryEligible(Cursor!.Value);

    public PaneEntry EntryAt(int index) =>
        _pendingRead is null ? _projection.EntryAt(index) : throw new ArgumentOutOfRangeException(nameof(index));

    public bool IsEntryEligible(int index) =>
        _pendingRead is null && _projection.IsEligible(index);

    public bool IsContextEntry(int index) =>
        _pendingRead is null && _projection.IsContextRow(index);

    public bool IsMarked(PaneEntry entry) =>
        !_marks.IsEmpty && _marks.Contains(entry.FullPath, entry.Entry.IsDirectory);

    public IReadOnlyList<PaneMark> GetMarksSnapshot() =>
        _marks.Snapshot();

    private void ResetMarkCaches()
    {
        _cachedTreeVisibleMarks = [];
        _cachedTreeHiddenIds = null;
        _cachedTreeMarkVersion = _marks.Version;
        _cachedTreeContentVersion = ContentVersion;
        _cachedFilterCountMarkVersion = _marks.Version;
        _cachedFilterCountContentVersion = ContentVersion;
        _cachedFilterCountViewVersion = ViewVersion;
        _cachedFilterHiddenCount = 0;
        _cachedHiddenMarkIds = null;
        _cachedHiddenMarkVersion = _marks.Version;
        _cachedHiddenContentVersion = ContentVersion;
        _cachedHiddenViewVersion = ViewVersion;
    }

    private void EnsureTreeVisibilityCache()
    {
        if (_cachedTreeMarkVersion == _marks.Version && _cachedTreeContentVersion == ContentVersion)
            return;

        (_cachedTreeVisibleMarks, _cachedTreeHiddenIds) = _marks.PartitionTreeMarks(VisibleTree);
        _cachedTreeMarkVersion = _marks.Version;
        _cachedTreeContentVersion = ContentVersion;
        _cachedFilterCountViewVersion = -1;
        _cachedHiddenMarkIds = null;
        _cachedHiddenViewVersion = -1;
    }

    private int GetHiddenMarkCount()
    {
        if (_marks.IsEmpty)
        {
            if (_cachedTreeVisibleMarks.Length > 0 || _cachedTreeHiddenIds is not null || _cachedHiddenMarkIds is not null)
                ResetMarkCaches();
            return 0;
        }

        EnsureTreeVisibilityCache();
        var treeHiddenCount = _cachedTreeHiddenIds?.Count ?? 0;
        if (!_filter.IsActive)
            return treeHiddenCount;

        if (_cachedFilterCountMarkVersion != _marks.Version ||
            _cachedFilterCountContentVersion != ContentVersion ||
            _cachedFilterCountViewVersion != ViewVersion)
        {
            var query = _filter.Query;
            var hiddenByFilter = 0;
            var visibleMarks = _cachedTreeVisibleMarks;
            for (var i = 0; i < visibleMarks.Length; i++)
            {
                if (!visibleMarks[i].Name.StartsWith(query, StringComparison.OrdinalIgnoreCase))
                    hiddenByFilter++;
            }

            _cachedFilterHiddenCount = treeHiddenCount + hiddenByFilter;
            _cachedFilterCountMarkVersion = _marks.Version;
            _cachedFilterCountContentVersion = ContentVersion;
            _cachedFilterCountViewVersion = ViewVersion;
        }

        return _cachedFilterHiddenCount;
    }

    // BatchSelection can read this set in the background. Replace it on changes, never mutate it.
    internal IReadOnlySet<long>? CaptureHiddenMarkIds()
    {
        if (_marks.IsEmpty)
        {
            if (_cachedTreeVisibleMarks.Length > 0 || _cachedTreeHiddenIds is not null || _cachedHiddenMarkIds is not null)
                ResetMarkCaches();
            return null;
        }

        EnsureTreeVisibilityCache();
        if (!_filter.IsActive)
            return _cachedTreeHiddenIds;

        if (_cachedHiddenMarkVersion != _marks.Version ||
            _cachedHiddenContentVersion != ContentVersion ||
            _cachedHiddenViewVersion != ViewVersion)
        {
            var query = _filter.Query;
            var visibleMarks = _cachedTreeVisibleMarks;
            HashSet<long>? filteredHidden = null;
            for (var i = 0; i < visibleMarks.Length; i++)
            {
                var (id, name) = visibleMarks[i];
                if (name.StartsWith(query, StringComparison.OrdinalIgnoreCase))
                    continue;

                filteredHidden ??= _cachedTreeHiddenIds is null
                    ? new HashSet<long>()
                    : new HashSet<long>(_cachedTreeHiddenIds);
                filteredHidden.Add(id);
            }

            _cachedHiddenMarkIds = filteredHidden ?? _cachedTreeHiddenIds;
            _cachedHiddenMarkVersion = _marks.Version;
            _cachedHiddenContentVersion = ContentVersion;
            _cachedHiddenViewVersion = ViewVersion;
        }

        return _cachedHiddenMarkIds;
    }

    internal bool ClearMarksByIds(IReadOnlySet<long> markIds)
    {
        if (_closed || !_marks.RemoveByIds(markIds))
            return false;

        if (_marks.IsEmpty)
            ResetMarkCaches();
        _lastSingleToggledRow = null;
        return true;
    }

    internal bool ReconcileInvalidatedPaths(IReadOnlySet<string> paths, long lastId)
    {
        if (_closed || !_marks.RemoveInvalidatedSubtrees(paths, lastId))
            return false;

        if (_marks.IsEmpty)
            ResetMarkCaches();
        _lastSingleToggledRow = null;
        return true;
    }

    public PaneSelectionAnchor CaptureAnchor() =>
        new(
            this,
            SelectedEntry?.ParentPath ?? Path,
            SelectedEntry?.Entry.Name,
            UserNavigationVersion);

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
                var selectionTarget = readSort.SelectionTarget;
                var isInactive = _pendingReadIsInactive;
                CancelPendingReadSort();
                var nextSort = new ListingSortRequest(
                    listing,
                    Sort,
                    (sorted, usedSort, resolvedIndex) => CompleteCore(request, sorted, usedSort, resolvedIndex, isInactive),
                    selectionTarget);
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

    internal bool Complete(DirectoryReadRequest request, DirectoryListing listing, PaneSort sortedWith) =>
        CompleteCore(request, listing, sortedWith, selectedIndex: null, isInactive: _pendingReadIsInactive);

    private bool CompleteCore(
        DirectoryReadRequest request,
        DirectoryListing listing,
        PaneSort sortedWith,
        int? selectedIndex,
        Func<bool>? isInactive)
    {
        if (_closed)
            return false;

        if (request == _interruptedInitialRead)
        {
            // Keep the original listing hidden until the newer transition succeeds or fails.
            _interruptedInitialRead = null;
            ReplaceTree(request.Path, listing, sortedWith);
            return false;
        }

        if (_pendingRead != request)
            return false;

        if (listing.Error is null && sortedWith != Sort)
        {
            if (_enqueueListingSort is null)
            {
                listing = DirectoryEntrySorter.SortAndResolve(listing, Sort, request.SelectionTarget, out selectedIndex);
                sortedWith = Sort;
            }
            else
            {
                CancelPendingReadSort();
                var sortRequest = new ListingSortRequest(
                    listing,
                    Sort,
                    (sorted, usedSort, resolvedIndex) => CompleteCore(request, sorted, usedSort, resolvedIndex, isInactive),
                    request.SelectionTarget);
                _pendingReadSort = sortRequest;
                _enqueueListingSort(sortRequest);
                return false;
            }
        }

        if (listing.Error is null &&
            request.SelectionTarget is { Kind: RootSelectionKind.RequiredFile } &&
            (selectedIndex is null || request.RequiredFileInvalidated))
        {
            listing = DirectoryListing.Failure(DirectoryReadError.ReadFailed);
        }

        if (listing.Error is null && request.HistoryTargetInvalidated)
            listing = DirectoryListing.Failure(DirectoryReadError.ReadFailed);

        CancelPendingReadSort();
        _pendingReadIsInactive = null;
        _pendingRead = null;

        if (listing.Error is not null && _interruptedInitialRead is { } initial)
        {
            OpenError = listing.Error;
            _pendingRead = initial;
            _interruptedInitialRead = null;
            ContentVersion++;
            return true;
        }

        if (listing.Error is not null && _tree is not null)
        {
            OpenError = listing.Error;
            if (request.HistoryVisitId is long failedVisitId)
                _history.RemoveVisit(failedVisitId);
            else if (!_history.HasEntries && _tree.Listing.Error is null)
                _history.Reset(Path);
            // Redirect pending reads before accepting any queued results from the old paths.
            FlushDeferredRefreshes(restoredTree: true);
            foreach (var complete in _deferredCompletions.ToArray())
                complete();
            _deferredCompletions.Clear();
            EnsureRestoredSelectionInView();
            ContentVersion++;
            EnsureTreeSortScheduled();
            return true;
        }

        var restoringInitialRead = _tree is null && OpenError is not null;
        ApplyRootTransition(
            request.Path,
            listing,
            listing.Error is null ? sortedWith : Sort,
            clearOpenError: !restoringInitialRead,
            selectedIndex,
            shouldHighlightInactive: request.SelectionTarget is { Kind: RootSelectionKind.RequiredFile } ? isInactive : null,
            incrementUserNavigationVersion: false,
            restoredTree: restoringInitialRead,
            refreshCountAtStart: request.DeferredRefreshCountAtStart,
            historyVisitId: request.HistoryVisitId);
        return true;
    }

    internal DirectoryReadRequest OpenPath(
        string path,
        RootSelectionTarget? selectionTarget = null,
        Func<bool>? isInactive = null)
    {
        PreserveInitialRead();
        CancelTransition();
        CancelPendingSort();
        OpenError = null;

        var request = new DirectoryReadRequest(
            path,
            Sort,
            (req, listing, sortedWith, selectedIndex) => CompleteCore(req, listing, sortedWith, selectedIndex, isInactive),
            selectionTarget)
        {
            DeferredRefreshCountAtStart = _deferredRefreshes.Count
        };
        _pendingRead = request;
        _pendingReadIsInactive = isInactive;
        ContentVersion++;
        UserNavigationVersion++;
        return request;
    }

    internal void ClearInactiveHighlight() => HighlightWhenInactive = false;

    internal void ApplyPath(string path, DirectoryListing listing, int? fileIndex)
    {
        if (_closed)
            return;

        CancelTransition();
        ApplyRootTransition(
            path,
            listing,
            Sort,
            clearOpenError: true,
            selectedIndex: fileIndex,
            shouldHighlightInactive: null,
            incrementUserNavigationVersion: true,
            restoredTree: false,
            refreshCountAtStart: _deferredRefreshes.Count);
    }

    private void ApplyRootTransition(
        string path,
        DirectoryListing listing,
        PaneSort appliedSort,
        bool clearOpenError,
        int? selectedIndex,
        Func<bool>? shouldHighlightInactive,
        bool incrementUserNavigationVersion,
        bool restoredTree,
        int refreshCountAtStart,
        long? historyVisitId = null)
    {
        var hadHistory = _history.HasEntries;
        var previousPath = Path;
        var leavingEntry = hadHistory && listing.Error is null ? CaptureHistoryEntry() : default;
        if (hadHistory && listing.Error is null)
        {
            var effectivePreviousPath = RewriteDeferredPath(previousPath);
            if (!string.Equals(effectivePreviousPath, previousPath, StringComparison.Ordinal))
            {
                previousPath = effectivePreviousPath;
                leavingEntry = leavingEntry with { Path = effectivePreviousPath };
            }
        }

        ReplaceTree(path, listing, appliedSort, clearOpenError);

        FolderHistoryEntry? restoredHistoryEntry = null;
        if (listing.Error is null)
        {
            if (historyVisitId is long visitId)
            {
                if (_history.CompleteStep(visitId, leavingEntry))
                    restoredHistoryEntry = _history.Current;
            }
            else if (!hadHistory)
            {
                _history.Reset(path);
            }
            else if (!FolderHistory.AreSameRoot(previousPath, path))
            {
                _history.RecordVisit(leavingEntry, path);
            }
            else
            {
                _history.SyncCurrentPath(previousPath);
            }
        }

        if (restoredHistoryEntry is { } targetHistory)
        {
            RestoreHistorySelection(targetHistory, selectedIndex);
        }
        else if (selectedIndex is int index)
        {
            var effectiveRows = EffectiveEntryRows(_viewport.ContentRows, HasParent);
            _viewport.MoveToAndEnsureVisible(index, EntryCount, effectiveRows);
            if (shouldHighlightInactive?.Invoke() == true)
                HighlightWhenInactive = true;
        }

        ContentVersion++;
        if (incrementUserNavigationVersion)
            UserNavigationVersion++;
        FlushDeferredRefreshes(restoredTree, refreshCountAtStart);
    }

    private string RewriteDeferredPath(string path)
    {
        var current = path;
        for (var i = 0; i < _deferredRefreshes.Count; i++)
        {
            if (_deferredRefreshes[i].Rewrites is { } rewrites && rewrites.TryRewrite(current, out var rewritten))
                current = rewritten;
        }

        return current;
    }

    private void EnsureRestoredSelectionInView()
    {
        if (_filter.IsActive)
        {
            var entryRows = CurrentEntryRows();
            if (_viewport.Cursor is int matchIndex &&
                !(_projection.MatchCount > 0 && _projection.IsEligible(matchIndex) && IsValidVisibleWindow(matchIndex, _projection.Count, entryRows)))
            {
                _viewport.EnsureVisibleWithContext(matchIndex, _projection.Count, entryRows, _projection);
            }
        }
        else if (_viewport.ParentSelected && HasParent)
        {
            _viewport.EnsureParentSelected();
        }
        else
        {
            _viewport.EnsureCursorInView(EffectiveEntryRows(_viewport.ContentRows, HasParent));
        }
    }

    private FolderHistoryEntry CaptureHistoryEntry()
    {
        if (_tree is null)
            return FolderHistoryEntry.ForPath(Path);

        if (_filter.IsActive)
        {
            if (_viewport.Cursor is int filteredIdx && _projection.IsEligible(filteredIdx))
            {
                var treeRow = _projection.ToTreeRow(filteredIdx);
                var (rootIndex, entry) = _tree.LocateTopLevelEntry(treeRow);
                return new FolderHistoryEntry(Path, entry.Name, entry.IsDirectory, ParentSelected: false, rootIndex, _viewport.Top);
            }

            var origin = _filter.Origin;
            if (origin.HasValue)
            {
                var hasParent = !string.IsNullOrEmpty(_parentPath);
                if (origin.ParentSelected && hasParent)
                    return new FolderHistoryEntry(Path, null, false, ParentSelected: true, null, 0);

                if (origin.FullPath is { Length: > 0 } fullPath &&
                    _tree.FindRowByPath(fullPath, origin.IsDirectory) is int savedRow)
                {
                    var (rootIndex, entry) = _tree.LocateTopLevelEntry(savedRow);
                    return new FolderHistoryEntry(Path, entry.Name, entry.IsDirectory, ParentSelected: false, rootIndex, origin.Top);
                }

                return new FolderHistoryEntry(Path, null, false, ParentSelected: false, origin.FallbackIndex, origin.Top);
            }

            return new FolderHistoryEntry(Path, null, false, ParentSelected: false, null, 0);
        }

        if (_viewport.ParentSelected)
            return new FolderHistoryEntry(Path, null, false, ParentSelected: true, null, 0);

        if (_viewport.Cursor is int row && row >= 0 && row < _tree.Count)
        {
            var (rootIndex, entry) = _tree.LocateTopLevelEntry(row);
            return new FolderHistoryEntry(Path, entry.Name, entry.IsDirectory, ParentSelected: false, rootIndex, _viewport.Top);
        }

        return new FolderHistoryEntry(Path, null, false, ParentSelected: false, null, _viewport.Top);
    }

    private void RestoreHistorySelection(FolderHistoryEntry entry, int? resolvedIndex)
    {
        var hasParent = !string.IsNullOrEmpty(_parentPath);
        if (EntryCount == 0)
        {
            _viewport.Reset(hasEntries: false, hasParent);
            return;
        }

        if (entry.ParentSelected && hasParent)
        {
            _viewport.EnsureParentSelected();
            return;
        }

        var targetIndex = resolvedIndex ?? Math.Clamp(entry.Cursor ?? 0, 0, EntryCount - 1);
        _viewport.SetSelection(targetIndex, Math.Max(0, entry.Top));
        _viewport.EnsureVisible(EntryCount, EffectiveEntryRows(_viewport.ContentRows, hasParent));
    }

    private void PreserveInitialRead()
    {
        if (_tree is not null || _interruptedInitialRead is not null || _pendingRead is not { } initial)
            return;

        // A pending re-sort already holds the initial listing. Otherwise keep its read alive.
        if (_pendingReadSort is { } sort)
            ReplaceTree(initial.Path, sort.Listing, initial.Sort);
        else
            _interruptedInitialRead = initial;
        _pendingRead = null;
    }

    private void CancelTransition()
    {
        CancelPendingReadSort();
        _pendingReadIsInactive = null;
        if (_pendingRead is not null && _pendingRead != _sharedInitialRead)
            _pendingRead.Cancel();
        _pendingRead = null;
    }

    private void CancelInterruptedInitialRead()
    {
        if (_interruptedInitialRead != _sharedInitialRead)
            _interruptedInitialRead?.Cancel();
        _interruptedInitialRead = null;
    }

    internal static int EffectiveEntryRows(int contentRows, bool hasParent, bool hasFilterBar = false)
    {
        if (hasFilterBar)
            return contentRows == 1 ? 1 : Math.Max(0, contentRows - 1);

        if (!hasParent)
            return Math.Max(0, contentRows);

        return contentRows == 1 ? 1 : Math.Max(0, contentRows - 1);
    }

    private int CurrentEntryRows(int rows = 0) =>
        EffectiveEntryRows(rows > 0 ? rows : _viewport.ContentRows, HasParent, _filter.IsActive);

    internal bool AppendFilterText(string text, int rows)
    {
        if (rows > 0)
            _viewport.ContentRows = rows;

        if ((_pendingRead is not null && !_filter.IsActive) || _tree?.Listing is not { Error: null } || string.IsNullOrEmpty(text))
            return false;

        var currentEntry = _viewport.Cursor is int idx ? _projection.EntryAt(idx) : (PaneEntry?)null;
        var currentTreeRow = _viewport.Cursor is int c ? _projection.ToTreeRow(c) : (int?)null;

        if (!_filter.AppendText(
                text,
                parentSelected: _viewport.ParentSelected,
                fullPath: currentEntry?.FullPath,
                isDirectory: currentEntry?.Entry.IsDirectory ?? false,
                cursorTreeRow: currentTreeRow,
                top: _viewport.Top))
        {
            return false;
        }

        if (_pendingRead is null)
            OpenError = null;
        _projection.SetQuery(_filter.Query);
        ApplySelectionAfterFilterEdit(currentEntry, rows);
        ViewVersion++;
        UserNavigationVersion++;
        return true;
    }

    internal bool DeleteFilterGrapheme(int rows)
    {
        if (rows > 0)
            _viewport.ContentRows = rows;

        if (!_filter.IsActive)
            return false;

        var currentEntry = _viewport.Cursor is int idx ? _projection.EntryAt(idx) : (PaneEntry?)null;
        if (!_filter.DeleteLastGrapheme(out var clearedOrigin))
            return false;

        if (_pendingRead is null)
            OpenError = null;
        if (clearedOrigin is { } origin)
        {
            RestoreSelectionAfterFilterClear(origin, rows);
        }
        else
        {
            _projection.SetQuery(_filter.Query);
            ApplySelectionAfterFilterEdit(currentEntry, rows);
        }

        ViewVersion++;
        UserNavigationVersion++;
        return true;
    }

    internal bool ClearFilter(int rows)
    {
        if (rows > 0)
            _viewport.ContentRows = rows;

        if (!_filter.IsActive)
            return false;

        if (_pendingRead is null)
            OpenError = null;

        var origin = _filter.Clear();
        RestoreSelectionAfterFilterClear(origin, rows);
        ViewVersion++;
        UserNavigationVersion++;
        return true;
    }

    private void ApplySelectionAfterFilterEdit(PaneEntry? previousEntry, int rows)
    {
        var entryRows = CurrentEntryRows(rows);
        if (_projection.MatchCount == 0)
        {
            _viewport.SetSelection(null, 0);
            return;
        }

        if (previousEntry is { } entry &&
            _projection.FindEligibleRowByPath(entry.FullPath, entry.Entry.IsDirectory) is int preservedRow)
        {
            _viewport.MoveToMatchWithContext(preservedRow, _projection.Count, entryRows, _projection);
            return;
        }

        if (_projection.FindNextEligible(-1, 1) is int firstMatch)
        {
            _viewport.SetSelection(firstMatch, 0);
            _viewport.EnsureVisibleWithContext(firstMatch, _projection.Count, entryRows, _projection);
        }
        else
        {
            _viewport.SetSelection(null, 0);
        }
    }

    private void RestoreSelectionAfterFilterClear(PaneFilterState.SavedOrigin origin, int rows)
    {
        _projection.SetQuery("");
        if (_tree is null || _tree.Count == 0)
        {
            _viewport.Reset(hasEntries: false, hasParent: HasParent);
            return;
        }

        // While a transition read is in flight, HasParent is false; check the restored tree's parent path.
        var hasParent = !string.IsNullOrEmpty(_parentPath);
        var entryRows = EffectiveEntryRows(rows > 0 ? rows : _viewport.ContentRows, hasParent);
        if (ResolveFilterOriginRow(origin, hasParent) is not int targetRow)
        {
            _viewport.EnsureParentSelected();
            return;
        }

        _viewport.SetSelection(targetRow, origin.Top);
        _viewport.EnsureVisible(_tree.Count, entryRows);
    }

    private int? ResolveFilterOriginRow(PaneFilterState.SavedOrigin origin, bool hasParent)
    {
        if (_tree is null || _tree.Count == 0)
            return null;

        if (origin.ParentSelected && hasParent)
            return null;

        if (origin.FullPath is { Length: > 0 } savedPath &&
            _tree.FindRowByPath(savedPath, origin.IsDirectory) is int savedRow)
            return savedRow;

        return Math.Clamp(origin.FallbackIndex ?? 0, 0, _tree.Count - 1);
    }

    internal bool ApplyPathRewrites(PathRewriteIndex index, long lastId = long.MaxValue)
    {
        if (_closed || _pendingRead is not null || _tree is null || index.Renames.Count == 0)
            return false;

        var selection = SelectedEntry;
        var wasParentSelected = IsParentSelected;
        var oldCursor = Cursor;
        var oldTop = Top;
        var renames = index.Renames;
        if (index.TryRewrite(Path, out var updatedRoot))
        {
            SetPath(updatedRoot);
            if (_history.HasEntries)
                _history.SyncCurrentPath(updatedRoot);
        }

        _filter.RewritePaths(index);
        var changed = _tree.ApplyPathRewrites(index);
        var marksChanged = _marks.ApplyPathRewrites(index, Path, lastId);
        if (marksChanged)
            _lastSingleToggledRow = null;

        if (changed)
        {
            var plan = renames.Count == 1
                ? new OperationRefreshPlan([], RenamedPath: renames[0])
                : new OperationRefreshPlan([], RenamedPaths: renames);
            ApplyResolvedSelection(_tree, new RefreshBatch(plan, index), selection, wasParentSelected, oldCursor, oldTop);
            ContentVersion++;
            EnsureTreeSortScheduled();
        }

        return changed || marksChanged;
    }

    internal List<DirectoryReadRequest> PrepareSilentRefresh(
        RefreshScope scope,
        Action<DirectoryReadRequest> enqueueFollowUp)
    {
        if (_closed)
            return [];

        _enqueueFollowUp = enqueueFollowUp;

        // Defer refreshes while a directory transition read is in flight so neither the new listing
        // nor a restored listing on error becomes stale.
        if (_pendingRead is not null)
        {
            _deferredRefreshes.Add(scope);
            _pendingRead.ObserveRefresh(scope);
            if (_pendingRead.RequiredFileInvalidated || _pendingRead.HistoryTargetInvalidated)
                return [];

            if (scope.Rewrites is { } rewrites && rewrites.TryRewrite(_pendingRead.Path, out var redirected))
            {
                var redirectedTarget = _pendingRead.SelectionTarget is { Kind: RootSelectionKind.OptionalDirectory or RootSelectionKind.HistoryEntry } preservedTarget
                    ? preservedTarget
                    : (RootSelectionTarget?)null;
                var historyVisitId = _pendingRead.HistoryVisitId;
                if (historyVisitId is long visitId)
                    _history.SyncVisitPath(visitId, redirected);
                CancelTransition();
                _pendingRead = new DirectoryReadRequest(
                    redirected,
                    Sort,
                    (req, listing, sortedWith, selectedIndex) => CompleteCore(req, listing, sortedWith, selectedIndex, isInactive: null),
                    redirectedTarget)
                {
                    DeferredRefreshCountAtStart = _deferredRefreshes.Count,
                    HistoryVisitId = historyVisitId
                };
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
            if (scope.Rewrites is { } rewrites && rewrites.TryRewrite(fallback.Path, out var target))
                return [StartFallbackAncestorRead(_tree, target, enqueueFollowUp)];

            if (scope.Affects(fallback.Path))
                return [StartFallbackAncestorRead(_tree, fallback.Path, enqueueFollowUp)];
        }

        return PrepareRefreshRequests(_tree, new RefreshBatch(scope.Plan, scope.Rewrites), scope);
    }

    internal List<DirectoryReadRequest> PrepareFullRefresh()
    {
        if (_closed || _pendingRead is not null || _tree is null)
            return [];

        OpenError = null;
        return PrepareRefreshRequests(_tree, new RefreshBatch(new([Path])), null);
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

        if (command == NavigationCommand.HistoryBack)
            return NavigateHistory(-1);
        if (command == NavigationCommand.HistoryForward)
            return NavigateHistory(1);

        if (LoadingPath is not null)
            return null;

        if (command == NavigationCommand.CollapseAll)
        {
            CollapseAllBranches(rows);
            return null;
        }

        OpenError = null;
        // Keep RefreshError visible across local cursor/scroll moves until an explicit refresh succeeds or directory changes.

        var prevParentSelected = IsParentSelected;
        var prevCursor = Cursor;
        var prevTop = Top;
        var prevContent = ContentVersion;
        var prevView = ViewVersion;

        DirectoryReadRequest? request = null;
        switch (command)
        {
            case NavigationCommand.Parent:
                request = OpenParent();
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
                ToggleMarkAtCursor(step: 0, rows);
                break;
            case NavigationCommand.ToggleMarkAndAdvance:
                ToggleMarkAtCursor(step: 1, rows);
                break;
            case NavigationCommand.ToggleMarkAndRetreat:
                ToggleMarkAtCursor(step: -1, rows);
                break;
            case NavigationCommand.MarkAll:
                MarkAllVisibleEligible();
                break;
            case NavigationCommand.ClearMarks:
                ClearAllMarks();
                break;
            default:
                if (_tree is not null)
                {
                    var effectiveRows = rows > 0 ? rows : _viewport.ContentRows;
                    if (_filter.IsActive)
                        _viewport.MoveFiltered(command, EntryCount, effectiveRows, _projection);
                    else
                        _viewport.Move(command, EntryCount, HasParent, effectiveRows);
                }
                break;
        }

        if (request is not null || IsParentSelected != prevParentSelected || Cursor != prevCursor || Top != prevTop || ContentVersion != prevContent || ViewVersion != prevView)
            UserNavigationVersion++;

        return request;
    }

    internal void EnsureVisibleAfterTabShow(int rows)
    {
        if (rows <= 0)
            return;

        if (_viewport.ContentRows != rows)
        {
            EnsureVisible(rows);
            return;
        }

        if (VisibleTree is null)
            return;

        if (_filter.IsActive)
        {
            var entryRows = EffectiveEntryRows(rows, hasParent: false, hasFilterBar: true);
            if (_projection.MatchCount > 0 &&
                _viewport.Cursor is int cursor &&
                _projection.IsEligible(cursor) &&
                IsValidVisibleWindow(cursor, _projection.Count, entryRows))
            {
                return;
            }
        }
        else if (!_viewport.ParentSelected &&
            EntryCount > 0 &&
            _viewport.Cursor is int cursor)
        {
            var entryRows = EffectiveEntryRows(rows, HasParent);
            if (IsValidVisibleWindow(cursor, EntryCount, entryRows))
                return;
        }

        EnsureVisible(rows);
    }

    private bool IsValidVisibleWindow(int cursor, int entryCount, int entryRows) =>
        entryRows > 0 &&
        cursor >= _viewport.Top &&
        cursor < _viewport.Top + entryRows &&
        _viewport.Top >= 0 &&
        _viewport.Top <= Math.Max(0, entryCount - entryRows);

    internal void EnsureVisible(int rows)
    {
        _viewport.ContentRows = rows;
        if (VisibleTree is not { } tree)
            return;

        if (_filter.IsActive)
        {
            var entryRows = EffectiveEntryRows(rows, hasParent: false, hasFilterBar: true);
            if (_projection.MatchCount == 0)
            {
                _viewport.SetSelection(null, 0);
                return;
            }

            if (_viewport.Cursor is not int cursor || !_projection.IsEligible(cursor))
            {
                if (_projection.FindNextEligible(-1, 1) is int first)
                    _viewport.MoveToMatchWithContext(first, _projection.Count, entryRows, _projection);
                else
                    _viewport.SetSelection(null, 0);
                return;
            }

            _viewport.EnsureVisibleWithContext(cursor, _projection.Count, entryRows, _projection);
            return;
        }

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
        CancelInterruptedInitialRead();
        var hadPreviousTree = _tree is not null;
        var previousPath = Path;
        var previousListing = _tree?.Listing;

        CancelPendingSort();
        CancelPendingFallbackRead();
        _tree?.CancelAllPendingReads();
        _deferredCompletions.Clear();
        HighlightWhenInactive = false;
        RefreshError = null;
        if (clearOpenError)
            OpenError = null;

        SetPath(path);
        if (_filter.IsActive)
        {
            _filter.Clear();
            ViewVersion++;
        }
        _tree = new DirectoryTree(path, listing, RestartRead);
        _projection.SetQuery("");
        _projection.BindTree(_tree);
        _appliedSort = appliedSort;

        // Go to path supplies the stored spelling. Equal names ignoring case can refer to distinct roots.
        var version = _marks.Version;
        if (!hadPreviousTree || PathComparison.Normalize(previousPath) != PathComparison.Normalize(path))
            _marks.Clear();
        else
        {
            // The new tree already uses the redirected paths, but retained marks still use the old ones.
            foreach (var scope in _deferredRefreshes)
            {
                if (scope.Rewrites is { } rewrites)
                    _marks.ApplyPathRewrites(rewrites, path, scope.Plan.OriginAnchor?.MarkLimitFor(this) ?? long.MaxValue);
            }

            // The transition may have read the root before the operation changed its contents.
            if (!_deferredRefreshes.Any(scope => scope.Affects(path)))
                _marks.ReconcileDirectory(path, previousListing, listing);
        }

        if (_marks.Version != version)
            _lastSingleToggledRow = null;
        if (_marks.IsEmpty)
            ResetMarkCaches();

        var hasParent = !string.IsNullOrEmpty(_parentPath);
        _viewport.Reset(!listing.Entries.IsEmpty, hasParent);
    }

    private void SetPath(string path)
    {
        if (string.Equals(Path, path, StringComparison.Ordinal))
            return;

        RootVersion++;
        Path = path;
        _parentPath = PathComparison.GetParentPath(path);
        PinTarget = PaneTab.TryCreate(path);
    }

    // Only the original destination read in this pane can restore the moved selection.
    // A replacement read gets a new batch, even when it targets the same directory.
    private sealed class RefreshBatch(OperationRefreshPlan plan, PathRewriteIndex? rewrites = null)
    {
        public OperationRefreshPlan Plan { get; } = plan;
        public PathRewriteIndex? Rewrites { get; } = rewrites;
        public (string Path, bool IsDirectory, long NavigationVersion)? PendingMove { get; set; }
    }

    private List<DirectoryReadRequest> PrepareRefreshRequests(DirectoryTree tree, RefreshBatch batch, RefreshScope? scope)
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
            requests.Add(CreateBranchRefreshRequest(tree, node, batch));
        }

        return requests;
    }

    private DirectoryReadRequest CreateBranchRefreshRequest(DirectoryTree tree, BranchNode node, RefreshBatch batch)
    {
        var request = new DirectoryReadRequest(
            node.Path,
            Sort,
            (req, listing, sortedWith) => CompleteSilentRefresh(tree, node, req, listing, sortedWith, batch));
        node.PendingRefresh = request;
        return request;
    }

    private void FlushDeferredRefreshes(bool restoredTree, int refreshCountAtStart = 0)
    {
        if (_deferredRefreshes.Count == 0 || _enqueueFollowUp is null || _tree is null)
        {
            _deferredRefreshes.Clear();
            return;
        }

        var pending = _deferredRefreshes.ToList();
        _deferredRefreshes.Clear();

        for (var i = 0; i < pending.Count; i++)
        {
            var scope = pending[i];
            if (restoredTree && scope.Rewrites is { } rewrites)
                ApplyPathRewrites(rewrites, scope.Plan.OriginAnchor?.MarkLimitFor(this) ?? long.MaxValue);

            // Earlier operations still affect retained marks, but the new root and selection already use current paths.
            var requests = !restoredTree && i < refreshCountAtStart
                ? PrepareRefreshRequests(_tree, new RefreshBatch(scope.Plan), scope)
                : PrepareSilentRefresh(scope, _enqueueFollowUp);
            foreach (var request in requests)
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
        if (_closed || expectedTree != _tree || _pendingFallbackRead != request || request.IsCancelled)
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
        _history.SyncCurrentPath(request.Path);
        ContentVersion++;
        return true;
    }

    private bool CompleteSilentRefresh(
        DirectoryTree tree,
        BranchNode node,
        DirectoryReadRequest request,
        DirectoryListing listing,
        PaneSort sortedWith,
        RefreshBatch batch)
    {
        if (_closed || tree != _tree || request.IsCancelled || !node.IsCurrentRefresh(request))
            return false;

        if (_pendingRead is not null)
        {
            _deferredCompletions.Add(() => CompleteSilentRefresh(tree, node, request, listing, sortedWith, batch));
            return false;
        }

        if (!EnsureSortedForRequest(
                request,
                listing,
                sortedWith,
                (sorted, usedSort) => CompleteSilentRefresh(tree, node, request, sorted, usedSort, batch),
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
        {
            RefreshError = null;
            if (listing.Error is null && !_history.HasEntries)
                _history.Reset(Path);
        }

        if (listing.Error is null && sortedWith != _appliedSort)
            _appliedSort = node == tree.Root && tree.Root.Children.Count == 0 ? sortedWith : null;

        ApplyResolvedSelection(tree, batch, currentEntry, wasParentSelected, oldCursor, oldTop, node.Path);
        if (HighlightWhenInactive)
            HighlightWhenInactive = IsSameRevealedFile(currentEntry, batch.Rewrites);
        ContentVersion++;
        EnsureTreeSortScheduled();
        return true;
    }

    private bool IsSameRevealedFile(PaneEntry? previous, PathRewriteIndex? rewrites)
    {
        if (previous is not { } revealed || SelectedEntry is not { Entry.IsDirectory: false } selected)
            return false;

        var path = revealed.FullPath;
        if (rewrites is not null && rewrites.TryRewrite(path, out var updated))
            path = updated;
        return selected.FullPath == path;
    }

    private void ApplyResolvedSelection(
        DirectoryTree tree,
        RefreshBatch batch,
        PaneEntry? previousEntry,
        bool wasParentSelected,
        int? oldCursor,
        int oldTop,
        string? refreshedPath = null)
    {
        if (_filter.IsActive)
        {
            _projection.Rebuild();
            ApplyResolvedFilteredSelection(batch, previousEntry, oldCursor, refreshedPath);
            return;
        }

        var plan = batch.Plan;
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
                _projection.FindRow(plan.TargetParentPath, plan.TargetEntryName) is int targetRow)
            {
                _viewport.MoveToAndEnsureVisible(targetRow, _projection.Count, EffectiveEntryRows(_viewport.ContentRows, hasParent));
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

        var (cursor, top) = RefreshSelectionResolver.Resolve(this, tree, plan, previousEntry, oldCursor, oldTop, refreshedPath, batch.Rewrites);
        _viewport.SetSelection(cursor, top);
        if (cursor is not null)
            _viewport.EnsureVisible(tree.Count, EffectiveEntryRows(_viewport.ContentRows, hasParent));
    }

    private void ApplyResolvedFilteredSelection(
        RefreshBatch batch,
        PaneEntry? previousEntry,
        int? oldCursor,
        string? refreshedPath)
    {
        var plan = batch.Plan;
        var entryRows = CurrentEntryRows();
        RefreshSelectionResolver.ResolveOrigin(
            this,
            plan,
            refreshedPath,
            out var isUnchangedOrigin,
            out var keepPositionAfterRemoval,
            out var allowRenameTracking);

        if (isUnchangedOrigin)
        {
            if (plan.SelectionKind == RefreshSelectionKind.SelectName &&
                plan.TargetParentPath is not null &&
                plan.TargetEntryName is not null &&
                _projection.FindRow(plan.TargetParentPath, plan.TargetEntryName) is int targetRow &&
                _projection.IsEligible(targetRow))
            {
                _viewport.MoveToMatchWithContext(targetRow, _projection.Count, entryRows, _projection);
                return;
            }

            if (keepPositionAfterRemoval)
            {
                var nearest = _projection.FindNearestEligible(oldCursor ?? 0);
                if (nearest is int nearestRow)
                    _viewport.MoveToMatchWithContext(nearestRow, _projection.Count, entryRows, _projection);
                else
                    _viewport.SetSelection(null, 0);
                return;
            }
        }

        if (batch.PendingMove is { } pending &&
            refreshedPath is not null &&
            PathComparison.Normalize(refreshedPath) == PathComparison.GetParentPath(pending.Path))
        {
            batch.PendingMove = null;
            if (pending.NavigationVersion == UserNavigationVersion &&
                _projection.FindEligibleRowByPath(pending.Path, pending.IsDirectory) is int pendingRow)
            {
                _viewport.MoveToMatchWithContext(pendingRow, _projection.Count, entryRows, _projection);
                return;
            }
        }

        if (previousEntry is { } current)
        {
            var lookupPath = current.FullPath;
            var rewritten = false;
            if (allowRenameTracking && batch.Rewrites is { } rewrites && rewrites.TryRewrite(lookupPath, out var updatedPath))
            {
                lookupPath = updatedPath;
                rewritten = true;
            }

            if (_projection.FindEligibleRowByPath(lookupPath, current.Entry.IsDirectory) is int preservedRow)
            {
                _viewport.EnsureVisibleWithContext(preservedRow, _projection.Count, entryRows, _projection);
                _viewport.SetSelection(preservedRow, _viewport.Top);
                _viewport.EnsureVisible(_projection.Count, entryRows);
                return;
            }

            // Another source may remove the temporary fallback before the destination arrives.
            // Keep tracking the original selection until the user moves or edits the filter.
            if (rewritten && refreshedPath is not null &&
                batch.PendingMove?.NavigationVersion != UserNavigationVersion &&
                PathComparison.Normalize(refreshedPath) != PathComparison.GetParentPath(lookupPath))
            {
                batch.PendingMove = (lookupPath, current.Entry.IsDirectory, UserNavigationVersion);
            }
        }

        var fallback = _projection.FindNearestEligible(oldCursor ?? 0);
        if (fallback is int nextRow)
            _viewport.MoveToMatchWithContext(nextRow, _projection.Count, entryRows, _projection);
        else
            _viewport.SetSelection(null, 0);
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
        if (_closed || _pendingSort != request || request.IsCancelled)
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
            ? _projection.LocateEntry(cursor)
            : null;
        var changed = _tree.ApplySort(results);
        _appliedSort = appliedSort;

        if (!changed)
            return false;

        if (_filter.IsActive)
        {
            _projection.Rebuild();
            if (_projection.MatchCount == 0)
            {
                _viewport.SetSelection(null, 0);
            }
            else if (selected is { } current &&
                     _projection.FindRow(current.Owner, current.EntryName) is int filteredRow &&
                     _projection.IsEligible(filteredRow))
            {
                _viewport.MoveToMatchWithContext(filteredRow, _projection.Count, CurrentEntryRows(), _projection);
            }
            else if (_projection.FindNextEligible(-1, 1) is int firstMatch)
            {
                _viewport.MoveToMatchWithContext(firstMatch, _projection.Count, CurrentEntryRows(), _projection);
            }
        }
        else if (selected is { } current &&
            _projection.FindRow(current.Owner, current.EntryName) is int newRow)
        {
            _viewport.MoveToAndEnsureVisible(newRow, _projection.Count, EffectiveEntryRows(_viewport.ContentRows, HasParent));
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

    internal OpenTarget ResolveOpenTarget(int rows = 0)
    {
        if (LoadingPath is not null)
            return OpenTarget.None;

        if (IsParentSelected)
        {
            if (rows > 0)
                _viewport.ContentRows = rows;
            OpenError = null;
            var parentRequest = OpenParent();
            if (parentRequest is not null)
                UserNavigationVersion++;
            return parentRequest is null ? OpenTarget.None : OpenTarget.Directory(parentRequest);
        }

        if (!IsReadyForEntryOperation || SelectedEntry is not { } selected)
            return OpenTarget.None;

        if (selected.Entry.IsDirectory)
        {
            if (rows > 0)
                _viewport.ContentRows = rows;
            OpenError = null;
            var directoryRequest = OpenDirectory(selected.FullPath);
            UserNavigationVersion++;
            return OpenTarget.Directory(directoryRequest);
        }

        OpenError = null;
        return OpenTarget.File(new FileLaunchRequest(selected.FullPath, selected.Entry.Name));
    }

    private DirectoryReadRequest? NavigateHistory(int delta)
    {
        var pendingVisitId = _pendingRead?.HistoryVisitId;
        if (_closed || (_pendingRead is not null && pendingVisitId is null))
            return null;

        if (!_history.TryStep(delta, pendingVisitId, out var targetId, out var targetEntry))
            return null;

        if (targetId == _history.CurrentVisitId)
        {
            CancelTransition();
            OpenError = null;
            FlushDeferredRefreshes(restoredTree: true);
            foreach (var complete in _deferredCompletions.ToArray())
                complete();
            _deferredCompletions.Clear();
            EnsureRestoredSelectionInView();
            ContentVersion++;
            UserNavigationVersion++;
            EnsureTreeSortScheduled();
            return null;
        }

        CancelTransition();
        CancelPendingSort();
        OpenError = null;

        var selectionTarget = !targetEntry.ParentSelected && targetEntry.SelectedName is { Length: > 0 } name
            ? RootSelectionTarget.HistoryEntry(name, targetEntry.SelectedIsDirectory)
            : (RootSelectionTarget?)null;
        var request = new DirectoryReadRequest(
            targetEntry.Path,
            Sort,
            (req, listing, sortedWith, selectedIndex) => CompleteCore(req, listing, sortedWith, selectedIndex, isInactive: null),
            selectionTarget)
        {
            DeferredRefreshCountAtStart = _deferredRefreshes.Count,
            HistoryVisitId = targetId
        };
        _pendingRead = request;
        ContentVersion++;
        UserNavigationVersion++;
        return request;
    }

    private DirectoryReadRequest OpenDirectory(string fullPath)
    {
        CancelPendingSort();
        _pendingReadIsInactive = null;
        _pendingRead = new DirectoryReadRequest(fullPath, Sort, Complete);
        return _pendingRead;
    }

    private DirectoryReadRequest? OpenParent()
    {
        if (string.IsNullOrEmpty(_parentPath))
            return null;

        CancelPendingSort();
        _pendingReadIsInactive = null;
        var target = RootSelectionTarget.OptionalDirectory(PathComparison.GetEntryName(PathComparison.Normalize(Path)));
        _pendingRead = new DirectoryReadRequest(
            _parentPath,
            Sort,
            (req, listing, sortedWith, selectedIndex) => CompleteCore(req, listing, sortedWith, selectedIndex, isInactive: null),
            target);
        return _pendingRead;
    }

    private DirectoryReadRequest? ExpandSelected(int rows)
    {
        if (_tree is null || Cursor is not int index)
            return null;

        var wasFiltered = _filter.IsActive;
        if (wasFiltered && !_projection.IsEligible(index))
            return null;

        var tree = _tree;
        var treeRow = _projection.ToTreeRow(index);
        if (wasFiltered && !tree.EntryAt(treeRow).Entry.IsDirectory)
            return null;

        var entryRows = 0;
        if (wasFiltered)
        {
            _filter.Clear();
            _projection.SetQuery("");
            ViewVersion++;
            entryRows = EffectiveEntryRows(rows > 0 ? rows : _viewport.ContentRows, HasParent);
            _viewport.MoveToAndEnsureVisible(treeRow, tree.Count, entryRows);
        }

        var outcome = tree.Expand(treeRow, node =>
            new DirectoryReadRequest(node.Path, Sort, (request, listing, sortedWith) => CompleteBranch(tree, node, request, listing, sortedWith)));

        if (wasFiltered)
        {
            if (outcome.MoveToFirstChild)
            {
                _viewport.AdjustForBranchInsertion(treeRow, 1, entryRows);
                return null;
            }
        }
        else if (outcome.MoveToFirstChild)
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
        if (_filter.IsActive || _tree is null || Cursor is not int index)
            return;

        if (!_tree.TryCollapse(_projection.ToTreeRow(index), out var targetRow))
            return;

        var paneTarget = _projection.FromTreeRow(targetRow) ?? targetRow;
        FinishCollapse(paneTarget, rows);
    }

    private void CollapseAllBranches(int rows)
    {
        if (_tree is null || !_tree.HasExpandedBranches)
            return;

        int? treeRow;
        if (_filter.IsActive)
        {
            var savedIndex = Cursor;
            var origin = _filter.Clear();
            treeRow = savedIndex is int index
                ? _projection.ToTreeRow(index)
                : ResolveFilterOriginRow(origin, !string.IsNullOrEmpty(_parentPath));

            _projection.SetQuery("");
            ViewVersion++;
        }
        else
        {
            treeRow = IsParentSelected ? null : Cursor;
        }

        if (!_tree.TryCollapseAll(treeRow, out var targetRow))
            return;

        OpenError = null;
        FinishCollapse(targetRow, rows);
        UserNavigationVersion++;
    }

    private void FinishCollapse(int? targetRow, int rows)
    {
        if (targetRow is int row)
            _viewport.MoveToAndEnsureVisible(row, EntryCount, EffectiveEntryRows(rows > 0 ? rows : _viewport.ContentRows, HasParent));
        else
            _viewport.EnsureParentSelected();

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

        if (_filter.IsActive)
        {
            var currentTreeRow = _projection.ToTreeRow(index);
            while (true)
            {
                var nextTreeRow = up ? _tree.FindBranchUp(currentTreeRow) : _tree.FindBranchDown(currentTreeRow);
                if (nextTreeRow is null || nextTreeRow.Value == currentTreeRow)
                    break;

                if (_projection.FromTreeRow(nextTreeRow.Value) is int matchRow &&
                    _projection.IsEligible(matchRow) &&
                    matchRow != index)
                {
                    if (up)
                        _viewport.MoveToMatchWithContext(matchRow, EntryCount, CurrentEntryRows(rows), _projection);
                    else
                        _viewport.MoveTo(matchRow, CurrentEntryRows(rows));
                    return;
                }

                currentTreeRow = nextTreeRow.Value;
            }

            return;
        }

        var target = up ? _tree.FindBranchUp(_projection.ToTreeRow(index)) : _tree.FindBranchDown(_projection.ToTreeRow(index));
        if (target is null)
        {
            _viewport.Move(up ? NavigationCommand.Up : NavigationCommand.Down, EntryCount, HasParent, rows);
            return;
        }

        var paneTarget = _projection.FromTreeRow(target.Value);
        if (paneTarget is null || paneTarget.Value == index)
            return;

        _viewport.MoveTo(paneTarget.Value, EffectiveEntryRows(rows, HasParent));
    }

    private bool CompleteBranch(
        DirectoryTree tree,
        BranchNode node,
        DirectoryReadRequest request,
        DirectoryListing listing,
        PaneSort sortedWith)
    {
        if (_closed || tree != _tree || request.IsCancelled || !node.IsCurrentRequest(request))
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
        var previousEntry = _filter.IsActive ? SelectedEntry : null;
        if (_tree is null || !_tree.TryCompleteBranch(node, request, listing, out var branchRow, out var insertedRows))
            return false;

        if (!node.NeedsRefreshAfterLoad && listing.Error is null && _marks.ReconcileDirectory(node.Path, oldListing: null, listing))
            _lastSingleToggledRow = null;

        if (listing.Error is null && sortedWith != _appliedSort)
            _appliedSort = null;

        if (_filter.IsActive)
        {
            _projection.Rebuild();
            if (_projection.MatchCount == 0)
            {
                _viewport.SetSelection(null, 0);
            }
            else if (previousEntry is { } entry &&
                     _projection.FindEligibleRowByPath(entry.FullPath, entry.Entry.IsDirectory) is int preservedRow)
            {
                _viewport.SetSelection(preservedRow, _viewport.Top);
                _viewport.EnsureVisible(_projection.Count, CurrentEntryRows());
            }
            else if (_projection.FindNextEligible(-1, 1) is int firstMatch)
            {
                _viewport.MoveToMatchWithContext(firstMatch, _projection.Count, CurrentEntryRows(), _projection);
            }
        }
        else
        {
            _viewport.AdjustForBranchInsertion(branchRow, insertedRows, EffectiveEntryRows(_viewport.ContentRows, HasParent));
        }

        // If an operation modified this branch while its initial load was still in flight, refresh it now.
        if (node.NeedsRefreshAfterLoad && node.IsAttached && _enqueueFollowUp is not null)
        {
            node.NeedsRefreshAfterLoad = false;
            var refreshReq = CreateBranchRefreshRequest(_tree, node, new RefreshBatch(new([node.Path])));
            _enqueueFollowUp(refreshReq);
        }

        ContentVersion++;
        EnsureTreeSortScheduled();
        return true;
    }

    private void ToggleMarkAtCursor(int step, int rows)
    {
        if (_tree is null || VisibleListing is not { Error: null } || IsParentSelected || Cursor is not int index)
            return;

        if (!IsEntryEligible(index))
            return;

        var entry = EntryAt(index);
        if (!_marks.Toggle(entry.FullPath, entry.Entry.IsDirectory, out _))
            return;

        _lastSingleToggledRow = index;
        _lastSingleToggledMarkVersion = _marks.Version;

        if (step == 0)
            return;

        if (_projection.FindNextEligible(index, step) is int next)
        {
            var entryRows = CurrentEntryRows(rows);
            if (_filter.IsActive && step < 0)
                _viewport.MoveToMatchWithContext(next, EntryCount, entryRows, _projection);
            else
                _viewport.MoveTo(next, entryRows);
        }
    }

    private void MarkAllVisibleEligible()
    {
        if (_tree is null || VisibleListing is not { Error: null } || EntryCount == 0)
            return;

        if (_marks.AddRange(_projection.EligibleEntries(), out _))
            _lastSingleToggledRow = null;
    }

    private void ClearAllMarks()
    {
        if (!_marks.Clear())
            return;

        ResetMarkCaches();
        _lastSingleToggledRow = null;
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
            _enqueueFollowUp(CreateBranchRefreshRequest(tree, node, new RefreshBatch(new([node.Path]))));
        }
    }
}

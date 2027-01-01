using Paelyx.Twyx.Application.Navigation.Loading;
using Paelyx.Twyx.Application.Navigation.Refresh;
using Paelyx.Twyx.Application.Navigation.Sorting;
using Paelyx.Twyx.Application.Operations.Batch;

namespace Paelyx.Twyx.Application.Navigation;

public sealed class NavigationSession : IDisposable
{
    private readonly ReadDirectory _read;
    private readonly ReadDrives? _readDrives;
    private readonly ProbePath? _probe;
    private readonly IFileLauncher? _fileLauncher;
    private Action<Action>? _post;
    private readonly DirectoryNavigation _navigation;
    private DirectoryLoader? _loader;
    private DriveLoader? _driveLoader;
    private FileLaunchRunner? _fileLaunchRunner;
    private Action? _onChanged;
    private Action? _onPinRejected;
    private long _operationRefreshVersion;
    private int _leftRows;
    private int _rightRows;
    private bool _disposed;

    public NavigationSession(
        string path,
        ReadDirectory read,
        ReadDrives? readDrives = null,
        ProbePath? probe = null,
        IFileLauncher? fileLauncher = null,
        TabSnapshot? tabs = null)
    {
        _read = read;
        _probe = probe;
        _readDrives = readDrives;
        _fileLauncher = fileLauncher;
        _navigation = new DirectoryNavigation(path, tabs);
        if (readDrives is null)
            _navigation.ApplyDriveListing(DriveListing.Empty);
    }

    public bool SupportsGoToPath => _probe is not null;
    internal long SideVersion => _navigation.SideVersion;
    public PaneSide ActiveSide => _navigation.ActiveSide;
    public DirectoryPane Left => _navigation.Left;
    public DirectoryPane Right => _navigation.Right;
    public PaneTabStrip LeftTabs => _navigation.LeftTabs;
    public PaneTabStrip RightTabs => _navigation.RightTabs;
    public DirectoryPane Active => _navigation.Active;
    public DirectoryPane Inactive => _navigation.Inactive;
    public DriveBarState DriveBar => _navigation.DriveBar;

    public TabSnapshot CaptureTabs() => new(LeftTabs.Tabs, RightTabs.Tabs);

    private int ActiveRows => ActiveSide == PaneSide.Left ? _leftRows : _rightRows;

    internal IEnumerable<DirectoryPane> EnumerateOpenPanes() => _navigation.EnumerateOpenPanes();

    // Called on the UI thread after the first frame. Post must enqueue without waiting for the UI.
    public Task StartAsync(
        Action<Action> post,
        Action onChanged,
        Action<FileLaunchFailure>? onFileLaunchFailed = null,
        Action? onPinRejected = null)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        if (_loader is not null)
            throw new InvalidOperationException("Navigation has already started.");

        _onChanged = onChanged;
        _onPinRejected = onPinRejected;
        _post = post;
        _loader = new DirectoryLoader(_read, post, onChanged);
        if (_fileLauncher is not null)
            _fileLaunchRunner = new FileLaunchRunner(_fileLauncher, post, onFileLaunchFailed);
        foreach (var pane in EnumerateOpenPanes())
            AttachBackgroundEnqueuers(pane);

        var initialRead = _loader.LoadAsync(_navigation.InitialRead);
        if (_navigation.RightInitialRead is { } rightRead)
            initialRead = Task.WhenAll(initialRead, _loader.LoadAsync(rightRead));
        if (_readDrives is not null)
        {
            _driveLoader = new DriveLoader(_readDrives, post, ApplyDriveListing);
            _ = _driveLoader.RefreshAsync();
        }

        return initialRead;
    }

    public PathNavigation? TryBeginGoToPath()
    {
        if (_disposed || _post is null || _probe is null)
            return null;

        var pane = Active;
        var version = pane.UserNavigationVersion;
        return new PathNavigation(pane, _read, _probe, _post,
            () => !_disposed && ReferenceEquals(Active, pane) && pane.UserNavigationVersion == version,
            () => _operationRefreshVersion,
            () => _onChanged?.Invoke());
    }

    public Task ExecuteAsync(NavigationCommand command)
    {
        if (_disposed || _loader is null)
            return Task.CompletedTask;

        if (command == NavigationCommand.Open)
        {
            var openErrorBefore = Active.OpenError;
            var openTarget = _navigation.ExecuteOpen(ActiveRows);
            if (openTarget.DirectoryRead is { } readRequest)
            {
                _onChanged?.Invoke();
                return _loader.LoadAsync(readRequest);
            }

            if (openTarget.FileLaunch is { } fileLaunch)
            {
                if (Active.OpenError != openErrorBefore)
                    _onChanged?.Invoke();
                return _fileLaunchRunner is null ? Task.CompletedTask : _fileLaunchRunner.OpenAsync(fileLaunch);
            }

            return Task.CompletedTask;
        }

        if (command == NavigationCommand.Refresh)
            return RefreshPaneAsync(Active);

        if (TryGetSortColumn(command, out var sortColumn))
            return SortPaneAsync(Active, sortColumn);

        var before = Selection;
        var result = _navigation.Execute(command, ActiveRows);
        if (result.PinRejected)
            _onPinRejected?.Invoke();
        if (result.NewPane is { } newPane)
            AttachBackgroundEnqueuers(newPane);

        if (result.ReadRequest is not null || result.Changed || before != Selection)
            _onChanged?.Invoke();

        return result.ReadRequest is null ? Task.CompletedTask : _loader.LoadAsync(result.ReadRequest);
    }

    public bool AppendFilterText(string text)
    {
        if (_disposed || _loader is null)
            return false;

        if (!Active.AppendFilterText(text, ActiveRows))
            return false;

        _onChanged?.Invoke();
        return true;
    }

    public bool DeleteFilterGrapheme()
    {
        if (_disposed || _loader is null)
            return false;

        if (!Active.DeleteFilterGrapheme(ActiveRows))
            return false;

        _onChanged?.Invoke();
        return true;
    }

    public bool ClearFilter()
    {
        if (_disposed || _loader is null)
            return false;

        if (!Active.ClearFilter(ActiveRows))
            return false;

        _onChanged?.Invoke();
        return true;
    }

    public Task BeginDriveSelectionAsync(PaneSide side)
    {
        if (_disposed || _loader is null)
            return Task.CompletedTask;

        _navigation.BeginDriveSelection(side);
        _onChanged?.Invoke();
        return _driveLoader is null ? Task.CompletedTask : _driveLoader.RefreshAsync();
    }

    public void MoveDriveSelection(int delta)
    {
        if (_disposed || _loader is null)
            return;

        if (_navigation.MoveDriveSelection(delta))
            _onChanged?.Invoke();
    }

    public void SelectDriveByPosition(int position)
    {
        if (_disposed || _loader is null)
            return;

        if (_navigation.SelectDriveByPosition(position))
            _onChanged?.Invoke();
    }

    public void CancelDriveSelection()
    {
        if (_disposed || _loader is null)
            return;

        if (_navigation.CancelDriveSelection())
            _onChanged?.Invoke();
    }

    public Task ConfirmDriveSelectionAsync() => ConfirmDriveAsync(letterOverride: null);

    public Task ConfirmDriveLetterAsync(char letter) => ConfirmDriveAsync(letter);

    private Task ConfirmDriveAsync(char? letterOverride)
    {
        if (_disposed || _loader is null)
            return Task.CompletedTask;

        var request = _navigation.ConfirmDriveSelection(letterOverride);
        if (request is null)
            return Task.CompletedTask;

        _onChanged?.Invoke();
        return _loader.LoadAsync(request);
    }

    private void ApplyDriveListing(DriveListing listing)
    {
        if (_disposed)
            return;

        if (_navigation.ApplyDriveListing(listing))
            _onChanged?.Invoke();
    }

    public PaneSelectionAnchor CaptureOperationAnchor()
    {
        var limits = new Dictionary<object, long>(ReferenceEqualityComparer.Instance);
        foreach (var pane in EnumerateOpenPanes())
            limits[pane.MarkScope] = pane.LastMarkId;

        return Active.CaptureAnchor() with { PaneMarkLimits = limits };
    }

    public void ReconcileInvalidatedMarks(BatchOperationSnapshot snapshot, IReadOnlySet<long> ids)
    {
        if (!_disposed && BatchMarkReconciler.ReconcilePreview(this, snapshot, ids))
            _onChanged?.Invoke();
    }

    internal void ReconcileInvalidatedMarks(PaneSelectionAnchor anchor, IReadOnlySet<string> paths)
    {
        if (_disposed || paths.Count == 0)
            return;

        var keys = PaneMarks.BuildInvalidationKeys(paths);
        var changed = false;
        foreach (var pane in EnumerateOpenPanes())
            changed |= pane.ReconcileInvalidatedPaths(keys, anchor.MarkLimitFor(pane));
        if (changed)
            _onChanged?.Invoke();
    }

    public void ApplyBatchMarkReconciliation(BatchExecutionResult batchResult)
    {
        if (_disposed)
            return;

        if (BatchMarkReconciler.ReconcileAfterBatch(this, batchResult))
            _onChanged?.Invoke();
    }

    public Task RefreshAfterOperationAsync(OperationRefreshPlan plan)
    {
        if (_disposed || _loader is null)
            return Task.CompletedTask;

        _operationRefreshVersion++;
        var loader = _loader;
        var scope = new RefreshScope(plan);
        bool ApplyChanges(DirectoryPane pane)
        {
            var limit = plan.OriginAnchor?.MarkLimitFor(pane) ?? long.MaxValue;
            var changed = pane.ReconcileInvalidatedPaths(scope.InvalidatedMarkRoots, limit);
            if (scope.Rewrites is { } renames)
                changed |= pane.ApplyPathRewrites(renames, limit);
            return changed;
        }

        var panesChanged = false;
        foreach (var pane in EnumerateOpenPanes())
            panesChanged |= ApplyChanges(pane);
        if (panesChanged)
            _onChanged?.Invoke();

        var tasks = new List<Task>();
        foreach (var pane in EnumerateOpenPanes())
            EnqueuePaneRefresh(pane, scope, loader, tasks);

        return tasks.Count == 0 ? Task.CompletedTask : Task.WhenAll(tasks);
    }

    public Task RefreshPaneAsync(DirectoryPane pane)
    {
        if (_disposed || _loader is null)
            return Task.CompletedTask;

        return Task.WhenAll(pane.PrepareFullRefresh().Select(_loader.LoadAsync));
    }

    private Task SortPaneAsync(DirectoryPane pane, PaneSortColumn column)
    {
        var sortRequest = pane.ChangeSort(column);
        _onChanged?.Invoke();
        return sortRequest is null ? Task.CompletedTask : _loader!.SortTreeAsync(sortRequest);
    }

    private static bool TryGetSortColumn(NavigationCommand command, out PaneSortColumn column)
    {
        switch (command)
        {
            case NavigationCommand.SortByName:
                column = PaneSortColumn.Name;
                return true;
            case NavigationCommand.SortByType:
                column = PaneSortColumn.Type;
                return true;
            case NavigationCommand.SortByDate:
                column = PaneSortColumn.Date;
                return true;
            case NavigationCommand.SortBySize:
                column = PaneSortColumn.Size;
                return true;
            default:
                column = default;
                return false;
        }
    }

    private void EnqueuePaneRefresh(DirectoryPane pane, RefreshScope scope, DirectoryLoader loader, List<Task> tasks)
    {
        foreach (var request in pane.PrepareSilentRefresh(scope, EnqueueFollowUp))
            tasks.Add(loader.LoadAsync(request));
    }

    private void AttachBackgroundEnqueuers(DirectoryPane pane) =>
        pane.SetBackgroundEnqueuers(EnqueueFollowUp, EnqueueTreeSort, EnqueueListingSort);

    private void EnqueueFollowUp(DirectoryReadRequest followUp)
    {
        if (!_disposed && _loader is not null)
            _ = _loader.LoadAsync(followUp);
    }

    private void EnqueueTreeSort(TreeSortRequest sortRequest)
    {
        if (!_disposed && _loader is not null)
            _ = _loader.SortTreeAsync(sortRequest);
    }

    private void EnqueueListingSort(ListingSortRequest sortRequest)
    {
        if (!_disposed && _loader is not null)
            _ = _loader.SortListingAsync(sortRequest);
    }

    private (DirectoryPane Pane, long LeftTabsVersion, long RightTabsVersion, long ContentVersion, long ViewVersion, long MarkVersion, bool ParentSelected, int? Cursor, int Top, DirectoryReadError? Error, DirectoryReadError? RefreshError, PaneSort Sort) Selection =>
        (Active, LeftTabs.Version, RightTabs.Version, Active.ContentVersion, Active.ViewVersion, Active.MarkVersion, Active.IsParentSelected, Active.Cursor, Active.Top, Active.OpenError, Active.RefreshError, Active.Sort);

    public void Resize(int rows) => Resize(rows, rows);

    public void Resize(int leftRows, int rightRows)
    {
        _leftRows = leftRows;
        _rightRows = rightRows;
        _navigation.Resize(leftRows, rightRows);
    }

    public void Dispose()
    {
        _disposed = true;
        _fileLaunchRunner?.Dispose();
        _driveLoader?.Dispose();
        _loader?.Dispose();
    }
}

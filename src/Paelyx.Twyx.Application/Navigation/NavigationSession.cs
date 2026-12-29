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
    private long _operationRefreshVersion;
    private int _rows;
    private bool _disposed;

    public NavigationSession(
        string path,
        ReadDirectory read,
        ReadDrives? readDrives = null,
        ProbePath? probe = null,
        IFileLauncher? fileLauncher = null)
    {
        _read = read;
        _probe = probe;
        _readDrives = readDrives;
        _fileLauncher = fileLauncher;
        _navigation = new DirectoryNavigation(path);
        if (readDrives is null)
            _navigation.ApplyDriveListing(DriveListing.Empty);
    }

    public bool SupportsGoToPath => _probe is not null;
    public DirectoryPane Left => _navigation.Left;
    public DirectoryPane Right => _navigation.Right;
    public DirectoryPane Active => _navigation.Active;
    public DirectoryPane Inactive => _navigation.Inactive;
    public DriveBarState DriveBar => _navigation.DriveBar;

    // Called on the UI thread after the first frame. Post must enqueue without waiting for the UI.
    public Task StartAsync(Action<Action> post, Action onChanged, Action<FileLaunchFailure>? onFileLaunchFailed = null)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        if (_loader is not null)
            throw new InvalidOperationException("Navigation has already started.");

        _onChanged = onChanged;
        _post = post;
        _loader = new DirectoryLoader(_read, post, onChanged);
        if (_fileLauncher is not null)
            _fileLaunchRunner = new FileLaunchRunner(_fileLauncher, post, onFileLaunchFailed);
        Left.SetBackgroundEnqueuers(EnqueueFollowUp, EnqueueTreeSort, EnqueueListingSort);
        Right.SetBackgroundEnqueuers(EnqueueFollowUp, EnqueueTreeSort, EnqueueListingSort);

        var initialRead = _loader.LoadAsync(_navigation.InitialRead);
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
            () => !_disposed && Active == pane && pane.UserNavigationVersion == version,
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
            var openTarget = _navigation.ExecuteOpen(_rows);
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
        var request = _navigation.Execute(command, _rows);
        if (request is not null || before != Selection)
            _onChanged?.Invoke();

        return request is null ? Task.CompletedTask : _loader.LoadAsync(request);
    }

    public bool AppendFilterText(string text)
    {
        if (_disposed || _loader is null)
            return false;

        if (!Active.AppendFilterText(text, _rows))
            return false;

        _onChanged?.Invoke();
        return true;
    }

    public bool DeleteFilterGrapheme()
    {
        if (_disposed || _loader is null)
            return false;

        if (!Active.DeleteFilterGrapheme(_rows))
            return false;

        _onChanged?.Invoke();
        return true;
    }

    public bool ClearFilter()
    {
        if (_disposed || _loader is null)
            return false;

        if (!Active.ClearFilter(_rows))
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

    public PaneSelectionAnchor CaptureOperationAnchor() =>
        Active.CaptureAnchor() with { OtherPaneLastMarkId = Inactive.LastMarkId };

    public void ReconcileInvalidatedMarks(BatchOperationSnapshot snapshot, IReadOnlySet<long> ids)
    {
        if (!_disposed && BatchMarkReconciler.ReconcilePreview(this, snapshot, ids))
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

        var panesChanged = ApplyChanges(Left);
        panesChanged |= ApplyChanges(Right);
        if (panesChanged)
            _onChanged?.Invoke();

        var tasks = new List<Task>();
        EnqueuePaneRefresh(Left, scope, loader, tasks);
        EnqueuePaneRefresh(Right, scope, loader, tasks);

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

    private (DirectoryPane Pane, long ContentVersion, long ViewVersion, long MarkVersion, bool ParentSelected, int? Cursor, int Top, DirectoryReadError? Error, DirectoryReadError? RefreshError, PaneSort Sort) Selection =>
        (Active, Active.ContentVersion, Active.ViewVersion, Active.MarkVersion, Active.IsParentSelected, Active.Cursor, Active.Top, Active.OpenError, Active.RefreshError, Active.Sort);

    public void Resize(int rows)
    {
        _rows = rows;
        _navigation.Resize(rows);
    }

    public void Dispose()
    {
        _disposed = true;
        _fileLaunchRunner?.Dispose();
        _driveLoader?.Dispose();
        _loader?.Dispose();
    }
}

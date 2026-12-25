using Paelyx.Twyx.Application.Navigation.Loading;
using Paelyx.Twyx.Application.Navigation.Refresh;

namespace Paelyx.Twyx.Application.Navigation;

public sealed class NavigationSession(string path, ReadDirectory read) : IDisposable
{
    private readonly DirectoryNavigation _navigation = new(path);
    private DirectoryLoader? _loader;
    private Action? _onChanged;
    private int _rows;
    private bool _disposed;

    public DirectoryPane Left => _navigation.Left;
    public DirectoryPane Right => _navigation.Right;
    public DirectoryPane Active => _navigation.Active;
    public DirectoryPane Inactive => _navigation.Inactive;

    // Called on the UI thread after the first frame. Post must enqueue without waiting for the UI.
    public Task StartAsync(Action<Action> post, Action onChanged)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        if (_loader is not null)
            throw new InvalidOperationException("Navigation has already started.");

        _onChanged = onChanged;
        _loader = new DirectoryLoader(read, post, onChanged);
        Left.SetFollowUpEnqueuer(EnqueueFollowUp);
        Right.SetFollowUpEnqueuer(EnqueueFollowUp);
        return _loader.LoadAsync(_navigation.InitialRead);
    }

    public Task ExecuteAsync(NavigationCommand command)
    {
        if (_disposed || _loader is null)
            return Task.CompletedTask;

        if (command == NavigationCommand.Refresh)
            return RefreshPaneAsync(Active);

        var before = Selection;
        var request = _navigation.Execute(command, _rows);
        if (request is not null || before != Selection)
            _onChanged?.Invoke();

        return request is null ? Task.CompletedTask : _loader.LoadAsync(request);
    }

    public Task RefreshAfterOperationAsync(OperationRefreshPlan plan)
    {
        if (_disposed || _loader is null)
            return Task.CompletedTask;

        var loader = _loader;
        if (plan.RenamedPath is { } rename)
        {
            var rewrote = Left.ApplyPathRewrite(rename);
            rewrote |= Right.ApplyPathRewrite(rename);
            if (rewrote)
                _onChanged?.Invoke();
        }

        var scope = new RefreshScope(plan);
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

    private (DirectoryPane Pane, long ContentVersion, int? Cursor, int Top, DirectoryReadError? Error, DirectoryReadError? RefreshError) Selection =>
        (Active, Active.ContentVersion, Active.Cursor, Active.Top, Active.OpenError, Active.RefreshError);

    public void Resize(int rows)
    {
        _rows = rows;
        _navigation.Resize(rows);
    }

    public void Dispose()
    {
        _disposed = true;
        _loader?.Dispose();
    }
}

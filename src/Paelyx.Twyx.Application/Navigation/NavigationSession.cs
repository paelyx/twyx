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

    // Called on the UI thread after the first frame. Post must enqueue without waiting for the UI.
    public Task StartAsync(Action<Action> post, Action onChanged)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        if (_loader is not null)
            throw new InvalidOperationException("Navigation has already started.");

        _onChanged = onChanged;
        _loader = new DirectoryLoader(read, post, () =>
        {
            // The viewport may have changed while reading the parent directory.
            _navigation.Resize(_rows);
            onChanged();
        });
        return _loader.LoadAsync(_navigation.InitialRead);
    }

    public Task ExecuteAsync(NavigationCommand command)
    {
        if (_disposed || _loader is null)
            return Task.CompletedTask;

        var before = Selection;
        var request = _navigation.Execute(command, _rows);
        if (request is not null || before != Selection)
            _onChanged?.Invoke();

        return request is null ? Task.CompletedTask : _loader.LoadAsync(request);
    }

    private (DirectoryPane Pane, long ContentVersion, int? Cursor, int Top, DirectoryReadError? Error) Selection =>
        (Active, Active.ContentVersion, Active.Cursor, Active.Top, Active.OpenError);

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

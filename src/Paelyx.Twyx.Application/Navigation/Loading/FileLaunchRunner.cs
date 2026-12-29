namespace Paelyx.Twyx.Application.Navigation.Loading;

internal sealed class FileLaunchRunner(
    IFileLauncher launcher,
    Action<Action> post,
    Action<FileLaunchFailure>? onFailed,
    Func<Action, Task>? schedule = null) : IDisposable
{
    private readonly CancellationTokenSource _cancellation = new();
    private readonly Lock _lifetime = new();
    private readonly Func<Action, Task> _schedule = schedule ?? Task.Run;
    private bool _disposed;

    public Task OpenAsync(FileLaunchRequest request)
    {
        lock (_lifetime)
        {
            if (_disposed)
                return Task.CompletedTask;

            var token = _cancellation.Token;
            return _schedule(() => Launch(request, token));
        }
    }

    private void Launch(FileLaunchRequest request, CancellationToken token)
    {
        lock (_lifetime)
        {
            if (_disposed || token.IsCancellationRequested)
                return;
        }

        FileLaunchResult result;
        try
        {
            result = launcher.Open(request.FullPath);
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            result = FileLaunchResult.Failure(FileLaunchError.Failed);
        }

        if (result.Error is not { } error || onFailed is null)
            return;

        var failure = new FileLaunchFailure(request.Name, error);
        lock (_lifetime)
        {
            if (_disposed || token.IsCancellationRequested)
                return;

            post(() =>
            {
                if (!token.IsCancellationRequested)
                    onFailed(failure);
            });
        }
    }

    public void Dispose()
    {
        lock (_lifetime)
        {
            if (_disposed)
                return;

            _disposed = true;
        }

        try
        {
            _cancellation.Cancel();
        }
        finally
        {
            _cancellation.Dispose();
        }
    }
}

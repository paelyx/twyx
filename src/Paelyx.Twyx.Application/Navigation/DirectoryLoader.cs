namespace Paelyx.Twyx.Application.Navigation;

public sealed class DirectoryLoader(
    ReadDirectory read,
    Action<Action> invoke,
    Action onChanged) : IDisposable
{
    private readonly CancellationTokenSource _cancellation = new();
    private readonly Lock _lifetime = new();

    public Task LoadAsync(DirectoryReadRequest request)
    {
        var token = _cancellation.Token;
        return Task.Run(() =>
        {
            var listing = read(request.Path, token);

            // Only queue callbacks while the application is alive. Never lock during I/O.
            lock (_lifetime)
            {
                if (token.IsCancellationRequested)
                    return;

                invoke(() =>
                {
                    if (token.IsCancellationRequested)
                        return;

                    request.Complete(listing);
                    onChanged();
                });
            }
        }, token);
    }

    public void Dispose()
    {
        lock (_lifetime)
        {
            _cancellation.Cancel();
            _cancellation.Dispose();
        }
    }
}

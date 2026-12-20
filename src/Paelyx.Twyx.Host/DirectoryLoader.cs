namespace Paelyx.Twyx.Host;

internal sealed class DirectoryLoader(Action<Action> invoke, Action redraw) : IDisposable
{
    private readonly CancellationTokenSource _cancellation = new();
    private readonly Lock _lifetime = new();

    public Task LoadAsync(DirectoryRead request)
    {
        var token = _cancellation.Token;
        return Task.Run(() =>
        {
            var listing = DirectoryReader.Read(request.Path, token);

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
                    redraw();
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

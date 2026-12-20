namespace Paelyx.Twyx.Application.Navigation;

internal sealed class DirectoryLoader(
    ReadDirectory read,
    Action<Action> post,
    Action onChanged) : IDisposable
{
    private readonly CancellationTokenSource _cancellation = new();
    private readonly Lock _lifetime = new();
    private bool _disposed;

    public Task LoadAsync(DirectoryReadRequest request)
    {
        lock (_lifetime)
        {
            if (_disposed)
                return Task.CompletedTask;

            var token = _cancellation.Token;
            return Task.Run(() => Load(request, token));
        }
    }

    private void Load(DirectoryReadRequest request, CancellationToken token)
    {
        DirectoryListing listing;
        try
        {
            token.ThrowIfCancellationRequested();
            listing = read(request.Path, token);
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested)
        {
            return;
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            // A failed reader must still release the pane's pending request.
            listing = DirectoryListing.Failure(DirectoryReadError.ReadFailed);
        }

        // Serialize enqueueing with shutdown. The dispatcher must not wait for the UI.
        lock (_lifetime)
        {
            if (_disposed)
                return;

            post(() =>
            {
                if (token.IsCancellationRequested)
                    return;

                request.Complete(listing);
                onChanged();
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

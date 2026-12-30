using Paelyx.Twyx.Application.Navigation.Sorting;

namespace Paelyx.Twyx.Application.Navigation.Loading;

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
            if (_disposed || request.IsCancelled)
                return Task.CompletedTask;

            var loaderToken = _cancellation.Token;
            var linked = CancellationTokenSource.CreateLinkedTokenSource(loaderToken);
            if (!request.AttachCancel(() => CancelSafely(linked)))
            {
                linked.Dispose();
                return Task.CompletedTask;
            }

            return Task.Run(() => Load(request, linked, loaderToken));
        }
    }

    public Task SortTreeAsync(TreeSortRequest request)
    {
        lock (_lifetime)
        {
            if (_disposed || request.IsCancelled)
                return Task.CompletedTask;

            var loaderToken = _cancellation.Token;
            var linked = CancellationTokenSource.CreateLinkedTokenSource(loaderToken);
            if (!request.AttachCancel(() => CancelSafely(linked)))
            {
                linked.Dispose();
                return Task.CompletedTask;
            }

            return Task.Run(() => SortTree(request, linked, loaderToken));
        }
    }

    public Task SortListingAsync(ListingSortRequest request)
    {
        lock (_lifetime)
        {
            if (_disposed || request.IsCancelled)
                return Task.CompletedTask;

            var loaderToken = _cancellation.Token;
            var linked = CancellationTokenSource.CreateLinkedTokenSource(loaderToken);
            if (!request.AttachCancel(() => CancelSafely(linked)))
            {
                linked.Dispose();
                return Task.CompletedTask;
            }

            return Task.Run(() => SortListing(request, linked, loaderToken));
        }
    }

    private void Load(DirectoryReadRequest request, CancellationTokenSource linked, CancellationToken loaderToken)
    {
        DirectoryListing listing;
        int? selectedIndex = null;
        var token = linked.Token;
        try
        {
            token.ThrowIfCancellationRequested();
            listing = read(request.Path, token);
            if (listing.Error is null)
            {
                listing = DirectoryEntrySorter.Sort(listing, request.Sort, token);
                if (request.SelectionTarget is { } target && !target.TryResolve(listing, out selectedIndex))
                    listing = DirectoryListing.Failure(DirectoryReadError.ReadFailed);
            }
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
        finally
        {
            request.DetachCancel();
            linked.Dispose();
        }

        // Serialize enqueueing with shutdown. The dispatcher must not wait for the UI.
        lock (_lifetime)
        {
            if (_disposed || request.IsCancelled)
                return;

            post(() =>
            {
                if (loaderToken.IsCancellationRequested || request.IsCancelled)
                    return;

                if (request.Complete(listing, request.Sort, selectedIndex))
                    onChanged();
            });
        }
    }

    private void SortTree(TreeSortRequest request, CancellationTokenSource linked, CancellationToken loaderToken)
    {
        List<NodeSortResult> results;
        var token = linked.Token;
        try
        {
            token.ThrowIfCancellationRequested();
            results = DirectoryEntrySorter.SortTree(request.Inputs, request.Sort, token);
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested)
        {
            return;
        }
        finally
        {
            request.DetachCancel();
            linked.Dispose();
        }

        lock (_lifetime)
        {
            if (_disposed || request.IsCancelled)
                return;

            post(() =>
            {
                if (loaderToken.IsCancellationRequested || request.IsCancelled)
                    return;

                if (request.Complete(results))
                    onChanged();
            });
        }
    }

    private void SortListing(ListingSortRequest request, CancellationTokenSource linked, CancellationToken loaderToken)
    {
        DirectoryListing sorted;
        int? selectedIndex = null;
        var token = linked.Token;
        try
        {
            token.ThrowIfCancellationRequested();
            sorted = DirectoryEntrySorter.Sort(request.Listing, request.Sort, token);
            if (request.SelectionTarget is { } target && !target.TryResolve(sorted, out selectedIndex))
                sorted = DirectoryListing.Failure(DirectoryReadError.ReadFailed);
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested)
        {
            return;
        }
        finally
        {
            request.DetachCancel();
            linked.Dispose();
        }

        lock (_lifetime)
        {
            if (_disposed || request.IsCancelled)
                return;

            post(() =>
            {
                if (loaderToken.IsCancellationRequested || request.IsCancelled)
                    return;

                if (request.Complete(sorted, selectedIndex))
                    onChanged();
            });
        }
    }

    private static void CancelSafely(CancellationTokenSource source)
    {
        try
        {
            source.Cancel();
        }
        catch (ObjectDisposedException)
        {
            // Work already completed and disposed the linked token source.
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

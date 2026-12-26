namespace Paelyx.Twyx.Application.Navigation.Sorting;

internal sealed class ListingSortRequest
{
    private readonly Lock _sync = new();
    private Func<DirectoryListing, PaneSort, bool>? _complete;
    private Action? _cancel;
    private bool _cancelled;

    public ListingSortRequest(
        DirectoryListing listing,
        PaneSort sort,
        Func<DirectoryListing, PaneSort, bool> complete)
    {
        Listing = listing;
        Sort = sort;
        _complete = complete;
    }

    public DirectoryListing Listing { get; }
    public PaneSort Sort { get; }

    public bool IsCancelled
    {
        get { lock (_sync) return _cancelled; }
    }

    public bool Complete(DirectoryListing sortedListing)
    {
        Func<DirectoryListing, PaneSort, bool>? handler;
        lock (_sync)
        {
            if (_cancelled)
                return false;

            handler = _complete;
            _complete = null;
            _cancel = null;
        }

        return handler?.Invoke(sortedListing, Sort) ?? false;
    }

    public void Cancel()
    {
        Action? cancel;
        lock (_sync)
        {
            if (_cancelled)
                return;

            _cancelled = true;
            cancel = _cancel;
            _cancel = null;
            _complete = null;
        }

        cancel?.Invoke();
    }

    public bool AttachCancel(Action cancel)
    {
        lock (_sync)
        {
            if (_cancelled)
                return false;

            _cancel = cancel;
            return true;
        }
    }

    public void DetachCancel()
    {
        lock (_sync)
            _cancel = null;
    }
}

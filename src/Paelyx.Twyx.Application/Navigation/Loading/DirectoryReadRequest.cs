using Paelyx.Twyx.Application.Navigation.Sorting;

namespace Paelyx.Twyx.Application.Navigation.Loading;

internal sealed class DirectoryReadRequest
{
    private readonly Lock _sync = new();
    private Func<DirectoryReadRequest, DirectoryListing, PaneSort, bool>? _complete;
    private Action? _cancel;
    private bool _cancelled;

    public DirectoryReadRequest(
        string path,
        PaneSort sort,
        Func<DirectoryReadRequest, DirectoryListing, PaneSort, bool> complete)
    {
        Path = path;
        Sort = sort;
        _complete = complete;
    }

    public string Path { get; }
    public PaneSort Sort { get; }
    public bool IsCancelled { get { lock (_sync) return _cancelled; } }

    public bool Complete(DirectoryListing listing)
    {
        var sorted = listing.Error is null
            ? DirectoryEntrySorter.Sort(listing, Sort)
            : listing;
        return Complete(sorted, Sort);
    }

    public bool Complete(DirectoryListing listing, PaneSort sortedWith)
    {
        Func<DirectoryReadRequest, DirectoryListing, PaneSort, bool>? handler;
        lock (_sync)
        {
            if (_cancelled)
                return false;

            handler = _complete;
            _complete = null;
            _cancel = null;
        }

        return handler?.Invoke(this, listing, sortedWith) ?? false;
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

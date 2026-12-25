namespace Paelyx.Twyx.Application.Navigation.Loading;

internal sealed class DirectoryReadRequest
{
    private readonly Lock _sync = new();
    private Func<DirectoryReadRequest, DirectoryListing, bool>? _complete;
    private Action? _cancel;
    private bool _cancelled;

    public DirectoryReadRequest(string path, Func<DirectoryReadRequest, DirectoryListing, bool> complete)
    {
        Path = path;
        _complete = complete;
    }

    public string Path { get; }
    public bool IsCancelled { get { lock (_sync) return _cancelled; } }

    public bool Complete(DirectoryListing listing)
    {
        Func<DirectoryReadRequest, DirectoryListing, bool>? handler;
        lock (_sync)
        {
            if (_cancelled)
                return false;

            handler = _complete;
            _complete = null;
            _cancel = null;
        }

        return handler?.Invoke(this, listing) ?? false;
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

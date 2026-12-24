namespace Paelyx.Twyx.Application.Navigation;

internal sealed class DirectoryReadRequest(string path, Func<DirectoryReadRequest, DirectoryListing, bool> complete)
{
    private readonly Lock _sync = new();
    private Action? _cancel;
    private bool _cancelled;

    public string Path { get; } = path;
    public bool IsCancelled { get { lock (_sync) return _cancelled; } }

    public bool Complete(DirectoryListing listing) =>
        !IsCancelled && complete(this, listing);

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

namespace Paelyx.Twyx.Application.Navigation;

internal sealed class RequestLifetime<THandler>(THandler complete)
    where THandler : class
{
    private readonly Lock _sync = new();
    private THandler? _complete = complete;
    private Action? _cancel;
    private bool _cancelled;

    public bool IsCancelled
    {
        get { lock (_sync) return _cancelled; }
    }

    public THandler? TakeCompletion()
    {
        lock (_sync)
        {
            if (_cancelled)
                return null;

            var handler = _complete;
            _complete = null;
            _cancel = null;
            return handler;
        }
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

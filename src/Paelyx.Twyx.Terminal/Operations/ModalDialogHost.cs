namespace Paelyx.Twyx.Terminal.Operations;

internal sealed class ModalDialogHost(Action onModalClosed)
{
    private readonly Queue<Action> _deferred = new();
    private int _depth;
    private bool _flushSuppressed;

    public bool IsIdle => _depth == 0 && _deferred.Count == 0;

    public void Run(Action showDialog, bool suppressFlush = false)
    {
        var previousSuppress = _flushSuppressed;
        if (suppressFlush)
            _flushSuppressed = true;

        _depth++;
        try
        {
            showDialog();
        }
        finally
        {
            _depth--;
            if (suppressFlush)
                _flushSuppressed = previousSuppress;
            onModalClosed();
        }

        if (_depth == 0 && !suppressFlush && !_flushSuppressed)
            FlushDeferred();
    }

    public void EnqueueOrRun(Action action)
    {
        if (_depth > 0 || _flushSuppressed)
        {
            _deferred.Enqueue(action);
            return;
        }

        action();
    }

    public void FlushDeferred()
    {
        while (_depth == 0 && !_flushSuppressed && _deferred.Count > 0)
            _deferred.Dequeue()();
    }
}

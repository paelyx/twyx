namespace Paelyx.Twyx.Application.Navigation.Loading;

public sealed class ClipboardCopyRunner(
    IClipboardWriter writer,
    Action<Action> post,
    Action<ClipboardCopyOutcome> onCompleted,
    Func<Action, Task>? schedule = null) : IDisposable
{
    private readonly CancellationTokenSource _cancellation = new();
    private readonly Lock _gate = new();
    private readonly Queue<ClipboardCopyRequest> _queue = new();
    private readonly Func<Action, Task> _schedule = schedule ?? Task.Run;
    private bool _workerRunning;
    private bool _disposed;

    public bool Enqueue(ClipboardCopyRequest request)
    {
        lock (_gate)
        {
            if (_disposed)
                return false;

            _queue.Enqueue(request);
            if (_workerRunning)
                return true;

            _workerRunning = true;
            var token = _cancellation.Token;
            _ = _schedule(() => ProcessQueue(token));
            return true;
        }
    }

    private void ProcessQueue(CancellationToken token)
    {
        while (true)
        {
            ClipboardCopyRequest request;
            lock (_gate)
            {
                if (_disposed || token.IsCancellationRequested || _queue.Count == 0)
                {
                    _workerRunning = false;
                    return;
                }

                request = _queue.Dequeue();
            }

            ClipboardWriteResult result;
            try
            {
                result = writer.WriteText(request.Text);
            }
            catch (Exception ex) when (ex is not OutOfMemoryException)
            {
                result = ClipboardWriteResult.Unavailable;
            }

            var outcome = new ClipboardCopyOutcome(request.Kind, result);
            lock (_gate)
            {
                if (_disposed || token.IsCancellationRequested)
                {
                    _workerRunning = false;
                    return;
                }

                post(() =>
                {
                    if (!token.IsCancellationRequested)
                        onCompleted(outcome);
                });
            }
        }
    }

    public void Dispose()
    {
        lock (_gate)
        {
            if (_disposed)
                return;

            _disposed = true;
            _queue.Clear();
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

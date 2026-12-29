namespace Paelyx.Twyx.Application.Navigation.Loading;

public sealed class ClipboardCopyRunner(
    IClipboardWriter writer,
    Action<Action> post,
    Action<ClipboardCopyOutcome> onCompleted,
    Func<Action, Task>? schedule = null,
    TimeProvider? timeProvider = null,
    TimeSpan? busyTimeout = null) : IDisposable
{
    public static readonly TimeSpan DefaultBusyTimeout = TimeSpan.FromMilliseconds(240);

    private readonly CancellationTokenSource _cancellation = new();
    private readonly Lock _gate = new();
    private readonly Queue<QueuedRequest> _queue = new();
    private readonly Func<Action, Task> _schedule = schedule ?? Task.Run;
    private readonly TimeProvider _timeProvider = timeProvider ?? TimeProvider.System;
    private readonly TimeSpan _busyTimeout = busyTimeout ?? DefaultBusyTimeout;
    private bool _workerRunning;
    private bool _disposed;

    public bool Enqueue(ClipboardCopyRequest request)
    {
        var enqueuedAt = _timeProvider.GetTimestamp();
        lock (_gate)
        {
            if (_disposed)
                return false;

            _queue.Enqueue(new QueuedRequest(request, enqueuedAt));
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
            QueuedRequest item;
            lock (_gate)
            {
                if (_disposed || token.IsCancellationRequested || _queue.Count == 0)
                {
                    _workerRunning = false;
                    return;
                }

                item = _queue.Dequeue();
            }

            var remaining = _busyTimeout - _timeProvider.GetElapsedTime(item.EnqueuedAt);
            ClipboardWriteResult result;
            if (remaining <= TimeSpan.Zero)
            {
                result = ClipboardWriteResult.Busy;
            }
            else
            {
                try
                {
                    result = writer.WriteText(item.Request.Text, remaining);
                }
                catch (Exception ex) when (ex is not OutOfMemoryException)
                {
                    result = ClipboardWriteResult.Unavailable;
                }
            }

            var outcome = new ClipboardCopyOutcome(item.Request.Kind, result);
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

    private readonly record struct QueuedRequest(ClipboardCopyRequest Request, long EnqueuedAt);
}

namespace Paelyx.Twyx.Application.Navigation.Loading;

public sealed class ClipboardDispatcher(Action<Action> post, Func<Action, Task>? schedule = null) : IDisposable
{
    private readonly CancellationTokenSource _cancellation = new();
    private readonly Lock _gate = new();
    private readonly Queue<Action<CancellationToken>> _queue = new();
    private readonly Func<Action, Task> _schedule = schedule ?? Task.Run;
    private bool _workerRunning;
    private bool _disposed;
    private Write? _pending;

    // A paste queued before a write's UI acknowledgement depends on that exact write.
    public bool Enqueue<T>(Func<CancellationToken, T> work, Action<T> completed, T failure,
        Func<T, bool>? writeSucceeded = null, bool requiresWrite = false)
    {
        lock (_gate)
        {
            if (_disposed)
                return false;

            var dependency = requiresWrite ? _pending : null;
            var write = writeSucceeded is null ? null : new Write();
            if (write is not null)
                _pending = write;
            _queue.Enqueue(token =>
            {
                var result = failure;
                try
                {
                    if (dependency is not { Succeeded: false })
                        result = work(token);
                }
                catch (Exception ex) when (ex is not OutOfMemoryException)
                {
                    // Report the typed failure and keep draining the queue.
                }

                if (write is not null)
                    write.Succeeded = writeSucceeded!(result);
                lock (_gate)
                {
                    if (!_disposed)
                        post(() =>
                        {
                            if (token.IsCancellationRequested)
                                return;
                            lock (_gate)
                            {
                                if (write is not null && ReferenceEquals(_pending, write))
                                    _pending = null;
                            }
                            completed(result);
                        });
                }
            });
            if (!_workerRunning)
            {
                _workerRunning = true;
                var token = _cancellation.Token;
                _ = _schedule(() => ProcessQueue(token));
            }
            return true;
        }
    }

    private void ProcessQueue(CancellationToken token)
    {
        while (true)
        {
            Action<CancellationToken> work;
            lock (_gate)
            {
                if (_disposed || _queue.Count == 0)
                {
                    _workerRunning = false;
                    return;
                }
                work = _queue.Dequeue();
            }
            work(token);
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

    private sealed class Write
    {
        public bool Succeeded { get; set; }
    }
}

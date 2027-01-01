using Paelyx.Twyx.Application.Operations.Clipboard;

namespace Paelyx.Twyx.Application.Navigation.Loading;

public sealed class ClipboardDispatcher(
    Action<Action> post,
    Func<Action, Task>? schedule = null,
    TimeProvider? timeProvider = null) : IDisposable
{
    private readonly CancellationTokenSource _cancellation = new();
    private readonly Lock _gate = new();
    private readonly Queue<Action<CancellationToken>> _queue = new();
    private readonly Func<Action, Task> _schedule = schedule ?? Task.Run;
    private readonly TimeProvider _clock = timeProvider ?? TimeProvider.System;
    private TimeSpan _clipboardElapsed;
    private long? _activeClipboardStart;
    private bool _workerRunning;
    private bool _disposed;
    private Write? _pending;

    internal TimeSpan CurrentClipboardTime
    {
        get
        {
            lock (_gate)
                return _clipboardElapsed +
                    (_activeClipboardStart is { } start ? _clock.GetElapsedTime(start) : TimeSpan.Zero);
        }
    }

    // Track only actual clipboard calls so slow file preparation never drains text retry budgets.
    public T RunClipboard<T>(Func<T> action)
    {
        lock (_gate)
            _activeClipboardStart = _clock.GetTimestamp();
        try
        {
            return action();
        }
        finally
        {
            lock (_gate)
            {
                if (_activeClipboardStart is { } start)
                {
                    _clipboardElapsed += _clock.GetElapsedTime(start);
                    _activeClipboardStart = null;
                }
            }
        }
    }

    public bool Enqueue<T>(Func<CancellationToken, T> work, Action<T> completed, T failure,
        Func<T, FileClipboardSnapshot?>? publication = null)
    {
        lock (_gate)
        {
            if (_disposed)
                return false;

            var write = publication is null ? null : new Write();
            if (write is not null)
                _pending = write;
            QueueWork(token =>
            {
                var result = failure;
                try
                {
                    result = work(token);
                }
                catch (Exception ex) when (ex is not OutOfMemoryException)
                {
                    // Report the typed failure and keep draining the queue.
                }

                if (write is not null)
                    write.Snapshot = publication!(result);
                Post(() =>
                {
                    lock (_gate)
                    {
                        if (write is not null && ReferenceEquals(_pending, write))
                            _pending = null;
                    }
                    completed(result);
                }, token);
            });
            return true;
        }
    }

    // Capture the exact write awaiting UI acknowledgement. Only the synchronous
    // clipboard read is serialized. Disk validation continues outside the queue.
    public void EnqueuePaste<T>(Func<FileClipboardSnapshot?, CancellationToken, Task<T>> prepare,
        Action<T> completed, T failure, T skipped)
    {
        lock (_gate)
        {
            if (_disposed)
                return;
            var dependency = _pending;
            QueueWork(token => _ = PrepareAsync(dependency, token));
        }

        async Task PrepareAsync(Write? dependency, CancellationToken token)
        {
            T result;
            try
            {
                result = dependency is { Snapshot: null }
                    ? skipped
                    : await prepare(dependency?.Snapshot, token).ConfigureAwait(false);
            }
            catch (Exception ex) when (ex is not OutOfMemoryException)
            {
                result = failure;
            }
            Post(() => completed(result), token);
        }
    }

    private void QueueWork(Action<CancellationToken> work)
    {
        _queue.Enqueue(work);
        if (_workerRunning)
            return;
        _workerRunning = true;
        var token = _cancellation.Token;
        _ = _schedule(() => ProcessQueue(token));
    }

    private void Post(Action completion, CancellationToken token)
    {
        lock (_gate)
        {
            if (!_disposed)
                post(() =>
                {
                    if (!token.IsCancellationRequested)
                        completion();
                });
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
        public FileClipboardSnapshot? Snapshot { get; set; }
    }
}

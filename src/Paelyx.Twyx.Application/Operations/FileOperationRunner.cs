namespace Paelyx.Twyx.Application.Operations;

public sealed class FileOperationRunner : IDisposable
{
    private readonly Action<Action> _post;
    private readonly Action<FileOperationProgress?> _onProgress;
    private readonly Action<long, FileOperationResult> _onCompleted;
    private readonly TimeSpan _initialDelay;
    private readonly TimeSpan _throttleInterval;
    private readonly Lock _sync = new();

    private CancellationTokenSource? _activeCts;
    private Timer? _progressTimer;
    private long _generation;
    private bool _disposed;
    private bool _isRunning;
    private bool _isCancelling;
    private FileOperationKind? _activeKind;
    private FileOperationProgress? _latestProgress;
    private FileOperationProgress? _lastPostedProgress;

    public FileOperationRunner(
        Action<Action> post,
        Action<FileOperationProgress?> onProgress,
        Action<long, FileOperationResult> onCompleted,
        TimeSpan? initialDelay = null,
        TimeSpan? throttleInterval = null)
    {
        _post = post;
        _onProgress = onProgress;
        _onCompleted = onCompleted;
        _initialDelay = initialDelay ?? TimeSpan.FromMilliseconds(200);
        _throttleInterval = throttleInterval ?? TimeSpan.FromMilliseconds(100);
    }

    public bool IsRunning
    {
        get
        {
            lock (_sync)
                return _isRunning;
        }
    }

    public bool IsCancelling
    {
        get
        {
            lock (_sync)
                return _isCancelling;
        }
    }

    public FileOperationKind? ActiveKind
    {
        get
        {
            lock (_sync)
                return _activeKind;
        }
    }

    public bool TryStart(
        FileOperationKind kind,
        Func<Action<FileOperationProgress>, CancellationToken, FileOperationResult> work,
        out long operationId,
        FileOperationProgress? initialProgress = null)
    {
        CancellationTokenSource cts;
        long generation;

        lock (_sync)
        {
            if (_disposed || _isRunning)
            {
                operationId = 0;
                return false;
            }

            _isRunning = true;
            _isCancelling = false;
            _activeKind = kind;
            _generation++;
            generation = _generation;
            operationId = generation;
            _latestProgress = initialProgress;
            _lastPostedProgress = null;
            cts = new CancellationTokenSource();
            _activeCts = cts;

            var due = _initialDelay <= TimeSpan.Zero ? _throttleInterval : _initialDelay;
            _progressTimer = new Timer(_ => FlushProgress(generation), null, due, _throttleInterval);
        }

        _ = Task.Run(() => Execute(generation, kind, work, cts));
        return true;
    }

    public bool RequestCancel()
    {
        CancellationTokenSource? cts;
        FileOperationKind? kind;
        long generation;

        lock (_sync)
        {
            if (_disposed || !_isRunning || _isCancelling)
                return false;

            _isCancelling = true;
            cts = _activeCts;
            kind = _activeKind;
            generation = _generation;
            if (kind is { } activeKind)
            {
                _latestProgress = new FileOperationProgress(
                    activeKind,
                    FileOperationPhase.Cancelling,
                    IsIndeterminate: true,
                    CanCancel: false);
            }
        }

        if (kind is { } k)
        {
            var cancelling = new FileOperationProgress(k, FileOperationPhase.Cancelling, IsIndeterminate: true, CanCancel: false);
            PostIfCurrent(generation, () => _onProgress(cancelling));
        }

        try
        {
            cts?.Cancel();
        }
        catch (ObjectDisposedException)
        {
            // Operation finished concurrently.
        }

        return true;
    }

    private void Execute(
        long generation,
        FileOperationKind kind,
        Func<Action<FileOperationProgress>, CancellationToken, FileOperationResult> work,
        CancellationTokenSource cts)
    {
        FileOperationResult result;
        var token = cts.Token;
        try
        {
            result = work(progress => RecordProgress(generation, progress), token);
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested)
        {
            result = FileOperationResult.Failure(
                kind,
                FileOperationErrorCode.Cancelled,
                cancelled: true);
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            result = FileOperationResult.Failure(
                kind,
                FileOperationErrorCode.IoError,
                win32Error: ex.HResult & 0xFFFF);
        }
        finally
        {
            Timer? timerToDispose;
            lock (_sync)
            {
                timerToDispose = _progressTimer;
                _progressTimer = null;
                if (_generation == generation)
                    _activeCts = null;
            }

            timerToDispose?.Dispose();
            cts.Dispose();
        }

        // Keep _isRunning = true until the UI thread atomically completes this generation right before _onCompleted!
        // This prevents a new operation or Quit from interleaving between worker completion and UI handling.
        lock (_sync)
        {
            if (_disposed || _generation != generation)
                return;

            _post(() =>
            {
                lock (_sync)
                {
                    if (_disposed || _generation != generation)
                        return;

                    if (_isCancelling && result.PreparedDeletion is not null)
                        result = FileOperationResult.Failure(kind, FileOperationErrorCode.Cancelled, cancelled: true);

                    _isRunning = false;
                    _isCancelling = false;
                    _activeKind = null;
                    _latestProgress = null;
                    _lastPostedProgress = null;
                }

                _onProgress(null);
                _onCompleted(generation, result);
            });
        }
    }

    private void RecordProgress(long generation, FileOperationProgress progress)
    {
        lock (_sync)
        {
            if (_disposed || !_isRunning || _generation != generation || _activeCts is null)
                return;

            if (_isCancelling)
                return;

            _latestProgress = progress;
        }
    }

    private void FlushProgress(long generation)
    {
        FileOperationProgress? toPost;
        lock (_sync)
        {
            if (_disposed || !_isRunning || _generation != generation || _activeCts is null)
                return;

            if (_latestProgress is null || Equals(_latestProgress, _lastPostedProgress))
                return;

            toPost = _latestProgress;
            _lastPostedProgress = toPost;
        }

        PostIfCurrent(generation, () => _onProgress(toPost));
    }

    private void PostIfCurrent(long generation, Action callback)
    {
        lock (_sync)
        {
            if (_disposed || !_isRunning || _generation != generation)
                return;

            _post(() =>
            {
                lock (_sync)
                {
                    if (_disposed || !_isRunning || _generation != generation)
                        return;
                }

                callback();
            });
        }
    }

    public void Dispose()
    {
        CancellationTokenSource? cts;
        Timer? timer;

        lock (_sync)
        {
            if (_disposed)
                return;

            _disposed = true;
            _isRunning = false;
            cts = _activeCts;
            _activeCts = null;
            timer = _progressTimer;
            _progressTimer = null;
        }

        timer?.Dispose();
        if (cts is not null)
        {
            try
            {
                cts.Cancel();
            }
            catch (ObjectDisposedException)
            {
                // Already disposed by worker.
            }
        }
    }
}

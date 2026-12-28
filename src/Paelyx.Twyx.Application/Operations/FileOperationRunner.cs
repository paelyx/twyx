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
    private bool _progressQueued;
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
        FileOperationProgress? cancellingProgress = null;
        long generation;

        lock (_sync)
        {
            if (_disposed || !_isRunning || _isCancelling)
                return false;

            _isCancelling = true;
            cts = _activeCts;
            generation = _generation;
            if (_activeKind is { } activeKind)
            {
                cancellingProgress = new FileOperationProgress(
                    activeKind,
                    FileOperationPhase.Cancelling,
                    IsIndeterminate: true,
                    CanCancel: false);
                _latestProgress = cancellingProgress;
                _lastPostedProgress = cancellingProgress;
            }
        }

        if (cancellingProgress is not null)
            PostIfCurrent(generation, () => _onProgress(cancellingProgress));

        CancelSafely(cts);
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
                win32Error: FileOperationResult.GetSystemErrorCode(ex));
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

        // Keep _isRunning = true until the UI thread atomically completes this generation right before _onCompleted.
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

                    // If cancel was requested before a prepared-deletion confirmation reached the UI, turn it into Cancelled.
                    if (_isCancelling && (result.PreparedDeletion is not null || result.PreparedBatchDeletion is not null))
                        result = FileOperationResult.Failure(kind, FileOperationErrorCode.Cancelled, cancelled: true);

                    ResetActiveStateLocked();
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
            if (!IsActiveGenerationLocked(generation, requireCts: true) || _isCancelling)
                return;

            _latestProgress = progress;
        }
    }

    private void FlushProgress(long generation)
    {
        lock (_sync)
        {
            if (!IsActiveGenerationLocked(generation, requireCts: true) || _isCancelling || _progressQueued)
                return;

            // Indeterminate progress drives the spinner even when the adapter is blocked.
            if (_latestProgress is null || (!_latestProgress.IsIndeterminate && Equals(_latestProgress, _lastPostedProgress)))
                return;

            _progressQueued = true;
        }

        PostIfCurrent(generation, () =>
        {
            FileOperationProgress? progress;
            lock (_sync)
            {
                _progressQueued = false;
                if (_isCancelling)
                    return;
                _lastPostedProgress = progress = _latestProgress;
            }

            _onProgress(progress);
        });
    }

    private void PostIfCurrent(long generation, Action callback)
    {
        lock (_sync)
        {
            if (!IsActiveGenerationLocked(generation))
                return;

            _post(() =>
            {
                lock (_sync)
                {
                    if (!IsActiveGenerationLocked(generation))
                        return;
                }

                callback();
            });
        }
    }

    private bool IsActiveGenerationLocked(long generation, bool requireCts = false) =>
        !_disposed && _isRunning && _generation == generation && (!requireCts || _activeCts is not null);

    private void ResetActiveStateLocked()
    {
        _isRunning = false;
        _isCancelling = false;
        _activeKind = null;
        _progressQueued = false;
        _latestProgress = null;
        _lastPostedProgress = null;
    }

    private static void CancelSafely(CancellationTokenSource? cts)
    {
        if (cts is null)
            return;

        try
        {
            cts.Cancel();
        }
        catch (ObjectDisposedException)
        {
            // Operation finished concurrently and disposed the token source.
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
        CancelSafely(cts);
    }
}

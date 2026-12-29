using Paelyx.Twyx.Application.Navigation;
using Paelyx.Twyx.Application.Operations;
using Paelyx.Twyx.Terminal.Settings;
using Terminal.Gui.App;

namespace Paelyx.Twyx.Terminal.Operations;

internal sealed class FooterStatusController : IDisposable
{
    private static readonly TimeSpan DefaultDuration = TimeSpan.FromSeconds(3);

    private readonly IApplication _app;
    private readonly NavigationSession _session;
    private readonly MainWindow _window;
    private readonly TerminalSettings _settings;

    private object? _statusTimeout;
    private FileOperationProgress? _latestProgress;
    private (string Text, TimeSpan Duration)? _deferredStatus;
    private bool _isProtected;
    private int _spinnerTick;
    private bool _disposed;

    public FooterStatusController(
        IApplication app,
        NavigationSession session,
        MainWindow window,
        TerminalSettings settings)
    {
        _app = app;
        _session = session;
        _window = window;
        _settings = settings;
        _window.DriveSelectionChanged += OnDriveSelectionChanged;
        _window.FilterStateChanged += OnFilterStateChanged;
    }

    public void SetProgress(FileOperationProgress? progress)
    {
        if (_disposed)
            return;

        var enteringCancelling = progress is { Phase: FileOperationPhase.Cancelling }
            && _latestProgress?.Phase != FileOperationPhase.Cancelling;
        _latestProgress = progress;

        if (_statusTimeout is not null)
        {
            if (!enteringCancelling || _isProtected)
                return;

            ClearTimer();
        }

        DrawProgress();
    }

    public void ShowTransient(string text, bool protect = false, TimeSpan? duration = null)
    {
        if (_disposed)
            return;

        var effectiveDuration = duration ?? DefaultDuration;
        if (_statusTimeout is not null && _isProtected && !protect)
        {
            _deferredStatus = (text, effectiveDuration);
            return;
        }

        ClearTimer();
        _isProtected = protect;
        ShowTimed(text, effectiveDuration);
    }

    public void ClearTimer()
    {
        _isProtected = false;
        _deferredStatus = null;
        if (_statusTimeout is { } timeout)
        {
            _statusTimeout = null;
            _app.RemoveTimeout(timeout);
        }
    }

    private void ShowTimed(string text, TimeSpan duration)
    {
        _window.SetFooterText(text);
        object? timeout = null;
        _statusTimeout = timeout = _app.AddTimeout(duration, () =>
        {
            if (!_disposed && _statusTimeout == timeout)
            {
                _statusTimeout = null;
                _isProtected = false;
                if (_deferredStatus is { } deferred)
                {
                    _deferredStatus = null;
                    ShowTimed(deferred.Text, deferred.Duration);
                }
                else
                {
                    DrawProgress();
                }
            }

            return false;
        });
    }

    private void OnDriveSelectionChanged()
    {
        if (!_disposed && _latestProgress is not null && _statusTimeout is null)
            DrawProgress();
    }

    private void OnFilterStateChanged()
    {
        if (!_disposed && _latestProgress is not null && _statusTimeout is null)
            DrawProgress();
    }

    private void DrawProgress()
    {
        if (_disposed)
            return;

        if (_latestProgress is not { } progress)
        {
            _window.SetFooterText(null);
            return;
        }

        _spinnerTick++;
        var maxWidth = Math.Max(10, _window.Viewport.Width - 6);
        var showCancelHint = _settings.ShowKeyHints && !_session.DriveBar.IsSelecting;
        var formatted = OperationProgressFormatter.FormatProgress(
            progress,
            _settings.KeyBindings,
            maxWidth,
            _spinnerTick,
            showCancelHint,
            _session.Active.IsFilterActive);
        _window.SetFooterText(formatted);
    }

    public void Dispose()
    {
        if (_disposed)
            return;

        _disposed = true;
        _window.DriveSelectionChanged -= OnDriveSelectionChanged;
        _window.FilterStateChanged -= OnFilterStateChanged;
        ClearTimer();
    }
}

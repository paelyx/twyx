using Paelyx.Twyx.Application.Navigation;
using Paelyx.Twyx.Application.Operations;
using Terminal.Gui.App;

namespace Paelyx.Twyx.Terminal;

internal sealed class OperationCoordinator : IDisposable
{
    private readonly IApplication _app;
    private readonly NavigationSession _session;
    private readonly MainWindow _window;
    private readonly TerminalSettings _settings;
    private readonly IFileOperations _operations;
    private readonly IRecycleBin? _recycleBin;
    private readonly Action<Action> _post;
    private readonly FileOperationRunner _runner;
    private readonly Queue<Action> _deferredDialogs = new();
    private readonly Dictionary<long, OperationContext> _contexts = [];

    private Timer? _statusClearTimer;
    private int _spinnerTick;
    private int _modalDepth;
    private bool _exitPending;
    private bool _exitDialogOpen;
    private bool _disposed;

    public OperationCoordinator(
        IApplication app,
        NavigationSession session,
        MainWindow window,
        TerminalSettings settings,
        IFileOperations operations,
        IRecycleBin? recycleBin,
        Action<Action> post)
    {
        _app = app;
        _session = session;
        _window = window;
        _settings = settings;
        _operations = operations;
        _recycleBin = recycleBin;
        _post = post;
        _runner = new FileOperationRunner(post, HandleProgress, HandleCompleted);
    }

    public bool IsOperationRunning => _runner.IsRunning;

    public void HandleCommand(FileCommand command)
    {
        if (_disposed)
            return;

        if (command == FileCommand.CancelOperation)
        {
            if (_runner.IsRunning)
                _runner.RequestCancel();
            return;
        }

        if (_runner.IsRunning)
        {
            ShowTransientStatus("Operation in progress");
            return;
        }

        switch (command)
        {
            case FileCommand.Rename:
                StartRenameFlow();
                break;
            case FileCommand.NewFile:
                StartNewFileFlow();
                break;
            case FileCommand.NewFolder:
                StartNewFolderFlow();
                break;
            case FileCommand.Copy:
                StartTransferFlow(FileOperationKind.Copy);
                break;
            case FileCommand.Move:
                StartTransferFlow(FileOperationKind.Move);
                break;
            case FileCommand.Recycle:
                StartRecycleFlow();
                break;
            case FileCommand.DeletePermanently:
                StartDeletePermanentlyFlow();
                break;
        }
    }

    public void HandleQuitRequest()
    {
        if (_disposed)
            return;

        if (!_runner.IsRunning)
        {
            _app.RequestStop();
            return;
        }

        if (_exitPending || _exitDialogOpen)
            return;

        _exitDialogOpen = true;
        var cancelAndExit = false;
        RunModal(() =>
        {
            cancelAndExit = ConfirmDialog.Show(
                _app,
                "Operation in Progress",
                "A file operation is still running.\nCancel it and exit Twyx?",
                confirmLabel: "Cancel and exit",
                cancelLabel: "Stay",
                defaultToCancel: true);
        });
        _exitDialogOpen = false;

        if (!cancelAndExit)
        {
            FlushDeferredDialogs();
            return;
        }

        _exitPending = true;
        if (_runner.IsRunning)
        {
            _runner.RequestCancel();
        }
        else
        {
            // Operation finished while the exit confirmation dialog was open!
            FlushDeferredDialogs();
            if (!_disposed && _modalDepth == 0 && _deferredDialogs.Count == 0)
                _app.RequestStop();
        }
    }

    public void RunModal(Action showDialog)
    {
        _modalDepth++;
        try
        {
            showDialog();
        }
        finally
        {
            _modalDepth--;
            _window.RequestFullRedraw();
        }

        if (_modalDepth == 0 && !_exitDialogOpen)
            FlushDeferredDialogs();
    }

    private void StartRenameFlow(string? initialText = null, string? initialError = null, RenameContext? retryContext = null)
    {
        RenameContext ctx;
        if (retryContext is not null)
        {
            ctx = retryContext;
        }
        else
        {
            var pane = _session.Active;
            if (!pane.IsReadyForEntryOperation || pane.SelectedEntry is not { } selected)
                return;

            ctx = new RenameContext(
                pane.CaptureAnchor(),
                selected.ParentPath,
                selected.FullPath,
                selected.Entry.Name,
                selected.Entry.IsDirectory);
        }

        string? submitted = null;
        RunModal(() =>
        {
            submitted = RenameDialog.Show(_app, ctx.ParentPath, ctx.OriginalName, ctx.IsDirectory, initialText, initialError);
        });

        if (submitted is null)
            return;

        ClearStatusTimer();
        var updatedCtx = ctx with { AttemptedName = submitted };
        if (_runner.TryStart(
            FileOperationKind.Rename,
            (_, token) => _operations.Rename(ctx.FullPath, submitted, ctx.IsDirectory, token),
            out var operationId))
        {
            _contexts[operationId] = new OperationContext(ctx.Anchor, Rename: updatedCtx);
        }
        else
        {
            ShowTransientStatus("Operation in progress");
        }
    }

    private void StartNewFileFlow(string? initialText = null, string? initialError = null, NewFileContext? retryContext = null)
    {
        NewFileContext ctx;
        if (retryContext is not null)
        {
            ctx = retryContext;
        }
        else
        {
            var pane = _session.Active;
            if (!pane.IsReadyForDirectoryOperation)
                return;

            var targetDir = pane.SelectedEntry?.ParentPath ?? pane.Path;
            ctx = new NewFileContext(pane.CaptureAnchor(), targetDir);
        }

        string? submitted = null;
        RunModal(() =>
        {
            submitted = NewFileDialog.Show(_app, ctx.TargetDirectory, initialText, initialError);
        });

        if (submitted is null)
            return;

        ClearStatusTimer();
        var updatedCtx = ctx with { AttemptedName = submitted };
        if (_runner.TryStart(
            FileOperationKind.CreateFile,
            (_, token) => _operations.CreateEmptyFile(ctx.TargetDirectory, submitted, token),
            out var operationId))
        {
            _contexts[operationId] = new OperationContext(ctx.Anchor, NewFile: updatedCtx);
        }
        else
        {
            ShowTransientStatus("Operation in progress");
        }
    }

    private void StartNewFolderFlow(string? initialText = null, string? initialError = null, NewFolderContext? retryContext = null)
    {
        NewFolderContext ctx;
        if (retryContext is not null)
        {
            ctx = retryContext;
        }
        else
        {
            var pane = _session.Active;
            if (!pane.IsReadyForDirectoryOperation)
                return;

            var targetDir = pane.SelectedEntry?.ParentPath ?? pane.Path;
            ctx = new NewFolderContext(pane.CaptureAnchor(), targetDir);
        }

        string? submitted = null;
        RunModal(() =>
        {
            submitted = NewFolderDialog.Show(_app, ctx.TargetDirectory, initialText, initialError);
        });

        if (submitted is null)
            return;

        ClearStatusTimer();
        var updatedCtx = ctx with { AttemptedName = submitted };
        if (_runner.TryStart(
            FileOperationKind.CreateDirectory,
            (_, token) => _operations.CreateDirectory(ctx.TargetDirectory, submitted, token),
            out var operationId))
        {
            _contexts[operationId] = new OperationContext(ctx.Anchor, NewFolder: updatedCtx);
        }
        else
        {
            ShowTransientStatus("Operation in progress");
        }
    }

    private void StartTransferFlow(FileOperationKind kind)
    {
        var active = _session.Active;
        var inactive = _session.Inactive;
        if (!active.IsReadyForEntryOperation || !inactive.IsReadyForDirectoryOperation)
            return;

        if (active.SelectedEntry is not { } selected)
            return;

        var fixedBaseDir = inactive.Path;
        var anchor = active.CaptureAnchor();
        var title = kind == FileOperationKind.Copy ? "Copy" : "Move";

        string? resolvedDestination = null;
        RunModal(() =>
        {
            resolvedDestination = DestinationDialog.Show(
                _app,
                title,
                title,
                selected.FullPath,
                fixedBaseDir,
                _operations.ProbePath,
                _post);
        });

        if (resolvedDestination is null)
            return;

        ClearStatusTimer();
        var initialProgress = new FileOperationProgress(
            kind,
            kind == FileOperationKind.Copy ? FileOperationPhase.Scanning : FileOperationPhase.Moving,
            IsIndeterminate: true,
            CanCancel: true);

        if (_runner.TryStart(
            kind,
            (report, token) => kind == FileOperationKind.Copy
                ? _operations.Copy(selected.FullPath, resolvedDestination, report, token)
                : _operations.Move(selected.FullPath, resolvedDestination, report, token),
            out var operationId,
            initialProgress))
        {
            _contexts[operationId] = new OperationContext(anchor);
        }
        else
        {
            ShowTransientStatus("Operation in progress");
        }
    }

    private void StartRecycleFlow()
    {
        if (_recycleBin is null)
            return;

        var active = _session.Active;
        if (!active.IsReadyForEntryOperation || active.SelectedEntry is not { } selected)
            return;

        var anchor = active.CaptureAnchor();
        var message = selected.Entry.IsDirectory
            ? $"Move this folder and all its contents to Recycle Bin?\n\n{selected.FullPath}"
            : $"Move to Recycle Bin?\n\n{selected.FullPath}";

        var confirmed = false;
        RunModal(() =>
        {
            confirmed = ConfirmDialog.Show(
                _app,
                "Move to Recycle Bin?",
                message,
                confirmLabel: "Move to Recycle Bin",
                cancelLabel: "Cancel",
                defaultToCancel: true);
        });

        if (!confirmed)
            return;

        ClearStatusTimer();
        var initialProgress = new FileOperationProgress(
            FileOperationKind.Recycle,
            FileOperationPhase.Recycling,
            selected.Entry.Name,
            IsIndeterminate: true,
            CanCancel: false);

        if (_runner.TryStart(
            FileOperationKind.Recycle,
            (_, token) => _recycleBin.Recycle(selected.FullPath, token),
            out var operationId,
            initialProgress))
        {
            _contexts[operationId] = new OperationContext(anchor);
        }
        else
        {
            ShowTransientStatus("Operation in progress");
        }
    }

    private void StartDeletePermanentlyFlow()
    {
        var active = _session.Active;
        if (!active.IsReadyForEntryOperation || active.SelectedEntry is not { } selected)
            return;

        var anchor = active.CaptureAnchor();
        var message = selected.Entry.IsDirectory
            ? $"Delete this folder and all its contents permanently? This cannot be undone.\n\n{selected.FullPath}"
            : $"Delete permanently? This cannot be undone.\n\n{selected.FullPath}";

        var confirmed = false;
        RunModal(() =>
        {
            confirmed = ConfirmDialog.Show(
                _app,
                "Delete permanently?",
                message,
                confirmLabel: "Delete permanently",
                cancelLabel: "Cancel",
                defaultToCancel: true);
        });

        if (!confirmed)
            return;

        ClearStatusTimer();
        var initialProgress = new FileOperationProgress(
            FileOperationKind.DeletePermanently,
            FileOperationPhase.Scanning,
            IsIndeterminate: true,
            CanCancel: true);

        if (_runner.TryStart(
            FileOperationKind.DeletePermanently,
            (report, token) => _operations.DeletePermanently(selected.FullPath, report, token),
            out var operationId,
            initialProgress))
        {
            _contexts[operationId] = new OperationContext(anchor);
        }
        else
        {
            ShowTransientStatus("Operation in progress");
        }
    }

    private void HandleProgress(FileOperationProgress? progress)
    {
        if (_disposed)
            return;

        if (progress is null)
        {
            _window.SetFooterText(null);
            return;
        }

        ClearStatusTimer();
        _spinnerTick++;
        var maxWidth = Math.Max(10, _window.Viewport.Width - 6);
        var formatted = OperationProgressFormatter.FormatProgress(progress, _settings.KeyBindings, maxWidth, _spinnerTick);
        _window.SetFooterText(formatted);
    }

    private void HandleCompleted(long operationId, FileOperationResult result)
    {
        if (_disposed)
            return;

        _contexts.Remove(operationId, out var ctx);

        if (result.RefreshPlan is { } plan)
        {
            var enrichedPlan = ctx?.Anchor is not null && plan.OriginAnchor is null
                ? plan with { OriginAnchor = ctx.Anchor }
                : plan;
            _ = _session.RefreshAfterOperationAsync(enrichedPlan);
        }

        if (result.Succeeded || (result.Cancelled && result.ErrorCode == FileOperationErrorCode.Cancelled &&
                                 result.DeletedCount == 0 && result.RemainingPaths is null && result.CleanupFailedPath is null))
        {
            ShowTransientStatus(OperationProgressFormatter.FormatSuccessStatus(result));
            if (_exitPending)
                _app.RequestStop();
            return;
        }

        // Inline retry on NameAlreadyExists for Rename / CreateFile
        if (!_exitPending && result.ErrorCode == FileOperationErrorCode.NameAlreadyExists)
        {
            if (result.Kind == FileOperationKind.Rename && ctx?.Rename is { } renameCtx)
            {
                EnqueueOrShowDialog(() => StartRenameFlow(renameCtx.AttemptedName, "Name already exists", renameCtx));
                return;
            }

            if (result.Kind == FileOperationKind.CreateFile && ctx?.NewFile is { } newFileCtx)
            {
                EnqueueOrShowDialog(() => StartNewFileFlow(newFileCtx.AttemptedName, "Name already exists", newFileCtx));
                return;
            }

            if (result.Kind == FileOperationKind.CreateDirectory && ctx?.NewFolder is { } newFolderCtx)
            {
                EnqueueOrShowDialog(() => StartNewFolderFlow(newFolderCtx.AttemptedName, "Name already exists", newFolderCtx));
                return;
            }
        }

        var (title, body) = OperationProgressFormatter.FormatErrorDialog(result);
        EnqueueOrShowDialog(() =>
        {
            RunModal(() => MessageDialog.Show(_app, title, body));
            if (_exitPending && !_disposed)
                _app.RequestStop();
        });
    }

    private void EnqueueOrShowDialog(Action action)
    {
        if (_modalDepth > 0 || _exitDialogOpen)
        {
            _deferredDialogs.Enqueue(action);
            return;
        }

        action();
    }

    private void FlushDeferredDialogs()
    {
        while (_modalDepth == 0 && !_exitDialogOpen && _deferredDialogs.Count > 0)
        {
            var next = _deferredDialogs.Dequeue();
            next();
        }
    }

    private void ShowTransientStatus(string text)
    {
        ClearStatusTimer();
        _window.SetFooterText(text);
        _statusClearTimer = new Timer(_ =>
        {
            _post(() =>
            {
                if (_disposed || _runner.IsRunning)
                    return;

                ClearStatusTimer();
                _window.SetFooterText(null);
            });
        }, null, TimeSpan.FromSeconds(3), System.Threading.Timeout.InfiniteTimeSpan);
    }

    private void ClearStatusTimer()
    {
        var timer = _statusClearTimer;
        _statusClearTimer = null;
        timer?.Dispose();
    }

    public void Dispose()
    {
        _disposed = true;
        ClearStatusTimer();
        _runner.Dispose();
    }

    private sealed record OperationContext(
        PaneSelectionAnchor Anchor,
        RenameContext? Rename = null,
        NewFileContext? NewFile = null,
        NewFolderContext? NewFolder = null);

    private sealed record RenameContext(
        PaneSelectionAnchor Anchor,
        string ParentPath,
        string FullPath,
        string OriginalName,
        bool IsDirectory,
        string? AttemptedName = null);

    private sealed record NewFileContext(
        PaneSelectionAnchor Anchor,
        string TargetDirectory,
        string? AttemptedName = null);

    private sealed record NewFolderContext(
        PaneSelectionAnchor Anchor,
        string TargetDirectory,
        string? AttemptedName = null);
}

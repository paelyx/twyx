using Paelyx.Twyx.Application.Navigation;
using Paelyx.Twyx.Application.Navigation.Refresh;
using Paelyx.Twyx.Application.Operations;
using Paelyx.Twyx.Application.Operations.Batch;
using Paelyx.Twyx.Terminal.Dialogs;
using Paelyx.Twyx.Terminal.Input;
using Paelyx.Twyx.Terminal.Settings;
using Terminal.Gui.App;

namespace Paelyx.Twyx.Terminal.Operations;

internal sealed class OperationCoordinator : IDisposable
{
    private readonly IApplication _app;
    private readonly NavigationSession _session;
    private readonly MainWindow _window;
    private readonly TerminalSettings _settings;
    private readonly IFileOperations _operations;
    private readonly IRecycleBin? _recycleBin;
    private readonly IReadOnlySet<FileCommand> _availableCommands;
    private readonly Action<Action> _post;
    private readonly FileOperationRunner _runner;
    private readonly ModalDialogHost _modals;
    private readonly Dictionary<long, OperationContext> _contexts = [];

    private object? _statusTimeout;
    private FileOperationProgress? _latestProgress;
    private int _spinnerTick;
    private bool _exitPending;
    private bool _exitDialogOpen;
    private bool _stopRequested;
    private bool _disposed;

    public OperationCoordinator(
        IApplication app,
        NavigationSession session,
        MainWindow window,
        TerminalSettings settings,
        IFileOperations operations,
        IRecycleBin? recycleBin,
        Action<Action> post,
        IReadOnlySet<FileCommand>? availableCommands = null)
    {
        _app = app;
        _session = session;
        _window = window;
        _settings = settings;
        _operations = operations;
        _recycleBin = recycleBin;
        _availableCommands = availableCommands ?? new HashSet<FileCommand>();
        _post = post;
        _modals = new ModalDialogHost(window.RequestFullRedraw);
        _runner = new FileOperationRunner(post, HandleProgress, HandleCompleted);
        _window.DriveSelectionChanged += OnDriveSelectionChanged;
    }

    public bool IsOperationRunning => _runner.IsRunning;

    public void HandleCommand(FileCommand command)
    {
        if (_disposed || _exitPending)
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
                StartCreateItemFlow(FileOperationKind.CreateFile);
                break;
            case FileCommand.NewFolder:
                StartCreateItemFlow(FileOperationKind.CreateDirectory);
                break;
            case FileCommand.Copy:
                StartTransferFlow(FileOperationKind.Copy);
                break;
            case FileCommand.Move:
                StartTransferFlow(FileOperationKind.Move);
                break;
            case FileCommand.Recycle:
                StartDeletion(FileOperationKind.Recycle);
                break;
            case FileCommand.DeletePermanently:
                StartDeletion(FileOperationKind.DeletePermanently);
                break;
        }
    }

    public void HandleQuitRequest()
    {
        if (_disposed || _exitPending || _exitDialogOpen)
            return;

        if (!_runner.IsRunning)
        {
            _exitPending = true;
            TryFinishExit();
            return;
        }

        _exitDialogOpen = true;
        var cancelAndExit = false;
        _modals.Run(() =>
        {
            cancelAndExit = ConfirmDialog.Show(
                _app,
                "Operation in Progress",
                "A file operation is still running.\nCancel it and exit Twyx?",
                confirmLabel: "Cancel and exit",
                _settings,
                cancelLabel: "Stay",
                defaultToCancel: true,
                availableCommands: _availableCommands);
        }, suppressFlush: true);
        _exitDialogOpen = false;

        _exitPending = cancelAndExit;
        if (_exitPending)
            _runner.RequestCancel();

        _modals.FlushDeferred();
        TryFinishExit();
    }

    private void TryFinishExit()
    {
        if (!_exitPending || _disposed || _stopRequested || _runner.IsRunning || !_modals.IsIdle)
            return;

        _stopRequested = true;
        _app.RequestStop();
    }

    public void RunModal(Action showDialog)
    {
        if (_disposed || _exitPending)
            return;

        _modals.Run(showDialog);
        TryFinishExit();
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
        _modals.Run(() =>
            submitted = RenameDialog.Show(_app, ctx.ParentPath, ctx.OriginalName, ctx.IsDirectory, _settings, initialText, initialError, _availableCommands));

        if (submitted is null)
            return;

        var updatedCtx = ctx with { AttemptedName = submitted };
        TryStartOperation(
            FileOperationKind.Rename,
            (_, token) => _operations.Rename(ctx.FullPath, submitted, ctx.IsDirectory, token),
            new OperationContext(ctx.Anchor, Rename: updatedCtx));
    }

    private void StartCreateItemFlow(
        FileOperationKind kind,
        string? initialText = null,
        string? initialError = null,
        CreateItemContext? retryContext = null)
    {
        CreateItemContext ctx;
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
            ctx = new CreateItemContext(pane.CaptureAnchor(), targetDir, kind);
        }

        string? submitted = null;
        _modals.Run(() =>
        {
            submitted = kind == FileOperationKind.CreateFile
                ? NewFileDialog.Show(_app, ctx.TargetDirectory, _settings, initialText, initialError, _availableCommands)
                : NewFolderDialog.Show(_app, ctx.TargetDirectory, _settings, initialText, initialError, _availableCommands);
        });

        if (submitted is null)
            return;

        var updatedCtx = ctx with { AttemptedName = submitted };
        Func<Action<FileOperationProgress>, CancellationToken, FileOperationResult> work = kind == FileOperationKind.CreateFile
            ? (_, token) => _operations.CreateEmptyFile(ctx.TargetDirectory, submitted, token)
            : (_, token) => _operations.CreateDirectory(ctx.TargetDirectory, submitted, token);

        TryStartOperation(kind, work, new OperationContext(ctx.Anchor, CreateItem: updatedCtx));
    }

    private void StartTransferFlow(FileOperationKind kind)
    {
        if (_session.Active.HasMarks)
        {
            StartBatchTransferFlow(kind);
            return;
        }

        if (!FileOperationWorkflow.TryPlanSingleTransfer(_session, out var plan))
            return;

        var title = kind == FileOperationKind.Copy ? "Copy" : "Move";

        string? resolvedDestination = null;
        _modals.Run(() =>
        {
            resolvedDestination = DestinationDialog.Show(
                _app,
                title,
                title,
                plan.SourcePath,
                plan.BaseDestinationDirectory,
                _operations.ProbePath,
                _post,
                _settings,
                _availableCommands);
        });

        if (resolvedDestination is null)
            return;

        var initialProgress = new FileOperationProgress(
            kind,
            kind == FileOperationKind.Copy ? FileOperationPhase.Scanning : FileOperationPhase.Moving,
            IsIndeterminate: true,
            CanCancel: true);

        TryStartOperation(
            kind,
            (report, token) => FileOperationWorkflow.ExecuteTransfer(_operations, kind, plan.SourcePath, resolvedDestination, report, token),
            new OperationContext(plan.Anchor),
            initialProgress);
    }

    private void StartBatchTransferFlow(FileOperationKind kind)
    {
        if (!BatchOperationPlanner.TryCreateTransferSnapshot(_session, kind, out var snapshot))
            return;

        BatchTransferPlan? confirmedPlan = null;
        _modals.Run(() =>
        {
            confirmedPlan = BatchTransferDialog.Show(
                _app,
                ids => _session.ReconcileInvalidatedMarks(snapshot, ids),
                snapshot,
                _operations,
                _post,
                _settings,
                _availableCommands);
        });

        if (confirmedPlan is null)
            return;

        var initialProgress = new FileOperationProgress(
            kind,
            FileOperationPhase.Scanning,
            confirmedPlan.Targets[0].Target.RootMark.Name,
            IsIndeterminate: true,
            CanCancel: true,
            BatchCurrentTarget: 1,
            BatchTotalTargets: confirmedPlan.Targets.Count);

        TryStartOperation(
            kind,
            (report, token) => BatchOperationExecutor.ExecuteTransfer(confirmedPlan, _operations, report, token),
            new OperationContext(snapshot.Anchor),
            initialProgress);
    }

    private void StartDeletion(FileOperationKind kind)
    {
        if (_session.Active.HasMarks)
        {
            StartBatchDeletion(kind);
            return;
        }

        if (!FileOperationWorkflow.TryPlanSingleDeletion(_session, kind, _recycleBin is not null, out var plan))
            return;

        ClearStatusTimer();
        if (_runner.TryStart(
                kind,
                (_, token) => FileOperationWorkflow.PrepareDeletion(_operations, plan, token),
                out var id,
                new FileOperationProgress(kind, FileOperationPhase.Scanning, IsIndeterminate: true, CanCancel: true)))
        {
            _contexts[id] = new OperationContext(plan.Anchor);
        }
    }

    private void StartBatchDeletion(FileOperationKind kind)
    {
        if (!BatchOperationPlanner.TryCreateDeletionSnapshot(_session, kind, _recycleBin is not null, out var snapshot))
            return;

        ClearStatusTimer();
        if (_runner.TryStart(
                kind,
                (report, token) => BatchDeletionPreparer.Prepare(snapshot, _operations, report, token),
                out var id,
                new FileOperationProgress(
                    kind,
                    FileOperationPhase.Scanning,
                    snapshot.EffectiveTargets[0].RootMark.Name,
                    IsIndeterminate: true,
                    CanCancel: true,
                    BatchCurrentTarget: 1,
                    BatchTotalTargets: snapshot.EffectiveTargetCount)))
        {
            _contexts[id] = new OperationContext(snapshot.Anchor);
        }
    }

    private void ConfirmBatchDeletion(BatchDeletionPlan plan, OperationContext context)
    {
        if (_disposed || _exitPending)
            return;

        var confirmed = false;
        _modals.Run(() => confirmed = BatchDeleteDialog.Show(_app, plan, _settings, _availableCommands));
        if (!confirmed)
            return;

        var kind = plan.Snapshot.Kind;
        var isRecycle = kind == FileOperationKind.Recycle;
        var initial = new FileOperationProgress(
            kind,
            isRecycle ? FileOperationPhase.Recycling : FileOperationPhase.Scanning,
            plan.Targets[0].Target.RootMark.Name,
            IsIndeterminate: true,
            CanCancel: !isRecycle || plan.Targets.Count > 1,
            BatchCurrentTarget: 1,
            BatchTotalTargets: plan.Targets.Count);

        if (_runner.TryStart(
                kind,
                (report, token) => BatchOperationExecutor.ExecuteDeletion(plan, _operations, _recycleBin, report, token),
                out var id,
                initial))
        {
            _contexts[id] = context;
        }
    }

    private void ConfirmDeletion(FileOperationKind kind, DeletionTarget target, OperationContext context)
    {
        if (_disposed || _exitPending)
            return;

        var recycle = kind == FileOperationKind.Recycle;
        var label = recycle ? "Move to Recycle Bin" : "Delete permanently";
        var message = target.IsDirectory
            ? recycle ? "Move this folder and all its contents to Recycle Bin?" : "Delete this folder and all its contents permanently?"
            : label + "?";
        if (!recycle)
            message += " This cannot be undone.";

        var confirmed = false;
        _modals.Run(() => confirmed = ConfirmDialog.Show(
            _app,
            label + "?",
            $"{message}\n\n{(target.IsDirectory ? "Folder" : "File")}: {Path.GetFileName(target.Path)}\n\n{target.Path}",
            confirmLabel: label,
            _settings,
            cancelLabel: "Cancel",
            defaultToCancel: true,
            availableCommands: _availableCommands));
        if (!confirmed)
            return;

        var initial = new FileOperationProgress(
            kind,
            recycle ? FileOperationPhase.Recycling : FileOperationPhase.Scanning,
            Path.GetFileName(target.Path),
            IsIndeterminate: true,
            CanCancel: !recycle);

        if (_runner.TryStart(
                kind,
                (report, token) => FileOperationWorkflow.ExecuteDeletion(_operations, _recycleBin, kind, target, report, token),
                out var id,
                initial))
        {
            _contexts[id] = context;
        }
    }

    private void TryStartOperation(
        FileOperationKind kind,
        Func<Action<FileOperationProgress>, CancellationToken, FileOperationResult> work,
        OperationContext context,
        FileOperationProgress? initialProgress = null)
    {
        ClearStatusTimer();
        if (_runner.TryStart(kind, work, out var operationId, initialProgress))
            _contexts[operationId] = context;
        else
            ShowTransientStatus("Operation in progress");
    }

    private void HandleProgress(FileOperationProgress? progress)
    {
        if (_disposed)
            return;

        _latestProgress = progress;
        ClearStatusTimer();
        DrawProgress();
    }

    private void OnDriveSelectionChanged()
    {
        if (_latestProgress is not null && _statusTimeout is null)
            DrawProgress();
    }

    private void DrawProgress()
    {
        if (_latestProgress is not { } progress)
        {
            _window.SetFooterText(null);
            return;
        }

        _spinnerTick++;
        var maxWidth = Math.Max(10, _window.Viewport.Width - 6);
        var showCancelHint = _settings.ShowKeyHints && !_session.DriveBar.IsSelecting;
        var formatted = OperationProgressFormatter.FormatProgress(progress, _settings.KeyBindings, maxWidth, _spinnerTick, showCancelHint);
        _window.SetFooterText(formatted);
    }

    private void HandleCompleted(long operationId, FileOperationResult result)
    {
        if (_disposed)
            return;

        _contexts.Remove(operationId, out var ctx);

        if (result.PreparedDeletion is { } target)
        {
            if (!_exitPending && ctx is not null)
                _modals.EnqueueOrRun(() => ConfirmDeletion(result.Kind, target, ctx));
            TryFinishExit();
            return;
        }

        if (result.PreparedBatchDeletion is { } batchPlan)
        {
            if (!_exitPending && ctx is not null)
                _modals.EnqueueOrRun(() => ConfirmBatchDeletion(batchPlan, ctx));
            TryFinishExit();
            return;
        }

        if (result.BatchResult is { } batchResult)
        {
            _session.ApplyBatchMarkReconciliation(batchResult);
            if (FileOperationWorkflow.BuildRefreshPlan(result, ctx?.Anchor) is { } batchRefreshPlan)
                _ = _session.RefreshAfterOperationAsync(batchRefreshPlan);

            if (batchResult.AllSucceeded || batchResult.IsCleanCancellation)
            {
                ShowTransientStatus(OperationMessageFormatter.FormatBatchSuccessStatus(batchResult));
                TryFinishExit();
                return;
            }

            var (batchTitle, batchBody, detailLines) = OperationMessageFormatter.FormatBatchReport(batchResult);
            _modals.EnqueueOrRun(() =>
            {
                _modals.Run(() => MessageDialog.Show(_app, batchTitle, batchBody, _settings, _availableCommands, detailLines));
                TryFinishExit();
            });
            return;
        }

        if (FileOperationWorkflow.BuildRefreshPlan(result, ctx?.Anchor) is { } enrichedPlan)
            _ = _session.RefreshAfterOperationAsync(enrichedPlan);

        if (FileOperationWorkflow.IsCleanSuccessOrCancellation(result))
        {
            ShowTransientStatus(OperationMessageFormatter.FormatSuccessStatus(result));
            TryFinishExit();
            return;
        }

        if (result.ErrorCode == FileOperationErrorCode.NameAlreadyExists && TryEnqueueInlineRetry(result.Kind, ctx))
        {
            TryFinishExit();
            return;
        }

        var (title, body) = OperationMessageFormatter.FormatErrorDialog(result);
        _modals.EnqueueOrRun(() =>
        {
            _modals.Run(() => MessageDialog.Show(_app, title, body, _settings, _availableCommands, result.RemainingPaths));
            TryFinishExit();
        });
    }

    private bool TryEnqueueInlineRetry(FileOperationKind kind, OperationContext? ctx)
    {
        if (kind == FileOperationKind.Rename && ctx?.Rename is { } renameCtx)
        {
            EnqueueRetry(() => StartRenameFlow(renameCtx.AttemptedName, "Name already exists", renameCtx));
            return true;
        }

        if (kind is FileOperationKind.CreateFile or FileOperationKind.CreateDirectory &&
            ctx?.CreateItem is { } createCtx)
        {
            EnqueueRetry(() => StartCreateItemFlow(createCtx.Kind, createCtx.AttemptedName, "Name already exists", createCtx));
            return true;
        }

        return false;
    }

    private void EnqueueRetry(Action retry) => _modals.EnqueueOrRun(() =>
    {
        if (!_disposed && !_exitPending)
            retry();
    });

    private void ShowTransientStatus(string text)
    {
        ClearStatusTimer();
        _window.SetFooterText(text);
        object? timeout = null;
        _statusTimeout = timeout = _app.AddTimeout(TimeSpan.FromSeconds(3), () =>
        {
            if (!_disposed && _statusTimeout == timeout)
            {
                _statusTimeout = null;
                DrawProgress();
            }
            return false;
        });
    }

    private void ClearStatusTimer()
    {
        if (_statusTimeout is { } timeout)
        {
            _statusTimeout = null;
            _app.RemoveTimeout(timeout);
        }
    }

    public void Dispose()
    {
        _disposed = true;
        _window.DriveSelectionChanged -= OnDriveSelectionChanged;
        ClearStatusTimer();
        _runner.Dispose();
    }

    private sealed record OperationContext(
        PaneSelectionAnchor Anchor,
        RenameContext? Rename = null,
        CreateItemContext? CreateItem = null);

    private sealed record RenameContext(
        PaneSelectionAnchor Anchor,
        string ParentPath,
        string FullPath,
        string OriginalName,
        bool IsDirectory,
        string? AttemptedName = null);

    private sealed record CreateItemContext(
        PaneSelectionAnchor Anchor,
        string TargetDirectory,
        FileOperationKind Kind,
        string? AttemptedName = null);
}

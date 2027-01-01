using Paelyx.Twyx.Application.Navigation;
using Paelyx.Twyx.Application.Navigation.Loading;
using Paelyx.Twyx.Application.Operations;
using Paelyx.Twyx.Application.Operations.Batch;
using Paelyx.Twyx.Application.Operations.Clipboard;
using Paelyx.Twyx.Terminal.Dialogs;
using Paelyx.Twyx.Terminal.Input;
using Paelyx.Twyx.Terminal.Settings;
using Terminal.Gui.App;

namespace Paelyx.Twyx.Terminal.Operations;

internal sealed class ClipboardController(
    NavigationSession session,
    ClipboardDispatcher dispatcher,
    ClipboardTransfers transfers,
    IApplication app,
    TerminalSettings settings,
    IReadOnlySet<FileCommand> commands,
    ModalDialogHost modals,
    FooterStatusController footer,
    Action<PastePreview> start,
    Func<bool> isExiting,
    Action onPublicationCompleted) : IDisposable
{
    private CancellationTokenSource? _preparing;
    private object? _scanDelay;
    private int _pendingPublications;
    private bool _disposed;

    public bool IsPreparing => _preparing is not null;
    public bool IsPublishing => _pendingPublications > 0;

    public void Dispose()
    {
        _disposed = true;
        Cancel();
    }

    public void Cancel()
    {
        if (_preparing is null)
            return;
        _preparing.Cancel();
        _preparing.Dispose();
        _preparing = null;
        if (_scanDelay is not null)
        {
            app.RemoveTimeout(_scanDelay);
            _scanDelay = null;
        }
        else
            footer.SetProgress(null);
    }

    public void Copy(FileOperationKind kind)
    {
        var selection = FileOperationWorkflow.PlanClipboard(session, kind);
        if (selection is null)
            return;

        if (!selection.HasHiddenMarks)
        {
            Publish(selection.Prepare);
            return;
        }

        var token = BeginPreparation();
        dispatcher.Enqueue<BatchOperationSnapshot?>(lifetime =>
        {
            using var linked = CancellationTokenSource.CreateLinkedTokenSource(lifetime, token);
            return selection.Prepare(linked.Token);
        }, snapshot => CompletePreparation(() =>
        {
            if (snapshot is null)
                ShowError(FileClipboardStatus.Unavailable);
            else if (ReferenceEquals(snapshot.SourcePane, session.Active) && Review(snapshot, null))
                Publish(_ => snapshot);
        }, token), null);
    }

    private void Publish(Func<CancellationToken, BatchOperationSnapshot> prepare)
    {
        var version = transfers.ClipboardVersion;
        _pendingPublications++;
        var queued = dispatcher.Enqueue(token =>
        {
            var snapshot = prepare(token);
            token.ThrowIfCancellationRequested();
            return transfers.Publish(snapshot, version, token, dispatcher.RunClipboard);
        }, result => modals.EnqueueOrRun(() =>
        {
            _pendingPublications--;
            if (_disposed)
                return;
            if (result.Snapshot is { } data)
            {
                if (!isExiting())
                {
                    var verb = data.Kind == FileOperationKind.Copy ? "copy" : "move";
                    var count = data.Paths.Count;
                    footer.ShowTransient($"{count} {(count == 1 ? "item" : "items")} ready to {verb}");
                }
            }
            else if (isExiting())
            {
                var message = $"{ErrorMessage(result.Status)}\nThe clipboard may still contain the previous content.";
                modals.Run(() => MessageDialog.Show(app, "Clipboard warning", message, settings, commands));
            }
            else
            {
                ShowError(result.Status);
            }

            onPublicationCompleted();
        }), new FileClipboardResult(FileClipboardStatus.Unavailable), result => result.Snapshot);
        if (!queued)
            _pendingPublications--;
    }

    public void Paste()
    {
        if (PasteDestination.Capture(session) is not { } destination)
            return;

        var expectedVersion = transfers.ClipboardVersion;
        var token = BeginPreparation();
        dispatcher.EnqueuePaste<(FileClipboardStatus? Status, PastePreview? Preview)>(async (expected, lifetime) =>
        {
            using var linked = CancellationTokenSource.CreateLinkedTokenSource(lifetime, token);
            return await transfers.PrepareAsync(destination, linked.Token, expected,
                expected is null ? expectedVersion : null, dispatcher.RunClipboard).ConfigureAwait(false);
        }, result => CompletePreparation(() =>
        {
            if (result.Status is not { } status || !destination.IsCurrent(session) || session.DriveBar.IsSelecting)
                return;
            if (result.Preview is not { } preview)
            {
                ShowError(status);
                return;
            }
            preview.ReconcileInvalidatedMarks(session);
            if (Review(preview.Batch, preview.Validation) && destination.IsCurrent(session))
                start(preview);
        }, token), failure: (FileClipboardStatus.Unavailable, null), skipped: default);
    }

    private CancellationToken BeginPreparation()
    {
        _preparing = new CancellationTokenSource();
        var token = _preparing.Token;
        _scanDelay = app.AddTimeout(TimeSpan.FromMilliseconds(200), () =>
        {
            if (!token.IsCancellationRequested)
            {
                _scanDelay = null;
                footer.ClearTimer();
                footer.SetProgress(new FileOperationProgress(FileOperationKind.Copy, FileOperationPhase.Scanning,
                    IsIndeterminate: true));
            }
            return false;
        });
        return token;
    }

    private void CompletePreparation(Action completed, CancellationToken token) =>
        modals.EnqueueOrRun(() =>
        {
            if (token.IsCancellationRequested)
                return;
            Cancel();
            completed();
        });

    private bool Review(BatchOperationSnapshot snapshot, BatchTransferValidationResult? validation)
    {
        var confirmed = false;
        modals.Run(() => confirmed = BatchReviewDialog.ShowClipboard(app, snapshot, validation, settings, commands));
        return confirmed;
    }

    public FileOperationResult Execute(PastePreview preview, Action<FileOperationProgress> report, CancellationToken token)
    {
        var (result, failed) = transfers.Execute(preview, report, token);
        UpdateFailed = failed;
        return result;
    }

    public bool UpdateFailed { get; private set; }

    public bool IsRestoring { get; private set; }

    public void ShowUpdateFailure(BatchExecutionResult batch, bool exiting, Action onRestoreCompleted)
    {
        const string warning = "Could not update the clipboard. Review it before pasting elsewhere.";
        if (batch.AllSucceeded)
        {
            if (exiting)
                modals.Run(() => MessageDialog.Show(app, "Clipboard warning", warning, settings, commands));
            else
                footer.ShowTransient(warning, protect: true);
            return;
        }

        var canRestore = transfers.CanRestoreCut;
        var message = canRestore
            ? "Could not update the clipboard.\nChoose Restore cut to put only the remaining items back."
            : warning;
        var restore = false;
        modals.Run(() => restore = MessageDialog.ShowBatch(app, batch, settings, commands, message, canRestore));
        if (!restore)
        {
            transfers.DismissRestore();
            return;
        }

        IsRestoring = true;
        dispatcher.Enqueue(token => transfers.RestoreCut(token, dispatcher.RunClipboard), result => modals.EnqueueOrRun(() =>
        {
            IsRestoring = false;
            if (_disposed)
                return;
            if (result.Status == FileClipboardStatus.Success)
                footer.ShowTransient("Remaining items ready to move");
            else
                modals.Run(() => MessageDialog.Show(app, "Could not restore cut", ErrorMessage(result.Status),
                    settings, commands));
            onRestoreCompleted();
        }), new FileClipboardResult(FileClipboardStatus.Unavailable), result => result.Snapshot);
    }

    private void ShowError(FileClipboardStatus status)
    {
        if (status == FileClipboardStatus.NoFiles)
            return;
        footer.ShowTransient(ErrorMessage(status), protect: true);
    }

    private static string ErrorMessage(FileClipboardStatus status) => status switch
    {
        FileClipboardStatus.Changed => "Clipboard changed. Select the files and try again.",
        FileClipboardStatus.Busy => "Clipboard is busy. Try again.",
        FileClipboardStatus.SourceUnavailable => "Cannot verify the selected files. Refresh and try again.",
        FileClipboardStatus.InvalidData => "Invalid clipboard file list.",
        _ => "Clipboard is unavailable."
    };
}

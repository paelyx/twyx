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
    Action<PastePreview> start) : IDisposable
{
    private CancellationTokenSource? _preparing;
    private object? _scanDelay;
    private bool _disposed;

    public bool IsPreparing => _preparing is not null;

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

        Prepare<BatchOperationSnapshot?>(selection.Prepare, snapshot =>
        {
            if (snapshot is null)
                ShowError(FileClipboardStatus.Unavailable);
            else if (ReferenceEquals(snapshot.SourcePane, session.Active) && Review(snapshot, null))
                Publish(_ => snapshot);
        }, null);
    }

    private void Publish(Func<CancellationToken, BatchOperationSnapshot> prepare)
    {
        var version = transfers.ClipboardVersion;
        dispatcher.Enqueue(token =>
        {
            var snapshot = prepare(token);
            token.ThrowIfCancellationRequested();
            return transfers.Publish(snapshot, version, token);
        }, result =>
        {
            if (_disposed)
                return;
            if (result.Snapshot is not { } data)
            {
                ShowError(result.Status);
                return;
            }

            var verb = data.Kind == FileOperationKind.Copy ? "copy" : "move";
            var count = data.Paths.Count;
            footer.ShowTransient($"{count} {(count == 1 ? "item" : "items")} ready to {verb}");
        }, new FileClipboardResult(FileClipboardStatus.Unavailable), result => result.Status == FileClipboardStatus.Success);
    }

    public void Paste()
    {
        if (PasteDestination.Capture(session) is not { } destination)
            return;

        Prepare(token => transfers.Prepare(destination, token), result =>
        {
            if (!destination.IsCurrent(session) || session.DriveBar.IsSelecting)
                return;
            if (result.Preview is not { } preview)
            {
                ShowError(result.Status);
                return;
            }
            preview.ReconcileInvalidatedMarks(session);
            if (Review(preview.Batch, preview.Validation) && destination.IsCurrent(session))
                start(preview);
        }, (Status: FileClipboardStatus.Unavailable, Preview: (PastePreview?)null), requiresWrite: true);
    }

    private void Prepare<T>(Func<CancellationToken, T> work, Action<T> completed, T failure, bool requiresWrite = false)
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
        dispatcher.Enqueue(lifetime =>
        {
            using var linked = CancellationTokenSource.CreateLinkedTokenSource(lifetime, token);
            return work(linked.Token);
        }, result => modals.EnqueueOrRun(() =>
        {
            if (token.IsCancellationRequested)
                return;
            Cancel();
            completed(result);
        }), failure, requiresWrite: requiresWrite);
    }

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

    private void ShowError(FileClipboardStatus status)
    {
        if (status == FileClipboardStatus.NoFiles)
            return;
        footer.ShowTransient(status switch
        {
            FileClipboardStatus.Changed => "Clipboard changed. Select the files and try again.",
            FileClipboardStatus.Busy => "Clipboard is busy. Try again.",
            FileClipboardStatus.SourceUnavailable => "Cannot verify the selected files. Refresh and try again.",
            FileClipboardStatus.InvalidData => "Invalid clipboard file list.",
            _ => "Clipboard is unavailable."
        }, protect: true);
    }
}

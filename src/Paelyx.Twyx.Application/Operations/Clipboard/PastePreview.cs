using Paelyx.Twyx.Application.Navigation;
using Paelyx.Twyx.Application.Operations.Batch;

namespace Paelyx.Twyx.Application.Operations.Clipboard;

public sealed record PastePreview(
    FileClipboardSnapshot Clipboard,
    BatchOperationSnapshot Batch,
    BatchTransferValidationResult Validation)
{
    internal IReadOnlyDictionary<object, long>? CutMarkLimits { get; init; }

    public void ReconcileInvalidatedMarks(NavigationSession session)
    {
        if (Validation.InvalidatedSourcePaths is not { Count: > 0 } paths)
            return;

        // Only invalidation uses the cut boundary. Actual moves and removals must
        // still update all marks present when the paste was requested.
        var anchor = Batch.Anchor;
        if (CutMarkLimits is { } limits)
            anchor = anchor with { PaneMarkLimits = limits, LastMarkId = limits.GetValueOrDefault(anchor.Pane.MarkScope) };
        session.ReconcileInvalidatedMarks(anchor, paths);
    }
}

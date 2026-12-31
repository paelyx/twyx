using Paelyx.Twyx.Application.Operations.Batch;

namespace Paelyx.Twyx.Application.Operations.Clipboard;

public sealed class ClipboardTransfers(IFileClipboard clipboard, IFileOperations operations)
{
    // Keep source identities only within this session and only for the same clipboard version.
    private CutRemainder? _retry;

    public FileClipboardResult Publish(BatchOperationSnapshot selection, CancellationToken token)
    {
        var paths = selection.EffectiveTargets.Select(target => target.SourcePath).ToArray();
        Dictionary<string, FileIdentityToken>? originals = null;
        if (selection.Kind == FileOperationKind.Move)
        {
            originals = new(StringComparer.Ordinal);
            foreach (var target in selection.EffectiveTargets)
            {
                token.ThrowIfCancellationRequested();
                if (operations.GetSourceIdentity(target.SourcePath, target.IsDirectory) is not { } identity)
                    return new(FileClipboardStatus.SourceUnavailable);
                originals.Add(target.SourcePath, identity);
            }
        }

        token.ThrowIfCancellationRequested();
        var result = clipboard.Publish(paths, selection.Kind);
        if (result.Snapshot is { } snapshot)
            _retry = originals is null ? null : new(snapshot, originals);
        return result;
    }

    public (FileClipboardStatus Status, PastePreview? Preview) Prepare(PasteDestination destination, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        var read = clipboard.Read();
        if (read.Snapshot is not { } data)
            return (read.Status, null);

        if (data.Kind is not (FileOperationKind.Copy or FileOperationKind.Move) ||
            data.Paths.Count == 0 || !data.Paths.All(FileClipboardSnapshot.IsValidPath))
            return (FileClipboardStatus.InvalidData, null);

        var retry = _retry;
        if (retry is not null && !retry.Snapshot.Matches(data))
            _retry = retry = null;

        var paths = retry?.Sources.Keys.ToArray() ?? data.Paths.Distinct(StringComparer.Ordinal).ToArray();
        if (paths.Length == 0)
            return (FileClipboardStatus.NoFiles, null);

        var sources = new BatchEffectiveTarget[paths.Length];
        var issues = new List<BatchValidationIssue>();
        for (var index = 0; index < paths.Length; index++)
        {
            token.ThrowIfCancellationRequested();
            var path = paths[index];
            var type = operations.ProbePath(path);
            if (type is not (PathProbeKind.File or PathProbeKind.Directory))
            {
                var error = type switch
                {
                    PathProbeKind.Inaccessible => FileOperationErrorCode.AccessDenied,
                    PathProbeKind.UnsupportedReparsePoint => FileOperationErrorCode.UnsupportedReparsePoint,
                    _ => FileOperationErrorCode.NotFound
                };
                issues.Add(new(BatchConflictKind.TargetConflict, error, path));
            }
            sources[index] = new(path, type == PathProbeKind.Directory, []);
        }

        BatchOperationPlanner.Sort(sources, item => item.SourcePath, token);
        var targets = BatchOperationPlanner.DeduplicateTargets(sources, token);
        var batch = new BatchOperationSnapshot(data.Kind, null, null, destination.Anchor, [], targets, destination.Path);
        var validation = issues.Count == 0
            ? BatchTransferValidator.Validate(batch, destination.Path, operations, token)
            : new BatchTransferValidationResult(false, destination.Path, [], issues);
        if (retry is not null && validation.IsValid)
        {
            foreach (var target in validation.Targets)
            {
                var original = retry.Sources[target.SourcePath];
                if (original != target.SourceIdentity)
                    issues.Add(new(BatchConflictKind.TargetConflict, FileOperationErrorCode.VerificationMismatch, target.SourcePath));
            }
            if (issues.Count > 0)
                validation = validation with { IsValid = false, Issues = issues };
        }

        return (FileClipboardStatus.Success, new PastePreview(data, batch, validation));
    }

    public (FileOperationResult Result, bool UpdateFailed) Execute(PastePreview preview,
        Action<FileOperationProgress> report, CancellationToken token)
    {
        if (!preview.Validation.IsValid)
            throw new InvalidOperationException("Cannot execute an invalid paste.");

        var plan = new BatchTransferPlan(preview.Batch, preview.Validation.Targets);
        var result = BatchOperationExecutor.ExecuteTransfer(plan, operations, report, token);
        if (plan.Snapshot.Kind != FileOperationKind.Move || result.BatchResult is not { } batch)
            return (result, false);

        // A cancelled or partially moved directory still denotes its remaining tree. Pin the
        // identities from the review so a retry cannot adopt a replacement at the same path.
        var remaining = new Dictionary<string, FileIdentityToken>(StringComparer.Ordinal);
        for (var i = 0; i < batch.Items.Count; i++)
        {
            if (batch.Items[i].Status != BatchItemStatus.Succeeded)
                remaining.Add(plan.Targets[i].SourcePath, plan.Targets[i].SourceIdentity!.Value);
        }

        _retry = new(preview.Clipboard, remaining);
        if (batch.SucceededCount == 0)
            return (result, false);

        // Cancellation must not interrupt this bookkeeping after the filesystem has changed.
        try
        {
            var update = clipboard.UpdateCut(preview.Clipboard, remaining.Keys.ToArray());
            if (update.Status == FileClipboardStatus.Changed)
                _retry = null;
            else if (update.Status == FileClipboardStatus.Success)
                _retry = update.Snapshot is null ? null : new(update.Snapshot, remaining);
            else
                return (result, true);
            return (result, false);
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            return (result, true);
        }
    }

    private sealed record CutRemainder(FileClipboardSnapshot Snapshot, Dictionary<string, FileIdentityToken> Sources);
}

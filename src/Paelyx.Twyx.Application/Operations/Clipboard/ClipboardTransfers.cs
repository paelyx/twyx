using Paelyx.Twyx.Application.Operations.Batch;

namespace Paelyx.Twyx.Application.Operations.Clipboard;

public sealed class ClipboardTransfers(IFileClipboard clipboard, IFileOperations operations)
{
    // Keep source identities only within this session and only for the same clipboard version.
    private CutRemainder? _retry;

    public uint ClipboardVersion => clipboard.Version;

    public FileClipboardResult Publish(BatchOperationSnapshot selection, uint expectedVersion, CancellationToken token)
    {
        var paths = selection.EffectiveTargets.Select(target => target.SourcePath).ToArray();
        Dictionary<string, CutSource>? originals = null;
        if (selection.Kind == FileOperationKind.Move)
        {
            originals = new(StringComparer.Ordinal);
            foreach (var target in selection.EffectiveTargets)
            {
                token.ThrowIfCancellationRequested();
                if (operations.GetSourceIdentity(target.SourcePath, target.IsDirectory) is not { } identity)
                    return new(FileClipboardStatus.SourceUnavailable);
                originals.Add(target.SourcePath, new(identity, target.IsDirectory, null));
            }
        }

        token.ThrowIfCancellationRequested();
        var result = clipboard.Publish(paths, selection.Kind, expectedVersion);
        if (result.Snapshot is { } snapshot)
            _retry = originals is null ? null : new(snapshot, originals, selection.Anchor.PaneMarkLimits);
        return result;
    }

    public async Task<(FileClipboardStatus Status, PastePreview? Preview)> PrepareAsync(
        PasteDestination destination, CancellationToken token, FileClipboardSnapshot? expected = null)
    {
        token.ThrowIfCancellationRequested();
        var read = clipboard.Read();
        var version = read.Snapshot?.Version ?? read.ObservedVersion;
        if (version != 0 && _retry is { } previous && version != previous.Snapshot.Version)
            _retry = null;

        if (read.Snapshot is not { } data)
        {
            if (expected is not null && (read.Status == FileClipboardStatus.NoFiles ||
                version != 0 && version != expected.Version))
                return (FileClipboardStatus.Changed, null);
            return (read.Status, null);
        }

        if (expected is not null && !expected.Matches(data))
            return (FileClipboardStatus.Changed, null);

        if (!data.IsValid)
            return (FileClipboardStatus.InvalidData, null);

        var retry = _retry;
        // A transient read failure must never turn an old cut into a fresh move.
        if (retry is not null && !retry.Snapshot.Matches(data))
            return (FileClipboardStatus.Unavailable, null);

        if (retry is { Sources.Count: 0 })
            return (FileClipboardStatus.NoFiles, null);

        var preview = await Task.Run(() => Validate(destination, data, retry, token), token).ConfigureAwait(false);
        return (FileClipboardStatus.Success, preview);
    }

    private PastePreview Validate(PasteDestination destination, FileClipboardSnapshot data, CutRemainder? retry,
        CancellationToken token)
    {
        var paths = retry?.Sources.Keys.ToArray() ?? data.Paths;
        var sources = new BatchEffectiveTarget[paths.Count];
        var issues = new List<BatchValidationIssue>();
        var invalidated = new HashSet<string>(StringComparer.Ordinal);
        for (var index = 0; index < paths.Count; index++)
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
                if (type == PathProbeKind.Missing)
                    invalidated.Add(path);
                issues.Add(new(BatchConflictKind.TargetConflict, error, path));
            }
            sources[index] = new(path, type == PathProbeKind.Directory, []);
        }

        BatchOperationPlanner.Sort(sources, item => item.SourcePath, token);
        var targets = BatchOperationPlanner.DeduplicateTargets(sources, token);
        var batch = new BatchOperationSnapshot(data.Kind, null, null, destination.Anchor, [], targets, destination.Path);
        var validation = issues.Count == 0
            ? BatchTransferValidator.Validate(batch, destination.Path, operations, token)
            : new BatchTransferValidationResult(false, destination.Path, [], issues, InvalidatedSourcePaths: invalidated);
        if (retry is not null)
            validation = VerifyCut(validation, retry, token);

        return new PastePreview(data, batch, validation)
        {
            CutMarkLimits = retry?.MarkLimits
        };
    }

    private static BatchTransferValidationResult VerifyCut(BatchTransferValidationResult validation,
        CutRemainder retry, CancellationToken token)
    {
        if (validation.Targets.Count == 0)
            return validation;

        var invalidated = new HashSet<string>(StringComparer.Ordinal);
        if (validation.InvalidatedSourcePaths is { } paths)
            invalidated.UnionWith(paths);
        var issues = validation.Issues.ToList();
        var planned = validation.Targets.ToArray();
        for (var index = 0; index < planned.Length; index++)
        {
            token.ThrowIfCancellationRequested();
            var target = planned[index];
            var original = retry.Sources[target.SourcePath];
            if (target.SourceIdentity is not { } identity)
                continue;
            if (original.Identity != identity)
            {
                invalidated.Add(target.SourcePath);
                issues.Add(new(BatchConflictKind.TargetConflict, FileOperationErrorCode.VerificationMismatch, target.SourcePath));
            }
            else if (original.Remainder?.Verify(token) is { } failure)
            {
                if (failure.SourceInvalidated)
                    invalidated.Add(target.SourcePath);
                if (failure.RefreshPlan?.InvalidatedMarkPaths is { } changed)
                    invalidated.UnionWith(changed);
                issues.Add(new(BatchConflictKind.TargetConflict, failure.ErrorCode, failure.StoppedPath ?? target.SourcePath));
            }
            else if (original.Remainder is not null)
                planned[index] = target with { MoveRemainder = original.Remainder };
        }

        return validation with
        {
            IsValid = validation.IsValid && issues.Count == 0,
            Targets = planned,
            Issues = issues,
            InvalidatedSourcePaths = invalidated
        };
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
        var remaining = new Dictionary<string, CutSource>(StringComparer.Ordinal);
        for (var i = 0; i < batch.Items.Count; i++)
        {
            if (batch.Items[i].Status != BatchItemStatus.Succeeded)
            {
                var target = plan.Targets[i];
                var remainder = batch.Items[i].Result?.MoveRemainder ?? target.MoveRemainder;
                remaining.Add(target.SourcePath, new(target.SourceIdentity!.Value, target.IsDirectory, remainder));
            }
        }

        var limits = preview.CutMarkLimits ?? plan.Snapshot.Anchor.PaneMarkLimits;
        _retry = new(preview.Clipboard, remaining, limits);
        if (batch.SucceededCount == 0)
            return (result, false);

        // Cancellation must not interrupt this bookkeeping after the filesystem has changed.
        try
        {
            var update = clipboard.UpdateCut(preview.Clipboard, remaining.Keys.ToArray());
            if (update.Status == FileClipboardStatus.Changed)
                _retry = null;
            else if (update.Status == FileClipboardStatus.Success)
                _retry = update.Snapshot is null ? null : new(update.Snapshot, remaining, limits);
            else
            {
                if (update.Status == FileClipboardStatus.Cleared)
                    _retry = _retry with { ClearedVersion = update.ObservedVersion };
                return (result, true);
            }
            return (result, false);
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            return (result, true);
        }
    }

    public bool CanRestoreCut => _retry is { ClearedVersion: > 0, Sources.Count: > 0 };

    public void DismissRestore()
    {
        if (CanRestoreCut)
            _retry = null;
    }

    public FileClipboardResult RestoreCut(CancellationToken token)
    {
        if (!CanRestoreCut || _retry is not { } retry)
            return new(FileClipboardStatus.Unavailable);

        // Explorer can consume the restored list without another Twyx preview.
        _retry = null;
        foreach (var (path, source) in retry.Sources)
        {
            token.ThrowIfCancellationRequested();
            if (operations.GetSourceIdentity(path, source.IsDirectory) != source.Identity ||
                source.Remainder?.Verify(token) is not null)
                return new(FileClipboardStatus.SourceUnavailable);
        }

        token.ThrowIfCancellationRequested();
        var result = clipboard.RestoreCut(retry.ClearedVersion, retry.Sources.Keys.ToArray());
        if (result.Snapshot is { } restored)
            _retry = new(restored, retry.Sources, retry.MarkLimits);
        return result;
    }

    private sealed record CutSource(FileIdentityToken Identity, bool IsDirectory, IMoveRemainder? Remainder);
    private sealed record CutRemainder(FileClipboardSnapshot Snapshot, Dictionary<string, CutSource> Sources,
        IReadOnlyDictionary<object, long>? MarkLimits, uint ClearedVersion = 0);
}

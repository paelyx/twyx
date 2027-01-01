using Paelyx.Twyx.Application.Navigation.Refresh;
using Paelyx.Twyx.Application.Operations.Batch;
using Paelyx.Twyx.Application.Paths;

namespace Paelyx.Twyx.Application.Operations.Clipboard;

public sealed class ClipboardTransfers(IFileClipboard clipboard, IFileOperations operations)
{
    // Keep source identities only within this session and only for the same clipboard version.
    private CutRemainder? _retry;

    public uint ClipboardVersion => clipboard.Version;

    public FileClipboardResult Publish(BatchOperationSnapshot selection, uint expectedVersion,
        CancellationToken token, Func<Func<FileClipboardResult>, FileClipboardResult>? runClipboard = null)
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
        var result = runClipboard is null
            ? clipboard.Publish(paths, selection.Kind, expectedVersion)
            : runClipboard(() => clipboard.Publish(paths, selection.Kind, expectedVersion));
        if (result.Snapshot is { } snapshot)
            _retry = originals is null ? null : new(snapshot, originals, selection.Anchor.PaneMarkLimits);
        return result;
    }

    public async Task<(FileClipboardStatus Status, PastePreview? Preview)> PrepareAsync(
        PasteDestination destination, CancellationToken token, FileClipboardSnapshot? expected = null,
        uint? expectedVersion = null, Func<Func<FileClipboardResult>, FileClipboardResult>? runClipboard = null)
    {
        token.ThrowIfCancellationRequested();
        var versionToCheck = expected?.Version ?? expectedVersion;
        var read = runClipboard is null
            ? clipboard.Read(versionToCheck)
            : runClipboard(() => clipboard.Read(versionToCheck));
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

        // A move needs a stable version to keep completed paths out of later retries.
        if (data is { Kind: FileOperationKind.Move, Version: 0 })
            return (FileClipboardStatus.Unavailable, null);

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
        var failedPaths = new HashSet<string>(StringComparer.Ordinal);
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
                failedPaths.Add(path);
                issues.Add(new(BatchConflictKind.TargetConflict, error, path));
            }
            else if (retry is not null && retry.Sources[path].IsDirectory != (type == PathProbeKind.Directory))
            {
                invalidated.Add(path);
                failedPaths.Add(path);
                issues.Add(new(BatchConflictKind.TargetConflict, FileOperationErrorCode.VerificationMismatch, path));
            }
            sources[index] = new(path, type == PathProbeKind.Directory, []);
        }

        BatchOperationPlanner.Sort(sources, item => item.SourcePath, token);
        var targets = CollapseCaseVariantDescendants(
            BatchOperationPlanner.DeduplicateTargets(sources, token), failedPaths, issues, token);
        var batch = new BatchOperationSnapshot(data.Kind, null, null, destination.Anchor, [], targets, destination.Path);
        var validation = issues.Count == 0
            ? BatchTransferValidator.Validate(batch, destination.Path, operations, token)
            : new BatchTransferValidationResult(false, destination.Path, [], issues, InvalidatedSourcePaths: invalidated);
        if (retry is not null)
            validation = VerifyCut(validation, retry, sources, token);

        return new PastePreview(data, batch, validation)
        {
            CutMarkLimits = retry?.MarkLimits
        };
    }

    private IReadOnlyList<BatchEffectiveTarget> CollapseCaseVariantDescendants(
        IReadOnlyList<BatchEffectiveTarget> targets,
        HashSet<string> failedPaths,
        List<BatchValidationIssue> issues,
        CancellationToken token)
    {
        if (targets.Count <= 1)
            return targets;

        Dictionary<string, List<int>>? folded = null;
        for (var i = 0; i < targets.Count; i++)
        {
            token.ThrowIfCancellationRequested();
            var target = targets[i];
            if (!target.IsDirectory || failedPaths.Contains(target.SourcePath))
                continue;

            var key = PathComparison.NormalizeDriveKey(target.SourcePath);
            folded ??= new(StringComparer.OrdinalIgnoreCase);
            if (!folded.TryGetValue(key, out var list))
                folded[key] = list = [];
            list.Add(i);
        }

        if (folded is null)
            return targets;

        var lookup = folded.GetAlternateLookup<ReadOnlySpan<char>>();
        Dictionary<string, FileIdentityToken?>? identities = null;
        HashSet<int>? dropped = null;

        FileIdentityToken? GetIdentity(string dirPath)
        {
            identities ??= new(StringComparer.Ordinal);
            if (identities.TryGetValue(dirPath, out var cached))
                return cached;
            var id = operations.GetSourceIdentity(dirPath, isDirectory: true);
            identities[dirPath] = id;
            return id;
        }

        for (var i = 0; i < targets.Count; i++)
        {
            token.ThrowIfCancellationRequested();
            var path = targets[i].SourcePath;
            if (failedPaths.Contains(path))
                continue;

            var key = PathComparison.NormalizeDriveKey(path);
            for (var parent = Path.GetDirectoryName(key.AsSpan()); !parent.IsEmpty; parent = Path.GetDirectoryName(parent))
            {
                if (!lookup.TryGetValue(parent, out var candidates))
                    continue;

                var parentKey = parent.ToString();
                var hasNonExact = false;
                foreach (var idx in candidates)
                {
                    if (idx == i)
                        continue;
                    if (!string.Equals(PathComparison.NormalizeDriveKey(targets[idx].SourcePath), parentKey, StringComparison.Ordinal))
                    {
                        hasNonExact = true;
                        break;
                    }
                }

                if (!hasNonExact)
                    continue;

                var parentId = GetIdentity(path[..parent.Length]);
                if (parentId is null)
                {
                    issues.Add(new(BatchConflictKind.TargetConflict, FileOperationErrorCode.AccessDenied, path));
                    break;
                }

                var inconclusive = false;
                foreach (var idx in candidates)
                {
                    if (idx == i)
                        continue;
                    var dirPath = targets[idx].SourcePath;
                    if (string.Equals(PathComparison.NormalizeDriveKey(dirPath), parentKey, StringComparison.Ordinal))
                        continue;

                    var dirId = GetIdentity(dirPath);
                    if (dirId is null)
                    {
                        issues.Add(new(BatchConflictKind.TargetConflict, FileOperationErrorCode.AccessDenied, dirPath));
                        inconclusive = true;
                        break;
                    }

                    if (dirId == parentId)
                    {
                        (dropped ??= []).Add(i);
                        break;
                    }
                }

                if (inconclusive || dropped?.Contains(i) == true)
                    break;
            }
        }

        if (dropped is null)
            return targets;

        var result = new List<BatchEffectiveTarget>(targets.Count - dropped.Count);
        for (var i = 0; i < targets.Count; i++)
            if (!dropped.Contains(i))
                result.Add(targets[i]);
        return result;
    }

    private BatchTransferValidationResult VerifyCut(BatchTransferValidationResult validation,
        CutRemainder retry, BatchEffectiveTarget[] sources, CancellationToken token)
    {
        var invalidated = new HashSet<string>(StringComparer.Ordinal);
        if (validation.InvalidatedSourcePaths is { } paths)
            invalidated.UnionWith(paths);
        var issues = validation.Issues.ToList();
        var planned = validation.Targets.ToArray();
        // A missing destination or a failed probe can leave the entire plan empty.
        // Even a single destination conflict can suppress that source's identity.
        var count = planned.Length == 0 ? sources.Length : planned.Length;
        for (var index = 0; index < count; index++)
        {
            token.ThrowIfCancellationRequested();
            var target = planned.Length == 0 ? null : planned[index];
            var path = target?.SourcePath ?? sources[index].SourcePath;
            if (invalidated.Contains(path))
                continue;
            var original = retry.Sources[path];
            var identity = target?.SourceIdentity ?? operations.GetSourceIdentity(path, original.IsDirectory);
            if (identity is null)
                continue;
            if (original.Identity != identity)
            {
                invalidated.Add(path);
                issues.Add(new(BatchConflictKind.TargetConflict, FileOperationErrorCode.VerificationMismatch, path));
            }
            else if (original.Remainder?.Verify(token) is { } failure)
            {
                if (failure.SourceInvalidated)
                    invalidated.Add(path);
                if (failure.RefreshPlan?.InvalidatedMarkPaths is { } changed)
                    invalidated.UnionWith(changed);
                issues.Add(new(BatchConflictKind.TargetConflict, failure.ErrorCode, failure.StoppedPath ?? path));
            }
            else if (original.Remainder is not null && target is not null)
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
        var hasChanges = batch.SucceededCount > 0 || batch.PartialCount > 0;
        var remaining = new Dictionary<string, CutSource>(StringComparer.Ordinal);
        for (var i = 0; i < batch.Items.Count; i++)
        {
            var item = batch.Items[i];
            if (item.Status == BatchItemStatus.Succeeded ||
                (hasChanges && item.Result?.SourceInvalidated == true))
                continue;

            var target = plan.Targets[i];
            var remainder = item.Result?.MoveRemainder ?? target.MoveRemainder;
            remaining.Add(target.SourcePath, new(target.SourceIdentity!.Value, target.IsDirectory, remainder));
        }

        var limits = preview.CutMarkLimits ?? plan.Snapshot.Anchor.PaneMarkLimits;
        _retry = new(preview.Clipboard, remaining, limits);
        if (!hasChanges)
            return (result, false);

        // Cancellation must not interrupt this bookkeeping after the filesystem has changed.
        var invalidated = new List<string>();
        bool updateFailed;
        try
        {
            if (HasClipboardChanged(preview.Clipboard.Version))
            {
                _retry = null;
                updateFailed = false;
            }
            else if (!TryFilterRemainingSources(remaining, preview.Clipboard.Version, invalidated))
            {
                if (HasClipboardChanged(preview.Clipboard.Version))
                {
                    _retry = null;
                    updateFailed = false;
                }
                else
                {
                    updateFailed = true;
                }
            }
            else
            {
                var update = clipboard.UpdateCut(preview.Clipboard, remaining.Keys.ToArray());
                if (update.Status == FileClipboardStatus.Changed)
                {
                    _retry = null;
                    updateFailed = false;
                }
                else if (update.Status == FileClipboardStatus.Success)
                {
                    _retry = update.Snapshot is null ? null : new(update.Snapshot, remaining, limits);
                    updateFailed = false;
                }
                else
                {
                    if (update.Status == FileClipboardStatus.Cleared)
                        _retry = _retry with { ClearedVersion = update.ObservedVersion };
                    updateFailed = true;
                }
            }
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            if (HasClipboardChanged(preview.Clipboard.Version))
            {
                _retry = null;
                updateFailed = false;
            }
            else
            {
                updateFailed = true;
            }
        }

        return (MergeInvalidatedMarkPaths(result, invalidated, preview.Batch.Anchor), updateFailed);
    }

    private bool HasClipboardChanged(uint expectedVersion)
    {
        var current = clipboard.Version;
        return current != 0 && current != expectedVersion;
    }

    private static FileOperationResult MergeInvalidatedMarkPaths(FileOperationResult result,
        List<string> invalidated, PaneSelectionAnchor anchor)
    {
        if (invalidated.Count == 0)
            return result;

        var plan = result.RefreshPlan ?? new OperationRefreshPlan([], OriginAnchor: anchor);
        var merged = new HashSet<string>(StringComparer.Ordinal);
        if (plan.InvalidatedMarkPaths is { Count: > 0 } existing)
            merged.UnionWith(existing);
        merged.UnionWith(invalidated);
        return result with { RefreshPlan = plan with { InvalidatedMarkPaths = [.. merged] } };
    }

    private bool TryFilterRemainingSources(Dictionary<string, CutSource> remaining, uint expectedVersion,
        List<string> invalidated)
    {
        // Explorer acts on paths alone. Check even the targets the batch never started.
        // A failed read is inconclusive: keep the session snapshot and warn instead of writing.
        foreach (var (path, source) in remaining)
        {
            if (HasClipboardChanged(expectedVersion))
                return false;

            var identity = operations.GetSourceIdentity(path, source.IsDirectory);
            if (identity is null)
            {
                var type = operations.ProbePath(path);
                var typeChanged = type is PathProbeKind.File or PathProbeKind.Directory &&
                    (type == PathProbeKind.Directory) != source.IsDirectory;
                if (type != PathProbeKind.Missing && !typeChanged)
                    return false;
            }

            if (identity != source.Identity)
            {
                invalidated.Add(path);
                remaining.Remove(path);
            }
            else if (source.Remainder?.Verify(CancellationToken.None) is { } failure)
            {
                var changed = failure.RefreshPlan?.InvalidatedMarkPaths;
                if (!failure.SourceInvalidated && changed is not { Count: > 0 })
                    return false;
                if (failure.SourceInvalidated)
                    invalidated.Add(path);
                if (changed is { Count: > 0 })
                    invalidated.AddRange(changed);
                remaining.Remove(path);
            }
        }
        return true;
    }

    public bool CanRestoreCut => _retry is { ClearedVersion: > 0, Sources.Count: > 0 };

    public void DismissRestore()
    {
        if (CanRestoreCut)
            _retry = null;
    }

    public FileClipboardResult RestoreCut(CancellationToken token,
        Func<Func<FileClipboardResult>, FileClipboardResult>? runClipboard = null)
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
        var result = runClipboard is null
            ? clipboard.RestoreCut(retry.ClearedVersion, retry.Sources.Keys.ToArray())
            : runClipboard(() => clipboard.RestoreCut(retry.ClearedVersion, retry.Sources.Keys.ToArray()));
        if (result.Snapshot is { } restored)
            _retry = new(restored, retry.Sources, retry.MarkLimits);
        return result;
    }

    private sealed record CutSource(FileIdentityToken Identity, bool IsDirectory, IMoveRemainder? Remainder);
    private sealed record CutRemainder(FileClipboardSnapshot Snapshot, Dictionary<string, CutSource> Sources,
        IReadOnlyDictionary<object, long>? MarkLimits, uint ClearedVersion = 0);
}

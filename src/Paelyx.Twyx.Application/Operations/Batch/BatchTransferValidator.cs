using Paelyx.Twyx.Application.Operations.Validation;
using Paelyx.Twyx.Application.Paths;

namespace Paelyx.Twyx.Application.Operations.Batch;

public static class BatchTransferValidator
{
    public static BatchTransferValidationResult Validate(
        BatchOperationSnapshot snapshot,
        string? rawDestinationInput,
        IFileOperations operations,
        CancellationToken token = default)
    {
        token.ThrowIfCancellationRequested();

        var baseDir = snapshot.BaseDestinationDirectory ?? snapshot.SourceRootPath;
        if (!DestinationPathResolver.TryResolveInputPath(baseDir, rawDestinationInput, out var destDir, out var pathError))
        {
            return new BatchTransferValidationResult(
                IsValid: false,
                DestinationDirectory: null,
                Targets: [],
                Issues: [new BatchValidationIssue(BatchConflictKind.InvalidDestination, pathError, rawDestinationInput ?? "")]);
        }

        token.ThrowIfCancellationRequested();
        var destDirKind = operations.ProbePath(destDir);
        if (destDirKind != PathProbeKind.Directory)
        {
            var error = destDirKind switch
            {
                PathProbeKind.Inaccessible => FileOperationErrorCode.AccessDenied,
                PathProbeKind.UnsupportedReparsePoint => FileOperationErrorCode.UnsupportedReparsePoint,
                _ => FileOperationErrorCode.ParentNotFound
            };
            return new BatchTransferValidationResult(
                IsValid: false,
                DestinationDirectory: destDir,
                Targets: [],
                Issues: [new BatchValidationIssue(BatchConflictKind.InvalidDestination, error, destDir, destDir)]);
        }

        var invalidated = new HashSet<long>();
        var issues = new List<BatchValidationIssue>();
        var plannedTargets = new List<BatchTransferTarget>(snapshot.EffectiveTargets.Count);
        var seenDestinations = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);

        // First resolve destination path for every effective target and check batch-internal conflicts.
        foreach (var effective in snapshot.EffectiveTargets)
        {
            token.ThrowIfCancellationRequested();

            var sourceName = PathComparison.GetEntryName(effective.SourcePath);
            if (string.IsNullOrEmpty(sourceName) || EntryNameValidator.ValidateSingleName(sourceName) is not null)
            {
                issues.Add(new BatchValidationIssue(
                    BatchConflictKind.TargetConflict,
                    FileOperationErrorCode.InvalidPath,
                    effective.SourcePath));
                plannedTargets.Add(new BatchTransferTarget(effective, ""));
                continue;
            }

            var resolvedDest = PathComparison.Normalize(Path.Combine(destDir, sourceName));
            if (seenDestinations.TryGetValue(resolvedDest, out var firstSource))
            {
                issues.Add(new BatchValidationIssue(
                    BatchConflictKind.DuplicateDestination,
                    FileOperationErrorCode.NameAlreadyExists,
                    effective.SourcePath,
                    resolvedDest,
                    ConflictingSourcePath: firstSource));
            }
            else
            {
                seenDestinations[resolvedDest] = effective.SourcePath;
            }

            plannedTargets.Add(new BatchTransferTarget(effective, resolvedDest));
        }

        // Check destination directory against every marked directory target (cannot place batch inside any source folder).
        foreach (var effective in snapshot.EffectiveTargets)
        {
            if (effective.IsDirectory && PathComparison.IsSameOrDescendant(destDir, effective.SourcePath))
            {
                issues.Add(new BatchValidationIssue(
                    BatchConflictKind.TargetConflict,
                    FileOperationErrorCode.DestinationInsideSource,
                    effective.SourcePath,
                    destDir));
            }
        }

        // Validate every (source, destination) pair against the filesystem port (identity, reparse points, existing targets, physical aliases).
        var validatedTargets = new List<BatchTransferTarget>(plannedTargets.Count);
        foreach (var planned in plannedTargets)
        {
            token.ThrowIfCancellationRequested();

            if (string.IsNullOrEmpty(planned.DestinationPath))
            {
                validatedTargets.Add(planned);
                continue;
            }

            var precheck = operations.ValidateTransferTarget(
                snapshot.Kind,
                planned.SourcePath,
                planned.IsDirectory,
                planned.DestinationPath,
                token);

            if (!precheck.IsValid || precheck.SourceIdentity is null)
            {
                if (precheck.SourceInvalidated)
                {
                    foreach (var mark in planned.Target.CoveredMarks)
                        invalidated.Add(mark.MarkId);
                }

                issues.Add(new BatchValidationIssue(
                    BatchConflictKind.TargetConflict,
                    precheck.IsValid ? FileOperationErrorCode.VerificationMismatch : precheck.ErrorCode,
                    planned.SourcePath,
                    planned.DestinationPath));
                validatedTargets.Add(planned);
            }
            else
            {
                validatedTargets.Add(planned with { SourceIdentity = precheck.SourceIdentity });
            }
        }

        return new BatchTransferValidationResult(
            IsValid: issues.Count == 0 && validatedTargets.Count > 0,
            DestinationDirectory: destDir,
            Targets: validatedTargets,
            Issues: issues,
            InvalidatedMarkIds: invalidated);
    }
}

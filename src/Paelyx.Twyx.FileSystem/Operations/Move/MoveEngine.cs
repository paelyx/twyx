using System.Runtime.InteropServices;
using Paelyx.Twyx.Application.Navigation.Refresh;
using Paelyx.Twyx.Application.Operations;
using Paelyx.Twyx.Application.Paths;
using Paelyx.Twyx.FileSystem.Inspection;
using Paelyx.Twyx.FileSystem.Interop;
using Paelyx.Twyx.FileSystem.Operations.Copy;

namespace Paelyx.Twyx.FileSystem.Operations.Move;

internal static class MoveEngine
{
    public static FileOperationResult ExecuteMove(
        string sourcePath,
        string destinationPath,
        Action<FileOperationProgress> reportProgress,
        CancellationToken token,
        bool? expectedDirectory = null,
        FileObjectId? expectedSource = null,
        MoveRemainder? remainder = null)
    {
        token.ThrowIfCancellationRequested();

        var displaySource = Win32PathHelper.ToDisplayPath(sourcePath);
        var displayDest = Win32PathHelper.ToDisplayPath(destinationPath);

        using var parents = new DirectoryGuard();
        var precheck = TransferPreconditions.Validate(FileOperationKind.Move, displaySource, displayDest, parents, out var sourceInspection, out var sourceId);
        if (precheck is not null)
            return precheck;

        if ((expectedDirectory is { } directory && sourceInspection.IsDirectory != directory) ||
            (expectedSource is { } expected && !FileIdentity.SameId(expected, sourceId)))
        {
            return FileOperationResult.Failure(
                FileOperationKind.Move,
                FileOperationErrorCode.VerificationMismatch,
                sourcePath: displaySource,
                targetPath: displayDest,
                sourceInvalidated: true);
        }

        token.ThrowIfCancellationRequested();

        var sourceParent = PathComparison.GetParentPath(displaySource)!;
        var destParent = PathComparison.GetParentPath(displayDest)!;

        var refreshDestination = GetRefreshDestination(parents, destParent, displayDest);
        reportProgress(new FileOperationProgress(
            FileOperationKind.Move,
            FileOperationPhase.Moving,
            Path.GetFileName(displaySource),
            IsIndeterminate: true,
            CanCancel: false));

        if (remainder?.Verify(token) is { } changed)
            return changed;

        int moveErr;
        using (var source = FileIdentity.OpenForRename(displaySource))
        {
            if (source.IsInvalid)
            {
                var error = Marshal.GetLastPInvokeError();
                return Win32ErrorMapper.MapFailure(FileOperationKind.Move, error, displaySource, displayDest, FileOperationPhase.Moving)
                    with
                { SourceInvalidated = Win32ErrorMapper.IsMissing(error) };
            }

            var identified = FileIdentity.TryGetFromHandle(source, out var actual);
            if (!identified || !FileIdentity.SameId(sourceId, actual) ||
                ((actual.Attributes & Win32Constants.FileAttributeDirectory) != 0) != sourceInspection.IsDirectory ||
                !DirectoryGuard.IsSupported(displaySource, actual))
                return FileOperationResult.Failure(FileOperationKind.Move, FileOperationErrorCode.VerificationMismatch,
                    sourcePath: displaySource, targetPath: displayDest, failedPhase: FileOperationPhase.Moving,
                    sourceInvalidated: identified && !FileIdentity.SameId(sourceId, actual));

            moveErr = Kernel32.RenameWithoutReplace(source, displayDest);
        }

        if (moveErr == 0)
        {
            return FileOperationResult.Success(
                FileOperationKind.Move,
                sourcePath: displaySource,
                targetPath: displayDest,
                refreshPlan: new OperationRefreshPlan(
                    [sourceParent, destParent],
                    SelectionKind: RefreshSelectionKind.KeepPositionAfterRemoval,
                    RenamedPath: new PathRename(displaySource, refreshDestination)));
        }

        if (moveErr != Win32Constants.ErrorNotSameDevice)
            return Win32ErrorMapper.MapFailure(FileOperationKind.Move, moveErr, displaySource, displayDest, FileOperationPhase.Moving);

        // Confirmed cross-volume boundary.
        return ExecuteCrossVolumeMove(displaySource, displayDest, sourceInspection.IsDirectory, reportProgress, token, expectedSource: sourceId, remainder: remainder);
    }

    // Keep the confirmed path for I/O. Only use the held directory's spelling for pane reconciliation.
    private static string GetRefreshDestination(DirectoryGuard parents, string parent, string destination) =>
        parents.GetFinalPath() is { } stored && PathComparison.AreEqual(stored, parent)
            ? Path.Combine(stored, Path.GetFileName(destination))
            : destination;

    internal static FileOperationResult ExecuteCrossVolumeMove(
        string displaySource,
        string displayDest,
        bool isDirectory,
        Action<FileOperationProgress> reportProgress,
        CancellationToken token,
        Action<CopySnapshot>? beforeVerificationHook = null,
        FileObjectId? expectedSource = null,
        MoveRemainder? remainder = null)
    {
        token.ThrowIfCancellationRequested();

        var sourceParent = PathComparison.GetParentPath(displaySource)!;
        var destParent = PathComparison.GetParentPath(displayDest)!;

        // Step 1: Perform full copy and publish before touching source.
        var copyExec = CopyEngine.ExecuteCopy(
            FileOperationKind.Move,
            displaySource,
            displayDest,
            reportProgress,
            token,
            captureSnapshot: true, expectedDirectory: isDirectory, expectedSource: expectedSource,
            validateScan: remainder is null ? null : remainder.CheckScan);

        if (!copyExec.Result.Succeeded || copyExec.Snapshot is null)
            return copyExec.Result;

        var snapshot = copyExec.Snapshot;
        beforeVerificationHook?.Invoke(snapshot);

        using var parents = new DirectoryGuard();
        var parentError = parents.HoldChain(sourceParent, out var currentParent);
        if (parentError != FileOperationErrorCode.None || !FileIdentity.SameId(snapshot.SourceParentId, currentParent))
        {
            // Only inspect the root through a safe parent chain, even if the parent itself changed.
            var invalidated = parentError == FileOperationErrorCode.None
                ? MoveSnapshotVerifier.IsSourceRootInvalidated(snapshot)
                : Win32ErrorMapper.IsMissing(parents.OpenError) || parentError == FileOperationErrorCode.UnsupportedReparsePoint;
            return StopBeforeRemoval(snapshot, displaySource, displayDest, sourceParent, destParent, sourceParent,
                MoveStopReason.SourceChanged, invalidatedSource: invalidated ? displaySource : null);
        }

        if (parents.HoldChain(destParent, expected: snapshot.DestinationParentId) != FileOperationErrorCode.None)
        {
            return StopBeforeRemoval(
                snapshot,
                displaySource,
                displayDest,
                sourceParent,
                destParent,
                destParent,
                MoveSnapshotVerifier.DestinationFailure(destParent, MoveStopReason.DestinationChanged));
        }

        var treeVerifyFailure = VerifySnapshotTrees(snapshot, displaySource, displayDest, sourceParent, destParent, reportProgress, token);
        if (treeVerifyFailure is not null)
            return treeVerifyFailure;

        return VerifyAndRemoveOriginals(snapshot, displaySource, displayDest, sourceParent, destParent,
            GetRefreshDestination(parents, destParent, displayDest), reportProgress, token);
    }

    private static FileOperationResult? VerifySnapshotTrees(
        CopySnapshot snapshot,
        string displaySource,
        string displayDest,
        string sourceParent,
        string destParent,
        Action<FileOperationProgress> reportProgress,
        CancellationToken token)
    {
        reportProgress(new FileOperationProgress(
            FileOperationKind.Move,
            FileOperationPhase.Verifying,
            IsIndeterminate: true,
            CanCancel: true));

        try
        {
            if (MoveSnapshotVerifier.FindMismatch(snapshot, destination: false, token, out var invalidated) is { } sourceMismatch)
                return StopBeforeRemoval(snapshot, displaySource, displayDest, sourceParent, destParent, sourceMismatch,
                    MoveStopReason.SourceChanged, invalidated);

            if (MoveSnapshotVerifier.FindMismatch(snapshot, destination: true, token, out _) is { } destMismatch)
            {
                return StopBeforeRemoval(
                    snapshot,
                    displaySource,
                    displayDest,
                    sourceParent,
                    destParent,
                    destMismatch,
                    MoveSnapshotVerifier.DestinationFailure(destMismatch, MoveStopReason.DestinationChanged));
            }

            return null;
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested)
        {
            return StopBeforeRemoval(snapshot, displaySource, displayDest, sourceParent, destParent, displaySource,
                reason: null, invalidatedSource: MoveSnapshotVerifier.IsSourceRootInvalidated(snapshot) ? displaySource : null);
        }
    }

    private static FileOperationResult VerifyAndRemoveOriginals(
        CopySnapshot snapshot,
        string displaySource,
        string displayDest,
        string sourceParent,
        string destParent,
        string refreshDestination,
        Action<FileOperationProgress> reportProgress,
        CancellationToken token)
    {
        // Allocate ONE reusable buffer pair lazily for the entire move operation (avoids LOH churn on small files).
        byte[]? srcBuf = null;
        byte[]? dstBuf = null;

        var totalRemovals = snapshot.Files.Count + snapshot.DirectoriesBottomUp.Count;
        var removedCount = 0;
        var remaining = new List<string>();
        var modifiedDirs = new HashSet<string>(StringComparer.OrdinalIgnoreCase) { sourceParent, destParent };
        var totalVerifyBytes = snapshot.Files.Sum(static f => f.Size);
        long verifiedBytesSoFar = 0;
        MoveStopReason? reason = null;
        var failed = false;
        var wasCancelled = false;
        string? invalidatedSource = null;
        var failurePhase = FileOperationPhase.Verifying;
        int? failureWin32 = null;
        string? stoppedPath = null;

        // Step 2 & 3: Verify each copied file on locked open handles (including ADS held open during deletion)
        // and delete the verified original handle directly.
        for (var i = 0; i < snapshot.Files.Count; i++)
        {
            var file = snapshot.Files[i];
            if (token.IsCancellationRequested)
            {
                failed = true;
                wasCancelled = true;
                failurePhase = FileOperationPhase.RemovingOriginals;
                stoppedPath = file.SourcePath;
                CollectRemaining(remaining, snapshot.Files, i, snapshot.DirectoriesBottomUp, 0);
                break;
            }

            if (file.Size > 0 && srcBuf is null)
            {
                srcBuf = new byte[VerifiedFileRemover.CompareBufferSize];
                dstBuf = new byte[VerifiedFileRemover.CompareBufferSize];
            }

            var verifyResult = VerifiedFileRemover.VerifyAndDelete(
                file,
                verifiedBytesSoFar,
                totalVerifyBytes,
                ref srcBuf,
                ref dstBuf,
                reportProgress,
                token,
                out var fileWin32,
                out invalidatedSource);

            if (verifyResult != VerifiedFileRemovalOutcome.Deleted)
            {
                failed = true;
                wasCancelled = verifyResult == VerifiedFileRemovalOutcome.Cancelled;
                failurePhase = verifyResult == VerifiedFileRemovalOutcome.RemovalFailed
                    ? FileOperationPhase.RemovingOriginals
                    : FileOperationPhase.Verifying;
                if (!wasCancelled)
                {
                    reason = MoveSnapshotVerifier.DestinationFailure(
                        file.DestinationPath,
                        verifyResult == VerifiedFileRemovalOutcome.RemovalFailed
                            ? MoveStopReason.VerifiedFileRemovalFailed
                            : MoveStopReason.VerificationFailed);
                }

                failureWin32 = fileWin32;
                stoppedPath = reason == MoveStopReason.DestinationMissing ? file.DestinationPath : file.SourcePath;
                CollectRemaining(remaining, snapshot.Files, i, snapshot.DirectoriesBottomUp, 0);
                break;
            }

            if (PathComparison.GetParentPath(file.SourcePath) is { } fileParent)
                modifiedDirs.Add(fileParent);

            verifiedBytesSoFar += file.Size;
            removedCount++;
            reportProgress(new FileOperationProgress(
                FileOperationKind.Move,
                FileOperationPhase.RemovingOriginals,
                Path.GetFileName(file.SourcePath),
                ItemsProcessed: removedCount,
                TotalItems: totalRemovals,
                IsIndeterminate: false,
                CanCancel: true));
        }

        // Step 4: Verify destination directory existence/identity and remove original directories bottom-up by handle.
        if (!failed)
        {
            for (var d = 0; d < snapshot.DirectoriesBottomUp.Count; d++)
            {
                var dir = snapshot.DirectoriesBottomUp[d];
                if (token.IsCancellationRequested)
                {
                    failed = true;
                    wasCancelled = true;
                    failurePhase = FileOperationPhase.RemovingOriginals;
                    stoppedPath = dir.SourcePath;
                    CollectRemaining(remaining, snapshot.Files, snapshot.Files.Count, snapshot.DirectoriesBottomUp, d);
                    break;
                }

                if (!VerifiedDirectoryRemover.VerifyAndDelete(dir, out var dirWin32, out invalidatedSource))
                {
                    failed = true;
                    failurePhase = FileOperationPhase.RemovingOriginals;
                    reason = MoveSnapshotVerifier.DestinationFailure(dir.DestinationPath, MoveStopReason.RemovalFailed);
                    failureWin32 = dirWin32;
                    stoppedPath = reason == MoveStopReason.DestinationMissing ? dir.DestinationPath : dir.SourcePath;
                    CollectRemaining(remaining, snapshot.Files, snapshot.Files.Count, snapshot.DirectoriesBottomUp, d);
                    break;
                }

                if (PathComparison.GetParentPath(dir.SourcePath) is { } dirParent)
                    modifiedDirs.Add(dirParent);

                removedCount++;
                reportProgress(new FileOperationProgress(
                    FileOperationKind.Move,
                    FileOperationPhase.RemovingOriginals,
                    Path.GetFileName(dir.SourcePath),
                    ItemsProcessed: removedCount,
                    TotalItems: totalRemovals,
                    IsIndeterminate: false,
                    CanCancel: true));
            }
        }

        if (failed)
        {
            return FileOperationResult.Failure(
                FileOperationKind.Move,
                FileOperationErrorCode.PartialCompletion,
                sourcePath: displaySource,
                targetPath: displayDest,
                refreshPlan: new OperationRefreshPlan(
                    [.. modifiedDirs],
                    SelectionKind: RefreshSelectionKind.PreserveCurrent,
                    DeletedPaths: snapshot.Files.Select(static file => file.SourcePath)
                        .Concat(snapshot.DirectoriesBottomUp.Select(static dir => dir.SourcePath))
                        .Take(removedCount).ToArray()),
                remainingPaths: remaining,
                deletedCount: removedCount,
                stoppedPath: stoppedPath,
                cancelled: wasCancelled,
                win32Error: failureWin32,
                failedPhase: failurePhase,
                sourceInvalidated: wasCancelled && MoveSnapshotVerifier.IsSourceRootInvalidated(snapshot))
                .WithInvalidatedSource(invalidatedSource, invalidatedSource == displaySource) with
            {
                MoveStopReason = reason,
                MoveRemainder = snapshot.SourceIsDirectory ? new MoveRemainder(snapshot, removedCount) : null
            };
        }

        return FileOperationResult.Success(
            FileOperationKind.Move,
            sourcePath: displaySource,
            targetPath: displayDest,
            refreshPlan: new OperationRefreshPlan(
                [sourceParent, destParent],
                SelectionKind: RefreshSelectionKind.KeepPositionAfterRemoval,
                RenamedPath: new PathRename(displaySource, refreshDestination)));
    }

    private static FileOperationResult StopBeforeRemoval(
        CopySnapshot snapshot,
        string displaySource,
        string displayDest,
        string sourceParent,
        string destParent,
        string stoppedPath,
        MoveStopReason? reason,
        string? invalidatedSource = null)
    {
        var originals = new List<string>();
        CollectRemaining(originals, snapshot.Files, 0, snapshot.DirectoriesBottomUp, 0);
        return FileOperationResult.Failure(
            FileOperationKind.Move,
            FileOperationErrorCode.PartialCompletion,
            sourcePath: displaySource,
            targetPath: displayDest,
            refreshPlan: new OperationRefreshPlan([sourceParent, destParent]),
            remainingPaths: originals,
            stoppedPath: stoppedPath,
            cancelled: reason is null,
            failedPhase: FileOperationPhase.Verifying)
            .WithInvalidatedSource(invalidatedSource, invalidatedSource == displaySource) with
        {
            MoveStopReason = reason,
            MoveRemainder = snapshot.SourceIsDirectory ? new MoveRemainder(snapshot, 0) : null
        };
    }

    private static void CollectRemaining(
        List<string> remaining,
        IReadOnlyList<CopiedFileRecord> files,
        int fileStartIndex,
        IReadOnlyList<CopiedDirectoryRecord> dirs,
        int dirStartIndex)
    {
        for (var i = fileStartIndex; i < files.Count; i++)
            remaining.Add(files[i].SourcePath);
        for (var d = dirStartIndex; d < dirs.Count; d++)
            remaining.Add(dirs[d].SourcePath);
    }
}

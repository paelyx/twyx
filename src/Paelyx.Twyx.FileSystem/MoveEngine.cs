using System.Runtime.InteropServices;
using Microsoft.Win32.SafeHandles;
using Paelyx.Twyx.Application.Navigation;
using Paelyx.Twyx.Application.Operations;

namespace Paelyx.Twyx.FileSystem;

internal static partial class MoveEngine
{
    private const int ErrorNotSameDevice = 17;
    private const int ErrorAccessDenied = 5;

    private const uint GenericRead = 0x80000000;
    private const uint DeleteAccess = 0x00010000;
    private const uint FileReadAttributes = 0x00000080;
    private const uint FileShareRead = 0x00000001;
    private const uint FileShareDelete = 0x00000004;
    private const uint OpenExisting = 3;
    private const uint FileFlagBackupSemantics = 0x02000000;
    private const uint FileFlagOpenReparsePoint = 0x00200000;
    private const uint FileFlagSequentialScan = 0x08000000;
    private const uint FileAttributeReadOnly = 0x00000001;
    private const uint FileAttributeDirectory = 0x00000010;
    private const uint FileAttributeReparsePoint = 0x00000400;

    private const int CompareBufferSize = 128 * 1024;

    public static FileOperationResult ExecuteMove(
        string sourcePath,
        string destinationPath,
        Action<FileOperationProgress> reportProgress,
        CancellationToken token)
    {
        token.ThrowIfCancellationRequested();

        var displaySource = Win32PathHelper.ToDisplayPath(sourcePath);
        var displayDest = Win32PathHelper.ToDisplayPath(destinationPath);

        var precheck = CopyEngine.ValidatePreconditions(FileOperationKind.Move, displaySource, displayDest, out var sourceInspection);
        if (precheck is not null)
            return precheck;

        token.ThrowIfCancellationRequested();

        var sourceParent = PathComparison.GetParentPath(displaySource)!;
        var destParent = PathComparison.GetParentPath(displayDest)!;

        // Check cancellation immediately before entering the indivisible MoveFileExW call.
        token.ThrowIfCancellationRequested();

        reportProgress(new FileOperationProgress(
            FileOperationKind.Move,
            FileOperationPhase.Moving,
            Path.GetFileName(displaySource),
            IsIndeterminate: true,
            CanCancel: false));

        var srcWin32 = Win32PathHelper.ToExtendedPath(displaySource);
        var dstWin32 = Win32PathHelper.ToExtendedPath(displayDest);

        // Attempt atomic same-volume move without overwrite or hidden copy.
        if (FileSystemOperations.MoveFileExW(srcWin32, dstWin32, dwFlags: 0))
        {
            return FileOperationResult.Success(
                FileOperationKind.Move,
                sourcePath: displaySource,
                targetPath: displayDest,
                refreshPlan: new OperationRefreshPlan(
                    [sourceParent, destParent],
                    SelectionKind: RefreshSelectionKind.KeepPositionAfterRemoval,
                    RenamedPath: new PathRename(displaySource, displayDest)));
        }

        var moveErr = Marshal.GetLastPInvokeError();
        if (moveErr != ErrorNotSameDevice)
            return FileSystemOperations.MapWin32Failure(FileOperationKind.Move, moveErr, displaySource, displayDest, FileOperationPhase.Moving);

        // Confirmed cross-volume boundary!
        return ExecuteCrossVolumeMove(displaySource, displayDest, sourceInspection.IsDirectory, reportProgress, token);
    }

    internal static FileOperationResult ExecuteCrossVolumeMove(
        string displaySource,
        string displayDest,
        bool isDirectory,
        Action<FileOperationProgress> reportProgress,
        CancellationToken token,
        Action<CopySnapshot>? beforeVerificationHook = null)
    {
        token.ThrowIfCancellationRequested();

        var sourceParent = PathComparison.GetParentPath(displaySource)!;
        var destParent = PathComparison.GetParentPath(displayDest)!;

        // Pre-check ReadOnly files, unsupported reparse points, and directory ADS BEFORE making any changes!
        var preScanErr = PreScanCrossVolumeSource(displaySource, isDirectory, token);
        if (preScanErr is not null)
            return preScanErr;

        // Step 1: Perform full F5 copy and publish copy before touching source.
        var copyExec = CopyEngine.ExecuteCopy(
            FileOperationKind.Move,
            displaySource,
            displayDest,
            reportProgress,
            token,
            captureSnapshot: true);

        if (!copyExec.Result.Succeeded || copyExec.Snapshot is null)
            return copyExec.Result;

        var snapshot = copyExec.Snapshot;
        beforeVerificationHook?.Invoke(snapshot);

        reportProgress(new FileOperationProgress(FileOperationKind.Move, FileOperationPhase.Verifying,
            IsIndeterminate: true, CanCancel: true));
        try
        {
            if (MoveSnapshotVerifier.FindMismatch(snapshot, destination: false, token) is { } sourceMismatch)
                return StopBeforeRemoval(sourceMismatch, MoveStopReason.SourceChanged);
            if (MoveSnapshotVerifier.FindMismatch(snapshot, destination: true, token) is { } destMismatch)
                return StopBeforeRemoval(destMismatch,
                    MoveSnapshotVerifier.DestinationFailure(destMismatch, MoveStopReason.DestinationChanged));
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested)
        {
            return StopBeforeRemoval(displaySource, null);
        }

        FileOperationResult StopBeforeRemoval(string path, MoveStopReason? reason)
        {
            var originals = new List<string>();
            CollectRemaining(originals, snapshot.Files, 0, snapshot.DirectoriesBottomUp, 0);
            return FileOperationResult.Failure(FileOperationKind.Move, FileOperationErrorCode.PartialCompletion,
                sourcePath: displaySource, targetPath: displayDest,
                refreshPlan: new OperationRefreshPlan([sourceParent, destParent]),
                remainingPaths: originals, stoppedPath: path, cancelled: reason is null,
                failedPhase: FileOperationPhase.Verifying) with { MoveStopReason = reason };
        }

        // Allocate ONE reusable buffer pair lazily for the entire move operation (avoids LOH churn on small files).
        byte[]? srcBuf = null;
        byte[]? dstBuf = null;

        // Step 2 & 3: Verify each copied file on locked open handles (including ADS held open during deletion)
        // and delete the verified original handle directly.
        var totalRemovals = snapshot.Files.Count + snapshot.DirectoriesBottomUp.Count;
        var removedCount = 0;
        var remaining = new List<string>();
        var modifiedDirs = new HashSet<string>(StringComparer.OrdinalIgnoreCase) { sourceParent, destParent };
        var deletedSubtrees = new List<string>();
        var totalVerifyBytes = snapshot.Files.Sum(static f => f.Size);
        long verifiedBytesSoFar = 0;
        MoveStopReason? reason = null;
        var failed = false;
        var wasCancelled = false;
        var failurePhase = FileOperationPhase.Verifying;
        int? failureWin32 = null;
        string? stoppedPath = null;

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
                srcBuf = new byte[CompareBufferSize];
                dstBuf = new byte[CompareBufferSize];
            }

            var verifyResult = VerifyAndDeleteSingleFile(
                file,
                verifiedBytesSoFar,
                totalVerifyBytes,
                ref srcBuf,
                ref dstBuf,
                reportProgress,
                token,
                out var fileWin32);

            if (verifyResult != VerifyDeleteOutcome.Deleted)
            {
                failed = true;
                wasCancelled = verifyResult == VerifyDeleteOutcome.Cancelled;
                failurePhase = FileOperationPhase.Verifying;
                if (!wasCancelled)
                    reason = MoveSnapshotVerifier.DestinationFailure(file.DestinationPath,
                        verifyResult == VerifyDeleteOutcome.RemovalFailed ? MoveStopReason.VerifiedFileRemovalFailed : MoveStopReason.VerificationFailed);
                if (verifyResult == VerifyDeleteOutcome.RemovalFailed)
                    failurePhase = FileOperationPhase.RemovingOriginals;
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

                if (!VerifyAndDeleteSingleDirectory(dir, out var dirWin32))
                {
                    failed = true;
                    failurePhase = FileOperationPhase.RemovingOriginals;
                    reason = MoveSnapshotVerifier.DestinationFailure(dir.DestinationPath, MoveStopReason.RemovalFailed);
                    failureWin32 = dirWin32;
                    stoppedPath = reason == MoveStopReason.DestinationMissing ? dir.DestinationPath : dir.SourcePath;
                    CollectRemaining(remaining, snapshot.Files, snapshot.Files.Count, snapshot.DirectoriesBottomUp, d);
                    break;
                }

                deletedSubtrees.Add(dir.SourcePath);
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
                    DeletedPaths: deletedSubtrees.Count > 0 ? deletedSubtrees : null),
                remainingPaths: remaining,
                deletedCount: removedCount,
                stoppedPath: stoppedPath,
                cancelled: wasCancelled,
                win32Error: failureWin32,
                failedPhase: failurePhase) with { MoveStopReason = reason };
        }

        return FileOperationResult.Success(
            FileOperationKind.Move,
            sourcePath: displaySource,
            targetPath: displayDest,
            refreshPlan: new OperationRefreshPlan(
                [sourceParent, destParent],
                SelectionKind: RefreshSelectionKind.KeepPositionAfterRemoval,
                RenamedPath: new PathRename(displaySource, displayDest)));
    }

    private static bool VerifyAndDeleteSingleDirectory(CopiedDirectoryRecord dir, out int? win32Error)
    {
        win32Error = null;

        // Verify copied directory still exists and keeps its expected FileObjectId!
        if (!FileIdentity.TryGet(dir.DestinationPath, out var currentDstId) ||
            !FileIdentity.SameId(currentDstId, dir.DestinationId) ||
            (currentDstId.Attributes & FileAttributeDirectory) == 0)
        {
            return false;
        }

        // Verify original directory has no alternate data streams before removing.
        var dirStreams = StreamInspector.EnumerateAlternateDataStreams(dir.SourcePath);
        if (dirStreams.Status == StreamEnumerationStatus.Error ||
            (dirStreams.Status == StreamEnumerationStatus.Ok && dirStreams.AlternateStreams.Count > 0))
        {
            win32Error = dirStreams.Win32Error == 0 ? null : dirStreams.Win32Error;
            return false;
        }

        var extendedSrc = Win32PathHelper.ToExtendedPath(dir.SourcePath);
        using var srcHandle = CreateFileW(
            extendedSrc,
            DeleteAccess | FileReadAttributes,
            FileShareRead,
            0,
            OpenExisting,
            FileFlagBackupSemantics | FileFlagOpenReparsePoint,
            0);

        if (srcHandle.IsInvalid)
        {
            win32Error = Marshal.GetLastPInvokeError();
            return false;
        }

        if (!FileIdentity.TryGetFromHandle(srcHandle, out var currentSrcId) ||
            !FileIdentity.SameId(currentSrcId, dir.SourceId) ||
            (currentSrcId.Attributes & FileAttributeDirectory) == 0 ||
            (currentSrcId.Attributes & FileAttributeReparsePoint) != 0)
        {
            return false;
        }

        // FileDispositionInfo on a directory only succeeds if it is empty and deletes the verified inode!
        if (!FileIdentity.TryMarkForDeletion(srcHandle, out var delErr))
        {
            win32Error = delErr;
            return false;
        }

        return true;
    }

    private static VerifyDeleteOutcome VerifyAndDeleteSingleFile(
        CopiedFileRecord record,
        long verifiedBytesBefore,
        long totalVerifyBytes,
        ref byte[]? srcBuf,
        ref byte[]? dstBuf,
        Action<FileOperationProgress> reportProgress,
        CancellationToken token,
        out int? win32Error)
    {
        win32Error = null;
        var srcWin32 = Win32PathHelper.ToExtendedPath(record.SourcePath);
        var dstWin32 = Win32PathHelper.ToExtendedPath(record.DestinationPath);

        // Open BOTH primary data stream handles with FILE_SHARE_READ only:
        // prevents writers and rename/delete substitution while verifying and deleting.
        using var srcHandle = CreateFileW(
            srcWin32,
            GenericRead | DeleteAccess,
            FileShareRead,
            0,
            OpenExisting,
            FileFlagOpenReparsePoint | FileFlagSequentialScan,
            0);

        if (srcHandle.IsInvalid)
        {
            win32Error = Marshal.GetLastPInvokeError();
            return VerifyDeleteOutcome.Failed;
        }

        using var dstHandle = CreateFileW(
            dstWin32,
            GenericRead,
            FileShareRead,
            0,
            OpenExisting,
            FileFlagOpenReparsePoint | FileFlagSequentialScan,
            0);

        if (dstHandle.IsInvalid)
        {
            win32Error = Marshal.GetLastPInvokeError();
            return VerifyDeleteOutcome.Failed;
        }

        // Verify both handles still refer to the exact same object IDs captured at copy time!
        if (!FileIdentity.TryGetFromHandle(srcHandle, out var currentSrcId) ||
            !FileIdentity.SameId(currentSrcId, record.SourceId) ||
            (currentSrcId.Attributes & FileAttributeReadOnly) != 0)
        {
            return VerifyDeleteOutcome.Failed;
        }

        if (!FileIdentity.TryGetFromHandle(dstHandle, out var currentDstId) ||
            !FileIdentity.SameId(currentDstId, record.DestinationId))
        {
            return VerifyDeleteOutcome.Failed;
        }

        if (!GetFileSizeEx(srcHandle, out var srcSize) ||
            !GetFileSizeEx(dstHandle, out var dstSize) ||
            srcSize != record.Size ||
            dstSize != record.Size)
        {
            return VerifyDeleteOutcome.Failed;
        }

        // Full byte-for-byte comparison on the two open handles (zero allocation for empty files!).
        if (srcSize > 0)
        {
            srcBuf ??= new byte[CompareBufferSize];
            dstBuf ??= new byte[CompareBufferSize];

            var fileName = Path.GetFileName(record.SourcePath);
            var compareStatus = CompareOpenHandles(
                srcHandle,
                dstHandle,
                srcBuf,
                dstBuf,
                fileName,
                verifiedBytesBefore,
                totalVerifyBytes,
                reportProgress,
                token);

            if (compareStatus == CompareOutcome.Cancelled)
                return VerifyDeleteOutcome.Cancelled;

            if (compareStatus != CompareOutcome.Equal)
                return VerifyDeleteOutcome.Failed;
        }

        // Verify Alternate Data Streams AND keep all verified ADS handles open (blocking writes!)
        // until AFTER SetFileInformationByHandle(FileDispositionInfo) marks the source for deletion!
        var heldStreamHandles = new List<SafeFileHandle>();
        try
        {
            var adsStatus = VerifyAndLockAlternateDataStreams(
                record.SourcePath,
                record.DestinationPath,
                srcWin32,
                dstWin32,
                ref srcBuf,
                ref dstBuf,
                heldStreamHandles,
                token,
                out var adsWin32);

            if (adsStatus == CompareOutcome.Cancelled)
                return VerifyDeleteOutcome.Cancelled;

            if (adsStatus != CompareOutcome.Equal)
            {
                win32Error = adsWin32;
                return VerifyDeleteOutcome.Failed;
            }

            if (token.IsCancellationRequested)
                return VerifyDeleteOutcome.Cancelled;

            // Delete the verified open source handle directly (zero path re-lookup!).
            if (!FileIdentity.TryMarkForDeletion(srcHandle, out var delErr))
            {
                win32Error = delErr;
                return VerifyDeleteOutcome.RemovalFailed;
            }

            return VerifyDeleteOutcome.Deleted;
        }
        finally
        {
            foreach (var h in heldStreamHandles)
                h.Dispose();
        }
    }

    internal static CompareOutcome CompareStreamSets(
        StreamEnumerationResult srcStreams,
        StreamEnumerationResult dstStreams,
        out int? win32Error)
    {
        win32Error = null;

        // Any actual enumeration error MUST preserve the original!
        if (srcStreams.Status == StreamEnumerationStatus.Error)
        {
            win32Error = srcStreams.Win32Error;
            return CompareOutcome.Different;
        }

        if (dstStreams.Status == StreamEnumerationStatus.Error)
        {
            win32Error = dstStreams.Win32Error;
            return CompareOutcome.Different;
        }

        if (srcStreams.Status == StreamEnumerationStatus.UnsupportedByFileSystem &&
            dstStreams.Status == StreamEnumerationStatus.UnsupportedByFileSystem)
        {
            return CompareOutcome.Equal;
        }

        if (srcStreams.Status == StreamEnumerationStatus.UnsupportedByFileSystem)
            return dstStreams.AlternateStreams.Count == 0 ? CompareOutcome.Equal : CompareOutcome.Different;

        if (dstStreams.Status == StreamEnumerationStatus.UnsupportedByFileSystem)
            return srcStreams.AlternateStreams.Count == 0 ? CompareOutcome.Equal : CompareOutcome.Different;

        if (srcStreams.AlternateStreams.Count != dstStreams.AlternateStreams.Count)
            return CompareOutcome.Different;

        foreach (var (name, size) in srcStreams.AlternateStreams)
        {
            if (!dstStreams.AlternateStreams.TryGetValue(name, out var dstSize) || dstSize != size)
                return CompareOutcome.Different;
        }

        return CompareOutcome.Equal;
    }

    private static CompareOutcome VerifyAndLockAlternateDataStreams(
        string displaySource,
        string displayDest,
        string srcWin32,
        string dstWin32,
        ref byte[]? srcBuf,
        ref byte[]? dstBuf,
        List<SafeFileHandle> heldHandles,
        CancellationToken token,
        out int? win32Error)
    {
        var srcStreams = StreamInspector.EnumerateAlternateDataStreams(displaySource);
        var dstStreams = StreamInspector.EnumerateAlternateDataStreams(displayDest);

        var setOutcome = CompareStreamSets(srcStreams, dstStreams, out win32Error);
        if (setOutcome != CompareOutcome.Equal)
            return setOutcome;

        if (srcStreams.AlternateStreams.Count == 0)
            return CompareOutcome.Equal;

        foreach (var (streamName, streamSize) in srcStreams.AlternateStreams)
        {
            if (token.IsCancellationRequested)
                return CompareOutcome.Cancelled;

            // Open with FILE_SHARE_READ | FILE_SHARE_DELETE on source (shares with our own DeleteAccess on srcHandle,
            // while still blocking any external writer via absent FILE_SHARE_WRITE!).
            var srcAds = CreateFileW(srcWin32 + streamName, GenericRead, FileShareRead | FileShareDelete, 0, OpenExisting, FileFlagSequentialScan, 0);
            if (srcAds.IsInvalid)
            {
                win32Error = Marshal.GetLastPInvokeError();
                srcAds.Dispose();
                return CompareOutcome.Different;
            }

            heldHandles.Add(srcAds);

            var dstAds = CreateFileW(dstWin32 + streamName, GenericRead, FileShareRead, 0, OpenExisting, FileFlagSequentialScan, 0);
            if (dstAds.IsInvalid)
            {
                win32Error = Marshal.GetLastPInvokeError();
                dstAds.Dispose();
                return CompareOutcome.Different;
            }

            heldHandles.Add(dstAds);

            if (!GetFileSizeEx(srcAds, out var actualSrcAdsSize) ||
                !GetFileSizeEx(dstAds, out var actualDstAdsSize) ||
                actualSrcAdsSize != streamSize ||
                actualDstAdsSize != streamSize)
            {
                return CompareOutcome.Different;
            }

            if (streamSize > 0)
            {
                srcBuf ??= new byte[CompareBufferSize];
                dstBuf ??= new byte[CompareBufferSize];

                var status = CompareOpenHandles(srcAds, dstAds, srcBuf, dstBuf, streamName, 0, 0, _ => { }, token);
                if (status != CompareOutcome.Equal)
                    return status;
            }
        }

        // Re-enumerate streams after all known streams are locked to ensure no new ADS appeared concurrently.
        var recheck = StreamInspector.EnumerateAlternateDataStreams(displaySource);
        if (recheck.Status != StreamEnumerationStatus.Ok ||
            recheck.AlternateStreams.Count != srcStreams.AlternateStreams.Count)
        {
            return CompareOutcome.Different;
        }

        return CompareOutcome.Equal;
    }

    private static CompareOutcome CompareOpenHandles(
        SafeFileHandle srcHandle,
        SafeFileHandle dstHandle,
        byte[] srcBuf,
        byte[] dstBuf,
        string itemName,
        long verifiedBytesBefore,
        long totalVerifyBytes,
        Action<FileOperationProgress> reportProgress,
        CancellationToken token)
    {
        long compared = 0;

        while (true)
        {
            if (token.IsCancellationRequested)
                return CompareOutcome.Cancelled;

            if (!ReadAllChunk(srcHandle, srcBuf, out var srcRead) ||
                !ReadAllChunk(dstHandle, dstBuf, out var dstRead))
                return CompareOutcome.Different;

            if (srcRead != dstRead)
                return CompareOutcome.Different;

            if (srcRead == 0)
                return CompareOutcome.Equal;

            if (!srcBuf.AsSpan(0, srcRead).SequenceEqual(dstBuf.AsSpan(0, dstRead)))
                return CompareOutcome.Different;

            compared += srcRead;
            if (totalVerifyBytes > 0)
            {
                reportProgress(new FileOperationProgress(
                    FileOperationKind.Move,
                    FileOperationPhase.Verifying,
                    itemName,
                    BytesProcessed: verifiedBytesBefore + compared,
                    TotalBytes: totalVerifyBytes,
                    IsIndeterminate: false,
                    CanCancel: true));
            }
        }
    }

    private static FileOperationResult? PreScanCrossVolumeSource(
        string displaySource,
        bool isDirectory,
        CancellationToken token)
    {
        if (!isDirectory)
        {
            var info = ReparsePointInspector.Inspect(displaySource);
            if (info.IsReadOnly)
            {
                return FileOperationResult.Failure(
                    FileOperationKind.Move,
                    FileOperationErrorCode.ReadOnlyProtected,
                    sourcePath: displaySource,
                    failedPhase: FileOperationPhase.Scanning);
            }

            return null;
        }

        var queue = new Queue<string>();
        queue.Enqueue(displaySource);
        while (queue.Count > 0)
        {
            token.ThrowIfCancellationRequested();
            var current = queue.Dequeue();

            // Reject directories with Alternate Data Streams until directory ADS copying is supported.
            var dirStreams = StreamInspector.EnumerateAlternateDataStreams(current);
            if (dirStreams.Status == StreamEnumerationStatus.Error)
            {
                return FileSystemOperations.MapWin32Failure(FileOperationKind.Move, dirStreams.Win32Error, current, null, FileOperationPhase.Scanning);
            }

            if (dirStreams.Status == StreamEnumerationStatus.Ok && dirStreams.AlternateStreams.Count > 0)
            {
                return FileOperationResult.Failure(
                    FileOperationKind.Move,
                    FileOperationErrorCode.UnsupportedDirectoryStreams,
                    sourcePath: current,
                    failedPhase: FileOperationPhase.Scanning);
            }

            FileOperationResult? entryError = null;
            var enumErr = Win32DirectoryEnumerator.Enumerate(current, data =>
            {
                var name = data.GetFileName();
                var fullChild = Path.Combine(current, name);

                if ((data.dwFileAttributes & FileAttributeReparsePoint) != 0 &&
                    !ReparsePointInspector.IsSupportedTransparentReparseTag(data.dwReserved0))
                {
                    entryError = FileOperationResult.Failure(
                        FileOperationKind.Move,
                        FileOperationErrorCode.UnsupportedReparsePoint,
                        sourcePath: fullChild,
                        failedPhase: FileOperationPhase.Scanning);
                    return false;
                }

                if ((data.dwFileAttributes & FileAttributeDirectory) != 0)
                {
                    queue.Enqueue(fullChild);
                }
                else if ((data.dwFileAttributes & FileAttributeReadOnly) != 0)
                {
                    entryError = FileOperationResult.Failure(
                        FileOperationKind.Move,
                        FileOperationErrorCode.ReadOnlyProtected,
                        sourcePath: fullChild,
                        failedPhase: FileOperationPhase.Scanning);
                    return false;
                }

                return true;
            }, token);

            if (entryError is not null)
                return entryError;

            if (enumErr != 0)
                return FileSystemOperations.MapWin32Failure(FileOperationKind.Move, enumErr, current, null, FileOperationPhase.Scanning);
        }

        return null;
    }

    private static bool ReadAllChunk(SafeFileHandle handle, byte[] buffer, out int totalRead)
    {
        totalRead = 0;
        while (totalRead < buffer.Length)
        {
            if (!ReadFile(handle, ref buffer[totalRead], (uint)(buffer.Length - totalRead), out var bytesRead, 0))
                return false;

            if (bytesRead == 0)
                break;

            totalRead += (int)bytesRead;
        }

        return true;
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

    internal enum CompareOutcome { Equal, Different, Cancelled }
    private enum VerifyDeleteOutcome { Deleted, Failed, RemovalFailed, Cancelled }

    [LibraryImport("kernel32.dll", StringMarshalling = StringMarshalling.Utf16, SetLastError = true)]
    private static partial SafeFileHandle CreateFileW(
        string lpFileName,
        uint dwDesiredAccess,
        uint dwShareMode,
        nint lpSecurityAttributes,
        uint dwCreationDisposition,
        uint dwFlagsAndAttributes,
        nint hTemplateFile);

    [LibraryImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool GetFileSizeEx(SafeFileHandle hFile, out long lpFileSize);

    [LibraryImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool ReadFile(
        SafeFileHandle hFile,
        ref byte lpBuffer,
        uint nNumberOfBytesToRead,
        out uint lpNumberOfBytesRead,
        nint lpOverlapped);
}

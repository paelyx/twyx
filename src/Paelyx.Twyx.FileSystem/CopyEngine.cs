using System.Diagnostics;
using System.Runtime.InteropServices;
using Microsoft.Win32.SafeHandles;
using Paelyx.Twyx.Application.Navigation;
using Paelyx.Twyx.Application.Operations;

namespace Paelyx.Twyx.FileSystem;

internal static partial class CopyEngine
{
    private const uint CopyFileFailIfExists = 0x00000001;
    private const uint ProgressContinue = 0;
    private const uint ProgressCancel = 1;

    private const int ErrorAccessDenied = 5;
    private const int ErrorFileExists = 80;
    private const int ErrorAlreadyExists = 183;
    private const int ErrorRequestAborted = 1235;

    private const uint FileAttributeReadOnly = 0x00000001;
    private const uint FileAttributeDirectory = 0x00000010;
    private const uint FileAttributeReparsePoint = 0x00000400;

    private const uint DeleteAccess = 0x00010000;
    private const uint FileReadAttributes = 0x00000080;
    private const uint FileWriteAttributes = 0x00000100;
    private const uint FileShareRead = 0x00000001;
    private const uint OpenExisting = 3;
    private const uint FileFlagBackupSemantics = 0x02000000;
    private const uint FileFlagOpenReparsePoint = 0x00200000;

    public static CopyExecutionResult ExecuteCopy(
        FileOperationKind kind,
        string sourcePath,
        string destinationPath,
        Action<FileOperationProgress> reportProgress,
        CancellationToken token,
        bool captureSnapshot = false,
        Action<string>? beforeCleanupHookForTest = null)
    {
        var displaySource = Win32PathHelper.ToDisplayPath(sourcePath);
        var displayDest = Win32PathHelper.ToDisplayPath(destinationPath);

        var precheck = ValidatePreconditions(kind, displaySource, displayDest, out var sourceInspection);
        if (precheck is not null)
            return new CopyExecutionResult(precheck, null);

        var destParent = PathComparison.GetParentPath(displayDest)!;

        // 1. Scan source tree (including empty directories), rejecting unsupported reparse points before writing.
        reportProgress(new FileOperationProgress(kind, FileOperationPhase.Scanning, IsIndeterminate: true, CanCancel: true));

        var scan = ScanSource(kind, displaySource, sourceInspection.IsDirectory, reportProgress, token);
        if (scan.Error is not null)
            return new CopyExecutionResult(scan.Error, null);

        // 2. Stage copy next to destination with short unique name (~twyx-<random>.tmp).
        // Track ONLY objects actually created by Twyx along with their verified FileObjectId.
        var ownedTracker = new OwnedStagingTracker();
        var (stagingPath, createErr) = AllocateStagingRoot(
            kind, destParent, sourceInspection.IsDirectory, displaySource, displayDest, ownedTracker);
        if (createErr is not null || stagingPath is null)
            return new CopyExecutionResult(createErr!, null);

        var copiedFiles = captureSnapshot ? new List<CopiedFileRecord>(scan.Files.Count) : null;
        var copiedDirs = captureSnapshot ? new List<CopiedDirectoryRecord>(scan.Directories.Count) : null;
        var stopwatch = Stopwatch.StartNew();
        long completedBytes = 0;
        var completedItems = 0;
        var totalBytes = scan.TotalBytes;
        var totalItems = Math.Max(1, scan.Files.Count + scan.Directories.Count);

        try
        {
            if (!sourceInspection.IsDirectory)
            {
                var file = scan.Files[0];
                var copyErr = CopySingleFile(
                    kind,
                    file.FullPath,
                    stagingPath,
                    file.Name,
                    completedBytes,
                    totalBytes,
                    completedItems,
                    totalItems,
                    stopwatch,
                    reportProgress,
                    ownedTracker,
                    token,
                    out var createdDstId);

                if (copyErr is not null)
                    return CleanupAndFail(copyErr, stagingPath, ownedTracker, beforeCleanupHookForTest);

                if (captureSnapshot)
                {
                    if (createdDstId is null && !FileIdentity.TryGet(stagingPath, out var queriedId))
                    {
                        var idErr = FileOperationResult.Failure(
                            kind,
                            FileOperationErrorCode.IoError,
                            sourcePath: displaySource,
                            targetPath: displayDest,
                            failedPhase: FileOperationPhase.Copying);
                        return CleanupAndFail(idErr, stagingPath, ownedTracker, beforeCleanupHookForTest);
                    }
                    else
                    {
                        var finalDstId = createdDstId ?? (FileIdentity.TryGet(stagingPath, out var q) ? q : default);
                        copiedFiles!.Add(new CopiedFileRecord(
                            file.FullPath,
                            "",
                            displayDest,
                            file.Size,
                            file.LastWriteTimeUtc,
                            file.Id,
                            finalDstId));
                    }
                }
            }
            else
            {
                // Record root staging directory for snapshot (its FileObjectId is preserved on same-volume MoveFileExW publish).
                if (captureSnapshot && ownedTracker.RootDirectoryId is { } rootDestId)
                {
                    var rootSrc = scan.Directories[0];
                    copiedDirs!.Add(new CopiedDirectoryRecord(
                        rootSrc.FullPath,
                        displayDest,
                        rootSrc.Id,
                        rootDestId,
                        rootSrc.Depth));
                }

                // Create all subdirectories explicitly via CreateDirectoryW (no silent nested creation) and track every ID.
                foreach (var dir in scan.Directories)
                {
                    token.ThrowIfCancellationRequested();
                    if (dir.RelativePath.Length == 0)
                        continue;

                    var stagedDir = Path.Combine(stagingPath, dir.RelativePath);
                    var stagedDirWin32 = Win32PathHelper.ToExtendedPath(stagedDir);
                    if (!CreateDirectoryW(stagedDirWin32, 0))
                    {
                        var err = Marshal.GetLastPInvokeError();
                        var mapped = FileSystemOperations.MapWin32Failure(kind, err, dir.FullPath, stagedDir, FileOperationPhase.Copying);
                        return CleanupAndFail(mapped, stagingPath, ownedTracker, beforeCleanupHookForTest);
                    }

                    if (!FileIdentity.TryGet(stagedDir, out var createdDirId))
                    {
                        var err = Marshal.GetLastPInvokeError();
                        var mapped = FileSystemOperations.MapWin32Failure(kind, err == 0 ? ErrorAccessDenied : err, dir.FullPath, stagedDir, FileOperationPhase.Copying);
                        return CleanupAndFail(mapped, stagingPath, ownedTracker, beforeCleanupHookForTest);
                    }

                    ownedTracker.RecordCreated(stagedDir, createdDirId, isDirectory: true);

                    if (captureSnapshot)
                    {
                        copiedDirs!.Add(new CopiedDirectoryRecord(
                            dir.FullPath,
                            Path.Combine(displayDest, dir.RelativePath),
                            dir.Id,
                            createdDirId,
                            dir.Depth));
                    }

                    completedItems++;
                    if (totalBytes == 0)
                    {
                        reportProgress(new FileOperationProgress(
                            kind,
                            FileOperationPhase.Copying,
                            dir.Name,
                            0,
                            0,
                            completedItems,
                            totalItems,
                            IsIndeterminate: false,
                            CanCancel: true));
                    }
                }

                // Copy each file via CopyFileExW with COPY_FILE_FAIL_IF_EXISTS.
                foreach (var file in scan.Files)
                {
                    token.ThrowIfCancellationRequested();
                    var stagedFile = Path.Combine(stagingPath, file.RelativePath);
                    var copyErr = CopySingleFile(
                        kind,
                        file.FullPath,
                        stagedFile,
                        file.Name,
                        completedBytes,
                        totalBytes,
                        completedItems,
                        totalItems,
                        stopwatch,
                        reportProgress,
                        ownedTracker,
                        token,
                        out var createdFileId);

                    if (copyErr is not null)
                        return CleanupAndFail(copyErr, stagingPath, ownedTracker, beforeCleanupHookForTest);

                    completedBytes += file.Size;
                    completedItems++;

                    if (captureSnapshot)
                    {
                        FileObjectId dstId;
                        if (createdFileId is { } captured)
                        {
                            dstId = captured;
                        }
                        else if (!FileIdentity.TryGet(stagedFile, out dstId))
                        {
                            var idErr = FileOperationResult.Failure(
                                kind,
                                FileOperationErrorCode.IoError,
                                sourcePath: displaySource,
                                targetPath: displayDest,
                                failedPhase: FileOperationPhase.Copying);
                            return CleanupAndFail(idErr, stagingPath, ownedTracker, beforeCleanupHookForTest);
                        }

                        copiedFiles!.Add(new CopiedFileRecord(
                            file.FullPath,
                            file.RelativePath,
                            Path.Combine(displayDest, file.RelativePath),
                            file.Size,
                            file.LastWriteTimeUtc,
                            file.Id,
                            dstId));
                    }
                }
            }

            if (token.IsCancellationRequested)
            {
                var cancelResult = FileOperationResult.Failure(
                    kind,
                    FileOperationErrorCode.Cancelled,
                    sourcePath: displaySource,
                    targetPath: displayDest,
                    cancelled: true,
                    failedPhase: FileOperationPhase.Copying);
                return CleanupAndFail(cancelResult, stagingPath, ownedTracker, beforeCleanupHookForTest);
            }

            // 3. Publish staging object to final destination atomically without overwrite!
            var stagingWin32 = Win32PathHelper.ToExtendedPath(stagingPath);
            var destWin32 = Win32PathHelper.ToExtendedPath(displayDest);

            if (ReparsePointInspector.Inspect(displayDest).Exists)
            {
                var existsErr = FileOperationResult.Failure(
                    kind,
                    FileOperationErrorCode.NameAlreadyExists,
                    sourcePath: displaySource,
                    targetPath: displayDest,
                    failedPhase: FileOperationPhase.Copying);
                return CleanupAndFail(existsErr, stagingPath, ownedTracker, beforeCleanupHookForTest);
            }

            if (!FileSystemOperations.MoveFileExW(stagingWin32, destWin32, dwFlags: 0))
            {
                var publishErr = Marshal.GetLastPInvokeError();
                var mapped = FileSystemOperations.MapWin32Failure(kind, publishErr, displaySource, displayDest, FileOperationPhase.Copying);
                return CleanupAndFail(mapped, stagingPath, ownedTracker, beforeCleanupHookForTest);
            }

            CopySnapshot? snapshot = null;
            if (captureSnapshot)
            {
                var dirsBottomUp = copiedDirs!
                    .OrderByDescending(static d => d.Depth)
                    .ToList();

                snapshot = new CopySnapshot(
                    sourceInspection.IsDirectory,
                    displaySource,
                    displayDest,
                    dirsBottomUp,
                    copiedFiles!);
            }

            var success = FileOperationResult.Success(
                kind,
                sourcePath: displaySource,
                targetPath: displayDest,
                refreshPlan: new OperationRefreshPlan(
                    [destParent],
                    SelectionKind: RefreshSelectionKind.PreserveCurrent));

            return new CopyExecutionResult(success, snapshot);
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested)
        {
            var cancelResult = FileOperationResult.Failure(
                kind,
                FileOperationErrorCode.Cancelled,
                sourcePath: displaySource,
                targetPath: displayDest,
                cancelled: true,
                failedPhase: FileOperationPhase.Copying);
            return CleanupAndFail(cancelResult, stagingPath, ownedTracker, beforeCleanupHookForTest);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            var code = ex is UnauthorizedAccessException
                ? FileOperationErrorCode.AccessDenied
                : FileOperationErrorCode.IoError;
            var failResult = FileOperationResult.Failure(
                kind,
                code,
                sourcePath: displaySource,
                targetPath: displayDest,
                win32Error: ex.HResult & 0xFFFF,
                failedPhase: FileOperationPhase.Copying);
            return CleanupAndFail(failResult, stagingPath, ownedTracker, beforeCleanupHookForTest);
        }
    }

    internal static FileOperationResult? ValidatePreconditions(
        FileOperationKind kind,
        string displaySource,
        string displayDest,
        out PathInspection sourceInspection)
    {
        sourceInspection = ReparsePointInspector.Inspect(displaySource);
        if (!sourceInspection.Exists)
        {
            return FileOperationResult.Failure(
                kind,
                sourceInspection.Win32Error == ErrorAccessDenied
                    ? FileOperationErrorCode.AccessDenied
                    : FileOperationErrorCode.NotFound,
                sourcePath: displaySource,
                targetPath: displayDest,
                win32Error: sourceInspection.Win32Error);
        }

        if (sourceInspection.IsUnsupportedReparsePoint)
        {
            return FileOperationResult.Failure(
                kind,
                FileOperationErrorCode.UnsupportedReparsePoint,
                sourcePath: displaySource,
                targetPath: displayDest);
        }

        var destParent = PathComparison.GetParentPath(displayDest);
        if (string.IsNullOrEmpty(destParent))
        {
            return FileOperationResult.Failure(
                kind,
                FileOperationErrorCode.InvalidPath,
                sourcePath: displaySource,
                targetPath: displayDest);
        }

        var parentInspection = ReparsePointInspector.Inspect(destParent);
        if (!parentInspection.Exists || !parentInspection.IsDirectory)
        {
            return FileOperationResult.Failure(
                kind,
                FileOperationErrorCode.ParentNotFound,
                sourcePath: displaySource,
                targetPath: displayDest);
        }

        if (PathComparison.AreEqual(displaySource, displayDest) ||
            FileIdentity.AreSameObject(displaySource, displayDest))
        {
            return FileOperationResult.Failure(
                kind,
                FileOperationErrorCode.SameObject,
                sourcePath: displaySource,
                targetPath: displayDest);
        }

        if (sourceInspection.IsDirectory)
        {
            if (PathComparison.IsSameOrDescendant(displayDest, displaySource) ||
                IsDestinationInsideSourceByIdentity(displaySource, destParent))
            {
                return FileOperationResult.Failure(
                    kind,
                    FileOperationErrorCode.DestinationInsideSource,
                    sourcePath: displaySource,
                    targetPath: displayDest);
            }
        }

        var destInspection = ReparsePointInspector.Inspect(displayDest);
        if (destInspection.Exists)
        {
            return FileOperationResult.Failure(
                kind,
                FileOperationErrorCode.NameAlreadyExists,
                sourcePath: displaySource,
                targetPath: displayDest);
        }

        return null;
    }

    private static bool IsDestinationInsideSourceByIdentity(string sourceDir, string destParent)
    {
        if (!FileIdentity.TryGet(sourceDir, out var sourceId))
            return false;

        var current = destParent;
        while (!string.IsNullOrEmpty(current))
        {
            if (FileIdentity.TryGet(current, out var candidateId) &&
                FileIdentity.SameId(candidateId, sourceId))
            {
                return true;
            }

            var next = PathComparison.GetParentPath(current);
            if (next is null || PathComparison.AreEqual(next, current))
                break;
            current = next;
        }

        return false;
    }

    private static ScanResult ScanSource(
        FileOperationKind kind,
        string displaySource,
        bool isDirectory,
        Action<FileOperationProgress> reportProgress,
        CancellationToken token)
    {
        var files = new List<ScannedFile>();
        var dirs = new List<ScannedDir>();
        long totalBytes = 0;

        if (!isDirectory)
        {
            token.ThrowIfCancellationRequested();
            if (!TryInspectFileMetadata(displaySource, out var size, out var lastWrite, out var id, out var isRo, out var metaErr))
            {
                return ScanResult.Failed(FileSystemOperations.MapWin32Failure(kind, metaErr, displaySource, null, FileOperationPhase.Scanning));
            }

            files.Add(new ScannedFile(displaySource, "", Path.GetFileName(displaySource), size, lastWrite, id, isRo));
            return new ScanResult(files, dirs, size, null);
        }

        if (!FileIdentity.TryGet(displaySource, out var rootId))
        {
            var err = Marshal.GetLastPInvokeError();
            return ScanResult.Failed(FileSystemOperations.MapWin32Failure(kind, err == 0 ? ErrorAccessDenied : err, displaySource, null, FileOperationPhase.Scanning));
        }

        var queue = new Queue<(string FullPath, string RelativePath, int Depth)>();
        dirs.Add(new ScannedDir(displaySource, "", Path.GetFileName(Path.TrimEndingDirectorySeparator(displaySource)), 0, rootId));
        queue.Enqueue((displaySource, "", 0));

        while (queue.Count > 0)
        {
            token.ThrowIfCancellationRequested();
            var (currentDir, currentRel, depth) = queue.Dequeue();
            FileOperationResult? entryError = null;

            var enumErr = Win32DirectoryEnumerator.Enumerate(currentDir, data =>
            {
                var name = data.GetFileName();
                var fullChild = Path.Combine(currentDir, name);
                var relChild = currentRel.Length == 0 ? name : Path.Combine(currentRel, name);
                var attrs = data.dwFileAttributes;

                if ((attrs & FileAttributeReparsePoint) != 0 &&
                    !ReparsePointInspector.IsSupportedTransparentReparseTag(data.dwReserved0))
                {
                    entryError = FileOperationResult.Failure(
                        kind,
                        FileOperationErrorCode.UnsupportedReparsePoint,
                        sourcePath: fullChild,
                        failedPhase: FileOperationPhase.Scanning);
                    return false;
                }

                if (!FileIdentity.TryGet(fullChild, out var childId))
                {
                    var idErr = Marshal.GetLastPInvokeError();
                    entryError = FileSystemOperations.MapWin32Failure(kind, idErr == 0 ? ErrorAccessDenied : idErr, fullChild, null, FileOperationPhase.Scanning);
                    return false;
                }

                var childIsDir = (attrs & FileAttributeDirectory) != 0;
                if (childIsDir)
                {
                    dirs.Add(new ScannedDir(fullChild, relChild, name, depth + 1, childId));
                    queue.Enqueue((fullChild, relChild, depth + 1));
                }
                else
                {
                    var size = data.FileSize;
                    var lastWrite = data.ftLastWriteTime.ToDateTimeUtc();
                    var isRo = (attrs & FileAttributeReadOnly) != 0;
                    files.Add(new ScannedFile(fullChild, relChild, name, size, lastWrite, childId, isRo));
                    totalBytes += size;
                }

                reportProgress(new FileOperationProgress(
                    kind,
                    FileOperationPhase.Scanning,
                    TotalItems: dirs.Count + files.Count,
                    IsIndeterminate: true,
                    CanCancel: true));
                return true;
            }, token);

            if (entryError is not null)
                return ScanResult.Failed(entryError);

            if (enumErr != 0)
                return ScanResult.Failed(FileSystemOperations.MapWin32Failure(kind, enumErr, currentDir, null, FileOperationPhase.Scanning));
        }

        return new ScanResult(files, dirs, totalBytes, null);
    }

    private static (string? StagingPath, FileOperationResult? Error) AllocateStagingRoot(
        FileOperationKind kind,
        string destParent,
        bool isDirectory,
        string displaySource,
        string displayDest,
        OwnedStagingTracker ownedTracker)
    {
        for (var attempt = 0; attempt < 16; attempt++)
        {
            var tempName = $"~twyx-{Guid.NewGuid().ToString("N")[..10]}.tmp";
            var candidate = Path.Combine(destParent, tempName);
            var candidateWin32 = Win32PathHelper.ToExtendedPath(candidate);

            if (ReparsePointInspector.Inspect(candidate).Exists)
                continue;

            if (!isDirectory)
                return (candidate, null);

            if (CreateDirectoryW(candidateWin32, 0))
            {
                if (!FileIdentity.TryGet(candidate, out var id))
                {
                    var idErr = Marshal.GetLastPInvokeError();
                    return (null, FileSystemOperations.MapWin32Failure(kind, idErr == 0 ? ErrorAccessDenied : idErr, displaySource, displayDest, FileOperationPhase.Copying));
                }

                ownedTracker.RecordCreated(candidate, id, isDirectory: true, isRoot: true);
                return (candidate, null);
            }

            var err = Marshal.GetLastPInvokeError();
            if (err is ErrorAlreadyExists or ErrorFileExists)
                continue;

            return (null, FileSystemOperations.MapWin32Failure(kind, err, displaySource, displayDest, FileOperationPhase.Copying));
        }

        return (null, FileOperationResult.Failure(
            kind,
            FileOperationErrorCode.IoError,
            sourcePath: displaySource,
            targetPath: displayDest,
            failedPhase: FileOperationPhase.Copying));
    }

    private static FileOperationResult? CopySingleFile(
        FileOperationKind kind,
        string sourceFile,
        string destFile,
        string itemName,
        long bytesBeforeFile,
        long totalBytes,
        int itemsDone,
        int totalItems,
        Stopwatch stopwatch,
        Action<FileOperationProgress> reportProgress,
        OwnedStagingTracker ownedTracker,
        CancellationToken token,
        out FileObjectId? createdDestId)
    {
        var srcWin32 = Win32PathHelper.ToExtendedPath(sourceFile);
        var dstWin32 = Win32PathHelper.ToExtendedPath(destFile);
        var cancelFlag = 0;
        FileObjectId? capturedId = null;

        uint OnProgress(
            long totalFileSize,
            long totalBytesTransferred,
            long streamSize,
            long streamBytesTransferred,
            uint dwStreamNumber,
            uint dwCallbackReason,
            nint hSourceFile,
            nint hDestinationFile,
            nint lpData)
        {
            // Capture the destination FileObjectId directly from the handle created by CopyFileExW!
            // If destFile already existed before CopyFileExW, COPY_FILE_FAIL_IF_EXISTS fails BEFORE OnProgress runs.
            if (capturedId is null && FileIdentity.TryGetFromRawHandle(hDestinationFile, out var id))
            {
                capturedId = id;
                ownedTracker.RecordCreated(destFile, id, isDirectory: false);
            }

            if (token.IsCancellationRequested)
            {
                Volatile.Write(ref cancelFlag, 1);
                return ProgressCancel;
            }

            var totalSoFar = bytesBeforeFile + totalBytesTransferred;
            var elapsed = stopwatch.Elapsed.TotalSeconds;
            var bps = elapsed >= 0.05 ? totalSoFar / elapsed : (double?)null;

            reportProgress(new FileOperationProgress(
                kind,
                FileOperationPhase.Copying,
                itemName,
                totalSoFar,
                totalBytes,
                itemsDone,
                totalItems,
                IsIndeterminate: false,
                CanCancel: true,
                BytesPerSecond: bps));

            return ProgressContinue;
        }

        CopyProgressRoutine callback = OnProgress;
        var ok = CopyFileExW(srcWin32, dstWin32, callback, 0, ref cancelFlag, CopyFileFailIfExists);
        GC.KeepAlive(callback);

        if (ok)
        {
            if (capturedId is null && FileIdentity.TryGet(destFile, out var idAfter))
            {
                capturedId = idAfter;
                ownedTracker.RecordCreated(destFile, idAfter, isDirectory: false);
            }

            createdDestId = capturedId;
            return null;
        }

        createdDestId = capturedId;
        var err = Marshal.GetLastPInvokeError();
        if (err == ErrorRequestAborted || token.IsCancellationRequested)
        {
            return FileOperationResult.Failure(
                kind,
                FileOperationErrorCode.Cancelled,
                sourcePath: sourceFile,
                targetPath: destFile,
                cancelled: true,
                failedPhase: FileOperationPhase.Copying);
        }

        return FileSystemOperations.MapWin32Failure(kind, err, sourceFile, destFile, FileOperationPhase.Copying);
    }

    private static CopyExecutionResult CleanupAndFail(
        FileOperationResult failure,
        string stagingPath,
        OwnedStagingTracker ownedTracker,
        Action<string>? beforeCleanupHookForTest)
    {
        beforeCleanupHookForTest?.Invoke(stagingPath);
        var cleanupFailedPath = ownedTracker.CleanupAllOwned();
        if (cleanupFailedPath is not null)
        {
            var destParent = PathComparison.GetParentPath(stagingPath);
            var refreshPlan = failure.RefreshPlan ?? (!string.IsNullOrEmpty(destParent)
                ? new OperationRefreshPlan([destParent], SelectionKind: RefreshSelectionKind.PreserveCurrent)
                : null);
            failure = failure with { CleanupFailedPath = cleanupFailedPath, RefreshPlan = refreshPlan };
        }

        return new CopyExecutionResult(failure, null);
    }

    private static bool TryInspectFileMetadata(
        string path,
        out long size,
        out DateTime lastWriteUtc,
        out FileObjectId id,
        out bool isReadOnly,
        out int error)
    {
        size = 0;
        lastWriteUtc = default;
        id = default;
        isReadOnly = false;
        error = 0;

        var query = Win32PathHelper.TrimTrailingSeparatorForFind(Win32PathHelper.ToExtendedPath(path));
        var handle = FindFirstFileExW(query, FindExInfoBasic, out var data, FindExSearchNameMatch, 0, 0);
        if (handle == new nint(-1))
        {
            error = Marshal.GetLastPInvokeError();
            return false;
        }

        FindClose(handle);
        size = data.FileSize;
        lastWriteUtc = data.ftLastWriteTime.ToDateTimeUtc();
        isReadOnly = (data.dwFileAttributes & FileAttributeReadOnly) != 0;

        if (!FileIdentity.TryGet(path, out id))
        {
            error = Marshal.GetLastPInvokeError();
            if (error == 0)
                error = ErrorAccessDenied;
            return false;
        }

        return true;
    }

    private const int FindExInfoBasic = 1;
    private const int FindExSearchNameMatch = 0;
    private const int ErrorFileNotFound = 2;

    private sealed class OwnedStagingTracker
    {
        private readonly List<OwnedEntry> _created = [];
        public FileObjectId? RootDirectoryId { get; private set; }

        public void RecordCreated(string fullPath, FileObjectId id, bool isDirectory, bool isRoot = false)
        {
            if (isRoot && isDirectory)
                RootDirectoryId = id;
            _created.Add(new OwnedEntry(fullPath, id, isDirectory));
        }

        /// <summary>
        /// Deletes ONLY objects explicitly created by Twyx, in reverse creation order (leaves to root),
        /// verifying FileObjectId and non-reparse status on an open handle before clearing ReadOnly or deleting.
        /// Never traverses unknown entries, never follows junctions, and leaves foreign items intact.
        /// </summary>
        public string? CleanupAllOwned()
        {
            string? firstFailedPath = null;

            for (var i = _created.Count - 1; i >= 0; i--)
            {
                var entry = _created[i];
                if (!TryDeleteOwnedEntry(entry))
                    firstFailedPath ??= entry.FullPath;
            }

            return firstFailedPath;
        }

        private static bool TryDeleteOwnedEntry(OwnedEntry entry)
        {
            var extended = Win32PathHelper.ToExtendedPath(entry.FullPath);
            var flags = FileFlagOpenReparsePoint | (entry.IsDirectory ? FileFlagBackupSemantics : 0u);

            using var handle = CreateFileW(
                extended,
                DeleteAccess | FileReadAttributes | FileWriteAttributes,
                FileShareRead,
                0,
                OpenExisting,
                flags,
                0);

            if (handle.IsInvalid)
            {
                var err = Marshal.GetLastPInvokeError();
                return err == ErrorFileNotFound;
            }

            if (!FileIdentity.TryGetFromHandle(handle, out var currentId))
                return false;

            // Never touch an object whose identity changed or became a reparse point!
            if (!FileIdentity.SameId(currentId, entry.Id))
                return false;

            if ((currentId.Attributes & FileAttributeReparsePoint) != 0)
                return false;

            var isCurrentlyDir = (currentId.Attributes & FileAttributeDirectory) != 0;
            if (isCurrentlyDir != entry.IsDirectory)
                return false;

            // Clear ReadOnly ONLY on our verified owned temporary handle.
            if (!FileIdentity.TryClearReadOnlyOnHandle(handle, currentId.Attributes, out _))
                return false;

            // Delete the verified handle directly (for directories, only succeeds if empty!).
            return FileIdentity.TryMarkForDeletion(handle, out _);
        }

        private readonly record struct OwnedEntry(string FullPath, FileObjectId Id, bool IsDirectory);
    }

    private sealed record ScannedFile(
        string FullPath,
        string RelativePath,
        string Name,
        long Size,
        DateTime LastWriteTimeUtc,
        FileObjectId Id,
        bool IsReadOnly);

    private sealed record ScannedDir(
        string FullPath,
        string RelativePath,
        string Name,
        int Depth,
        FileObjectId Id);

    private sealed record ScanResult(
        List<ScannedFile> Files,
        List<ScannedDir> Directories,
        long TotalBytes,
        FileOperationResult? Error)
    {
        public static ScanResult Failed(FileOperationResult error) => new([], [], 0, error);
    }

    private delegate uint CopyProgressRoutine(
        long totalFileSize,
        long totalBytesTransferred,
        long streamSize,
        long streamBytesTransferred,
        uint dwStreamNumber,
        uint dwCallbackReason,
        nint hSourceFile,
        nint hDestinationFile,
        nint lpData);

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool CopyFileExW(
        string lpExistingFileName,
        string lpNewFileName,
        CopyProgressRoutine? lpProgressRoutine,
        nint lpData,
        ref int pbCancel,
        uint dwCopyFlags);

    [LibraryImport("kernel32.dll", StringMarshalling = StringMarshalling.Utf16, SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool CreateDirectoryW(string lpPathName, nint lpSecurityAttributes);

    [LibraryImport("kernel32.dll", StringMarshalling = StringMarshalling.Utf16, SetLastError = true)]
    private static partial SafeFileHandle CreateFileW(
        string lpFileName,
        uint dwDesiredAccess,
        uint dwShareMode,
        nint lpSecurityAttributes,
        uint dwCreationDisposition,
        uint dwFlagsAndAttributes,
        nint hTemplateFile);

    [LibraryImport("kernel32.dll", StringMarshalling = StringMarshalling.Utf16, SetLastError = true)]
    private static partial nint FindFirstFileExW(
        string lpFileName,
        int fInfoLevelId,
        out Win32FindDataW lpFindFileData,
        int fSearchOp,
        nint lpSearchFilter,
        uint dwAdditionalFlags);

    [LibraryImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool FindClose(nint hFindFile);
}

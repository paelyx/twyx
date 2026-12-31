using System.Diagnostics;
using System.Runtime.InteropServices;
using Paelyx.Twyx.Application.Navigation.Refresh;
using Paelyx.Twyx.Application.Operations;
using Paelyx.Twyx.Application.Paths;
using Paelyx.Twyx.FileSystem.Inspection;
using Paelyx.Twyx.FileSystem.Interop;

namespace Paelyx.Twyx.FileSystem.Operations.Copy;

internal static class CopyEngine
{
    public static CopyExecutionResult ExecuteCopy(
        FileOperationKind kind,
        string sourcePath,
        string destinationPath,
        Action<FileOperationProgress> reportProgress,
        CancellationToken token,
        bool captureSnapshot = false,
        Action<string>? beforeCleanupHookForTest = null,
        bool? expectedDirectory = null,
        FileObjectId? expectedSource = null,
        Func<CopyScanResult, FileOperationResult?>? validateScan = null)
    {
        var displaySource = Win32PathHelper.ToDisplayPath(sourcePath);
        var displayDest = Win32PathHelper.ToDisplayPath(destinationPath);

        using var parents = new DirectoryGuard();
        var precheck = TransferPreconditions.Validate(kind, displaySource, displayDest, parents, out var sourceInspection, out var sourceId);
        if (precheck is not null)
            return new CopyExecutionResult(precheck, null);

        if ((expectedDirectory is { } directory && sourceInspection.IsDirectory != directory) ||
            (expectedSource is { } expected && !FileIdentity.SameId(expected, sourceId)))
            return new CopyExecutionResult(FileOperationResult.Failure(
                kind, FileOperationErrorCode.VerificationMismatch, sourcePath: displaySource, sourceInvalidated: true), null);

        var sourceParent = PathComparison.GetParentPath(displaySource)!;
        var destParent = PathComparison.GetParentPath(displayDest)!;
        FileObjectId sourceParentId = default;
        FileObjectId destParentId = default;
        if (captureSnapshot &&
            (!FileIdentity.TryGet(sourceParent, out sourceParentId) ||
             !FileIdentity.TryGet(destParent, out destParentId)))
            return new CopyExecutionResult(FileOperationResult.Failure(
                kind, FileOperationErrorCode.VerificationMismatch, sourcePath: displaySource), null);

        // 1. Scan source tree (including empty directories), rejecting unsupported reparse points before writing.
        reportProgress(new FileOperationProgress(kind, FileOperationPhase.Scanning, IsIndeterminate: true, CanCancel: true));

        var scan = CopySourceScanner.Scan(kind, displaySource, sourceInspection.IsDirectory, sourceId, reportProgress, token);
        if (scan.Error is not null)
            return new CopyExecutionResult(scan.Error, null);
        if (validateScan?.Invoke(scan) is { } changed)
            return new CopyExecutionResult(changed, null);

        if (token.IsCancellationRequested)
            return new CopyExecutionResult(CreateCancelFailure(kind, displaySource, displayDest), null);

        // 2. Stage copy next to destination with a short unique name (~twyx-<random>.tmp).
        // Track ONLY objects actually created by Twyx along with their verified FileObjectId.
        var ownedTracker = new OwnedStagingTracker();
        var (stagingPath, createErr) = ownedTracker.AllocateRoot(
            kind, destParent, sourceInspection.IsDirectory, displaySource, displayDest);
        if (createErr is not null || stagingPath is null)
            return new CopyExecutionResult(createErr!, null);

        var copiedFiles = captureSnapshot ? new List<CopiedFileRecord>(scan.Files.Count) : null;
        var copiedDirs = captureSnapshot ? new List<CopiedDirectoryRecord>(scan.Directories.Count) : null;
        var state = new CopyTransferState(
            kind,
            displaySource,
            displayDest,
            stagingPath,
            scan.TotalBytes,
            Math.Max(1, scan.Files.Count + scan.Directories.Count),
            Stopwatch.StartNew(),
            reportProgress,
            ownedTracker,
            copiedFiles,
            copiedDirs);

        try
        {
            var transferErr = sourceInspection.IsDirectory
                ? CopyDirectoryTree(state, scan, token)
                : CopySingleFileRoot(state, scan.Files[0], token);

            if (transferErr is not null)
                return CleanupAndFail(transferErr, stagingPath, ownedTracker, beforeCleanupHookForTest);

            if (token.IsCancellationRequested)
                return CleanupAndFail(CreateCancelFailure(kind, displaySource, displayDest), stagingPath, ownedTracker, beforeCleanupHookForTest);

            var publishErr = ownedTracker.Publish(kind, displaySource, displayDest, token);
            if (publishErr is not null)
                return CleanupAndFail(publishErr, stagingPath, ownedTracker, beforeCleanupHookForTest);

            var snapshot = BuildSnapshot(
                captureSnapshot, sourceInspection.IsDirectory, displaySource, displayDest,
                sourceParentId, destParentId, copiedDirs, copiedFiles);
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
            return CleanupAndFail(CreateCancelFailure(kind, displaySource, displayDest), stagingPath, ownedTracker, beforeCleanupHookForTest);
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
                win32Error: FileOperationResult.GetSystemErrorCode(ex),
                failedPhase: FileOperationPhase.Copying);
            return CleanupAndFail(failResult, stagingPath, ownedTracker, beforeCleanupHookForTest);
        }
    }

    private static FileOperationResult? CopySingleFileRoot(CopyTransferState state, ScannedFile file, CancellationToken token)
    {
        var copyErr = CopySingleFile(state, file, state.StagingPath, token, out var createdDstId);
        if (copyErr is not null)
            return copyErr;

        if (state.CopiedFiles is null)
            return null;

        state.CopiedFiles.Add(new CopiedFileRecord(
            file.FullPath,
            "",
            state.DisplayDest,
            file.Size,
            file.LastWriteTimeUtc,
            file.Id,
            createdDstId));
        return null;
    }

    private static FileOperationResult? CopyDirectoryTree(CopyTransferState state, CopyScanResult scan, CancellationToken token)
    {
        var dirRecords = state.CopiedDirs is not null
            ? new Dictionary<ScannedDirectory, CopiedDirectoryRecord>(scan.Directories.Count)
            : null;

        // Record root staging directory for snapshot (its FileObjectId is preserved on same-volume rename).
        if (state.CopiedDirs is not null && dirRecords is not null && state.OwnedTracker.RootDirectoryId is { } rootDestId)
        {
            var rootSrc = scan.Directories[0];
            var rootRecord = new CopiedDirectoryRecord(
                rootSrc.FullPath,
                state.DisplayDest,
                rootSrc.Id,
                rootDestId,
                rootSrc.Depth);
            state.CopiedDirs.Add(rootRecord);
            dirRecords[rootSrc] = rootRecord;
        }

        // Create all subdirectories explicitly via CreateDirectoryW (no silent nested creation) and track every ID.
        foreach (var dir in scan.Directories)
        {
            token.ThrowIfCancellationRequested();
            using var guard = new DirectoryGuard();
            if (dir.VerifyAndHold(guard, state.Kind, FileOperationPhase.Copying) is { } changed)
                return changed;

            if (dir.RelativePath.Length == 0)
            {
                state.CompleteItem(dir.Name); // The staging root was created by AllocateRoot.
                continue;
            }

            var stagedDir = Path.Combine(state.StagingPath, dir.RelativePath);
            if (!state.OwnedTracker.HoldParents(stagedDir, guard))
                return FileOperationResult.Failure(state.Kind, FileOperationErrorCode.VerificationMismatch,
                    sourcePath: dir.FullPath, targetPath: stagedDir, failedPhase: FileOperationPhase.Copying);

            var stagedDirWin32 = Win32PathHelper.ToExtendedPath(stagedDir);
            if (!Kernel32.CreateDirectoryW(stagedDirWin32, 0))
            {
                var err = Marshal.GetLastPInvokeError();
                return Win32ErrorMapper.MapFailure(state.Kind, err, dir.FullPath, stagedDir, FileOperationPhase.Copying);
            }

            if (!FileIdentity.TryGet(stagedDir, out var createdDirId))
            {
                var err = Marshal.GetLastPInvokeError();
                return Win32ErrorMapper.MapFailure(
                    state.Kind,
                    err == 0 ? Win32Constants.ErrorAccessDenied : err,
                    dir.FullPath,
                    stagedDir,
                    FileOperationPhase.Copying);
            }

            state.OwnedTracker.RecordCreated(stagedDir, createdDirId, isDirectory: true);

            if (state.CopiedDirs is not null && dirRecords is not null)
            {
                var dirRecord = new CopiedDirectoryRecord(
                    dir.FullPath,
                    Path.Combine(state.DisplayDest, dir.RelativePath),
                    dir.Id,
                    createdDirId,
                    dir.Depth,
                    dir.Parent is not null ? dirRecords[dir.Parent] : null);
                state.CopiedDirs.Add(dirRecord);
                dirRecords[dir] = dirRecord;
            }

            state.CompleteItem(dir.Name);
        }

        // Copy each file via CopyFileExW with COPY_FILE_FAIL_IF_EXISTS.
        foreach (var file in scan.Files)
        {
            token.ThrowIfCancellationRequested();
            var stagedFile = Path.Combine(state.StagingPath, file.RelativePath);
            var copyErr = CopySingleFile(state, file, stagedFile, token, out var createdFileId);
            if (copyErr is not null)
                return copyErr;

            state.CompletedBytes += file.Size;

            if (state.CopiedFiles is not null)
            {
                state.CopiedFiles.Add(new CopiedFileRecord(
                    file.FullPath,
                    file.RelativePath,
                    Path.Combine(state.DisplayDest, file.RelativePath),
                    file.Size,
                    file.LastWriteTimeUtc,
                    file.Id,
                    createdFileId,
                    file.Parent is not null && dirRecords is not null ? dirRecords[file.Parent] : null));
            }
        }

        return null;
    }

    private static FileOperationResult? CopySingleFile(
        CopyTransferState state,
        ScannedFile file,
        string destFile,
        CancellationToken token,
        out FileObjectId createdDestId)
    {
        createdDestId = default;
        using var guard = new DirectoryGuard();
        if (file.Parent?.VerifyAndHold(guard, state.Kind, FileOperationPhase.Copying) is { } changed)
            return changed;

        var sourceFile = file.FullPath;
        var srcWin32 = Win32PathHelper.ToExtendedPath(sourceFile);
        using var source = Kernel32.CreateFileW(
            srcWin32, Win32Constants.GenericRead, Win32Constants.FileShareRead, 0,
            Win32Constants.OpenExisting, Win32Constants.FileFlagOpenReparsePoint, 0);
        if (source.IsInvalid)
        {
            var error = Marshal.GetLastPInvokeError();
            return Win32ErrorMapper.MapFailure(state.Kind, error, sourceFile, destFile, FileOperationPhase.Copying)
                .WithInvalidatedSource(Win32ErrorMapper.IsMissing(error) ? sourceFile : null, file.Parent is null);
        }

        FileOperationResult Mismatch() => FileOperationResult.Failure(
            state.Kind, FileOperationErrorCode.VerificationMismatch, sourcePath: sourceFile,
            targetPath: state.DisplayDest, failedPhase: FileOperationPhase.Copying);

        if (!state.OwnedTracker.HoldParents(destFile, guard) ||
            !FileIdentity.TryGetFromHandle(source, out var actual))
            return Mismatch();
        if (!FileIdentity.SameId(file.Id, actual))
            return Mismatch().WithInvalidatedSource(sourceFile, file.Parent is null);
        if (!DirectoryGuard.IsSupported(sourceFile, actual))
            return Mismatch();

        var sourceMismatch = false;
        var sourceInvalidated = false;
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
            // Capture the destination FileObjectId directly from the handle created by CopyFileExW.
            // If destFile already existed before CopyFileExW, COPY_FILE_FAIL_IF_EXISTS fails before OnProgress runs.
            if (capturedId is null && FileIdentity.TryGetFromRawHandle(hDestinationFile, out var id))
            {
                capturedId = id;
                state.OwnedTracker.RecordCreated(destFile, id, isDirectory: false);
            }

            var identified = FileIdentity.TryGetFromRawHandle(hSourceFile, out var readId);
            if (!identified || !FileIdentity.SameId(file.Id, readId))
            {
                sourceInvalidated = identified;
                sourceMismatch = true;
                return Win32Constants.ProgressCancel;
            }

            if (token.IsCancellationRequested)
            {
                Volatile.Write(ref cancelFlag, 1);
                return Win32Constants.ProgressCancel;
            }

            if (state.TotalBytes == 0)
                return Win32Constants.ProgressContinue;

            var totalSoFar = state.CompletedBytes + totalBytesTransferred;
            var elapsed = state.Stopwatch.Elapsed.TotalSeconds;
            var bps = elapsed >= 0.05 ? totalSoFar / elapsed : (double?)null;

            state.ReportProgress(new FileOperationProgress(
                state.Kind,
                FileOperationPhase.Copying,
                file.Name,
                totalSoFar,
                state.TotalBytes,
                state.CompletedItems,
                state.TotalItems,
                IsIndeterminate: false,
                CanCancel: true,
                BytesPerSecond: bps));

            return Win32Constants.ProgressContinue;
        }

        CopyProgressRoutine callback = OnProgress;
        var ok = Kernel32.CopyFileExW(srcWin32, dstWin32, callback, 0, ref cancelFlag, Win32Constants.CopyFileFailIfExists);
        GC.KeepAlive(callback);

        if (sourceMismatch)
            return Mismatch().WithInvalidatedSource(sourceInvalidated ? sourceFile : null, file.Parent is null);

        if (ok)
        {
            // Never adopt an object by name after the copy handle has closed.
            if (capturedId is not { } verified)
                return Mismatch() with { CleanupFailedPath = destFile };

            createdDestId = verified;
            state.CompleteItem(file.Name);
            return null;
        }

        var err = Marshal.GetLastPInvokeError();
        if (err == Win32Constants.ErrorRequestAborted || token.IsCancellationRequested)
        {
            return FileOperationResult.Failure(
                state.Kind,
                FileOperationErrorCode.Cancelled,
                sourcePath: sourceFile,
                targetPath: destFile,
                cancelled: true,
                failedPhase: FileOperationPhase.Copying);
        }

        return Win32ErrorMapper.MapFailure(state.Kind, err, sourceFile, destFile, FileOperationPhase.Copying);
    }

    private static CopySnapshot? BuildSnapshot(
        bool captureSnapshot,
        bool isDirectory,
        string displaySource,
        string displayDest,
        FileObjectId sourceParentId,
        FileObjectId destParentId,
        List<CopiedDirectoryRecord>? copiedDirs,
        List<CopiedFileRecord>? copiedFiles)
    {
        if (!captureSnapshot)
            return null;

        var dirsBottomUp = copiedDirs!
            .OrderByDescending(static d => d.Depth)
            .ToList();

        return new CopySnapshot(
            isDirectory, displaySource, displayDest, sourceParentId, destParentId, dirsBottomUp, copiedFiles!);
    }

    private static FileOperationResult CreateCancelFailure(FileOperationKind kind, string displaySource, string displayDest) =>
        FileOperationResult.Failure(
            kind,
            FileOperationErrorCode.Cancelled,
            sourcePath: displaySource,
            targetPath: displayDest,
            cancelled: true,
            failedPhase: FileOperationPhase.Copying);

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
            var destParent = PathComparison.GetParentPath(stagingPath)!;
            var refreshPlan = failure.RefreshPlan ?? new OperationRefreshPlan([]);
            if (!refreshPlan.AffectedDirectories.Contains(destParent, StringComparer.OrdinalIgnoreCase))
                refreshPlan = refreshPlan with { AffectedDirectories = [.. refreshPlan.AffectedDirectories, destParent] };
            failure = failure with { CleanupFailedPath = cleanupFailedPath, RefreshPlan = refreshPlan };
        }

        return new CopyExecutionResult(failure, null);
    }

    private sealed class CopyTransferState(
        FileOperationKind kind,
        string displaySource,
        string displayDest,
        string stagingPath,
        long totalBytes,
        int totalItems,
        Stopwatch stopwatch,
        Action<FileOperationProgress> reportProgress,
        OwnedStagingTracker ownedTracker,
        List<CopiedFileRecord>? copiedFiles,
        List<CopiedDirectoryRecord>? copiedDirs)
    {
        public FileOperationKind Kind { get; } = kind;
        public string DisplaySource { get; } = displaySource;
        public string DisplayDest { get; } = displayDest;
        public string StagingPath { get; } = stagingPath;
        public long TotalBytes { get; } = totalBytes;
        public int TotalItems { get; } = totalItems;
        public Stopwatch Stopwatch { get; } = stopwatch;
        public Action<FileOperationProgress> ReportProgress { get; } = reportProgress;
        public OwnedStagingTracker OwnedTracker { get; } = ownedTracker;
        public List<CopiedFileRecord>? CopiedFiles { get; } = copiedFiles;
        public List<CopiedDirectoryRecord>? CopiedDirs { get; } = copiedDirs;
        public long CompletedBytes { get; set; }
        public int CompletedItems { get; private set; }

        public void CompleteItem(string name)
        {
            CompletedItems++;
            if (TotalBytes == 0)
                ReportProgress(new FileOperationProgress(Kind, FileOperationPhase.Copying, name,
                    0, 0, CompletedItems, TotalItems, IsIndeterminate: false, CanCancel: true));
        }
    }
}

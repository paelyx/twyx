using System.Diagnostics;
using System.Runtime.InteropServices;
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

    public static CopyExecutionResult ExecuteCopy(
        FileOperationKind kind,
        string sourcePath,
        string destinationPath,
        Action<FileOperationProgress> reportProgress,
        CancellationToken token,
        bool captureSnapshot = false)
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

        // 2. Stage copy next to destination with short unique name (~twyx-<random>.tmp)
        var (stagingPath, stagingId, createErr) = CreateStagingRoot(kind, destParent, sourceInspection.IsDirectory, displaySource, displayDest);
        if (createErr is not null || stagingPath is null)
            return new CopyExecutionResult(createErr!, null);

        var copiedFiles = captureSnapshot ? new List<CopiedFileRecord>(scan.Files.Count) : null;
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
                    token);

                if (copyErr is not null)
                    return CleanupAndFail(copyErr, stagingPath, stagingId, sourceInspection.IsDirectory);

                if (captureSnapshot)
                {
                    if (!FileIdentity.TryGet(stagingPath, out var dstId))
                    {
                        var idErr = FileOperationResult.Failure(
                            kind,
                            FileOperationErrorCode.IoError,
                            $"Could not verify created file identity: {stagingPath}",
                            sourcePath: displaySource,
                            targetPath: displayDest);
                        return CleanupAndFail(idErr, stagingPath, stagingId, sourceInspection.IsDirectory);
                    }

                    copiedFiles!.Add(new CopiedFileRecord(
                        file.FullPath,
                        "",
                        displayDest,
                        file.Size,
                        file.LastWriteTimeUtc,
                        file.Id,
                        dstId));
                }
            }
            else
            {
                // Create all directories first (including empty directories)
                foreach (var dir in scan.Directories)
                {
                    token.ThrowIfCancellationRequested();
                    if (dir.RelativePath.Length == 0)
                        continue;

                    var targetDir = Path.Combine(stagingPath, dir.RelativePath);
                    Directory.CreateDirectory(Win32PathHelper.ToExtendedPath(targetDir));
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

                // Copy each file via CopyFileExW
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
                        token);

                    if (copyErr is not null)
                        return CleanupAndFail(copyErr, stagingPath, stagingId, sourceInspection.IsDirectory);

                    completedBytes += file.Size;
                    completedItems++;

                    if (captureSnapshot)
                    {
                        if (!FileIdentity.TryGet(stagedFile, out var dstId))
                        {
                            var idErr = FileOperationResult.Failure(
                                kind,
                                FileOperationErrorCode.IoError,
                                $"Could not verify created file identity: {stagedFile}",
                                sourcePath: displaySource,
                                targetPath: displayDest);
                            return CleanupAndFail(idErr, stagingPath, stagingId, sourceInspection.IsDirectory);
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
                    cancelled: true);
                return CleanupAndFail(cancelResult, stagingPath, stagingId, sourceInspection.IsDirectory);
            }

            // 3. Publish staging object to final destination atomically without overwrite!
            var stagingWin32 = Win32PathHelper.ToExtendedPath(stagingPath);
            var destWin32 = Win32PathHelper.ToExtendedPath(displayDest);

            if (ReparsePointInspector.Inspect(displayDest).Exists)
            {
                var existsErr = FileOperationResult.Failure(
                    kind,
                    FileOperationErrorCode.NameAlreadyExists,
                    "Name already exists",
                    sourcePath: displaySource,
                    targetPath: displayDest);
                return CleanupAndFail(existsErr, stagingPath, stagingId, sourceInspection.IsDirectory);
            }

            if (!FileSystemOperations.MoveFileExW(stagingWin32, destWin32, dwFlags: 0))
            {
                var publishErr = Marshal.GetLastPInvokeError();
                var mapped = FileSystemOperations.MapWin32Failure(kind, publishErr, displaySource, displayDest);
                return CleanupAndFail(mapped, stagingPath, stagingId, sourceInspection.IsDirectory);
            }

            // Published! Build snapshot for cross-volume move if requested.
            CopySnapshot? snapshot = null;
            if (captureSnapshot)
            {
                var dirsBottomUp = scan.Directories
                    .OrderByDescending(static d => d.Depth)
                    .Select(static d => d.FullPath)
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
                cancelled: true);
            return CleanupAndFail(cancelResult, stagingPath, stagingId, sourceInspection.IsDirectory);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            var code = ex is UnauthorizedAccessException
                ? FileOperationErrorCode.AccessDenied
                : FileOperationErrorCode.IoError;
            var failResult = FileOperationResult.Failure(
                kind,
                code,
                ex.Message,
                sourcePath: displaySource,
                targetPath: displayDest);
            return CleanupAndFail(failResult, stagingPath, stagingId, sourceInspection.IsDirectory);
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
                sourceInspection.Win32Error == ErrorAccessDenied
                    ? $"Access denied: {displaySource}"
                    : $"Item not found: {displaySource}",
                sourcePath: displaySource,
                targetPath: displayDest);
        }

        if (sourceInspection.IsUnsupportedReparsePoint)
        {
            return FileOperationResult.Failure(
                kind,
                FileOperationErrorCode.UnsupportedReparsePoint,
                $"Unsupported link or reparse point: {displaySource}",
                sourcePath: displaySource,
                targetPath: displayDest);
        }

        var destParent = PathComparison.GetParentPath(displayDest);
        if (string.IsNullOrEmpty(destParent))
        {
            return FileOperationResult.Failure(
                kind,
                FileOperationErrorCode.InvalidPath,
                $"Invalid destination path: {displayDest}",
                sourcePath: displaySource,
                targetPath: displayDest);
        }

        var parentInspection = ReparsePointInspector.Inspect(destParent);
        if (!parentInspection.Exists || !parentInspection.IsDirectory)
        {
            return FileOperationResult.Failure(
                kind,
                FileOperationErrorCode.ParentNotFound,
                $"Destination folder does not exist: {destParent}",
                sourcePath: displaySource,
                targetPath: displayDest);
        }

        if (PathComparison.AreEqual(displaySource, displayDest) ||
            FileIdentity.AreSameObject(displaySource, displayDest))
        {
            return FileOperationResult.Failure(
                kind,
                FileOperationErrorCode.SameObject,
                "Source and destination refer to the same item.",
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
                    "Cannot place a folder inside itself.",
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
                "Name already exists",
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
                candidateId.VolumeSerialNumber == sourceId.VolumeSerialNumber &&
                candidateId.FileIndexHigh == sourceId.FileIndexHigh &&
                candidateId.FileIndexLow == sourceId.FileIndexLow)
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
                return ScanResult.Failed(FileSystemOperations.MapWin32Failure(kind, metaErr, displaySource, null));
            }

            files.Add(new ScannedFile(displaySource, "", Path.GetFileName(displaySource), size, lastWrite, id, isRo));
            return new ScanResult(files, dirs, size, null);
        }

        var queue = new Queue<(string FullPath, string RelativePath, int Depth)>();
        dirs.Add(new ScannedDir(displaySource, "", Path.GetFileName(Path.TrimEndingDirectorySeparator(displaySource)), 0));
        queue.Enqueue((displaySource, "", 0));

        while (queue.Count > 0)
        {
            token.ThrowIfCancellationRequested();
            var (currentDir, currentRel, depth) = queue.Dequeue();

            var searchPattern = Path.Combine(Win32PathHelper.ToExtendedPath(currentDir), "*");
            var handle = FindFirstFileExW(searchPattern, FindExInfoBasic, out var data, FindExSearchNameMatch, 0, 0);
            if (handle == new nint(-1))
            {
                var err = Marshal.GetLastPInvokeError();
                if (err == ErrorFileNotFound)
                    continue; // empty directory
                return ScanResult.Failed(FileSystemOperations.MapWin32Failure(kind, err, currentDir, null));
            }

            try
            {
                do
                {
                    token.ThrowIfCancellationRequested();
                    var name = data.GetFileName();
                    if (name is "." or "..")
                        continue;

                    var fullChild = Path.Combine(currentDir, name);
                    var relChild = currentRel.Length == 0 ? name : Path.Combine(currentRel, name);
                    var attrs = data.dwFileAttributes;
                    var isReparse = (attrs & FileAttributeReparsePoint) != 0;
                    if (isReparse && !ReparsePointInspector.IsSupportedTransparentReparseTag(data.dwReserved0))
                    {
                        return ScanResult.Failed(FileOperationResult.Failure(
                            kind,
                            FileOperationErrorCode.UnsupportedReparsePoint,
                            $"Unsupported link or reparse point: {fullChild}",
                            sourcePath: fullChild));
                    }

                    var childIsDir = (attrs & FileAttributeDirectory) != 0;
                    if (childIsDir)
                    {
                        dirs.Add(new ScannedDir(fullChild, relChild, name, depth + 1));
                        queue.Enqueue((fullChild, relChild, depth + 1));
                    }
                    else
                    {
                        var size = data.FileSize;
                        var lastWrite = data.ftLastWriteTime.ToDateTimeUtc();
                        var isRo = (attrs & FileAttributeReadOnly) != 0;
                        if (!FileIdentity.TryGet(fullChild, out var id))
                        {
                            var idErr = Marshal.GetLastPInvokeError();
                            return ScanResult.Failed(FileSystemOperations.MapWin32Failure(kind, idErr == 0 ? ErrorAccessDenied : idErr, fullChild, null));
                        }

                        files.Add(new ScannedFile(fullChild, relChild, name, size, lastWrite, id, isRo));
                        totalBytes += size;
                    }

                    reportProgress(new FileOperationProgress(
                        kind,
                        FileOperationPhase.Scanning,
                        TotalItems: dirs.Count + files.Count,
                        IsIndeterminate: true,
                        CanCancel: true));
                } while (FindNextFileW(handle, out data));
            }
            finally
            {
                FindClose(handle);
            }
        }

        return new ScanResult(files, dirs, totalBytes, null);
    }

    private static (string? StagingPath, FileObjectId? StagingId, FileOperationResult? Error) CreateStagingRoot(
        FileOperationKind kind,
        string destParent,
        bool isDirectory,
        string displaySource,
        string displayDest)
    {
        for (var attempt = 0; attempt < 16; attempt++)
        {
            var tempName = $"~twyx-{Guid.NewGuid().ToString("N")[..10]}.tmp";
            var candidate = Path.Combine(destParent, tempName);
            var candidateWin32 = Win32PathHelper.ToExtendedPath(candidate);

            if (ReparsePointInspector.Inspect(candidate).Exists)
                continue;

            if (!isDirectory)
                return (candidate, null, null);

            if (CreateDirectoryW(candidateWin32, 0))
            {
                FileIdentity.TryGet(candidate, out var id);
                return (candidate, id, null);
            }

            var err = Marshal.GetLastPInvokeError();
            if (err is ErrorAlreadyExists or ErrorFileExists)
                continue;

            return (null, null, FileSystemOperations.MapWin32Failure(kind, err, displaySource, displayDest));
        }

        return (null, null, FileOperationResult.Failure(
            kind,
            FileOperationErrorCode.IoError,
            $"Could not allocate a temporary path in: {destParent}",
            sourcePath: displaySource,
            targetPath: displayDest));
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
        CancellationToken token)
    {
        var srcWin32 = Win32PathHelper.ToExtendedPath(sourceFile);
        var dstWin32 = Win32PathHelper.ToExtendedPath(destFile);
        var cancelFlag = 0;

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
            return null;

        var err = Marshal.GetLastPInvokeError();
        if (err == ErrorRequestAborted || token.IsCancellationRequested)
        {
            return FileOperationResult.Failure(
                kind,
                FileOperationErrorCode.Cancelled,
                sourcePath: sourceFile,
                targetPath: destFile,
                cancelled: true);
        }

        return FileSystemOperations.MapWin32Failure(kind, err, sourceFile, destFile);
    }

    private static CopyExecutionResult CleanupAndFail(
        FileOperationResult failure,
        string stagingPath,
        FileObjectId? stagingId,
        bool isDirectory)
    {
        var cleanupFailedPath = TryCleanupOwnStaging(stagingPath, stagingId, isDirectory);
        if (cleanupFailedPath is not null)
        {
            failure = failure with { CleanupFailedPath = cleanupFailedPath };
        }

        return new CopyExecutionResult(failure, null);
    }

    internal static string? TryCleanupOwnStaging(string stagingPath, FileObjectId? expectedId, bool isDirectory)
    {
        var inspection = ReparsePointInspector.Inspect(stagingPath);
        if (!inspection.Exists)
            return null;

        // Verify we only ever delete our own temporary object!
        if (expectedId is { } expected &&
            (!FileIdentity.TryGet(stagingPath, out var actual) ||
             actual.VolumeSerialNumber != expected.VolumeSerialNumber ||
             actual.FileIndexHigh != expected.FileIndexHigh ||
             actual.FileIndexLow != expected.FileIndexLow))
        {
            return stagingPath;
        }

        try
        {
            if (!isDirectory)
            {
                ClearReadOnlyAndDeleteFile(stagingPath);
                return null;
            }

            DeleteOwnStagingDirectoryRecursive(stagingPath);
            return null;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return stagingPath;
        }
    }

    private static void DeleteOwnStagingDirectoryRecursive(string dirPath)
    {
        var extended = Win32PathHelper.ToExtendedPath(dirPath);
        var search = Path.Combine(extended, "*");
        var handle = FindFirstFileExW(search, FindExInfoBasic, out var data, FindExSearchNameMatch, 0, 0);
        if (handle != new nint(-1))
        {
            try
            {
                do
                {
                    var name = data.GetFileName();
                    if (name is "." or "..")
                        continue;

                    var child = Path.Combine(dirPath, name);
                    if ((data.dwFileAttributes & FileAttributeDirectory) != 0)
                        DeleteOwnStagingDirectoryRecursive(child);
                    else
                        ClearReadOnlyAndDeleteFile(child);
                } while (FindNextFileW(handle, out data));
            }
            finally
            {
                FindClose(handle);
            }
        }

        var attrs = GetFileAttributesW(extended);
        if (attrs != uint.MaxValue && (attrs & FileAttributeReadOnly) != 0)
            SetFileAttributesW(extended, attrs & ~FileAttributeReadOnly);

        if (!RemoveDirectoryW(extended))
        {
            var err = Marshal.GetLastPInvokeError();
            if (err != ErrorFileNotFound)
                throw new IOException($"Could not remove temporary directory '{dirPath}' (Win32 {err}).");
        }
    }

    private static void ClearReadOnlyAndDeleteFile(string filePath)
    {
        var extended = Win32PathHelper.ToExtendedPath(filePath);
        var attrs = GetFileAttributesW(extended);
        if (attrs != uint.MaxValue && (attrs & FileAttributeReadOnly) != 0)
            SetFileAttributesW(extended, attrs & ~FileAttributeReadOnly);

        if (!DeleteFileW(extended))
        {
            var err = Marshal.GetLastPInvokeError();
            if (err != ErrorFileNotFound)
                throw new IOException($"Could not delete temporary file '{filePath}' (Win32 {err}).");
        }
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
        int Depth);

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
    private static partial nint FindFirstFileExW(
        string lpFileName,
        int fInfoLevelId,
        out Win32FindDataW lpFindFileData,
        int fSearchOp,
        nint lpSearchFilter,
        uint dwAdditionalFlags);

    [LibraryImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool FindNextFileW(nint hFindFile, out Win32FindDataW lpFindFileData);

    [LibraryImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool FindClose(nint hFindFile);

    [LibraryImport("kernel32.dll", StringMarshalling = StringMarshalling.Utf16, SetLastError = true)]
    private static partial uint GetFileAttributesW(string lpFileName);

    [LibraryImport("kernel32.dll", StringMarshalling = StringMarshalling.Utf16, SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool SetFileAttributesW(string lpFileName, uint dwFileAttributes);

    [LibraryImport("kernel32.dll", StringMarshalling = StringMarshalling.Utf16, SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool DeleteFileW(string lpFileName);

    [LibraryImport("kernel32.dll", StringMarshalling = StringMarshalling.Utf16, SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool RemoveDirectoryW(string lpPathName);
}

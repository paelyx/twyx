using System.Runtime.InteropServices;
using Microsoft.Win32.SafeHandles;
using Paelyx.Twyx.Application.Navigation;
using Paelyx.Twyx.Application.Operations;

namespace Paelyx.Twyx.FileSystem;

internal static partial class DeleteEngine
{
    private const int ErrorAccessDenied = 5;

    private const uint DeleteAccess = 0x00010000;
    private const uint FileReadAttributes = 0x00000080;
    private const uint FileShareRead = 0x00000001;
    private const uint OpenExisting = 3;
    private const uint FileFlagBackupSemantics = 0x02000000;
    private const uint FileFlagOpenReparsePoint = 0x00200000;

    private const uint FileAttributeReadOnly = 0x00000001;
    private const uint FileAttributeDirectory = 0x00000010;
    private const uint FileAttributeReparsePoint = 0x00000400;

    internal static FileOperationResult Prepare(string path, bool isDirectory, FileOperationKind kind)
    {
        var display = Win32PathHelper.ToDisplayPath(path);
        if (kind == FileOperationKind.Recycle &&
            (display.StartsWith(@"\\", StringComparison.Ordinal) || Win32PathHelper.HasAmbiguousTrailingDotOrSpace(display)))
            return FileOperationResult.Failure(kind, FileOperationErrorCode.RecycleBinUnavailable, sourcePath: display);

        if (PathComparison.GetParentPath(display) is not { Length: > 0 } parent)
            return FileOperationResult.Failure(kind, FileOperationErrorCode.InvalidPath, sourcePath: display);

        FileOperationResult Failure(FileOperationErrorCode error, int? win32 = null) =>
            FileOperationResult.Failure(kind, error, sourcePath: display, win32Error: win32,
                refreshPlan: new OperationRefreshPlan([parent]));

        var inspection = ReparsePointInspector.Inspect(display);
        if (!inspection.Exists)
            return Failure(inspection.Win32Error == ErrorAccessDenied
                ? FileOperationErrorCode.AccessDenied : FileOperationErrorCode.NotFound, inspection.Win32Error);
        if (inspection.IsUnsupportedReparsePoint)
            return Failure(FileOperationErrorCode.UnsupportedReparsePoint);
        if (!FileIdentity.TryGet(display, out var id))
            return Failure(FileOperationErrorCode.IoError, Marshal.GetLastPInvokeError());

        if (inspection.IsDirectory != isDirectory || ((id.Attributes & FileAttributeDirectory) != 0) != isDirectory)
            return Failure(FileOperationErrorCode.VerificationMismatch);
        if (kind == FileOperationKind.DeletePermanently && !isDirectory && (id.Attributes & FileAttributeReadOnly) != 0)
            return Failure(FileOperationErrorCode.ReadOnlyProtected);

        var target = new DeletionTarget(display, isDirectory, id.VolumeSerialNumber,
            ((ulong)id.FileIndexHigh << 32) | id.FileIndexLow);
        return new FileOperationResult(kind, Succeeded: true, SourcePath: display, PreparedDeletion: target);
    }

    internal static FileOperationResult? VerifyTarget(DeletionTarget target, FileOperationKind kind)
    {
        var current = Prepare(target.Path, target.IsDirectory, kind);
        if (!current.Succeeded)
            return current;

        return current.PreparedDeletion == target ? null : FileOperationResult.Failure(
            kind, FileOperationErrorCode.VerificationMismatch, sourcePath: target.Path,
            refreshPlan: new OperationRefreshPlan([PathComparison.GetParentPath(target.Path)!]));
    }

    public static FileOperationResult ExecuteDeletePermanently(
        DeletionTarget target,
        Action<FileOperationProgress> reportProgress,
        CancellationToken token,
        Action? beforeDeleteHookForTest = null)
    {
        token.ThrowIfCancellationRequested();
        if (VerifyTarget(target, FileOperationKind.DeletePermanently) is { } failure)
            return failure;

        var displayTarget = target.Path;
        var parentDir = PathComparison.GetParentPath(displayTarget)!;
        if (!FileIdentity.TryGet(parentDir, out var rootParentId))
        {
            var err = Marshal.GetLastPInvokeError();
            return FileSystemOperations.MapWin32Failure(FileOperationKind.DeletePermanently, err == 0 ? ErrorAccessDenied : err, parentDir, null, FileOperationPhase.Scanning);
        }

        var rootTargetId = new FileObjectId(target.VolumeSerialNumber, (uint)(target.FileIndex >> 32),
            (uint)target.FileIndex, target.IsDirectory ? FileAttributeDirectory : 0);

        // 1. Collect deletion plan from leaves to root with exact (ExpectedId, ExpectedParentId),
        // checking traversal, links, and ReadOnly before modifying anything.
        reportProgress(new FileOperationProgress(
            FileOperationKind.DeletePermanently,
            FileOperationPhase.Scanning,
            IsIndeterminate: true,
            CanCancel: true));

        var items = new List<DeleteTarget>();
        if (!target.IsDirectory)
        {
            items.Add(new DeleteTarget(displayTarget, parentDir, IsDirectory: false, rootTargetId, rootParentId));
        }
        else
        {
            var scanErr = ScanTreeForDelete(displayTarget, parentDir, rootTargetId, rootParentId, items, reportProgress, token);
            if (scanErr is not null)
                return scanErr;
        }

        beforeDeleteHookForTest?.Invoke();

        // Descendants may have been collected under a replaced root during the scan.
        if (target.IsDirectory && VerifyTarget(target, FileOperationKind.DeletePermanently) is { } changed)
            return changed;

        // 2. Delete one verified item at a time from leaves to root by open handle, checking cancellation between items.
        var total = items.Count;
        var deletedCount = 0;
        var modifiedDirs = new HashSet<string>(StringComparer.OrdinalIgnoreCase) { parentDir };
        var deletedDirs = new List<string>();

        for (var i = 0; i < total; i++)
        {
            var item = items[i];
            if (token.IsCancellationRequested)
            {
                if (deletedCount == 0)
                {
                    return FileOperationResult.Failure(
                        FileOperationKind.DeletePermanently,
                        FileOperationErrorCode.Cancelled,
                        sourcePath: displayTarget,
                        cancelled: true,
                        failedPhase: FileOperationPhase.Deleting);
                }

                return FileOperationResult.Failure(
                    FileOperationKind.DeletePermanently,
                    FileOperationErrorCode.PartialCompletion,
                    sourcePath: displayTarget,
                    refreshPlan: new OperationRefreshPlan(
                        [.. modifiedDirs],
                        SelectionKind: RefreshSelectionKind.PreserveCurrent,
                        DeletedPaths: deletedDirs.Count > 0 ? deletedDirs : null),
                    deletedCount: deletedCount,
                    stoppedPath: item.FullPath,
                    cancelled: true,
                    failedPhase: FileOperationPhase.Deleting);
            }

            var deleteOutcome = TryDeleteVerifiedItem(item, out var itemErrCode, out var itemWin32);
            if (!deleteOutcome)
            {
                var code = deletedCount > 0 ? FileOperationErrorCode.PartialCompletion : itemErrCode;

                return FileOperationResult.Failure(
                    FileOperationKind.DeletePermanently,
                    code,
                    sourcePath: displayTarget,
                    refreshPlan: new OperationRefreshPlan(
                        [.. modifiedDirs, item.ParentPath],
                        SelectionKind: RefreshSelectionKind.PreserveCurrent,
                        DeletedPaths: deletedDirs.Count > 0 ? deletedDirs : null),
                    deletedCount: deletedCount,
                    stoppedPath: item.FullPath,
                    win32Error: itemWin32,
                    failedPhase: FileOperationPhase.Deleting);
            }

            modifiedDirs.Add(item.ParentPath);
            if (item.IsDirectory)
                deletedDirs.Add(item.FullPath);

            deletedCount++;
            reportProgress(new FileOperationProgress(
                FileOperationKind.DeletePermanently,
                FileOperationPhase.Deleting,
                Path.GetFileName(item.FullPath),
                ItemsProcessed: deletedCount,
                TotalItems: total,
                IsIndeterminate: false,
                CanCancel: true));
        }

        return FileOperationResult.Success(
            FileOperationKind.DeletePermanently,
            sourcePath: displayTarget,
            refreshPlan: new OperationRefreshPlan(
                [parentDir],
                SelectionKind: RefreshSelectionKind.KeepPositionAfterRemoval,
                DeletedPath: target.IsDirectory ? displayTarget : null),
            deletedCount: deletedCount);
    }

    private static bool TryDeleteVerifiedItem(
        DeleteTarget item,
        out FileOperationErrorCode errorCode,
        out int? win32Error)
    {
        errorCode = FileOperationErrorCode.IoError;
        win32Error = null;

        // 1. Verify parent directory has NOT been swapped (e.g. replaced with a junction!).
        var parentInspection = ReparsePointInspector.Inspect(item.ParentPath);
        if (!parentInspection.Exists || !parentInspection.IsDirectory || parentInspection.IsUnsupportedReparsePoint)
        {
            errorCode = parentInspection.IsUnsupportedReparsePoint
                ? FileOperationErrorCode.UnsupportedReparsePoint
                : FileOperationErrorCode.VerificationMismatch;
            return false;
        }

        if (!FileIdentity.TryGet(item.ParentPath, out var actualParentId) ||
            !FileIdentity.SameId(actualParentId, item.ExpectedParentId))
        {
            errorCode = FileOperationErrorCode.VerificationMismatch;
            return false;
        }

        // 2. Open target handle without following links and lock against concurrent replacement.
        var extended = Win32PathHelper.ToExtendedPath(item.FullPath);
        var flags = FileFlagOpenReparsePoint | (item.IsDirectory ? FileFlagBackupSemantics : 0u);
        using var handle = CreateFileW(
            extended,
            DeleteAccess | FileReadAttributes,
            FileShareRead,
            0,
            OpenExisting,
            flags,
            0);

        if (handle.IsInvalid)
        {
            var err = Marshal.GetLastPInvokeError();
            win32Error = err;
            errorCode = err == ErrorAccessDenied ? FileOperationErrorCode.AccessDenied : FileOperationErrorCode.IoError;
            return false;
        }

        // 3. Re-verify identity, type, non-reparse, and non-ReadOnly directly on the open handle!
        if (!FileIdentity.TryGetFromHandle(handle, out var actualId) ||
            !FileIdentity.SameId(actualId, item.ExpectedId))
        {
            errorCode = FileOperationErrorCode.VerificationMismatch;
            return false;
        }

        var isDirNow = (actualId.Attributes & FileAttributeDirectory) != 0;
        if (isDirNow != item.IsDirectory)
        {
            errorCode = FileOperationErrorCode.VerificationMismatch;
            return false;
        }

        if ((actualId.Attributes & FileAttributeReparsePoint) != 0)
        {
            var reparseCheck = ReparsePointInspector.Inspect(item.FullPath);
            if (reparseCheck.IsUnsupportedReparsePoint)
            {
                errorCode = FileOperationErrorCode.UnsupportedReparsePoint;
                return false;
            }
        }

        if (!item.IsDirectory && (actualId.Attributes & FileAttributeReadOnly) != 0)
        {
            errorCode = FileOperationErrorCode.ReadOnlyProtected;
            return false;
        }

        // 4. Delete the verified open handle directly (no second path lookup; dirs only succeed if empty).
        if (!FileIdentity.TryMarkForDeletion(handle, out var delErr))
        {
            win32Error = delErr;
            errorCode = delErr == ErrorAccessDenied ? FileOperationErrorCode.AccessDenied : FileOperationErrorCode.IoError;
            return false;
        }

        errorCode = FileOperationErrorCode.None;
        return true;
    }

    private static FileOperationResult? ScanTreeForDelete(
        string rootDir,
        string rootParentDir,
        FileObjectId rootId,
        FileObjectId rootParentId,
        List<DeleteTarget> orderedTargets,
        Action<FileOperationProgress> reportProgress,
        CancellationToken token)
    {
        var files = new List<DeleteTarget>();
        var dirs = new List<(DeleteTarget Target, int Depth)>();
        var queue = new Queue<(string Path, FileObjectId Id, int Depth)>();

        dirs.Add((new DeleteTarget(rootDir, rootParentDir, IsDirectory: true, rootId, rootParentId), 0));
        queue.Enqueue((rootDir, rootId, 0));

        while (queue.Count > 0)
        {
            token.ThrowIfCancellationRequested();
            var (currentDir, currentDirId, depth) = queue.Dequeue();
            if (!FileIdentity.TryGet(currentDir, out var currentId) || !FileIdentity.SameId(currentId, currentDirId))
                return FileOperationResult.Failure(FileOperationKind.DeletePermanently, FileOperationErrorCode.VerificationMismatch,
                    sourcePath: currentDir, refreshPlan: new OperationRefreshPlan([rootParentDir]));

            FileOperationResult? entryError = null;

            var enumErr = Win32DirectoryEnumerator.Enumerate(currentDir, data =>
            {
                var name = data.GetFileName();
                var fullChild = Path.Combine(currentDir, name);
                var attrs = data.dwFileAttributes;

                if ((attrs & FileAttributeReparsePoint) != 0 &&
                    !ReparsePointInspector.IsSupportedTransparentReparseTag(data.dwReserved0))
                {
                    entryError = FileOperationResult.Failure(
                        FileOperationKind.DeletePermanently,
                        FileOperationErrorCode.UnsupportedReparsePoint,
                        sourcePath: fullChild,
                        failedPhase: FileOperationPhase.Scanning);
                    return false;
                }

                if (!FileIdentity.TryGet(fullChild, out var childId))
                {
                    var idErr = Marshal.GetLastPInvokeError();
                    entryError = FileSystemOperations.MapWin32Failure(FileOperationKind.DeletePermanently, idErr == 0 ? ErrorAccessDenied : idErr, fullChild, null, FileOperationPhase.Scanning);
                    return false;
                }

                if ((attrs & FileAttributeDirectory) != 0)
                {
                    dirs.Add((new DeleteTarget(fullChild, currentDir, IsDirectory: true, childId, currentDirId), depth + 1));
                    queue.Enqueue((fullChild, childId, depth + 1));
                }
                else
                {
                    if ((attrs & FileAttributeReadOnly) != 0)
                    {
                        entryError = FileOperationResult.Failure(
                            FileOperationKind.DeletePermanently,
                            FileOperationErrorCode.ReadOnlyProtected,
                            sourcePath: fullChild,
                            failedPhase: FileOperationPhase.Scanning);
                        return false;
                    }

                    files.Add(new DeleteTarget(fullChild, currentDir, IsDirectory: false, childId, currentDirId));
                }

                reportProgress(new FileOperationProgress(
                    FileOperationKind.DeletePermanently,
                    FileOperationPhase.Scanning,
                    TotalItems: files.Count + dirs.Count,
                    IsIndeterminate: true,
                    CanCancel: true));
                return true;
            }, token);

            if (entryError is not null)
                return entryError;

            if (enumErr != 0)
                return FileSystemOperations.MapWin32Failure(FileOperationKind.DeletePermanently, enumErr, currentDir, null, FileOperationPhase.Scanning);
        }

        // Order: all files first, then directories from deepest leaves up to root.
        orderedTargets.AddRange(files);
        foreach (var (target, _) in dirs.OrderByDescending(static d => d.Depth))
            orderedTargets.Add(target);

        return null;
    }

    private readonly record struct DeleteTarget(
        string FullPath,
        string ParentPath,
        bool IsDirectory,
        FileObjectId ExpectedId,
        FileObjectId ExpectedParentId);

    [LibraryImport("kernel32.dll", StringMarshalling = StringMarshalling.Utf16, SetLastError = true)]
    private static partial SafeFileHandle CreateFileW(
        string lpFileName,
        uint dwDesiredAccess,
        uint dwShareMode,
        nint lpSecurityAttributes,
        uint dwCreationDisposition,
        uint dwFlagsAndAttributes,
        nint hTemplateFile);
}

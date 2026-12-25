using System.Runtime.InteropServices;
using Paelyx.Twyx.Application.Navigation;
using Paelyx.Twyx.Application.Operations;

namespace Paelyx.Twyx.FileSystem;

internal static partial class DeleteEngine
{
    private const int ErrorFileNotFound = 2;
    private const int ErrorAccessDenied = 5;
    private const int ErrorDirNotEmpty = 145;

    private const uint FileAttributeReadOnly = 0x00000001;
    private const uint FileAttributeDirectory = 0x00000010;
    private const uint FileAttributeReparsePoint = 0x00000400;

    private const int FindExInfoBasic = 1;
    private const int FindExSearchNameMatch = 0;

    public static FileOperationResult ExecuteDeletePermanently(
        string targetPath,
        Action<FileOperationProgress> reportProgress,
        CancellationToken token)
    {
        var displayTarget = Win32PathHelper.ToDisplayPath(targetPath);
        var parentDir = PathComparison.GetParentPath(displayTarget);
        if (string.IsNullOrEmpty(parentDir))
        {
            return FileOperationResult.Failure(
                FileOperationKind.DeletePermanently,
                FileOperationErrorCode.InvalidPath,
                $"Cannot delete root path: {displayTarget}",
                sourcePath: displayTarget);
        }

        var inspection = ReparsePointInspector.Inspect(displayTarget);
        if (!inspection.Exists)
        {
            return FileOperationResult.Failure(
                FileOperationKind.DeletePermanently,
                inspection.Win32Error == ErrorAccessDenied
                    ? FileOperationErrorCode.AccessDenied
                    : FileOperationErrorCode.NotFound,
                inspection.Win32Error == ErrorAccessDenied
                    ? $"Access denied: {displayTarget}"
                    : $"Item not found: {displayTarget}",
                sourcePath: displayTarget);
        }

        if (inspection.IsUnsupportedReparsePoint)
        {
            return FileOperationResult.Failure(
                FileOperationKind.DeletePermanently,
                FileOperationErrorCode.UnsupportedReparsePoint,
                $"Unsupported link or reparse point: {displayTarget}",
                sourcePath: displayTarget);
        }

        if (!inspection.IsDirectory && inspection.IsReadOnly)
        {
            return FileOperationResult.Failure(
                FileOperationKind.DeletePermanently,
                FileOperationErrorCode.ReadOnlyProtected,
                $"Cannot permanently delete read-only file: {displayTarget}",
                sourcePath: displayTarget);
        }

        // 1. Collect deletion plan from leaves to root, checking traversal, links, and ReadOnly before modifying anything.
        reportProgress(new FileOperationProgress(
            FileOperationKind.DeletePermanently,
            FileOperationPhase.Scanning,
            IsIndeterminate: true,
            CanCancel: true));

        var items = new List<DeleteTarget>();
        if (!inspection.IsDirectory)
        {
            items.Add(new DeleteTarget(displayTarget, IsDirectory: false));
        }
        else
        {
            var scanErr = ScanTreeForDelete(displayTarget, items, reportProgress, token);
            if (scanErr is not null)
                return scanErr;
        }

        // 2. Delete one item at a time from leaves to root, checking cancellation between items.
        var total = items.Count;
        var deletedCount = 0;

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
                        cancelled: true);
                }

                return FileOperationResult.Failure(
                    FileOperationKind.DeletePermanently,
                    FileOperationErrorCode.PartialCompletion,
                    detail: $"Permanent deletion was cancelled after deleting {deletedCount} of {total} items. Already deleted items cannot be recovered.",
                    sourcePath: displayTarget,
                    refreshPlan: new OperationRefreshPlan(
                        [parentDir],
                        SelectionKind: RefreshSelectionKind.PreserveCurrent),
                    deletedCount: deletedCount,
                    stoppedPath: item.FullPath,
                    cancelled: true);
            }

            var extended = Win32PathHelper.ToExtendedPath(item.FullPath);
            var ok = item.IsDirectory ? RemoveDirectoryW(extended) : DeleteFileW(extended);

            if (!ok)
            {
                var err = Marshal.GetLastPInvokeError();
                var reason = item.IsDirectory && err == ErrorDirNotEmpty
                    ? $"Directory is not empty: {item.FullPath}"
                    : $"Failed to delete '{item.FullPath}' (Win32 {err}: {Marshal.GetPInvokeErrorMessage(err)}).";

                var code = deletedCount > 0
                    ? FileOperationErrorCode.PartialCompletion
                    : err == ErrorAccessDenied ? FileOperationErrorCode.AccessDenied : FileOperationErrorCode.IoError;

                return FileOperationResult.Failure(
                    FileOperationKind.DeletePermanently,
                    code,
                    detail: deletedCount > 0
                        ? $"{reason}\n{deletedCount} items were already permanently deleted before stopping."
                        : reason,
                    sourcePath: displayTarget,
                    refreshPlan: deletedCount > 0
                        ? new OperationRefreshPlan([parentDir], SelectionKind: RefreshSelectionKind.PreserveCurrent)
                        : null,
                    deletedCount: deletedCount,
                    stoppedPath: item.FullPath);
            }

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
                DeletedPath: inspection.IsDirectory ? displayTarget : null),
            deletedCount: deletedCount);
    }

    private static FileOperationResult? ScanTreeForDelete(
        string rootDir,
        List<DeleteTarget> orderedTargets,
        Action<FileOperationProgress> reportProgress,
        CancellationToken token)
    {
        var files = new List<DeleteTarget>();
        var dirs = new List<(string Path, int Depth)>();
        var queue = new Queue<(string Path, int Depth)>();

        dirs.Add((rootDir, 0));
        queue.Enqueue((rootDir, 0));

        while (queue.Count > 0)
        {
            token.ThrowIfCancellationRequested();
            var (currentDir, depth) = queue.Dequeue();

            var search = Path.Combine(Win32PathHelper.ToExtendedPath(currentDir), "*");
            var handle = FindFirstFileExW(search, FindExInfoBasic, out var data, FindExSearchNameMatch, 0, 0);
            if (handle == new nint(-1))
            {
                var err = Marshal.GetLastPInvokeError();
                if (err == ErrorFileNotFound)
                    continue;
                return FileSystemOperations.MapWin32Failure(FileOperationKind.DeletePermanently, err, currentDir, null);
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
                    var attrs = data.dwFileAttributes;

                    if ((attrs & FileAttributeReparsePoint) != 0 &&
                        !ReparsePointInspector.IsSupportedTransparentReparseTag(data.dwReserved0))
                    {
                        return FileOperationResult.Failure(
                            FileOperationKind.DeletePermanently,
                            FileOperationErrorCode.UnsupportedReparsePoint,
                            $"Unsupported link or reparse point: {fullChild}",
                            sourcePath: fullChild);
                    }

                    if ((attrs & FileAttributeDirectory) != 0)
                    {
                        dirs.Add((fullChild, depth + 1));
                        queue.Enqueue((fullChild, depth + 1));
                    }
                    else
                    {
                        if ((attrs & FileAttributeReadOnly) != 0)
                        {
                            return FileOperationResult.Failure(
                                FileOperationKind.DeletePermanently,
                                FileOperationErrorCode.ReadOnlyProtected,
                                $"Cannot permanently delete read-only file: {fullChild}",
                                sourcePath: fullChild);
                        }

                        files.Add(new DeleteTarget(fullChild, IsDirectory: false));
                    }

                    reportProgress(new FileOperationProgress(
                        FileOperationKind.DeletePermanently,
                        FileOperationPhase.Scanning,
                        TotalItems: files.Count + dirs.Count,
                        IsIndeterminate: true,
                        CanCancel: true));
                } while (FindNextFileW(handle, out data));
            }
            finally
            {
                FindClose(handle);
            }
        }

        // Order: all files first, then directories from deepest leaves up to root.
        orderedTargets.AddRange(files);
        foreach (var (dirPath, _) in dirs.OrderByDescending(static d => d.Depth))
            orderedTargets.Add(new DeleteTarget(dirPath, IsDirectory: true));

        return null;
    }

    private readonly record struct DeleteTarget(string FullPath, bool IsDirectory);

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
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool DeleteFileW(string lpFileName);

    [LibraryImport("kernel32.dll", StringMarshalling = StringMarshalling.Utf16, SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool RemoveDirectoryW(string lpPathName);
}

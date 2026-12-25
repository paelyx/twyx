using System.Runtime.InteropServices;
using System.Security;
using Paelyx.Twyx.Application.Navigation;
using Paelyx.Twyx.Application.Operations;

namespace Paelyx.Twyx.FileSystem;

public sealed partial class FileSystemOperations : IFileOperations
{
    private const int ErrorFileNotFound = 2;
    private const int ErrorPathNotFound = 3;
    private const int ErrorAccessDenied = 5;
    private const int ErrorSharingViolation = 32;
    private const int ErrorFileExists = 80;
    private const int ErrorAlreadyExists = 183;

    public PathProbeKind ProbePath(string path)
    {
        var inspection = ReparsePointInspector.Inspect(path);
        if (!inspection.Exists)
        {
            return inspection.Win32Error is ErrorAccessDenied
                ? PathProbeKind.Inaccessible
                : PathProbeKind.Missing;
        }

        if (inspection.IsUnsupportedReparsePoint)
            return PathProbeKind.UnsupportedReparsePoint;

        return inspection.IsDirectory ? PathProbeKind.Directory : PathProbeKind.File;
    }

    public FileOperationResult Rename(string sourcePath, string newName, bool isDirectory, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();

        var displaySource = Win32PathHelper.ToDisplayPath(sourcePath);
        if (EntryNameValidator.ValidateSingleName(newName) is not null)
        {
            return FileOperationResult.Failure(
                FileOperationKind.Rename,
                FileOperationErrorCode.InvalidPath,
                sourcePath: displaySource);
        }

        var parentDir = PathComparison.GetParentPath(displaySource);
        if (string.IsNullOrEmpty(parentDir))
        {
            return FileOperationResult.Failure(
                FileOperationKind.Rename,
                FileOperationErrorCode.InvalidPath,
                sourcePath: displaySource);
        }

        var inspection = ReparsePointInspector.Inspect(displaySource);
        if (!inspection.Exists)
        {
            return FileOperationResult.Failure(
                FileOperationKind.Rename,
                inspection.Win32Error == ErrorAccessDenied
                    ? FileOperationErrorCode.AccessDenied
                    : FileOperationErrorCode.NotFound,
                sourcePath: displaySource,
                win32Error: inspection.Win32Error);
        }

        if (inspection.IsUnsupportedReparsePoint)
        {
            return FileOperationResult.Failure(
                FileOperationKind.Rename,
                FileOperationErrorCode.UnsupportedReparsePoint,
                sourcePath: displaySource);
        }

        var oldName = Path.GetFileName(Path.TrimEndingDirectorySeparator(displaySource));
        var targetPath = Path.Combine(parentDir, newName);

        if (string.Equals(oldName, newName, StringComparison.Ordinal))
        {
            return FileOperationResult.Success(
                FileOperationKind.Rename,
                sourcePath: displaySource,
                targetPath: targetPath);
        }

        var isCaseOnly = string.Equals(oldName, newName, StringComparison.OrdinalIgnoreCase);
        var srcWin32 = Win32PathHelper.ToExtendedPath(displaySource);
        var dstWin32 = Win32PathHelper.ToExtendedPath(targetPath);

        if (isCaseOnly)
        {
            var targetInspection = ReparsePointInspector.Inspect(targetPath);
            if (targetInspection.Exists && !FileIdentity.AreSameObject(displaySource, targetPath))
            {
                return FileOperationResult.Failure(
                    FileOperationKind.Rename,
                    FileOperationErrorCode.NameAlreadyExists,
                    sourcePath: displaySource,
                    targetPath: targetPath);
            }
        }
        else
        {
            var targetInspection = ReparsePointInspector.Inspect(targetPath);
            if (targetInspection.Exists)
            {
                return FileOperationResult.Failure(
                    FileOperationKind.Rename,
                    FileOperationErrorCode.NameAlreadyExists,
                    sourcePath: displaySource,
                    targetPath: targetPath);
            }
        }

        if (MoveFileExW(srcWin32, dstWin32, dwFlags: 0))
        {
            return FileOperationResult.Success(
                FileOperationKind.Rename,
                sourcePath: displaySource,
                targetPath: targetPath,
                refreshPlan: new OperationRefreshPlan(
                    [parentDir],
                    SelectionKind: RefreshSelectionKind.SelectName,
                    TargetParentPath: parentDir,
                    TargetEntryName: newName,
                    RenamedPath: new PathRename(displaySource, targetPath)));
        }

        var err = Marshal.GetLastPInvokeError();

        if (isCaseOnly && err is ErrorAlreadyExists or ErrorFileExists)
        {
            var twoStep = TryTwoStepCaseRename(
                parentDir, displaySource, targetPath, srcWin32, dstWin32, newName,
                static (src, dst) => MoveFileExW(src, dst, dwFlags: 0) ? 0 : Marshal.GetLastPInvokeError());
            if (twoStep is not null)
                return twoStep;
        }

        return MapWin32Failure(FileOperationKind.Rename, err, displaySource, targetPath);
    }

    public FileOperationResult CreateEmptyFile(string parentDirectory, string fileName, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();

        var displayParent = Win32PathHelper.ToDisplayPath(parentDirectory);
        if (EntryNameValidator.ValidateSingleName(fileName) is not null)
        {
            return FileOperationResult.Failure(
                FileOperationKind.CreateFile,
                FileOperationErrorCode.InvalidPath,
                targetPath: displayParent);
        }

        var parentInspection = ReparsePointInspector.Inspect(displayParent);
        if (!parentInspection.Exists || !parentInspection.IsDirectory)
        {
            return FileOperationResult.Failure(
                FileOperationKind.CreateFile,
                FileOperationErrorCode.ParentNotFound,
                targetPath: displayParent);
        }

        var targetPath = Path.Combine(displayParent, fileName);
        var targetInspection = ReparsePointInspector.Inspect(targetPath);
        if (targetInspection.Exists)
        {
            return FileOperationResult.Failure(
                FileOperationKind.CreateFile,
                FileOperationErrorCode.NameAlreadyExists,
                targetPath: targetPath);
        }

        try
        {
            using var stream = new FileStream(
                Win32PathHelper.ToExtendedPath(targetPath),
                FileMode.CreateNew,
                FileAccess.Write,
                FileShare.None);

            return FileOperationResult.Success(
                FileOperationKind.CreateFile,
                targetPath: targetPath,
                refreshPlan: new OperationRefreshPlan(
                    [displayParent],
                    SelectionKind: RefreshSelectionKind.SelectName,
                    TargetParentPath: displayParent,
                    TargetEntryName: fileName));
        }
        catch (IOException ex)
        {
            var win32 = ex.HResult & 0xFFFF;
            if (win32 is ErrorFileExists or ErrorAlreadyExists || ReparsePointInspector.Inspect(targetPath).Exists)
            {
                return FileOperationResult.Failure(
                    FileOperationKind.CreateFile,
                    FileOperationErrorCode.NameAlreadyExists,
                    targetPath: targetPath,
                    win32Error: win32);
            }

            if (win32 is ErrorPathNotFound or ErrorFileNotFound)
            {
                return FileOperationResult.Failure(
                    FileOperationKind.CreateFile,
                    FileOperationErrorCode.ParentNotFound,
                    targetPath: targetPath,
                    win32Error: win32);
            }

            return FileOperationResult.Failure(
                FileOperationKind.CreateFile,
                FileOperationErrorCode.IoError,
                targetPath: targetPath,
                win32Error: win32);
        }
        catch (Exception ex) when (ex is UnauthorizedAccessException or SecurityException)
        {
            return FileOperationResult.Failure(
                FileOperationKind.CreateFile,
                FileOperationErrorCode.AccessDenied,
                targetPath: targetPath);
        }
    }

    public FileOperationResult CreateDirectory(string parentDirectory, string folderName, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();

        var displayParent = Win32PathHelper.ToDisplayPath(parentDirectory);
        if (EntryNameValidator.ValidateSingleName(folderName) is not null)
        {
            return FileOperationResult.Failure(
                FileOperationKind.CreateDirectory,
                FileOperationErrorCode.InvalidPath,
                targetPath: displayParent);
        }

        var parentInspection = ReparsePointInspector.Inspect(displayParent);
        if (!parentInspection.Exists || !parentInspection.IsDirectory)
        {
            return FileOperationResult.Failure(
                FileOperationKind.CreateDirectory,
                parentInspection.Win32Error == ErrorAccessDenied
                    ? FileOperationErrorCode.AccessDenied
                    : FileOperationErrorCode.ParentNotFound,
                targetPath: displayParent,
                win32Error: parentInspection.Win32Error == 0 ? null : parentInspection.Win32Error);
        }

        var targetPath = Path.Combine(displayParent, folderName);
        if (ReparsePointInspector.Inspect(targetPath).Exists)
        {
            return FileOperationResult.Failure(
                FileOperationKind.CreateDirectory,
                FileOperationErrorCode.NameAlreadyExists,
                targetPath: targetPath);
        }

        var targetWin32 = Win32PathHelper.ToExtendedPath(targetPath);
        if (CreateDirectoryW(targetWin32, 0))
        {
            return FileOperationResult.Success(
                FileOperationKind.CreateDirectory,
                targetPath: targetPath,
                refreshPlan: new OperationRefreshPlan(
                    [displayParent],
                    SelectionKind: RefreshSelectionKind.SelectName,
                    TargetParentPath: displayParent,
                    TargetEntryName: folderName));
        }

        var err = Marshal.GetLastPInvokeError();
        return MapWin32Failure(FileOperationKind.CreateDirectory, err, null, targetPath);
    }

    public FileOperationResult Copy(
        string sourcePath,
        string destinationPath,
        Action<FileOperationProgress> reportProgress,
        CancellationToken token) =>
        CopyEngine.ExecuteCopy(FileOperationKind.Copy, sourcePath, destinationPath, reportProgress, token).Result;

    public FileOperationResult Move(
        string sourcePath,
        string destinationPath,
        Action<FileOperationProgress> reportProgress,
        CancellationToken token) =>
        MoveEngine.ExecuteMove(sourcePath, destinationPath, reportProgress, token);

    public FileOperationResult PrepareDeletion(string path, bool isDirectory, FileOperationKind kind, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        return DeleteEngine.Prepare(path, isDirectory, kind);
    }

    public FileOperationResult DeletePermanently(
        DeletionTarget target,
        Action<FileOperationProgress> reportProgress,
        CancellationToken token) =>
        DeleteEngine.ExecuteDeletePermanently(target, reportProgress, token);

    internal static FileOperationResult? TryTwoStepCaseRename(
        string parentDir,
        string displaySource,
        string targetPath,
        string srcWin32,
        string dstWin32,
        string newName,
        Func<string, string, int> moveWin32)
    {
        for (var attempt = 0; attempt < 8; attempt++)
        {
            var tempName = $"~twyx-{Guid.NewGuid().ToString("N")[..10]}.tmp";
            var tempPath = Path.Combine(parentDir, tempName);
            var tempWin32 = Win32PathHelper.ToExtendedPath(tempPath);

            var step1Err = moveWin32(srcWin32, tempWin32);
            if (step1Err != 0)
            {
                if (step1Err is ErrorAlreadyExists or ErrorFileExists)
                    continue;
                return MapWin32Failure(FileOperationKind.Rename, step1Err, displaySource, targetPath);
            }

            var step2Err = moveWin32(tempWin32, dstWin32);
            if (step2Err == 0)
            {
                return FileOperationResult.Success(
                    FileOperationKind.Rename,
                    sourcePath: displaySource,
                    targetPath: targetPath,
                    refreshPlan: new OperationRefreshPlan(
                        [parentDir],
                        SelectionKind: RefreshSelectionKind.SelectName,
                        TargetParentPath: parentDir,
                        TargetEntryName: newName,
                        RenamedPath: new PathRename(displaySource, targetPath)));
            }

            // Roll back temp name to original name and verify rollback succeeded!
            var rollbackErr = moveWin32(tempWin32, srcWin32);
            if (rollbackErr != 0)
            {
                return FileOperationResult.Failure(
                    FileOperationKind.Rename,
                    FileOperationErrorCode.PartialCompletion,
                    sourcePath: displaySource,
                    targetPath: targetPath,
                    cleanupFailedPath: tempPath,
                    win32Error: rollbackErr,
                    refreshPlan: new OperationRefreshPlan(
                        [parentDir],
                        SelectionKind: RefreshSelectionKind.PreserveCurrent,
                        RenamedPath: new PathRename(displaySource, tempPath)));
            }

            return MapWin32Failure(FileOperationKind.Rename, step2Err, displaySource, targetPath);
        }

        return null;
    }

    internal static FileOperationResult MapWin32Failure(
        FileOperationKind kind,
        int win32Error,
        string? sourcePath,
        string? targetPath,
        FileOperationPhase? failedPhase = null)
    {
        var code = win32Error switch
        {
            ErrorAlreadyExists or ErrorFileExists => FileOperationErrorCode.NameAlreadyExists,
            ErrorFileNotFound => FileOperationErrorCode.NotFound,
            ErrorPathNotFound => FileOperationErrorCode.ParentNotFound,
            ErrorAccessDenied or ErrorSharingViolation => FileOperationErrorCode.AccessDenied,
            _ => FileOperationErrorCode.IoError
        };

        return FileOperationResult.Failure(
            kind,
            code,
            sourcePath: sourcePath,
            targetPath: targetPath,
            win32Error: win32Error,
            failedPhase: failedPhase);
    }

    [LibraryImport("kernel32.dll", StringMarshalling = StringMarshalling.Utf16, SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    internal static partial bool MoveFileExW(string lpExistingFileName, string lpNewFileName, uint dwFlags);

    [LibraryImport("kernel32.dll", StringMarshalling = StringMarshalling.Utf16, SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool CreateDirectoryW(string lpPathName, nint lpSecurityAttributes);
}

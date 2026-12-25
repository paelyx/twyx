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
    private const int ErrorNotSameDevice = 17;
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
                $"Invalid name: '{newName}'.",
                sourcePath: displaySource);
        }

        var parentDir = PathComparison.GetParentPath(displaySource);
        if (string.IsNullOrEmpty(parentDir))
        {
            return FileOperationResult.Failure(
                FileOperationKind.Rename,
                FileOperationErrorCode.InvalidPath,
                "Cannot rename a root directory.",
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
                inspection.Win32Error == ErrorAccessDenied
                    ? $"Access denied: {displaySource}"
                    : $"Item not found: {displaySource}",
                sourcePath: displaySource);
        }

        if (inspection.IsUnsupportedReparsePoint)
        {
            return FileOperationResult.Failure(
                FileOperationKind.Rename,
                FileOperationErrorCode.UnsupportedReparsePoint,
                $"Unsupported link or reparse point: {displaySource}",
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
            // Case-only match does NOT automatically imply conflict; check object identity
            // (handles case-sensitive NTFS directories where file.txt and File.txt can both exist!).
            var targetInspection = ReparsePointInspector.Inspect(targetPath);
            if (targetInspection.Exists && !FileIdentity.AreSameObject(displaySource, targetPath))
            {
                return FileOperationResult.Failure(
                    FileOperationKind.Rename,
                    FileOperationErrorCode.NameAlreadyExists,
                    "Name already exists",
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
                    "Name already exists",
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

        // Some non-NTFS filesystems (e.g. FAT32/exFAT) may reject direct case-only rename with ERROR_ALREADY_EXISTS.
        if (isCaseOnly && err is ErrorAlreadyExists or ErrorFileExists)
        {
            var twoStep = TryTwoStepCaseRename(parentDir, displaySource, targetPath, srcWin32, dstWin32, newName);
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
                $"Invalid file name: '{fileName}'.",
                targetPath: displayParent);
        }

        var parentInspection = ReparsePointInspector.Inspect(displayParent);
        if (!parentInspection.Exists || !parentInspection.IsDirectory)
        {
            return FileOperationResult.Failure(
                FileOperationKind.CreateFile,
                FileOperationErrorCode.ParentNotFound,
                $"Target folder does not exist: {displayParent}",
                targetPath: displayParent);
        }

        var targetPath = Path.Combine(displayParent, fileName);
        var targetInspection = ReparsePointInspector.Inspect(targetPath);
        if (targetInspection.Exists)
        {
            return FileOperationResult.Failure(
                FileOperationKind.CreateFile,
                FileOperationErrorCode.NameAlreadyExists,
                "Name already exists",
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
                    "Name already exists",
                    targetPath: targetPath);
            }

            if (win32 is ErrorPathNotFound or ErrorFileNotFound)
            {
                return FileOperationResult.Failure(
                    FileOperationKind.CreateFile,
                    FileOperationErrorCode.ParentNotFound,
                    $"Target folder does not exist: {displayParent}",
                    targetPath: targetPath);
            }

            return FileOperationResult.Failure(
                FileOperationKind.CreateFile,
                FileOperationErrorCode.IoError,
                ex.Message,
                targetPath: targetPath);
        }
        catch (Exception ex) when (ex is UnauthorizedAccessException or SecurityException)
        {
            return FileOperationResult.Failure(
                FileOperationKind.CreateFile,
                FileOperationErrorCode.AccessDenied,
                $"Access denied: {targetPath}",
                targetPath: targetPath);
        }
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

    public FileOperationResult DeletePermanently(
        string targetPath,
        Action<FileOperationProgress> reportProgress,
        CancellationToken token) =>
        DeleteEngine.ExecuteDeletePermanently(targetPath, reportProgress, token);

    private static FileOperationResult? TryTwoStepCaseRename(
        string parentDir,
        string displaySource,
        string targetPath,
        string srcWin32,
        string dstWin32,
        string newName)
    {
        for (var attempt = 0; attempt < 8; attempt++)
        {
            var tempName = $"~twyx-{Guid.NewGuid().ToString("N")[..10]}.tmp";
            var tempPath = Path.Combine(parentDir, tempName);
            var tempWin32 = Win32PathHelper.ToExtendedPath(tempPath);

            if (!MoveFileExW(srcWin32, tempWin32, dwFlags: 0))
            {
                var step1Err = Marshal.GetLastPInvokeError();
                if (step1Err is ErrorAlreadyExists or ErrorFileExists)
                    continue;
                return MapWin32Failure(FileOperationKind.Rename, step1Err, displaySource, targetPath);
            }

            if (MoveFileExW(tempWin32, dstWin32, dwFlags: 0))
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

            var step2Err = Marshal.GetLastPInvokeError();
            // Roll back temp name to original name.
            MoveFileExW(tempWin32, srcWin32, dwFlags: 0);
            return MapWin32Failure(FileOperationKind.Rename, step2Err, displaySource, targetPath);
        }

        return null;
    }

    internal static FileOperationResult MapWin32Failure(
        FileOperationKind kind,
        int win32Error,
        string? sourcePath,
        string? targetPath)
    {
        var (code, message) = win32Error switch
        {
            ErrorAlreadyExists or ErrorFileExists => (FileOperationErrorCode.NameAlreadyExists, "Name already exists"),
            ErrorFileNotFound => (FileOperationErrorCode.NotFound, $"Item not found: {sourcePath ?? targetPath}"),
            ErrorPathNotFound => (FileOperationErrorCode.ParentNotFound, $"Path not found: {targetPath ?? sourcePath}"),
            ErrorAccessDenied => (FileOperationErrorCode.AccessDenied, $"Access denied: {targetPath ?? sourcePath}"),
            ErrorSharingViolation => (FileOperationErrorCode.AccessDenied, $"Item is in use by another process: {sourcePath ?? targetPath}"),
            _ => (FileOperationErrorCode.IoError, $"File system error ({win32Error}): {Marshal.GetPInvokeErrorMessage(win32Error)}")
        };

        return FileOperationResult.Failure(kind, code, message, sourcePath: sourcePath, targetPath: targetPath);
    }

    [LibraryImport("kernel32.dll", StringMarshalling = StringMarshalling.Utf16, SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    internal static partial bool MoveFileExW(string lpExistingFileName, string lpNewFileName, uint dwFlags);
}

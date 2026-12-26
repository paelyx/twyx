using System.Runtime.InteropServices;
using System.Security;
using Paelyx.Twyx.Application.Navigation.Refresh;
using Paelyx.Twyx.Application.Operations;
using Paelyx.Twyx.Application.Operations.Validation;
using Paelyx.Twyx.FileSystem.Inspection;
using Paelyx.Twyx.FileSystem.Interop;

namespace Paelyx.Twyx.FileSystem.Operations;

internal static class CreateEngine
{
    public static FileOperationResult CreateEmptyFile(string parentDirectory, string fileName, CancellationToken token)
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

        using var parents = new DirectoryGuard();
        if (CheckParent(parents, displayParent, FileOperationKind.CreateFile) is { } failure)
            return failure;

        var targetPath = Path.Combine(displayParent, fileName);
        if (ReparsePointInspector.Inspect(targetPath).Exists)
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

            return CreateSuccessResult(FileOperationKind.CreateFile, displayParent, targetPath, fileName);
        }
        catch (IOException ex)
        {
            var win32 = FileOperationResult.GetSystemErrorCode(ex);
            if (win32 is Win32Constants.ErrorFileExists or Win32Constants.ErrorAlreadyExists ||
                ReparsePointInspector.Inspect(targetPath).Exists)
            {
                return FileOperationResult.Failure(
                    FileOperationKind.CreateFile,
                    FileOperationErrorCode.NameAlreadyExists,
                    targetPath: targetPath,
                    win32Error: win32);
            }

            if (win32 is Win32Constants.ErrorPathNotFound or Win32Constants.ErrorFileNotFound)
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

    public static FileOperationResult CreateDirectory(string parentDirectory, string folderName, CancellationToken token)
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

        using var parents = new DirectoryGuard();
        if (CheckParent(parents, displayParent, FileOperationKind.CreateDirectory) is { } failure)
            return failure;

        var targetPath = Path.Combine(displayParent, folderName);
        if (ReparsePointInspector.Inspect(targetPath).Exists)
        {
            return FileOperationResult.Failure(
                FileOperationKind.CreateDirectory,
                FileOperationErrorCode.NameAlreadyExists,
                targetPath: targetPath);
        }

        var targetWin32 = Win32PathHelper.ToExtendedPath(targetPath);
        if (Kernel32.CreateDirectoryW(targetWin32, 0))
            return CreateSuccessResult(FileOperationKind.CreateDirectory, displayParent, targetPath, folderName);

        var err = Marshal.GetLastPInvokeError();
        return Win32ErrorMapper.MapFailure(FileOperationKind.CreateDirectory, err, null, targetPath);
    }

    private static FileOperationResult? CheckParent(DirectoryGuard parents, string parent, FileOperationKind kind)
    {
        var error = parents.HoldChain(parent);
        if (error == FileOperationErrorCode.None)
            return null;

        if (error == FileOperationErrorCode.VerificationMismatch)
        {
            error = parents.OpenError switch
            {
                Win32Constants.ErrorAccessDenied or Win32Constants.ErrorSharingViolation => FileOperationErrorCode.AccessDenied,
                Win32Constants.ErrorFileNotFound or Win32Constants.ErrorPathNotFound or 0 => FileOperationErrorCode.ParentNotFound,
                _ => FileOperationErrorCode.IoError
            };
        }

        return FileOperationResult.Failure(kind, error, targetPath: parent,
            win32Error: parents.OpenError == 0 ? null : parents.OpenError);
    }

    private static FileOperationResult CreateSuccessResult(
        FileOperationKind kind,
        string displayParent,
        string targetPath,
        string entryName) =>
        FileOperationResult.Success(
            kind,
            targetPath: targetPath,
            refreshPlan: new OperationRefreshPlan(
                [displayParent],
                SelectionKind: RefreshSelectionKind.SelectName,
                TargetParentPath: displayParent,
                TargetEntryName: entryName));
}

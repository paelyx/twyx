using System.Runtime.InteropServices;
using Paelyx.Twyx.Application.Navigation.Refresh;
using Paelyx.Twyx.Application.Operations;
using Paelyx.Twyx.Application.Operations.Validation;
using Paelyx.Twyx.Application.Paths;
using Paelyx.Twyx.FileSystem.Inspection;
using Paelyx.Twyx.FileSystem.Interop;

namespace Paelyx.Twyx.FileSystem.Operations;

internal static class RenameEngine
{
    public static FileOperationResult Rename(string sourcePath, string newName, bool isDirectory, CancellationToken token)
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
                inspection.Win32Error == Win32Constants.ErrorAccessDenied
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

        var oldName = PathComparison.GetEntryName(displaySource);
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

        var targetInspection = ReparsePointInspector.Inspect(targetPath);
        if (targetInspection.Exists && (!isCaseOnly || !FileIdentity.AreSameObject(displaySource, targetPath)))
        {
            return FileOperationResult.Failure(
                FileOperationKind.Rename,
                FileOperationErrorCode.NameAlreadyExists,
                sourcePath: displaySource,
                targetPath: targetPath);
        }

        if (Kernel32.MoveFileExW(srcWin32, dstWin32, dwFlags: 0))
            return CreateSuccessResult(parentDir, displaySource, targetPath, newName);

        var err = Marshal.GetLastPInvokeError();

        if (isCaseOnly && err is Win32Constants.ErrorAlreadyExists or Win32Constants.ErrorFileExists)
        {
            var twoStep = TryTwoStepCaseRename(
                parentDir,
                displaySource,
                targetPath,
                srcWin32,
                dstWin32,
                newName,
                static (src, dst) => Kernel32.MoveFileExW(src, dst, dwFlags: 0) ? 0 : Marshal.GetLastPInvokeError());
            if (twoStep is not null)
                return twoStep;
        }

        return Win32ErrorMapper.MapFailure(FileOperationKind.Rename, err, displaySource, targetPath);
    }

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
            var tempPath = Path.Combine(parentDir, Win32PathHelper.GenerateTempName());
            var tempWin32 = Win32PathHelper.ToExtendedPath(tempPath);

            var step1Err = moveWin32(srcWin32, tempWin32);
            if (step1Err != 0)
            {
                if (step1Err is Win32Constants.ErrorAlreadyExists or Win32Constants.ErrorFileExists)
                    continue;
                return Win32ErrorMapper.MapFailure(FileOperationKind.Rename, step1Err, displaySource, targetPath);
            }

            var step2Err = moveWin32(tempWin32, dstWin32);
            if (step2Err == 0)
                return CreateSuccessResult(parentDir, displaySource, targetPath, newName);

            // Roll back temp name to original name and verify rollback succeeded.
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

            return Win32ErrorMapper.MapFailure(FileOperationKind.Rename, step2Err, displaySource, targetPath);
        }

        return null;
    }

    private static FileOperationResult CreateSuccessResult(
        string parentDir,
        string displaySource,
        string targetPath,
        string newName) =>
        FileOperationResult.Success(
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

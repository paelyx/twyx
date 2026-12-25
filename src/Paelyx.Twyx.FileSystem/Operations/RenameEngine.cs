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

        using var parents = new DirectoryGuard();
        var parentError = parents.HoldChain(parentDir);
        if (parentError != FileOperationErrorCode.None)
            return FileOperationResult.Failure(FileOperationKind.Rename, parentError, sourcePath: displaySource);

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

        FileOperationResult Mismatch() => FileOperationResult.Failure(
            FileOperationKind.Rename, FileOperationErrorCode.VerificationMismatch, sourcePath: displaySource,
            refreshPlan: new OperationRefreshPlan([parentDir]));

        if (inspection.IsDirectory != isDirectory)
            return Mismatch();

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
        using var source = FileIdentity.OpenForRename(displaySource);
        if (source.IsInvalid)
            return Win32ErrorMapper.MapFailure(FileOperationKind.Rename, Marshal.GetLastPInvokeError(), displaySource, targetPath);

        if (!FileIdentity.TryGetFromHandle(source, out var id) ||
            ((id.Attributes & Win32Constants.FileAttributeDirectory) != 0) != isDirectory ||
            !DirectoryGuard.IsSupported(displaySource, id))
            return Mismatch();

        var targetInspection = ReparsePointInspector.Inspect(targetPath);
        if (targetInspection.Exists && (!isCaseOnly || !FileIdentity.AreSameObject(displaySource, targetPath)))
        {
            return FileOperationResult.Failure(
                FileOperationKind.Rename,
                FileOperationErrorCode.NameAlreadyExists,
                sourcePath: displaySource,
                targetPath: targetPath);
        }

        var err = Kernel32.RenameWithoutReplace(source, targetPath);
        if (err == 0)
            return CreateSuccessResult(parentDir, displaySource, targetPath, newName);

        if (isCaseOnly && err is Win32Constants.ErrorAlreadyExists or Win32Constants.ErrorFileExists)
        {
            var twoStep = TryTwoStepCaseRename(
                parentDir,
                displaySource,
                targetPath,
                newName,
                destination => Kernel32.RenameWithoutReplace(source, destination));
            if (twoStep is not null)
                return twoStep;
        }

        return Win32ErrorMapper.MapFailure(FileOperationKind.Rename, err, displaySource, targetPath);
    }

    internal static FileOperationResult? TryTwoStepCaseRename(
        string parentDir,
        string displaySource,
        string targetPath,
        string newName,
        Func<string, int> rename)
    {
        for (var attempt = 0; attempt < 8; attempt++)
        {
            var tempPath = Path.Combine(parentDir, Win32PathHelper.GenerateTempName());
            var step1Err = rename(tempPath);
            if (step1Err != 0)
            {
                if (step1Err is Win32Constants.ErrorAlreadyExists or Win32Constants.ErrorFileExists)
                    continue;
                return Win32ErrorMapper.MapFailure(FileOperationKind.Rename, step1Err, displaySource, targetPath);
            }

            var step2Err = rename(targetPath);
            if (step2Err == 0)
                return CreateSuccessResult(parentDir, displaySource, targetPath, newName);

            // Roll back temp name to original name and verify rollback succeeded.
            var rollbackErr = rename(displaySource);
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

using System.Runtime.InteropServices;
using Paelyx.Twyx.Application.Operations;
using Paelyx.Twyx.FileSystem.Inspection;
using Paelyx.Twyx.FileSystem.Interop;

namespace Paelyx.Twyx.FileSystem.Operations.Delete;

internal static class VerifiedItemDeleter
{
    public static bool TryDelete(
        DeletePlanItem item,
        out FileOperationErrorCode errorCode,
        out int? win32Error,
        out string? invalidatedPath)
    {
        errorCode = FileOperationErrorCode.IoError;
        win32Error = null;

        // 1. Verify parent directory has NOT been swapped (e.g. replaced with a junction).
        using var parents = new DirectoryGuard();
        var parentError = item.HoldChain(parents, includeSelf: false, out invalidatedPath);
        if (parentError != FileOperationErrorCode.None)
        {
            errorCode = parentError;
            if (parents.OpenError != 0)
                win32Error = parents.OpenError;
            return false;
        }

        // 2. Open target handle without following links and lock against concurrent replacement.
        var extended = Win32PathHelper.ToExtendedPath(item.FullPath);
        var flags = Win32Constants.FileFlagOpenReparsePoint |
                    (item.IsDirectory ? Win32Constants.FileFlagBackupSemantics : 0u);
        using var handle = Kernel32.CreateFileW(
            extended,
            Win32Constants.DeleteAccess | Win32Constants.FileReadAttributes,
            Win32Constants.FileShareRead,
            0,
            Win32Constants.OpenExisting,
            flags,
            0);

        if (handle.IsInvalid)
        {
            var err = Marshal.GetLastPInvokeError();
            win32Error = err;
            if (Win32ErrorMapper.IsMissing(err))
                invalidatedPath = item.FullPath;
            errorCode = err == Win32Constants.ErrorAccessDenied
                ? FileOperationErrorCode.AccessDenied
                : FileOperationErrorCode.IoError;
            return false;
        }

        // 3. Re-verify identity, type, reparse tag and read-only protection before deletion.
        if (!FileIdentity.TryGetFromHandle(handle, out var actualId))
        {
            errorCode = FileOperationErrorCode.VerificationMismatch;
            return false;
        }

        var isDirNow = (actualId.Attributes & Win32Constants.FileAttributeDirectory) != 0;
        if (isDirNow != item.IsDirectory || !FileIdentity.SameId(actualId, item.ExpectedId))
        {
            invalidatedPath = item.FullPath;
            errorCode = FileOperationErrorCode.VerificationMismatch;
            return false;
        }

        if (!DirectoryGuard.IsSupported(item.FullPath, actualId))
        {
            errorCode = FileOperationErrorCode.UnsupportedReparsePoint;
            return false;
        }

        if (!item.IsDirectory && (actualId.Attributes & Win32Constants.FileAttributeReadOnly) != 0)
        {
            errorCode = FileOperationErrorCode.ReadOnlyProtected;
            return false;
        }

        // 4. Delete the verified open handle directly (no second path lookup; dirs only succeed if empty).
        if (!FileHandleOperations.TryMarkForDeletion(handle, out var delErr))
        {
            win32Error = delErr;
            errorCode = delErr == Win32Constants.ErrorAccessDenied
                ? FileOperationErrorCode.AccessDenied
                : FileOperationErrorCode.IoError;
            return false;
        }

        errorCode = FileOperationErrorCode.None;
        return true;
    }
}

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
        out int? win32Error)
    {
        errorCode = FileOperationErrorCode.IoError;
        win32Error = null;

        // 1. Verify parent directory has NOT been swapped (e.g. replaced with a junction).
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
            errorCode = err == Win32Constants.ErrorAccessDenied
                ? FileOperationErrorCode.AccessDenied
                : FileOperationErrorCode.IoError;
            return false;
        }

        // 3. Re-verify identity, type, non-reparse, and non-ReadOnly directly on the open handle.
        if (!FileIdentity.TryGetFromHandle(handle, out var actualId) ||
            !FileIdentity.SameId(actualId, item.ExpectedId))
        {
            errorCode = FileOperationErrorCode.VerificationMismatch;
            return false;
        }

        var isDirNow = (actualId.Attributes & Win32Constants.FileAttributeDirectory) != 0;
        if (isDirNow != item.IsDirectory)
        {
            errorCode = FileOperationErrorCode.VerificationMismatch;
            return false;
        }

        if ((actualId.Attributes & Win32Constants.FileAttributeReparsePoint) != 0 &&
            ReparsePointInspector.Inspect(item.FullPath).IsUnsupportedReparsePoint)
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

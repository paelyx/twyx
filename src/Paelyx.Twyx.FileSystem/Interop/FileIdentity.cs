using System.Runtime.InteropServices;
using Microsoft.Win32.SafeHandles;

namespace Paelyx.Twyx.FileSystem.Interop;

internal static class FileIdentity
{
    public static SafeFileHandle OpenForRename(string path, bool allowWrite = true) =>
        Kernel32.CreateFileW(
            Win32PathHelper.ToExtendedPath(path),
            Win32Constants.DeleteAccess | Win32Constants.FileReadAttributes,
            allowWrite ? Win32Constants.FileShareRead | Win32Constants.FileShareWrite : Win32Constants.FileShareRead,
            0, Win32Constants.OpenExisting,
            Win32Constants.FileFlagBackupSemantics | Win32Constants.FileFlagOpenReparsePoint, 0);

    public static SafeFileHandle OpenForInspection(string path) =>
        Kernel32.CreateFileW(
            Win32PathHelper.ToExtendedPath(path),
            0,
            Win32Constants.FileShareAll,
            0,
            Win32Constants.OpenExisting,
            Win32Constants.FileFlagBackupSemantics | Win32Constants.FileFlagOpenReparsePoint,
            0);

    public static bool TryGet(string path, out FileObjectId id) => TryGet(path, out id, out _);

    public static bool TryGet(string path, out FileObjectId id, out int openError)
    {
        using var handle = OpenForInspection(path);
        openError = handle.IsInvalid ? Marshal.GetLastPInvokeError() : 0;
        if (handle.IsInvalid)
        {
            id = default;
            return false;
        }

        return TryGetFromHandle(handle, out id);
    }

    public static bool TryGetFromHandle(SafeFileHandle handle, out FileObjectId id) =>
        Kernel32.TryGetFileObjectId(handle, out id);

    public static bool TryGetFromRawHandle(nint rawHandle, out FileObjectId id) =>
        Kernel32.TryGetFileObjectId(rawHandle, out id);

    public static bool SameId(FileObjectId a, FileObjectId b) =>
        a.VolumeSerialNumber == b.VolumeSerialNumber &&
        a.FileIndexHigh == b.FileIndexHigh &&
        a.FileIndexLow == b.FileIndexLow;

    public static bool AreSameObject(string firstPath, string secondPath) =>
        TryGet(firstPath, out var a) &&
        TryGet(secondPath, out var b) &&
        SameId(a, b);
}

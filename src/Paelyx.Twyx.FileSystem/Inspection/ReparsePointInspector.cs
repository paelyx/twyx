using System.Runtime.InteropServices;
using Paelyx.Twyx.FileSystem.Interop;

namespace Paelyx.Twyx.FileSystem.Inspection;

internal static class ReparsePointInspector
{
    public static PathInspection Inspect(string path)
    {
        var extended = Win32PathHelper.ToExtendedPath(path);
        var query = Win32PathHelper.TrimTrailingSeparatorForFind(extended);

        // Drive roots like \\?\C:\ cannot be queried with FindFirstFileExW directly.
        if (Win32PathHelper.IsVolumeRoot(extended))
        {
            var attrs = Kernel32.GetFileAttributesW(extended);
            if (attrs == uint.MaxValue)
            {
                var err = Marshal.GetLastPInvokeError();
                return new PathInspection(false, false, false, false, 0, err);
            }

            var isDir = (attrs & Win32Constants.FileAttributeDirectory) != 0;
            var isRo = (attrs & Win32Constants.FileAttributeReadOnly) != 0;
            return new PathInspection(true, isDir, isRo, false, 0, 0);
        }

        var handle = Kernel32.FindFirstFileExW(
            query,
            Win32Constants.FindExInfoBasic,
            out var data,
            Win32Constants.FindExSearchNameMatch,
            0,
            0);

        if (handle == Win32Constants.InvalidHandleValue)
        {
            var err = Marshal.GetLastPInvokeError();
            if (err is Win32Constants.ErrorFileNotFound or Win32Constants.ErrorPathNotFound)
                return new PathInspection(false, false, false, false, 0, err);

            // Fallback to GetFileAttributesW for roots/shares where FindFirstFileExW fails.
            var attrs = Kernel32.GetFileAttributesW(extended);
            if (attrs != uint.MaxValue)
            {
                var isDir = (attrs & Win32Constants.FileAttributeDirectory) != 0;
                var isRo = (attrs & Win32Constants.FileAttributeReadOnly) != 0;
                var isReparse = (attrs & Win32Constants.FileAttributeReparsePoint) != 0;
                return new PathInspection(true, isDir, isRo, isReparse, 0, 0);
            }

            return new PathInspection(false, false, false, false, 0, err == 0 ? Win32Constants.ErrorAccessDenied : err);
        }

        Kernel32.FindClose(handle);

        var attributes = data.dwFileAttributes;
        var isDirectory = (attributes & Win32Constants.FileAttributeDirectory) != 0;
        var isReadOnly = (attributes & Win32Constants.FileAttributeReadOnly) != 0;
        var isReparsePoint = (attributes & Win32Constants.FileAttributeReparsePoint) != 0;
        var tag = isReparsePoint ? data.dwReserved0 : 0u;
        var unsupported = isReparsePoint && !IsSupportedTransparentReparseTag(tag);

        return new PathInspection(true, isDirectory, isReadOnly, unsupported, tag, 0);
    }

    public static bool IsSupportedTransparentReparseTag(uint tag) =>
        tag == Win32Constants.IoReparseTagWof ||
        (tag & Win32Constants.IoReparseTagCloudMask) == Win32Constants.IoReparseTagCloudBase;

    public static bool IsUnsupportedReparseEntry(in Win32FindDataW data) =>
        (data.dwFileAttributes & Win32Constants.FileAttributeReparsePoint) != 0 &&
        !IsSupportedTransparentReparseTag(data.dwReserved0);
}

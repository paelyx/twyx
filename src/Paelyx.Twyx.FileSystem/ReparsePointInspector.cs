using System.Runtime.InteropServices;

namespace Paelyx.Twyx.FileSystem;

internal static partial class ReparsePointInspector
{
    private const uint FileAttributeReadOnly = 0x00000001;
    private const uint FileAttributeDirectory = 0x00000010;
    private const uint FileAttributeReparsePoint = 0x00000400;

    private const uint IoReparseTagWof = 0x80000017;
    private const uint IoReparseTagCloudBase = 0x9000001A;
    private const uint IoReparseTagCloudMask = 0xFFFF0FFF;

    private const int ErrorFileNotFound = 2;
    private const int ErrorPathNotFound = 3;
    private const int ErrorAccessDenied = 5;

    public static PathInspection Inspect(string path)
    {
        var extended = Win32PathHelper.ToExtendedPath(path);
        var query = Win32PathHelper.TrimTrailingSeparatorForFind(extended);

        // Drive roots like \\?\C:\ cannot be queried with FindFirstFileExW directly.
        if (IsVolumeRoot(extended))
        {
            var attrs = GetFileAttributesW(extended);
            if (attrs == uint.MaxValue)
            {
                var err = Marshal.GetLastPInvokeError();
                return new PathInspection(false, false, false, false, 0, err);
            }

            var isDir = (attrs & FileAttributeDirectory) != 0;
            var isRo = (attrs & FileAttributeReadOnly) != 0;
            return new PathInspection(true, isDir, isRo, false, 0, 0);
        }

        var handle = FindFirstFileExW(
            query,
            FindExInfoBasic,
            out var data,
            FindExSearchNameMatch,
            0,
            0);

        if (handle == new nint(-1))
        {
            var err = Marshal.GetLastPInvokeError();
            if (err is ErrorFileNotFound or ErrorPathNotFound)
                return new PathInspection(false, false, false, false, 0, err);

            // Fallback to GetFileAttributesW for roots/shares where FindFirstFileEx fails.
            var attrs = GetFileAttributesW(extended);
            if (attrs != uint.MaxValue)
            {
                var isDir = (attrs & FileAttributeDirectory) != 0;
                var isRo = (attrs & FileAttributeReadOnly) != 0;
                var isReparse = (attrs & FileAttributeReparsePoint) != 0;
                return new PathInspection(true, isDir, isRo, isReparse, 0, 0);
            }

            return new PathInspection(false, false, false, false, 0, err == 0 ? ErrorAccessDenied : err);
        }

        FindClose(handle);

        var attributes = data.dwFileAttributes;
        var isDirectory = (attributes & FileAttributeDirectory) != 0;
        var isReadOnly = (attributes & FileAttributeReadOnly) != 0;
        var isReparsePoint = (attributes & FileAttributeReparsePoint) != 0;
        var tag = isReparsePoint ? data.dwReserved0 : 0u;
        var unsupported = isReparsePoint && !IsSupportedTransparentReparseTag(tag);

        return new PathInspection(true, isDirectory, isReadOnly, unsupported, tag, 0);
    }

    public static bool IsSupportedTransparentReparseTag(uint tag) =>
        tag == IoReparseTagWof ||
        (tag & IoReparseTagCloudMask) == IoReparseTagCloudBase;

    private static bool IsVolumeRoot(string extended)
    {
        if (extended.Length == 7 && extended.StartsWith(@"\\?\", StringComparison.Ordinal) &&
            char.IsAsciiLetter(extended[4]) && extended[5] == ':' && extended[6] == '\\')
            return true;

        return false;
    }

    private const int FindExInfoBasic = 1;
    private const int FindExSearchNameMatch = 0;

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
    private static partial bool FindClose(nint hFindFile);

    [LibraryImport("kernel32.dll", StringMarshalling = StringMarshalling.Utf16, SetLastError = true)]
    private static partial uint GetFileAttributesW(string lpFileName);
}

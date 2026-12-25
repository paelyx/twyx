using System.Runtime.InteropServices;
using Microsoft.Win32.SafeHandles;

namespace Paelyx.Twyx.FileSystem;

internal static partial class FileIdentity
{
    private const uint FileShareAll = 0x00000001 | 0x00000002 | 0x00000004;
    private const uint OpenExisting = 3;
    private const uint FileFlagBackupSemantics = 0x02000000;
    private const uint FileFlagOpenReparsePoint = 0x00200000;

    public static bool TryGet(string path, out FileObjectId id)
    {
        var extended = Win32PathHelper.ToExtendedPath(path);
        using var handle = CreateFileW(
            extended,
            dwDesiredAccess: 0,
            FileShareAll,
            0,
            OpenExisting,
            FileFlagBackupSemantics | FileFlagOpenReparsePoint,
            0);

        if (handle.IsInvalid)
        {
            id = default;
            return false;
        }

        return TryGetFromHandle(handle, out id);
    }

    public static bool TryGetFromHandle(SafeFileHandle handle, out FileObjectId id)
    {
        if (!GetFileInformationByHandle(handle, out var info))
        {
            id = default;
            return false;
        }

        id = new FileObjectId(
            info.dwVolumeSerialNumber,
            info.nFileIndexHigh,
            info.nFileIndexLow,
            info.dwFileAttributes);
        return true;
    }

    public static bool AreSameObject(string firstPath, string secondPath) =>
        TryGet(firstPath, out var a) &&
        TryGet(secondPath, out var b) &&
        a.VolumeSerialNumber == b.VolumeSerialNumber &&
        a.FileIndexHigh == b.FileIndexHigh &&
        a.FileIndexLow == b.FileIndexLow;

    [StructLayout(LayoutKind.Sequential)]
    private struct ByHandleFileInformation
    {
        public uint dwFileAttributes;
        public Win32FileTime ftCreationTime;
        public Win32FileTime ftLastAccessTime;
        public Win32FileTime ftLastWriteTime;
        public uint dwVolumeSerialNumber;
        public uint nFileSizeHigh;
        public uint nFileSizeLow;
        public uint nNumberOfLinks;
        public uint nFileIndexHigh;
        public uint nFileIndexLow;
    }

    [LibraryImport("kernel32.dll", StringMarshalling = StringMarshalling.Utf16, SetLastError = true)]
    private static partial SafeFileHandle CreateFileW(
        string lpFileName,
        uint dwDesiredAccess,
        uint dwShareMode,
        nint lpSecurityAttributes,
        uint dwCreationDisposition,
        uint dwFlagsAndAttributes,
        nint hTemplateFile);

    [LibraryImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool GetFileInformationByHandle(
        SafeFileHandle hFile,
        out ByHandleFileInformation lpFileInformation);
}

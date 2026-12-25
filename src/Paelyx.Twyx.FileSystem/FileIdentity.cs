using System.Runtime.InteropServices;
using Microsoft.Win32.SafeHandles;

namespace Paelyx.Twyx.FileSystem;

internal static partial class FileIdentity
{
    private const uint FileShareAll = 0x00000001 | 0x00000002 | 0x00000004;
    private const uint OpenExisting = 3;
    private const uint FileFlagBackupSemantics = 0x02000000;
    private const uint FileFlagOpenReparsePoint = 0x00200000;
    private const int FileBasicInfo = 0;
    private const int FileDispositionInfo = 4;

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

    public static bool TryGetFromRawHandle(nint rawHandle, out FileObjectId id)
    {
        if (rawHandle == 0 || rawHandle == new nint(-1) || !GetFileInformationByHandleRaw(rawHandle, out var info))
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

    public static bool SameId(FileObjectId a, FileObjectId b) =>
        a.VolumeSerialNumber == b.VolumeSerialNumber &&
        a.FileIndexHigh == b.FileIndexHigh &&
        a.FileIndexLow == b.FileIndexLow;

    public static bool AreSameObject(string firstPath, string secondPath) =>
        TryGet(firstPath, out var a) &&
        TryGet(secondPath, out var b) &&
        SameId(a, b);

    public static bool TryClearReadOnlyOnHandle(SafeFileHandle handle, uint currentAttributes, out int win32Error)
    {
        const uint fileAttributeReadOnly = 0x00000001;
        const uint fileAttributeNormal = 0x00000080;

        if ((currentAttributes & fileAttributeReadOnly) == 0)
        {
            win32Error = 0;
            return true;
        }

        var cleared = currentAttributes & ~fileAttributeReadOnly;
        if (cleared == 0)
            cleared = fileAttributeNormal;

        var basic = new FileBasicInfoStruct
        {
            CreationTime = 0,
            LastAccessTime = 0,
            LastWriteTime = 0,
            ChangeTime = 0,
            FileAttributes = cleared
        };

        if (SetFileInformationByHandleBasic(handle, FileBasicInfo, ref basic, (uint)Marshal.SizeOf<FileBasicInfoStruct>()))
        {
            win32Error = 0;
            return true;
        }

        win32Error = Marshal.GetLastPInvokeError();
        return false;
    }

    public static bool TryMarkForDeletion(SafeFileHandle handle, out int win32Error)
    {
        var disposition = new FileDispositionInfoStruct { DeleteFile = 1 };
        if (SetFileInformationByHandleDisposition(handle, FileDispositionInfo, ref disposition, sizeof(byte)))
        {
            win32Error = 0;
            return true;
        }

        win32Error = Marshal.GetLastPInvokeError();
        return false;
    }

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

    [StructLayout(LayoutKind.Sequential)]
    private struct FileBasicInfoStruct
    {
        public long CreationTime;
        public long LastAccessTime;
        public long LastWriteTime;
        public long ChangeTime;
        public uint FileAttributes;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct FileDispositionInfoStruct
    {
        public byte DeleteFile;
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

    [LibraryImport("kernel32.dll", EntryPoint = "GetFileInformationByHandle", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool GetFileInformationByHandleRaw(
        nint hFile,
        out ByHandleFileInformation lpFileInformation);

    [LibraryImport("kernel32.dll", EntryPoint = "SetFileInformationByHandle", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool SetFileInformationByHandleBasic(
        SafeFileHandle hFile,
        int fileInformationClass,
        ref FileBasicInfoStruct lpFileInformation,
        uint dwBufferSize);

    [LibraryImport("kernel32.dll", EntryPoint = "SetFileInformationByHandle", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool SetFileInformationByHandleDisposition(
        SafeFileHandle hFile,
        int fileInformationClass,
        ref FileDispositionInfoStruct lpFileInformation,
        uint dwBufferSize);
}

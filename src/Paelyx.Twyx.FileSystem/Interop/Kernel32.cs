using System.Runtime.InteropServices;
using Microsoft.Win32.SafeHandles;

namespace Paelyx.Twyx.FileSystem.Interop;

internal static partial class Kernel32
{
    private const int FileBasicInfoClass = 0;
    private const int FileDispositionInfoClass = 4;

    public static bool TryGetFileObjectId(SafeFileHandle handle, out FileObjectId id)
    {
        if (!GetFileInformationByHandle(handle, out var info))
        {
            id = default;
            return false;
        }

        id = ToObjectId(in info);
        return true;
    }

    public static bool TryGetFileObjectId(nint rawHandle, out FileObjectId id)
    {
        if (rawHandle == 0 || rawHandle == Win32Constants.InvalidHandleValue ||
            !GetFileInformationByHandleRaw(rawHandle, out var info))
        {
            id = default;
            return false;
        }

        id = ToObjectId(in info);
        return true;
    }

    public static bool TrySetFileAttributes(SafeFileHandle handle, uint attributes, out int win32Error)
    {
        var basic = new FileBasicInfoStruct
        {
            CreationTime = 0,
            LastAccessTime = 0,
            LastWriteTime = 0,
            ChangeTime = 0,
            FileAttributes = attributes
        };

        if (SetFileInformationByHandleBasic(handle, FileBasicInfoClass, ref basic, (uint)Marshal.SizeOf<FileBasicInfoStruct>()))
        {
            win32Error = 0;
            return true;
        }

        win32Error = Marshal.GetLastPInvokeError();
        return false;
    }

    public static bool TrySetDeleteDisposition(SafeFileHandle handle, out int win32Error)
    {
        var disposition = new FileDispositionInfoStruct { DeleteFile = 1 };
        if (SetFileInformationByHandleDisposition(handle, FileDispositionInfoClass, ref disposition, sizeof(byte)))
        {
            win32Error = 0;
            return true;
        }

        win32Error = Marshal.GetLastPInvokeError();
        return false;
    }

    private static FileObjectId ToObjectId(in ByHandleFileInformation info) =>
        new(info.dwVolumeSerialNumber, info.nFileIndexHigh, info.nFileIndexLow, info.dwFileAttributes);

    [LibraryImport("kernel32.dll", StringMarshalling = StringMarshalling.Utf16, SetLastError = true)]
    public static partial uint GetFinalPathNameByHandleW(SafeFileHandle handle, [Out] char[] buffer, uint size, uint flags);

    [LibraryImport("kernel32.dll", StringMarshalling = StringMarshalling.Utf16, SetLastError = true)]
    public static partial SafeFileHandle CreateFileW(
        string lpFileName,
        uint dwDesiredAccess,
        uint dwShareMode,
        nint lpSecurityAttributes,
        uint dwCreationDisposition,
        uint dwFlagsAndAttributes,
        nint hTemplateFile);

    [LibraryImport("kernel32.dll", StringMarshalling = StringMarshalling.Utf16, SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    public static partial bool CreateDirectoryW(string lpPathName, nint lpSecurityAttributes);

    [LibraryImport("kernel32.dll", EntryPoint = "SetFileInformationByHandle", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool SetFileRenameInfo(SafeFileHandle handle, int infoClass, byte[] info, uint size);

    public static int RenameWithoutReplace(SafeFileHandle handle, string destination)
    {
        // FILE_RENAME_INFO starts with zero flags and a pointer-aligned null RootDirectory.
        const int fileRenameInfo = 3;
        var lengthOffset = 2 * IntPtr.Size;
        var nameOffset = lengthOffset + sizeof(int);
        var name = MemoryMarshal.AsBytes(Win32PathHelper.ToExtendedPath(destination).AsSpan());
        var buffer = new byte[nameOffset + name.Length + sizeof(char)];
        BitConverter.TryWriteBytes(buffer.AsSpan(lengthOffset), name.Length);
        name.CopyTo(buffer.AsSpan(nameOffset));
        return SetFileRenameInfo(handle, fileRenameInfo, buffer, (uint)buffer.Length)
            ? 0
            : Marshal.GetLastPInvokeError();
    }

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    public static extern bool CopyFileExW(
        string lpExistingFileName,
        string lpNewFileName,
        CopyProgressRoutine? lpProgressRoutine,
        nint lpData,
        ref int pbCancel,
        uint dwCopyFlags);

    [LibraryImport("kernel32.dll", StringMarshalling = StringMarshalling.Utf16, SetLastError = true)]
    public static partial uint GetFileAttributesW(string lpFileName);

    [LibraryImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    public static partial bool GetFileSizeEx(SafeFileHandle hFile, out long lpFileSize);

    [LibraryImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    public static partial bool ReadFile(
        SafeFileHandle hFile,
        ref byte lpBuffer,
        uint nNumberOfBytesToRead,
        out uint lpNumberOfBytesRead,
        nint lpOverlapped);

    [LibraryImport("kernel32.dll", StringMarshalling = StringMarshalling.Utf16, SetLastError = true)]
    public static partial nint FindFirstFileExW(
        string lpFileName,
        int fInfoLevelId,
        out Win32FindDataW lpFindFileData,
        int fSearchOp,
        nint lpSearchFilter,
        uint dwAdditionalFlags);

    [LibraryImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    public static partial bool FindNextFileW(nint hFindFile, out Win32FindDataW lpFindFileData);

    [LibraryImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    public static partial bool FindClose(nint hFindFile);

    [LibraryImport("kernel32.dll", StringMarshalling = StringMarshalling.Utf16, SetLastError = true)]
    public static partial nint FindFirstStreamW(
        string lpFileName,
        int infoLevel,
        out Win32FindStreamData lpFindStreamData,
        uint dwFlags);

    [LibraryImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    public static partial bool FindNextStreamW(nint hFindStream, out Win32FindStreamData lpFindStreamData);

    [LibraryImport("kernel32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    public static partial bool GetVolumeInformationByHandleW(
        SafeFileHandle handle,
        nint volumeName,
        uint volumeNameSize,
        nint serialNumber,
        nint maximumComponentLength,
        out uint flags,
        nint fileSystemName,
        uint fileSystemNameSize);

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
}

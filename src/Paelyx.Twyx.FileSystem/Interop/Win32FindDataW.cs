using System.Runtime.InteropServices;

namespace Paelyx.Twyx.FileSystem.Interop;

[StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
internal unsafe struct Win32FindDataW
{
    public uint dwFileAttributes;
    public Win32FileTime ftCreationTime;
    public Win32FileTime ftLastAccessTime;
    public Win32FileTime ftLastWriteTime;
    public uint nFileSizeHigh;
    public uint nFileSizeLow;
    public uint dwReserved0;
    public uint dwReserved1;
    public fixed char cFileName[260];
    public fixed char cAlternateFileName[14];

    public readonly long FileSize => ((long)nFileSizeHigh << 32) | nFileSizeLow;

    public readonly string GetFileName()
    {
        fixed (char* ptr = cFileName)
        {
            return new string(ptr);
        }
    }
}

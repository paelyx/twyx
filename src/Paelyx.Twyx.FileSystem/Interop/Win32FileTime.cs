using System.Runtime.InteropServices;

namespace Paelyx.Twyx.FileSystem.Interop;

[StructLayout(LayoutKind.Sequential)]
internal struct Win32FileTime
{
    public uint Low;
    public uint High;

    public readonly long ToFileTime() => ((long)High << 32) | Low;
    public readonly DateTime ToDateTimeUtc() => DateTime.FromFileTimeUtc(ToFileTime());
}

using System.Runtime.InteropServices;

namespace Paelyx.Twyx.FileSystem.Interop;

[StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
internal unsafe struct Win32FindStreamData
{
    public long StreamSize;
    public fixed char cStreamName[296];

    public readonly string GetStreamName()
    {
        fixed (char* ptr = cStreamName)
        {
            return new string(ptr);
        }
    }
}

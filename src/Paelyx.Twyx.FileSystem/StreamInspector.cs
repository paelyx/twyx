using System.Runtime.InteropServices;

namespace Paelyx.Twyx.FileSystem;

internal static partial class StreamInspector
{
    private const int FindStreamInfoStandard = 0;
    private const int ErrorInvalidFunction = 1;
    private const int ErrorHandleEof = 38;
    private const int ErrorNotSupported = 50;
    private const int ErrorInvalidParameter = 87;
    private const uint FileNamedStreams = 0x00040000;

    public static StreamEnumerationResult EnumerateAlternateDataStreams(string path)
    {
        var win32Path = Win32PathHelper.ToExtendedPath(path);
        var handle = FindFirstStreamW(win32Path, FindStreamInfoStandard, out var data, 0);
        if (handle == new nint(-1))
        {
            var err = Marshal.GetLastPInvokeError();
            if (err == ErrorHandleEof)
                return new StreamEnumerationResult(StreamEnumerationStatus.Ok, new Dictionary<string, long>(StringComparer.OrdinalIgnoreCase));

            var status = ClassifyFailure(err, err == ErrorInvalidParameter ? SupportsNamedStreams(path) : null);
            return new StreamEnumerationResult(status, new Dictionary<string, long>(StringComparer.OrdinalIgnoreCase), err);
        }

        var map = new Dictionary<string, long>(StringComparer.OrdinalIgnoreCase);
        try
        {
            while (true)
            {
                var name = ExtractStreamName(in data);
                if (!string.Equals(name, "::$DATA", StringComparison.OrdinalIgnoreCase) &&
                    name.EndsWith(":$DATA", StringComparison.OrdinalIgnoreCase))
                {
                    map[name] = data.StreamSize;
                }

                if (!FindNextStreamW(handle, out data))
                {
                    var nextErr = Marshal.GetLastPInvokeError();
                    if (nextErr == ErrorHandleEof)
                        return new StreamEnumerationResult(StreamEnumerationStatus.Ok, map);

                    return new StreamEnumerationResult(StreamEnumerationStatus.Error, new Dictionary<string, long>(StringComparer.OrdinalIgnoreCase), nextErr);
                }
            }
        }
        finally
        {
            FindClose(handle);
        }
    }

    internal static StreamEnumerationStatus ClassifyFailure(int error, bool? supportsNamedStreams) =>
        error is ErrorInvalidFunction or ErrorNotSupported || (error == ErrorInvalidParameter && supportsNamedStreams == false)
            ? StreamEnumerationStatus.UnsupportedByFileSystem
            : StreamEnumerationStatus.Error;

    private static bool? SupportsNamedStreams(string path)
    {
        using var handle = FileIdentity.OpenForInspection(path);
        if (handle.IsInvalid || !GetVolumeInformationByHandleW(handle, 0, 0, 0, 0, out var flags, 0, 0))
            return null;

        return (flags & FileNamedStreams) != 0;
    }

    [LibraryImport("kernel32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool GetVolumeInformationByHandleW(
        Microsoft.Win32.SafeHandles.SafeFileHandle handle, nint volumeName, uint volumeNameSize,
        nint serialNumber, nint maximumComponentLength, out uint flags, nint fileSystemName, uint fileSystemNameSize);

    private static unsafe string ExtractStreamName(in Win32FindStreamData data)
    {
        fixed (char* ptr = data.cStreamName)
        {
            return new string(ptr);
        }
    }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private unsafe struct Win32FindStreamData
    {
        public long StreamSize;
        public fixed char cStreamName[296];
    }

    [LibraryImport("kernel32.dll", StringMarshalling = StringMarshalling.Utf16, SetLastError = true)]
    private static partial nint FindFirstStreamW(
        string lpFileName,
        int infoLevel,
        out Win32FindStreamData lpFindStreamData,
        uint dwFlags);

    [LibraryImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool FindNextStreamW(nint hFindStream, out Win32FindStreamData lpFindStreamData);

    [LibraryImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool FindClose(nint hFindFile);
}

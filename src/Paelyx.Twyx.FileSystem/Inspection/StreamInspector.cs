using System.Runtime.InteropServices;
using Paelyx.Twyx.FileSystem.Interop;

namespace Paelyx.Twyx.FileSystem.Inspection;

internal static class StreamInspector
{
    public static StreamEnumerationResult EnumerateAlternateDataStreams(string path)
    {
        var win32Path = Win32PathHelper.ToExtendedPath(path);
        var handle = Kernel32.FindFirstStreamW(win32Path, Win32Constants.FindStreamInfoStandard, out var data, 0);
        if (handle == Win32Constants.InvalidHandleValue)
        {
            var err = Marshal.GetLastPInvokeError();
            if (err == Win32Constants.ErrorHandleEof)
                return new StreamEnumerationResult(StreamEnumerationStatus.Ok, new Dictionary<string, long>(StringComparer.OrdinalIgnoreCase));

            var status = ClassifyFailure(err, err == Win32Constants.ErrorInvalidParameter ? SupportsNamedStreams(path) : null);
            return new StreamEnumerationResult(status, new Dictionary<string, long>(StringComparer.OrdinalIgnoreCase), err);
        }

        var map = new Dictionary<string, long>(StringComparer.OrdinalIgnoreCase);
        try
        {
            while (true)
            {
                var name = data.GetStreamName();
                if (!string.Equals(name, "::$DATA", StringComparison.OrdinalIgnoreCase) &&
                    name.EndsWith(":$DATA", StringComparison.OrdinalIgnoreCase))
                {
                    map[name] = data.StreamSize;
                }

                if (!Kernel32.FindNextStreamW(handle, out data))
                {
                    var nextErr = Marshal.GetLastPInvokeError();
                    if (nextErr == Win32Constants.ErrorHandleEof)
                        return new StreamEnumerationResult(StreamEnumerationStatus.Ok, map);

                    return new StreamEnumerationResult(
                        StreamEnumerationStatus.Error,
                        new Dictionary<string, long>(StringComparer.OrdinalIgnoreCase),
                        nextErr);
                }
            }
        }
        finally
        {
            Kernel32.FindClose(handle);
        }
    }

    internal static StreamEnumerationStatus ClassifyFailure(int error, bool? supportsNamedStreams) =>
        error is Win32Constants.ErrorInvalidFunction or Win32Constants.ErrorNotSupported ||
        (error == Win32Constants.ErrorInvalidParameter && supportsNamedStreams == false)
            ? StreamEnumerationStatus.UnsupportedByFileSystem
            : StreamEnumerationStatus.Error;

    private static bool? SupportsNamedStreams(string path)
    {
        using var handle = FileIdentity.OpenForInspection(path);
        if (handle.IsInvalid || !Kernel32.GetVolumeInformationByHandleW(handle, 0, 0, 0, 0, out var flags, 0, 0))
            return null;

        return (flags & Win32Constants.FileNamedStreams) != 0;
    }
}

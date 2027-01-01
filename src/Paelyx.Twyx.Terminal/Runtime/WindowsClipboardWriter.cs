using Paelyx.Twyx.Application.Navigation;

namespace Paelyx.Twyx.Terminal.Runtime;

internal sealed class WindowsClipboardWriter(WindowsClipboardAccess access) : IClipboardWriter
{
    private const uint CfUnicodeText = 13;
    private readonly WindowsClipboardAccess _access = access;

    public WindowsClipboardWriter(IWindowsClipboardNative? native = null, TimeProvider? timeProvider = null)
        : this(new WindowsClipboardAccess(native, timeProvider)) { }

    public uint Version => _access.Native.IsSupported ? _access.Native.GetClipboardSequenceNumber() : 0;

    public ClipboardWriteResult WriteText(string text, TimeSpan busyWait, uint expectedVersion)
    {
        ArgumentNullException.ThrowIfNull(text);
        if (!_access.Native.IsSupported || expectedVersion == 0)
            return ClipboardWriteResult.Unavailable;

        if (busyWait <= TimeSpan.Zero)
            return ClipboardWriteResult.Busy;

        var start = _access.Timestamp;

        // Allocate, populate, and unlock HGLOBAL before opening or emptying the clipboard.
        var hGlobal = _access.PrepareHandle(checked((text.Length + 1) * sizeof(char)), ptr => _access.Native.CopyUnicodeText(ptr, text));
        if (hGlobal == IntPtr.Zero)
            return ClipboardWriteResult.Unavailable;

        var transferOwnership = false;
        try
        {
            return _access.WithClipboard(start, busyWait, () =>
            {
                var previous = _access.Native.GetClipboardSequenceNumber();
                if (previous == 0)
                    return ClipboardWriteResult.Unavailable;
                if (!_access.CanPublish(expectedVersion, previous))
                    return ClipboardWriteResult.Changed;

                if (!_access.Native.EmptyClipboard() || _access.Native.SetClipboardData(CfUnicodeText, hGlobal) == IntPtr.Zero)
                    return WindowsClipboardAccess.ClassifyError(_access.Native.GetLastError());

                transferOwnership = true;
                _access.RecordWrite(previous);
                return ClipboardWriteResult.Success;
            });
        }
        finally
        {
            if (!transferOwnership)
                _access.Native.GlobalFree(hGlobal);
        }
    }
}

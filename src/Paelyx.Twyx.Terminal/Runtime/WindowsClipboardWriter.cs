using System.Diagnostics;
using System.Runtime.InteropServices;
using Paelyx.Twyx.Application.Navigation;

namespace Paelyx.Twyx.Terminal.Runtime;

internal sealed class WindowsClipboardWriter : IClipboardWriter
{
    private const uint CfUnicodeText = 13;
    private const uint GmemMoveable = 0x0002;
    private const int ErrorAccessDenied = 5;
    private static readonly TimeSpan BusyTimeout = TimeSpan.FromMilliseconds(240);
    private static readonly TimeSpan RetryDelay = TimeSpan.FromMilliseconds(20);

    public ClipboardWriteResult WriteText(string text)
    {
        ArgumentNullException.ThrowIfNull(text);
        if (!OperatingSystem.IsWindows())
            return ClipboardWriteResult.Unavailable;

        var openResult = TryOpenClipboard();
        if (openResult != ClipboardWriteResult.Success)
            return openResult;

        try
        {
            if (!EmptyClipboard())
                return ClassifyLastError();

            var bytes = checked((text.Length + 1) * sizeof(char));
            var hGlobal = GlobalAlloc(GmemMoveable, (nuint)bytes);
            if (hGlobal == IntPtr.Zero)
                return ClipboardWriteResult.Unavailable;

            var transferOwnership = false;
            try
            {
                var ptr = GlobalLock(hGlobal);
                if (ptr == IntPtr.Zero)
                    return ClipboardWriteResult.Unavailable;

                try
                {
                    if (text.Length > 0)
                        Marshal.Copy(text.ToCharArray(), 0, ptr, text.Length);

                    Marshal.WriteInt16(ptr, text.Length * sizeof(char), 0);
                }
                finally
                {
                    GlobalUnlock(hGlobal);
                }

                if (SetClipboardData(CfUnicodeText, hGlobal) == IntPtr.Zero)
                    return ClassifyLastError();

                transferOwnership = true;
                return ClipboardWriteResult.Success;
            }
            finally
            {
                if (!transferOwnership)
                    GlobalFree(hGlobal);
            }
        }
        finally
        {
            CloseClipboard();
        }
    }

    private static ClipboardWriteResult TryOpenClipboard()
    {
        var stopwatch = Stopwatch.StartNew();
        while (true)
        {
            if (OpenClipboard(IntPtr.Zero))
                return ClipboardWriteResult.Success;

            var error = Marshal.GetLastWin32Error();
            if (error != ErrorAccessDenied)
                return ClipboardWriteResult.Unavailable;

            var remaining = BusyTimeout - stopwatch.Elapsed;
            if (remaining <= TimeSpan.Zero)
                return ClipboardWriteResult.Busy;

            Thread.Sleep(remaining < RetryDelay ? remaining : RetryDelay);
        }
    }

    private static ClipboardWriteResult ClassifyLastError() =>
        Marshal.GetLastWin32Error() == ErrorAccessDenied
            ? ClipboardWriteResult.Busy
            : ClipboardWriteResult.Unavailable;

    [DllImport("user32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool OpenClipboard(IntPtr hWndNewOwner);

    [DllImport("user32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool CloseClipboard();

    [DllImport("user32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool EmptyClipboard();

    [DllImport("user32.dll", SetLastError = true)]
    private static extern IntPtr SetClipboardData(uint uFormat, IntPtr hMem);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern IntPtr GlobalAlloc(uint uFlags, nuint dwBytes);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern IntPtr GlobalFree(IntPtr hMem);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern IntPtr GlobalLock(IntPtr hMem);

    [DllImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GlobalUnlock(IntPtr hMem);
}

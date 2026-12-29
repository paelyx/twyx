using System.Runtime.InteropServices;
using Paelyx.Twyx.Application.Navigation;

namespace Paelyx.Twyx.Terminal.Runtime;

internal sealed class WindowsClipboardWriter(
    IWindowsClipboardNative? native = null,
    TimeProvider? timeProvider = null) : IClipboardWriter
{
    private const uint CfUnicodeText = 13;
    private const uint GmemMoveable = 0x0002;
    private const int ErrorAccessDenied = 5;
    private static readonly IntPtr HwndMessage = new(-3);
    private static readonly TimeSpan RetryDelay = TimeSpan.FromMilliseconds(20);

    private readonly IWindowsClipboardNative _native = native ?? Win32Native.Instance;
    private readonly TimeProvider _timeProvider = timeProvider ?? TimeProvider.System;

    public ClipboardWriteResult WriteText(string text, TimeSpan busyWait)
    {
        ArgumentNullException.ThrowIfNull(text);
        if (!_native.IsSupported)
            return ClipboardWriteResult.Unavailable;

        if (busyWait <= TimeSpan.Zero)
            return ClipboardWriteResult.Busy;

        var start = _timeProvider.GetTimestamp();

        // Allocate, populate, and unlock HGLOBAL before opening or emptying the clipboard.
        var hGlobal = PrepareUnicodeHandle(text);
        if (hGlobal == IntPtr.Zero)
            return ClipboardWriteResult.Unavailable;

        var transferOwnership = false;
        try
        {
            if (Remaining(start, busyWait) <= TimeSpan.Zero)
                return ClipboardWriteResult.Busy;

            // A valid owner HWND is required by OpenClipboard/EmptyClipboard/SetClipboardData.
            var hwnd = _native.CreateOwnerWindow();
            if (hwnd == IntPtr.Zero)
                return ClipboardWriteResult.Unavailable;

            try
            {
                var openResult = TryOpenClipboard(hwnd, start, busyWait);
                if (openResult != ClipboardWriteResult.Success)
                    return openResult;

                try
                {
                    if (Remaining(start, busyWait) <= TimeSpan.Zero)
                        return ClipboardWriteResult.Busy;

                    if (!_native.EmptyClipboard())
                        return ClassifyError(_native.GetLastError());

                    if (_native.SetClipboardData(CfUnicodeText, hGlobal) == IntPtr.Zero)
                        return ClassifyError(_native.GetLastError());

                    transferOwnership = true;
                    return ClipboardWriteResult.Success;
                }
                finally
                {
                    _native.CloseClipboard();
                }
            }
            finally
            {
                _native.DestroyOwnerWindow(hwnd);
            }
        }
        finally
        {
            if (!transferOwnership)
                _native.GlobalFree(hGlobal);
        }
    }

    private IntPtr PrepareUnicodeHandle(string text)
    {
        var bytes = checked((text.Length + 1) * sizeof(char));
        var hGlobal = _native.GlobalAlloc(GmemMoveable, (nuint)bytes);
        if (hGlobal == IntPtr.Zero)
            return IntPtr.Zero;

        var ptr = _native.GlobalLock(hGlobal);
        if (ptr == IntPtr.Zero)
        {
            _native.GlobalFree(hGlobal);
            return IntPtr.Zero;
        }

        var copied = false;
        try
        {
            _native.CopyUnicodeText(ptr, text);
            copied = true;
        }
        finally
        {
            _native.GlobalUnlock(hGlobal);
            if (!copied)
                _native.GlobalFree(hGlobal);
        }

        return hGlobal;
    }

    private ClipboardWriteResult TryOpenClipboard(IntPtr hwnd, long start, TimeSpan busyWait)
    {
        while (true)
        {
            if (Remaining(start, busyWait) <= TimeSpan.Zero)
                return ClipboardWriteResult.Busy;

            if (_native.OpenClipboard(hwnd))
                return ClipboardWriteResult.Success;

            var error = _native.GetLastError();
            if (error != ErrorAccessDenied)
                return ClipboardWriteResult.Unavailable;

            var remaining = Remaining(start, busyWait);
            if (remaining <= TimeSpan.Zero)
                return ClipboardWriteResult.Busy;

            _native.Sleep(remaining < RetryDelay ? remaining : RetryDelay);
        }
    }

    private TimeSpan Remaining(long start, TimeSpan busyWait) =>
        busyWait - _timeProvider.GetElapsedTime(start);

    private static ClipboardWriteResult ClassifyError(int error) =>
        error == ErrorAccessDenied
            ? ClipboardWriteResult.Busy
            : ClipboardWriteResult.Unavailable;

    private sealed class Win32Native : IWindowsClipboardNative
    {
        public static Win32Native Instance { get; } = new();

        public bool IsSupported => OperatingSystem.IsWindows();

        public IntPtr GlobalAlloc(uint flags, nuint bytes) => NativeMethods.GlobalAlloc(flags, bytes);
        public IntPtr GlobalFree(IntPtr handle) => NativeMethods.GlobalFree(handle);
        public IntPtr GlobalLock(IntPtr handle) => NativeMethods.GlobalLock(handle);
        public bool GlobalUnlock(IntPtr handle) => NativeMethods.GlobalUnlock(handle);

        public void CopyUnicodeText(IntPtr destination, string text)
        {
            if (text.Length > 0)
                Marshal.Copy(text.ToCharArray(), 0, destination, text.Length);

            Marshal.WriteInt16(destination, text.Length * sizeof(char), 0);
        }

        public IntPtr CreateOwnerWindow() =>
            NativeMethods.CreateWindowExW(
                0,
                "STATIC",
                "",
                0,
                0,
                0,
                0,
                0,
                HwndMessage,
                IntPtr.Zero,
                IntPtr.Zero,
                IntPtr.Zero);

        public bool DestroyOwnerWindow(IntPtr hwnd) => NativeMethods.DestroyWindow(hwnd);
        public bool OpenClipboard(IntPtr hwndOwner) => NativeMethods.OpenClipboard(hwndOwner);
        public bool CloseClipboard() => NativeMethods.CloseClipboard();
        public bool EmptyClipboard() => NativeMethods.EmptyClipboard();
        public IntPtr SetClipboardData(uint format, IntPtr handle) => NativeMethods.SetClipboardData(format, handle);
        public int GetLastError() => Marshal.GetLastWin32Error();
        public void Sleep(TimeSpan delay) => Thread.Sleep(delay);
    }

    private static class NativeMethods
    {
        [DllImport("user32.dll", EntryPoint = "CreateWindowExW", CharSet = CharSet.Unicode, SetLastError = true)]
        public static extern IntPtr CreateWindowExW(
            uint dwExStyle,
            string lpClassName,
            string lpWindowName,
            uint dwStyle,
            int x,
            int y,
            int nWidth,
            int nHeight,
            IntPtr hWndParent,
            IntPtr hMenu,
            IntPtr hInstance,
            IntPtr lpParam);

        [DllImport("user32.dll", SetLastError = true)]
        [return: MarshalAs(UnmanagedType.Bool)]
        public static extern bool DestroyWindow(IntPtr hWnd);

        [DllImport("user32.dll", SetLastError = true)]
        [return: MarshalAs(UnmanagedType.Bool)]
        public static extern bool OpenClipboard(IntPtr hWndNewOwner);

        [DllImport("user32.dll", SetLastError = true)]
        [return: MarshalAs(UnmanagedType.Bool)]
        public static extern bool CloseClipboard();

        [DllImport("user32.dll", SetLastError = true)]
        [return: MarshalAs(UnmanagedType.Bool)]
        public static extern bool EmptyClipboard();

        [DllImport("user32.dll", SetLastError = true)]
        public static extern IntPtr SetClipboardData(uint uFormat, IntPtr hMem);

        [DllImport("kernel32.dll", SetLastError = true)]
        public static extern IntPtr GlobalAlloc(uint uFlags, nuint dwBytes);

        [DllImport("kernel32.dll", SetLastError = true)]
        public static extern IntPtr GlobalFree(IntPtr hMem);

        [DllImport("kernel32.dll", SetLastError = true)]
        public static extern IntPtr GlobalLock(IntPtr hMem);

        [DllImport("kernel32.dll", SetLastError = true)]
        [return: MarshalAs(UnmanagedType.Bool)]
        public static extern bool GlobalUnlock(IntPtr hMem);
    }
}

using System.Runtime.InteropServices;
using Paelyx.Twyx.Application.Navigation;

namespace Paelyx.Twyx.Terminal.Runtime;

internal sealed class WindowsClipboardAccess(
    IWindowsClipboardNative? native = null,
    TimeProvider? timeProvider = null)
{
    public IWindowsClipboardNative Native => _native;
    private uint _firstVersion;
    private uint _lastVersion;

    // Called only while the clipboard is open. Consecutive writes by this queue can
    // supersede each other, but a gap in the sequence starts a new chain.
    public bool CanPublish(uint expected, uint current) =>
        expected == current || (current == _lastVersion && _firstVersion != 0 &&
            unchecked(expected - _firstVersion) <= unchecked(current - _firstVersion));

    public uint RecordWrite(uint previous)
    {
        if (previous != _lastVersion)
            _firstVersion = previous;
        return _lastVersion = Native.GetClipboardSequenceNumber();
    }

    public long Timestamp => _timeProvider.GetTimestamp();
    private const uint GmemMoveable = 0x0002;
    private const int ErrorAccessDenied = 5;
    private static readonly IntPtr HwndMessage = new(-3);
    private static readonly TimeSpan RetryDelay = TimeSpan.FromMilliseconds(20);

    private readonly IWindowsClipboardNative _native = native ?? Win32Native.Instance;
    private readonly TimeProvider _timeProvider = timeProvider ?? TimeProvider.System;

    public ClipboardWriteResult WithClipboard(long start, TimeSpan busyWait, Func<ClipboardWriteResult> action)
    {
        if (Remaining(start, busyWait) <= TimeSpan.Zero)
            return ClipboardWriteResult.Busy;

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
                return Remaining(start, busyWait) <= TimeSpan.Zero ? ClipboardWriteResult.Busy : action();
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

    public IntPtr PrepareHandle(int bytes, Action<IntPtr> copy)
    {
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
            copy(ptr);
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

    public static ClipboardWriteResult ClassifyError(int error) =>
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
        public bool IsClipboardEmpty() =>
            NativeMethods.EnumClipboardFormats(0) == 0 && Marshal.GetLastPInvokeError() == 0;
        public IntPtr SetClipboardData(uint format, IntPtr handle) => NativeMethods.SetClipboardData(format, handle);
        public uint RegisterClipboardFormat(string format) => NativeMethods.RegisterClipboardFormatW(format);
        public uint GetClipboardSequenceNumber() => NativeMethods.GetClipboardSequenceNumber();
        public bool IsClipboardFormatAvailable(uint format) => NativeMethods.IsClipboardFormatAvailable(format);
        public IntPtr GetClipboardData(uint format) => NativeMethods.GetClipboardData(format);
        public nuint GlobalSize(IntPtr handle) => NativeMethods.GlobalSize(handle);
        public int GetLastError() => Marshal.GetLastWin32Error();
        public void Sleep(TimeSpan delay) => Thread.Sleep(delay);
    }

    private static class NativeMethods
    {
        [DllImport("user32.dll", CharSet = CharSet.Unicode, ExactSpelling = true)]
        public static extern uint RegisterClipboardFormatW(string format);

        [DllImport("user32.dll")]
        public static extern uint GetClipboardSequenceNumber();

        [DllImport("user32.dll")]
        [return: MarshalAs(UnmanagedType.Bool)]
        public static extern bool IsClipboardFormatAvailable(uint format);

        [DllImport("user32.dll")]
        public static extern IntPtr GetClipboardData(uint format);

        [DllImport("kernel32.dll")]
        public static extern nuint GlobalSize(IntPtr handle);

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
        public static extern uint EnumClipboardFormats(uint format);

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

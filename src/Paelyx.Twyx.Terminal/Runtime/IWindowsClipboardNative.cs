namespace Paelyx.Twyx.Terminal.Runtime;

internal interface IWindowsClipboardNative
{
    bool IsSupported { get; }
    IntPtr GlobalAlloc(uint flags, nuint bytes);
    IntPtr GlobalFree(IntPtr handle);
    IntPtr GlobalLock(IntPtr handle);
    bool GlobalUnlock(IntPtr handle);
    void CopyUnicodeText(IntPtr destination, string text);
    IntPtr CreateOwnerWindow();
    bool DestroyOwnerWindow(IntPtr hwnd);
    bool OpenClipboard(IntPtr hwndOwner);
    bool CloseClipboard();
    bool EmptyClipboard();
    bool IsClipboardEmpty();
    IntPtr SetClipboardData(uint format, IntPtr handle);
    uint RegisterClipboardFormat(string format);
    uint GetClipboardSequenceNumber();
    bool IsClipboardFormatAvailable(uint format);
    IntPtr GetClipboardData(uint format);
    nuint GlobalSize(IntPtr handle);
    int GetLastError();
    void Sleep(TimeSpan delay);
}

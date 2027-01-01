using System.Collections.Concurrent;
using System.Runtime.InteropServices;
using Microsoft.Win32.SafeHandles;
using Terminal.Gui.Drivers;
using InputRecord = Terminal.Gui.Drivers.WindowsConsole.InputRecord;

namespace Paelyx.Twyx.Terminal.Runtime;

internal sealed class ConsoleInput(IInput<InputRecord> input, Action wake) : IInput<InputRecord>
{
    private ConcurrentQueue<InputRecord> _queue = null!;

    public CancellationTokenSource? ExternalCancellationTokenSource
    {
        get => input.ExternalCancellationTokenSource;
        set => input.ExternalCancellationTokenSource = value;
    }

    public void Dispose() => input.Dispose();

    public void Initialize(ConcurrentQueue<InputRecord> inputQueue)
    {
        input.Initialize(inputQueue);
        _queue = inputQueue;
    }

    public void Run(CancellationToken token)
    {
        if (token.IsCancellationRequested)
            return;

        var handle = GetStdHandle(-10);
        using var ready = new ConsoleWaitHandle(handle);
        var buffer = new InputRecord[64];
        Pump(ready, ReadBatch, () => CancelIoEx(handle, 0), _queue, wake, token);

        ReadOnlyMemory<InputRecord> ReadBatch()
        {
            // Read all available records up to the buffer size in one call. Terminal.Gui's
            // INPUT_RECORD union uses the native layout, including the UTF-16 key field.
            var bytes = MemoryMarshal.AsBytes(buffer.AsSpan());
            return ReadConsoleInputW(handle, ref bytes[0], buffer.Length, out var count)
                ? buffer.AsMemory(0, count)
                : default;
        }
    }

    internal static void Pump(WaitHandle ready, Func<ReadOnlyMemory<InputRecord>> read, Action cancelRead,
        ConcurrentQueue<InputRecord> queue, Action wake, CancellationToken token)
    {
        // Register may run inline on the reader. Only arm the timer here.
        // A non-key event can leave a console read blocked, and the first
        // CancelIoEx may race ahead of the actual read.
        var retry = new Timer(_ => cancelRead());
        try
        {
            using var registration = token.Register(() => retry.Change(10, 10));
            WaitHandle[] handles = [token.WaitHandle, ready];
            while (WaitHandle.WaitAny(handles) == 1)
            {
                foreach (var inputRecord in read().Span)
                {
                    var record = inputRecord;
                    // A physical Esc (or Ctrl+[ generating ESC) already has a virtual key. Let only raw ANSI
                    // sequences start the parser's escape timeout and consume more input.
                    if (record.EventType == WindowsConsole.EventType.Key &&
                        record.KeyEvent is { bKeyDown: true, wVirtualKeyCode: VK.ESCAPE or VK.OEM_4, UnicodeChar: '\e' })
                        record.KeyEvent.UnicodeChar = '\0';

                    // Windows can combine auto-repeats. Terminal.Gui dispatches once per record.
                    if (record.EventType == WindowsConsole.EventType.Key && record.KeyEvent is { bKeyDown: true, wRepeatCount: > 1 })
                    {
                        var single = record;
                        single.KeyEvent.wRepeatCount = 1;
                        for (var i = 0; i < record.KeyEvent.wRepeatCount; i++)
                            queue.Enqueue(single);
                    }
                    else
                        queue.Enqueue(record);
                }
                if (!token.IsCancellationRequested)
                    wake();
            }
        }
        finally
        {
            // Unregister first, then drain callbacks before releasing the handle.
            retry.DisposeAsync().AsTask().GetAwaiter().GetResult();
        }
    }

    private sealed class ConsoleWaitHandle : WaitHandle
    {
        public ConsoleWaitHandle(nint handle) => SafeWaitHandle = new SafeWaitHandle(handle, ownsHandle: false);
    }

    [DllImport("kernel32.dll")]
    private static extern nint GetStdHandle(int standardHandle);

    [DllImport("kernel32.dll")]
    private static extern bool ReadConsoleInputW(nint handle, ref byte buffer, int length, out int count);

    [DllImport("kernel32.dll")]
    private static extern bool CancelIoEx(nint handle, nint overlapped);
}

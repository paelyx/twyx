using System.Collections.Concurrent;
using System.Runtime.InteropServices;
using Microsoft.Win32.SafeHandles;
using Terminal.Gui.Drivers;

namespace Paelyx.Twyx.Terminal.Runtime;

internal sealed class ConsoleInput(Action wake) : AnsiInput, IInput<char>
{
    private ConcurrentQueue<char> _queue = null!;

    void IInput<char>.Initialize(ConcurrentQueue<char> inputQueue)
    {
        Initialize(inputQueue);
        _queue = inputQueue;
    }

    void IInput<char>.Run(CancellationToken token)
    {
        if (token.IsCancellationRequested)
            return;

        var handle = GetStdHandle(-10);
        using var ready = new ConsoleWaitHandle(handle);
        Pump(ready, Read, () => CancelIoEx(handle, 0), _queue, wake, token);
    }

    internal static void Pump(WaitHandle ready, Func<IEnumerable<char>> read, Action cancelRead,
        ConcurrentQueue<char> queue, Action wake, CancellationToken token)
    {
        // Register may run inline on the reader. Only arm the timer here.
        // A non-key event can leave ReadConsoleW blocked, and the first
        // CancelIoEx may race ahead of the actual read.
        var retry = new Timer(_ => cancelRead());
        try
        {
            using var registration = token.Register(() => retry.Change(10, 10));
            WaitHandle[] handles = [token.WaitHandle, ready];
            while (WaitHandle.WaitAny(handles) == 1)
            {
                foreach (var ch in read())
                    queue.Enqueue(ch);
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
    private static extern bool CancelIoEx(nint handle, nint overlapped);
}

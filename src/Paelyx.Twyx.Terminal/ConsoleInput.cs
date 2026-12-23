using System.Collections.Concurrent;
using System.Runtime.InteropServices;
using Microsoft.Win32.SafeHandles;
using Terminal.Gui.Drivers;

namespace Paelyx.Twyx.Terminal;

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
        var handle = GetStdHandle(-10);
        using var ready = new ConsoleWaitHandle(handle);
        using var stopped = new ManualResetEventSlim();
        using var registration = token.Register(() =>
        {
            // A non-key console event can signal readiness but leave ReadConsoleW
            // blocked. Cover cancellation just before that call starts as well.
            // ReSharper disable AccessToDisposedClosure
            while (!stopped.Wait(10))
                CancelIoEx(handle, 0);
        });

        try
        {
            Pump(ready, Read, _queue, wake, token);
        }
        finally
        {
            stopped.Set();
        }
    }

    internal static void Pump(WaitHandle ready, Func<IEnumerable<char>> read,
        ConcurrentQueue<char> queue, Action wake, CancellationToken token)
    {
        WaitHandle[] handles = [token.WaitHandle, ready];
        while (WaitHandle.WaitAny(handles) == 1)
        {
            foreach (var ch in read())
                queue.Enqueue(ch);
            wake();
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

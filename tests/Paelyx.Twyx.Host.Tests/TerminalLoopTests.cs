using System.Collections.Concurrent;
using Paelyx.Twyx.Application.Navigation;
using Paelyx.Twyx.Terminal;
using Terminal.Gui.Drivers;
using Xunit;

namespace Paelyx.Twyx.Host.Tests;

[Collection(nameof(HeadlessTerminal))]
public class TerminalLoopTests
{
    [Fact]
    public async Task Run_AlreadyCancelledReturnsWithoutReadingOrWaking()
    {
        var wakes = 0;
        var queue = new ConcurrentQueue<char>();
        using var cancel = new CancellationTokenSource();
        using IInput<char> input = HeadlessTerminal.Create(() => new ConsoleInput(() => wakes++));
        input.Initialize(queue);
        cancel.Cancel();

        await Task.Run(() => input.Run(cancel.Token)).WaitAsync(TimeSpan.FromSeconds(5));

        Assert.Empty(queue);
        Assert.Equal(0, wakes);
    }

    [Fact]
    public async Task Pump_CancelledAtRegistrationSkipsReadyInput()
    {
        using var ready = new AutoResetEvent(true);
        var queue = new ConcurrentQueue<char>();
        var cancelled = new CancellationToken(canceled: true);

        await Task.Run(() => ConsoleInput.Pump(ready, () => "q", () => { }, queue,
            () => Assert.Fail("Unexpected wake"), cancelled)).WaitAsync(TimeSpan.FromSeconds(5));

        Assert.Empty(queue);
    }

    [Fact]
    public async Task Pump_RetriesCancellationWhenFirstAttemptPrecedesBlockingRead()
    {
        using var cancel = new CancellationTokenSource();
        using var ready = new AutoResetEvent(true);
        using var interrupted = new ManualResetEventSlim();
        var reading = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var attempts = 0;
        var wakes = 0;
        var timeout = TimeSpan.FromSeconds(5);
        var pump = Task.Run(() => ConsoleInput.Pump(ready, Read, Interrupt, new(), () => wakes++, cancel.Token));

        await reading.Task.WaitAsync(timeout);
        await cancel.CancelAsync().WaitAsync(timeout);
        await pump.WaitAsync(timeout);

        Assert.True(attempts >= 2);
        Assert.Equal(0, wakes);

        IEnumerable<char> Read()
        {
            reading.SetResult();
            Assert.True(interrupted.Wait(timeout));
            return [];
        }

        void Interrupt()
        {
            // The first attempt finds no outstanding I/O yet.
            if (Interlocked.Increment(ref attempts) > 1)
                interrupted.Set();
        }
    }

    [Fact]
    public void Pump_PublishesEachBatchBeforeWakingAndPreservesSplitSequences()
    {
        using var cancel = new CancellationTokenSource();
        using var ready = new AutoResetEvent(true);
        var batches = new Queue<string>(["\x1b[B\x1b[", "A\x1b[B"]);
        var queue = new ConcurrentQueue<char>();
        var processor = new AnsiInputProcessor(queue);
        var commands = new List<NavigationCommand?>();
        processor.KeyDown += (_, key) => commands.Add(KeyboardInput.GetNavigationCommand(key));

        ConsoleInput.Pump(ready, batches.Dequeue, () => { }, queue, () =>
        {
            processor.ProcessQueue();
            if (batches.Count == 0)
                cancel.Cancel();
            else
                ready.Set();
        }, cancel.Token);

        Assert.Equal([NavigationCommand.Down, NavigationCommand.Up, NavigationCommand.Down], commands);
    }

    [Fact]
    public async Task Pump_CancellationUnblocksWaitingWithoutAnotherKey()
    {
        using var cancel = new CancellationTokenSource();
        using var ready = new AutoResetEvent(true);
        var published = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var queue = new ConcurrentQueue<char>();
        var pump = Task.Run(() => ConsoleInput.Pump(ready, () => "q", () => { }, queue, published.SetResult, cancel.Token));

        await published.Task.WaitAsync(TimeSpan.FromSeconds(5));
        cancel.Cancel();
        await pump.WaitAsync(TimeSpan.FromSeconds(5));

        Assert.Equal(['q'], queue);
    }

    [Fact]
    public async Task DirectoryCompletion_WakesDispatcherAndFollowingDrawWithoutKeyboardInput()
    {
        using var wakeup = new UiWakeup();
        using var app = TerminalGuiFactory.Create(new AnsiComponentFactory());
        // Exercise Invoke and the real timer queue without starting a console driver.
        app.Initialized = true;
        var timers = app.TimedEvents!;
        timers.Added += wakeup.OnTimerAdded;
        using var session = new NavigationSession("root", (_, _) => new DirectoryListing([new("file", false)]));
        var redraws = 0;
        Assert.True(wakeup.Wait(timers));

        await session.StartAsync(action => wakeup.Post(app, action), () => redraws++);

        Assert.True(wakeup.Wait(timers));
        Assert.Equal(0, redraws);
        timers.RunTimers();
        Assert.True(wakeup.Wait(timers));
        Assert.Equal(1, redraws);
        Assert.Equal("file", session.Left.SelectedEntry?.Entry.Name);
    }

    [Fact]
    public void Write_RetriesTheWholeBufferAfterAnOutputFailure()
    {
        using var output = HeadlessTerminal.Create(() => new PaneOutput());
        var buffer = new FailingBuffer();
        buffer.SetSize(5, 1);
        buffer.AddStr("abcde");
        output.Write(buffer);

        buffer.Move(2, 0);
        buffer.AddStr("X");
        buffer.FailNextWrite = true;
        Assert.Throws<IOException>(() => output.Write(buffer));

        output.Write(buffer);
        Assert.Contains("abXde", output.GetLastOutput());
    }

    private sealed class FailingBuffer : OutputBufferImpl, IOutputBuffer
    {
        public bool FailNextWrite { get; set; }

        IReadOnlyList<RasterImageCommand> IOutputBuffer.GetRasterImages()
        {
            if (!FailNextWrite)
                return GetRasterImages();

            FailNextWrite = false;
            throw new IOException("Simulated write failure");
        }
    }
}

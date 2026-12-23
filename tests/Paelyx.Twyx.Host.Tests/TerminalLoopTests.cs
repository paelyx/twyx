using System.Collections.Concurrent;
using Paelyx.Twyx.Application.Navigation;
using Paelyx.Twyx.Terminal;
using Terminal.Gui.Drivers;
using Xunit;

namespace Paelyx.Twyx.Host.Tests;

public class TerminalLoopTests
{
    [Fact]
    public async Task Run_AlreadyCancelledReturnsWithoutReadingOrWaking()
    {
        var wakes = 0;
        var queue = new ConcurrentQueue<char>();
        using var cancel = new CancellationTokenSource();
        using IInput<char> input = CreateDetachedInput(() => wakes++);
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

    private static ConsoleInput CreateDetachedInput(Action wake)
    {
        const string setting = "DisableRealDriverIO";
        var previous = Environment.GetEnvironmentVariable(setting);
        try
        {
            Environment.SetEnvironmentVariable(setting, "1");
            return new ConsoleInput(wake);
        }
        finally
        {
            Environment.SetEnvironmentVariable(setting, previous);
        }
    }
}

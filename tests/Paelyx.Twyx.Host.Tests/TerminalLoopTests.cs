using System.Collections.Concurrent;
using Paelyx.Twyx.Application.Navigation;
using Paelyx.Twyx.Terminal;
using Terminal.Gui.Drivers;
using Xunit;

namespace Paelyx.Twyx.Host.Tests;

public class TerminalLoopTests
{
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

        ConsoleInput.Pump(ready, batches.Dequeue, queue, () =>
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
        var pump = Task.Run(() => ConsoleInput.Pump(ready, () => "q", queue, published.SetResult, cancel.Token));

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
}

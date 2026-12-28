using System.Collections.Concurrent;
using System.Text;
using FluentAssertions;
using Paelyx.Twyx.Application.Navigation;
using Paelyx.Twyx.Host.Tests.Infrastructure;
using Paelyx.Twyx.Terminal.Input;
using Paelyx.Twyx.Terminal.Rendering;
using Paelyx.Twyx.Terminal.Runtime;
using Terminal.Gui.Drivers;
using Xunit;

namespace Paelyx.Twyx.Host.Tests.Terminal.Runtime;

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

        queue.Should().BeEmpty();
        wakes.Should().Be(0);
    }

    [Fact]
    public async Task Pump_CancelledAtRegistrationSkipsReadyInput()
    {
        using var ready = new AutoResetEvent(true);
        var queue = new ConcurrentQueue<char>();
        var cancelled = new CancellationToken(canceled: true);
        var woken = false;

        await Task.Run(() => ConsoleInput.Pump(ready, () => "q", () => { }, queue,
            () => woken = true, cancelled)).WaitAsync(TimeSpan.FromSeconds(5));

        woken.Should().BeFalse("Unexpected wake");
        queue.Should().BeEmpty();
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
        var wasInterrupted = false;
        var timeout = TimeSpan.FromSeconds(5);
        var pump = Task.Run(() => ConsoleInput.Pump(ready, Read, Interrupt, new(), () => wakes++, cancel.Token));

        await reading.Task.WaitAsync(timeout);
        await cancel.CancelAsync().WaitAsync(timeout);
        await pump.WaitAsync(timeout);

        wasInterrupted.Should().BeTrue();
        attempts.Should().BeGreaterThanOrEqualTo(2);
        wakes.Should().Be(0);

        IEnumerable<char> Read()
        {
            reading.SetResult();
            wasInterrupted = interrupted.Wait(timeout);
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
        var bindings = TestSettings.DefaultBindings;
        var emptyCommands = new HashSet<FileCommand>();
        var commands = new List<NavigationCommand?>();
        processor.KeyDown += (_, key) => commands.Add(
            MainWindowInputResolver.Resolve(key, bindings, emptyCommands, hasCoordinator: true, isSelectingDrive: false, canSelectDrive: true).Navigation);

        ConsoleInput.Pump(ready, batches.Dequeue, () => { }, queue, () =>
        {
            processor.ProcessQueue();
            if (batches.Count == 0)
                cancel.Cancel();
            else
                ready.Set();
        }, cancel.Token);

        commands.Should().Equal(NavigationCommand.Down, NavigationCommand.Up, NavigationCommand.Down);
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

        queue.Should().Equal('q');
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
        wakeup.Wait(timers).Should().BeTrue();

        await session.StartAsync(action => wakeup.Post(app, action), () => redraws++);

        wakeup.Wait(timers).Should().BeTrue();
        redraws.Should().Be(0);
        timers.RunTimers();
        wakeup.Wait(timers).Should().BeTrue();
        redraws.Should().Be(1);
        session.Left.SelectedEntry?.Entry.Name.Should().Be("file");
    }

    [Fact]
    public void Write_ChangesOnlyTheRequiredColorsAndRestoresBothAfterTheCursor()
    {
        using var output = HeadlessTerminal.Create(() => new PaneOutput(TerminalTheme.Default));
        var buffer = new OutputBufferImpl();
        buffer.SetSize(4, 1);
        var theme = TerminalTheme.Default;
        buffer.CurrentAttribute = theme.Source;
        buffer.AddStr("a");
        buffer.CurrentAttribute = theme.Type;
        buffer.AddStr("b");
        buffer.CurrentAttribute = theme.Cursor;
        buffer.AddStr("c");
        buffer.CurrentAttribute = theme.Source;
        buffer.AddStr("d");

        output.Write(buffer);

        output.GetLastOutput().Should().Be(
            "\e[38;2;166;191;161m\e[48;2;16;19;26ma\e[38;2;146;150;166mb" +
            "\e[38;2;16;19;26m\e[48;2;244;227;161mc\e[38;2;166;191;161m\e[48;2;16;19;26md");
    }

    [Theory]
    [InlineData("\e[0m")]
    [InlineData("\e[m")]
    [InlineData("\e[49m")]
    [InlineData("\e[1;22m")]
    public void CompactColors_RepeatsBothComponentsAfterStyleChanges(string reset)
    {
        const string foreground = "\e[38;2;1;2;3m";
        const string background = "\e[48;2;4;5;6m";
        const string other = "\e[48;2;7;8;9m";
        const string prefix = foreground + background + "a\e[2;3H";
        var suffix = other + "b" + reset + foreground + other + "c";
        var input = Encoding.UTF8.GetBytes(prefix + foreground + suffix);
        var destination = new byte[input.Length];

        var length = PaneOutput.CompactColors(input, destination);

        Encoding.UTF8.GetString(destination, 0, length).Should().Be(prefix + suffix);
    }

    [Fact]
    public void Write_DriveFrameUsesCursorColorAndResetsLinesEvenOnPartialUpdates()
    {
        using var output = HeadlessTerminal.Create(() => new PaneOutput(TerminalTheme.Default));
        var buffer = new OutputBufferImpl();
        buffer.SetSize(6, 1);
        var theme = TerminalTheme.Default;
        buffer.CurrentAttribute = theme.Cursor;
        buffer.AddStr("▊");
        buffer.CurrentAttribute = theme.DriveFrame;
        buffer.AddStr(" D: ");
        buffer.CurrentAttribute = theme.Accent;
        buffer.AddStr("▎");

        output.Write(buffer);

        const string start = "\e[4;53m\e[58:2::244:227:161m";
        const string end = "\e[24;55;59m";
        output.GetLastOutput().Should().Contain(start + " D: ").And.Contain(end + "▎")
            .And.NotContainAny("\e[1;4m", "\e[22;24m");

        buffer.Move(2, 0);
        buffer.CurrentAttribute = theme.DriveFrame;
        buffer.AddStr("E");
        output.Write(buffer);
        output.GetLastOutput().Should().Contain(start + "E").And.Contain(end + "▎");

        buffer.Move(0, 0);
        buffer.CurrentAttribute = theme.Text;
        buffer.AddStr("  E:  ");
        output.Write(buffer);
        output.GetLastOutput().Should().Contain("  E:  ").And.NotContainAny(start, end, "\e[1;4m", "\e[22;24m");
    }

    [Fact]
    public void Write_DriveFrameOmitsRgbLineColorWhenForcedTo16Colors()
    {
        using var output = HeadlessTerminal.Create(() => new PaneOutput(TerminalTheme.Default) { Force16Colors = true });
        var buffer = new OutputBufferImpl();
        buffer.SetSize(2, 1);
        buffer.CurrentAttribute = TerminalTheme.Default.DriveFrame;
        buffer.AddStr("D");
        buffer.CurrentAttribute = TerminalTheme.Default.Accent;
        buffer.AddStr("▎");

        output.Write(buffer);

        output.GetLastOutput().Should().Contain("\e[4;53mD").And.Contain("\e[24;55;59m▎")
            .And.NotContainAny("\e[58:", "\e[1;4m", "\e[22;24m");
    }

    [Fact]
    public void Write_OnlyRedrawsTheDriveEdgeWhenNeededToResetTheStyle()
    {
        using var output = HeadlessTerminal.Create(() => new PaneOutput(TerminalTheme.Default));
        var buffer = new OutputBufferImpl();
        buffer.SetSize(5, 1);
        var theme = TerminalTheme.Default;
        buffer.CurrentAttribute = theme.Cursor;
        buffer.AddStr("C");
        buffer.CurrentAttribute = theme.DriveFrame;
        buffer.AddStr("DE");
        buffer.CurrentAttribute = theme.Accent;
        buffer.AddStr("▎");
        buffer.CurrentAttribute = theme.Text;
        buffer.AddStr("F");
        output.Write(buffer);

        buffer.Move(4, 0);
        buffer.AddStr("G");
        output.Write(buffer);
        output.GetLastOutput().Should().Contain("G").And.NotContain("▎");

        buffer.Move(0, 0);
        buffer.CurrentAttribute = theme.DriveFrame;
        buffer.AddStr("C");
        buffer.CurrentAttribute = theme.Cursor;
        buffer.AddStr("D");
        output.Write(buffer);
        output.GetLastOutput().Should().Contain("\e[24;55;59mD").And.NotContain("▎");
    }

    [Fact]
    public void Write_UsesTheActiveThemeAndStopsTranslatingAfterTheLastDriveRun()
    {
        var theme = TerminalTheme.Default with { Cursor = TerminalTheme.Default.Source, Text = TerminalTheme.Default.Type };
        using var output = HeadlessTerminal.Create(() => new PaneOutput(theme));
        var buffer = new OutputBufferImpl();
        buffer.SetSize(4, 2);
        buffer.CurrentAttribute = theme.DriveFrame;
        buffer.AddStr("C");
        buffer.CurrentAttribute = theme.Cursor;
        buffer.AddStr("D");
        buffer.CurrentAttribute = theme.DriveFrame;
        buffer.AddStr("E");
        buffer.CurrentAttribute = theme.Accent;
        buffer.AddStr("▎");
        buffer.Move(0, 1);
        buffer.CurrentAttribute = theme.DriveFrame;
        buffer.AddStr("a");
        buffer.CurrentAttribute = theme.Text;
        buffer.AddStr("b");
        buffer.CurrentAttribute = theme.Source;
        buffer.AddStr("c");
        buffer.CurrentAttribute = theme.Type;
        buffer.AddStr("d");

        output.Write(buffer);

        const string start = "\e[4;53m\e[58:2::16:19:26m";
        output.GetLastOutput().Should().Contain(start + "C").And.Contain(start + "E")
            .And.Contain("\e[24;55;59m▎").And.Contain("\e[1;4ma")
            .And.Contain("\e[22;24mb\e[38;2;166;191;161m\e[48;2;16;19;26mc\e[38;2;146;150;166md");
    }

    [Fact]
    public void Write_RetriesTheWholeBufferAfterAnOutputFailure()
    {
        using var output = HeadlessTerminal.Create(() => new PaneOutput(TerminalTheme.Default));
        var buffer = new FailingBuffer();
        buffer.SetSize(5, 1);
        buffer.CurrentAttribute = TerminalTheme.Default.Source;
        buffer.AddStr("abcde");
        output.Write(buffer);

        buffer.Move(2, 0);
        buffer.AddStr("X");
        buffer.FailNextWrite = true;
        FluentActions.Invoking(() => output.Write(buffer)).Should().Throw<IOException>();

        output.Write(buffer);
        output.GetLastOutput().Should().Contain("\e[38;2;166;191;161m\e[48;2;16;19;26mabXde");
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

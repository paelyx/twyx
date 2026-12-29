using System.Collections.Concurrent;
using System.Text;
using FluentAssertions;
using Paelyx.Twyx.Application.Navigation;
using Paelyx.Twyx.Host.Tests.Infrastructure;
using Paelyx.Twyx.Terminal.Input;
using Paelyx.Twyx.Terminal.Rendering;
using Paelyx.Twyx.Terminal.Runtime;
using Terminal.Gui.Drivers;
using Terminal.Gui.Input;
using Terminal.Gui.Time;
using Terminal.Gui.Views;
using Xunit;
using InputRecord = Terminal.Gui.Drivers.WindowsConsole.InputRecord;

namespace Paelyx.Twyx.Host.Tests.Terminal.Runtime;

[Collection(nameof(HeadlessTerminal))]
public class TerminalLoopTests
{
    private static readonly HashSet<FileCommand> EmptyCommands = [];

    [Theory]
    [InlineData(WindowsConsole.ControlKeyState.LeftControlPressed, NavigationCommand.MarkAll)]
    [InlineData(WindowsConsole.ControlKeyState.LeftControlPressed | WindowsConsole.ControlKeyState.ShiftPressed, NavigationCommand.ClearMarks)]
    [InlineData(WindowsConsole.ControlKeyState.RightControlPressed | WindowsConsole.ControlKeyState.ShiftPressed, NavigationCommand.ClearMarks)]
    public void ConsoleInput_PreservesShiftForIdenticalControlCharacters(
        WindowsConsole.ControlKeyState modifiers, NavigationCommand expected)
    {
        var key = ProcessKey(KeyDown((VK)ConsoleKey.A, '\u0001', modifiers));

        Resolve(key, TestSettings.DefaultBindings).Navigation.Should().Be(expected);
    }

    [Theory]
    [InlineData(ConsoleKey.E, 'у', WindowsConsole.ControlKeyState.NoControlKeyPressed, 'E')]
    [InlineData(ConsoleKey.A, 'Ф', WindowsConsole.ControlKeyState.ShiftPressed, null)]
    public void ConsoleInput_OnlyUnmodifiedPhysicalLettersSelectDrives(
        ConsoleKey physical, char character, WindowsConsole.ControlKeyState modifiers, char? expected)
    {
        var key = ProcessKey(KeyDown((VK)physical, character, modifiers));

        var result = Resolve(key, TestSettings.DefaultBindings, isSelectingDrive: true);

        result.Should().Be(expected is null
            ? new MainWindowKeyResolution(MainWindowResolutionKind.Swallowed)
            : new MainWindowKeyResolution(MainWindowResolutionKind.ConfirmDriveLetter, DriveLetter: expected));
    }

    [Theory]
    [InlineData(ConsoleKey.A, 'ф', WindowsConsole.ControlKeyState.NoControlKeyPressed, "A")]
    [InlineData(ConsoleKey.A, 'Ф', WindowsConsole.ControlKeyState.ShiftPressed, "Shift+A")]
    [InlineData(ConsoleKey.D2, '@', WindowsConsole.ControlKeyState.ShiftPressed, "Shift+2")]
    [InlineData(ConsoleKey.A, 'A', WindowsConsole.ControlKeyState.CapslockOn, "A")]
    [InlineData(ConsoleKey.A, 'a', WindowsConsole.ControlKeyState.CapslockOn | WindowsConsole.ControlKeyState.ShiftPressed, "Shift+A")]
    public void ConsoleInput_ResolvesPhysicalShortcutAndPreservesTypedCharacter(
        ConsoleKey physical, char character, WindowsConsole.ControlKeyState modifiers, string shortcut)
    {
        var bindings = TestSettings.WithKeybindings($$"""{ "clearMarks": "{{shortcut}}" }""", out _);
        using var field = new TextField();

        var key = ProcessKey(KeyDown((VK)physical, character, modifiers));

        Resolve(key, bindings).Navigation.Should().Be(NavigationCommand.ClearMarks);
        field.NewKeyDownEvent(key);
        field.Text.Should().Be(character.ToString());
    }

    [Theory]
    [InlineData(ConsoleKey.Q, '@', WindowsConsole.ControlKeyState.NoControlKeyPressed)]
    [InlineData(ConsoleKey.E, '€', WindowsConsole.ControlKeyState.NumlockOn)]
    [InlineData(ConsoleKey.A, 'Ą', WindowsConsole.ControlKeyState.ShiftPressed)]
    [InlineData(ConsoleKey.Oem102, '|', WindowsConsole.ControlKeyState.NoControlKeyPressed)]
    [InlineData(ConsoleKey.Spacebar, ' ', WindowsConsole.ControlKeyState.NoControlKeyPressed)]
    public void ConsoleInput_AltGrTypesTextWithoutTriggeringPaneShortcuts(
        ConsoleKey physical, char character, WindowsConsole.ControlKeyState extra)
    {
        const WindowsConsole.ControlKeyState altGr =
            WindowsConsole.ControlKeyState.LeftControlPressed | WindowsConsole.ControlKeyState.RightAltPressed;
        var bindings = TestSettings.WithKeybindings("""
            { "clearMarks": ["Q", "Ctrl+Alt+Q", "E", "Ctrl+Alt+E", "Shift+A", "Ctrl+Alt+Shift+A"] }
            """, out _);
        using var field = new TextField();

        var key = ProcessKey(KeyDown((VK)physical, character, altGr | extra));
        field.NewKeyDownEvent(key);

        field.Text.Should().Be(character.ToString());
        Resolve(key, bindings).Kind.Should().Be(MainWindowResolutionKind.Unhandled);
    }

    [Theory]
    [InlineData(WindowsConsole.ControlKeyState.LeftAltPressed, '@')]
    [InlineData(WindowsConsole.ControlKeyState.RightAltPressed, '\0')]
    public void ConsoleInput_PreservesCtrlAltShortcutOutsideAltGrText(
        WindowsConsole.ControlKeyState alt, char character)
    {
        var bindings = TestSettings.WithKeybindings("""{ "clearMarks": "Ctrl+Alt+Q" }""", out _);

        var key = ProcessKey(KeyDown((VK)ConsoleKey.Q, character, WindowsConsole.ControlKeyState.LeftControlPressed | alt));

        Resolve(key, bindings).Navigation.Should().Be(NavigationCommand.ClearMarks);
    }

    private static MainWindowKeyResolution Resolve(Key key, CommandKeyBindings bindings, bool isSelectingDrive = false) =>
        MainWindowInputResolver.Resolve(key, bindings, EmptyCommands, hasCoordinator: true, isSelectingDrive, canSelectDrive: true);

    private static Key ProcessKey(InputRecord record)
    {
        var factory = HeadlessTerminal.Create(() => new ConsoleComponentFactory(() => { }, TerminalTheme.Default));
        using var output = factory.CreateOutput();
        var queue = new ConcurrentQueue<InputRecord>();
        var processor = factory.CreateInputProcessor(queue, new SystemTimeProvider());
        var keys = new List<Key>();
        processor.KeyDown += (_, key) => keys.Add(key);
        queue.Enqueue(record);

        processor.ProcessQueue();

        return keys.Should().ContainSingle().Which;
    }

    [Fact]
    public async Task Run_AlreadyCancelledReturnsWithoutReadingOrWaking()
    {
        var wakes = 0;
        var queue = new ConcurrentQueue<InputRecord>();
        using var cancel = new CancellationTokenSource();
        var factory = HeadlessTerminal.Create(() => new ConsoleComponentFactory(() => wakes++, TerminalTheme.Default));
        using var output = factory.CreateOutput();
        using var input = HeadlessTerminal.Create(factory.CreateInput);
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
        var queue = new ConcurrentQueue<InputRecord>();
        var cancelled = new CancellationToken(canceled: true);
        var woken = false;

        await Task.Run(() => ConsoleInput.Pump(ready, () => new[] { KeyDown(VK.DOWN) }, () => { }, queue,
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

        ReadOnlyMemory<InputRecord> Read()
        {
            reading.SetResult();
            wasInterrupted = interrupted.Wait(timeout);
            return default;
        }

        void Interrupt()
        {
            // The first attempt finds no outstanding I/O yet.
            if (Interlocked.Increment(ref attempts) > 1)
                interrupted.Set();
        }
    }

    [Fact]
    public void Pump_PublishesEachBatchBeforeWakingAndPreservesRepeatsWithoutDispatchingReleases()
    {
        using var cancel = new CancellationTokenSource();
        using var ready = new AutoResetEvent(true);
        var release = KeyDown(VK.DOWN);
        release.KeyEvent.bKeyDown = false;
        var batches = new Queue<InputRecord[]>([[KeyDown(VK.DOWN, repeats: 2), release], [KeyDown(VK.UP), KeyDown(VK.DOWN)]]);
        var queue = new ConcurrentQueue<InputRecord>();
        var factory = HeadlessTerminal.Create(() => new ConsoleComponentFactory(() => { }, TerminalTheme.Default));
        using var output = factory.CreateOutput();
        var processor = factory.CreateInputProcessor(queue, new SystemTimeProvider());
        var bindings = TestSettings.DefaultBindings;
        var emptyCommands = new HashSet<FileCommand>();
        var commands = new List<NavigationCommand?>();
        processor.KeyDown += (_, key) => commands.Add(
            MainWindowInputResolver.Resolve(key, bindings, emptyCommands, hasCoordinator: true, isSelectingDrive: false, canSelectDrive: true).Navigation);

        ConsoleInput.Pump(ready, () => batches.Dequeue(), () => { }, queue, () =>
        {
            processor.ProcessQueue();
            if (batches.Count == 0)
                cancel.Cancel();
            else
                ready.Set();
        }, cancel.Token);

        commands.Should().Equal(NavigationCommand.Down, NavigationCommand.Down, NavigationCommand.Up, NavigationCommand.Down);
    }

    [Fact]
    public async Task Pump_CancellationUnblocksWaitingWithoutAnotherKey()
    {
        using var cancel = new CancellationTokenSource();
        using var ready = new AutoResetEvent(true);
        var published = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var queue = new ConcurrentQueue<InputRecord>();
        var key = KeyDown(VK.DOWN);
        var pump = Task.Run(() => ConsoleInput.Pump(ready, () => new[] { key }, () => { }, queue, published.SetResult, cancel.Token));

        await published.Task.WaitAsync(TimeSpan.FromSeconds(5));
        cancel.Cancel();
        await pump.WaitAsync(TimeSpan.FromSeconds(5));

        queue.Should().Equal(key);
    }

    private static InputRecord KeyDown(VK key, char character = '\0', WindowsConsole.ControlKeyState modifiers = 0,
        ushort repeats = 1) => new()
        {
            EventType = WindowsConsole.EventType.Key,
            KeyEvent = new WindowsConsole.KeyEventRecord
            {
                bKeyDown = true,
                wRepeatCount = repeats,
                wVirtualKeyCode = key,
                UnicodeChar = character,
                dwControlKeyState = modifiers
            }
        };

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

    [Theory]
    [InlineData((VK)0xBE, '.', (WindowsConsole.ControlKeyState)0, ".")]
    [InlineData((VK)0xBE, '>', WindowsConsole.ControlKeyState.ShiftPressed, ">")]
    [InlineData((VK)0xBE, 'ю', (WindowsConsole.ControlKeyState)0, "ю")]
    [InlineData((VK)0xBC, ',', (WindowsConsole.ControlKeyState)0, ",")]
    [InlineData((VK)0xBC, 'б', (WindowsConsole.ControlKeyState)0, "б")]
    public void ConsoleKeyConverter_PreservesOemUnicodeTextForFilterRegardlessOfLayout(
        VK vk, char unicodeChar, WindowsConsole.ControlKeyState modifiers, string expected)
    {
        var factory = HeadlessTerminal.Create(() => new ConsoleComponentFactory(() => { }, TerminalTheme.Default));
        using var output = factory.CreateOutput();
        var queue = new ConcurrentQueue<InputRecord>();
        queue.Enqueue(KeyDown(vk, unicodeChar, modifiers));
        var processor = factory.CreateInputProcessor(queue, new SystemTimeProvider());
        string? extracted = null;
        processor.KeyDown += (_, key) =>
        {
            MainWindowInputResolver.TryExtractFilterText(key, out extracted).Should().BeTrue();
        };

        processor.ProcessQueue();
        extracted.Should().Be(expected);
    }

    [Fact]
    public void ConsoleOutput_LeavesTheShellKeyboardModeUntouched()
    {
        var factory = HeadlessTerminal.Create(() => new ConsoleComponentFactory(() => { }, TerminalTheme.Default));
        using var output = factory.CreateOutput();

        output.Write(EscSeqUtils.CSI_EnableKittyKeyboardFlags(EscSeqUtils.KittyKeyboardRequestedFlags));
        output.Write("\e[?u");
        output.Write(EscSeqUtils.CSI_DisableKittyKeyboardFlags);

        output.GetLastOutput().Should().Be("\e[?u");
    }

    [Theory]
    [InlineData(VK.ESCAPE, "\e")]
    [InlineData((VK)0, "\e[27;1u")]
    public void Pump_EscapeCancelsDriveSelectionBeforeTheNextKeyInTheSameBatch(VK keyCode, string sequence)
    {
        using var cancel = new CancellationTokenSource();
        using var ready = new AutoResetEvent(true);
        var factory = HeadlessTerminal.Create(() => new ConsoleComponentFactory(() => { }, TerminalTheme.Default));
        using var output = factory.CreateOutput();
        var queue = new ConcurrentQueue<InputRecord>();
        var processor = factory.CreateInputProcessor(queue, new SystemTimeProvider());
        var commands = new List<MainWindowKeyResolution>();
        processor.KeyDown += (_, key) => commands.Add(
            Resolve(key, TestSettings.DefaultBindings, isSelectingDrive: commands.Count == 0));
        InputRecord[] batch = [.. sequence.Select(character => KeyDown(keyCode, character)), KeyDown(VK.DOWN)];

        ConsoleInput.Pump(ready, () => batch, () => { }, queue, cancel.Cancel, cancel.Token);
        processor.ProcessQueue();

        commands.Should().Equal(
            new MainWindowKeyResolution(MainWindowResolutionKind.CancelDriveSelection),
            new MainWindowKeyResolution(MainWindowResolutionKind.Navigation, Navigation: NavigationCommand.Down));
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
            "\e[38;2;166;191;161m\e[48;2;24;22;22ma\e[38;2;154;148;140mb" +
            "\e[38;2;16;19;26m\e[48;2;244;227;161mc\e[38;2;166;191;161m\e[48;2;24;22;22md");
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
        buffer.CurrentAttribute = theme.ActiveDrive;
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

        const string start = "\e[4;53m\e[58:2::24:22:22m";
        output.GetLastOutput().Should().Contain(start + "C").And.Contain(start + "E")
            .And.Contain("\e[24;55;59m▎").And.Contain("\e[1;4ma")
            .And.Contain("\e[22;24mb\e[38;2;166;191;161m\e[48;2;24;22;22mc\e[38;2;154;148;140md");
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
        output.GetLastOutput().Should().Contain("\e[38;2;166;191;161m\e[48;2;24;22;22mabXde");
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

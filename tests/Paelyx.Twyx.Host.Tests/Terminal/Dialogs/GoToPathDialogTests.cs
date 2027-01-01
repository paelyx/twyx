using System.Collections.Concurrent;
using FluentAssertions;
using Paelyx.Twyx.Application.Navigation;
using Paelyx.Twyx.Host.Tests.Infrastructure;
using Paelyx.Twyx.Terminal;
using Paelyx.Twyx.Terminal.Dialogs;
using Paelyx.Twyx.Terminal.Input;
using Paelyx.Twyx.Terminal.Rendering;
using Terminal.Gui.App;
using Terminal.Gui.Drivers;
using Terminal.Gui.Input;
using Terminal.Gui.Views;
using Xunit;
using GuiApplication = Terminal.Gui.App.Application;

namespace Paelyx.Twyx.Host.Tests.Terminal.Dialogs;

[Collection(nameof(HeadlessTerminal))]
public class GoToPathDialogTests
{
    [Fact]
    public async Task UneditableBasePath_LeavesFieldEmptyAndKeepsOtherPinsOnCancel()
    {
        using var posted = new BlockingCollection<Action>();
        using var session = new NavigationSession("D:\\A\uD800B", (_, _) => new DirectoryListing([]),
            probe: (_, _) => new(PathTarget.Directory), tabs: new TabSnapshot([], [new(@"C:\Work", "Work")]));
        await session.StartAsync(posted.Add, () => { });
        Next(posted)();
        Next(posted)();
        using var app = CreateApp();
        using var navigation = session.TryBeginGoToPath()!;
        using var dialog = new GoToPathDialog(navigation, TestSettings.Default);
        app.Invoke(() =>
        {
            dialog.InputField.Text.Should().BeEmpty();
            GetMessage(dialog).Should().Contain("path");
            Press(app, KeyCode.Esc);
        });
        app.Run(dialog);
        session.Left.Path.Should().Be("D:\\A\uD800B");
        session.CaptureTabs().Right.Should().Equal(new PaneTab(@"C:\Work", "Work"));
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task UneditableCompletion_RejectsPendingSubmitAndAllowsAnotherMatch(bool early)
    {
        using var posted = new BlockingCollection<Action>();
        var probes = new List<string>();
        using var session = new NavigationSession(@"D:\Start",
            (_, _) => new DirectoryListing([new("A\uD800B", true), new("A🚀", true)]),
            probe: (path, _) =>
            {
                probes.Add(path);
                return new(PathTarget.Directory);
            });
        await session.StartAsync(posted.Add, () => { });
        Next(posted)();
        using var app = CreateApp();
        using var navigation = session.TryBeginGoToPath()!;
        using var dialog = new GoToPathDialog(navigation, TestSettings.Default);
        app.Invoke(() =>
        {
            app.RaisePasteEvent("A");
            var matches = Next(posted);
            if (!early)
                matches();
            Press(app, KeyCode.Tab);
            if (early)
            {
                Press(app, KeyCode.Enter);
                matches();
            }
            dialog.InputField.Text.Should().Be("A");
            GetMessage(dialog).Should().Contain("complete");
            Press(app, KeyCode.Enter);
            GetMessage(dialog).Should().Contain("complete");
            Press(app, KeyCode.CursorDown);
            Press(app, KeyCode.Tab);
            dialog.InputField.Text.Should().Be(@"A🚀\");
            Press(app, KeyCode.Enter);
            Next(posted)();
        });
        app.Run(dialog);
        probes.Should().Equal(@"D:\Start\A🚀");
    }

    [Theory]
    [InlineData(@"C:\Projects\README.md")]
    [InlineData("\"C:\\Projects\\README.md\"")]
    public async Task PasteFileAndImmediatelyPressEnter_SelectsFileOutsideInitialViewport(string pastedPath)
    {
        const int rows = 4;
        using var posted = new BlockingCollection<Action>();
        var launcherCalls = new List<string>();
        var launcher = new TestFileLauncher(path =>
        {
            launcherCalls.Add(path);
            return FileLaunchResult.Success;
        });
        using var session = new NavigationSession(@"D:\Work👩‍💻", (path, _) =>
            path == @"C:\Projects"
                ? new DirectoryListing([new("README.md", false), .. Enumerable.Range(1, 20).Select(i => new DirectoryEntry($"doc{i}.txt", false))])
                : new DirectoryListing([new("other", true)]),
            probe: (path, _) => path == @"C:\Projects\README.md" ? new(PathTarget.File) : new(PathTarget.NotFound),
            fileLauncher: launcher);
        session.Resize(rows);
        await session.StartAsync(posted.Add, () => { });
        Next(posted)();
        var other = Snapshot(session.Right);
        using var app = CreateApp();
        using var navigation = session.TryBeginGoToPath()!;
        using var dialog = new GoToPathDialog(navigation, TestSettings.Default);
        app.Invoke(() =>
        {
            dialog.InputField.SelectedText.Should().Be(@"D:\Work👩‍💻");
            var clipboard = new FakeClipboard(false, false);
            clipboard.SetClipboardData(pastedPath);
            app.RaisePasteEvent(clipboard.GetClipboardData()).Should().BeTrue();
            Press(app, KeyCode.Enter);
            Next(posted)();
            GetMessage(dialog).Should().NotBe("Path not found.");
        });

        app.Run(dialog);

        dialog.IsRunning.Should().BeFalse();
        session.Active.Path.Should().Be(@"C:\Projects");
        session.Active.SelectedEntry!.Value.Entry.Name.Should().Be("README.md");
        session.Active.Top.Should().BePositive();
        var entryRows = DirectoryPane.EffectiveEntryRows(rows, session.Active.HasParent);
        session.Active.Cursor.Should().BeInRange(session.Active.Top, session.Active.Top + entryRows - 1);
        Snapshot(session.Right).Should().Be(other);
        launcherCalls.Should().BeEmpty();
    }

    [Theory]
    [InlineData(KeyCode.CursorLeft, @"xD:\Start")]
    [InlineData(KeyCode.Home, @"xD:\Start")]
    [InlineData(KeyCode.CursorRight, @"D:\Startx")]
    [InlineData(KeyCode.End, @"D:\Startx")]
    public async Task InitialSelection_MovesToBoundaryBeforeTyping(KeyCode key, string expected)
    {
        using var posted = new BlockingCollection<Action>();
        using var session = new NavigationSession(@"D:\Start", (_, _) => new DirectoryListing([]),
            probe: (_, _) => new(PathTarget.Directory));
        await session.StartAsync(posted.Add, () => { });
        Next(posted)();
        using var app = CreateApp();
        using var navigation = session.TryBeginGoToPath()!;
        using var dialog = new GoToPathDialog(navigation, TestSettings.Default);
        app.Invoke(() =>
        {
            Press(app, key);
            Press(app, (KeyCode)'x');
            dialog.InputField.Text.Should().Be(expected);
            Press(app, KeyCode.Esc);
        });

        app.Run(dialog);
    }

    [Theory]
    [InlineData("Pro", @"D:\Start\Projects")]
    [InlineData("Missing", @"D:\Start\Missing")]
    [InlineData("Pro", null)]
    public async Task EarlyTabThenEnter_WaitsForCompletionUnlessCancelled(string input, string? expected)
    {
        using var posted = new BlockingCollection<Action>();
        var probes = new List<string>();
        using var session = new NavigationSession(@"D:\Start", (_, _) => new DirectoryListing([new("Projects", true)]),
            probe: (path, _) =>
            {
                probes.Add(path);
                return new(PathTarget.Directory);
            });
        await session.StartAsync(posted.Add, () => { });
        Next(posted)();
        using var app = CreateApp();
        using var navigation = session.TryBeginGoToPath()!;
        using var dialog = new GoToPathDialog(navigation, TestSettings.Default);
        app.Invoke(() =>
        {
            app.RaisePasteEvent(input);
            Press(app, KeyCode.Tab);
            var matches = Next(posted);
            Press(app, KeyCode.Enter);
            Press(app, KeyCode.Enter);
            if (expected is null)
                Press(app, KeyCode.Esc);
            matches();
            if (expected is not null)
                Next(posted)();
        });

        app.Run(dialog);
        probes.Should().Equal(expected is null ? Array.Empty<string>() : [expected]);
        session.Active.Path.Should().Be(expected ?? @"D:\Start");
    }

    [Theory]
    [InlineData(@"c:\pro", false)]
    [InlineData(@"C:\Pro", true)]
    public async Task EarlyTab_CompletesOnceAndAllowsAnotherSegment(string prefix, bool paste)
    {
        using var posted = new BlockingCollection<Action>();
        using var session = new NavigationSession(@"D:\Start", (path, _) => path.ToLowerInvariant() switch
        {
            @"c:\" => new DirectoryListing([new("Program.txt", false), new("Projects", true)]),
            @"c:\projects" => new DirectoryListing([new("Source", true)]),
            _ => new DirectoryListing([])
        }, probe: (_, _) => new(PathTarget.Directory));
        await session.StartAsync(posted.Add, () => { });
        Next(posted)();
        using var app = CreateApp();
        using var navigation = session.TryBeginGoToPath()!;
        using var dialog = new GoToPathDialog(navigation, TestSettings.Default);
        app.Invoke(() =>
        {
            if (paste)
                app.RaisePasteEvent(prefix);
            else
                foreach (var c in prefix)
                    Press(app, (KeyCode)c);
            Press(app, KeyCode.Tab);
            Press(app, KeyCode.Tab);
            Next(posted)();
            dialog.InputField.Text.Should().Be(prefix[0] + @":\Projects\");
            Press(app, (KeyCode)'s');
            Next(posted)();
            Press(app, KeyCode.Tab);
            dialog.InputField.Text.Should().Be(prefix[0] + @":\Projects\Source\");
            dialog.InputField.HasFocus.Should().BeTrue();
            Press(app, KeyCode.Esc);
        });

        app.Run(dialog);
        session.Active.Should().BeSameAs(session.Left);
        session.Active.Path.Should().Be(@"D:\Start");
    }

    [Fact]
    public async Task ArrowsScrollMatchesAndTabPreservesPrefix_EmptyResultsKeepFocus()
    {
        using var posted = new BlockingCollection<Action>();
        using var session = new NavigationSession(@"D:\Start", (_, _) =>
            new DirectoryListing([new("Down", true), new("Do.txt", false), new("Docs", true), new("Downloads", true)]),
            probe: (_, _) => new(PathTarget.Directory));
        await session.StartAsync(posted.Add, () => { });
        Next(posted)();
        using var app = CreateApp();
        using var navigation = session.TryBeginGoToPath()!;
        using var dialog = new GoToPathDialog(navigation, TestSettings.Default, rows: 2);
        app.Invoke(() =>
        {
            app.RaisePasteEvent("../dO");
            Next(posted)();
            Press(app, KeyCode.CursorDown);
            Press(app, KeyCode.CursorDown);
            dialog.SubViews.OfType<Label>().Select(label => label.Text).Should().ContainInOrder("Down", "Downloads");
            Press(app, KeyCode.CursorUp);
            Press(app, KeyCode.Tab);
            dialog.InputField.Text.Should().Be(@"../Down\");
            Press(app, (KeyCode)'z');
            Next(posted)();
            Press(app, KeyCode.Tab);
            dialog.InputField.Text.Should().Be(@"../Down\z");
            dialog.InputField.HasFocus.Should().BeTrue();
            GetMessage(dialog).Should().BeEmpty();
            Press(app, KeyCode.Esc);
        });

        app.Run(dialog);
    }

    [Fact]
    public async Task PageKeys_MoveByVisibleRowsAndUpdateCounterForQuotedPrefix()
    {
        using var posted = new BlockingCollection<Action>();
        using var session = new NavigationSession(@"D:\Start", (_, _) =>
            new DirectoryListing([.. Enumerable.Range(1, 6).Select(i => new DirectoryEntry($"Dir {i}", true))]),
            probe: (_, _) => new(PathTarget.Directory));
        await session.StartAsync(posted.Add, () => { });
        Next(posted)();
        using var app = CreateApp();
        using var navigation = session.TryBeginGoToPath()!;
        using var dialog = new GoToPathDialog(navigation, TestSettings.Default, rows: 2);
        app.Invoke(() =>
        {
            app.RaisePasteEvent("\"C:\\Dir \"");
            Next(posted)();
            var labels = dialog.SubViews.OfType<Label>().Select(label => label.Text);
            labels.Should().ContainSingle(text => text.StartsWith("1/6"));
            var first = dialog.Highlight!.Value;
            Press(app, KeyCode.PageDown);
            labels.Should().ContainSingle(text => text.StartsWith("3/6"));
            dialog.Highlight.Should().Be(first with { Row = first.Row + 1 });
            Press(app, KeyCode.PageDown);
            Press(app, KeyCode.PageDown);
            labels.Should().ContainSingle(text => text.StartsWith("6/6"));
            Press(app, KeyCode.PageUp);
            labels.Should().ContainSingle(text => text.StartsWith("4/6"));
            Press(app, KeyCode.Tab);
            dialog.InputField.Text.Should().Be(@"C:\Dir 4\");
            dialog.Highlight.Should().BeNull();
            dialog.InputField.HasFocus.Should().BeTrue();
            labels.Should().NotContain(text => text.Contains("/6"));
            Press(app, KeyCode.Esc);
        });

        app.Run(dialog);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Closing_IgnoresRemainingKeysAndTextChanges(bool submit)
    {
        using var posted = new BlockingCollection<Action>();
        using var session = new NavigationSession(@"D:\Start", (_, _) => new DirectoryListing([]),
            probe: (_, _) => new(PathTarget.Directory));
        await session.StartAsync(posted.Add, () => { });
        Next(posted)();
        using var app = CreateApp();
        using var navigation = session.TryBeginGoToPath()!;
        using var dialog = new GoToPathDialog(navigation, TestSettings.Default);
        app.Invoke(() =>
        {
            app.RaisePasteEvent("Docs");
            Press(app, submit ? KeyCode.Enter : KeyCode.Esc);
            if (submit)
                Next(posted)();

            var message = GetMessage(dialog);
            dialog.InputField.NewKeyDownEvent(new Key((KeyCode)'x'));
            dialog.InputField.Text.Should().Be("Docs");
            dialog.InputField.Text = "late edit";
            dialog.InputField.NewKeyDownEvent(new Key(KeyCode.Enter));
            GetMessage(dialog).Should().Be(message);
        });

        app.Run(dialog);
        session.Active.Path.Should().Be(submit ? @"D:\Start\Docs" : @"D:\Start");
        posted.Should().BeEmpty();
    }

    [Fact]
    public async Task EnterUsesTypedTextAndAllowsCorrectionAfterAnError()
    {
        using var posted = new BlockingCollection<Action>();
        var probes = new List<string>();
        using var session = new NavigationSession(@"D:\Start", (_, _) => new DirectoryListing([new("Docs", true)]),
            probe: (path, _) =>
            {
                probes.Add(path);
                return path == @"D:\Start\Docs" ? new(PathTarget.Directory) : new(PathTarget.AccessDenied);
            });
        await session.StartAsync(posted.Add, () => { });
        Next(posted)();
        using var app = CreateApp();
        using var navigation = session.TryBeginGoToPath()!;
        using var dialog = new GoToPathDialog(navigation, TestSettings.Default);
        app.Invoke(() =>
        {
            app.RaisePasteEvent("Do");
            Next(posted)();
            Press(app, KeyCode.Enter);
            Press(app, KeyCode.Enter);
            Next(posted)();
            GetMessage(dialog).Should().Be("Access denied.");
            dialog.InputField.Text.Should().Be("Do");
            dialog.InputField.HasFocus.Should().BeTrue();
            app.RaisePasteEvent("cs");
            GetMessage(dialog).Should().BeEmpty();
            Press(app, KeyCode.Enter);
            Next(posted)();
            GetMessage(dialog).Should().NotBe("Access denied.");
        });

        app.Run(dialog);
        probes.Should().Equal(@"D:\Start\Do", @"D:\Start\Docs");
        session.Active.Path.Should().Be(@"D:\Start\Docs");
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task EditingAndClosingIgnoreQueuedCompletionAndNavigation(bool submitAfterTab)
    {
        using var posted = new BlockingCollection<Action>();
        using var session = new NavigationSession(@"D:\Start", (_, _) => new DirectoryListing([new("Docs", true)]),
            probe: (_, _) => new(PathTarget.Directory));
        await session.StartAsync(posted.Add, () => { });
        Next(posted)();
        using var app = CreateApp();
        using var navigation = session.TryBeginGoToPath()!;
        using var dialog = new GoToPathDialog(navigation, TestSettings.Default);
        Action? late = null;
        app.Invoke(() =>
        {
            app.RaisePasteEvent("D");
            Press(app, KeyCode.Tab);
            var staleMatch = Next(posted);
            if (submitAfterTab)
                Press(app, KeyCode.Enter);
            Press(app, (KeyCode)'a');
            staleMatch();
            dialog.InputField.Text.Should().Be("Da");
            Press(app, KeyCode.Enter);
            var staleSubmit = Next(posted);
            Press(app, (KeyCode)'y');
            staleSubmit();
            session.Active.Path.Should().Be(@"D:\Start");
            Press(app, KeyCode.Enter);
            late = Next(posted);
            Press(app, KeyCode.Esc);
        });

        app.Run(dialog);
        late!();
        session.Active.Path.Should().Be(@"D:\Start");
    }

    [Fact]
    public async Task SubmitCompletingWhileHelpIsOpen_KeepsHelpOpenThenClosesGoToPathCleanly()
    {
        using var posted = new BlockingCollection<Action>();
        using var session = new NavigationSession(@"D:\Start", (_, _) => new DirectoryListing([new("Docs", true)]),
            probe: (_, _) => new(PathTarget.Directory));
        await session.StartAsync(posted.Add, () => { });
        Next(posted)();

        using var app = CreateApp();
        app.Driver!.SetScreenSize(80, 24);
        using var navigation = session.TryBeginGoToPath()!;
        using var dialog = new GoToPathDialog(navigation, TestSettings.Default);

        Action? submitCallback = null;
        var helpSawCompletedPath = false;
        var helpRemainedTopAfterSubmit = false;
        var helpClosedByEsc = false;

        app.Iteration += (_, _) =>
        {
            if (app.TopRunnableView is not KeybindingsHelpDialog help || submitCallback is null)
                return;

            var deliver = submitCallback;
            submitCallback = null;
            deliver();

            helpSawCompletedPath = session.Active.Path == @"D:\Start\Docs";
            helpRemainedTopAfterSubmit = ReferenceEquals(app.TopRunnableView, help) && help.IsRunning;

            Press(app, KeyCode.Esc);
            helpClosedByEsc = true;
        };

        app.Invoke(() =>
        {
            app.RaisePasteEvent("Docs");
            Press(app, KeyCode.Enter);
            submitCallback = Next(posted);
            Press(app, KeyCode.F1);
        });

        app.Run(dialog);

        helpSawCompletedPath.Should().BeTrue();
        helpRemainedTopAfterSubmit.Should().BeTrue();
        helpClosedByEsc.Should().BeTrue();
        dialog.IsRunning.Should().BeFalse();
        session.Active.Path.Should().Be(@"D:\Start\Docs");
    }

    [Fact]
    public async Task CompletionArrivingWhileHelpIsOpen_PreservesCompletedCaretPositionForNextSegment()
    {
        using var posted = new BlockingCollection<Action>();
        using var session = new NavigationSession(@"D:\Start", (_, _) => new DirectoryListing([new("Projects", true)]),
            probe: (_, _) => new(PathTarget.Directory));
        await session.StartAsync(posted.Add, () => { });
        Next(posted)();

        using var app = CreateApp();
        app.Driver!.SetScreenSize(80, 24);
        using var navigation = session.TryBeginGoToPath()!;
        using var dialog = new GoToPathDialog(navigation, TestSettings.Default);

        Action? matchCallback = null;
        string? textAfterTypingNextSegment = null;
        var inputFocusedAfterHelp = false;

        app.Iteration += (_, _) =>
        {
            if (app.TopRunnableView is not KeybindingsHelpDialog || matchCallback is null)
                return;

            var deliver = matchCallback;
            matchCallback = null;
            deliver();
            dialog.InputField.Text.Should().Be(@"Projects\");

            Press(app, KeyCode.Esc);
        };

        app.Invoke(() =>
        {
            app.RaisePasteEvent("Pro");
            Press(app, KeyCode.Tab);
            matchCallback = Next(posted);
            Press(app, KeyCode.F1);

            inputFocusedAfterHelp = dialog.InputField.HasFocus;
            Press(app, (KeyCode)'x');
            textAfterTypingNextSegment = dialog.InputField.Text;
            Press(app, KeyCode.Esc);
        });

        app.Run(dialog);

        inputFocusedAfterHelp.Should().BeTrue();
        textAfterTypingNextSegment.Should().Be(@"Projects\x");
    }

    [Fact]
    public async Task GoToPath_EnterWithMainWindowHandlerDispatchesZeroOpensInDialogAndOneInPane()
    {
        using var posted = new BlockingCollection<Action>();
        using var session = new NavigationSession(@"D:\Work", (path, _) =>
            path == @"C:\Projects"
                ? new DirectoryListing([new("README.md", false)])
                : new DirectoryListing([new("initial.txt", false)]),
            probe: (path, _) => path == @"C:\Projects\README.md" ? new(PathTarget.File) : new(PathTarget.NotFound));
        await session.StartAsync(posted.Add, () => { });
        Next(posted)();
        session.Active.SelectedEntry!.Value.Entry.Name.Should().Be("initial.txt");

        var available = new HashSet<FileCommand> { FileCommand.GoToPath };
        var dispatched = new List<NavigationCommand>();
        using var app = CreateApp();
        using var window = new MainWindow(session, TerminalTheme.Default, TestSettings.Default, available) { App = app };

        TerminalApp.AttachMainWindowKeyDown(
            app,
            window,
            key => TerminalApp.HandleMainWindowKeyDown(
                key,
                TestSettings.DefaultBindings,
                available,
                hasCoordinator: false,
                app.RequestStop,
                dispatched.Add,
                fileCommand =>
                {
                    if (fileCommand == FileCommand.GoToPath)
                        GoToPathDialog.Show(app, session, TestSettings.Default, available);
                }));

        var submitted = false;
        app.Iteration += (_, _) =>
        {
            if (submitted || app.TopRunnableView is not GoToPathDialog)
                return;

            submitted = true;
            app.RaisePasteEvent(@"C:\Projects\README.md").Should().BeTrue();
            Press(app, KeyCode.Enter);
            Next(posted)();
        };

        app.Invoke(() =>
        {
            app.TopRunnableView.Should().BeSameAs(window);
            // Open Go to Path via the main window shortcut while a file is focused
            Press(app, KeyCode.L | KeyCode.CtrlMask);
            submitted.Should().BeTrue();
            dispatched.Should().BeEmpty();
            session.Active.Path.Should().Be(@"C:\Projects");
            session.Active.SelectedEntry!.Value.Entry.Name.Should().Be("README.md");

            // Next Enter in the main window dispatches exactly one Open command
            Press(app, KeyCode.Enter);
            dispatched.Should().Equal(NavigationCommand.Open);
            app.RequestStop();
        });

        app.Run(window);
    }

    private static object Snapshot(DirectoryPane pane) =>
        new { pane.Path, pane.VisibleListing, pane.SelectedEntry, pane.Cursor, pane.Top, pane.ContentVersion, pane.UserNavigationVersion };

    private static Action Next(BlockingCollection<Action> posted) =>
        posted.TryTake(out var action, TimeSpan.FromSeconds(5)) ? action : throw new TimeoutException();

    private static void Press(IApplication app, KeyCode key) => app.Keyboard.RaiseKeyDownEvent(new Key(key));

    private static string GetMessage(GoToPathDialog dialog) =>
        dialog.SubViews.OfType<Label>().First().Text;

    private static IApplication CreateApp()
    {
        var app = HeadlessTerminal.Create(() => GuiApplication.Create().Init("ansi"));
        app.Keyboard.KeyBindings.Clear();
        return app;
    }

    private sealed class TestFileLauncher(Func<string, FileLaunchResult> open) : IFileLauncher
    {
        public FileLaunchResult Open(string fullPath) => open(fullPath);
    }
}

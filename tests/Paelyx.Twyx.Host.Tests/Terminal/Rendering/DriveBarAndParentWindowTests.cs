using System.Collections.Concurrent;
using System.Drawing;
using FluentAssertions;
using Paelyx.Twyx.Application.Navigation;
using Paelyx.Twyx.Application.Operations;
using Paelyx.Twyx.Host.Tests.Infrastructure;
using Paelyx.Twyx.Terminal;
using Paelyx.Twyx.Terminal.Dialogs;
using Paelyx.Twyx.Terminal.Input;
using Paelyx.Twyx.Terminal.Rendering;
using Paelyx.Twyx.Terminal.Runtime;
using Paelyx.Twyx.Terminal.Settings;
using Terminal.Gui.App;
using Terminal.Gui.Drawing;
using Terminal.Gui.Drivers;
using Terminal.Gui.Input;
using Xunit;
using static Paelyx.Twyx.Application.Navigation.NavigationCommand;
using Attribute = Terminal.Gui.Drawing.Attribute;
using GuiApplication = Terminal.Gui.App.Application;

namespace Paelyx.Twyx.Host.Tests.Terminal.Rendering;

[Collection(nameof(HeadlessTerminal))]
public sealed class DriveBarAndParentWindowTests : IDisposable
{
    private readonly IApplication _app;
    private readonly BlockingCollection<Action> _posted = new();
    private DriveListing _drives = new([new('C', @"C:\"), new('D', @"D:\"), new('E', @"E:\")]);
    private readonly Dictionary<string, DirectoryListing> _fs = new(StringComparer.OrdinalIgnoreCase);
    private readonly NavigationSession _session;
    private readonly MainWindow _window;
    private readonly MainWindow _reference;
    private IOutputBuffer Buffer => _app.Driver!.GetOutputBuffer();

    public DriveBarAndParentWindowTests()
    {
        _app = HeadlessTerminal.Create(() => GuiApplication.Create().Init("ansi"));
        _fs[@"C:\Work"] = new([new("src", true), new("readme.txt", false)]);
        _fs[@"D:\"] = new([new("d-file.txt", false)]);
        _fs[@"E:\"] = DirectoryListing.Failure(DirectoryReadError.AccessDenied);
        _session = new NavigationSession(
            @"C:\Work",
            (path, _) => _fs.TryGetValue(path, out var listing) ? listing : DirectoryListing.Failure(DirectoryReadError.ReadFailed),
            _ => _drives);
        _window = new MainWindow(_session, TerminalTheme.Default, TestSettings.Default) { App = _app };
        _reference = new MainWindow(_session, TerminalTheme.Default, TestSettings.Default) { App = _app };
    }

    [Theory]
    [InlineData(38, false)]
    [InlineData(16, true)]
    public async Task CopyDialog_PreservesVisiblePaneAndDriveEdgesWhileFocusChanges(int height, bool coversRightEdge)
    {
        Resize(120, height);
        await StartAndWaitForDrivesAsync();
        using var dialog = new DestinationDialog("Copy", "Copy", @"C:\Work\src", @"D:\",
            _ => PathProbeKind.Missing, _posted.Add, TestSettings.Default);

        _app.Invoke(() =>
        {
            _app.LayoutAndDraw(true);
            var initial = AppliedHighlights(Buffer.Contents!);
            initial.Should().HaveCount(3);
            var pane = initial.Single(p => !p.Drive);
            var drives = initial.Where(p => p.Drive).ToArray();
            _app.Invoke(() =>
            {
                dialog.InputField.HasFocus.Should().BeTrue();
                CheckHighlights(0);
                _app.Keyboard.RaiseKeyDownEvent(new Key(KeyCode.Tab));
                dialog.Buttons[0].HasFocus.Should().BeTrue();
                CheckHighlights(0);
                _app.Keyboard.RaiseKeyDownEvent(new Key(KeyCode.Tab));
                dialog.Buttons[1].HasFocus.Should().BeTrue();
                CheckHighlights(1);
                _app.RequestStop(dialog);
            });

            _app.Run(dialog);
            _app.LayoutAndDraw(true);
            AppliedHighlights(Buffer.Contents!).Should().Equal(initial);
            _app.RequestStop(_window);

            void CheckHighlights(int button)
            {
                _app.LayoutAndDraw(true);
                AppliedHighlights(Buffer.Contents!).Should().BeEquivalentTo(new[]
                {
                    pane with { RightCovered = coversRightEdge }, drives[0], drives[1],
                    CursorHighlight.Around(dialog.Buttons[button])!.Value
                });
            }
        });

        _app.Run(_window);
    }

    [Fact]
    public async Task DriveBar_TabMovesTheBrightDriveBetweenPanesOnTheSameVolume()
    {
        Resize(80, 12);
        await StartAndWaitForDrivesAsync();
        DrawAndCompare();
        var layout = PaneLayout.Create(_window.Viewport, showKeyHints: true);
        var cells = Buffer.Contents!;
        var theme = TerminalTheme.Default;
        foreach (var rightActive in new[] { true, false })
        {
            await _session.ExecuteAsync(SwitchPane);
            DrawAndCompare(
                new Rectangle(layout.Left.X + 1, 0, 4, 1),
                new Rectangle(layout.Right.X + 1, 0, 4, 1),
                new Rectangle(layout.Left.X, 3, layout.Left.Width, 1),
                new Rectangle(layout.Right.X, 3, layout.Right.Width, 1));
            AssertTextAndAttr(cells, 0, layout.Left.X + 1, "[C:]", rightActive ? theme.InactiveDrive : theme.ActiveDrive);
            AssertTextAndAttr(cells, 0, layout.Right.X + 1, "[C:]", rightActive ? theme.ActiveDrive : theme.InactiveDrive);
        }
    }

    [Theory]
    [InlineData(30, 10, true, true)]   // Selected drive at the transparent corner
    [InlineData(30, 14, false, true)]  // Parent row at the same corner
    [InlineData(30, 12, false, false)] // Parent row under the right shadow
    [InlineData(28, 14, false, false)] // Parent row under the border
    public async Task HelpDialog_MasksOnlyVisibleRightEdges(int width, int height, bool drive, bool visible)
    {
        Resize(width, height);
        await StartAndWaitForDrivesAsync();
        if (drive)
        {
            await _session.BeginDriveSelectionAsync(PaneSide.Right);
            Drain();
            _session.SelectDriveByPosition(3);
        }
        else
        {
            await _session.ExecuteAsync(SwitchPane);
            await _session.ExecuteAsync(Home);
        }

        using var output = HeadlessTerminal.Create(() => new PaneOutput(HighlightStyle.WezTerm));
        output.CollectHighlights = frame => frame.Collect(_app);
        var mask = $"\e[{(drive ? 1 : 3)};{width - 1}H\e]1337;";
        _app.Invoke(() =>
        {
            Draw().Should().Contain(mask);
            _app.Invoke(() =>
            {
                var text = Draw();
                if (visible)
                    text.Should().Contain(mask).And.NotContain("›");
                else
                    text.Should().NotContain(mask);
                _app.RequestStop();
            });
            KeybindingsHelpDialog.Show(_app, TestSettings.Default, new HashSet<FileCommand>());
            Draw().Should().Contain(mask);
            _app.RequestStop(_window);
        });
        _app.Run(_window);

        string Draw()
        {
            _app.LayoutAndDraw(true);
            output.Write(Buffer);
            return output.GetLastOutput();
        }
    }

    [Theory]
    [InlineData(250, "New file")]
    [InlineData(15, "File")]
    public async Task Hints_SeparateRemappedKeyFromLabelAtDifferentWidths(int width, string label)
    {
        var settings = TestSettings.ParseJson("""{"schemaVersion":1,"keybindings":{"newFile":"Ctrl+F9"}}""");
        settings.Warning.Should().BeNull();
        var theme = TerminalTheme.Default;
        using var window = new MainWindow(_session, theme, settings, new HashSet<FileCommand> { FileCommand.NewFile }) { App = _app };
        Resize(width, 12);
        window.Frame = _app.Driver!.Screen;
        window.Layout();
        await StartAndWaitForDrivesAsync(window);
        window.SetClipToScreen();
        window.Draw();
        var cells = Buffer.Contents!;
        AssertTextAndAttr(cells, 11, 1, "Ctrl+F9", theme.HintKey);
        AssertTextAndAttr(cells, 11, 9, label, theme.HintLabel);
    }

    [Fact]
    public async Task DriveBar_HighlightsCurrentAndSelectedDrivesAndPreservesSpaces()
    {
        Resize(80, 12);
        await StartAndWaitForDrivesAsync();
        DrawAndCompare();

        var theme = TerminalTheme.Default;
        var layout = PaneLayout.Create(new Rectangle(0, 0, 80, 12), showKeyHints: true);
        var cells = Buffer.Contents!;

        // Normal mode: only the focused pane has a bright current drive
        AssertTextAndAttr(cells, 0, layout.Left.X + 1, "[C:]", theme.ActiveDrive);
        AssertTextAndAttr(cells, 0, layout.Left.X + 5, "  D:   E: ", theme.Text);
        AssertTextAndAttr(cells, 0, layout.Right.X + 1, "[C:]", theme.InactiveDrive);

        // Enter drive selection on Right pane -> [C:] becomes highlighted ‹C:›; Left keeps [C:] and active file cursor disappears; hints switch to drive selector
        await _session.BeginDriveSelectionAsync(PaneSide.Right);
        Drain();
        DrawAndCompare(
            new Rectangle(layout.Left.X + 1, 0, 4, 1),
            layout.RightDriveBounds,
            new Rectangle(layout.Left.X, 3, layout.Left.Width, 1),
            new Rectangle(0, layout.HintsRowY, layout.ViewportWidth, 1));
        AssertTextAndAttr(cells, 0, layout.Right.X + 1, "‹C:›", theme.ActiveDrive);
        AssertTextAndAttr(cells, 0, layout.Left.X + 1, "[C:]", theme.InactiveDrive);
        cells[3, layout.Left.X].Attribute.Should().Be(theme.Text);

        // Move right -> [C:] loses highlight on Right, ‹D:› highlighted; ONLY Right drive bar is dirty!
        _session.MoveDriveSelection(1);
        DrawAndCompare(layout.RightDriveBounds);
        AssertTextAndAttr(cells, 0, layout.Right.X + 1, "[C:]", theme.Text);
        cells[0, layout.Right.X + 5].Attribute.Should().Be(theme.Text);
        AssertTextAndAttr(cells, 0, layout.Right.X + 6, "‹D:›", theme.ActiveDrive);
        AssertTextAndAttr(cells, 0, layout.Left.X + 1, "[C:]", theme.InactiveDrive);

        // Move back left -> single ‹C:›
        _session.MoveDriveSelection(-1);
        DrawAndCompare(layout.RightDriveBounds);
        AssertTextAndAttr(cells, 0, layout.Right.X + 1, "‹C:›", theme.ActiveDrive);

        // Esc restores [C:] highlight, Left file cursor, and pane hints
        _session.CancelDriveSelection();
        DrawAndCompare(
            layout.RightDriveBounds,
            new Rectangle(layout.Left.X + 1, 0, 4, 1),
            new Rectangle(layout.Left.X, 3, layout.Left.Width, 1),
            new Rectangle(0, layout.HintsRowY, layout.ViewportWidth, 1));
        AssertTextAndAttr(cells, 0, layout.Right.X + 1, "[C:]", theme.InactiveDrive);
        cells[3, layout.Left.X].Attribute.Should().Be(theme.Cursor);

        // Open D:\ successfully on Right -> Right highlights [D:] and has no [..] while Left keeps [C:] and [..]
        await _session.BeginDriveSelectionAsync(PaneSide.Right);
        Drain();
        _session.MoveDriveSelection(1);
        DrawAndCompare();
        await _session.ConfirmDriveSelectionAsync();
        Drain();
        DrawAndCompare();
        AssertTextAndAttr(cells, 0, layout.Left.X + 1, "[C:]", theme.InactiveDrive);
        ReadRowText(cells, 0, 0, 80).Should().NotContainAny("▊", "▎");
        AssertTextAndAttr(cells, 0, layout.Right.X + 1, " C: ", theme.Text);
        AssertTextAndAttr(cells, 0, layout.Right.X + 6, "[D:]", theme.ActiveDrive);
        ReadRowText(cells, 2, layout.Left.X + 1, 4).Should().Be("[..]");
        ReadRowText(cells, 2, layout.Right.X + 1, 10).Should().Be("d-file.txt");

        // Failing to open E:\ on Right keeps [D:] highlighted
        await _session.BeginDriveSelectionAsync(PaneSide.Right);
        Drain();
        await _session.ConfirmDriveLetterAsync('E');
        Drain();
        DrawAndCompare();
        AssertTextAndAttr(cells, 0, layout.Right.X + 6, "[D:]", theme.ActiveDrive);
    }

    [Fact]
    public async Task ScrollInSubfolder_LeavesUnchangedParentRowClean()
    {
        var entries = Enumerable.Range(0, 30).Select(i => new DirectoryEntry($"entry-{i:00}.txt", false)).ToArray();
        _fs[@"C:\Work"] = new([.. entries]);

        Resize(80, 12); // 8 content rows: y=2 is [..], y=3..9 are 7 entries
        await StartAndWaitForDrivesAsync();
        DrawAndCompare();

        // Scroll down past the bottom of the viewport
        for (var i = 0; i < 8; i++)
            await _session.ExecuteAsync(Down);

        var buffer = Buffer;
        var actual = buffer.Contents!;
        Array.Clear(buffer.DirtyLines);
        for (var y = 0; y < buffer.Rows; y++)
            for (var x = 0; x < buffer.Cols; x++)
                actual[y, x].IsDirty = false;

        _window.SetClipToScreen();
        _window.Draw();
        buffer.DirtyLines[2].Should().BeFalse("pinned [..] row should not be redrawn while scrolling");
    }

    [Fact]
    public async Task DriveBar_ShowsPlainLoadingEmptyAndClippedFailureMessages()
    {
        Resize(30, 10);
        _drives = DriveListing.Empty;
        await _session.StartAsync(_posted.Add, _window.NavigationChanged);
        await _session.BeginDriveSelectionAsync(PaneSide.Left);
        var cells = Buffer.Contents!;
        var theme = TerminalTheme.Default;
        // The drive listing is queued but has not reached the UI yet.
        AssertMessage("Loading…");
        Drain();
        AssertMessage("No drives");

        _drives = DriveListing.Failure;
        await _session.BeginDriveSelectionAsync(PaneSide.Left);
        Drain();
        AssertMessage("Could not l…");

        _session.CancelDriveSelection();
        AssertMessage("Could not l…");

        void AssertMessage(string message)
        {
            DrawAndCompare();
            AssertTextAndAttr(cells, 0, 1, $" {message}", theme.Text);
            ReadRowText(cells, 0, 14, 1).Should().Be(" ");
        }
    }

    [Fact]
    public async Task DriveBar_ScrolledSelectionKeepsTheDividerWhenTheOtherPaneFinishesOpeningADrive()
    {
        Resize(30, 10);
        _drives = new([.. Enumerable.Range('C', 10).Select(c => new DriveEntry((char)c, $"{(char)c}:\\"))]);
        await StartAndWaitForDrivesAsync();
        await _session.BeginDriveSelectionAsync(PaneSide.Right);
        Drain();
        await _session.ConfirmDriveLetterAsync('D');
        await _session.BeginDriveSelectionAsync(PaneSide.Left);
        for (var i = 0; i < 9; i++)
            _session.MoveDriveSelection(1);
        DrawAndCompare();
        var cells = Buffer.Contents!;
        var theme = TerminalTheme.Default;
        ReadRowText(cells, 0, 0, 1).Should().Be(" ");
        AssertTextAndAttr(cells, 0, 1, "J:   K:  ", theme.Text);
        AssertTextAndAttr(cells, 0, 10, "‹L:›", theme.ActiveDrive);
        ReadRowText(cells, 0, 14, 1).Should().Be(" ");
        AssertTextAndAttr(cells, 0, 15, "[C:]", theme.InactiveDrive);

        Drain();
        DrawAndCompare();
        ReadRowText(cells, 0, 14, 1).Should().Be(" ");
        AssertTextAndAttr(cells, 0, 20, "[D:]", theme.InactiveDrive);
    }

    [Fact]
    public async Task SingleContentRow_SwitchesBetweenParentRowAndEntryAndMatchesFullRedraw()
    {
        Resize(80, 5); // drive bar(0), border(1), 1 content row(2), border(3), hints(4)
        await StartAndWaitForDrivesAsync();
        DrawAndCompare();
        var layout = PaneLayout.Create(new Rectangle(0, 0, 80, 5), showKeyHints: true);
        ReadRowText(Buffer.Contents!, 2, layout.Left.X + 1, 4).Should().Be("src\\");

        await _session.ExecuteAsync(Up);
        DrawAndCompare();
        ReadRowText(Buffer.Contents!, 2, layout.Left.X + 1, 4).Should().Be("[..]");

        await _session.ExecuteAsync(Down);
        DrawAndCompare();
        ReadRowText(Buffer.Contents!, 2, layout.Left.X + 1, 4).Should().Be("src\\");
    }

    [Fact]
    public async Task DriveBar_SwitchSelectionSideOnTheFly_DirtiesBothBarsAndKeepsPanesClean()
    {
        Resize(80, 12);
        await StartAndWaitForDrivesAsync();
        DrawAndCompare();

        var theme = TerminalTheme.Default;
        var layout = PaneLayout.Create(new Rectangle(0, 0, 80, 12), showKeyHints: true);
        var cells = Buffer.Contents!;

        await _session.BeginDriveSelectionAsync(PaneSide.Left);
        Drain();
        DrawAndCompare(
            layout.LeftDriveBounds,
            new Rectangle(layout.Left.X, 3, layout.Left.Width, 1),
            new Rectangle(0, layout.HintsRowY, layout.ViewportWidth, 1));
        AssertTextAndAttr(cells, 0, layout.Left.X + 1, "‹C:›", theme.ActiveDrive);

        // Switch directly from Left drive bar to Right drive bar: only both drive bars become dirty
        await _session.BeginDriveSelectionAsync(PaneSide.Right);
        Drain();
        DrawAndCompare(layout.LeftDriveBounds, layout.RightDriveBounds);
        AssertTextAndAttr(cells, 0, layout.Left.X + 1, "[C:]", theme.InactiveDrive);
        AssertTextAndAttr(cells, 0, layout.Right.X + 1, "‹C:›", theme.ActiveDrive);
    }

    [Fact]
    public async Task DriveBar_HighlightsOnlyTheSelectedDriveAndLeavesTheHeaderInPlace()
    {
        Resize(80, 12);
        await StartAndWaitForDrivesAsync();
        DrawAndCompare();
        var cells = Buffer.Contents!;
        var theme = TerminalTheme.Default;
        var header = ReadRowText(cells, 1, 0, 80);

        await _session.BeginDriveSelectionAsync(PaneSide.Left);
        Drain();
        DrawAndCompare();
        AssertTextAndAttr(cells, 0, 1, " ", theme.Text);
        AssertTextAndAttr(cells, 0, 2, "‹C:›", theme.ActiveDrive);
        AssertTextAndAttr(cells, 0, 6, "  D:   E:  ", theme.Text);
        ReadRowText(cells, 1, 0, 80).Should().Be(header);

        _session.MoveDriveSelection(1);
        _session.MoveDriveSelection(1);
        DrawAndCompare();
        AssertTextAndAttr(cells, 0, 2, "[C:]  D:  ", theme.Text);
        AssertTextAndAttr(cells, 0, 12, "‹E:›", theme.ActiveDrive);
        AssertTextAndAttr(cells, 0, 16, " ", theme.Text);

        _drives = new([new('C', @"C:\")]);
        await _session.BeginDriveSelectionAsync(PaneSide.Left);
        Drain();
        DrawAndCompare();
        ReadRowText(cells, 0, 1, 38).Should().Be(" ‹C:›".PadRight(38));
        ReadRowText(cells, 1, 0, 80).Should().Be(header);
    }

    [Fact]
    public async Task DriveBar_NarrowSelectorsKeepTheSharedDividerClear()
    {
        Resize(6, 8);
        await StartAndWaitForDrivesAsync();
        DrawAndCompare();
        var cells = Buffer.Contents!;
        ReadRowText(cells, 0, 0, 6).Should().Be(" C C: ");

        await _session.BeginDriveSelectionAsync(PaneSide.Right);
        Drain();
        DrawAndCompare();
        ReadRowText(cells, 0, 0, 6).Should().Be(" C C: ");
        _session.MoveDriveSelection(1);
        DrawAndCompare();
        ReadRowText(cells, 0, 0, 6).Should().Be(" C D: ");
        AssertTextAndAttr(cells, 0, 3, "D:", TerminalTheme.Default.ActiveDrive);

        await _session.BeginDriveSelectionAsync(PaneSide.Left);
        Drain();
        DrawAndCompare();
        ReadRowText(cells, 0, 0, 6).Should().Be(" C C: ");
        AssertTextAndAttr(cells, 0, 1, "C", TerminalTheme.Default.ActiveDrive);
        AssertTextAndAttr(cells, 1, 0, "┌─┬──┐", TerminalTheme.Default.Frame);

        _session.CancelDriveSelection();
        DrawAndCompare();
        ReadRowText(cells, 0, 0, 6).Should().Be(" C C: ");
    }

    [Theory]
    [InlineData(1, "C")]
    [InlineData(2, "C:")]
    [InlineData(3, "C:›")]
    [InlineData(4, "‹C:›")]
    public async Task DriveBar_PreservesTheVisiblePartOfTheSelectedToken(int width, string expected)
    {
        Resize(2 * width + 3, 8);
        await StartAndWaitForDrivesAsync();
        await _session.BeginDriveSelectionAsync(PaneSide.Left);
        Drain();
        DrawAndCompare();

        AssertTextAndAttr(Buffer.Contents!, 0, 1, expected, TerminalTheme.Default.ActiveDrive);
        var highlights = AppliedHighlights(Buffer.Contents!, _window);
        if (width == 4)
            highlights.Should().Equal(new CursorHighlight(1, 4, 0, Drive: true), new CursorHighlight(6, 9, 0, Drive: true));
        else
            highlights.Should().BeEmpty();
    }

    [Fact]
    public async Task DriveBar_CancelRestoresHighlightOnParentRow()
    {
        Resize(80, 12);
        await StartAndWaitForDrivesAsync();
        await _session.ExecuteAsync(Home);
        DrawAndCompare();

        var theme = TerminalTheme.Default;
        var layout = PaneLayout.Create(new Rectangle(0, 0, 80, 12), showKeyHints: true);
        var cells = Buffer.Contents!;
        AssertTextAndAttr(cells, 2, layout.Left.X + 1, "[..]", theme.Cursor);

        await _session.BeginDriveSelectionAsync(PaneSide.Left);
        Drain();
        DrawAndCompare(
            layout.LeftDriveBounds,
            new Rectangle(layout.Left.X, 2, layout.Left.Width, 1),
            new Rectangle(0, layout.HintsRowY, layout.ViewportWidth, 1));
        AssertTextAndAttr(cells, 2, layout.Left.X + 1, "[..]", theme.Directory);

        _session.CancelDriveSelection();
        DrawAndCompare(
            layout.LeftDriveBounds,
            new Rectangle(layout.Left.X, 2, layout.Left.Width, 1),
            new Rectangle(0, layout.HintsRowY, layout.ViewportWidth, 1));
        AssertTextAndAttr(cells, 2, layout.Left.X + 1, "[..]", theme.Cursor);
    }

    [Fact]
    public async Task ResizeAcrossVisibilityThresholds_TogglesHintsAndDriveBarAndMatchesFullRedraw()
    {
        var commands = Enum.GetValues<FileCommand>().ToHashSet();
        using var window = new MainWindow(_session, TerminalTheme.Default, TestSettings.Default, commands) { App = _app };
        using var reference = new MainWindow(_session, TerminalTheme.Default, TestSettings.Default, commands) { App = _app };

        void ResizePair(int width, int height)
        {
            var driver = _app.Driver!;
            driver.SetScreenSize(width, height);
            foreach (var w in new[] { window, reference })
            {
                w.Frame = driver.Screen;
                w.Layout();
            }
        }

        void DrawPairAndCompare()
        {
            var buffer = Buffer;
            var actual = buffer.Contents!;
            window.SetClipToScreen();
            window.Draw();

            buffer.ClearContents();
            reference.SetNeedsDraw();
            reference.SetClipToScreen();
            reference.Draw();
            var expected = buffer.Contents!;
            buffer.Contents = actual;
            for (var y = 0; y < buffer.Rows; y++)
                for (var x = 0; x < buffer.Cols; x++)
                    (actual[y, x].Grapheme, actual[y, x].Attribute).Should().Be((expected[y, x].Grapheme, expected[y, x].Attribute), $"Cell ({x}, {y})");
        }

        ResizePair(80, 5);
        await StartAndWaitForDrivesAsync(window);
        DrawPairAndCompare();
        ReadRowText(Buffer.Contents!, 0, 2, 4).Should().Be("[C:]");
        Buffer.Contents![1, 0].Grapheme.Should().Be("┌");
        Buffer.Contents![3, 0].Grapheme.Should().Be("└");
        ReadRowText(Buffer.Contents!, 4, 0, 80).Trim().Should().NotBeEmpty();

        // Height 4: hints hidden, drive bar still shown
        ResizePair(80, 4);
        DrawPairAndCompare();
        ReadRowText(Buffer.Contents!, 0, 2, 4).Should().Be("[C:]");
        Buffer.Contents![1, 0].Grapheme.Should().Be("┌");
        Buffer.Contents![3, 0].Grapheme.Should().Be("└");

        // Height 3: both hints and drive bar hidden
        ResizePair(80, 3);
        DrawPairAndCompare();
        Buffer.Contents![0, 0].Grapheme.Should().Be("┌");
        Buffer.Contents![2, 0].Grapheme.Should().Be("└");

        // Height 5: both drive bar and hints restored
        ResizePair(80, 5);
        DrawPairAndCompare();
        ReadRowText(Buffer.Contents!, 0, 2, 4).Should().Be("[C:]");
        Buffer.Contents![1, 0].Grapheme.Should().Be("┌");
        Buffer.Contents![3, 0].Grapheme.Should().Be("└");
        ReadRowText(Buffer.Contents!, 4, 0, 80).Trim().Should().NotBeEmpty();
    }

    [Fact]
    public async Task ShowKeyHintsFalse_RendersDriveBarAndParentRowWithoutHintsRow()
    {
        var noHints = TestSettings.Default with { ShowKeyHints = false };
        var available = new HashSet<FileCommand> { FileCommand.GoToPath };
        using var window = new MainWindow(_session, TerminalTheme.Default, noHints, available) { App = _app };
        using var reference = new MainWindow(_session, TerminalTheme.Default, noHints) { App = _app };

        var driver = _app.Driver!;
        driver.SetScreenSize(80, 10);
        foreach (var w in new[] { window, reference })
        {
            w.Frame = driver.Screen;
            w.Layout();
        }

        await StartAndWaitForDrivesAsync(window);

        var buffer = Buffer;
        var actual = buffer.Contents!;
        window.SetClipToScreen();
        window.Draw();

        var layout = PaneLayout.Create(new Rectangle(0, 0, 80, 10), showKeyHints: false);
        layout.ShowDriveBar.Should().BeTrue();
        layout.ShowKeyHints.Should().BeFalse();
        ReadRowText(actual, 0, layout.Left.X + 1, 4).Should().Be("[C:]");
        actual[1, 0].Grapheme.Should().Be("┌");
        ReadRowText(actual, 2, layout.Left.X + 1, 4).Should().Be("[..]");
        ReadRowText(actual, 3, layout.Left.X + 1, 4).Should().Be("src\\");
        actual[9, 0].Grapheme.Should().Be("└");

        buffer.ClearContents();
        reference.SetNeedsDraw();
        reference.SetClipToScreen();
        reference.Draw();
        var expected = buffer.Contents!;
        buffer.Contents = actual;
        for (var y = 0; y < buffer.Rows; y++)
            for (var x = 0; x < buffer.Cols; x++)
                (actual[y, x].Grapheme, actual[y, x].Attribute).Should().Be((expected[y, x].Grapheme, expected[y, x].Attribute), $"Cell ({x}, {y})");
    }

    [Theory]
    [InlineData(5, "C", "C", "E")]
    [InlineData(7, "C:", "C:", "E:")]
    [InlineData(9, "C:]", "C:›", "E:›")]
    public async Task DriveBar_VeryNarrowPane_PreservesDriveLetter(
        int viewportWidth,
        string expectedNormal,
        string expectedSelectedC,
        string expectedSelectedE)
    {
        Resize(viewportWidth, 10);
        await StartAndWaitForDrivesAsync();
        DrawAndCompare();

        var layout = PaneLayout.Create(new Rectangle(0, 0, viewportWidth, 10), showKeyHints: true);
        ReadRowText(Buffer.Contents!, 0, layout.Left.X, layout.Left.Width).Should().Be(expectedNormal);

        await _session.BeginDriveSelectionAsync(PaneSide.Left);
        Drain();
        DrawAndCompare();
        ReadRowText(Buffer.Contents!, 0, layout.Left.X, layout.Left.Width).Should().Be(expectedSelectedC);

        _session.MoveDriveSelection(1);
        _session.MoveDriveSelection(1);
        DrawAndCompare();
        ReadRowText(Buffer.Contents!, 0, layout.Left.X, layout.Left.Width).Should().Be(expectedSelectedE);
    }

    [Fact]
    public async Task ResizeBelowDriveBarThreshold_CancelsActiveDriveSelectionAndRestoresPaneCursor()
    {
        Resize(80, 4);
        await StartAndWaitForDrivesAsync();
        DrawAndCompare();

        _window.IsDriveBarVisible.Should().BeTrue();
        await _session.BeginDriveSelectionAsync(PaneSide.Right);
        Drain();
        _session.DriveBar.IsSelecting.Should().BeTrue();
        DrawAndCompare();

        // Shrinking to height 3 hides the drive bar, cancels active selection, and restores the Left cursor
        Resize(80, 3);
        _window.IsDriveBarVisible.Should().BeFalse();
        _session.DriveBar.IsSelecting.Should().BeFalse();
        _session.Active.Should().BeSameAs(_session.Left);
        DrawAndCompare();

        var layout = PaneLayout.Create(new Rectangle(0, 0, 80, 3), showKeyHints: true);
        Buffer.Contents![1, layout.Left.X].Attribute.Should().Be(TerminalTheme.Default.Cursor);
    }

    [Fact]
    public async Task DriveBar_SelectByPositionInNarrowWindow_ScrollsFromStartOfFullListAndMatchesFullRedraw()
    {
        Resize(40, 10);
        // 11 drives: C..M (positions 1..9 are C..K)
        _drives = new([.. Enumerable.Range('C', 11).Select(c => new DriveEntry((char)c, $"{(char)c}:\\"))]);
        await StartAndWaitForDrivesAsync();
        DrawAndCompare();

        var layout = PaneLayout.Create(new Rectangle(0, 0, 40, 10), showKeyHints: true);
        var cells = Buffer.Contents!;
        var theme = TerminalTheme.Default;

        // Open selector on Left, move current pane right to D:\ to verify current vs selected rendering
        await _session.BeginDriveSelectionAsync(PaneSide.Right);
        Drain();
        await _session.ConfirmDriveLetterAsync('D');
        Drain();
        await _session.BeginDriveSelectionAsync(PaneSide.Right);
        Drain();
        DrawAndCompare();

        // Jump directly to position 9 (K:) -> scrolls right, current [D:] and selected ‹K:› stay accurate
        _session.SelectDriveByPosition(9);
        DrawAndCompare(layout.RightDriveBounds);
        ReadRowText(cells, 0, layout.Right.X, layout.Right.Width).Should().Contain("‹K:›");
        var kIndex = ReadRowText(cells, 0, layout.Right.X, layout.Right.Width).IndexOf("‹K:›", StringComparison.Ordinal);
        AssertTextAndAttr(cells, 0, layout.Right.X + kIndex, "‹K:›", theme.ActiveDrive);

        // Jump directly back to position 1 (C:) -> scrolls back to start of full list (not relative to visible slice)
        _session.SelectDriveByPosition(1);
        DrawAndCompare(layout.RightDriveBounds);
        ReadRowText(cells, 0, layout.Right.X, layout.Right.Width).Should().Contain("‹C:›").And.Contain("[D:]");
        var cIndex = ReadRowText(cells, 0, layout.Right.X, layout.Right.Width).IndexOf("‹C:›", StringComparison.Ordinal);
        var dIndex = ReadRowText(cells, 0, layout.Right.X, layout.Right.Width).IndexOf("[D:]", StringComparison.Ordinal);
        AssertTextAndAttr(cells, 0, layout.Right.X + cIndex, "‹C:›", theme.ActiveDrive);
        AssertTextAndAttr(cells, 0, layout.Right.X + dIndex, "[D:]", theme.Text);

        // Switch selector side directly to Left: only both drive bars become dirty
        await _session.BeginDriveSelectionAsync(PaneSide.Left);
        Drain();
        DrawAndCompare(layout.LeftDriveBounds, layout.RightDriveBounds);
        ReadRowText(cells, 0, layout.Left.X, layout.Left.Width).Should().Contain("‹C:›");
    }

    private void Resize(int width, int height)
    {
        var driver = _app.Driver!;
        driver.SetScreenSize(width, height);
        foreach (var w in new[] { _window, _reference })
        {
            w.Frame = driver.Screen;
            w.Layout();
        }
    }

    private async Task StartAndWaitForDrivesAsync(MainWindow? window = null)
    {
        await _session.StartAsync(_posted.Add, (window ?? _window).NavigationChanged);
        DrainUntil(() => _session.DriveBar.HasLoaded && _session.Left.LoadingPath is null);
    }

    private void Drain()
    {
        while (_posted.TryTake(out var action))
            action();
    }

    private void DrainUntil(Func<bool> condition)
    {
        var deadline = DateTime.UtcNow.AddSeconds(5);
        while (!condition())
        {
            var remaining = deadline - DateTime.UtcNow;
            remaining.Should().BeGreaterThan(TimeSpan.Zero, "expected background load callback to complete in time");
            if (_posted.TryTake(out var action, remaining))
                action();
        }

        Drain();
    }

    private CursorHighlight[] AppliedHighlights(Cell[,] cells, MainWindow? window = null)
    {
        var frame = new HighlightFrame();
        try
        {
            if (window is null)
                frame.Collect(_app);
            else
                window.CollectHighlights(frame);
            return frame.Apply(cells, HighlightStyle.WezTerm).ToArray();
        }
        finally
        {
            frame.Restore();
        }
    }

    private void DrawAndCompare(params Rectangle[] dirty)
    {
        var buffer = Buffer;
        var actual = buffer.Contents!;
        Array.Clear(buffer.DirtyLines);
        for (var y = 0; y < buffer.Rows; y++)
            for (var x = 0; x < buffer.Cols; x++)
                actual[y, x].IsDirty = false;

        _window.SetClipToScreen();
        _window.Draw();
        if (dirty.Length > 0)
        {
            for (var y = 0; y < buffer.Rows; y++)
            {
                buffer.DirtyLines[y].Should().Be(dirty.Any(r => y >= r.Top && y < r.Bottom), $"row {y}");
                for (var x = 0; x < buffer.Cols; x++)
                    actual[y, x].IsDirty.Should().Be(dirty.Any(r => r.Contains(x, y)), $"cell ({x}, {y})");
            }
        }

        var partial = AppliedHighlights(actual, _window);
        buffer.ClearContents();
        _reference.SetNeedsDraw();
        _reference.SetClipToScreen();
        _reference.Draw();
        var expected = buffer.Contents!;
        buffer.Contents = actual;
        partial.Should().Equal(AppliedHighlights(expected, _reference));
        for (var y = 0; y < buffer.Rows; y++)
            for (var x = 0; x < buffer.Cols; x++)
            {
                var a = actual[y, x];
                var b = expected[y, x];
                (a.Grapheme, a.Attribute).Should().Be((b.Grapheme, b.Attribute), $"Cell ({x}, {y})");
            }
    }

    private static string ReadRowText(Cell[,] cells, int row, int startX, int length) =>
        string.Concat(Enumerable.Range(startX, length).Select(x => cells[row, x].Grapheme));

    private static void AssertTextAndAttr(Cell[,] cells, int row, int startX, string expectedText, Attribute expectedAttr)
    {
        for (var i = 0; i < expectedText.Length; i++)
        {
            var cell = cells[row, startX + i];
            cell.Grapheme.Should().Be(expectedText[i].ToString(), $"cell ({startX + i}, {row}) text");
            cell.Attribute.Should().Be(expectedAttr, $"cell ({startX + i}, {row}) attr");
        }
    }

    public void Dispose()
    {
        _session.Dispose();
        _posted.Dispose();
        _reference.Dispose();
        _window.Dispose();
        _app.Dispose();
    }
}

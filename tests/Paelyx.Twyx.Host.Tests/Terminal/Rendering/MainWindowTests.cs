using System.Drawing;
using FluentAssertions;
using Paelyx.Twyx.Application.Navigation;
using Paelyx.Twyx.Host.Tests.Infrastructure;
using Paelyx.Twyx.Terminal;
using Paelyx.Twyx.Terminal.Rendering;
using Paelyx.Twyx.Terminal.Settings;
using Terminal.Gui.App;
using Terminal.Gui.Drawing;
using Terminal.Gui.Drivers;
using Xunit;
using static Paelyx.Twyx.Application.Navigation.NavigationCommand;
using Attribute = Terminal.Gui.Drawing.Attribute;
using GuiApplication = Terminal.Gui.App.Application;

namespace Paelyx.Twyx.Host.Tests.Terminal.Rendering;

[Collection(nameof(HeadlessTerminal))]
public class MainWindowTests : IDisposable
{
    private readonly IApplication _app;
    private readonly NavigationSession _session;
    private readonly MainWindow _window;
    private readonly MainWindow _reference;
    private readonly Queue<DirectoryListing> _reads = new();
    private readonly Queue<Action> _posted = new();
    private IOutputBuffer Buffer => _app.Driver!.GetOutputBuffer();

    public MainWindowTests()
    {
        _app = HeadlessTerminal.Create(() => GuiApplication.Create().Init("ansi"));
        _session = new NavigationSession(@"C:\files", (_, _) => _reads.Dequeue());
        _window = new MainWindow(_session, TerminalTheme.Default, TestSettings.Default) { App = _app };
        _reference = new MainWindow(_session, TerminalTheme.Default, TestSettings.Default) { App = _app };
    }

    [Fact]
    public async Task Draw_UnpairedSurrogateShowsEscapedNameAndHeaderWithoutChangingTheNavigationTarget()
    {
        const string name = "A\uD800B";
        await Prepare(new DirectoryListing([new(name, true), new("A\uFFFDB", true)]), 180, 14);
        string LeftRow(int row) => string.Concat(Enumerable.Range(0, 89).Select(x => Buffer.Contents![row, x].Grapheme));
        LeftRow(3).Should().Contain("A<U+D800>B");
        LeftRow(4).Should().Contain("A\uFFFDB");
        _session.Left.SelectedEntry!.Value.Entry.Name.Should().Be(name);

        _reads.Enqueue(new DirectoryListing([]));
        await Step(Open);
        CompleteRead();

        LeftRow(1).Should().Contain(@"C:\files\A<U+D800>B").And.NotContain(@"C:\files\A\uD800B");
        _session.Left.Path.Should().Be(@"C:\files\" + name);
    }

    [Fact]
    public async Task Draw_OnlyTouchesTheOldAndNewHighlightsBeforeFiltering()
    {
        await Prepare(Listing(90), 293, 69);

        await _session.ExecuteAsync(Up); // entry 0 -> [..] (y=2)
        CompareFrame(new Rectangle(1, 2, 145, 2));
        await Step(Down, new Rectangle(1, 2, 145, 2)); // [..] -> entry 0 (y=3)
        await Step(Down, new Rectangle(1, 3, 145, 2)); // entry 0 -> entry 1 (y=4)
        await Step(Up, new Rectangle(1, 3, 145, 2)); // entry 1 -> entry 0 (y=3)
        await Step(SwitchPane, new Rectangle(1, 3, 145, 1), new Rectangle(147, 3, 145, 1));
        await Step(End);
        await Step(SwitchPane, new Rectangle(1, 3, 145, 1), new Rectangle(147, 66, 145, 1));
        await Step(Down, new Rectangle(1, 3, 145, 2));
        await Step(Home, new Rectangle(1, 2, 145, 1), new Rectangle(1, 4, 145, 1));
    }

    [Theory]
    [InlineData(27)]
    [InlineData(28)]
    [InlineData(41)]
    [InlineData(42)]
    [InlineData(50)]
    [InlineData(51)]
    public async Task Draw_RoundsOnlyRowsWithRoomForBothEdges(int width)
    {
        var name = new string('a', 24) + "文";
        await Prepare(new DirectoryListing([new(name, false)]), 2 * width + 3, 4);
        CursorHighlight? expected = width < 28 ? null : new(1, width, 2);
        _window.Highlight.Should().Be(expected);
        await Step(Up);
        _window.Highlight.Should().Be(new CursorHighlight(1, width, 2));
        await Step(Down);
        _window.Highlight.Should().Be(expected);
    }

    [Fact]
    public async Task Draw_FooterProgressUpdateTouchesOnlyBottomBorderAndLeavesPanesClean()
    {
        await Prepare(Listing(20), 80, 24);

        _window.SetFooterText("Copy  archive.zip  [######----] 60%  Esc Cancel");
        _reference.SetFooterText("Copy  archive.zip  [######----] 60%  Esc Cancel");
        CompareFrame(new Rectangle(0, 22, 80, 1));

        _window.SetFooterText("Copy  archive.zip  [########--] 80%  Esc Cancel");
        _reference.SetFooterText("Copy  archive.zip  [########--] 80%  Esc Cancel");
        CompareFrame(new Rectangle(0, 22, 80, 1));

        _window.SetFooterText(null);
        _reference.SetFooterText(null);
        CompareFrame(new Rectangle(0, 22, 80, 1));
    }

    [Fact]
    public async Task Draw_HidesKeyHintsBelowHeightFourAndOnNarrowWindowsMatchesFullRedraw()
    {
        await Prepare(Listing(10), 80, 24);
        foreach (var (width, height) in new[] { (80, 4), (80, 3), (80, 2), (25, 4), (10, 4), (80, 24) })
        {
            Resize(width, height);
            CompareFrame();
        }
    }

    [Fact]
    public async Task Draw_WithShowKeyHintsDisabledReturnsExtraRowToListsAndKeepsFooter()
    {
        var noHints = TestSettings.Default with { ShowKeyHints = false };
        using var window = new MainWindow(_session, TerminalTheme.Default, noHints) { App = _app };
        using var reference = new MainWindow(_session, TerminalTheme.Default, noHints) { App = _app };

        var driver = _app.Driver!;
        driver.SetScreenSize(293, 69);
        foreach (var w in new[] { window, reference })
        {
            w.Frame = driver.Screen;
            w.Layout();
        }

        _reads.Enqueue(Listing(90));
        await _session.StartAsync(_posted.Enqueue, window.NavigationChanged);
        _posted.Dequeue()();
        window.SetClipToScreen();
        window.Draw();

        await _session.ExecuteAsync(End);
        _session.Left.Top.Should().Be(90 - 65); // 66 content rows: 1 for [..] + 65 visible entries
        window.SetFooterText("Moving…");
        reference.SetFooterText("Moving…");

        var buffer = Buffer;
        var actual = buffer.Contents!;
        Array.Clear(buffer.DirtyLines);
        for (var y = 0; y < buffer.Rows; y++)
            for (var x = 0; x < buffer.Cols; x++)
                actual[y, x].IsDirty = false;

        window.SetClipToScreen();
        window.Draw();
        buffer.DirtyLines[68].Should().BeTrue();
    }

    [Fact]
    public async Task Draw_ScrollsInBothDirectionsAndCombinesCommandsSinceLastFrame()
    {
        await Prepare(Listing(27), 33, 12);
        for (var i = 0; i < 12; i++)
            await Step(Down);
        for (var i = 0; i < 12; i++)
            await Step(Up);
        foreach (var command in new[] { PageDown, PageDown, End, Down, PageUp, Home, Up })
            await Step(command);

        await _session.ExecuteAsync(Down);
        await _session.ExecuteAsync(Down);
        await _session.ExecuteAsync(SwitchPane);
        await Step(PageDown);
        await Step(SwitchPane);
    }

    [Fact]
    public async Task Draw_ReplacesEqualLengthListsAndRestoresTitleWithoutMoving()
    {
        var original = new DirectoryListing(
        [
            new("folder-with-a-long-name-\U0001F469\u200D\U0001F4BB", true),
            new("file-\u0416\u6587e\u0301", false),
            new("A\uFF9E", false)
        ]);
        await Prepare(original);
        _reads.Enqueue(DirectoryListing.Failure(DirectoryReadError.AccessDenied));
        await Step(Open);
        CompleteRead();
        await Step(Up, new Rectangle(1, 1, 38, 1), new Rectangle(1, 2, 38, 2));

        _reads.Enqueue(new DirectoryListing([new("a", false), new("b", false), new("z", false)]));
        await Step(Down);
        await _session.ExecuteAsync(Open);
        CompleteRead();
        await Step(Down);
        _reads.Enqueue(original);
        await Step(Parent);
        CompleteRead();
        _reads.Enqueue(new DirectoryListing([]));
        await Step(Open);
        CompleteRead();
        await Step(SwitchPane);
    }

    [Fact]
    public async Task Draw_ReplacesContentEvenWhenPathCountAndSelectionMatch()
    {
        await Prepare(new DirectoryListing([new("folder", true), new("long name \u6587\u5B57", false)]));
        _reads.Enqueue(Listing(1));
        _reads.Enqueue(new DirectoryListing([new("folder", true), new("A\uFF9E", false)]));

        await _session.ExecuteAsync(Open);
        _posted.Dequeue()();
        await _session.ExecuteAsync(Parent);
        CompleteRead();
    }

    [Fact]
    public async Task Draw_DistantSelectionsOnOnePageLeaveIntermediateRowsClean()
    {
        await Prepare(Listing(8));
        var ends = new Rectangle[] { new(1, 3, 38, 1), new(1, 10, 38, 1) };
        await Step(End, ends);
        await Step(Home, new Rectangle(1, 2, 38, 1), new Rectangle(1, 10, 38, 1));
        await Step(Down, new Rectangle(1, 2, 38, 2));
        await Step(PageDown, ends);
        await Step(PageUp, new Rectangle(1, 2, 38, 1), new Rectangle(1, 10, 38, 1));
    }

    [Fact]
    public async Task Draw_CombinesBackgroundCompletionWithNavigationAndAlsoDrawsWithoutAKey()
    {
        await Prepare(Listing(15));
        _reads.Enqueue(Listing(4));
        await Step(Open);
        await Step(SwitchPane);
        await _session.ExecuteAsync(Down);
        CompleteRead();
        _reads.Enqueue(new DirectoryListing([]));
        await Step(Open);
        CompleteRead();
    }

    [Fact]
    public async Task Draw_RecoversFromInitialReadError()
    {
        await Prepare(DirectoryListing.Failure(DirectoryReadError.ReadFailed));
        _reads.Enqueue(Listing(3));
        await Step(Parent);
        CompleteRead();
    }

    [Fact]
    public async Task Draw_RebuildsAfterResizeBufferReplacementAndForcedRefresh()
    {
        await Prepare(Listing(70));
        await Step(End);
        foreach (var width in new[] { 79, 80, 33, 80, 7, 4, 2, 80 })
        {
            Resize(width, width == 33 ? 12 : 24);
            CompareFrame();
            await Step(Up);
        }

        _app.Driver!.ClearContents();
        await Step(Up);
        Buffer.Contents![0, 0].Grapheme = "?";
        _window.SetNeedsDraw();
        await Step(Up);
    }

    [Fact]
    public async Task Draw_TreeExpandCollapseAndBackgroundCompletionMatchFullRedraw()
    {
        var root = new DirectoryListing(
        [
            new("Folder1-文字", true),
            new("Folder2-👩‍💻", true),
            new("Folder3", true),
            new("Folder4", true)
        ]);
        await Prepare(root, width: 40, height: 12);

        // Expand Folder1 (loading -> loaded) without moving cursor
        _reads.Enqueue(
            new DirectoryListing(
            [
                new("Nested-文字", true),
                new("notes-e\u0301.txt", false)
            ]));
        await Step(Expand);
        CompleteRead();

        // Moving highlight inside expanded tree still touches only old & new rows!
        await Step(Down, new Rectangle(1, 3, 18, 2));
        await Step(Up, new Rectangle(1, 3, 18, 2));

        // Enter nested folder and expand deeper
        await Step(Expand, new Rectangle(1, 3, 18, 2));
        _reads.Enqueue(new DirectoryListing([new("deep-file-👩‍💻.txt", false)]));
        await Step(Expand);
        CompleteRead();

        // Background completion on inactive pane leaves active pane untouched
        await Step(SwitchPane);
        _reads.Enqueue(new DirectoryListing([new("right-child", false)]));
        await Step(Expand);
        await Step(SwitchPane);
        CompleteRead();

        // Collapse without moving cursor clears freed child rows cleanly
        await Step(BranchUp);
        await Step(Collapse);

        // Empty and error branches clear inline status tails on collapse/retry
        await Step(Down);
        _reads.Enqueue(new DirectoryListing([]));
        await Step(Expand);
        CompleteRead();
        await Step(Collapse);

        _reads.Enqueue(DirectoryListing.Failure(DirectoryReadError.AccessDenied));
        await Step(Expand);
        CompleteRead();
        _reads.Enqueue(new DirectoryListing([new("recovered.txt", false)]));
        await Step(Expand);
        CompleteRead();

        // Narrow window with deep indentation & wide glyphs keeps divider clean
        Resize(12, 10);
        CompareFrame();
        await Step(Down);
    }

    [Fact]
    public async Task Draw_CollapseThreeLevelDeepBranchAfterScrollingMatchesFullRedraw()
    {
        var root = new DirectoryListing(
        [
            new("0top0", true),
            new("0top1", true),
            new("A", true),
            new("S", true)
        ]);
        await Prepare(root, width: 60, height: 10); // 8 visible rows

        // Expand sibling S
        await Step(End);
        _reads.Enqueue(new DirectoryListing([new("s-child", false)]));
        await Step(Expand);
        CompleteRead();

        // Expand A -> B -> C (3 levels with enough items to scroll)
        await Step(Up); // A
        _reads.Enqueue(
            new DirectoryListing(
            [
                new("a0", true), new("a1", true), new("a2", true), new("B", true)
            ]));
        await Step(Expand);
        CompleteRead();

        for (var i = 0; i < 4; i++)
            await Step(Down); // B
        _reads.Enqueue(
            new DirectoryListing(
            [
                new("b0", true), new("b1", true), new("b2", true), new("C", true)
            ]));
        await Step(Expand);
        CompleteRead();

        for (var i = 0; i < 4; i++)
            await Step(Down); // C
        _reads.Enqueue(
            new DirectoryListing(
            [
                new("c0", false), new("c1", false), new("c2", false), new("D", false)
            ]));
        await Step(Expand);
        CompleteRead();

        await Step(Down);
        await Step(Down); // inside C, viewport scrolled

        // Return to A via Ctrl+↑ ×3, then collapse A in a single ←
        await Step(BranchUp); // C
        await Step(BranchUp); // B
        await Step(BranchUp); // A
        await Step(Collapse);

        _session.Left.SelectedEntry!.Value.Entry.Name.Should().Be("A");
        _session.Left.EntryCount.Should().Be(5); // 0top0, 0top1, A, ▾ S, s-child
    }

    [Theory]
    [InlineData(Open)]
    [InlineData(Parent)]
    public async Task Draw_FailedTransitionAfterShrinkingWindowKeepsCursorVisibleAndTabSafe(NavigationCommand transition)
    {
        await Prepare(Listing(10), width: 80, height: 12); // 8 content rows (1 [..] + 7 entries)
        await Step(End); // Cursor = 9, Top = 3

        _reads.Enqueue(DirectoryListing.Failure(DirectoryReadError.AccessDenied));
        await Step(transition);

        // Shrink window while directory read is in flight (1 content row)
        Resize(80, 5);
        CompareFrame();

        // Transition fails -> restores list with cursor clamped into the 1-row viewport
        CompleteRead();
        _session.Left.Cursor.Should().Be(9);
        _session.Left.Top.Should().Be(9);

        // Switching pane must draw cleanly without IndexOutOfRangeException
        await Step(SwitchPane);
        await Step(SwitchPane);
    }

    [Fact]
    public async Task Draw_RestoresRetryHintAfterMatchingOpenErrorClears()
    {
        await Prepare(Listing(2), width: 100);
        var denied = DirectoryListing.Failure(DirectoryReadError.AccessDenied);
        _reads.Enqueue(denied);
        await Step(Refresh);
        CompleteRead();
        _reads.Enqueue(denied);
        await Step(Open);
        CompleteRead();

        await Step(Down);

        _session.Left.OpenError.Should().BeNull();
        _session.Left.RefreshError.Should().Be(DirectoryReadError.AccessDenied);
    }

    [Fact]
    public async Task Draw_SortSwitchesColumnsAndNarrowingMatchFullRedrawAndKeepTwoRowHighlightMoves()
    {
        var created1 = new DateTimeOffset(2026, 12, 20, 10, 0, 0, TimeSpan.Zero);
        var created2 = new DateTimeOffset(2026, 12, 26, 15, 30, 0, TimeSpan.Zero);
        var listing = new DirectoryListing(
        [
            new("Docs", true, created1, null),
            new("notes.txt", false, created2, 740),
            new("archive.tar.gz", false, created1.AddDays(2), 1_500_000_000),
            new("README", false, created2.AddHours(-1), 2_400),
            new("отчёт-文字.json", false, created1.AddDays(1), 999_999)
        ]);
        await Prepare(listing, width: 120, height: 14);

        // Cursor movement with all 4 columns still touches ONLY old and new highlight rows
        await Step(Down, new Rectangle(1, 3, 58, 2));
        await Step(Up, new Rectangle(1, 3, 58, 2));

        // Sort changes update header & rows and match full redraw cleanly (including clearing old folder/file values)
        foreach (var sortCommand in new[] { SortBySize, SortBySize, SortByDate, SortByType, SortByName })
        {
            await _session.ExecuteAsync(sortCommand);
            CompareFrame(); // immediate header update before background sort completes
            while (_posted.Count > 0)
                _posted.Dequeue()();
            CompareFrame(); // sorted rows + restored selection match full redraw
            var layout = PaneLayout.Create(_window.Viewport, showKeyHints: true);
            foreach (var (pane, bounds) in new[] { (_session.Left, layout.Left), (_session.Right, layout.Right) })
            {
                var header = DirectoryPaneFormatter.Header(pane, bounds.Width);
                foreach (var segment in header.Columns)
                {
                    var sorted = segment.Text.Contains('↑') || segment.Text.Contains('↓');
                    AssertSpanAttribute(Buffer.Contents!, bounds.Y, bounds.X + segment.Offset, segment.Text.Length,
                        sorted ? TerminalTheme.Default.Accent : TerminalTheme.Default.Title);
                }
            }
        }

        // Resize across column visibility breakpoints and move cursor
        foreach (var width in new[] { 104, 88, 70, 56, 36, 120 })
        {
            Resize(width, 14);
            CompareFrame();
            await Step(Down);
        }
    }

    [Fact]
    public async Task Draw_AppliesCategoryColumnAndHiddenColorsInBothPanesAndUniformCursorStyle()
    {
        var created = new DateTimeOffset(2026, 12, 26, 12, 0, 0, TimeSpan.Zero);
        var listing = new DirectoryListing(
        [
            new("Docs", true, created, null),
            new(".github", true, created, null),
            new("build.zip", true, created, null),
            new("Program.cs", false, created, 1_200),
            new(".gitignore", false, created, 240),
            new("run.ps1", false, created, 512),
            new("build.zip", false, created, 4_096),
            new("logo.png", false, created, 8_192),
            new("README", false, created, 64),
            new("secret.cs", false, created, 300, IsHidden: true)
        ]);

        // Left pane width = 69, Right pane width = 68 (total 140 = 1 + 69 + 1 + 68 + 1); height 15 fits [..] + all 10 entries
        await Prepare(listing, width: 140, height: 15);
        var layout = PaneLayout.Create(new Rectangle(0, 0, 140, 15), showKeyHints: true);
        var leftCols = PaneColumnLayout.Create(layout.Left.Width);
        var rightCols = PaneColumnLayout.Create(layout.Right.Width);
        var theme = TerminalTheme.Default;
        var cells = Buffer.Contents!;

        // Active (left) pane entry row 0 (y=3 because y=0 drive bar, y=1 top border, y=2 [..]): uniform cursor across entire pane width
        for (var x = layout.Left.X; x < layout.Left.Right; x++)
            cells[3, x].Attribute.Should().Be(theme.Cursor, $"active cursor cell ({x}, 3)");

        // Inactive (right) pane entry row 0 (".github\\"): hidden directory color on name + '\', Date color on date, Text on padding/gaps
        cells[3, layout.Right.X].Attribute.Should().Be(theme.Text);
        AssertSpanAttribute(cells, row: 3, startX: layout.Right.X + rightCols.NameX, length: ".github\\".Length, theme.HiddenDirectory);
        AssertSpanAttribute(cells, row: 3, startX: layout.Right.X + rightCols.DateX, length: 10, theme.Date);

        // Verify unselected rows in both panes (sorted Name asc: .github\, build.zip\, Docs\, .gitignore, build.zip, logo.png, Program.cs, README, run.ps1, secret.cs)
        var expectedRows = new (string Name, Attribute NameAttr, string Type, bool HasSize)[]
        {
            (".github\\", theme.HiddenDirectory, "", false),
            ("build.zip\\", theme.Directory, "", false),
            ("Docs\\", theme.Directory, "", false),
            (".gitignore", theme.HiddenConfiguration, "", true),
            ("build.zip", theme.Archive, "zip", true),
            ("logo.png", theme.Media, "png", true),
            ("Program.cs", theme.Source, "cs", true),
            ("README", theme.DefaultName, "", true),
            ("run.ps1", theme.Executable, "ps1", true),
            ("secret.cs", theme.HiddenSource, "cs", true)
        };

        for (var i = 1; i < expectedRows.Length; i++)
        {
            var y = i + 3;
            var (name, nameAttr, type, hasSize) = expectedRows[i];
            foreach (var (paneBounds, cols) in new[] { (layout.Left, leftCols), (layout.Right, rightCols) })
            {
                AssertSpanAttribute(cells, y, paneBounds.X + cols.NameX, name.Length, nameAttr);
                if (type.Length > 0)
                    AssertSpanAttribute(cells, y, paneBounds.X + cols.TypeX, type.Length, theme.Type);
                AssertSpanAttribute(cells, y, paneBounds.X + cols.DateX, 10, theme.Date);
                if (hasSize)
                    cells[y, paneBounds.X + cols.SizeX + cols.SizeWidth - 1].Attribute.Should().Be(theme.Size);
            }
        }

        // Moving down touches only entry rows 0 and 1 (y=3,4) and restores all colors on row 0
        await Step(Down, new Rectangle(layout.Left.X, 3, layout.Left.Width, 2));
        AssertSpanAttribute(cells, row: 3, startX: layout.Left.X + leftCols.NameX, length: ".github\\".Length, theme.HiddenDirectory);
        AssertSpanAttribute(cells, row: 3, startX: layout.Left.X + leftCols.DateX, length: 10, theme.Date);
        for (var x = layout.Left.X; x < layout.Left.Right; x++)
            cells[4, x].Attribute.Should().Be(theme.Cursor, $"moved cursor cell ({x}, 4)");

        // Switching pane restores left row 1 colors and highlights right row 0 across full width
        await Step(
            SwitchPane,
            new Rectangle(layout.Left.X, 4, layout.Left.Width, 1),
            new Rectangle(layout.Right.X, 3, layout.Right.Width, 1));
        AssertSpanAttribute(cells, row: 4, startX: layout.Left.X + leftCols.NameX, length: "build.zip\\".Length, theme.Directory);
        AssertSpanAttribute(cells, row: 4, startX: layout.Left.X + leftCols.DateX, length: 10, theme.Date);
        for (var x = layout.Right.X; x < layout.Right.Right; x++)
            cells[3, x].Attribute.Should().Be(theme.Cursor, $"right cursor cell ({x}, 3)");
    }

    [Theory]
    [InlineData(50)]
    [InlineData(110)]
    public async Task Draw_ScrollingWideChildrenMatchesFullRedraw(int width)
    {
        await Prepare(new DirectoryListing([new("folder", true)]), width, height: 8);
        _reads.Enqueue(
            new DirectoryListing(
            [
                .. Enumerable.Range(1, 12).Select(i =>
                    new DirectoryEntry($"{i:00}-文字-👩‍💻-long-name.json", false))
            ]));
        await Step(Expand);
        CompleteRead();

        for (var i = 0; i < 12; i++)
            await Step(Down);
        _session.Left.Top.Should().BePositive();
        await Step(SwitchPane);
        await Step(SwitchPane);
        await Step(Home);
    }

    [Fact]
    public async Task Draw_BranchLabelWithDateWideNamesColumnHidingAndHiddenRefreshMatchFullRedraw()
    {
        var created = new DateTimeOffset(2026, 12, 26, 12, 0, 0, TimeSpan.Zero);
        var initial = new DirectoryListing(
        [
            new("Folder-文字-👩‍💻", true, created, null),
            new("отчёт-очень-длинное-имя-文字-👩‍💻.json", false, created, 2_048),
            new("secret.cs", false, created, 128, IsHidden: false)
        ]);

        // Width 110 -> left pane width 54 (NameWidth = 19, Type/Date/Size all visible)
        await Prepare(initial, width: 110, height: 12);
        var layout = PaneLayout.Create(new Rectangle(0, 0, 110, 12), showKeyHints: true);
        var cols = PaneColumnLayout.Create(layout.Left.Width);
        var theme = TerminalTheme.Default;
        var cells = Buffer.Contents!;

        // Expand wide-character folder so inline branch label extends past NameWidth while Date remains visible
        _reads.Enqueue(new DirectoryListing([]));
        await Step(Expand);
        CompleteRead(); // "▾ Folder-文字-👩‍💻\  Directory is empty" + Date

        // Move cursor to row 1 so row 0 renders unselected with marker + wide name + branch label + Date
        await Step(Down, new Rectangle(layout.Left.X, 3, layout.Left.Width, 2));

        var y0 = 3;
        var nameStartX = layout.Left.X + cols.NameX;
        // "▾ " (2 cols) uses theme.Text
        AssertSpanAttribute(cells, y0, nameStartX, 2, theme.Text);
        // Folder name + '\' is clipped/measured in columns and uses theme.Directory, followed by "  " + label in theme.Text
        var cachedUtcMinute = long.MinValue;
        var cachedDate = "";
        var parts = DirectoryPaneFormatter.FormatRowParts(_session.Left.EntryAt(0), cols, TimeZoneInfo.Local,
            ref cachedUtcMinute, ref cachedDate);
        var prefixCols = TerminalText.MeasureColumns(parts.Prefix);
        var dirNameCols = TerminalText.MeasureColumns(parts.Name);
        var tailCols = TerminalText.MeasureColumns(parts.Label);
        tailCols.Should().BeGreaterThan(0);
        AssertSpanAttribute(cells, y0, nameStartX + prefixCols, dirNameCols, theme.Directory);
        AssertSpanAttribute(cells, y0, nameStartX + prefixCols + dirNameCols, tailCols, theme.Text);
        AssertSpanAttribute(cells, y0, layout.Left.X + cols.DateX, 10, theme.Date);

        // Collapse and resize across Type/Date/Size hiding breakpoints including narrow pane without metadata
        await Step(Up);
        await Step(Collapse);
        foreach (var width in new[] { 92, 70, 50, 36, 110 })
        {
            Resize(width, 12);
            CompareFrame();
            var currentCells = Buffer.Contents!;
            var currentLayout = PaneLayout.Create(new Rectangle(0, 0, width, 12), showKeyHints: true);
            var currentCols = PaneColumnLayout.Create(currentLayout.Left.Width);
            // Entry row 1 (y=4) is "secret.cs" (entry row 2, y=5 is wide json); entry row 0 (y=3) is selected
            currentCells[4, currentLayout.Left.X + currentCols.NameX].Attribute.Should().Be(theme.Source);
            currentCells[5, currentLayout.Left.X + currentCols.NameX].Attribute.Should().Be(theme.Configuration);
        }

        cells = Buffer.Contents!;

        // Refresh changing ONLY IsHidden on secret.cs updates its color without changing name/date/size
        var hiddenRefresh = new DirectoryListing(
        [
            new("Folder-文字-👩‍💻", true, created, null),
            new("отчёт-очень-длинное-имя-文字-👩‍💻.json", false, created, 2_048),
            new("secret.cs", false, created, 128, IsHidden: true)
        ]);
        _reads.Enqueue(hiddenRefresh);
        await Step(Refresh);
        CompleteRead();
        AssertSpanAttribute(cells, row: 4, startX: layout.Left.X + cols.NameX, length: "secret.cs".Length, theme.HiddenSource);
        AssertSpanAttribute(cells, row: 4, startX: layout.Left.X + cols.TypeX, length: 2, theme.Type);

        // Refresh flipping IsHidden back to false restores normal Source color
        _reads.Enqueue(initial);
        await Step(Refresh);
        CompleteRead();
        AssertSpanAttribute(cells, row: 4, startX: layout.Left.X + cols.NameX, length: "secret.cs".Length, theme.Source);
    }

    [Fact]
    public async Task Draw_UsesOverriddenPaletteColorForFoldersAndDimmedHiddenFolders()
    {
        var customTheme = TerminalTheme.FromPalette(ColorPalette.Default with { Directory = new(0x80, 0xC8, 0xFF) });
        using var customWindow = new MainWindow(_session, customTheme, TestSettings.Default) { App = _app };
        using var customReference = new MainWindow(_session, customTheme, TestSettings.Default) { App = _app };

        var driver = _app.Driver!;
        driver.SetScreenSize(120, 10);
        foreach (var w in new[] { customWindow, customReference })
        {
            w.Frame = driver.Screen;
            w.Layout();
        }

        _reads.Enqueue(
            new DirectoryListing(
            [
                new(".github", true),
                new("src", true),
                new("Program.cs", false)
            ]));
        await _session.StartAsync(_posted.Enqueue, customWindow.NavigationChanged);
        _posted.Dequeue()();

        customWindow.SetClipToScreen();
        customWindow.Draw();
        var cells = Buffer.Contents!;
        var layout = PaneLayout.Create(driver.Screen, showKeyHints: true);
        var rightCols = PaneColumnLayout.Create(layout.Right.Width);

        AssertSpanAttribute(
            cells,
            row: 3,
            startX: layout.Right.X + rightCols.NameX,
            length: ".github\\".Length,
            customTheme.HiddenDirectory);
        AssertSpanAttribute(cells, row: 4, startX: layout.Right.X + rightCols.NameX, length: "src\\".Length, customTheme.Directory);
        AssertSpanAttribute(cells, row: 5, startX: layout.Right.X + rightCols.NameX, length: "Program.cs".Length, customTheme.Source);
    }

    [Fact]
    public async Task Draw_MarkingTouchesOnlyAffectedRowsAndHeaderAndMatchesFullRedrawAcrossScrollAndResize()
    {
        var created = new DateTimeOffset(2026, 12, 26, 12, 0, 0, TimeSpan.Zero);
        var root = new DirectoryListing(
        [
            new("Sub", true, created, null),
            new("alpha.txt", false, created, 100),
            new("beta.txt", false, created, 200),
            new("gamma.txt", false, created, 300),
            new("delta.txt", false, created, 400),
            new("epsilon.txt", false, created, 500)
        ]);
        await Prepare(root, width: 140, height: 10);
        var layout = PaneLayout.Create(new Rectangle(0, 0, 140, 10), showKeyHints: true);

        // Space toggles row 0 (y=3) -> touches ONLY header (y=1) and row 0 (y=3)!
        await Step(ToggleMark,
            new Rectangle(layout.Left.X, 1, layout.Left.Width, 1),
            new Rectangle(layout.Left.X, 3, layout.Left.Width, 1));
        Buffer.Contents![3, layout.Left.X].Grapheme.Should().Be("*");

        // Shift+Down on row 0 unmarks row 0 and moves cursor to row 1 -> touches ONLY header (y=1) and rows 0..1 (y=3..4)
        await Step(ToggleMarkAndAdvance,
            new Rectangle(layout.Left.X, 1, layout.Left.Width, 1),
            new Rectangle(layout.Left.X, 3, layout.Left.Width, 2));
        Buffer.Contents![3, layout.Left.X].Grapheme.Should().NotBe("*");

        // Shift+Down marks alpha.txt and moves to beta.txt; check * remains visible when highlight leaves alpha.txt
        await Step(ToggleMarkAndAdvance,
            new Rectangle(layout.Left.X, 1, layout.Left.Width, 1),
            new Rectangle(layout.Left.X, 4, layout.Left.Width, 2));
        Buffer.Contents![4, layout.Left.X].Grapheme.Should().Be("*");
        Buffer.Contents![4, layout.Left.X].Attribute.Should().Be(TerminalTheme.Default.Accent);

        // Shift+Up marks beta.txt (row 2, y=5) and moves cursor back up to alpha.txt (row 1, y=4) -> touches ONLY header and rows 1..2
        await Step(ToggleMarkAndRetreat,
            new Rectangle(layout.Left.X, 1, layout.Left.Width, 1),
            new Rectangle(layout.Left.X, 4, layout.Left.Width, 2));
        Buffer.Contents![5, layout.Left.X].Grapheme.Should().Be("*");
        Buffer.Contents![5, layout.Left.X].Attribute.Should().Be(TerminalTheme.Default.Accent);

        // Shift+Up unmarks alpha.txt (row 1, y=4) and moves to Sub (row 0, y=3) -> touches ONLY header and rows 0..1
        await Step(ToggleMarkAndRetreat,
            new Rectangle(layout.Left.X, 1, layout.Left.Width, 1),
            new Rectangle(layout.Left.X, 3, layout.Left.Width, 2));
        Buffer.Contents![4, layout.Left.X].Grapheme.Should().NotBe("*");

        // Scroll down and back up with Shift+Down / Shift+Up and verify partial redraw matches full redraw
        await Step(End);
        await Step(ToggleMarkAndAdvance); // bottom edge
        await Step(ToggleMarkAndRetreat);
        await Step(ToggleMarkAndRetreat);
        await Step(ToggleMarkAndRetreat);
        await Step(ToggleMarkAndRetreat);
        await Step(ToggleMarkAndRetreat); // scrolls back up to top
        await Step(ToggleMarkAndRetreat); // top edge

        // MarkAll and ClearMarks match full redraw cleanly
        await Step(MarkAll);
        await Step(End); // scroll with marked rows
        await Step(Home);
        await Step(ClearMarks);
        Buffer.Contents![4, layout.Left.X].Grapheme.Should().NotBe("*");

        // Expand Sub, mark child, collapse Sub -> header displays hidden count across wide and narrow widths
        await Step(Down); // Sub
        _reads.Enqueue(new DirectoryListing([new("nested.txt", false, created, 10)]));
        await Step(Expand);
        CompleteRead();
        await Step(Down); // nested.txt
        await Step(ToggleMark);
        await Step(Up); // Sub
        await Step(ToggleMark);
        await Step(Collapse);

        foreach (var width in new[] { 90, 60, 40, 28, 20, 140 })
        {
            Resize(width, 10);
            CompareFrame();
        }
    }

    private static void AssertSpanAttribute(Cell[,] cells, int row, int startX, int length, Attribute expected)
    {
        for (var i = 0; i < length; i++)
            cells[row, startX + i].Attribute.Should().Be(expected, $"cell ({startX + i}, {row})");
    }

    private static DirectoryListing Listing(int count) =>
        new(
        [
            .. Enumerable.Range(0, count).Select(i =>
                new DirectoryEntry($"file-{i}-\u6587A\uFF9E\U0001F469\u200D\U0001F4BBe\u0301", true))
        ]);

    private async Task Prepare(DirectoryListing listing, int width = 80, int height = 24)
    {
        Resize(width, height);
        CompareFrame();
        _reads.Enqueue(listing);
        await _session.StartAsync(_posted.Enqueue, _window.NavigationChanged);
        CompleteRead();
    }

    [Fact]
    public async Task Draw_CollapseAllMatchesFullRedrawAndUpdatesHiddenMarkHeaderAndEmptyBranch()
    {
        var fs = new Dictionary<string, DirectoryListing>(StringComparer.OrdinalIgnoreCase)
        {
            [@"C:\files"] = new([new("docs", true), new("empty", true), new("src", true), new("README.md", false)]),
            [@"C:\files\docs"] = new([new("guide.md", false)]),
            [@"C:\files\empty"] = new([]),
            [@"C:\files\src"] = new([new("App", true)]),
            [@"C:\files\src\App"] = new([new("Program.cs", false)])
        };
        using var session = new NavigationSession(@"C:\files", (path, _) => fs[path]);
        using var window = new MainWindow(session, TerminalTheme.Default, TestSettings.Default) { App = _app };
        using var reference = new MainWindow(session, TerminalTheme.Default, TestSettings.Default) { App = _app };
        var posted = new Queue<Action>();

        var driver = _app.Driver!;
        driver.SetScreenSize(80, 14);
        foreach (var w in new[] { window, reference })
        {
            w.Frame = driver.Screen;
            w.Layout();
        }

        await session.StartAsync(posted.Enqueue, window.NavigationChanged);
        posted.Dequeue()();
        window.SetClipToScreen();
        window.Draw();

        // Expand empty folder first, verify CollapseAll redraw matches full redraw even when count/cursor/top stay identical
        await session.ExecuteAsync(Down); // empty
        await session.ExecuteAsync(Expand);
        posted.Dequeue()();
        ComparePair(window, reference);

        await session.ExecuteAsync(CollapseAll);
        ComparePair(window, reference);
        session.Left.EntryAt(1).BranchState.Should().Be(BranchState.Collapsed);

        // Expand docs, src, src\App, mark Program.cs and README.md, then CollapseAll
        await session.ExecuteAsync(Up); // docs
        await session.ExecuteAsync(Expand);
        posted.Dequeue()();
        await session.ExecuteAsync(Down); // guide.md
        await session.ExecuteAsync(Down); // empty
        await session.ExecuteAsync(Down); // src
        await session.ExecuteAsync(Expand);
        posted.Dequeue()();
        await session.ExecuteAsync(Down); // App
        await session.ExecuteAsync(Expand);
        posted.Dequeue()();
        await session.ExecuteAsync(Down); // Program.cs
        await session.ExecuteAsync(ToggleMark);
        await session.ExecuteAsync(Down); // README.md
        await session.ExecuteAsync(ToggleMark);
        await session.ExecuteAsync(Up); // Program.cs
        ComparePair(window, reference);

        await session.ExecuteAsync(CollapseAll);
        ComparePair(window, reference);
        session.Left.SelectedEntry!.Value.Entry.Name.Should().Be("src");
        session.Left.MarkCount.Should().Be(2);
        session.Left.HiddenMarkCount.Should().Be(1);
    }

    [Fact]
    public async Task Draw_OpenInOppositePaneFileHighlightMatchesFullRedrawAndClearsOnTabOrReplacement()
    {
        var fs = new Dictionary<string, DirectoryListing>(StringComparer.OrdinalIgnoreCase)
        {
            [@"C:\work"] = new([new("src", true), new("tests", true)]),
            [@"C:\work\src"] = new([new("alpha.cs", false), new("Program.cs", false)]),
            [@"C:\work\tests"] = new([new("other.cs", false), new("Program.cs", false)])
        };
        var theme = TerminalTheme.Default;
        using var session = new NavigationSession(@"C:\work", (path, _) => fs[path]);
        using var window = new MainWindow(session, theme, TestSettings.Default) { App = _app };
        using var reference = new MainWindow(session, theme, TestSettings.Default) { App = _app };
        var posted = new Queue<Action>();

        var driver = _app.Driver!;
        driver.SetScreenSize(80, 12);
        foreach (var w in new[] { window, reference })
        {
            w.Frame = driver.Screen;
            w.Layout();
        }

        await session.StartAsync(posted.Enqueue, window.NavigationChanged);
        posted.Dequeue()();
        window.SetClipToScreen();
        window.Draw();

        // Expand src and tests in left pane, reveal src\Program.cs in inactive right pane.
        await session.ExecuteAsync(Expand); // src
        posted.Dequeue()();
        await session.ExecuteAsync(Down); // alpha.cs
        await session.ExecuteAsync(Down); // Program.cs
        await session.ExecuteAsync(OpenInRightPane);
        posted.Dequeue()();
        ComparePair(window, reference);

        var layout = PaneLayout.Create(new Rectangle(0, 0, 80, 12), showKeyHints: true);
        var cells = Buffer.Contents!;
        // Sole rounded cursor highlight belongs to left pane.
        window.Highlight.Should().NotBeNull();
        window.Highlight!.Value.Left.Should().Be(layout.Left.Left);
        window.Highlight!.Value.Right.Should().Be(layout.Left.Right - 1);

        // Inactive right pane highlights only the Program.cs name cell on row index 1 (below [..]).
        var rightProgramRow = layout.Right.Y + 1 + 1 + 1;
        var rightNameX = layout.Right.X + 1;
        AssertSpanAttribute(cells, rightProgramRow, rightNameX, "Program.cs".Length, theme.InactiveFileHighlight);
        cells[rightProgramRow, layout.Right.X].Attribute.Should().NotBe(theme.InactiveFileHighlight);

        // Mark Program.cs after switching to right, switch back to left, reveal it again -> '*' stays Accent, name is InactiveFileHighlight.
        await session.ExecuteAsync(SwitchPane);
        ComparePair(window, reference);
        window.Highlight!.Value.Left.Should().Be(layout.Right.Left);
        session.Right.HighlightWhenInactive.Should().BeFalse();

        await session.ExecuteAsync(ToggleMark);
        await session.ExecuteAsync(SwitchPane); // back to left
        ComparePair(window, reference);
        // After visiting right and returning to left, no lingering dimmed highlight remains.
        AssertSpanAttribute(cells, rightProgramRow, rightNameX, "Program.cs".Length, theme.GetEntryAttribute(new DirectoryEntry("Program.cs", false)));

        await session.ExecuteAsync(OpenInRightPane); // reveal src\Program.cs again while marked
        posted.Dequeue()();
        ComparePair(window, reference);
        cells[rightProgramRow, layout.Right.X].Grapheme.Should().Be("*");
        cells[rightProgramRow, layout.Right.X].Attribute.Should().Be(theme.Accent);
        AssertSpanAttribute(cells, rightProgramRow, rightNameX, "Program.cs".Length, theme.InactiveFileHighlight);

        // Reveal src\alpha.cs -> old Program.cs row loses muted background with no leftovers.
        await session.ExecuteAsync(Up); // src\alpha.cs
        await session.ExecuteAsync(OpenInRightPane);
        posted.Dequeue()();
        ComparePair(window, reference);
        var rightAlphaRow = layout.Right.Y + 1 + 1;
        AssertSpanAttribute(cells, rightAlphaRow, rightNameX, "alpha.cs".Length, theme.InactiveFileHighlight);
        AssertSpanAttribute(cells, rightProgramRow, rightNameX, "Program.cs".Length, theme.GetEntryAttribute(new DirectoryEntry("Program.cs", false)));

        // Open folder src in right -> clears inactive highlight completely.
        await session.ExecuteAsync(Up); // src folder
        await session.ExecuteAsync(OpenInRightPane);
        posted.Dequeue()();
        ComparePair(window, reference);
        AssertSpanAttribute(cells, rightAlphaRow, rightNameX, "alpha.cs".Length, theme.GetEntryAttribute(new DirectoryEntry("alpha.cs", false)));
    }

    private void ComparePair(MainWindow actualWindow, MainWindow referenceWindow)
    {
        var buffer = Buffer;
        var actual = buffer.Contents!;
        actualWindow.SetClipToScreen();
        actualWindow.Draw();

        buffer.ClearContents();
        referenceWindow.SetNeedsDraw();
        referenceWindow.SetClipToScreen();
        referenceWindow.Draw();
        var expected = buffer.Contents!;
        buffer.Contents = actual;
        for (var y = 0; y < buffer.Rows; y++)
            for (var x = 0; x < buffer.Cols; x++)
                (actual[y, x].Grapheme, actual[y, x].Attribute).Should().Be((expected[y, x].Grapheme, expected[y, x].Attribute), $"Cell ({x}, {y})");
    }

    private void Resize(int width, int height)
    {
        var driver = _app.Driver!;
        driver.SetScreenSize(width, height);
        foreach (var window in new[] { _window, _reference })
        {
            window.Frame = driver.Screen;
            window.Layout();
        }
    }

    private void CompleteRead()
    {
        _posted.Dequeue()();
        _window.NeedsDraw.Should().BeTrue();
        CompareFrame();
    }

    private async Task Step(NavigationCommand command, params Rectangle[] dirty)
    {
        await _session.ExecuteAsync(command);
        CompareFrame(dirty);
    }

    [Fact]
    public async Task Draw_FilterBarContextDimmingZeroMatchesAndIndependentPanesMatchFullRedraw()
    {
        var fs = new Dictionary<string, DirectoryListing>(StringComparer.OrdinalIgnoreCase)
        {
            [@"C:\files"] = new([
                new("src", true),
                new("Report.md", false),
                new("other.txt", false)
            ]),
            [@"C:\files\src"] = new([
                new("Report.cs", false),
                new("MyReport.cs", false)
            ])
        };

        using var session = new NavigationSession(@"C:\files", (path, _) => fs[path]);
        var noHints = TestSettings.Default with { ShowKeyHints = false };
        using var window = new MainWindow(session, TerminalTheme.Default, noHints) { App = _app };
        using var reference = new MainWindow(session, TerminalTheme.Default, noHints) { App = _app };

        var driver = _app.Driver!;
        driver.SetScreenSize(80, 12);
        foreach (var w in new[] { window, reference })
        {
            w.Frame = driver.Screen;
            w.Layout();
        }

        await session.StartAsync(_posted.Enqueue, window.NavigationChanged);
        while (_posted.Count > 0)
            _posted.Dequeue()();

        // Expand src and mark it BEFORE filtering so hidden mark count stays visible!
        await session.ExecuteAsync(Expand);
        while (_posted.Count > 0)
            _posted.Dequeue()();
        await session.ExecuteAsync(ToggleMark);

        void VerifyParity()
        {
            var buffer = Buffer;
            var actual = buffer.Contents!;
            window.SetClipToScreen();
            window.Draw();

            buffer.ClearContents();
            reference.SetNeedsDraw();
            reference.SetClipToScreen();
            reference.Draw();
            window.Highlight.Should().Be(reference.Highlight);
            var expected = buffer.Contents!;
            buffer.Contents = actual;

            for (var y = 0; y < buffer.Rows; y++)
                for (var x = 0; x < buffer.Cols; x++)
                    (actual[y, x].Grapheme, actual[y, x].Attribute)
                        .Should().Be((expected[y, x].Grapheme, expected[y, x].Attribute), $"Cell ({x}, {y})");
        }

        VerifyParity();

        // Type "rep" -> left pane shows Filter: rep · 2, dimmed src context, Report.cs, Report.md, and M1 H1 / marked badge
        session.AppendFilterText("rep");
        VerifyParity();
        window.Highlight.Should().Be(new CursorHighlight(1, 38, 4));

        var leftText = string.Join("\n", Enumerable.Range(0, Buffer.Rows)
            .Select(y => string.Concat(Enumerable.Range(0, 40).Select(x => Buffer.Contents![y, x].Grapheme))));
        leftText.Should().Contain("Filter: rep · 2");
        leftText.Should().Contain("M1 H1");

        // Context row "src\" (y=3: x=1 is '*', x=2..3 is '▾ ', x=4 is 's') uses dimmed ContextDirectory attribute
        Buffer.Contents![3, 2].Attribute.Should().Be(TerminalTheme.Default.ContextText);
        Buffer.Contents![3, 4].Attribute.Should().Be(TerminalTheme.Default.ContextDirectory);

        // Edit query to zero matches without cursor moving from match (cursor becomes null)
        session.AppendFilterText("zzz");
        VerifyParity();
        window.Highlight.Should().BeNull();
        var zeroText = string.Join("\n", Enumerable.Range(0, Buffer.Rows)
            .Select(y => string.Concat(Enumerable.Range(0, 40).Select(x => Buffer.Contents![y, x].Grapheme))));
        zeroText.Should().Contain("Filter: repzzz · 0").And.Contain("No matches");

        // Switch pane and set a different filter on the right pane
        await session.ExecuteAsync(SwitchPane);
        session.AppendFilterText("oth");
        VerifyParity();

        // Narrow window clips long query keeping the end
        session.AppendFilterText("er_long_filter_query_tail");
        driver.SetScreenSize(44, 12);
        foreach (var w in new[] { window, reference })
        {
            w.Frame = driver.Screen;
            w.Layout();
        }
        VerifyParity();
        var narrowRight = string.Concat(Enumerable.Range(22, 22).Select(x => Buffer.Contents![2, x].Grapheme));
        narrowRight.Should().Contain("tail");

        // Clear right filter and verify parity
        session.ClearFilter();
        VerifyParity();
    }

    [Fact]
    public async Task Draw_SwitchesKeyHintsBetweenPaneAndFilterAcrossTypingTabAndEsc()
    {
        var fs = new Dictionary<string, DirectoryListing>(StringComparer.OrdinalIgnoreCase)
        {
            [@"C:\files"] = new([new("report.txt", false), new("other.txt", false)])
        };
        using var session = new NavigationSession(@"C:\files", (path, _) => fs[path]);
        using var window = new MainWindow(session, TerminalTheme.Default, TestSettings.Default) { App = _app };
        var driver = _app.Driver!;
        driver.SetScreenSize(360, 12);
        window.Frame = driver.Screen;
        window.Layout();

        await session.StartAsync(_posted.Enqueue, window.NavigationChanged);
        while (_posted.Count > 0)
            _posted.Dequeue()();

        string HintsRow()
        {
            window.SetClipToScreen();
            window.Draw();
            return string.Concat(Enumerable.Range(0, 360).Select(x => Buffer.Contents![11, x].Grapheme));
        }

        HintsRow().Should().Contain("Space Mark").And.NotContain("Clear filter");

        session.AppendFilterText("rep");
        HintsRow().Should().Contain("Esc Clear filter").And.Contain("Backspace Delete char").And.NotContain("Space Mark");

        await session.ExecuteAsync(SwitchPane);
        HintsRow().Should().Contain("Space Mark").And.NotContain("Clear filter");

        await session.ExecuteAsync(SwitchPane);
        HintsRow().Should().Contain("Esc Clear filter").And.NotContain("Space Mark");

        session.ClearFilter();
        HintsRow().Should().Contain("Space Mark").And.NotContain("Clear filter");
    }

    [Fact]
    public async Task Draw_HeightFiveShowsSelectedFilteredEntryAndQueryInHeaderAndExpandsSelected()
    {
        var fs = new Dictionary<string, DirectoryListing>(StringComparer.OrdinalIgnoreCase)
        {
            [@"C:\files"] = new([new("rep1", true), new("rep2", true)]),
            [@"C:\files\rep1"] = new([new("one.txt", false)]),
            [@"C:\files\rep2"] = new([new("two.txt", false)])
        };
        using var session = new NavigationSession(@"C:\files", (path, _) => fs[path]);
        using var window = new MainWindow(session, TerminalTheme.Default, TestSettings.Default) { App = _app };
        using var reference = new MainWindow(session, TerminalTheme.Default, TestSettings.Default) { App = _app };

        var driver = _app.Driver!;
        driver.SetScreenSize(80, 5);
        foreach (var w in new[] { window, reference })
        {
            w.Frame = driver.Screen;
            w.Layout();
        }

        await session.StartAsync(_posted.Enqueue, window.NavigationChanged);
        while (_posted.Count > 0)
            _posted.Dequeue()();

        string RowText(int y, int width = 38)
        {
            var contents = Buffer.Contents!;
            return string.Concat(Enumerable.Range(1, width).Select(x => contents[y, x].Grapheme));
        }

        void DrawAndVerifyParity()
        {
            var buffer = Buffer;
            var actual = buffer.Contents!;
            window.SetClipToScreen();
            window.Draw();

            buffer.ClearContents();
            reference.SetNeedsDraw();
            reference.SetClipToScreen();
            reference.Draw();
            window.Highlight.Should().Be(reference.Highlight);
            var expected = buffer.Contents!;
            buffer.Contents = actual;

            for (var y = 0; y < buffer.Rows; y++)
                for (var x = 0; x < buffer.Cols; x++)
                    (actual[y, x].Grapheme, actual[y, x].Attribute)
                        .Should().Be((expected[y, x].Grapheme, expected[y, x].Attribute), $"Cell ({x}, {y})");
        }

        // Height 5 with hints: drive bar y=0, top border/header y=1, sole entry row y=2, bottom border y=3, hints y=4
        session.AppendFilterText("r");
        DrawAndVerifyParity();
        RowText(1).Should().Contain("Filter: r · 2");
        RowText(2).Should().Contain("rep1").And.NotContain("Filter:");

        await session.ExecuteAsync(Down);
        DrawAndVerifyParity();
        RowText(1).Should().Contain("Filter: r · 2");
        RowText(2).Should().Contain("rep2");

        await session.ExecuteAsync(Expand);
        while (_posted.Count > 0)
            _posted.Dequeue()();
        DrawAndVerifyParity();
        session.Left.IsFilterActive.Should().BeFalse();
        session.Left.SelectedEntry!.Value.FullPath.Should().Be(@"C:\files\rep2");
        session.Left.SelectedEntry!.Value.BranchState.Should().Be(BranchState.Expanded);
        RowText(2).Should().Contain("rep2");
    }

    [Fact]
    public async Task Draw_RefreshErrorRetryHintUsesEachPanesActiveInputContext()
    {
        var bindings = TestSettings.WithKeybindings("""{ "filterClear": "Ctrl+R" }""", out _);
        var settings = TestSettings.Default with { KeyBindings = bindings };
        var failRefresh = false;
        using var session = new NavigationSession(
            @"C:\files",
            (_, _) => failRefresh
                ? DirectoryListing.Failure(DirectoryReadError.AccessDenied)
                : new DirectoryListing([new("alpha", true), new("beta.txt", false)]));
        using var window = new MainWindow(session, TerminalTheme.Default, settings) { App = _app };

        var driver = _app.Driver!;
        driver.SetScreenSize(100, 10);
        window.Frame = driver.Screen;
        window.Layout();

        await session.StartAsync(_posted.Enqueue, window.NavigationChanged);
        while (_posted.Count > 0)
            _posted.Dequeue()();

        failRefresh = true;
        await session.ExecuteAsync(Refresh);
        while (_posted.Count > 0)
            _posted.Dequeue()();
        await session.ExecuteAsync(SwitchPane);
        await session.ExecuteAsync(Refresh);
        while (_posted.Count > 0)
            _posted.Dequeue()();

        // Filter only the right pane: Pane keeps Ctrl+R retry, Filter has no Refresh key
        session.AppendFilterText("a");
        window.SetClipToScreen();
        window.Draw();

        string HeaderText(Rectangle bounds)
        {
            var contents = Buffer.Contents!;
            return string.Concat(Enumerable.Range(bounds.X, bounds.Width).Select(x => contents[bounds.Y, x].Grapheme));
        }

        var layout = PaneLayout.Create(new Rectangle(0, 0, 100, 10), showKeyHints: true);
        HeaderText(layout.Left).Should().Contain("Ctrl+R retry");
        HeaderText(layout.Right).Should().Contain("Access denied").And.NotContain("retry");

        // Switch to left pane, filter it -> retry hint disappears; clear -> retry hint returns
        await session.ExecuteAsync(SwitchPane);
        session.AppendFilterText("a").Should().BeTrue();
        window.SetClipToScreen();
        window.Draw();
        HeaderText(layout.Left).Should().Contain("Access denied").And.NotContain("retry");

        session.ClearFilter().Should().BeTrue();
        window.SetClipToScreen();
        window.Draw();
        HeaderText(layout.Left).Should().Contain("Ctrl+R retry");

        // Re-filter and exit via Right (Expand on folder alpha) -> retry hint returns
        session.AppendFilterText("a").Should().BeTrue();
        window.SetClipToScreen();
        window.Draw();
        HeaderText(layout.Left).Should().Contain("Access denied").And.NotContain("retry");

        await session.ExecuteAsync(Expand);
        while (_posted.Count > 0)
            _posted.Dequeue()();
        window.SetClipToScreen();
        window.Draw();
        session.Left.IsFilterActive.Should().BeFalse();
        HeaderText(layout.Left).Should().Contain("Ctrl+R retry");
    }

    [Fact]
    public async Task Draw_HeightFiveWithRefreshErrorStillShowsFilterQueryAndUpdatesOnTyping()
    {
        await Prepare(new([new("rep1", true), new("rep2", true)]), 80, 5);
        _reads.Enqueue(DirectoryListing.Failure(DirectoryReadError.AccessDenied));
        await Step(Refresh);
        CompleteRead();

        string RowText(int y, int width = 38) =>
            string.Concat(Enumerable.Range(1, width).Select(x => Buffer.Contents![y, x].Grapheme));

        _session.AppendFilterText("r");
        CompareFrame();
        RowText(1).Should().Contain("Access denied").And.Contain("Filter: r · 2");
        RowText(2).Should().Contain("rep1");

        _session.AppendFilterText("e");
        CompareFrame();
        RowText(1).Should().Contain("Access denied").And.Contain("Filter: re · 2");

        _session.AppendFilterText("xyz");
        CompareFrame();
        foreach (var paneWidth in new[] { 34, 30 })
        {
            Resize(2 * paneWidth + 3, 5);
            CompareFrame();
            RowText(1, paneWidth).Should().Contain("Access denied").And.Contain("rexyz · 0").And.NotContain("No matches");
            RowText(2, paneWidth).Should().Contain("No matches");
        }
    }

    [Theory]
    [InlineData(12, 2, 3)]
    [InlineData(5, 1, 2)]
    public async Task Draw_PendingOpenWithFilterShowsLoadingWithoutFalseZeroOrNoMatches(int height, int filterRow, int statusRow)
    {
        var gate = new ManualResetEventSlim(false);
        var started = new ManualResetEventSlim(false);
        var folderPath = @"C:\files\folder";
        using var session = new NavigationSession(
            @"C:\files",
            (path, _) =>
            {
                if (path.Equals(folderPath, StringComparison.OrdinalIgnoreCase))
                {
                    started.Set();
                    gate.Wait(TimeSpan.FromSeconds(5)).Should().BeTrue();
                    return new DirectoryListing([new("inside.txt", false)]);
                }

                return new DirectoryListing([new("folder", true), new("file.txt", false)]);
            });
        using var window = new MainWindow(session, TerminalTheme.Default, TestSettings.Default) { App = _app };
        var driver = _app.Driver!;
        driver.SetScreenSize(80, height);
        window.Frame = driver.Screen;
        window.Layout();

        await session.StartAsync(_posted.Enqueue, window.NavigationChanged);
        while (_posted.Count > 0)
            _posted.Dequeue()();

        session.AppendFilterText("fol");
        var openTask = session.ExecuteAsync(Open);
        started.Wait(TimeSpan.FromSeconds(5)).Should().BeTrue();

        window.SetClipToScreen();
        window.Draw();

        string RowText(int y) =>
            string.Concat(Enumerable.Range(1, 38).Select(x => Buffer.Contents![y, x].Grapheme));

        var filterText = RowText(filterRow);
        filterText.Should().Contain("Filter: fol").And.NotContain("No matches").And.NotContain("· 0");
        RowText(statusRow).Should().Contain("Loading");

        gate.Set();
        await openTask;
        while (_posted.Count > 0)
            _posted.Dequeue()();
    }

    [Fact]
    public async Task Draw_PinnedTabsShareDriveBarRowPreserveVerticalHeightAndUsePartialUpdates()
    {
        await Prepare(Listing(25), width: 80, height: 12);

        string Row(int y) =>
            string.Concat(Enumerable.Range(0, 80).Select(x => Buffer.Contents![y, x].Grapheme));

        // Top border stays at y=1 across both sides (8 content rows each).
        Row(1)[0].Should().Be('┌');
        Row(1)[39].Should().Be('┬');
        Row(1)[79].Should().Be('┐');

        // First pin on Left: shares row 0 with drive bar (│ separator), keeps pane height untouched,
        // and updates ONLY Left's top bar row (y=0) via partial redraw!
        await _session.ExecuteAsync(End); // cursor = 24, Top = 25 - 7 = 18
        CompareFrame();
        await _session.ExecuteAsync(PinTab);
        _session.Left.Top.Should().Be(18);
        CompareFrame(new Rectangle(1, 0, 38, 1));

        Row(0)[..39].Should().Contain("│ [files]");
        Row(1)[0].Should().Be('┌');
        Row(1)[39].Should().Be('┬');
        Row(1)[79].Should().Be('┐');

        // Second pin on Left with same path & identical versions.
        _reads.Enqueue(Listing(25));
        await _session.ExecuteAsync(PinTab);
        CompleteRead();
        Row(0)[..39].Should().Contain("│ files [files]");

        // Cursor movement with tabs open still touches ONLY the old and new highlight rows (row 0 untouched!).
        await Step(Down, new Rectangle(1, 3, 38, 2)); // entry 0 (y=3) -> entry 1 (y=4)

        // Switching back to tab 0 touches ONLY Left's tab area on row 0 and Left pane (rows 1..9), leaving Right clean!
        await _session.ExecuteAsync(PreviousTab);
        CompareFrame(new Rectangle(14, 0, 25, 1), new Rectangle(1, 1, 38, 9));

        // Pin on Right too -> Right's row 0 shows its own tab while Left keeps its tabs.
        await _session.ExecuteAsync(SwitchPane);
        await _session.ExecuteAsync(PinTab);
        CompareFrame();
        Row(0)[40..].Should().Contain("│ [files]");
        Row(1)[39].Should().Be('┬');

        // Height 5 (1 list row + drive bar + hints) STILL displays tabs inline on row 0!
        Resize(80, 5);
        CompareFrame();
        Row(0)[40..].Should().Contain("[files]");

        // Height 3 hides top bar (drives + tabs) while keeping tab state, then restores on resize!
        Resize(80, 3);
        CompareFrame();
        _session.RightTabs.HasTabs.Should().BeTrue();
        Resize(80, 12);
        CompareFrame();
        Row(0)[40..].Should().Contain("[files]");

        // Closing last Right tab updates ONLY Right's row 0 via partial redraw!
        await _session.ExecuteAsync(CloseTab);
        CompareFrame(new Rectangle(40, 0, 39, 1));
        Row(0)[40..].Should().NotContain("[files]");
    }

    [Fact]
    public async Task Draw_TabBarHandlesLongUnicodeLabelsNarrowWidthsAndClearsRemnants()
    {
        var longFolder = "ОченьДлиннаяПапка-文字-👩‍💻-1234567890";
        var shortFolder = "ok";
        var fs = new Dictionary<string, DirectoryListing>(StringComparer.OrdinalIgnoreCase)
        {
            [@"C:\root"] = new([new(longFolder, true), new(shortFolder, true)]),
            [$@"C:\root\{longFolder}"] = new([new("a.txt", false)]),
            [$@"C:\root\{shortFolder}"] = new([new("b.txt", false)])
        };
        using var session = new NavigationSession(@"C:\root", (path, _) => fs[path]);
        using var window = new MainWindow(session, TerminalTheme.Default, TestSettings.Default) { App = _app };
        using var reference = new MainWindow(session, TerminalTheme.Default, TestSettings.Default) { App = _app };

        var driver = _app.Driver!;
        driver.SetScreenSize(40, 10);
        foreach (var w in new[] { window, reference })
        {
            w.Frame = driver.Screen;
            w.Layout();
        }

        await session.StartAsync(_posted.Enqueue, window.NavigationChanged);
        while (_posted.Count > 0) _posted.Dequeue()();

        void VerifyParity()
        {
            var buffer = Buffer;
            window.SetClipToScreen();
            window.Draw();
            var actual = buffer.Contents!;

            buffer.ClearContents();
            reference.SetNeedsDraw();
            reference.SetClipToScreen();
            reference.Draw();
            window.Highlight.Should().Be(reference.Highlight);
            var expected = buffer.Contents!;
            buffer.Contents = actual;

            for (var y = 0; y < buffer.Rows; y++)
                for (var x = 0; x < buffer.Cols; x++)
                    (actual[y, x].Grapheme, actual[y, x].Attribute).Should().Be((expected[y, x].Grapheme, expected[y, x].Attribute), $"Cell ({x}, {y})");
        }

        // Open longFolder and pin it, then pin shortFolder as tab 2, then close longFolder -> remnants cleared!
        await session.ExecuteAsync(Open); // longFolder (first alphabetically? let's select by name)
        while (_posted.Count > 0) _posted.Dequeue()();
        await session.ExecuteAsync(PinTab);
        VerifyParity();

        await session.ExecuteAsync(Parent);
        while (_posted.Count > 0) _posted.Dequeue()();
        await session.ExecuteAsync(End); // select other folder
        await session.ExecuteAsync(Open);
        while (_posted.Count > 0) _posted.Dequeue()();
        await session.ExecuteAsync(PinTab);
        while (_posted.Count > 0) _posted.Dequeue()();
        VerifyParity();

        // Narrow window further and cycle tabs.
        driver.SetScreenSize(18, 10);
        foreach (var w in new[] { window, reference })
        {
            w.Frame = driver.Screen;
            w.Layout();
        }
        VerifyParity();

        await session.ExecuteAsync(PreviousTab);
        VerifyParity();

        await session.ExecuteAsync(CloseTab);
        VerifyParity();
    }

    private void CompareFrame(params Rectangle[] dirty)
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
                buffer.DirtyLines[y].Should().Be(dirty.Any(r => y >= r.Top && y < r.Bottom));
                for (var x = 0; x < buffer.Cols; x++)
                    actual[y, x].IsDirty.Should().Be(dirty.Any(r => r.Contains(x, y)), $"Cell ({x}, {y})");
            }
        }

        // Draw the same state from scratch without disturbing the incremental window's array.
        buffer.ClearContents();
        _reference.SetNeedsDraw();
        _reference.SetClipToScreen();
        _reference.Draw();
        _window.Highlight.Should().Be(_reference.Highlight);
        var expected = buffer.Contents!;
        buffer.Contents = actual;
        actual.GetLength(0).Should().Be(expected.GetLength(0));
        actual.GetLength(1).Should().Be(expected.GetLength(1));
        for (var y = 0; y < buffer.Rows; y++)
            for (var x = 0; x < buffer.Cols; x++)
            {
                var a = actual[y, x];
                var b = expected[y, x];
                (a.Grapheme, a.Attribute).Should().Be((b.Grapheme, b.Attribute), $"Cell ({x}, {y})");
            }
    }

    public void Dispose()
    {
        _session.Dispose();
        _reference.Dispose();
        _window.Dispose();
        _app.Dispose();
    }
}

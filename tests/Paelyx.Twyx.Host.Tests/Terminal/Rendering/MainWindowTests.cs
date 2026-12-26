using System.Drawing;
using FluentAssertions;
using Paelyx.Twyx.Application.Navigation;
using Paelyx.Twyx.Host.Tests.Infrastructure;
using Paelyx.Twyx.Terminal;
using Paelyx.Twyx.Terminal.Rendering;
using Paelyx.Twyx.Terminal.Settings;
using Terminal.Gui.App;
using Terminal.Gui.Drivers;
using Xunit;
using GuiApplication = Terminal.Gui.App.Application;
using static Paelyx.Twyx.Application.Navigation.NavigationCommand;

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
        _window = new MainWindow(_session, TerminalTheme.Default) { App = _app };
        _reference = new MainWindow(_session, TerminalTheme.Default) { App = _app };
    }

    [Fact]
    public async Task Draw_OnlyTouchesTheOldAndNewHighlightsBeforeFiltering()
    {
        await Prepare(Listing(90), 293, 69);

        await _session.ExecuteAsync(Up);
        _window.NeedsDraw.Should().BeFalse();
        CompareFrame();
        await Step(Down, new Rectangle(1, 1, 145, 2));
        await Step(Up, new Rectangle(1, 1, 145, 2));
        await Step(SwitchPane, new Rectangle(1, 1, 145, 1), new Rectangle(147, 1, 145, 1));
        await Step(End);
        await Step(SwitchPane, new Rectangle(1, 1, 145, 1), new Rectangle(147, 66, 145, 1));
        await Step(Down, new Rectangle(1, 1, 145, 2));
        await Step(Home, new Rectangle(1, 1, 145, 2));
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
        var noHints = TerminalSettings.Default with { ShowKeyHints = false };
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
        _session.Left.Top.Should().Be(90 - 67);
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
        var original = new DirectoryListing([
            new("folder-with-a-long-name-\U0001F469\u200D\U0001F4BB", true),
            new("file-\u0416\u6587e\u0301", false),
            new("A\uFF9E", false)
        ]);
        await Prepare(original);
        _reads.Enqueue(DirectoryListing.Failure(DirectoryReadError.AccessDenied));
        await Step(Open);
        CompleteRead();
        await Step(Up, new Rectangle(1, 0, 38, 1));

        _reads.Enqueue(new DirectoryListing([new("a", false), new("b", false), new("z", false)]));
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
        var ends = new Rectangle[] { new(1, 1, 38, 1), new(1, 8, 38, 1) };
        await Step(End, ends);
        await Step(Home, ends);
        await Step(PageDown, ends);
        await Step(PageUp, ends);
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
        var root = new DirectoryListing([
            new("Folder1-文字", true),
            new("Folder2-👩‍💻", true),
            new("Folder3", true),
            new("Folder4", true)
        ]);
        await Prepare(root, width: 40, height: 12);

        // Expand Folder1 (loading -> loaded) without moving cursor
        _reads.Enqueue(new DirectoryListing([
            new("Nested-文字", true),
            new("notes-e\u0301.txt", false)
        ]));
        await Step(Expand);
        CompleteRead();

        // Moving highlight inside expanded tree still touches only old & new rows!
        await Step(Down, new Rectangle(1, 1, 18, 2));
        await Step(Up, new Rectangle(1, 1, 18, 2));

        // Enter nested folder and expand deeper
        await Step(Expand, new Rectangle(1, 1, 18, 2));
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
        var root = new DirectoryListing([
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
        _reads.Enqueue(new DirectoryListing([
            new("a0", true), new("a1", true), new("a2", true), new("B", true)
        ]));
        await Step(Expand);
        CompleteRead();

        for (var i = 0; i < 4; i++)
            await Step(Down); // B
        _reads.Enqueue(new DirectoryListing([
            new("b0", true), new("b1", true), new("b2", true), new("C", true)
        ]));
        await Step(Expand);
        CompleteRead();

        for (var i = 0; i < 4; i++)
            await Step(Down); // C
        _reads.Enqueue(new DirectoryListing([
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
        await Prepare(Listing(10), width: 80, height: 12); // 10 content rows
        await Step(End); // Cursor = 9, Top = 0

        _reads.Enqueue(DirectoryListing.Failure(DirectoryReadError.AccessDenied));
        await Step(transition);

        // Shrink window while directory read is in flight (2 content rows with key hints)
        Resize(80, 5);
        CompareFrame();

        // Transition fails -> restores list with cursor clamped into the 2-row viewport
        CompleteRead();
        _session.Left.Cursor.Should().Be(9);
        _session.Left.Top.Should().Be(8);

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
        var listing = new DirectoryListing([
            new("Docs", true, created1, null),
            new("notes.txt", false, created2, 740),
            new("archive.tar.gz", false, created1.AddDays(2), 1_500_000_000),
            new("README", false, created2.AddHours(-1), 2_400),
            new("отчёт-文字.json", false, created1.AddDays(1), 999_999)
        ]);
        await Prepare(listing, width: 120, height: 14);

        // Cursor movement with all 4 columns still touches ONLY old and new highlight rows
        await Step(Down, new Rectangle(1, 1, 58, 2));
        await Step(Up, new Rectangle(1, 1, 58, 2));

        // Sort changes update header & rows and match full redraw cleanly (including clearing old folder/file values)
        foreach (var sortCommand in new[] { SortBySize, SortBySize, SortByDate, SortByType, SortByName })
        {
            await _session.ExecuteAsync(sortCommand);
            CompareFrame(); // immediate header update before background sort completes
            while (_posted.Count > 0)
                _posted.Dequeue()();
            CompareFrame(); // sorted rows + restored selection match full redraw
        }

        // Resize across column visibility breakpoints and move cursor
        foreach (var width in new[] { 104, 88, 70, 56, 36, 120 })
        {
            Resize(width, 14);
            CompareFrame();
            await Step(Down);
        }
    }

    private static DirectoryListing Listing(int count) =>
        new([.. Enumerable.Range(0, count).Select(i =>
            new DirectoryEntry($"file-{i}-\u6587A\uFF9E\U0001F469\u200D\U0001F4BBe\u0301", true))]);

    private async Task Prepare(DirectoryListing listing, int width = 80, int height = 24)
    {
        Resize(width, height);
        CompareFrame();
        _reads.Enqueue(listing);
        await _session.StartAsync(_posted.Enqueue, _window.NavigationChanged);
        CompleteRead();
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
                    actual[y, x].IsDirty.Should().Be(dirty.Any(r => r.Contains(x, y)));
            }
        }

        // Draw the same state from scratch without disturbing the incremental window's array.
        buffer.ClearContents();
        _reference.SetNeedsDraw();
        _reference.SetClipToScreen();
        _reference.Draw();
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

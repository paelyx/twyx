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
using Attribute = Terminal.Gui.Drawing.Attribute;
using GuiApplication = Terminal.Gui.App.Application;
using static Paelyx.Twyx.Application.Navigation.NavigationCommand;

namespace Paelyx.Twyx.Host.Tests.Terminal.Rendering;

[Collection(nameof(HeadlessTerminal))]
public sealed class DriveBarAndParentWindowTests : IDisposable
{
    private readonly IApplication _app;
    private readonly Queue<Action> _posted = new();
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
        _window = new MainWindow(_session, TerminalTheme.Default) { App = _app };
        _reference = new MainWindow(_session, TerminalTheme.Default) { App = _app };
    }

    [Fact]
    public async Task DriveBar_HighlightsCurrentAndSelectedDrivesWithCursorAttributeAndPreservesSpaces()
    {
        Resize(80, 12);
        await _session.StartAsync(_posted.Enqueue, _window.NavigationChanged);
        Drain();
        DrawAndCompare();

        var theme = TerminalTheme.Default;
        var layout = PaneLayout.Create(new Rectangle(0, 0, 80, 12), showKeyHints: true);
        var cells = Buffer.Contents!;

        // Normal mode: both panels highlight [C:] with theme.Cursor, spaces keep theme.Text
        AssertTextAndAttr(cells, 0, layout.Left.X + 1, "[C:]", theme.Cursor);
        AssertTextAndAttr(cells, 0, layout.Left.X + 5, "  D:   E: ", theme.Text);
        AssertTextAndAttr(cells, 0, layout.Right.X + 1, "[C:]", theme.Cursor);

        // Enter drive selection on Right pane -> [C:] becomes highlighted ‹C:›; Left keeps [C:] and active file cursor disappears
        await _session.BeginDriveSelectionAsync(PaneSide.Right);
        Drain();
        DrawAndCompare(
            layout.RightDriveBounds,
            new Rectangle(layout.Left.X, 3, layout.Left.Width, 1));
        AssertTextAndAttr(cells, 0, layout.Right.X + 1, "‹C:›", theme.Cursor);
        AssertTextAndAttr(cells, 0, layout.Left.X + 1, "[C:]", theme.Cursor);
        cells[3, layout.Left.X].Attribute.Should().Be(theme.Text);

        // Move right -> [C:] loses highlight on Right, ‹D:› highlighted; ONLY Right drive bar is dirty!
        _session.MoveDriveSelection(1);
        DrawAndCompare(layout.RightDriveBounds);
        AssertTextAndAttr(cells, 0, layout.Right.X + 1, "[C:]", theme.Text);
        cells[0, layout.Right.X + 5].Attribute.Should().Be(theme.Text);
        AssertTextAndAttr(cells, 0, layout.Right.X + 6, "‹D:›", theme.Cursor);
        AssertTextAndAttr(cells, 0, layout.Left.X + 1, "[C:]", theme.Cursor);

        // Move back left -> single ‹C:›
        _session.MoveDriveSelection(-1);
        DrawAndCompare(layout.RightDriveBounds);
        AssertTextAndAttr(cells, 0, layout.Right.X + 1, "‹C:›", theme.Cursor);

        // Esc restores [C:] highlight and Left file cursor
        _session.CancelDriveSelection();
        DrawAndCompare(
            layout.RightDriveBounds,
            new Rectangle(layout.Left.X, 3, layout.Left.Width, 1));
        AssertTextAndAttr(cells, 0, layout.Right.X + 1, "[C:]", theme.Cursor);
        cells[3, layout.Left.X].Attribute.Should().Be(theme.Cursor);

        // Open D:\ successfully on Right -> Right highlights [D:] and has no [..] while Left keeps [C:] and [..]
        await _session.BeginDriveSelectionAsync(PaneSide.Right);
        Drain();
        _session.MoveDriveSelection(1);
        await _session.ConfirmDriveSelectionAsync();
        Drain();
        DrawAndCompare();
        AssertTextAndAttr(cells, 0, layout.Left.X + 1, "[C:]", theme.Cursor);
        AssertTextAndAttr(cells, 0, layout.Right.X + 1, " C: ", theme.Text);
        AssertTextAndAttr(cells, 0, layout.Right.X + 6, "[D:]", theme.Cursor);
        ReadRowText(cells, 2, layout.Left.X + 1, 4).Should().Be("[..]");
        ReadRowText(cells, 2, layout.Right.X + 1, 10).Should().Be("d-file.txt");

        // Failing to open E:\ on Right keeps [D:] highlighted
        await _session.BeginDriveSelectionAsync(PaneSide.Right);
        Drain();
        await _session.ConfirmDriveLetterAsync('E');
        Drain();
        DrawAndCompare();
        AssertTextAndAttr(cells, 0, layout.Right.X + 6, "[D:]", theme.Cursor);
    }

    [Fact]
    public async Task ScrollInSubfolder_LeavesUnchangedParentRowClean()
    {
        var entries = Enumerable.Range(0, 30).Select(i => new DirectoryEntry($"entry-{i:00}.txt", false)).ToArray();
        _fs[@"C:\Work"] = new([.. entries]);

        Resize(80, 12); // 8 content rows: y=2 is [..], y=3..9 are 7 entries
        await _session.StartAsync(_posted.Enqueue, _window.NavigationChanged);
        Drain();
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
    public async Task DriveBar_ShowsEmptyFailureAndNarrowScrollWindow()
    {
        Resize(30, 10);
        _drives = DriveListing.Empty;
        await _session.StartAsync(_posted.Enqueue, _window.NavigationChanged);
        Drain();
        DrawAndCompare();
        var layout = PaneLayout.Create(new Rectangle(0, 0, 30, 10), showKeyHints: true);
        ReadRowText(Buffer.Contents!, 0, layout.Left.X + 1, 9).Should().Be("No drives");

        _drives = DriveListing.Failure;
        await _session.BeginDriveSelectionAsync(PaneSide.Left);
        Drain();
        DrawAndCompare();
        ReadRowText(Buffer.Contents!, 0, layout.Left.X + 1, layout.Left.Width - 1).Should().Be("Could not l…");

        // Many drives in narrow pane scroll to keep selected drive visible
        _drives = new([.. Enumerable.Range('C', 10).Select(c => new DriveEntry((char)c, $"{(char)c}:\\"))]);
        await _session.BeginDriveSelectionAsync(PaneSide.Left);
        Drain();
        for (var i = 0; i < 9; i++)
            _session.MoveDriveSelection(1);
        DrawAndCompare();
        var visible = ReadRowText(Buffer.Contents!, 0, layout.Left.X, layout.Left.Width);
        visible.Should().Contain("‹L:›");
    }

    [Fact]
    public async Task SingleContentRow_SwitchesBetweenParentRowAndEntryAndMatchesFullRedraw()
    {
        Resize(80, 5); // drive bar(0), border(1), 1 content row(2), border(3), hints(4)
        await _session.StartAsync(_posted.Enqueue, _window.NavigationChanged);
        Drain();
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

    private void Drain()
    {
        while (_posted.Count > 0)
            _posted.Dequeue()();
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

        buffer.ClearContents();
        _reference.SetNeedsDraw();
        _reference.SetClipToScreen();
        _reference.Draw();
        var expected = buffer.Contents!;
        buffer.Contents = actual;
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
        _reference.Dispose();
        _window.Dispose();
        _app.Dispose();
    }
}

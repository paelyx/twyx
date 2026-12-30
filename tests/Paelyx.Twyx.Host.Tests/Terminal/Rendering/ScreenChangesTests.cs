using FluentAssertions;
using Paelyx.Twyx.Terminal.Rendering;
using Paelyx.Twyx.Terminal.Runtime;
using Terminal.Gui.Drawing;
using Terminal.Gui.Drivers;
using Xunit;

namespace Paelyx.Twyx.Host.Tests.Terminal.Rendering;

public class ScreenChangesTests
{
    [Fact]
    public void Filter_TracksMaskChangesEvenWhenTheTextAndAttributesStayTheSame()
    {
        var buffer = new OutputBufferImpl();
        buffer.SetSize(6, 2);
        buffer.CurrentAttribute = TerminalTheme.Default.Cursor;
        buffer.FillRect(new(0, 0, 6, 2), ' ');
        var changes = new ScreenChanges();
        var first = new CursorHighlight(1, 4, 0);
        var second = first with { Row = 1 };
        changes.Filter(buffer, [first]);
        ScreenChanges.NeedsOverlay(buffer, first).Should().BeTrue();
        changes.Filter(buffer, [first]);
        DirtyCells(buffer).Should().Be("....../......");

        changes.Filter(buffer, [second]);
        ScreenChanges.NeedsOverlay(buffer, second).Should().BeTrue();
        DirtyCells(buffer).Should().Be(".#..#./.#..#.");
        changes.Filter(buffer);
        DirtyCells(buffer).Should().Be("....../.#..#.");

        changes.Filter(buffer, [second]);
        ScreenChanges.NeedsOverlay(buffer, second).Should().BeTrue();
        buffer.ClearContents();
        changes.Filter(buffer, [second]);
        ScreenChanges.NeedsOverlay(buffer, second).Should().BeTrue();
        buffer.SetSize(1, 1);
        changes.Filter(buffer);
        DirtyCells(buffer).Should().Be("#");
    }

    [Theory]
    [InlineData(false, "[C:]")]
    [InlineData(true, "\uE0B6C:\uE0B4")]
    public void Apply_PreservesTheInactiveDriveColorAndOriginalBrackets(bool powerline, string expected)
    {
        var buffer = new OutputBufferImpl();
        buffer.SetSize(4, 1);
        var theme = TerminalTheme.Default;
        buffer.CurrentAttribute = theme.InactiveDrive;
        buffer.AddStr("[C:]");
        var cells = buffer.Contents!;
        var frame = new HighlightFrame();
        frame.Add(new CursorHighlight(0, 3, 0, Drive: true));

        frame.Apply(cells, powerline ? HighlightStyle.Powerline : HighlightStyle.Plain);

        string.Concat(cells.Cast<Cell>().Select(c => c.Grapheme)).Should().Be(expected);
        if (powerline)
        {
            cells[0, 0].Attribute!.Value.Foreground.Should().Be(theme.InactiveDrive.Background);
            cells[0, 3].Attribute!.Value.Foreground.Should().Be(theme.InactiveDrive.Background);
        }
        frame.Restore();
        cells[0, 0].Grapheme.Should().Be("[");
        cells[0, 3].Grapheme.Should().Be("]");
    }

    [Theory]
    [InlineData("*abc ", true, false)]
    [InlineData(" abcd", false, false)]
    [InlineData(" 文a ", true, true)]
    public void Apply_PreservesNamesAndMarksInBothStyles(string text, bool canMask, bool canUseCaps)
    {
        var buffer = new OutputBufferImpl();
        buffer.SetSize(5, 1);
        buffer.CurrentAttribute = TerminalTheme.Default.Cursor;
        buffer.AddStr(text);
        var cells = buffer.Contents!;
        var position = new CursorHighlight(0, 4, 0);
        CursorEdges.Apply(cells, position, HighlightStyle.WezTerm).HasValue.Should().Be(canMask);
        cells[0, 0].Grapheme.Should().Be(text[..1]);
        cells[0, 4].Grapheme.Should().Be(text[^1..]);

        var edges = CursorEdges.Apply(cells, position, HighlightStyle.Powerline);
        edges.HasValue.Should().Be(canUseCaps);
        edges?.Restore(cells);
        cells[0, 0].Grapheme.Should().Be(text[..1]);
        cells[0, 4].Grapheme.Should().Be(text[^1..]);
    }

    [Theory]
    [InlineData(1, 1, ".........../.........../...........")]
    [InlineData(1, 2, ".........../.####....../.####......")]
    [InlineData(6, 1, ".........../.####.####./...........")]
    public void Filter_ChangesOnlyOldAndNewHighlights(int x, int y, string expected)
    {
        var buffer = new OutputBufferImpl();
        buffer.SetSize(11, 3);
        var changes = new ScreenChanges();
        Draw(1, 1);

        Draw(x, y);

        DirtyCells(buffer).Should().Be(expected);

        void Draw(int column, int row)
        {
            buffer.CurrentAttribute = TerminalTheme.Default.Text;
            buffer.FillRect(new(0, 0, 11, 3), ' ');
            buffer.CurrentAttribute = TerminalTheme.Default.Cursor;
            buffer.Move(column, row);
            buffer.AddStr(" 文 ");
            changes.Filter(buffer);
        }
    }

    [Theory]
    [InlineData("long", "lo  ", "..##")]
    [InlineData("A\uFF9E  ", "x   ", "##..")]
    [InlineData("文字", "a   ", "####")]
    [InlineData("e\u0301   ", "é   ", "....")]
    [InlineData("1234", "1235", "...#")]
    public void Filter_TracksGraphemesAndClearsOldTails(string before, string after, string expected)
    {
        var buffer = new OutputBufferImpl();
        buffer.SetSize(4, 1);
        var changes = new ScreenChanges();
        buffer.AddStr(before);
        changes.Filter(buffer);

        buffer.Move(0, 0);
        buffer.AddStr(after);
        changes.Filter(buffer);

        DirtyCells(buffer).Should().Be(expected);
    }

    [Fact]
    public void Filter_FullRefreshAfterResizeClearOrFailedWrite()
    {
        var buffer = new OutputBufferImpl();
        var changes = new ScreenChanges();
        buffer.SetSize(3, 1);
        changes.Filter(buffer);
        DirtyCells(buffer).Should().Be("###");
        buffer.SetSize(1, 1);
        changes.Filter(buffer);
        DirtyCells(buffer).Should().Be("#");
        buffer.SetSize(3, 1);
        changes.Filter(buffer);
        DirtyCells(buffer).Should().Be("###");
        buffer.ClearContents();
        changes.Filter(buffer);
        DirtyCells(buffer).Should().Be("###");
        changes.Filter(buffer);
        DirtyCells(buffer).Should().Be("...");
        changes.Invalidate();
        changes.Filter(buffer);
        DirtyCells(buffer).Should().Be("###");
    }

    private static string DirtyCells(OutputBufferImpl buffer) =>
        string.Join("/", Enumerable.Range(0, buffer.Rows).Select(y =>
        {
            var row = new string(Enumerable.Range(0, buffer.Cols)
                .Select(x => buffer.Contents![y, x].IsDirty ? '#' : '.').ToArray());
            buffer.DirtyLines[y].Should().Be(row.Contains('#'));
            return row;
        }));
}

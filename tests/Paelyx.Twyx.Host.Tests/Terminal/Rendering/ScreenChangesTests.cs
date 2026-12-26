using FluentAssertions;
using Paelyx.Twyx.Terminal.Rendering;
using Paelyx.Twyx.Terminal.Runtime;
using Terminal.Gui.Drivers;
using Xunit;

namespace Paelyx.Twyx.Host.Tests.Terminal.Rendering;

public class ScreenChangesTests
{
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

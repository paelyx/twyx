using Paelyx.Twyx.Terminal;
using Terminal.Gui.Drivers;
using Xunit;

namespace Paelyx.Twyx.Host.Tests;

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

        Assert.Equal(expected, DirtyCells(buffer));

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

        Assert.Equal(expected, DirtyCells(buffer));
    }

    [Fact]
    public void Filter_FullRefreshAfterResizeClearOrFailedWrite()
    {
        var buffer = new OutputBufferImpl();
        var changes = new ScreenChanges();
        buffer.SetSize(3, 1);
        changes.Filter(buffer);
        Assert.Equal("###", DirtyCells(buffer));
        buffer.SetSize(1, 1);
        changes.Filter(buffer);
        Assert.Equal("#", DirtyCells(buffer));
        buffer.SetSize(3, 1);
        changes.Filter(buffer);
        Assert.Equal("###", DirtyCells(buffer));
        buffer.ClearContents();
        changes.Filter(buffer);
        Assert.Equal("###", DirtyCells(buffer));
        changes.Filter(buffer);
        Assert.Equal("...", DirtyCells(buffer));
        changes.Invalidate();
        changes.Filter(buffer);
        Assert.Equal("###", DirtyCells(buffer));
    }

    private static string DirtyCells(OutputBufferImpl buffer) =>
        string.Join("/", Enumerable.Range(0, buffer.Rows).Select(y =>
        {
            var row = new string(Enumerable.Range(0, buffer.Cols)
                .Select(x => buffer.Contents![y, x].IsDirty ? '#' : '.').ToArray());
            Assert.Equal(row.Contains('#'), buffer.DirtyLines[y]);
            return row;
        }));
}

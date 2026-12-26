using System.Drawing;
using System.Text;
using Terminal.Gui.ViewBase;

namespace Paelyx.Twyx.Terminal.Rendering;

internal sealed class PaneCanvas(View view, TerminalTheme theme)
{
    private int[] _occupied = [];

    public int RowCapacity => _occupied.Length;

    public ClipScope BeginDraw(Rectangle bounds, bool resetRows)
    {
        if (resetRows)
            _occupied = new int[Math.Max(0, bounds.Height - 1)];

        return new ClipScope(view, bounds);
    }

    public void DrawTitle(Rectangle bounds, string title, bool redrawBorder)
    {
        if (redrawBorder)
        {
            view.SetAttribute(theme.Frame);
            view.AddStr(bounds.X, bounds.Y, new string('─', bounds.Width));
        }

        view.SetAttribute(theme.Title);
        view.AddStr(bounds.X + 1, bounds.Y, $" {title} ");
    }

    public void DrawRow(Rectangle bounds, int row, string text, bool highlighted)
    {
        ClearRow(bounds, row);
        view.SetAttribute(highlighted ? theme.Cursor : theme.Text);
        var x = highlighted ? bounds.X : bounds.X + 1;
        view.AddStr(x, bounds.Y + row + 1, text);
        _occupied[row] = highlighted ? bounds.Width : 1 + TerminalText.MeasureColumns(text);
    }

    public void ClearRowsFrom(Rectangle bounds, int startRow)
    {
        for (var row = startRow; row < _occupied.Length; row++)
            ClearRow(bounds, row);
    }

    private void ClearRow(Rectangle bounds, int row)
    {
        if (_occupied[row] == 0)
            return;

        // Clear before writing: the second cell of a new wide glyph must also be blank.
        view.SetAttribute(theme.Text);
        view.FillRect(new(bounds.X, bounds.Y + row + 1, _occupied[row], 1), default(Rune));
        _occupied[row] = 0;
    }
}

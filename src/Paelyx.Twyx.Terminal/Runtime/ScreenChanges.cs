using Terminal.Gui.Drawing;
using Terminal.Gui.Drivers;
using Terminal.Gui.Text;

namespace Paelyx.Twyx.Terminal.Runtime;

internal sealed class ScreenChanges
{
    private Cell[,]? _buffer;
    private Cell[,] _previous = new Cell[0, 0];

    public void Invalidate() => _buffer = null;

    public void Filter(IOutputBuffer buffer)
    {
        if (buffer.Contents is not { } cells)
        {
            Invalidate();
            return;
        }

        // ClearContents and resize replace the array, even for a same-size refresh.
        var full = cells != _buffer;
        if (full)
        {
            _buffer = cells;
            _previous = new Cell[buffer.Rows, buffer.Cols];
        }

        for (var y = 0; y < buffer.Rows; y++)
        {
            if (!full && !buffer.DirtyLines[y])
                continue;

            var dirty = false;
            var clearWideTail = false;
            for (var x = 0; x < buffer.Cols; x++)
            {
                ref var cell = ref cells[y, x];
                ref var previous = ref _previous[y, x];
                cell.IsDirty = full || clearWideTail ||
                    cell.Attribute != previous.Attribute || cell.Grapheme != previous.Grapheme;
                if (!cell.IsDirty)
                    continue;

                // A former wide glyph can leave a blank second cell in both buffers.
                clearWideTail = !full && previous.Grapheme != cell.Grapheme && previous.Grapheme.GetColumns() > 1;
                dirty = true;
                previous = cell;
            }

            buffer.DirtyLines[y] = dirty;
        }
    }
}

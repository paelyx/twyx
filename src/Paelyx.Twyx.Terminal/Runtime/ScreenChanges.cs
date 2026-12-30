using Paelyx.Twyx.Terminal.Rendering;
using Terminal.Gui.Drawing;
using Terminal.Gui.Drivers;
using Terminal.Gui.Text;

namespace Paelyx.Twyx.Terminal.Runtime;

internal sealed class ScreenChanges
{
    private Cell[,]? _buffer;
    private Cell[,] _previous = new Cell[0, 0];
    private CursorHighlight? _edges;

    public void Invalidate() => _buffer = null;

    public bool Filter(IOutputBuffer buffer, CursorHighlight? edges = null)
    {
        if (buffer.Contents is not { } cells)
        {
            Invalidate();
            return false;
        }

        // ClearContents and resize replace the array, even for a same-size refresh.
        var full = cells != _buffer;
        if (full)
        {
            _buffer = cells;
            _previous = new Cell[buffer.Rows, buffer.Cols];
            _edges = null;
        }

        // A mask can appear or disappear without changing a space or its colors.
        // Only revisit the affected rows, including margins outside dialog controls.
        var changed = _edges != edges;
        if (changed)
        {
            if (_edges is { } old)
                buffer.DirtyLines[old.Row] = true;
            if (edges is { } current)
                buffer.DirtyLines[current.Row] = true;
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

        if (changed && _edges is { } removed)
            Redraw(removed);
        _edges = edges;
        if (edges is not { } next)
            return false;

        var overwritten = buffer.DirtyLines[next.Row] &&
            (cells[next.Row, next.Left].IsDirty || cells[next.Row, next.Right].IsDirty);
        if (changed || overwritten)
            Redraw(next);
        return changed || overwritten;

        void Redraw(CursorHighlight span)
        {
            buffer.DirtyLines[span.Row] = true;
            cells[span.Row, span.Left].IsDirty = true;
            cells[span.Row, span.Right].IsDirty = true;
        }
    }
}

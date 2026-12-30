using System.Runtime.InteropServices;
using Paelyx.Twyx.Terminal.Rendering;
using Terminal.Gui.Drawing;
using Terminal.Gui.Drivers;
using Terminal.Gui.Text;

namespace Paelyx.Twyx.Terminal.Runtime;

internal sealed class ScreenChanges
{
    private Cell[,]? _buffer;
    private Cell[,] _previous = new Cell[0, 0];
    private readonly List<CursorHighlight> _edges = [];
    private readonly List<CursorHighlight> _changed = [];

    public void Invalidate() => _buffer = null;

    public void Filter(IOutputBuffer buffer, ReadOnlySpan<CursorHighlight> edges = default)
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
            _edges.Clear();
        }

        // A mask can appear or disappear without changing a space or its colors.
        // Only revisit the affected rows, including margins outside dialog controls.
        _changed.Clear();
        var previousEdges = CollectionsMarshal.AsSpan(_edges);
        FindChanges(previousEdges, edges);
        FindChanges(edges, previousEdges);
        foreach (var span in _changed)
            buffer.DirtyLines[span.Row] = true;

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

        foreach (var span in _changed)
            Redraw(span);

        _edges.Clear();
        foreach (var next in edges)
        {
            if (NeedsOverlay(buffer, next))
                Redraw(next);
            _edges.Add(next);
        }

        void Redraw(CursorHighlight span)
        {
            buffer.DirtyLines[span.Row] = true;
            if (!span.LeftCovered)
                cells[span.Row, span.Left].IsDirty = true;
            if (!span.RightCovered)
                cells[span.Row, span.Right].IsDirty = true;
        }
    }

    private void FindChanges(ReadOnlySpan<CursorHighlight> from, ReadOnlySpan<CursorHighlight> to)
    {
        foreach (var span in from)
        {
            var index = 0;
            while (index < to.Length && !to[index].Equals(span))
                index++;
            if (index == to.Length)
                _changed.Add(span);
        }
    }

    public static bool NeedsOverlay(IOutputBuffer buffer, CursorHighlight span) =>
        buffer.DirtyLines[span.Row] &&
        (!span.LeftCovered && buffer.Contents![span.Row, span.Left].IsDirty ||
         !span.RightCovered && buffer.Contents![span.Row, span.Right].IsDirty);
}

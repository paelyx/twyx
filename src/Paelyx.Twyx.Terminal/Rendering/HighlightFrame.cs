using System.Drawing;
using System.Runtime.InteropServices;
using Paelyx.Twyx.Terminal.Dialogs;
using Terminal.Gui.App;
using Terminal.Gui.Drawing;
using Terminal.Gui.ViewBase;

namespace Paelyx.Twyx.Terminal.Rendering;

internal sealed class HighlightFrame
{
    private Cell[,]? _cells;
    private readonly List<Rectangle> _covered = [];
    private readonly List<CursorHighlight> _highlights = [];
    private readonly List<CursorEdges> _applied = [];
    public ReadOnlySpan<CursorEdges> Applied => CollectionsMarshal.AsSpan(_applied);

    public void Collect(IApplication app)
    {
        if (app.TopRunnableView is MainWindow main)
        {
            main.CollectHighlights(this);
            return;
        }

        if (app.SessionStack is not { } sessions)
            return;
        foreach (var session in sessions)
        {
            if (session.Runnable is not View { Visible: true } view)
                continue;
            if (view is MainWindow window)
            {
                window.CollectHighlights(this);
                break;
            }
            if (view is TwyxDialog dialog)
                Add(dialog.Highlight);
            Cover(view);
        }
    }

    private void Cover(View view)
    {
        var frame = view.FrameToScreen();
        if (view.ShadowStyle is not (ShadowStyles.Transparent or ShadowStyles.Opaque))
        {
            _covered.Add(frame);
            return;
        }

        // Terminal.Gui offsets the shadow of a bordered dialog one cell
        // down and right, leaving the top-right and bottom-left corners clear.
        var body = view.Border.FrameToScreen();
        _covered.Add(body);
        _covered.Add(Rectangle.FromLTRB(body.Left + 1, body.Top + 1, frame.Right, frame.Bottom));
    }

    public void Add(CursorHighlight? highlight)
    {
        if (highlight is not { } p)
            return;
        foreach (var frame in _covered)
        {
            if (frame.Contains(p.Left, p.Row))
                p = p with { LeftCovered = true };
            if (frame.Contains(p.Right, p.Row))
                p = p with { RightCovered = true };
            if (p.LeftCovered && p.RightCovered)
                return;
        }
        _highlights.Add(p);
    }

    public ReadOnlySpan<CursorHighlight> Apply(Cell[,] cells, HighlightStyle style)
    {
        // Compact successful positions in place. A clipped slot or occupied
        // margin must not prevent other highlights from being decorated.
        _cells = cells;
        var positions = CollectionsMarshal.AsSpan(_highlights);
        foreach (var p in positions)
        {
            if (CursorEdges.Apply(cells, p, style) is not { } edges)
                continue;
            positions[_applied.Count] = p;
            _applied.Add(edges);
        }
        _highlights.RemoveRange(_applied.Count, _highlights.Count - _applied.Count);
        return CollectionsMarshal.AsSpan(_highlights);
    }

    public void Restore()
    {
        if (_cells is not null)
        {
            foreach (var edges in Applied)
                edges.Restore(_cells);
            _cells = null;
        }
        _applied.Clear();
        _covered.Clear();
        _highlights.Clear();
    }
}

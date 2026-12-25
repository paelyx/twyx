using System.Drawing;
using Terminal.Gui.Drawing;
using Terminal.Gui.ViewBase;

namespace Paelyx.Twyx.Terminal.Rendering;

internal readonly ref struct ClipScope
{
    private readonly View _view;
    private readonly Region? _previous;

    public ClipScope(View view, Rectangle bounds)
    {
        _view = view;
        _previous = view.GetClip();

        // Terminal.Gui marks the cell after a glyph dirty too. Keep this inside the bounds.
        var screenBounds = view.ViewportToScreen(bounds);
        var clipped = _previous?.Clone() ?? new Region(screenBounds);
        clipped.Intersect(screenBounds);
        view.SetClip(clipped);
    }

    public void Dispose() => _view.SetClip(_previous);
}

using Terminal.Gui.ViewBase;

namespace Paelyx.Twyx.Terminal.Rendering;

// Both endpoints are inclusive screen columns. Dialog controls own their full text
// width, so only the two cells immediately outside the control are candidates.
internal readonly record struct CursorHighlight(int Left, int Right, int Row, bool Dialog = false, bool Drive = false,
    bool LeftCovered = false, bool RightCovered = false)
{
    public static CursorHighlight? Around(View view, int row = 0)
    {
        var frame = view.ViewportToScreen();
        return view.Visible && frame.Width > 0 && row >= 0 && row < frame.Height
            ? new(frame.Left - 1, frame.Right, frame.Top + row, Dialog: true)
            : null;
    }
}

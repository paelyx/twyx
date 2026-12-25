using System.Drawing;

namespace Paelyx.Twyx.Terminal;

internal readonly record struct PaneLayout(
    Rectangle Left,
    Rectangle Right,
    int DividerX,
    int ViewportWidth,
    int ViewportHeight)
{
    public bool IsDrawable => ViewportWidth >= 3 && ViewportHeight >= 2;
    public int ContentRows => Math.Max(0, ViewportHeight - 2);

    public static PaneLayout Create(Rectangle viewport)
    {
        var width = viewport.Width;
        var height = viewport.Height;
        var available = Math.Max(0, width - 3);
        var leftWidth = available / 2;
        var rightWidth = available - leftWidth;
        var paneHeight = Math.Max(0, height - 1);

        return new(
            Left: new Rectangle(1, 0, leftWidth, paneHeight),
            Right: new Rectangle(leftWidth + 2, 0, rightWidth, paneHeight),
            DividerX: leftWidth + 1,
            ViewportWidth: width,
            ViewportHeight: height);
    }
}

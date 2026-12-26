using System.Drawing;

namespace Paelyx.Twyx.Terminal.Rendering;

internal readonly record struct PaneLayout(
    Rectangle Left,
    Rectangle Right,
    int DividerX,
    int ViewportWidth,
    int ViewportHeight,
    int BottomBorderY,
    bool ShowKeyHints,
    int HintsRowY)
{
    public bool IsDrawable => ViewportWidth >= 3 && ViewportHeight >= 2;
    public int ContentRows => Math.Max(0, BottomBorderY - 1);

    public static PaneLayout Create(Rectangle viewport, bool showKeyHints = true)
    {
        var width = viewport.Width;
        var height = viewport.Height;
        var available = Math.Max(0, width - 3);
        var leftWidth = available / 2;
        var rightWidth = available - leftWidth;

        var reserveHints = showKeyHints && height >= 4;
        var bottomBorderY = reserveHints ? height - 2 : Math.Max(0, height - 1);
        var hintsRowY = reserveHints ? height - 1 : -1;
        var paneHeight = bottomBorderY;

        return new(
            Left: new Rectangle(1, 0, leftWidth, paneHeight),
            Right: new Rectangle(leftWidth + 2, 0, rightWidth, paneHeight),
            DividerX: leftWidth + 1,
            ViewportWidth: width,
            ViewportHeight: height,
            BottomBorderY: bottomBorderY,
            ShowKeyHints: reserveHints,
            HintsRowY: hintsRowY);
    }
}

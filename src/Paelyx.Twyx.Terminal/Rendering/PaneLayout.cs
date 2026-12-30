using System.Drawing;

namespace Paelyx.Twyx.Terminal.Rendering;

internal readonly record struct PaneLayout(
    Rectangle Left,
    Rectangle Right,
    int DividerX,
    int ViewportWidth,
    int ViewportHeight,
    int TopBorderY,
    int BottomBorderY,
    bool ShowDriveBar,
    int DriveBarY,
    bool ShowKeyHints,
    int HintsRowY)
{
    public bool IsDrawable => ViewportWidth >= 3 && ViewportHeight >= 2;
    public int ContentRows => Math.Max(0, BottomBorderY - TopBorderY - 1);
    public Rectangle LeftDriveBounds => new(Left.X, DriveBarY, Left.Width, 1);
    public Rectangle RightDriveBounds => new(Right.X, DriveBarY, Right.Width, 1);

    public static PaneLayout Create(Rectangle viewport, bool showKeyHints = true)
    {
        var width = viewport.Width;
        var height = viewport.Height;
        var available = Math.Max(0, width - 3);
        var leftWidth = available / 2;
        var rightWidth = available - leftWidth;

        // Hide hints first when height is tight, then the top drive/tabs bar.
        var reserveHints = showKeyHints && height >= 5;
        var reserveDriveBar = height >= 4;
        var topBorderY = reserveDriveBar ? 1 : 0;
        var driveBarY = reserveDriveBar ? 0 : -1;
        var bottomBorderY = reserveHints ? height - 2 : Math.Max(0, height - 1);
        var hintsRowY = reserveHints ? height - 1 : -1;
        var paneHeight = Math.Max(0, bottomBorderY - topBorderY);

        return new(
            Left: new Rectangle(1, topBorderY, leftWidth, paneHeight),
            Right: new Rectangle(leftWidth + 2, topBorderY, rightWidth, paneHeight),
            DividerX: leftWidth + 1,
            ViewportWidth: width,
            ViewportHeight: height,
            TopBorderY: topBorderY,
            BottomBorderY: bottomBorderY,
            ShowDriveBar: reserveDriveBar,
            DriveBarY: driveBarY,
            ShowKeyHints: reserveHints,
            HintsRowY: hintsRowY);
    }
}

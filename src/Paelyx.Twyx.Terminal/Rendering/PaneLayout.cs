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
    int HintsRowY,
    bool ShowLeftTabBar,
    bool ShowRightTabBar,
    int LeftTabBarY,
    int RightTabBarY)
{
    public bool IsDrawable => ViewportWidth >= 3 && ViewportHeight >= 2;
    public int ContentRows => Math.Max(0, BottomBorderY - TopBorderY - 1);
    public int LeftContentRows => Math.Max(0, Left.Height - 1);
    public int RightContentRows => Math.Max(0, Right.Height - 1);
    public Rectangle LeftDriveBounds => new(Left.X, DriveBarY, Left.Width, 1);
    public Rectangle RightDriveBounds => new(Right.X, DriveBarY, Right.Width, 1);
    public Rectangle LeftTabBounds => ShowLeftTabBar ? new(Left.X, LeftTabBarY, Left.Width, 1) : Rectangle.Empty;
    public Rectangle RightTabBounds => ShowRightTabBar ? new(Right.X, RightTabBarY, Right.Width, 1) : Rectangle.Empty;

    public static PaneLayout Create(
        Rectangle viewport,
        bool showKeyHints = true,
        bool leftHasTabs = false,
        bool rightHasTabs = false)
    {
        var width = viewport.Width;
        var height = viewport.Height;
        var available = Math.Max(0, width - 3);
        var leftWidth = available / 2;
        var rightWidth = available - leftWidth;

        // Hide hints first when height is tight, then the drive bar.
        var reserveHints = showKeyHints && height >= 5;
        var reserveDriveBar = height >= 4;
        var topBorderY = reserveDriveBar ? 1 : 0;
        var driveBarY = reserveDriveBar ? 0 : -1;
        var bottomBorderY = reserveHints ? height - 2 : Math.Max(0, height - 1);
        var hintsRowY = reserveHints ? height - 1 : -1;
        var baseContentRows = Math.Max(0, bottomBorderY - topBorderY - 1);

        // Keep at least one visible list row per side when height is tight.
        var showLeftTabs = leftHasTabs && baseContentRows >= 2;
        var showRightTabs = rightHasTabs && baseContentRows >= 2;
        var leftTabBarY = showLeftTabs ? topBorderY : -1;
        var rightTabBarY = showRightTabs ? topBorderY : -1;
        var leftTopY = showLeftTabs ? topBorderY + 1 : topBorderY;
        var rightTopY = showRightTabs ? topBorderY + 1 : topBorderY;
        var leftHeight = Math.Max(0, bottomBorderY - leftTopY);
        var rightHeight = Math.Max(0, bottomBorderY - rightTopY);

        return new(
            Left: new Rectangle(1, leftTopY, leftWidth, leftHeight),
            Right: new Rectangle(leftWidth + 2, rightTopY, rightWidth, rightHeight),
            DividerX: leftWidth + 1,
            ViewportWidth: width,
            ViewportHeight: height,
            TopBorderY: topBorderY,
            BottomBorderY: bottomBorderY,
            ShowDriveBar: reserveDriveBar,
            DriveBarY: driveBarY,
            ShowKeyHints: reserveHints,
            HintsRowY: hintsRowY,
            ShowLeftTabBar: showLeftTabs,
            ShowRightTabBar: showRightTabs,
            LeftTabBarY: leftTabBarY,
            RightTabBarY: rightTabBarY);
    }
}

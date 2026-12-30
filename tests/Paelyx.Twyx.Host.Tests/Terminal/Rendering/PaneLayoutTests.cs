using System.Drawing;
using FluentAssertions;
using Paelyx.Twyx.Terminal.Rendering;
using Xunit;

namespace Paelyx.Twyx.Host.Tests.Terminal.Rendering;

public class PaneLayoutTests
{
    [Theory]
    [InlineData(80, 24, true, true, 20, true, 0, 1, 22, true, 23, 1, 38, 40, 39, 39)]
    [InlineData(80, 24, false, true, 21, true, 0, 1, 23, false, -1, 1, 38, 40, 39, 39)]
    [InlineData(79, 24, true, true, 20, true, 0, 1, 22, true, 23, 1, 38, 40, 38, 39)]
    [InlineData(293, 69, true, true, 65, true, 0, 1, 67, true, 68, 1, 145, 147, 145, 146)]
    [InlineData(293, 69, false, true, 66, true, 0, 1, 68, false, -1, 1, 145, 147, 145, 146)]
    [InlineData(4, 24, true, true, 20, true, 0, 1, 22, true, 23, 1, 0, 2, 1, 1)]
    [InlineData(80, 5, true, true, 1, true, 0, 1, 3, true, 4, 1, 38, 40, 39, 39)]
    [InlineData(80, 4, true, true, 1, true, 0, 1, 3, false, -1, 1, 38, 40, 39, 39)]
    [InlineData(80, 3, true, true, 1, false, -1, 0, 2, false, -1, 1, 38, 40, 39, 39)]
    [InlineData(3, 2, true, true, 0, false, -1, 0, 1, false, -1, 1, 0, 2, 0, 1)]
    [InlineData(2, 24, true, false, 20, true, 0, 1, 22, true, 23, 1, 0, 2, 0, 1)]
    [InlineData(80, 1, true, false, 0, false, -1, 0, 0, false, -1, 1, 38, 40, 39, 39)]
    public void Create_SplitsViewportAcrossTwoPanesBordersDriveBarAndOptionalKeyHints(
        int width, int height, bool requestHints,
        bool drawable, int contentRows,
        bool showDriveBar, int driveBarY, int topBorderY, int bottomBorderY,
        bool showHints, int hintsRowY,
        int leftX, int leftWidth, int rightX, int rightWidth, int dividerX)
    {
        var paneHeight = Math.Max(0, bottomBorderY - topBorderY);
        var expected = (
            drawable,
            contentRows,
            showDriveBar,
            driveBarY,
            topBorderY,
            bottomBorderY,
            showHints,
            hintsRowY,
            new Rectangle(leftX, topBorderY, leftWidth, paneHeight),
            new Rectangle(rightX, topBorderY, rightWidth, paneHeight),
            dividerX);

        var layout = PaneLayout.Create(new Rectangle(0, 0, width, height), requestHints);

        (layout.IsDrawable, layout.ContentRows, layout.ShowDriveBar, layout.DriveBarY, layout.TopBorderY, layout.BottomBorderY,
            layout.ShowKeyHints, layout.HintsRowY, layout.Left, layout.Right, layout.DividerX).Should().Be(expected);
    }

    [Theory]
    [InlineData(80, 24, true, false, false, false, false, -1, -1, 1, 1, 20, 20)]
    [InlineData(80, 24, true, true, false, true, false, 1, -1, 2, 1, 19, 20)]
    [InlineData(80, 24, true, false, true, false, true, -1, 1, 1, 2, 20, 19)]
    [InlineData(80, 24, true, true, true, true, true, 1, 1, 2, 2, 19, 19)]
    [InlineData(80, 6, true, true, false, true, false, 1, -1, 2, 1, 1, 2)]
    [InlineData(80, 5, true, true, true, false, false, -1, -1, 1, 1, 1, 1)]
    [InlineData(80, 4, false, true, true, false, false, -1, -1, 1, 1, 1, 1)]
    [InlineData(80, 5, false, true, true, true, true, 1, 1, 2, 2, 1, 1)]
    [InlineData(80, 3, true, true, true, false, false, -1, -1, 0, 0, 1, 1)]
    public void Create_ShiftsHeaderAndReservesTabBarPerSideUnlessItWouldHideLastRow(
        int width, int height, bool requestHints, bool leftHasTabs, bool rightHasTabs,
        bool showLeftTabs, bool showRightTabs, int leftTabY, int rightTabY,
        int leftTopY, int rightTopY, int leftContentRows, int rightContentRows)
    {
        var layout = PaneLayout.Create(new Rectangle(0, 0, width, height), requestHints, leftHasTabs, rightHasTabs);

        (layout.ShowLeftTabBar, layout.ShowRightTabBar, layout.LeftTabBarY, layout.RightTabBarY,
            layout.Left.Y, layout.Right.Y, layout.LeftContentRows, layout.RightContentRows)
            .Should().Be((showLeftTabs, showRightTabs, leftTabY, rightTabY,
                leftTopY, rightTopY, leftContentRows, rightContentRows));

        if (showLeftTabs)
            layout.LeftTabBounds.Should().Be(new Rectangle(layout.Left.X, leftTabY, layout.Left.Width, 1));
        else
            layout.LeftTabBounds.Should().Be(Rectangle.Empty);

        if (showRightTabs)
            layout.RightTabBounds.Should().Be(new Rectangle(layout.Right.X, rightTabY, layout.Right.Width, 1));
        else
            layout.RightTabBounds.Should().Be(Rectangle.Empty);
    }
}

using System.Drawing;
using FluentAssertions;
using Paelyx.Twyx.Terminal.Rendering;
using Xunit;

namespace Paelyx.Twyx.Host.Tests.Terminal.Rendering;

public class PaneLayoutTests
{
    [Theory]
    [InlineData(80, 24, true, true, 21, 22, true, 23, 1, 38, 40, 39, 39)]
    [InlineData(80, 24, false, true, 22, 23, false, -1, 1, 38, 40, 39, 39)]
    [InlineData(79, 24, true, true, 21, 22, true, 23, 1, 38, 40, 38, 39)]
    [InlineData(293, 69, true, true, 66, 67, true, 68, 1, 145, 147, 145, 146)]
    [InlineData(293, 69, false, true, 67, 68, false, -1, 1, 145, 147, 145, 146)]
    [InlineData(4, 24, true, true, 21, 22, true, 23, 1, 0, 2, 1, 1)]
    [InlineData(80, 4, true, true, 1, 2, true, 3, 1, 38, 40, 39, 39)]
    [InlineData(80, 3, true, true, 1, 2, false, -1, 1, 38, 40, 39, 39)]
    [InlineData(3, 2, true, true, 0, 1, false, -1, 1, 0, 2, 0, 1)]
    [InlineData(2, 24, true, false, 21, 22, true, 23, 1, 0, 2, 0, 1)]
    [InlineData(80, 1, true, false, 0, 0, false, -1, 1, 38, 40, 39, 39)]
    public void Create_SplitsViewportAcrossTwoPanesBordersAndOptionalKeyHints(
        int width, int height, bool requestHints,
        bool drawable, int contentRows, int bottomBorderY, bool showHints, int hintsRowY,
        int leftX, int leftWidth, int rightX, int rightWidth, int dividerX)
    {
        var paneHeight = bottomBorderY;
        var expected = (
            drawable,
            contentRows,
            bottomBorderY,
            showHints,
            hintsRowY,
            new Rectangle(leftX, 0, leftWidth, paneHeight),
            new Rectangle(rightX, 0, rightWidth, paneHeight),
            dividerX);

        var layout = PaneLayout.Create(new Rectangle(0, 0, width, height), requestHints);

        (layout.IsDrawable, layout.ContentRows, layout.BottomBorderY, layout.ShowKeyHints, layout.HintsRowY,
            layout.Left, layout.Right, layout.DividerX).Should().Be(expected);
    }
}

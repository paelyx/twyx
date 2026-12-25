using System.Drawing;
using FluentAssertions;
using Paelyx.Twyx.Terminal;
using Xunit;

namespace Paelyx.Twyx.Host.Tests;

public class PaneLayoutTests
{
    [Theory]
    [InlineData(80, 24, true, 22, 1, 38, 40, 39, 39)]
    [InlineData(79, 24, true, 22, 1, 38, 40, 38, 39)]
    [InlineData(4, 24, true, 22, 1, 0, 2, 1, 1)]
    [InlineData(3, 2, true, 0, 1, 0, 2, 0, 1)]
    [InlineData(2, 24, false, 22, 1, 0, 2, 0, 1)]
    [InlineData(80, 1, false, 0, 1, 38, 40, 39, 39)]
    public void Create_SplitsViewportAcrossTwoPanesAndBorders(
        int width, int height, bool drawable, int contentRows,
        int leftX, int leftWidth, int rightX, int rightWidth, int dividerX)
    {
        var paneHeight = Math.Max(0, height - 1);
        var expected = (
            drawable,
            contentRows,
            new Rectangle(leftX, 0, leftWidth, paneHeight),
            new Rectangle(rightX, 0, rightWidth, paneHeight),
            dividerX);

        var layout = PaneLayout.Create(new Rectangle(0, 0, width, height));

        (layout.IsDrawable, layout.ContentRows, layout.Left, layout.Right, layout.DividerX).Should().Be(expected);
    }
}

using System.Drawing;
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
        var layout = PaneLayout.Create(new Rectangle(0, 0, width, height));

        Assert.Equal(drawable, layout.IsDrawable);
        Assert.Equal(contentRows, layout.ContentRows);
        Assert.Equal(new Rectangle(leftX, 0, leftWidth, Math.Max(0, height - 1)), layout.Left);
        Assert.Equal(new Rectangle(rightX, 0, rightWidth, Math.Max(0, height - 1)), layout.Right);
        Assert.Equal(dividerX, layout.DividerX);
    }
}

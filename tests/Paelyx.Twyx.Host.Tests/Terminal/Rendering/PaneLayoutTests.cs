using System.Drawing;
using FluentAssertions;
using Paelyx.Twyx.Application.Navigation;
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

    [Fact]
    public void TopBarLayout_SplitsDriveAndTabRegionsCleanlyAcrossWidthsAndDriveSelection()
    {
        var threeDrives = new DriveBarState(
            new DriveListing([new('C', @"C:\"), new('D', @"D:\"), new('E', @"E:\")]),
            HasLoaded: true,
            ActiveSide: null,
            SelectedLetter: null);
        var noTabs = new PaneTabStrip([], -1, 0);
        var twoTabs = new PaneTabStrip([new(@"C:\alpha", "alpha"), new(@"C:\beta", "beta")], 0, 1);
        var wideBounds = new Rectangle(1, 0, 38, 1);

        // No tabs: entire width goes to drives.
        var unpinned = SplitUncached(wideBounds, threeDrives, PaneSide.Left, noTabs);
        unpinned.DriveBounds.Should().Be(wideBounds);
        unpinned.HasSeparator.Should().BeFalse();
        unpinned.TabBounds.Should().Be(Rectangle.Empty);

        // Drives + tabs fit together on row 0 without gaps or overlaps.
        var pinned = SplitUncached(wideBounds, threeDrives, PaneSide.Left, twoTabs);
        pinned.DriveBounds.Should().Be(new Rectangle(1, 0, 15, 1));
        pinned.HasSeparator.Should().BeTrue();
        pinned.SeparatorBounds.Should().Be(new Rectangle(16, 0, 3, 1));
        pinned.SeparatorX.Should().Be(17);
        pinned.TabBounds.Should().Be(new Rectangle(19, 0, 20, 1));
        (pinned.DriveBounds.Width + pinned.SeparatorBounds.Width + pinned.TabBounds.Width).Should().Be(wideBounds.Width);

        // Many drives do not starve tabs: drives shrink to keep at least half of content area for tabs.
        var tenDrives = new DriveBarState(
            new DriveListing([.. Enumerable.Range(0, 10).Select(i => new DriveEntry((char)('C' + i), $@"{(char)('C' + i)}:\"))]),
            HasLoaded: true,
            ActiveSide: null,
            SelectedLetter: null);
        var balanced = SplitUncached(wideBounds, tenDrives, PaneSide.Left, twoTabs);
        balanced.DriveBounds.Width.Should().BeGreaterThanOrEqualTo(5);
        balanced.TabBounds.Width.Should().BeGreaterThanOrEqualTo(12);
        (balanced.DriveBounds.Width + balanced.SeparatorBounds.Width + balanced.TabBounds.Width).Should().Be(wideBounds.Width);

        // Active drive selector on tight width prioritizes drives so selection remains usable.
        var selecting = tenDrives with { ActiveSide = PaneSide.Left, SelectedLetter = 'C' };
        var duringSelect = SplitUncached(new Rectangle(1, 0, 24, 1), selecting, PaneSide.Left, twoTabs);
        duringSelect.DriveBounds.Should().Be(new Rectangle(1, 0, 24, 1));
        duringSelect.TabBounds.Should().Be(Rectangle.Empty);

        // Ultra-narrow width (< 8) dedicates row 0 to tabs rather than unreadable split stubs.
        var ultraNarrow = SplitUncached(new Rectangle(1, 0, 7, 1), threeDrives, PaneSide.Left, twoTabs);
        ultraNarrow.DriveBounds.Should().Be(Rectangle.Empty);
        ultraNarrow.TabBounds.Should().Be(new Rectangle(1, 0, 7, 1));

        // Early-stop threshold caps measured natural width without requiring a full scan.
        var manyTabs = new PaneTabStrip([.. Enumerable.Range(1, 40).Select(i => new PaneTab($@"C:\dir-{i}", $"Материалы проекта {i}"))], 0, 1);
        TabBarRenderer.MeasureNaturalWidth(manyTabs, maxNeeded: 15).Should().Be(15);

        // Cache reuses the clamped width for unchanged version and limit, and refreshes on version change.
        var cache = (Version: -1L, Limit: -1, Width: 0);
        var first = TopBarLayout.Split(wideBounds, tenDrives, PaneSide.Left, manyTabs, ref cache);
        cache.Version.Should().Be(manyTabs.Version);
        cache.Limit.Should().Be((wideBounds.Width - 3) / 2);
        cache.Width.Should().Be(cache.Limit);
        var second = TopBarLayout.Split(wideBounds, tenDrives, PaneSide.Left, manyTabs, ref cache);
        second.Should().Be(first);

        var updatedTabs = new PaneTabStrip([new(@"C:\a", "a")], 0, 2);
        var afterChange = TopBarLayout.Split(wideBounds, tenDrives, PaneSide.Left, updatedTabs, ref cache);
        cache.Version.Should().Be(2);
        afterChange.TabBounds.Width.Should().Be(3);
    }

    private static SideTopBarLayout SplitUncached(Rectangle bounds, DriveBarState driveState, PaneSide side, PaneTabStrip tabs)
    {
        var cache = (Version: -1L, Limit: -1, Width: 0);
        return TopBarLayout.Split(bounds, driveState, side, tabs, ref cache);
    }
}

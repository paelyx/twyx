using System.Drawing;
using Paelyx.Twyx.Application.Navigation;

namespace Paelyx.Twyx.Terminal.Rendering;

internal static class TopBarLayout
{
    public static SideTopBarLayout Split(
        Rectangle sideBounds,
        DriveBarState driveState,
        PaneSide side,
        PaneTabStrip tabs)
    {
        if (sideBounds.Width <= 0)
            return new(Rectangle.Empty, Rectangle.Empty, -1, Rectangle.Empty);

        if (!tabs.HasTabs)
            return new(sideBounds, Rectangle.Empty, -1, Rectangle.Empty);

        var driveNatural = DriveBarRenderer.MeasureNaturalWidth(driveState);
        var tabsNatural = TabBarRenderer.MeasureNaturalWidth(tabs);

        if (driveState.ActiveSide == side)
        {
            const int sepWidthWhenSelecting = 3;
            if (sideBounds.Width < 10 || driveNatural + sepWidthWhenSelecting + 4 > sideBounds.Width)
                return new(sideBounds, Rectangle.Empty, -1, Rectangle.Empty);

            var driveRect = new Rectangle(sideBounds.X, sideBounds.Y, driveNatural, 1);
            var sepRect = new Rectangle(sideBounds.X + driveNatural, sideBounds.Y, sepWidthWhenSelecting, 1);
            var tabRect = new Rectangle(sideBounds.X + driveNatural + sepWidthWhenSelecting, sideBounds.Y,
                sideBounds.Width - driveNatural - sepWidthWhenSelecting, 1);
            return new(driveRect, sepRect, sepRect.X + 1, tabRect);
        }

        if (sideBounds.Width < 8)
            return new(Rectangle.Empty, Rectangle.Empty, -1, sideBounds);

        var sepWidth = sideBounds.Width >= 12 ? 3 : 1;
        var available = sideBounds.Width - sepWidth;
        var minDriveWidth = Math.Min(driveNatural, sideBounds.Width >= 12 ? 5 : 4);
        var minTabsWidth = Math.Min(tabsNatural, available / 2);
        var maxDriveWidth = Math.Max(minDriveWidth, available - minTabsWidth);
        var driveWidth = Math.Min(driveNatural, Math.Clamp(driveNatural, minDriveWidth, maxDriveWidth));
        var tabWidth = available - driveWidth;

        var drives = new Rectangle(sideBounds.X, sideBounds.Y, driveWidth, 1);
        var separator = new Rectangle(sideBounds.X + driveWidth, sideBounds.Y, sepWidth, 1);
        var separatorX = separator.X + (sepWidth == 3 ? 1 : 0);
        var tabArea = new Rectangle(sideBounds.X + driveWidth + sepWidth, sideBounds.Y, tabWidth, 1);
        return new(drives, separator, separatorX, tabArea);
    }
}

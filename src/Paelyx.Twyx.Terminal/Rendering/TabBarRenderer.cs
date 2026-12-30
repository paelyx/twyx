using System.Drawing;
using System.Text;
using Paelyx.Twyx.Application.Navigation;
using Terminal.Gui.ViewBase;

namespace Paelyx.Twyx.Terminal.Rendering;

internal sealed class TabBarRenderer(View view, TerminalTheme theme)
{
    private const int TabGap = 1;

    private SideSnapshot _previousLeft;
    private SideSnapshot _previousRight;

    private readonly record struct SideSnapshot(
        long Version,
        bool IsFocused,
        SideTopBarLayout Layout);

    private readonly record struct TabSegment(
        string Text,
        int Columns,
        bool IsActive);

    public static int MeasureNaturalWidth(PaneTabStrip strip, int maxNeeded = int.MaxValue)
    {
        if (!strip.HasTabs || maxNeeded <= 0)
            return 0;

        var tabs = strip.Tabs;
        var count = tabs.Count;
        var activeIndex = Math.Clamp(strip.ActiveIndex, 0, count - 1);
        var width = 0;
        for (var i = 0; i < count; i++)
        {
            if (i > 0)
                width += TabGap;
            width += TerminalText.MeasureColumns(tabs[i].Label);
            if (i == activeIndex)
                width += 2;
            if (width >= maxNeeded)
                return maxNeeded;
        }

        return width;
    }

    public void Draw(
        SideTopBarLayout leftLayout,
        SideTopBarLayout rightLayout,
        bool showTopBar,
        NavigationSession navigation,
        bool selectingDrive,
        bool full)
    {
        if (!showTopBar)
        {
            _previousLeft = default;
            _previousRight = default;
            return;
        }

        DrawSide(
            leftLayout,
            navigation.LeftTabs,
            focused: !selectingDrive && navigation.ActiveSide == PaneSide.Left,
            full,
            ref _previousLeft);
        DrawSide(
            rightLayout,
            navigation.RightTabs,
            focused: !selectingDrive && navigation.ActiveSide == PaneSide.Right,
            full,
            ref _previousRight);
    }

    private void DrawSide(
        SideTopBarLayout sideLayout,
        PaneTabStrip strip,
        bool focused,
        bool full,
        ref SideSnapshot previous)
    {
        var bounds = sideLayout.TabBounds;
        if (bounds.Width <= 0 || !strip.HasTabs)
        {
            previous = default;
            return;
        }

        var snapshot = new SideSnapshot(strip.Version, focused, sideLayout);
        if (!full && snapshot == previous)
            return;

        if (sideLayout.HasSeparator && (full || sideLayout.SeparatorBounds != previous.Layout.SeparatorBounds || sideLayout.SeparatorX != previous.Layout.SeparatorX))
        {
            using var sepClip = new ClipScope(view, sideLayout.SeparatorBounds);
            view.SetAttribute(theme.Text);
            view.FillRect(sideLayout.SeparatorBounds, default(Rune));
            view.SetAttribute(theme.Frame);
            view.AddRune(sideLayout.SeparatorX, sideLayout.SeparatorBounds.Y, new Rune('│'));
        }

        using var _ = new ClipScope(view, bounds);
        view.SetAttribute(theme.Text);
        view.FillRect(bounds, default(Rune));

        var segments = BuildVisibleSegments(strip, bounds.Width, out var totalWidth);
        var leftPad = !sideLayout.HasSeparator && totalWidth + 1 <= bounds.Width ? 1 : 0;
        var x = bounds.X + leftPad;
        for (var i = 0; i < segments.Count; i++)
        {
            if (i > 0)
                x += TabGap;

            var segment = segments[i];
            view.SetAttribute(segment.IsActive
                ? (focused ? theme.ActiveDrive : theme.InactiveDrive)
                : theme.Text);
            view.AddStr(x, bounds.Y, segment.Text);
            x += segment.Columns;
        }

        previous = snapshot;
    }

    private static List<TabSegment> BuildVisibleSegments(PaneTabStrip strip, int maxWidth, out int totalWidth)
    {
        var tabs = strip.Tabs;
        var count = tabs.Count;
        var activeIndex = Math.Clamp(strip.ActiveIndex, 0, count - 1);

        var natural = new TabSegment[count];
        var sumWidth = 0;
        for (var i = 0; i < count; i++)
        {
            var isActive = i == activeIndex;
            var text = isActive ? $"[{tabs[i].Label}]" : tabs[i].Label;
            var cols = TerminalText.MeasureColumns(text);
            natural[i] = new TabSegment(text, cols, isActive);
            sumWidth += cols;
        }

        var allWidth = sumWidth + (count - 1) * TabGap;
        if (allWidth <= maxWidth)
        {
            totalWidth = allWidth;
            return [.. natural];
        }

        // Keep the active tab visible; clip its label if it alone exceeds available width.
        var activeSegment = natural[activeIndex];
        if (activeSegment.Columns > maxWidth)
        {
            string clippedText;
            if (maxWidth >= 3)
                clippedText = $"[{TerminalText.Clip(tabs[activeIndex].Label, maxWidth - 2)}]";
            else
                clippedText = TerminalText.Clip(activeSegment.Text, maxWidth);

            var clippedCols = TerminalText.MeasureColumns(clippedText);
            totalWidth = clippedCols;
            return [new TabSegment(clippedText, clippedCols, IsActive: true)];
        }

        var first = activeIndex;
        var last = activeIndex;
        var used = activeSegment.Columns;

        var expanded = true;
        while (expanded)
        {
            expanded = false;
            if (last + 1 < count && used + TabGap + natural[last + 1].Columns <= maxWidth)
            {
                last++;
                used += TabGap + natural[last].Columns;
                expanded = true;
            }

            if (first - 1 >= 0 && used + TabGap + natural[first - 1].Columns <= maxWidth)
            {
                first--;
                used += TabGap + natural[first].Columns;
                expanded = true;
            }
        }

        var result = new List<TabSegment>(last - first + 3);
        for (var i = first; i <= last; i++)
            result.Add(natural[i]);

        // Show a clipped immediate neighbor if meaningful space remains.
        const int minClippedNeighborSpace = TabGap + 2;
        if (last + 1 < count && maxWidth - used >= minClippedNeighborSpace)
        {
            var clipped = TerminalText.Clip(tabs[last + 1].Label, maxWidth - used - TabGap);
            var cols = TerminalText.MeasureColumns(clipped);
            if (cols > 0)
            {
                result.Add(new TabSegment(clipped, cols, IsActive: false));
                used += TabGap + cols;
            }
        }
        else if (first - 1 >= 0 && maxWidth - used >= minClippedNeighborSpace)
        {
            var clipped = TerminalText.Clip(tabs[first - 1].Label, maxWidth - used - TabGap);
            var cols = TerminalText.MeasureColumns(clipped);
            if (cols > 0)
            {
                result.Insert(0, new TabSegment(clipped, cols, IsActive: false));
                used += TabGap + cols;
            }
        }

        totalWidth = used;
        return result;
    }
}

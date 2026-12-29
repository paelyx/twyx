using System.Drawing;
using System.Text;
using Paelyx.Twyx.Application.Navigation;
using Terminal.Gui.ViewBase;

namespace Paelyx.Twyx.Terminal.Rendering;

internal sealed class DriveBarRenderer(View view, TerminalTheme theme)
{
    private const int SlotWidth = 4;
    private const int SlotGap = 1;
    private const int SlotStride = SlotWidth + SlotGap;

    private SideSnapshot _previousLeft;
    private SideSnapshot _previousRight;

    private readonly record struct SideSnapshot(
        DriveListing? Drives,
        bool HasLoaded,
        char? CurrentDrive,
        char? SelectedDrive,
        bool IsActiveSide,
        bool IsFocused,
        int Width)
    {
        public bool MatchesLayout(SideSnapshot other) =>
            HasLoaded == other.HasLoaded &&
            CurrentDrive == other.CurrentDrive &&
            SelectedDrive == other.SelectedDrive &&
            IsActiveSide == other.IsActiveSide &&
            Width == other.Width &&
            (ReferenceEquals(Drives, other.Drives) || (Drives?.SequenceEqual(other.Drives) ?? other.Drives is null));
    }

    public void Draw(PaneLayout layout, NavigationSession navigation, bool full)
    {
        if (!layout.ShowDriveBar)
            return;

        var state = navigation.DriveBar;
        var focusedSide = state.ActiveSide ?? (navigation.Active == navigation.Left ? PaneSide.Left : PaneSide.Right);

        // A narrow selector can use the divider. Draw the focused side last.
        if (state.ActiveSide == PaneSide.Left)
        {
            DrawRight();
            DrawLeft();
        }
        else
        {
            DrawLeft();
            DrawRight();
        }

        void DrawLeft() => DrawSide(layout.LeftDriveBounds, state, DriveBarState.GetDriveLetter(navigation.Left.Path),
            PaneSide.Left, focusedSide, full, ref _previousLeft);

        void DrawRight() => DrawSide(layout.RightDriveBounds, state, DriveBarState.GetDriveLetter(navigation.Right.Path),
            PaneSide.Right, focusedSide, full, ref _previousRight);
    }

    private void DrawSide(
        Rectangle bounds,
        DriveBarState state,
        char? currentDrive,
        PaneSide side,
        PaneSide focusedSide,
        bool full,
        ref SideSnapshot previous)
    {
        if (bounds.Width <= 0)
            return;

        var isActiveSide = state.ActiveSide == side;
        var selectedDrive = isActiveSide ? state.SelectedLetter : null;
        var effectiveCurrent = currentDrive is char letter && state.Drives.Contains(letter) ? letter : (char?)null;
        var focused = focusedSide == side;
        var snapshot = new SideSnapshot(state.Drives, state.HasLoaded, effectiveCurrent, selectedDrive, isActiveSide, focused, bounds.Width);
        var focusOnly = !full && snapshot.MatchesLayout(previous);
        if (focusOnly && (previous.IsFocused == focused || effectiveCurrent is null))
            return;

        var area = isActiveSide || (!full && previous.IsActiveSide) ? Rectangle.Inflate(bounds, 1, 0) : bounds;
        using var _ = new ClipScope(view, area);
        if (!focusOnly)
        {
            view.SetAttribute(theme.Text);
            view.FillRect(area, default(Rune));
        }

        if (!state.HasLoaded)
        {
            DrawMessage(bounds, "Loading…", isActiveSide);
        }
        else if (state.Drives.Failed)
        {
            DrawMessage(bounds, "Could not list drives", isActiveSide);
        }
        else if (state.Drives.Drives.IsEmpty)
        {
            DrawMessage(bounds, "No drives", isActiveSide);
        }
        else
        {
            DrawDrives(bounds, state.Drives, snapshot, focusOnly);
        }

        previous = snapshot;
    }

    private void DrawFrame(int x, int y, int width)
    {
        // Reverse the three-quarter block to put a quarter-cell stroke against the first drive.
        view.SetAttribute(theme.ActiveDrive);
        view.AddRune(x - 1, y, new('▊'));
        view.SetAttribute(theme.Accent);
        view.AddRune(x + width, y, new('▎'));
        view.SetAttribute(theme.DriveFrame);
        view.FillRect(new Rectangle(x, y, width, 1), default(Rune));
    }

    private void DrawMessage(Rectangle bounds, string message, bool focused)
    {
        var maxCols = bounds.Width > 1 ? bounds.Width - 1 : bounds.Width;
        var startX = bounds.Width > 1 ? bounds.X + 1 : bounds.X;
        var text = TerminalText.Clip(message, maxCols);
        if (text.Length > 0)
        {
            if (focused)
                DrawFrame(startX, bounds.Y, TerminalText.MeasureColumns(text));
            view.AddStr(startX, bounds.Y, text);
        }
    }

    private void DrawDrives(
        Rectangle bounds,
        DriveListing listing,
        SideSnapshot snapshot,
        bool focusOnly)
    {
        var currentDrive = snapshot.CurrentDrive;
        var selectedDrive = snapshot.SelectedDrive;
        var isActiveSide = snapshot.IsActiveSide;
        var drives = listing.Drives;
        var totalWidth = drives.Length * SlotWidth + (drives.Length - 1) * SlotGap;
        var leftPad = bounds.Width >= totalWidth + 1 ? 1 : 0;
        var available = bounds.Width - leftPad;

        var startCol = 0;
        if (totalWidth > available)
        {
            var focusIndex = selectedDrive is char sel
                ? listing.IndexOf(sel)
                : currentDrive is char cur
                    ? listing.IndexOf(cur)
                    : 0;
            if (focusIndex < 0)
                focusIndex = 0;

            var focusX = focusIndex * SlotStride;
            var maxScroll = Math.Max(0, totalWidth - available);
            var desiredStart = available < SlotWidth
                ? focusX + 1
                : Math.Max(0, focusX + SlotWidth - available);
            startCol = Math.Clamp(desiredStart, 0, maxScroll);
        }

        var originX = bounds.X + leftPad;
        if (isActiveSide)
            DrawFrame(originX, bounds.Y, Math.Min(totalWidth, available));

        var normal = isActiveSide ? theme.DriveFrame : theme.Text;
        for (var i = 0; i < drives.Length; i++)
        {
            var letter = drives[i].Letter;
            if (focusOnly && letter != currentDrive)
                continue;

            var slotX = i * SlotStride - startCol;
            if (slotX + SlotWidth <= 0)
                continue;
            if (slotX >= available)
                break;

            var isSelected = isActiveSide && selectedDrive == letter;
            var isCurrent = currentDrive == letter;

            string token;
            var attribute = normal;
            if (isSelected)
            {
                token = $"‹{letter}:›";
                attribute = theme.ActiveDrive;
            }
            else if (isCurrent)
            {
                token = $"[{letter}:]";
                if (!isActiveSide)
                    attribute = snapshot.IsFocused ? theme.ActiveDrive : theme.InactiveDrive;
            }
            else
            {
                token = $" {letter}: ";
            }

            view.SetAttribute(attribute);
            if (slotX >= 0 && slotX + SlotWidth <= available)
            {
                if (focusOnly)
                {
                    using var clip = new ClipScope(view, new Rectangle(originX + slotX, bounds.Y, SlotWidth, 1));
                    view.AddStr(originX + slotX, bounds.Y, token);
                    return;
                }

                view.AddStr(originX + slotX, bounds.Y, token);
                continue;
            }

            var clipStart = Math.Max(0, -slotX);
            var clipLength = Math.Min(SlotWidth, available - slotX) - clipStart;
            if (clipLength > 0)
                view.AddStr(originX + slotX + clipStart, bounds.Y, token.Substring(clipStart, clipLength));
        }
    }
}

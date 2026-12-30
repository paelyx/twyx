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
    private CursorHighlight? _left;
    private CursorHighlight? _right;

    public void CollectHighlights(HighlightFrame frame)
    {
        frame.Add(_left);
        frame.Add(_right);
    }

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

    public static int MeasureNaturalWidth(DriveBarState state)
    {
        if (!state.HasLoaded)
            return 1 + "Loading…".Length;
        if (state.Drives.Failed)
            return 1 + "Could not list drives".Length;
        if (state.Drives.Drives.IsEmpty)
            return 1 + "No drives".Length;

        var count = state.Drives.Drives.Length;
        return 1 + count * SlotWidth + (count - 1) * SlotGap;
    }

    public void Clear()
    {
        _left = _right = null;
        _previousLeft = default;
        _previousRight = default;
    }

    public void Draw(
        Rectangle leftBounds,
        Rectangle rightBounds,
        bool showDriveBar,
        NavigationSession navigation,
        bool full)
    {
        if (!showDriveBar)
        {
            Clear();
            return;
        }

        var state = navigation.DriveBar;
        var focusedSide = state.ActiveSide ?? navigation.ActiveSide;

        DrawSide(leftBounds, state, DriveBarState.GetDriveLetter(navigation.Left.Path),
            PaneSide.Left, focusedSide, full, ref _previousLeft, ref _left);
        DrawSide(rightBounds, state, DriveBarState.GetDriveLetter(navigation.Right.Path),
            PaneSide.Right, focusedSide, full, ref _previousRight, ref _right);
    }

    private void DrawSide(
        Rectangle bounds,
        DriveBarState state,
        char? currentDrive,
        PaneSide side,
        PaneSide focusedSide,
        bool full,
        ref SideSnapshot previous,
        ref CursorHighlight? highlight)
    {
        if (bounds.Width <= 0)
        {
            highlight = null;
            previous = default;
            return;
        }

        var isActiveSide = state.ActiveSide == side;
        var selectedDrive = isActiveSide ? state.SelectedLetter : null;
        var effectiveCurrent = currentDrive is char letter && state.Drives.Contains(letter) ? letter : (char?)null;
        var focused = focusedSide == side;
        var snapshot = new SideSnapshot(state.Drives, state.HasLoaded, effectiveCurrent, selectedDrive, isActiveSide, focused, bounds.Width);
        var focusOnly = !full && snapshot.MatchesLayout(previous);
        if (focusOnly && (previous.IsFocused == focused || effectiveCurrent is null))
            return;

        using var _ = new ClipScope(view, bounds);
        highlight = null;
        if (!focusOnly)
        {
            view.SetAttribute(theme.Text);
            view.FillRect(bounds, default(Rune));
        }

        if (!state.HasLoaded)
        {
            DrawMessage(bounds, "Loading…");
        }
        else if (state.Drives.Failed)
        {
            DrawMessage(bounds, "Could not list drives");
        }
        else if (state.Drives.Drives.IsEmpty)
        {
            DrawMessage(bounds, "No drives");
        }
        else
        {
            highlight = DrawDrives(bounds, state.Drives, snapshot, focusOnly);
        }

        previous = snapshot;
    }

    private void DrawMessage(Rectangle bounds, string message)
    {
        var maxCols = bounds.Width > 1 ? bounds.Width - 1 : bounds.Width;
        var startX = bounds.Width > 1 ? bounds.X + 1 : bounds.X;
        var text = TerminalText.Clip(message, maxCols);
        if (text.Length > 0)
            view.AddStr(startX, bounds.Y, text);
    }

    private CursorHighlight? DrawDrives(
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

        CursorHighlight? highlight = null;
        var originX = bounds.X + leftPad;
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
            var attribute = theme.Text;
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
                if (isSelected || isCurrent && !isActiveSide)
                    highlight = new(originX + slotX, originX + slotX + SlotWidth - 1, bounds.Y, Drive: true);

                if (focusOnly)
                {
                    using var clip = new ClipScope(view, new Rectangle(originX + slotX, bounds.Y, SlotWidth, 1));
                    view.AddStr(originX + slotX, bounds.Y, token);
                    return highlight;
                }

                view.AddStr(originX + slotX, bounds.Y, token);
                continue;
            }

            var clipStart = Math.Max(0, -slotX);
            var clipLength = Math.Min(SlotWidth, available - slotX) - clipStart;
            if (clipLength > 0)
                view.AddStr(originX + slotX + clipStart, bounds.Y, token.Substring(clipStart, clipLength));
        }

        return highlight;
    }
}

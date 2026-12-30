using System.Drawing;
using Paelyx.Twyx.Application.Navigation;
using Terminal.Gui.ViewBase;

namespace Paelyx.Twyx.Terminal.Rendering;

internal sealed class DirectoryPaneRenderer(
    View view,
    TerminalTheme theme,
    string? paneRetryKeyText = null,
    string? filterRetryKeyText = null)
{
    private const int MinPaneWidth = 2;
    private const int MinTitleWidth = 5;
    private const string ParentLabel = "[..]";

    private readonly PaneCanvas _canvas = new(view, theme);
    private Snapshot _previous;
    public CursorHighlight? Highlight => _previous is { Highlight: null, ParentHighlight: false } ? null : _canvas.Highlight;

    private readonly record struct Snapshot(
        DirectoryPane? Pane,
        Rectangle Bounds,
        DirectoryListing? Listing,
        long ContentVersion,
        long ViewVersion,
        long MarkVersion,
        int MarkCount,
        int HiddenMarkCount,
        string TitlePath,
        DirectoryReadError? OpenError,
        DirectoryReadError? RefreshError,
        PaneSort Sort,
        bool HasParent,
        bool ParentSelected,
        bool ParentHighlight,
        bool IsFilterActive,
        bool FilterFocused,
        bool FilterInHeader,
        bool IsLoading,
        string FilterQuery,
        int FilterMatchCount,
        int Top,
        int? Highlight)
    {
        public bool TitleChanged(Snapshot other) =>
            !ReferenceEquals(Pane, other.Pane) ||
            TitlePath != other.TitlePath ||
            OpenError != other.OpenError ||
            RefreshError != other.RefreshError ||
            Sort != other.Sort ||
            MarkCount != other.MarkCount ||
            HiddenMarkCount != other.HiddenMarkCount ||
            IsFilterActive != other.IsFilterActive ||
            FilterInHeader != other.FilterInHeader ||
            (FilterInHeader && (IsLoading != other.IsLoading || FilterQuery != other.FilterQuery || FilterMatchCount != other.FilterMatchCount));

        public bool SameVisibleWindow(Snapshot other) =>
            ReferenceEquals(Pane, other.Pane) &&
            Top == other.Top &&
            ContentVersion == other.ContentVersion &&
            ViewVersion == other.ViewVersion &&
            HasParent == other.HasParent &&
            IsFilterActive == other.IsFilterActive &&
            ReferenceEquals(Listing, other.Listing);
    }

    public void Draw(DirectoryPane pane, Rectangle bounds, bool active, bool full)
    {
        if (bounds.Width < MinPaneWidth)
        {
            _previous = default;
            return;
        }

        var expectedRows = Math.Max(0, bounds.Height - 1);
        var current = CaptureSnapshot(pane, bounds, active, expectedRows);
        var paneChanged = !ReferenceEquals(pane, _previous.Pane);
        var boundsChanged = bounds != _previous.Bounds;
        var resetRows = full ||
                        paneChanged ||
                        boundsChanged ||
                        current.HasParent != _previous.HasParent ||
                        current.IsFilterActive != _previous.IsFilterActive ||
                        _canvas.RowCapacity != expectedRows;
        if (!resetRows && current == _previous)
            return;

        using var _ = _canvas.BeginDraw(bounds, resetRows, clearRows: resetRows && !full);

        if (bounds.Width >= MinTitleWidth && (full || boundsChanged || current.TitleChanged(_previous)))
        {
            var retryKeyText = current.IsFilterActive ? filterRetryKeyText : paneRetryKeyText;
            var header = DirectoryPaneFormatter.Header(pane, bounds.Width, retryKeyText, current.FilterInHeader);
            _canvas.DrawHeader(bounds, header, redrawBorder: !full);
        }

        if (_canvas.RowCapacity > 0)
            DrawRows(pane, bounds, current, resetRows);

        _previous = current;
    }

    private static Snapshot CaptureSnapshot(DirectoryPane pane, Rectangle bounds, bool active, int expectedRows) =>
        new(
            pane,
            bounds,
            pane.VisibleListing,
            pane.ContentVersion,
            pane.ViewVersion,
            pane.MarkVersion,
            pane.MarkCount,
            pane.HiddenMarkCount,
            pane.LoadingPath ?? pane.Path,
            pane.OpenError,
            pane.RefreshError,
            pane.Sort,
            pane.HasParent,
            pane.IsParentSelected,
            active && pane.IsParentSelected,
            pane.IsFilterActive,
            active && pane.IsFilterActive,
            pane.IsFilterActive && expectedRows == 1,
            pane.LoadingPath is not null,
            pane.FilterQuery,
            pane.FilterMatchCount,
            pane.Top,
            active ? pane.Cursor : null);

    private void DrawRows(DirectoryPane pane, Rectangle bounds, Snapshot current, bool resetRows)
    {
        var layout = PaneColumnLayout.Create(bounds.Width);
        var timeZone = layout.ShowDate ? TimeZoneInfo.Local : null;
        var cachedUtcMinute = long.MinValue;
        var cachedDate = "";

        if (current.IsFilterActive && _canvas.RowCapacity == 1)
        {
            if (current.FilterMatchCount > 0 && current.Listing is { Error: null } && pane.Cursor is int cursorIndex)
                DrawEntry(pane, bounds, layout, timeZone, ref cachedUtcMinute, ref cachedDate, cursorIndex, row: 0, selected: current.FilterFocused);
            else if (DirectoryPaneFormatter.Status(pane) is { } status)
                _canvas.DrawRow(bounds, row: 0, TerminalText.Clip(status, bounds.Width - 1), highlighted: false);
            else
                _canvas.ClearRowsFrom(bounds, 0);
            return;
        }

        var singleRowWithParent = _canvas.RowCapacity == 1 && current.HasParent;
        if (singleRowWithParent)
        {
            if (current.ParentSelected || pane.EntryCount == 0)
                DrawParentRow(bounds, layout, selected: current.ParentHighlight);
            else
                DrawEntry(pane, bounds, layout, timeZone, ref cachedUtcMinute, ref cachedDate, pane.Top, row: 0, selected: pane.Top == current.Highlight);
            return;
        }

        var entryStartRow = current.IsFilterActive || current.HasParent ? 1 : 0;
        var entryCapacity = Math.Max(0, _canvas.RowCapacity - entryStartRow);
        if (!resetRows && current.SameVisibleWindow(_previous))
        {
            if (current.IsFilterActive && current.FilterFocused != _previous.FilterFocused)
                DrawFilterBar(bounds, current, includeNoMatchesLabel: entryCapacity == 0);
            else if (current.HasParent && current.ParentHighlight != _previous.ParentHighlight)
                DrawParentRow(bounds, layout, selected: current.ParentHighlight);

            if (current.MarkVersion == _previous.MarkVersion)
            {
                MoveHighlight(pane, bounds, layout, timeZone, ref cachedUtcMinute, ref cachedDate, entryStartRow, _previous.Highlight, current.Highlight);
                return;
            }

            if (current.MarkVersion == _previous.MarkVersion + 1 && pane.LastSingleToggledRow is int toggledIndex)
            {
                var visibleEnd = pane.Top + entryCapacity;
                if (toggledIndex >= pane.Top && toggledIndex < visibleEnd)
                    DrawEntry(pane, bounds, layout, timeZone, ref cachedUtcMinute, ref cachedDate, toggledIndex, entryStartRow + (toggledIndex - pane.Top), selected: toggledIndex == current.Highlight);

                if (_previous.Highlight is int oldIndex && oldIndex != toggledIndex && oldIndex != current.Highlight)
                    DrawEntry(pane, bounds, layout, timeZone, ref cachedUtcMinute, ref cachedDate, oldIndex, entryStartRow + (oldIndex - pane.Top), selected: false);
                if (current.Highlight is int nextIndex && nextIndex != toggledIndex && nextIndex != _previous.Highlight)
                    DrawEntry(pane, bounds, layout, timeZone, ref cachedUtcMinute, ref cachedDate, nextIndex, entryStartRow + (nextIndex - pane.Top), selected: true);
                return;
            }

            // Mass mark/clear or coalesced changes: redraw only visible entry rows.
            var visible = Math.Min(entryCapacity, pane.EntryCount - pane.Top);
            for (var i = 0; i < visible; i++)
            {
                var index = pane.Top + i;
                DrawEntry(pane, bounds, layout, timeZone, ref cachedUtcMinute, ref cachedDate, index, entryStartRow + i, selected: index == current.Highlight);
            }

            return;
        }

        if (current.IsFilterActive)
            DrawFilterBar(bounds, current, includeNoMatchesLabel: entryCapacity == 0);
        else if (current.HasParent && (resetRows || current.ParentHighlight != _previous.ParentHighlight))
            DrawParentRow(bounds, layout, selected: current.ParentHighlight);

        var visibleCount = Math.Min(entryCapacity, pane.EntryCount - pane.Top);
        for (var i = 0; i < visibleCount; i++)
        {
            var index = pane.Top + i;
            DrawEntry(pane, bounds, layout, timeZone, ref cachedUtcMinute, ref cachedDate, index, entryStartRow + i, selected: index == current.Highlight);
        }

        _canvas.ClearRowsFrom(bounds, entryStartRow + visibleCount);

        if (DirectoryPaneFormatter.Status(pane) is { } message && entryStartRow < _canvas.RowCapacity)
        {
            var text = TerminalText.Clip(message, bounds.Width - 1);
            _canvas.DrawRow(bounds, row: entryStartRow, text, highlighted: false);
        }
    }

    private void DrawFilterBar(Rectangle bounds, Snapshot current, bool includeNoMatchesLabel)
    {
        var text = DirectoryPaneFormatter.FormatFilterBar(
            current.FilterQuery,
            current.FilterMatchCount,
            Math.Max(0, bounds.Width - 1),
            includeNoMatchesLabel,
            isLoading: current.IsLoading);
        _canvas.DrawFilterBar(bounds, text, active: current.FilterFocused);
    }

    private void MoveHighlight(
        DirectoryPane pane,
        Rectangle bounds,
        PaneColumnLayout layout,
        TimeZoneInfo? timeZone,
        ref long cachedUtcMinute,
        ref string cachedDate,
        int entryStartRow,
        int? previous,
        int? current)
    {
        if (previous == current)
            return;

        if (previous is int oldIndex)
            DrawEntry(pane, bounds, layout, timeZone, ref cachedUtcMinute, ref cachedDate, oldIndex, entryStartRow + (oldIndex - pane.Top), selected: false);
        if (current is int nextIndex)
            DrawEntry(pane, bounds, layout, timeZone, ref cachedUtcMinute, ref cachedDate, nextIndex, entryStartRow + (nextIndex - pane.Top), selected: true);
    }

    private void DrawParentRow(Rectangle bounds, PaneColumnLayout layout, bool selected)
    {
        var name = TerminalText.Clip(ParentLabel, layout.NameWidth);
        var parts = new PaneRowParts("", name, "", "", "", "");
        var nameAttribute = selected ? theme.Cursor : theme.Directory;
        _canvas.DrawEntryRow(bounds, row: 0, layout, parts, nameAttribute, selected);
    }

    private void DrawEntry(
        DirectoryPane pane,
        Rectangle bounds,
        PaneColumnLayout layout,
        TimeZoneInfo? timeZone,
        ref long cachedUtcMinute,
        ref string cachedDate,
        int index,
        int row,
        bool selected)
    {
        if ((uint)row >= (uint)_canvas.RowCapacity)
            return;

        var entry = pane.EntryAt(index);
        var isContext = pane.IsContextEntry(index);
        var parts = DirectoryPaneFormatter.FormatRowParts(entry, layout, timeZone, ref cachedUtcMinute, ref cachedDate, pane.IsMarked(entry));
        var nameAttribute = selected
            ? theme.Cursor
            : isContext
                ? theme.ContextDirectory
                : theme.GetEntryAttribute(entry.Entry);
        _canvas.DrawEntryRow(bounds, row, layout, parts, nameAttribute, selected, dimmed: isContext);
    }
}

using System.Drawing;
using Paelyx.Twyx.Application.Navigation;
using Terminal.Gui.ViewBase;

namespace Paelyx.Twyx.Terminal.Rendering;

internal sealed class DirectoryPaneRenderer(View view, DirectoryPane pane, TerminalTheme theme)
{
    private const int MinPaneWidth = 2;
    private const int MinTitleWidth = 5;
    private const int TitlePaddingWidth = 4;

    private readonly PaneCanvas _canvas = new(view, theme);
    private Snapshot _previous;

    private readonly record struct Snapshot(
        DirectoryListing? Listing,
        long ContentVersion,
        string TitlePath,
        DirectoryReadError? OpenError,
        DirectoryReadError? RefreshError,
        int Top,
        int? Highlight)
    {
        public bool TitleChanged(Snapshot other) =>
            TitlePath != other.TitlePath || OpenError != other.OpenError || RefreshError != other.RefreshError;

        public bool SameVisibleWindow(Snapshot other) =>
            Top == other.Top &&
            ContentVersion == other.ContentVersion &&
            ReferenceEquals(Listing, other.Listing);
    }

    public void Draw(Rectangle bounds, bool active, bool full)
    {
        if (bounds.Width < MinPaneWidth)
            return;

        var current = CaptureSnapshot(active);
        if (!full && current == _previous)
            return;

        using var _ = _canvas.BeginDraw(bounds, resetRows: full);

        if (bounds.Width >= MinTitleWidth && (full || current.TitleChanged(_previous)))
        {
            var title = DirectoryPaneFormatter.Title(pane, bounds.Width - TitlePaddingWidth);
            _canvas.DrawTitle(bounds, title, redrawBorder: !full);
        }

        if (_canvas.RowCapacity > 0)
            DrawRows(bounds, current, full);

        _previous = current;
    }

    private Snapshot CaptureSnapshot(bool active) =>
        new(
            pane.VisibleListing,
            pane.ContentVersion,
            pane.LoadingPath ?? pane.Path,
            pane.OpenError,
            pane.RefreshError,
            pane.Top,
            active ? pane.Cursor : null);

    private void DrawRows(Rectangle bounds, Snapshot current, bool full)
    {
        if (!full && current.SameVisibleWindow(_previous))
        {
            MoveHighlight(bounds, _previous.Highlight, current.Highlight);
            return;
        }

        var visibleCount = Math.Min(_canvas.RowCapacity, pane.EntryCount - pane.Top);
        for (var row = 0; row < visibleCount; row++)
        {
            var index = pane.Top + row;
            DrawEntry(bounds, index, selected: index == current.Highlight);
        }

        _canvas.ClearRowsFrom(bounds, visibleCount);

        if (DirectoryPaneFormatter.Status(pane) is { } message)
        {
            var text = TerminalText.Clip(message, bounds.Width - 1);
            _canvas.DrawRow(bounds, row: 0, text, highlighted: false);
        }
    }

    private void MoveHighlight(Rectangle bounds, int? previous, int? current)
    {
        if (previous == current)
            return;

        if (previous is int oldIndex)
            DrawEntry(bounds, oldIndex, selected: false);
        if (current is int nextIndex)
            DrawEntry(bounds, nextIndex, selected: true);
    }

    private void DrawEntry(Rectangle bounds, int index, bool selected)
    {
        var row = index - pane.Top;
        if ((uint)row >= (uint)_canvas.RowCapacity)
            return;

        var text = DirectoryPaneFormatter.Entry(pane.EntryAt(index), bounds.Width, selected);
        _canvas.DrawRow(bounds, row, text, selected);
    }
}

using System.Drawing;
using System.Text;
using Paelyx.Twyx.Application.Navigation;
using Terminal.Gui.Drawing;
using Terminal.Gui.Text;
using Terminal.Gui.ViewBase;

namespace Paelyx.Twyx.Terminal;

internal sealed class DirectoryPaneRenderer(View view, DirectoryPane pane, TerminalTheme theme)
{
    private readonly record struct Snapshot(
        DirectoryListing? Listing, string TitlePath, DirectoryReadError? OpenError, int Top, int? Highlight);

    private Snapshot _previous;
    private int[] _occupied = [];

    public void Draw(int x, int width, bool active, bool full)
    {
        if (width < 2)
            return;

        var current = new Snapshot(pane.VisibleListing, pane.LoadingPath ?? pane.Path, pane.OpenError,
            pane.Top, active ? pane.Cursor : null);
        if (!full && current == _previous)
            return;

        // Terminal.Gui marks the cell after a glyph dirty too. Keep this inside the pane.
        var clip = view.GetClip();
        var bounds = view.ViewportToScreen(new Rectangle(x, 0, width, view.Viewport.Height - 1));
        var paneClip = clip?.Clone() ?? new Region(bounds);
        paneClip.Intersect(bounds);
        view.SetClip(paneClip);
        try
        {
            if (width >= 5 && (full || current.TitlePath != _previous.TitlePath || current.OpenError != _previous.OpenError))
                DrawTitle(x, width, full);

            if (full)
                _occupied = new int[view.Viewport.Height - 2];
            if (_occupied.Length > 0)
                DrawRows(x, width, current, full);

            _previous = current;
        }
        finally
        {
            view.SetClip(clip);
        }
    }

    private void DrawTitle(int x, int width, bool full)
    {
        if (!full)
        {
            view.SetAttribute(theme.Frame);
            view.AddStr(x, 0, new string('─', width));
        }

        view.SetAttribute(theme.Title);
        view.AddStr(x + 1, 0, $" {Title(pane, width - 4)} ");
    }

    private void DrawRows(int x, int width, Snapshot current, bool full)
    {
        if (!full && current.Top == _previous.Top && ReferenceEquals(current.Listing, _previous.Listing))
        {
            if (current.Highlight == _previous.Highlight)
                return;
            if (_previous.Highlight is int old)
                DrawEntry(x, width, old, selected: false);
            if (current.Highlight is int next)
                DrawEntry(x, width, next, selected: true);
            return;
        }

        var count = Math.Min(_occupied.Length, pane.EntryCount - pane.Top);
        for (var i = 0; i < count; i++)
        {
            var index = pane.Top + i;
            DrawEntry(x, width, index, index == current.Highlight);
        }
        for (var i = count; i < _occupied.Length; i++)
            ClearRow(x, i);

        if (Status(pane) is { } message)
        {
            var text = Clip(message, width - 1);
            view.SetAttribute(theme.Text);
            view.AddStr(x + 1, 1, text);
            _occupied[0] = 1 + Columns(text);
        }
    }

    private void DrawEntry(int x, int width, int index, bool selected)
    {
        var row = index - pane.Top;
        ClearRow(x, row);
        var text = FormatEntry(pane.EntryAt(index).Entry, width, selected);
        view.SetAttribute(selected ? theme.Cursor : theme.Text);
        view.AddStr(selected ? x : x + 1, row + 1, text);
        _occupied[row] = selected ? width : 1 + Columns(text);
    }

    private void ClearRow(int x, int row)
    {
        if (_occupied[row] == 0)
            return;

        // Clear before writing: the second cell of a new wide glyph must also be blank.
        view.SetAttribute(theme.Text);
        view.FillRect(new(x, row + 1, _occupied[row], 1), default(Rune));
        _occupied[row] = 0;
    }

    internal static string Title(DirectoryPane pane, int width) =>
        pane.OpenError is { } error
            ? Clip(ErrorMessage(error), width)
            : Clip(pane.LoadingPath ?? pane.Path, width, keepEnd: true);

    internal static string? Status(DirectoryPane pane) => pane switch
    {
        { LoadingPath: not null } => "Loading…",
        { ReadError: { } error } => ErrorMessage(error),
        { EntryCount: 0 } => "Directory is empty",
        _ => null
    };

    internal static string FormatEntry(DirectoryEntry entry, int width, bool selected)
    {
        var suffix = entry.IsDirectory ? "\\" : "";
        var name = Clip(entry.Name, width - 1 - suffix.Length) + suffix;
        return selected ? " " + name + new string(' ', width - 1 - Columns(name)) : name;
    }

    private static string ErrorMessage(DirectoryReadError error) =>
        error == DirectoryReadError.AccessDenied ? "Access denied" : "Could not read directory";

    private static int Columns(string text) =>
        text.AsSpan().ContainsAnyExceptInRange(' ', '~') ? text.GetColumns() : text.Length;

    private static string Clip(string text, int width, bool keepEnd = false)
    {
        if (width <= 0)
            return "";

        if (Columns(text) <= width)
            return text;

        var graphemes = GraphemeHelper.GetGraphemes(text);
        var length = 0;
        var remaining = width - 1;
        foreach (var grapheme in keepEnd ? graphemes.Reverse() : graphemes)
        {
            remaining -= grapheme.GetColumns();
            if (remaining < 0)
                break;
            length += grapheme.Length;
        }

        return keepEnd ? "…" + text[^length..] : text[..length] + "…";
    }
}

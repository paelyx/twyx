using Paelyx.Twyx.Application.Navigation;
using Terminal.Gui.Drawing;
using Terminal.Gui.Text;
using Terminal.Gui.ViewBase;

namespace Paelyx.Twyx.Terminal;

internal static class DirectoryPaneRenderer
{
    public static void Draw(View view, int x, int width, DirectoryPane pane, bool active)
    {
        if (width < 2)
            return;

        if (width >= 5)
        {
            view.SetAttributeForRole(VisualRole.HotNormal);
            view.AddStr(x + 1, 0, $" {Title(pane, width - 4)} ");
        }

        var rows = view.Viewport.Height - 2;
        if (rows <= 0)
            return;

        view.SetAttributeForRole(VisualRole.Normal);

        if (Status(pane) is { } message)
        {
            view.AddStr(x + 1, 1, Clip(message, width - 1));
            return;
        }

        var count = Math.Min(rows, pane.EntryCount - pane.Top);
        for (var i = 0; i < count; i++)
        {
            var index = pane.Top + i;
            var entry = pane.EntryAt(index).Entry;
            var selected = active && index == pane.Cursor;
            if (selected)
                view.SetAttributeForRole(VisualRole.Active);

            view.AddStr(selected ? x : x + 1, i + 1, FormatEntry(entry, width, selected));

            if (selected)
                view.SetAttributeForRole(VisualRole.Normal);
        }
    }

    internal static string Title(DirectoryPane pane, int width) =>
        pane.OpenError is { } error
            ? Clip(ErrorMessage(error), width)
            : Clip(pane.LoadingPath ?? pane.Path, width, keepEnd: true);

    internal static string? Status(DirectoryPane pane) => pane switch
    {
        { LoadingPath: not null } => "Loading…",
        { Listing.Error: { } error } => ErrorMessage(error),
        { EntryCount: 0 } => "Directory is empty",
        _ => null
    };

    internal static string FormatEntry(DirectoryEntry entry, int width, bool selected)
    {
        var suffix = entry.IsDirectory ? "\\" : "";
        var name = Clip(entry.Name, width - 1 - suffix.Length) + suffix;
        return selected ? " " + name + new string(' ', width - 1 - name.GetColumns()) : name;
    }

    private static string ErrorMessage(DirectoryReadError error) =>
        error == DirectoryReadError.AccessDenied ? "Access denied" : "Could not read directory";

    private static string Clip(string text, int width, bool keepEnd = false)
    {
        if (width <= 0)
            return "";

        if (text.GetColumns() <= width)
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

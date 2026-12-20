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
            var title = pane.OpenError is { } error ? ErrorMessage(error) : pane.LoadingPath ?? pane.Path;
            view.SetAttributeForRole(VisualRole.HotNormal);
            view.AddStr(x + 1, 0, $" {Clip(title, width - 4, keepEnd: pane.OpenError is null)} ");
        }

        var rows = view.Viewport.Height - 2;
        if (rows <= 0)
            return;

        view.SetAttributeForRole(VisualRole.Normal);

        var listing = pane.LoadingPath is null ? pane.Listing : null;
        if (listing is null || pane.EntryCount == 0)
        {
            var message = listing switch
            {
                null => "Loading…",
                { Error: { } error } => ErrorMessage(error),
                _ => "Directory is empty"
            };
            view.AddStr(x + 1, 1, Clip(message, width - 1));
            return;
        }

        var count = Math.Min(rows, pane.EntryCount - pane.Top);
        for (var i = 0; i < count; i++)
        {
            var index = pane.Top + i;
            var entry = pane.EntryAt(index).Entry;
            var suffix = entry.IsDirectory ? "\\" : "";
            var name = Clip(entry.Name, width - 1 - suffix.Length) + suffix;

            if (active && index == pane.Cursor)
            {
                view.SetAttributeForRole(VisualRole.Active);
                view.AddStr(x, i + 1, " " + name + new string(' ', width - 1 - name.GetColumns()));
                view.SetAttributeForRole(VisualRole.Normal);
            }
            else
                view.AddStr(x + 1, i + 1, name);
        }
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

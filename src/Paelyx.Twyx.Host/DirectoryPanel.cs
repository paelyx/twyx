using Terminal.Gui.Drawing;
using Terminal.Gui.Text;
using Terminal.Gui.ViewBase;

namespace Paelyx.Twyx.Host;

internal static class DirectoryPanel
{
    public static void Draw(View view, int x, int width, string path, DirectoryListing? listing)
    {
        if (width < 2)
            return;

        if (width >= 5)
        {
            view.SetAttributeForRole(VisualRole.HotNormal);
            view.AddStr(x + 1, 0, $" {Clip(path, width - 4, keepEnd: true)} ");
        }

        var rows = view.Viewport.Height - 2;
        if (rows <= 0)
            return;

        view.SetAttributeForRole(VisualRole.Normal);
        if (listing is null || listing.Entries.IsEmpty)
        {
            var message = listing is null ? "Loading…" : listing.Error ?? "Directory is empty";
            view.AddStr(x + 1, 1, Clip(message, width - 1));
            return;
        }

        var count = Math.Min(rows, listing.Entries.Length);
        for (var i = 0; i < count; i++)
        {
            var entry = listing.Entries[i];
            var suffix = entry.IsDirectory ? "\\" : "";
            view.AddStr(x + 1, i + 1, Clip(entry.Name, width - 1 - suffix.Length) + suffix);
        }
    }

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

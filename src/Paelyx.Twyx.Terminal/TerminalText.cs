using Terminal.Gui.Drawing;
using Terminal.Gui.Text;

namespace Paelyx.Twyx.Terminal;

internal static class TerminalText
{
    public static int MeasureColumns(string text) =>
        text.AsSpan().ContainsAnyExceptInRange(' ', '~') ? text.GetColumns() : text.Length;

    public static string Clip(string text, int maxColumns, bool keepEnd = false)
    {
        if (maxColumns <= 0)
            return "";

        if (MeasureColumns(text) <= maxColumns)
            return text;

        var graphemes = GraphemeHelper.GetGraphemes(text);
        var length = 0;
        var remaining = maxColumns - 1;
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

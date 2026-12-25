using Terminal.Gui.Drawing;
using Terminal.Gui.Text;

namespace Paelyx.Twyx.Terminal.Rendering;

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

    public static List<string> Wrap(string message, int maxColumns)
    {
        var result = new List<string>();
        foreach (var rawLine in message.Replace("\r\n", "\n").Split('\n'))
        {
            if (rawLine.Length == 0)
            {
                result.Add("");
                continue;
            }

            if (MeasureColumns(rawLine) <= maxColumns)
            {
                result.Add(rawLine);
                continue;
            }

            var graphemes = GraphemeHelper.GetGraphemes(rawLine);
            var current = "";
            var cols = 0;
            foreach (var g in graphemes)
            {
                var gCols = g.GetColumns();
                if (cols > 0 && cols + gCols > maxColumns)
                {
                    result.Add(current);
                    current = g;
                    cols = gCols;
                }
                else
                {
                    current += g;
                    cols += gCols;
                }
            }

            if (current.Length > 0)
                result.Add(current);
        }

        return result;
    }
}

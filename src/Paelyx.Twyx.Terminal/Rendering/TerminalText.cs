using Terminal.Gui.Drawing;
using Terminal.Gui.Text;

namespace Paelyx.Twyx.Terminal.Rendering;

internal static class TerminalText
{
    public static int MeasureColumns(string text) =>
        text.AsSpan().ContainsAnyExceptInRange(' ', '~') ? text.GetColumns() : text.Length;

    public static int LastGraphemeColumns(string text)
    {
        if (text.Length == 0)
            return 0;

        var lastWidth = 0;
        foreach (var grapheme in GraphemeHelper.GetGraphemes(text))
            lastWidth = grapheme.GetColumns();
        return lastWidth;
    }

    public static string Clip(string text, int maxColumns, bool keepEnd = false)
    {
        if (maxColumns <= 0)
            return "";

        if (!text.AsSpan().ContainsAnyExceptInRange(' ', '~'))
        {
            if (text.Length <= maxColumns)
                return text;

            var count = maxColumns - 1;
            return keepEnd ? "…" + text[^count..] : text[..count] + "…";
        }

        if (text.GetColumns() <= maxColumns)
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
        foreach (var range in message.AsSpan().Split('\n'))
        {
            var line = message[range];
            AppendWrappedLine(result, line.EndsWith('\r') ? line[..^1] : line, maxColumns);
        }

        return result;
    }

    public static void AppendWrappedLine(List<string> result, string line, int maxColumns)
    {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(maxColumns);
        if (line.Length == 0)
        {
            result.Add("");
            return;
        }

        if (!line.AsSpan().ContainsAnyExceptInRange(' ', '~'))
        {
            for (var i = 0; i < line.Length; i += maxColumns)
                result.Add(line.Substring(i, Math.Min(maxColumns, line.Length - i)));
            return;
        }

        var start = 0;
        var end = 0;
        var columns = 0;
        foreach (var grapheme in GraphemeHelper.GetGraphemes(line))
        {
            var width = grapheme.GetColumns();
            if (columns > 0 && columns + width > maxColumns)
            {
                result.Add(line[start..end]);
                start = end;
                columns = 0;
            }

            end += grapheme.Length;
            columns += width;
        }

        result.Add(line[start..]);
    }
}

using Terminal.Gui.Drawing;
using Attribute = Terminal.Gui.Drawing.Attribute;

namespace Paelyx.Twyx.Terminal.Rendering;

// A temporary overlay for the output pass. Terminal.Gui retains its original
// cells for clipping, hit testing, partial redraws and modal window restoration.
internal readonly record struct CursorEdges(CursorHighlight Position, Cell Left, Cell Right, bool Masked)
{
    private const string LeftCap = "\uE0B6";
    private const string RightCap = "\uE0B4";
    private static readonly string? PaneLeft = LoadMask("EdgeLeft.png");
    private static readonly string? PaneRight = LoadMask("EdgeRight.png");
    private static readonly string? DialogLeft = LoadMask("DialogEdgeLeft.png");
    private static readonly string? DialogRight = LoadMask("DialogEdgeRight.png");

    public static HighlightStyle Resolve(string? program, string? style, string? windowsTerminalSession = null) =>
        style?.ToLowerInvariant() switch
    {
        "powerline" when TerminalText.MeasureColumns(LeftCap) == 1 && TerminalText.MeasureColumns(RightCap) == 1
            => HighlightStyle.Powerline,
        // Windows Terminal can inherit TERM_PROGRAM from its launching shell.
        null or "" when program == "WezTerm" && string.IsNullOrEmpty(windowsTerminalSession) => HighlightStyle.WezTerm,
        _ => HighlightStyle.Plain
    };

    public static CursorEdges? Apply(Cell[,] cells, CursorHighlight p, HighlightStyle style)
    {
        if (style == HighlightStyle.Plain || p.Left < 0 || p.Right >= cells.GetLength(1) ||
            p.Right - p.Left < 2 || (uint)p.Row >= (uint)cells.GetLength(0))
            return null;

        ref var left = ref cells[p.Row, p.Left];
        ref var right = ref cells[p.Row, p.Right];
        var masked = style == HighlightStyle.WezTerm;
        if (masked && (p.Dialog ? DialogLeft is null || DialogRight is null : PaneLeft is null || PaneRight is null))
            return null;

        var fill = TerminalTheme.Default.Cursor;
        if (p.Dialog)
        {
            if (left.Grapheme != " " || right.Grapheme != " " ||
                p.Left > 0 && cells[p.Row, p.Left - 1].Grapheme is { Length: > 0 } previous &&
                    TerminalText.MeasureColumns(previous) > 1 ||
                left.Attribute?.Background != DialogTheme.Text.Background ||
                right.Attribute?.Background != DialogTheme.Text.Background ||
                cells[p.Row, p.Left + 1].Attribute?.Background != fill.Background ||
                cells[p.Row, p.Right - 1].Attribute?.Background != fill.Background)
                return null;
        }
        else if (p.Drive)
        {
            if (left.Grapheme != "‹" || right.Grapheme != "›")
                return null;
            fill = TerminalTheme.Default.ActiveDrive;
        }
        else if (left.Attribute != fill || right.Attribute != fill || right.Grapheme != " " ||
                 !(left.Grapheme == " " || masked && left.Grapheme == "*"))
            return null;

        var original = new CursorEdges(p, left, right, masked);
        if (!masked)
        {
            var cap = new Attribute(fill.Background, p.Dialog ? DialogTheme.Text.Background : TerminalTheme.Default.Text.Background);
            left = new(cap, Grapheme: LeftCap);
            right = new(cap, Grapheme: RightCap);
        }
        else if (p.Drive || p.Dialog)
        {
            left = right = new(fill, Grapheme: " ");
        }

        return original;
    }

    public void Restore(Cell[,] cells)
    {
        cells[Position.Row, Position.Left] = Left with { IsDirty = false };
        cells[Position.Row, Position.Right] = Right with { IsDirty = false };
    }

    public string Overlay()
    {
        var p = Position;
        var row = p.Row + 1;
        var left = p.Dialog ? DialogLeft : PaneLeft;
        var right = p.Dialog ? DialogRight : PaneRight;
        return string.Create(System.Globalization.CultureInfo.InvariantCulture,
            $"\e7\e[{row};{p.Left + 1}H{left}\e[{row};{p.Right + 1}H{right}\e8");
    }

    // Revi's 10 x 22 transparent corners, radius 5 px, tinted for each surface.
    private static string? LoadMask(string name)
    {
        using var stream = typeof(CursorEdges).Assembly.GetManifestResourceStream(typeof(CursorEdges), name);
        if (stream is null)
            return null;
        var bytes = new byte[stream.Length];
        stream.ReadExactly(bytes);
        return $"\e]1337;File=inline=1;width=1;height=1;preserveAspectRatio=0:{Convert.ToBase64String(bytes)}\a";
    }
}

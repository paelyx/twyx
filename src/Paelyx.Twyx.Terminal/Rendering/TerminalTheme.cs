using Attribute = Terminal.Gui.Drawing.Attribute;

namespace Paelyx.Twyx.Terminal.Rendering;

internal sealed record TerminalTheme(Attribute Text, Attribute Frame, Attribute Title, Attribute Cursor)
{
    public Attribute Accent => new(Cursor.Background, Text.Background);

    public static TerminalTheme Default { get; } = new(
        Text: new("#e5e1ff", "#10131a"),
        Frame: new("#a9a0ff", "#10131a"),
        Title: new("#a9a0ff", "#10131a"),
        Cursor: new("#10131a", "#f4e3a1"));
}

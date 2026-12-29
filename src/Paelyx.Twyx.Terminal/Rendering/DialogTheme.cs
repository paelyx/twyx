using Terminal.Gui.Drawing;
using Attribute = Terminal.Gui.Drawing.Attribute;

namespace Paelyx.Twyx.Terminal.Rendering;

internal static class DialogTheme
{
    private static readonly Color Background = new(0x21, 0x1E, 0x1D);
    private static readonly TerminalTheme Pane = TerminalTheme.Default;

    public static readonly Attribute Text = new(Pane.Text.Foreground, Background);
    public static readonly Attribute Muted = new(Pane.Title.Foreground, Background);
    public static readonly Attribute Frame = new(new Color(0x65, 0x5F, 0x59), Background);
    public static readonly Attribute Title = new(Pane.Cursor.Background, Background);
    public static readonly Attribute Primary = new(Pane.Text.Background, Pane.Cursor.Background);
    public static readonly Attribute ButtonFocus = new(Primary.Foreground, Primary.Background, TextStyle.Underline);
    public static readonly Attribute Placeholder = new(new Color(0x99, 0x8D, 0x7E), Pane.Text.Background);

    public static readonly Scheme Window = new()
    {
        Normal = Text,
        HotNormal = Muted,
        Focus = Pane.Cursor,
        HotFocus = Pane.Cursor,
        Active = Pane.Cursor,
        Editable = Pane.Text,
        Highlight = Pane.Cursor
    };

    public static readonly Scheme Border = new() { Normal = Title, Focus = Title };
    public static readonly Scheme Caption = new() { Normal = Title };
    public static readonly Scheme Help = new() { Normal = Muted };
    public static readonly Scheme Input = Window with { Normal = Pane.Text, Focus = Pane.Text, ReadOnly = Pane.Text };
    public static readonly Scheme List = Window with { Active = Text };
    public static readonly Scheme Match = new() { Normal = Text };
    public static readonly Scheme SelectedMatch = new() { Normal = Pane.Cursor };

    // Hover must not look like keyboard focus, especially for destructive actions.
    public static readonly Scheme Button = new()
    {
        Normal = Text,
        HotNormal = Text,
        Focus = ButtonFocus,
        HotFocus = ButtonFocus,
        Active = ButtonFocus,
        HotActive = ButtonFocus,
        Highlight = Title with { Style = TextStyle.Italic },
        Disabled = Muted
    };

    public static readonly Scheme PrimaryButton = Button with
    {
        Normal = Primary,
        HotNormal = Primary,
        Highlight = Primary with { Style = TextStyle.Italic }
    };
}

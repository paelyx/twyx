using Terminal.Gui.Drawing;
using Terminal.Gui.Views;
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

    public static void StyleButton(Button button, TextField? submitField)
    {
        var normal = new Scheme { Normal = Text, HotNormal = Text, Focus = ButtonFocus, HotFocus = ButtonFocus };
        button.SetScheme(normal);
        if (submitField is null)
            return;

        // Show what Enter will do without changing the dialog's default command.
        var primary = normal with { Normal = Primary, HotNormal = Primary };
        submitField.HasFocusChanged += (_, _) =>
        {
            button.SetScheme(submitField.HasFocus ? primary : normal);
            button.SetNeedsDraw();
        };
    }
}

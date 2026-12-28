using Paelyx.Twyx.Terminal.Rendering;
using Terminal.Gui.Drawing;
using Terminal.Gui.ViewBase;
using Terminal.Gui.Views;
using Attribute = Terminal.Gui.Drawing.Attribute;

namespace Paelyx.Twyx.Terminal.Dialogs;

internal sealed class PlaceholderTextField : TextField
{
    public string Placeholder { get; set; } = "";

    protected override bool OnDrawingContent(DrawContext? context)
    {
        var result = base.OnDrawingContent(context);
        if (string.IsNullOrEmpty(Text) && !string.IsNullOrEmpty(Placeholder) && Viewport.Width > 0)
        {
            var clipped = TerminalText.Clip(Placeholder, Viewport.Width);
            SetAttribute(new Attribute(new Color(0x99, 0x8D, 0x7E), TerminalTheme.Default.Text.Background));
            AddStr(0, 0, clipped);
        }

        return result;
    }
}

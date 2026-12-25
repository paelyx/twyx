using Attribute = Terminal.Gui.Drawing.Attribute;
using Terminal.Gui.ViewBase;
using Terminal.Gui.Views;

namespace Paelyx.Twyx.Terminal;

internal sealed class PlaceholderTextField : TextField
{
    public string Placeholder { get; set; } = "";

    protected override bool OnDrawingContent(DrawContext? context)
    {
        var result = base.OnDrawingContent(context);
        if (string.IsNullOrEmpty(Text) && !string.IsNullOrEmpty(Placeholder) && Viewport.Width > 0)
        {
            var clipped = TerminalText.Clip(Placeholder, Viewport.Width);
            SetAttribute(new Attribute("#7c7a96", "#10131a"));
            AddStr(0, 0, clipped);
        }

        return result;
    }
}

using Paelyx.Twyx.Terminal.Rendering;
using Terminal.Gui.App;
using Terminal.Gui.Views;

namespace Paelyx.Twyx.Terminal.Dialogs;

internal sealed class MessageDialog : TwyxDialog
{
    private MessageDialog(string title, IReadOnlyList<string> wrappedLines, int width, int height)
        : base(title, width, height)
    {
        var okButton = new Button { Text = "OK", IsDefault = true };
        okButton.Accepting += (_, args) =>
        {
            args.Handled = true;
            App?.RequestStop();
        };

        AddMessage(wrappedLines, height);
        AddButton(okButton);

        IsRunningChanged += (_, args) =>
        {
            if (args.Value)
                okButton.SetFocus();
        };
    }

    public static void Show(IApplication app, string title, string message, IReadOnlyList<string>? paths = null)
    {
        var width = ComputeWidth(app, preferredMax: 78, minWidth: 24);
        var innerWidth = Math.Max(10, width - 6);
        var lines = TerminalText.Wrap(message, innerWidth);
        if (paths is not null)
        {
            foreach (var path in paths)
                TerminalText.AppendWrappedLine(lines, path, innerWidth);
        }

        var height = ComputeHeight(app, lines.Count);

        using var dialog = new MessageDialog(title, lines, width, height);
        app.Run(dialog);
    }
}

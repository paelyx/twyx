using System.Collections.ObjectModel;
using Paelyx.Twyx.Terminal.Rendering;
using Terminal.Gui.App;
using Terminal.Gui.ViewBase;
using Terminal.Gui.Views;

namespace Paelyx.Twyx.Terminal.Dialogs;

internal sealed class MessageDialog : TwyxDialog
{
    private MessageDialog(string title, IReadOnlyList<string> wrappedLines, int width, int height)
        : base(title, width, height)
    {
        var listView = new ListView
        {
            X = 1,
            Y = 1,
            Width = Dim.Fill(1),
            Height = Dim.Fill(2),
            CanFocus = wrappedLines.Count > Math.Max(1, height - 5)
        };
        listView.SetSource(new ObservableCollection<string>(wrappedLines));

        var okButton = new Button { Text = "OK", IsDefault = true };
        okButton.Accepting += (_, args) =>
        {
            args.Handled = true;
            App?.RequestStop();
        };

        Add(listView);
        AddButton(okButton);

        IsRunningChanged += (_, args) =>
        {
            if (args.Value)
                okButton.SetFocus();
        };
    }

    public static void Show(IApplication app, string title, string message)
    {
        var width = ComputeWidth(app, preferredMax: 78, minWidth: 24);
        var innerWidth = Math.Max(10, width - 6);
        var lines = TerminalText.Wrap(message, innerWidth);
        var height = ComputeHeight(app, lines.Count);

        using var dialog = new MessageDialog(title, lines, width, height);
        app.Run(dialog);
    }
}

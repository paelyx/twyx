using System.Collections.ObjectModel;
using Terminal.Gui.App;
using Terminal.Gui.Drawing;
using Terminal.Gui.Text;
using Terminal.Gui.ViewBase;
using Terminal.Gui.Views;

namespace Paelyx.Twyx.Terminal;

internal sealed class MessageDialog : TwyxDialog
{
    private MessageDialog(string title, string message, int width, int height)
        : base(title, width, height)
    {
        var innerWidth = Math.Max(10, width - 6);
        var wrapped = WrapMessage(message, innerWidth);
        var listView = new ListView
        {
            X = 1,
            Y = 1,
            Width = Dim.Fill(1),
            Height = Dim.Fill(2),
            CanFocus = wrapped.Count > Math.Max(1, height - 5)
        };
        listView.SetSource(new ObservableCollection<string>(wrapped));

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
        var screen = app.Driver?.Screen ?? new System.Drawing.Rectangle(0, 0, 80, 24);
        var width = Math.Clamp(Math.Min(78, screen.Width - 4), 24, Math.Max(24, screen.Width));
        var innerWidth = Math.Max(10, width - 6);
        var lines = WrapMessage(message, innerWidth);
        var height = Math.Clamp(lines.Count + 6, 8, Math.Max(8, screen.Height - 2));

        using var dialog = new MessageDialog(title, message, width, height);
        app.Run(dialog);
    }

    internal static List<string> WrapMessage(string message, int maxColumns)
    {
        var result = new List<string>();
        foreach (var rawLine in message.Replace("\r\n", "\n").Split('\n'))
        {
            if (rawLine.Length == 0)
            {
                result.Add("");
                continue;
            }

            if (TerminalText.MeasureColumns(rawLine) <= maxColumns)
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

using Paelyx.Twyx.Terminal.Rendering;
using Terminal.Gui.App;
using Terminal.Gui.ViewBase;
using Terminal.Gui.Views;

namespace Paelyx.Twyx.Terminal.Dialogs;

internal sealed class ConfirmDialog : TwyxDialog
{
    private bool _confirmed;

    private ConfirmDialog(
        string title,
        IReadOnlyList<string> wrappedLines,
        string confirmLabel,
        string cancelLabel,
        bool defaultToCancel,
        int width,
        int height)
        : base(title, width, height)
    {
        var label = new Label
        {
            X = 1,
            Y = 1,
            Width = Dim.Fill(1),
            Height = Dim.Fill(2),
            Text = string.Join('\n', wrappedLines)
        };

        var confirmButton = new Button { Text = confirmLabel, IsDefault = !defaultToCancel };
        var cancelButton = new Button { Text = cancelLabel, IsDefault = defaultToCancel };

        confirmButton.Accepting += (_, args) =>
        {
            args.Handled = true;
            _confirmed = true;
            App?.RequestStop();
        };

        cancelButton.Accepting += (_, args) =>
        {
            args.Handled = true;
            _confirmed = false;
            App?.RequestStop();
        };

        Add(label);
        if (defaultToCancel)
        {
            AddButton(cancelButton);
            AddButton(confirmButton);
        }
        else
        {
            AddButton(confirmButton);
            AddButton(cancelButton);
        }

        IsRunningChanged += (_, args) =>
        {
            if (args.Value)
                (defaultToCancel ? cancelButton : confirmButton).SetFocus();
        };
    }

    public static bool Show(
        IApplication app,
        string title,
        string message,
        string confirmLabel,
        string cancelLabel = "Cancel",
        bool defaultToCancel = true)
    {
        var width = ComputeWidth(app, preferredMax: 74, minWidth: 28);
        var innerWidth = Math.Max(10, width - 6);
        var lines = TerminalText.Wrap(message, innerWidth);
        var height = ComputeHeight(app, lines.Count);

        using var dialog = new ConfirmDialog(title, lines, confirmLabel, cancelLabel, defaultToCancel, width, height);
        app.Run(dialog);
        return dialog._confirmed;
    }
}

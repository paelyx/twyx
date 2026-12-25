using Terminal.Gui.App;
using Terminal.Gui.ViewBase;
using Terminal.Gui.Views;

namespace Paelyx.Twyx.Terminal;

internal sealed class ConfirmDialog : TwyxDialog
{
    private bool _confirmed;

    private ConfirmDialog(
        string title,
        string message,
        string confirmLabel,
        string cancelLabel,
        bool defaultToCancel,
        int width,
        int height)
        : base(title, width, height)
    {
        var innerWidth = Math.Max(10, width - 6);
        var wrapped = MessageDialog.WrapMessage(message, innerWidth);
        var label = new Label
        {
            X = 1,
            Y = 1,
            Width = Dim.Fill(1),
            Height = Dim.Fill(2),
            Text = string.Join('\n', wrapped)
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
        var screen = app.Driver?.Screen ?? new System.Drawing.Rectangle(0, 0, 80, 24);
        var width = Math.Clamp(Math.Min(74, screen.Width - 4), 28, Math.Max(28, screen.Width));
        var innerWidth = Math.Max(10, width - 6);
        var lines = MessageDialog.WrapMessage(message, innerWidth);
        var height = Math.Clamp(lines.Count + 6, 8, Math.Max(8, screen.Height - 2));

        using var dialog = new ConfirmDialog(title, message, confirmLabel, cancelLabel, defaultToCancel, width, height);
        app.Run(dialog);
        return dialog._confirmed;
    }
}

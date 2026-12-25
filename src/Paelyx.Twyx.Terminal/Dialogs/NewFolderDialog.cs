using Terminal.Gui.App;
using Terminal.Gui.ViewBase;
using Terminal.Gui.Views;

namespace Paelyx.Twyx.Terminal.Dialogs;

internal sealed class NewFolderDialog : NamePromptDialog
{
    internal NewFolderDialog(
        string parentPath,
        string? initialText = null,
        string? initialError = null,
        int width = 66)
        : base(
            "New folder",
            "Create",
            parentPath,
            new TextField
            {
                X = 1,
                Y = 3,
                Width = Dim.Fill(1),
                Text = initialText ?? ""
            },
            initialError,
            width)
    {
    }

    public static string? Show(
        IApplication app,
        string parentPath,
        string? initialText = null,
        string? initialError = null)
    {
        var width = ComputeWidth(app, preferredMax: 70, minWidth: 28);
        using var dialog = new NewFolderDialog(parentPath, initialText, initialError, width);
        app.Run(dialog);
        return dialog.SubmittedName;
    }
}

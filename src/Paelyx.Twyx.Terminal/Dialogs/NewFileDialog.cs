using Terminal.Gui.App;

namespace Paelyx.Twyx.Terminal.Dialogs;

internal sealed class NewFileDialog : NamePromptDialog
{
    internal NewFileDialog(
        string parentPath,
        string? initialText = null,
        string? initialError = null,
        int width = 66)
        : base(
            "New file",
            "Create",
            parentPath,
            new PlaceholderTextField
            {
                Placeholder = "New file.txt",
                Text = initialText ?? ""
            },
            initialError,
            width)
    {
    }

    internal new PlaceholderTextField InputField => (PlaceholderTextField)base.InputField;

    public static string? Show(
        IApplication app,
        string parentPath,
        string? initialText = null,
        string? initialError = null)
    {
        var width = ComputeWidth(app, preferredMax: 70, minWidth: 28);
        using var dialog = new NewFileDialog(parentPath, initialText, initialError, width);
        app.Run(dialog);
        return dialog.SubmittedName;
    }
}

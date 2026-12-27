using Paelyx.Twyx.Terminal.Input;
using Paelyx.Twyx.Terminal.Settings;
using Terminal.Gui.App;

namespace Paelyx.Twyx.Terminal.Dialogs;

internal sealed class NewFileDialog : NamePromptDialog
{
    internal NewFileDialog(
        string parentPath,
        TerminalSettings settings,
        string? initialText = null,
        string? initialError = null,
        int width = 66,
        IReadOnlySet<FileCommand>? availableCommands = null)
        : base(
            "New file",
            "Create",
            parentPath,
            new PlaceholderTextField
            {
                Placeholder = "New file.txt",
                Text = initialText ?? ""
            },
            settings,
            initialError,
            width,
            availableCommands)
    {
    }

    internal new PlaceholderTextField InputField => (PlaceholderTextField)base.InputField;

    public static string? Show(
        IApplication app,
        string parentPath,
        TerminalSettings settings,
        string? initialText = null,
        string? initialError = null,
        IReadOnlySet<FileCommand>? availableCommands = null)
    {
        var width = ComputeWidth(app, preferredMax: 70, minWidth: 28);
        using var dialog = new NewFileDialog(parentPath, settings, initialText, initialError, width, availableCommands);
        app.Run(dialog);
        return dialog.SubmittedName;
    }
}

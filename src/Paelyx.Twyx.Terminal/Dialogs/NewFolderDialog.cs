using Paelyx.Twyx.Terminal.Input;
using Paelyx.Twyx.Terminal.Settings;
using Terminal.Gui.App;
using Terminal.Gui.Views;

namespace Paelyx.Twyx.Terminal.Dialogs;

internal sealed class NewFolderDialog : NamePromptDialog
{
    internal NewFolderDialog(
        string parentPath,
        TerminalSettings settings,
        string? initialText = null,
        string? initialError = null,
        int width = 66,
        IReadOnlySet<FileCommand>? availableCommands = null)
        : base(
            "New folder",
            "Create",
            parentPath,
            new TextField
            {
                Text = initialText ?? ""
            },
            settings,
            initialError,
            width,
            availableCommands)
    {
    }

    public static string? Show(
        IApplication app,
        string parentPath,
        TerminalSettings settings,
        string? initialText = null,
        string? initialError = null,
        IReadOnlySet<FileCommand>? availableCommands = null)
    {
        var width = ComputeWidth(app, preferredMax: 70, minWidth: 28);
        using var dialog = new NewFolderDialog(parentPath, settings, initialText, initialError, width, availableCommands);
        app.Run(dialog);
        return dialog.SubmittedName;
    }
}

using Paelyx.Twyx.Application.Operations.Validation;
using Terminal.Gui.App;
using Terminal.Gui.Drawing;
using Terminal.Gui.ViewBase;
using Terminal.Gui.Views;

namespace Paelyx.Twyx.Terminal.Dialogs;

internal sealed class RenameDialog : NamePromptDialog
{
    private readonly string _originalName;
    private readonly bool _isDirectory;
    private readonly bool _hasInitialText;

    internal RenameDialog(
        string parentPath,
        string originalName,
        bool isDirectory,
        string? initialText = null,
        string? initialError = null,
        int width = 66)
        : base(
            "Rename",
            "Rename",
            parentPath,
            new TextField
            {
                X = 1,
                Y = 3,
                Width = Dim.Fill(1),
                Text = initialText ?? originalName
            },
            initialError,
            width)
    {
        _originalName = originalName;
        _isDirectory = isDirectory;
        _hasInitialText = initialText is not null;
    }

    internal static int ComputeInitialSelectionGraphemes(string name, bool isDirectory)
    {
        var stemChars = RenameSelection.GetStemLengthInChars(name, isDirectory);
        return stemChars == 0 ? 0 : GraphemeHelper.GetGraphemes(name[..stemChars]).Count();
    }

    protected override void ConfigureInitialSelection(TextField input)
    {
        if (!_hasInitialText)
        {
            input.SelectedStart = 0;
            input.InsertionPoint = ComputeInitialSelectionGraphemes(_originalName, _isDirectory);
            return;
        }

        base.ConfigureInitialSelection(input);
    }

    protected override bool TryHandlePreValidation(string value, out bool shouldClose)
    {
        if (string.Equals(value, _originalName, StringComparison.Ordinal))
        {
            shouldClose = true;
            return true;
        }

        shouldClose = false;
        return false;
    }

    public static string? Show(
        IApplication app,
        string parentPath,
        string originalName,
        bool isDirectory,
        string? initialText = null,
        string? initialError = null)
    {
        var width = ComputeWidth(app, preferredMax: 70, minWidth: 28);
        using var dialog = new RenameDialog(parentPath, originalName, isDirectory, initialText, initialError, width);
        app.Run(dialog);
        return dialog.SubmittedName;
    }
}

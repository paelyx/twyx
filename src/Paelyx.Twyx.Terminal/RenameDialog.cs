using Paelyx.Twyx.Application.Operations;
using Terminal.Gui.App;
using Terminal.Gui.Drawing;
using Terminal.Gui.Drivers;
using Terminal.Gui.Input;
using Terminal.Gui.ViewBase;
using Terminal.Gui.Views;

namespace Paelyx.Twyx.Terminal;

internal sealed class RenameDialog : TwyxDialog
{
    private readonly string _originalName;
    private readonly TextField _input;
    private readonly Label _errorLabel;

    public string? SubmittedName { get; private set; }

    internal RenameDialog(
        string parentPath,
        string originalName,
        bool isDirectory,
        string? initialText = null,
        string? initialError = null,
        int width = 66)
        : base("Rename", width, 10)
    {
        _originalName = originalName;
        var currentText = initialText ?? originalName;

        var pathLabel = new Label
        {
            X = 1,
            Y = 1,
            Width = Dim.Fill(1),
            Text = TerminalText.Clip(parentPath, Math.Max(10, width - 6), keepEnd: true)
        };

        _input = new TextField
        {
            X = 1,
            Y = 3,
            Width = Dim.Fill(1),
            Text = currentText
        };

        _errorLabel = new Label
        {
            X = 1,
            Y = 5,
            Width = Dim.Fill(1),
            Text = initialError ?? ""
        };

        var renameButton = new Button { Text = "Rename", IsDefault = true };
        var cancelButton = new Button { Text = "Cancel" };

        renameButton.Accepting += (_, args) =>
        {
            args.Handled = true;
            TrySubmit();
        };

        cancelButton.Accepting += (_, args) =>
        {
            args.Handled = true;
            SubmittedName = null;
            App?.RequestStop();
        };

        _input.KeyDown += (_, key) =>
        {
            if (key.KeyCode == KeyCode.Enter && !key.IsCtrl && !key.IsAlt && !key.IsShift)
            {
                key.Handled = true;
                TrySubmit();
            }
        };

        Add(pathLabel, _input, _errorLabel);
        AddButton(renameButton);
        AddButton(cancelButton);

        IsRunningChanged += (_, args) =>
        {
            if (!args.Value)
                return;

            _input.SetFocus();
            if (initialText is null)
            {
                var stemGraphemes = ComputeInitialSelectionGraphemes(originalName, isDirectory);
                _input.SelectedStart = 0;
                _input.InsertionPoint = stemGraphemes;
            }
            else
            {
                var totalGraphemes = GraphemeHelper.GetGraphemes(currentText).Count();
                _input.SelectedStart = -1;
                _input.InsertionPoint = totalGraphemes;
            }
        };
    }

    internal TextField InputField => _input;
    internal string ErrorText => _errorLabel.Text;

    internal static int ComputeInitialSelectionGraphemes(string name, bool isDirectory)
    {
        var stemChars = RenameSelection.GetStemLengthInChars(name, isDirectory);
        return stemChars == 0 ? 0 : GraphemeHelper.GetGraphemes(name[..stemChars]).Count();
    }

    private void TrySubmit()
    {
        var value = _input.Text ?? "";
        if (string.Equals(value, _originalName, StringComparison.Ordinal))
        {
            SubmittedName = null;
            App?.RequestStop();
            return;
        }

        if (EntryNameValidator.ValidateSingleName(value) is { } error)
        {
            _errorLabel.Text = OperationProgressFormatter.FormatValidationError(error);
            _input.SetFocus();
            return;
        }

        SubmittedName = value;
        App?.RequestStop();
    }

    public static string? Show(
        IApplication app,
        string parentPath,
        string originalName,
        bool isDirectory,
        string? initialText = null,
        string? initialError = null)
    {
        var screen = app.Driver?.Screen ?? new System.Drawing.Rectangle(0, 0, 80, 24);
        var width = Math.Clamp(Math.Min(70, screen.Width - 4), 28, Math.Max(28, screen.Width));

        using var dialog = new RenameDialog(parentPath, originalName, isDirectory, initialText, initialError, width);
        app.Run(dialog);
        return dialog.SubmittedName;
    }
}

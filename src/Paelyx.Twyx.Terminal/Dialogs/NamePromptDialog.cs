using Paelyx.Twyx.Application.Operations.Validation;
using Paelyx.Twyx.Terminal.Operations;
using Terminal.Gui.Drawing;
using Terminal.Gui.Drivers;
using Terminal.Gui.ViewBase;
using Terminal.Gui.Views;

namespace Paelyx.Twyx.Terminal.Dialogs;

internal abstract class NamePromptDialog : TwyxDialog
{
    private readonly TextField _input;
    private readonly Label _errorLabel;

    public string? SubmittedName { get; private set; }

    protected NamePromptDialog(
        string title,
        string submitLabel,
        string parentPath,
        TextField input,
        string? initialError,
        int width)
        : base(title, width, 12)
    {
        _input = input;
        FullPathPreview = parentPath;

        var pathLabel = new Label
        {
            HotKeySpecifier = new System.Text.Rune(0xffff),
            X = 1,
            Y = 1,
            Width = Dim.Fill(1),
            Text = FormatPathPreview(parentPath, width - 6)
        };

        _errorLabel = new Label
        {
            HotKeySpecifier = new System.Text.Rune(0xffff),
            X = 1,
            Y = 5,
            Width = Dim.Fill(1),
            Text = initialError ?? ""
        };

        var submitButton = new Button { Text = submitLabel, IsDefault = true };
        var cancelButton = new Button { Text = "Cancel" };

        submitButton.Accepting += (_, args) =>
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
        AddButton(submitButton);
        AddButton(cancelButton);

        IsRunningChanged += (_, args) =>
        {
            if (!args.Value)
                return;

            _input.SetFocus();
            ConfigureInitialSelection(_input);
        };
    }

    internal TextField InputField => _input;
    internal string ErrorText => _errorLabel.Text;

    protected virtual void ConfigureInitialSelection(TextField input)
    {
        var text = input.Text ?? "";
        if (text.Length > 0)
        {
            input.SelectedStart = -1;
            input.InsertionPoint = GraphemeHelper.GetGraphemes(text).Count();
        }
    }

    protected virtual bool TryHandlePreValidation(string value, out bool shouldClose)
    {
        if (value.Length == 0)
        {
            shouldClose = false;
            return true;
        }

        shouldClose = false;
        return false;
    }

    private void TrySubmit()
    {
        var value = _input.Text ?? "";
        if (TryHandlePreValidation(value, out var shouldClose))
        {
            if (shouldClose)
            {
                SubmittedName = null;
                App?.RequestStop();
            }
            else
            {
                _input.SetFocus();
            }

            return;
        }

        if (EntryNameValidator.ValidateSingleName(value) is { } error)
        {
            _errorLabel.Text = OperationMessageFormatter.FormatValidationError(error);
            _input.SetFocus();
            return;
        }

        SubmittedName = value;
        App?.RequestStop();
    }
}

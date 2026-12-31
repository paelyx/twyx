using Paelyx.Twyx.Application.Operations.Validation;
using Paelyx.Twyx.Terminal.Input;
using Paelyx.Twyx.Terminal.Operations;
using Paelyx.Twyx.Terminal.Settings;
using Terminal.Gui.Drawing;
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
        TerminalSettings settings,
        string? initialError,
        int width,
        IReadOnlySet<FileCommand>? availableCommands = null)
        : base(title, width, 12, settings, availableCommands)
    {
        _input = input;
        ConfigureTextField(_input);
        FullPathPreview = parentPath;

        var pathLabel = new Label { HotKeySpecifier = new System.Text.Rune(0xffff) };
        var pathWidth = AddField("Folder:", 1, pathLabel);
        pathLabel.Text = FormatPathPreview(parentPath, pathWidth);
        AddField("Name:", 3, _input);

        _errorLabel = new Label
        {
            HotKeySpecifier = new System.Text.Rune(0xffff),
            X = 1,
            Y = 5,
            Width = Dim.Fill(1),
            Text = initialError ?? ""
        };

        var submitButton = new Button { Text = submitLabel };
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
            RequestClose();
        };

        Add(_errorLabel);
        AddActionButton(submitButton, _input);
        AddActionButton(cancelButton);

        IsRunningChanged += (_, args) =>
        {
            if (!args.Value)
                return;

            _input.SetFocus();
            ConfigureInitialSelection(_input);
        };
    }

    internal TextField InputField => _input;
    internal string ErrorText
    {
        get => _errorLabel.Text;
        private protected set => _errorLabel.Text = value;
    }

    protected override bool OnFieldSubmitRequested()
    {
        TrySubmit();
        return true;
    }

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
                RequestClose();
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
        RequestClose();
    }
}

using Paelyx.Twyx.Application.Operations;
using Terminal.Gui.App;
using Terminal.Gui.Drawing;
using Terminal.Gui.Drivers;
using Terminal.Gui.Input;
using Terminal.Gui.ViewBase;
using Terminal.Gui.Views;

namespace Paelyx.Twyx.Terminal;

internal sealed class NewFileDialog : TwyxDialog
{
    private readonly PlaceholderTextField _input;
    private readonly Label _errorLabel;

    public string? SubmittedName { get; private set; }

    internal NewFileDialog(
        string parentPath,
        string? initialText = null,
        string? initialError = null,
        int width = 66)
        : base("New file", width, 10)
    {
        var pathLabel = new Label
        {
            X = 1,
            Y = 1,
            Width = Dim.Fill(1),
            Text = TerminalText.Clip(parentPath, Math.Max(10, width - 6), keepEnd: true)
        };

        _input = new PlaceholderTextField
        {
            X = 1,
            Y = 3,
            Width = Dim.Fill(1),
            Placeholder = "New file.txt",
            Text = initialText ?? ""
        };

        _errorLabel = new Label
        {
            X = 1,
            Y = 5,
            Width = Dim.Fill(1),
            Text = initialError ?? ""
        };

        var createButton = new Button { Text = "Create", IsDefault = true };
        var cancelButton = new Button { Text = "Cancel" };

        createButton.Accepting += (_, args) =>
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
        AddButton(createButton);
        AddButton(cancelButton);

        IsRunningChanged += (_, args) =>
        {
            if (!args.Value)
                return;

            _input.SetFocus();
            if (!string.IsNullOrEmpty(initialText))
            {
                _input.SelectedStart = -1;
                _input.InsertionPoint = GraphemeHelper.GetGraphemes(initialText).Count();
            }
        };
    }

    internal PlaceholderTextField InputField => _input;
    internal string ErrorText => _errorLabel.Text;

    private void TrySubmit()
    {
        var value = _input.Text ?? "";
        if (value.Length == 0)
        {
            _input.SetFocus();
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
        string? initialText = null,
        string? initialError = null)
    {
        var screen = app.Driver?.Screen ?? new System.Drawing.Rectangle(0, 0, 80, 24);
        var width = Math.Clamp(Math.Min(70, screen.Width - 4), 28, Math.Max(28, screen.Width));

        using var dialog = new NewFileDialog(parentPath, initialText, initialError, width);
        app.Run(dialog);
        return dialog.SubmittedName;
    }
}

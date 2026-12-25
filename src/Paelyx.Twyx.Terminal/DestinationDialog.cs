using Paelyx.Twyx.Application.Navigation;
using Paelyx.Twyx.Application.Operations;
using Terminal.Gui.App;
using Terminal.Gui.Drawing;
using Terminal.Gui.Drivers;
using Terminal.Gui.Input;
using Terminal.Gui.ViewBase;
using Terminal.Gui.Views;

namespace Paelyx.Twyx.Terminal;

internal sealed class DestinationDialog : TwyxDialog
{
    private readonly string _sourcePath;
    private readonly string _baseDirectory;
    private readonly Func<string, PathProbeKind> _probe;
    private readonly int _innerWidth;
    private readonly TextField _input;
    private readonly Label _previewLabel;
    private readonly Label _errorLabel;

    public string? ResolvedDestination { get; private set; }

    internal DestinationDialog(
        string title,
        string actionLabel,
        string sourcePath,
        string baseDirectory,
        Func<string, PathProbeKind> probe,
        int width = 72)
        : base(title, width, 12)
    {
        _sourcePath = sourcePath;
        _baseDirectory = baseDirectory;
        _probe = probe;
        _innerWidth = Math.Max(16, width - 6);

        var sourceName = Path.GetFileName(Path.TrimEndingDirectorySeparator(sourcePath));
        var defaultDest = Path.Combine(PathComparison.Normalize(baseDirectory), sourceName);

        var sourceLabel = new Label
        {
            X = 1,
            Y = 1,
            Width = Dim.Fill(1),
            Text = "From: " + TerminalText.Clip(sourcePath, Math.Max(10, _innerWidth - 6), keepEnd: true)
        };

        var destCaption = new Label
        {
            X = 1,
            Y = 3,
            Text = "To:"
        };

        _input = new TextField
        {
            X = 5,
            Y = 3,
            Width = Dim.Fill(1),
            Text = defaultDest
        };

        _previewLabel = new Label
        {
            X = 1,
            Y = 5,
            Width = Dim.Fill(1),
            Text = ""
        };

        _errorLabel = new Label
        {
            X = 1,
            Y = 7,
            Width = Dim.Fill(1),
            Text = ""
        };

        var confirmButton = new Button { Text = actionLabel, IsDefault = true };
        var cancelButton = new Button { Text = "Cancel" };

        confirmButton.Accepting += (_, args) =>
        {
            args.Handled = true;
            TrySubmit();
        };

        cancelButton.Accepting += (_, args) =>
        {
            args.Handled = true;
            ResolvedDestination = null;
            App?.RequestStop();
        };

        _input.TextChanged += (_, _) => UpdatePreview();
        _input.KeyDown += (_, key) =>
        {
            if (key.KeyCode == KeyCode.Enter && !key.IsCtrl && !key.IsAlt && !key.IsShift)
            {
                key.Handled = true;
                TrySubmit();
            }
        };

        Add(sourceLabel, destCaption, _input, _previewLabel, _errorLabel);
        AddButton(confirmButton);
        AddButton(cancelButton);

        UpdatePreview();

        IsRunningChanged += (_, args) =>
        {
            if (!args.Value)
                return;

            _input.SetFocus();
            var graphemes = GraphemeHelper.GetGraphemes(_input.Text).Count();
            _input.SelectedStart = -1;
            _input.InsertionPoint = graphemes;
        };
    }

    internal TextField InputField => _input;
    internal string PreviewText => _previewLabel.Text;
    internal string ErrorText => _errorLabel.Text;

    private void UpdatePreview()
    {
        var resolution = DestinationPathResolver.Resolve(_sourcePath, _baseDirectory, _input.Text, _probe);
        if (resolution.ResolvedPath is not null)
        {
            _previewLabel.Text = "Target: " + TerminalText.Clip(resolution.ResolvedPath, Math.Max(10, _innerWidth - 8), keepEnd: true);
        }
        else
        {
            _previewLabel.Text = "";
        }

        _errorLabel.Text = resolution.IsValid
            ? ""
            : TerminalText.Clip(resolution.ErrorDetail ?? "Invalid destination", _innerWidth);
    }

    private void TrySubmit()
    {
        var resolution = DestinationPathResolver.Resolve(_sourcePath, _baseDirectory, _input.Text, _probe);
        if (!resolution.IsValid || resolution.ResolvedPath is null)
        {
            UpdatePreview();
            _input.SetFocus();
            return;
        }

        ResolvedDestination = resolution.ResolvedPath;
        App?.RequestStop();
    }

    public static string? Show(
        IApplication app,
        string title,
        string actionLabel,
        string sourcePath,
        string baseDirectory,
        Func<string, PathProbeKind> probe)
    {
        var screen = app.Driver?.Screen ?? new System.Drawing.Rectangle(0, 0, 80, 24);
        var width = Math.Clamp(Math.Min(76, screen.Width - 4), 32, Math.Max(32, screen.Width));

        using var dialog = new DestinationDialog(title, actionLabel, sourcePath, baseDirectory, probe, width);
        app.Run(dialog);
        return dialog.ResolvedDestination;
    }
}

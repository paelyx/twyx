using Paelyx.Twyx.Application.Navigation;
using Paelyx.Twyx.Terminal.Input;
using Paelyx.Twyx.Terminal.Rendering;
using Paelyx.Twyx.Terminal.Settings;
using Terminal.Gui.App;
using Terminal.Gui.Drawing;
using Terminal.Gui.Drivers;
using Terminal.Gui.Input;
using Terminal.Gui.ViewBase;
using Terminal.Gui.Views;

namespace Paelyx.Twyx.Terminal.Dialogs;

internal sealed class GoToPathDialog : TwyxDialog
{
    private readonly PathNavigation _navigation;
    private readonly Label[] _rows;
    private readonly Label _message;
    private readonly Label _help;
    private bool _closed;
    private string[] _matches = [];
    private string _prefix = "";
    private int _selected;
    private int _top;
    private bool _searching;
    private bool _completeOnArrival;
    private bool _completionRejected;
    private bool _submitting;

    internal TextField InputField { get; }
    internal string Message => _message.Text;
    internal string HelpText => _help.Text;
    internal override CursorHighlight? Highlight =>
        InputField.HasFocus && _selected < _matches.Length && (uint)(_selected - _top) < (uint)_rows.Length
            ? CursorHighlight.Around(_rows[_selected - _top])
            : null;

    internal GoToPathDialog(
        PathNavigation navigation,
        TerminalSettings settings,
        int width = 76,
        int rows = 7,
        IReadOnlySet<FileCommand>? availableCommands = null)
        : base("Go to path", width, rows + 7, settings, availableCommands)
    {
        _navigation = navigation;
        InputField = new TextField
        {
            X = 1,
            Y = 1,
            Width = Dim.Fill(1),
            Text = TerminalText.EditableOrEmpty(navigation.BasePath)
        };
        ConfigureTextField(InputField);
        Add(InputField);
        _message = AddLine(2);
        _message.SetScheme(DialogTheme.Caption);
        _rows = new Label[rows];
        for (var i = 0; i < rows; i++)
            _rows[i] = AddLine(3 + i);

        _help = AddLine(rows + 3);
        _help.SetScheme(DialogTheme.Help);
        UpdateHelp();

        InputField.KeyDown += (_, key) =>
        {
            if (_closed)
                key.Handled = true;
        };
        InputField.TextChanged += (_, _) => Search();
        IsRunningChanged += (_, args) =>
        {
            if (!args.Value)
            {
                StopNavigation();
                return;
            }

            InputField.SetFocus();
            if (InputField.Text.Length == 0 && navigation.BasePath.Length > 0)
            {
                _message.Text = "Enter a path. The current path contains invalid Unicode.";
                return;
            }
            InputField.SelectedStart = 0;
            InputField.InsertionPoint = GraphemeHelper.GetGraphemes(InputField.Text).Count();
            Search();
        };
    }

    private Label AddLine(int y)
    {
        var line = new Label
        {
            HotKeySpecifier = new System.Text.Rune(0xffff),
            X = 1,
            Y = y,
            Width = Dim.Fill(1),
            Height = 1
        };
        Add(line);
        return line;
    }

    protected override InputContext ResolveInputContext() => InputContext.GoToPath;

    protected override bool TryHandleBeforeDispatch(Key key)
    {
        if (_closed)
            return true;

        // Preserve native caret-to-start behavior when the entire path is initially selected.
        if (key.KeyCode == KeyCode.CursorLeft &&
            !key.IsCtrl && !key.IsAlt && !key.IsShift &&
            InputField.SelectedStart >= 0 &&
            InputField.SelectedText == InputField.Text)
        {
            InputField.SelectedStart = -1;
            InputField.InsertionPoint = 0;
            return true;
        }

        return false;
    }

    protected override bool TryHandleDialogAction(KeyAction action)
    {
        if (_closed)
            return true;

        switch (action)
        {
            case KeyAction.GoToPathPreviousMatch:
                MoveSelection(-1);
                return true;
            case KeyAction.GoToPathNextMatch:
                MoveSelection(1);
                return true;
            case KeyAction.GoToPathPageUp:
                MoveSelection(-_rows.Length);
                return true;
            case KeyAction.GoToPathPageDown:
                MoveSelection(_rows.Length);
                return true;
            case KeyAction.GoToPathComplete:
                if (_searching)
                    _completeOnArrival = true;
                else if (!_submitting)
                    TryComplete();
                return true;
            case KeyAction.GoToPathSubmit:
                if (!_submitting && !_completionRejected)
                    Submit();
                return true;
            default:
                return false;
        }
    }

    private void MoveSelection(int delta)
    {
        if (_matches.Length == 0)
            return;

        _selected = Math.Clamp(_selected + delta, 0, _matches.Length - 1);
        RenderMatches();
    }

    protected override void OnCancelRequested() => CloseDialog();

    private void CloseDialog()
    {
        StopNavigation();
        RequestClose();
    }

    private void StopNavigation()
    {
        if (_closed)
            return;

        _closed = true;
        _navigation.Dispose();
    }

    private void Search()
    {
        if (_closed)
            return;

        _message.Text = "";
        _submitting = false;
        _completionRejected = false;
        _completeOnArrival = false;
        _searching = true;
        if (_matches.Length > 0)
        {
            _matches = [];
            _top = _selected = 0;
            RenderMatches();
        }
        _ = _navigation.SuggestAsync(InputField.Text, TimeSpan.FromMilliseconds(75), (prefix, matches) =>
        {
            _searching = false;
            _prefix = prefix;
            _matches = matches;
            if (_completeOnArrival)
            {
                // Completing the text fires TextChanged, which resets the submit flag.
                var submit = _submitting;
                if (TryComplete() && submit)
                    Submit();
            }
            else if (matches.Length > 0)
                RenderMatches();
        });
    }

    private bool TryComplete()
    {
        if (_matches.Length == 0)
            return true;

        var path = TerminalText.EditableOrEmpty(_prefix + _matches[_selected] + "\\");
        if (path.Length == 0)
        {
            _submitting = false;
            _completeOnArrival = false;
            _completionRejected = true;
            _message.Text = "Cannot complete this name. Edit the path or choose another match.";
            RenderMatches();
            return false;
        }
        InputField.SelectedStart = -1;
        InputField.Text = path;
        InputField.InsertionPoint = GraphemeHelper.GetGraphemes(InputField.Text).Count();
        return true;
    }

    private void RenderMatches()
    {
        _top = Math.Clamp(_top, Math.Max(0, _selected - _rows.Length + 1), _selected);
        for (var i = 0; i < _rows.Length; i++)
        {
            var index = _top + i;
            var selected = index == _selected && index < _matches.Length;
            _rows[i].SetScheme(selected ? DialogTheme.SelectedMatch : DialogTheme.Match);
            _rows[i].Text = index < _matches.Length ? TerminalText.Clip(_matches[index], InnerWidth) : "";
        }

        UpdateHelp();
        SetNeedsDraw();
    }

    private void UpdateHelp()
    {
        var parts = new List<string>(6);
        var hasPages = _matches.Length > _rows.Length;
        if (hasPages)
            parts.Add($"{_selected + 1}/{_matches.Length}");

        if (Settings.ShowKeyHints)
        {
            var bindings = Settings.KeyBindings;
            if (hasPages)
            {
                var pageKeys = FormatPair(
                    bindings.GetPrimaryGesture(InputContext.GoToPath, KeyAction.GoToPathPageUp),
                    bindings.GetPrimaryGesture(InputContext.GoToPath, KeyAction.GoToPathPageDown),
                    "/");
                if (pageKeys is not null)
                    parts.Add(pageKeys);
            }

            var selectKeys = FormatPair(
                bindings.GetPrimaryGesture(InputContext.GoToPath, KeyAction.GoToPathPreviousMatch),
                bindings.GetPrimaryGesture(InputContext.GoToPath, KeyAction.GoToPathNextMatch),
                "/");
            if (selectKeys is not null)
                parts.Add($"{selectKeys} Select");

            if (bindings.GetPrimaryGesture(InputContext.GoToPath, KeyAction.GoToPathComplete) is { } complete)
                parts.Add($"{complete.Format()} Complete");

            if (bindings.GetPrimaryGesture(InputContext.GoToPath, KeyAction.GoToPathSubmit) is { } submit)
                parts.Add($"{submit.Format()} Go");

            if (bindings.GetPrimaryGesture(InputContext.GoToPath, KeyAction.DialogCancel) is { } cancel)
                parts.Add($"{cancel.Format()} Cancel");

            if (bindings.GetPrimaryGesture(InputContext.GoToPath, KeyAction.ShowKeybindings) is { } help)
                parts.Add($"{help.Format()} Help");
        }

        var text = string.Join("   ", parts);
        if (TerminalText.MeasureColumns(text) > InnerWidth)
            text = string.Join("  ", parts);
        _help.Text = TerminalText.Clip(text, InnerWidth);
    }

    private static string? FormatPair(KeyGesture? first, KeyGesture? second, string separator) =>
        (first, second) switch
        {
            ({ } a, { } b) => $"{a.Format()}{separator}{b.Format()}",
            ({ } a, null) => a.Format(),
            (null, { } b) => b.Format(),
            _ => null
        };

    private void Submit()
    {
        _submitting = true;
        _message.Text = "Checking…";
        if (_searching && _completeOnArrival)
            return;

        _searching = false;
        _completeOnArrival = false;
        _ = _navigation.SubmitAsync(InputField.Text, error =>
        {
            if (error is null)
            {
                CloseDialog();
                return;
            }

            _submitting = false;
            _message.Text = error switch
            {
                PathNavigationError.InvalidPath => "Invalid path.",
                PathNavigationError.NotFound => "Path not found.",
                PathNavigationError.AccessDenied => "Access denied.",
                PathNavigationError.PaneChanged => "Pane changed. Reopen Go to path.",
                _ => "Could not read directory."
            };
            SetNeedsDraw();
        });
    }

    public static void Show(
        IApplication app,
        NavigationSession session,
        TerminalSettings settings,
        IReadOnlySet<FileCommand>? availableCommands = null)
    {
        var width = ComputeWidth(app, preferredMax: 84, minWidth: 28);
        var rows = Math.Clamp((app.Driver?.Screen.Height ?? 24) - 9, 1, 7);
        using var navigation = session.TryBeginGoToPath();
        if (navigation is null)
            return;

        using var dialog = new GoToPathDialog(navigation, settings, width, rows, availableCommands);
        app.Run(dialog);
    }
}

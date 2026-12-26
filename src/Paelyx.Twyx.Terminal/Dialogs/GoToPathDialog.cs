using Paelyx.Twyx.Application.Navigation;
using Paelyx.Twyx.Terminal.Rendering;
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
    private readonly Scheme _selectedScheme = new() { Normal = TerminalTheme.Default.Cursor };
    private readonly Scheme _normalScheme = new() { Normal = TerminalTheme.Default.Text };
    private readonly Label _message;
    private string[] _matches = [];
    private string _prefix = "";
    private int _selected;
    private int _top;
    private bool _searching;
    private bool _completeOnArrival;
    private bool _submitting;

    internal TextField InputField { get; }
    internal string Message => _message.Text;

    internal GoToPathDialog(PathNavigation navigation, int width = 76, int rows = 7)
        : base("Go to path", width, rows + 7)
    {
        _navigation = navigation;
        InputField = new TextField { X = 1, Y = 1, Width = Dim.Fill(1), Text = navigation.BasePath };
        Add(InputField);
        _message = AddLine(2);
        _message.SetScheme(new Scheme { Normal = TerminalTheme.Default.Accent });
        _rows = new Label[rows];
        for (var i = 0; i < rows; i++)
            _rows[i] = AddLine(3 + i);

        var help = AddLine(rows + 3);
        help.Text = TerminalText.Clip("↑ ↓ Select    Tab Complete    Enter Go    Esc Cancel", InnerWidth);
        help.SetScheme(new Scheme { Normal = TerminalTheme.Default.Title });

        InputField.KeyDown += HandleKey;
        InputField.TextChanged += (_, _) => Search();
        IsRunningChanged += (_, args) =>
        {
            if (!args.Value)
            {
                _navigation.Dispose();
                return;
            }

            InputField.SetFocus();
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
            X = 1, Y = y, Width = Dim.Fill(1), Height = 1
        };
        Add(line);
        return line;
    }

    private void HandleKey(object? sender, Key key)
    {
        switch (key.KeyCode)
        {
            case KeyCode.CursorUp:
            case KeyCode.CursorDown:
                if (_matches.Length > 0)
                {
                    var delta = key.KeyCode == KeyCode.CursorUp ? -1 : 1;
                    _selected = Math.Clamp(_selected + delta, 0, _matches.Length - 1);
                    RenderMatches();
                }
                break;
            case KeyCode.Tab:
                if (_searching)
                    _completeOnArrival = true;
                else if (!_submitting)
                    Complete();
                break;
            case KeyCode.Enter:
                if (!_submitting)
                    Submit();
                break;
            case KeyCode.Esc:
                OnCancelRequested();
                break;
            default:
                return;
        }

        key.Handled = true;
    }

    protected override void OnCancelRequested()
    {
        _navigation.Dispose();
        base.OnCancelRequested();
    }

    private void Search()
    {
        _message.Text = "";
        _submitting = false;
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
                Complete();
            else if (matches.Length > 0)
                RenderMatches();
        });
    }

    private void Complete()
    {
        if (_matches.Length == 0)
            return;

        InputField.SelectedStart = -1;
        InputField.Text = _prefix + _matches[_selected] + "\\";
        InputField.InsertionPoint = GraphemeHelper.GetGraphemes(InputField.Text).Count();
    }

    private void RenderMatches()
    {
        _top = Math.Clamp(_top, Math.Max(0, _selected - _rows.Length + 1), _selected);
        for (var i = 0; i < _rows.Length; i++)
        {
            var index = _top + i;
            var selected = index == _selected && index < _matches.Length;
            _rows[i].SetScheme(selected ? _selectedScheme : _normalScheme);
            _rows[i].Text = index < _matches.Length ? TerminalText.Clip(_matches[index], InnerWidth) : "";
        }

        SetNeedsDraw();
    }

    private void Submit()
    {
        _submitting = true;
        _searching = false;
        _completeOnArrival = false;
        _message.Text = "Checking…";
        _ = _navigation.SubmitAsync(InputField.Text, error =>
        {
            _submitting = false;
            if (error is null)
            {
                App?.RequestStop();
                return;
            }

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

    public static void Show(IApplication app, NavigationSession session)
    {
        var width = ComputeWidth(app, preferredMax: 84, minWidth: 28);
        var rows = Math.Clamp((app.Driver?.Screen.Height ?? 24) - 9, 1, 7);
        using var navigation = session.BeginGoToPath();
        using var dialog = new GoToPathDialog(navigation, width, rows);
        app.Run(dialog);
    }
}

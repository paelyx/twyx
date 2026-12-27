using System.Collections.ObjectModel;
using Paelyx.Twyx.Terminal.Input;
using Paelyx.Twyx.Terminal.Settings;
using Terminal.Gui.App;
using Terminal.Gui.ViewBase;
using Terminal.Gui.Views;

namespace Paelyx.Twyx.Terminal.Dialogs;

internal sealed class KeybindingsHelpDialog : TwyxDialog
{
    private readonly ListView _list;
    private readonly Button _closeButton;
    private int _renderedWidth;

    protected override bool AllowHelpDialog => false;

    internal ListView ListView => _list;

    internal KeybindingsHelpDialog(
        TerminalSettings settings,
        IReadOnlySet<FileCommand> availableCommands,
        int width,
        int height)
        : base("Keyboard Shortcuts", width, height, settings, availableCommands)
    {
        var initialWidth = Math.Max(16, width - 6);
        _renderedWidth = initialWidth;
        var lines = KeybindingsHelpFormatter.BuildLines(settings.KeyBindings, availableCommands, initialWidth);

        _list = (ListView)AddMessage(lines, height, alwaysScrollable: true);

        _closeButton = new Button { Text = "Close" };
        _closeButton.Accepting += (_, args) =>
        {
            args.Handled = true;
            App?.RequestStop();
        };
        AddActionButton(_closeButton);

        ViewportChanged += (_, _) => RebuildLinesForWidth();

        IsRunningChanged += (_, args) =>
        {
            if (!args.Value)
                return;

            if (_list.Source is { Count: > 0 })
            {
                _list.SelectedItem = 0;
                _list.SetFocus();
            }
            else
            {
                _closeButton.SetFocus();
            }
        };
    }

    private void RebuildLinesForWidth()
    {
        var targetWidth = Math.Max(16, Viewport.Width - 2);
        if (targetWidth == _renderedWidth || targetWidth <= 0)
            return;

        var oldCount = _list.Source?.Count ?? 0;
        var oldSelected = _list.SelectedItem ?? 0;
        var lines = KeybindingsHelpFormatter.BuildLines(Settings.KeyBindings, AvailableCommands, targetWidth);
        _renderedWidth = targetWidth;
        _list.SetSource(new ObservableCollection<string>(lines));
        if (lines.Count > 0)
        {
            var nextSelected = oldCount > 1
                ? Math.Clamp((int)Math.Round((double)oldSelected * (lines.Count - 1) / (oldCount - 1)), 0, lines.Count - 1)
                : 0;
            _list.SelectedItem = nextSelected;
        }

        UpdateMessageCaptions(lines);
        SetNeedsDraw();
    }

    public static void Show(
        IApplication app,
        TerminalSettings settings,
        IReadOnlySet<FileCommand> availableCommands)
    {
        var screen = app.Driver?.Screen ?? new System.Drawing.Rectangle(0, 0, 80, 24);
        var width = ComputeWidth(app, preferredMax: 84, minWidth: 28);
        var height = Math.Clamp(screen.Height - 4, 10, Math.Max(10, screen.Height - 2));

        using var dialog = new KeybindingsHelpDialog(settings, availableCommands, width, height);
        app.Run(dialog);
    }
}

using System.Collections.ObjectModel;
using System.Drawing;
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
    private List<KeybindingsHelpLine> _lines;
    private int _renderedWidth;
    private IApplication? _subscribedApp;

    protected override bool AllowHelpDialog => false;

    internal ListView ListView => _list;
    internal Button CloseButton => _closeButton;

    internal KeybindingsHelpDialog(
        TerminalSettings settings,
        IReadOnlySet<FileCommand> availableCommands,
        int width,
        int height)
        : base("Keyboard Shortcuts", width, height, settings, availableCommands)
    {
        var initialWidth = Math.Max(8, width - 6);
        _renderedWidth = initialWidth;
        _lines = KeybindingsHelpFormatter.BuildEntries(settings.KeyBindings, availableCommands, initialWidth, settings.TypeToFilter);
        var texts = _lines.ConvertAll(static line => line.Text);

        _list = (ListView)AddMessage(texts, height, alwaysScrollable: true);

        _closeButton = new Button { Text = "Close" };
        _closeButton.Accepting += (_, args) =>
        {
            args.Handled = true;
            RequestClose();
        };
        AddActionButton(_closeButton);

        ViewportChanged += (_, _) => RebuildLinesForWidth();
        _list.ViewportChanged += (_, _) => RebuildLinesForWidth();

        IsRunningChanged += (_, args) =>
        {
            if (!args.Value)
            {
                UnsubscribeScreenChanged();
                return;
            }

            SubscribeScreenChanged();
            if (App?.Driver is { } driver)
                ApplyScreenSize(driver.Screen);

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

    internal static (int Width, int Height) ComputeDialogSize(Rectangle screen)
    {
        var maxWidth = Math.Max(1, screen.Width);
        var minWidth = Math.Min(28, maxWidth);
        var width = Math.Clamp(Math.Min(84, maxWidth - 4), minWidth, maxWidth);

        var maxHeight = Math.Max(1, screen.Height);
        var minHeight = Math.Min(10, maxHeight);
        var height = Math.Clamp(maxHeight - 4, minHeight, maxHeight);
        return (width, height);
    }

    private void SubscribeScreenChanged()
    {
        UnsubscribeScreenChanged();
        if (App is not { } app)
            return;

        _subscribedApp = app;
        app.ScreenChanged += HandleScreenChanged;
    }

    private void UnsubscribeScreenChanged()
    {
        if (_subscribedApp is null)
            return;

        _subscribedApp.ScreenChanged -= HandleScreenChanged;
        _subscribedApp = null;
    }

    private void HandleScreenChanged(object? sender, EventArgs<Rectangle> args) =>
        ApplyScreenSize(args.Value);

    private void ApplyScreenSize(Rectangle screen)
    {
        var (width, height) = ComputeDialogSize(screen);
        Width = width;
        Height = height;
        SetNeedsLayout();
        Layout();
        RebuildLinesForWidth();
        SetNeedsDraw();
    }

    private void RebuildLinesForWidth()
    {
        var availableWidth = _list.Viewport.Width > 0
            ? _list.Viewport.Width
            : Viewport.Width - 2;
        var targetWidth = Math.Max(8, availableWidth);
        if (targetWidth == _renderedWidth || availableWidth <= 0)
            return;

        var oldCount = _lines.Count;
        var oldSelected = _list.SelectedItem ?? 0;
        var selectedLine = oldSelected >= 0 && oldSelected < _lines.Count
            ? _lines[oldSelected]
            : (KeybindingsHelpLine?)null;

        var newLines = KeybindingsHelpFormatter.BuildEntries(Settings.KeyBindings, AvailableCommands, targetWidth, Settings.TypeToFilter);
        var texts = newLines.ConvertAll(static line => line.Text);
        _renderedWidth = targetWidth;
        _lines = newLines;
        _list.SetSource(new ObservableCollection<string>(texts));
        if (newLines.Count > 0)
        {
            _list.SelectedItem = FindPreservedSelection(newLines, selectedLine, oldSelected, oldCount);
            _list.EnsureSelectedItemVisible();
        }

        UpdateMessageCaptions(texts);
        SetNeedsDraw();
    }

    private static int FindPreservedSelection(
        List<KeybindingsHelpLine> newLines,
        KeybindingsHelpLine? previous,
        int oldSelected,
        int oldCount)
    {
        if (previous is { } prev)
        {
            var exact = newLines.FindIndex(line =>
                string.Equals(line.EntryKey, prev.EntryKey, StringComparison.Ordinal) &&
                line.LineOffsetInEntry == prev.LineOffsetInEntry);
            if (exact >= 0)
                return exact;

            var sameEntry = newLines.FindIndex(line =>
                string.Equals(line.EntryKey, prev.EntryKey, StringComparison.Ordinal));
            if (sameEntry >= 0)
                return sameEntry;

            if (prev.Action is { } action)
            {
                var sameAction = newLines.FindIndex(line => line.Action == action);
                if (sameAction >= 0)
                    return sameAction;
            }
        }

        return oldCount > 1
            ? Math.Clamp((int)Math.Round((double)oldSelected * (newLines.Count - 1) / (oldCount - 1)), 0, newLines.Count - 1)
            : 0;
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing)
            UnsubscribeScreenChanged();
        base.Dispose(disposing);
    }

    public static void Show(
        IApplication app,
        TerminalSettings settings,
        IReadOnlySet<FileCommand> availableCommands)
    {
        var screen = app.Driver?.Screen ?? new Rectangle(0, 0, 80, 24);
        var (width, height) = ComputeDialogSize(screen);

        using var dialog = new KeybindingsHelpDialog(settings, availableCommands, width, height);
        app.Run(dialog);
    }
}

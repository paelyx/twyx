using System.Collections.ObjectModel;
using System.Drawing;
using Paelyx.Twyx.Terminal.Rendering;
using Terminal.Gui.App;
using Terminal.Gui.Drawing;
using Terminal.Gui.Drivers;
using Terminal.Gui.Input;
using Terminal.Gui.ViewBase;
using Terminal.Gui.Views;

namespace Paelyx.Twyx.Terminal.Dialogs;

internal abstract class TwyxDialog : Dialog
{
    // Border and shadow occupy three rows, the button area three more, and the message starts at Y = 1.
    private const int MessageOverhead = 7;
    private static readonly Rectangle DefaultScreen = new(0, 0, 80, 24);
    protected int InnerWidth { get; }

    protected TwyxDialog(string title, int width, int height)
    {
        Title = title;
        Width = width;
        InnerWidth = width - 6;
        Height = height;
        Arrangement = ViewArrangement.Fixed;
        BorderStyle = LineStyle.Single;

        var theme = TerminalTheme.Default;
        SetScheme(new Scheme
        {
            Normal = theme.Text,
            HotNormal = theme.Title,
            Focus = theme.Cursor,
            HotFocus = theme.Cursor,
            Active = theme.Cursor,
            Editable = theme.Text,
            Highlight = theme.Cursor
        });
        Border.GetOrCreateView().SetScheme(new Scheme { Normal = theme.Frame, Focus = theme.Title });
    }

    protected static int ComputeWidth(IApplication app, int preferredMax, int minWidth)
    {
        var screen = app.Driver?.Screen ?? DefaultScreen;
        return Math.Clamp(Math.Min(preferredMax, screen.Width - 4), minWidth, Math.Max(minWidth, screen.Width));
    }

    protected static int ComputeHeight(IApplication app, int lineCount, int minHeight = 8)
    {
        var screen = app.Driver?.Screen ?? DefaultScreen;
        return Math.Clamp(lineCount + MessageOverhead, minHeight, Math.Max(minHeight, screen.Height - 2));
    }

    protected int AddField(string caption, int row, View value)
    {
        var label = new Label { X = 1, Y = row, Text = caption };
        label.SetScheme(new Scheme { Normal = TerminalTheme.Default.Accent });
        value.X = caption.Length + 2;
        value.Y = row;
        value.Width = Dim.Fill(1);
        Add(label, value);
        return InnerWidth - caption.Length - 1;
    }

    protected void AddActionButton(Button button)
    {
        // None keeps the spacing below and between buttons that MessageOverhead accounts for.
        button.ShadowStyle = ShadowStyles.None;
        AddButton(button);

        // Dialog marks the last button as default. Only the focused button should look selected.
        button.IsDefault = false;
        DefaultAcceptView = Buttons[0];
    }

    protected void AddMessage(IReadOnlyList<string> wrappedLines, int height)
    {
        View message;
        if (wrappedLines.Count <= height - MessageOverhead)
        {
            var label = new Label
            {
                HotKeySpecifier = new System.Text.Rune(0xffff),
                Text = string.Join('\n', wrappedLines)
            };
            label.TextFormatter.MultiLine = true;
            label.TextFormatter.WordWrap = false;
            message = label;
        }
        else
        {
            var list = new ListView { CanFocus = true };
            list.SetScheme(GetScheme() with { Active = TerminalTheme.Default.Text });
            list.SetSource(new ObservableCollection<string>(wrappedLines));
            message = list;
        }

        message.X = 1;
        message.Y = 1;
        message.Width = Dim.Fill(1);
        message.Height = Dim.Fill();
        var captions = FindMessageCaptions(wrappedLines);
        if (captions.Count > 0)
            message.DrawComplete += (_, _) => DrawMessageCaptions(message, captions);
        Add(message);
    }

    private static List<(int Row, string Text)> FindMessageCaptions(IReadOnlyList<string> lines)
    {
        List<(int Row, string Text)> captions = [];
        for (var i = 0; i < lines.Count; i++)
        {
            var line = lines[i];
            var colon = line.IndexOf(':');
            // Match "Caption: value" and standalone headings, excluding drive letters and paths.
            if (colon < 2 || (colon + 1 < line.Length && line[colon + 1] != ' ') ||
                line.AsSpan(0, colon).ContainsAny('\\', '/'))
                continue;

            captions.Add((i, line[..(colon + 1)]));
        }

        return captions;
    }

    private static void DrawMessageCaptions(View message, List<(int Row, string Text)> captions)
    {
        var viewport = message.Viewport;
        if (viewport.X != 0)
            return;

        foreach (var (row, caption) in captions)
        {
            if (row < viewport.Top || row >= viewport.Bottom || caption.Length > viewport.Width)
                continue;
            if (message is ListView { HasFocus: true } list && list.SelectedItem == row)
                continue;

            message.SetAttribute(TerminalTheme.Default.Accent);
            message.AddStr(0, row - viewport.Top, caption);
        }
    }

    protected string? FullPathPreview { get; set; }

    protected static string FormatPathPreview(string path, int width)
    {
        if (TerminalText.MeasureColumns(path) <= width)
            return path;

        var hint = width < 24 ? " [F3]" : " [F3 Full path]";
        return TerminalText.Clip(path, width - hint.Length, keepEnd: true) + hint;
    }

    protected virtual void OnCancelRequested()
    {
        App?.RequestStop();
    }

    protected override bool OnKeyDownNotHandled(Key key)
    {
        if (key.KeyCode is KeyCode.CursorLeft or KeyCode.CursorRight && MostFocused is Button focused)
        {
            var buttons = Buttons;
            var index = Array.IndexOf(buttons, focused);
            if (index >= 0)
            {
                var step = key.KeyCode == KeyCode.CursorRight ? 1 : -1;
                buttons[(index + step + buttons.Length) % buttons.Length].SetFocus();
                return true;
            }
        }

        if (key.KeyCode == KeyCode.F3 && FullPathPreview is { } path && App is { } app)
        {
            MessageDialog.Show(app, "Full path", path);
            SetNeedsDraw();
            return true;
        }

        if (key.KeyCode == KeyCode.Esc && !key.IsCtrl && !key.IsAlt && !key.IsShift)
        {
            OnCancelRequested();
            return true;
        }

        if (key.KeyCode == KeyCode.Tab && !key.IsCtrl && !key.IsAlt)
        {
            AdvanceFocus(NavigationDirection.Forward, TabBehavior.TabStop);
            return true;
        }

        if ((key.KeyCode & ~KeyCode.ShiftMask) == KeyCode.Tab && key.IsShift && !key.IsCtrl && !key.IsAlt)
        {
            AdvanceFocus(NavigationDirection.Backward, TabBehavior.TabStop);
            return true;
        }

        return base.OnKeyDownNotHandled(key);
    }
}

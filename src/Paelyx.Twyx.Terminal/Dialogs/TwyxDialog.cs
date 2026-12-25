using System.Collections.ObjectModel;
using System.Drawing;
using Paelyx.Twyx.Terminal.Rendering;
using Terminal.Gui.App;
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

    protected TwyxDialog(string title, int width, int height)
    {
        Title = title;
        Width = width;
        Height = height;
        Arrangement = ViewArrangement.Fixed;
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

    protected void AddMessage(IReadOnlyList<string> wrappedLines, int height)
    {
        if (wrappedLines.Count <= height - MessageOverhead)
        {
            var label = new Label
            {
                X = 1,
                Y = 1,
                Width = Dim.Fill(1),
                Height = Dim.Fill(),
                HotKeySpecifier = new System.Text.Rune(0xffff),
                Text = string.Join('\n', wrappedLines)
            };
            label.TextFormatter.MultiLine = true;
            label.TextFormatter.WordWrap = false;
            Add(label);
            return;
        }

        var listView = new ListView
        {
            X = 1,
            Y = 1,
            Width = Dim.Fill(1),
            Height = Dim.Fill(),
            CanFocus = true
        };
        listView.SetSource(new ObservableCollection<string>(wrappedLines));
        Add(listView);
    }

    protected string? FullPathPreview { get; set; }

    protected static string FormatPathPreview(string path, int width, string prefix = "")
    {
        if (TerminalText.MeasureColumns(path) + prefix.Length <= width)
            return prefix + path;

        const string hint = " [F3 Full path]";
        return prefix + TerminalText.Clip(path, width - prefix.Length - hint.Length, keepEnd: true) + hint;
    }

    protected virtual void OnCancelRequested()
    {
        App?.RequestStop();
    }

    protected override bool OnKeyDownNotHandled(Key key)
    {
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

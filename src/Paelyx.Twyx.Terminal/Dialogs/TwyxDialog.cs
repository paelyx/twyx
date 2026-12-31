using System.Collections.ObjectModel;
using System.Drawing;
using Paelyx.Twyx.Terminal.Input;
using Paelyx.Twyx.Terminal.Rendering;
using Paelyx.Twyx.Terminal.Settings;
using Terminal.Gui.App;
using Terminal.Gui.Drawing;
using Terminal.Gui.Input;
using Terminal.Gui.ViewBase;
using Terminal.Gui.Views;

namespace Paelyx.Twyx.Terminal.Dialogs;

internal abstract class TwyxDialog : Dialog
{
    // Border and shadow occupy three rows, the button area three more, and the message starts at Y = 1.
    private const int MessageOverhead = 7;
    protected const string UneditableDestination = "Enter a destination. The default path contains invalid Unicode.";
    private static readonly Rectangle DefaultScreen = new(0, 0, 80, 24);
    private static readonly HashSet<FileCommand> EmptyCommands = [];

    private readonly FillPair _frameFill;
    private List<(int Row, string Text)> _messageCaptions = [];
    private Button? _primaryButton;
    private int _nestedModalDepth;
    private bool _closeRequested;

    protected int InnerWidth { get; }
    protected TerminalSettings Settings { get; }
    protected IReadOnlySet<FileCommand> AvailableCommands { get; }
    protected virtual bool AllowHelpDialog => true;
    protected virtual bool AllowListCloseConfirm => true;
    protected bool IsNestedModalOpen => _nestedModalDepth > 0;

    internal virtual CursorHighlight? Highlight => MostFocused switch
    {
        DialogListView { HasFocus: true, SelectedItem: int index } list when index >= 0 && index < list.Source?.Count
            => CursorHighlight.Around(list, index - list.Viewport.Top),
        Button { HasFocus: true, Enabled: true } button => CursorHighlight.Around(button),
        TextField { HasFocus: true } when _primaryButton is { Enabled: true } primary => CursorHighlight.Around(primary),
        _ => null
    };

    protected TwyxDialog(
        string title,
        int width,
        int height,
        TerminalSettings settings,
        IReadOnlySet<FileCommand>? availableCommands = null)
    {
        Title = title;
        Width = width;
        InnerWidth = width - 6;
        Height = height;
        Settings = settings;
        AvailableCommands = availableCommands ?? EmptyCommands;
        Arrangement = ViewArrangement.Fixed;
        BorderStyle = LineStyle.Single;

        // Remove built-in Dialog/Runnable Enter/Space bindings so all dialog actions come solely from Settings.KeyBindings.
        KeyBindings.Clear();

        SetScheme(DialogTheme.Window);
        Border.GetOrCreateView().SetScheme(DialogTheme.Border);
        _frameFill = new FillPair(new SolidFill(DialogTheme.Frame.Foreground), new SolidFill(DialogTheme.Frame.Background));
    }

    protected override bool OnRenderingLineCanvas()
    {
        // Terminal.Gui uses the border's normal color for top-level titles and resets the fill while drawing the border.
        LineCanvas.Fill = _frameFill;
        return base.OnRenderingLineCanvas();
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
        label.SetScheme(DialogTheme.Caption);
        value.X = caption.Length + 2;
        value.Y = row;
        value.Width = Dim.Fill(1);
        Add(label, value);
        return InnerWidth - caption.Length - 1;
    }

    protected void ConfigureTextField(TextField input)
    {
        input.SetScheme(DialogTheme.Input);
        // Keep native text editing keys, but remove built-in Enter->Accept so submit uses Settings.KeyBindings.
        input.KeyBindings.Remove(Key.Enter);
        input.KeyDown += HandleFocusedControlKeyDown;
    }

    private bool HandleListViewKeyDown(Key key)
    {
        if (TryHandleBeforeDispatch(key))
            return true;

        var context = ResolveInputContext();
        return Settings.KeyBindings.TryGetAction(context, key, out var action) &&
               TryDispatchAction(action);
    }

    private void HandleFocusedControlKeyDown(object? sender, Key key)
    {
        if (TryHandleBeforeDispatch(key))
        {
            key.Handled = true;
            return;
        }

        var context = ResolveInputContext();
        if (Settings.KeyBindings.TryGetAction(context, key, out var action) &&
            TryDispatchAction(action))
        {
            key.Handled = true;
        }
    }

    private sealed class DialogListView : ListView
    {
        private readonly Func<Key, bool> _handleKey;

        public DialogListView(Func<Key, bool> handleKey)
        {
            _handleKey = handleKey;
            KeyBindings.Clear();
        }

        protected override bool OnKeyDown(Key key) => _handleKey(key) || base.OnKeyDown(key);
    }

    protected ListView CreateScrollableList(IReadOnlyList<string> lines)
    {
        var list = new DialogListView(HandleListViewKeyDown) { CanFocus = true };
        list.SetScheme(DialogTheme.List);
        list.SetSource(new ObservableCollection<string>(lines));
        return list;
    }

    protected bool CanReviewPaths(ListView list, Button action) =>
        list.Viewport is { Height: > 0, Width: > 0 } &&
        action.Frame.Left >= 0 && action.Frame.Right <= action.SuperView!.Viewport.Width &&
        (App?.Driver?.Screen is not { } screen || (screen.Width >= Frame.Width && screen.Height >= Frame.Height));

    protected void AddPageButtons(Button previous, Button next, int row)
    {
        previous.X = Pos.AnchorEnd(21);
        next.X = Pos.AnchorEnd(11);
        foreach (var button in new[] { previous, next })
        {
            button.Y = row;
            ConfigureButton(button);
            Add(button);
        }
    }

    private static void ConfigureButton(Button button)
    {
        // Remove built-in Enter/Space bindings so button activation uses Settings.KeyBindings.
        button.KeyBindings.Clear();

        // None keeps the spacing below and between buttons that MessageOverhead accounts for.
        button.ShadowStyle = ShadowStyles.None;
        button.SetScheme(DialogTheme.Button);
    }

    protected void AddActionButton(Button button, TextField? submitField = null)
    {
        ConfigureButton(button);
        AddButton(button);
        ClearAncestorKeyBindings(button);

        button.IsDefault = false;
        DefaultAcceptView = Buttons[0];

        if (submitField is null)
            return;

        // Show what submitting the field will do without changing the default command.
        UpdateStyle();
        submitField.HasFocusChanged += (_, _) => UpdateStyle();

        void UpdateStyle()
        {
            _primaryButton = submitField.HasFocus ? button : null;
            button.SetScheme(submitField.HasFocus ? DialogTheme.PrimaryButton : DialogTheme.Button);
            button.SetNeedsDraw();
        }
    }

    private void ClearAncestorKeyBindings(View view)
    {
        for (var current = view.SuperView; current is not null; current = current.SuperView)
        {
            current.KeyBindings.Clear();
            if (ReferenceEquals(current, this))
                break;
        }
    }

    protected View AddMessage(IReadOnlyList<string> wrappedLines, int height, bool alwaysScrollable = false)
    {
        View message;
        if (!alwaysScrollable && wrappedLines.Count <= height - MessageOverhead)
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
            message = CreateScrollableList(wrappedLines);
        }

        message.X = 1;
        message.Y = 1;
        message.Width = Dim.Fill(1);
        message.Height = Dim.Fill();
        _messageCaptions = FindMessageCaptions(wrappedLines);
        message.DrawComplete += (_, _) => DrawMessageCaptions(message, _messageCaptions);
        Add(message);
        return message;
    }

    protected void UpdateMessageCaptions(IReadOnlyList<string> wrappedLines)
    {
        _messageCaptions = FindMessageCaptions(wrappedLines);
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
        if (captions.Count == 0)
            return;

        var viewport = message.Viewport;
        if (viewport.X != 0)
            return;

        foreach (var (row, caption) in captions)
        {
            if (row < viewport.Top || row >= viewport.Bottom || caption.Length > viewport.Width)
                continue;
            if (message is ListView { HasFocus: true } list && list.SelectedItem == row)
                continue;

            message.SetAttribute(DialogTheme.Title);
            message.AddStr(0, row - viewport.Top, caption);
        }
    }

    protected string? FullPathPreview { get; set; }

    protected string FormatPathPreview(string path, int width)
    {
        path = TerminalText.EscapeUnpairedSurrogates(path);
        if (TerminalText.MeasureColumns(path) <= width)
            return path;

        // The same preview stays visible when focus moves between the field and the buttons.
        if (!Settings.ShowKeyHints || GetSharedPreviewGesture() is not { } fullPathGesture)
            return TerminalText.Clip(path, width, keepEnd: true);

        var key = fullPathGesture.Format();
        var longHint = $" [{key} Full path]";
        var shortHint = $" [{key}]";
        var longWidth = TerminalText.MeasureColumns(longHint);
        var shortWidth = TerminalText.MeasureColumns(shortHint);

        var hint = width >= 24 && width - longWidth >= 4
            ? longHint
            : width - shortWidth >= 4
                ? shortHint
                : "";

        return hint.Length == 0
            ? TerminalText.Clip(path, width, keepEnd: true)
            : TerminalText.Clip(path, width - TerminalText.MeasureColumns(hint), keepEnd: true) + hint;
    }

    private KeyGesture? GetSharedPreviewGesture()
    {
        var bindings = Settings.KeyBindings;
        foreach (var gesture in bindings.GetGestures(InputContext.DialogTextField, KeyAction.ShowFullPath))
            if (bindings.TryGetAction(InputContext.DialogButton, gesture, out var action) && action == KeyAction.ShowFullPath)
                return gesture;

        return null;
    }

    protected virtual InputContext ResolveInputContext() => MostFocused switch
    {
        TextField => InputContext.DialogTextField,
        ListView => InputContext.DialogList,
        _ => InputContext.DialogButton
    };

    protected virtual bool TryHandleBeforeDispatch(Key key) => false;

    protected virtual bool OnFieldSubmitRequested() => false;

    protected virtual bool TryHandleDialogAction(KeyAction action) => false;

    protected virtual void OnCancelRequested() => RequestClose();

    protected void RequestClose()
    {
        _closeRequested = true;
        if (_nestedModalDepth > 0)
            return;

        App?.RequestStop(this);
    }

    protected override bool OnKeyDownNotHandled(Key key)
    {
        // TextField and ListView focus states are resolved once in their KeyDown handlers before built-in control handlers.
        if (MostFocused is TextField or ListView)
            return base.OnKeyDownNotHandled(key);

        if (TryHandleBeforeDispatch(key))
            return true;

        var context = ResolveInputContext();
        if (Settings.KeyBindings.TryGetAction(context, key, out var action) &&
            TryDispatchAction(action))
        {
            return true;
        }

        return base.OnKeyDownNotHandled(key);
    }

    private bool TryDispatchAction(KeyAction action)
    {
        switch (action)
        {
            case KeyAction.ShowKeybindings:
                if (_closeRequested || !AllowHelpDialog || App is not { } helpApp)
                    return true;

                RunNestedModal(() => KeybindingsHelpDialog.Show(helpApp, Settings, AvailableCommands));
                return true;

            case KeyAction.ShowFullPath:
                if (_closeRequested || FullPathPreview is not { } path || App is not { } pathApp)
                    return false;

                RunNestedModal(() => MessageDialog.Show(pathApp, "Full path", path, Settings, AvailableCommands));
                return true;

            case KeyAction.DialogCancel:
                OnCancelRequested();
                return true;

            case KeyAction.DialogNextControl:
                AdvanceFocus(NavigationDirection.Forward, TabBehavior.TabStop);
                return true;

            case KeyAction.DialogPreviousControl:
                AdvanceFocus(NavigationDirection.Backward, TabBehavior.TabStop);
                return true;

            case KeyAction.DialogPreviousButton:
                return MoveButtonFocus(-1);

            case KeyAction.DialogNextButton:
                return MoveButtonFocus(1);

            case KeyAction.DialogActivate:
                if (MostFocused is Button focusedButton)
                {
                    focusedButton.InvokeCommand(Command.Accept);
                    return true;
                }
                return false;

            case KeyAction.DialogSubmit:
                return OnFieldSubmitRequested();

            case KeyAction.ListUp:
                if (MostFocused is ListView upList)
                {
                    upList.MoveUp();
                    return true;
                }
                return false;

            case KeyAction.ListDown:
                if (MostFocused is ListView downList)
                {
                    downList.MoveDown();
                    return true;
                }
                return false;

            case KeyAction.ListPageUp:
                if (MostFocused is ListView pageUpList)
                {
                    pageUpList.MovePageUp();
                    return true;
                }
                return false;

            case KeyAction.ListPageDown:
                if (MostFocused is ListView pageDownList)
                {
                    pageDownList.MovePageDown();
                    return true;
                }
                return false;

            case KeyAction.ListHome:
                if (MostFocused is ListView homeList)
                {
                    homeList.MoveHome();
                    return true;
                }
                return false;

            case KeyAction.ListEnd:
                if (MostFocused is ListView endList)
                {
                    endList.MoveEnd();
                    return true;
                }
                return false;

            case KeyAction.ListClose:
                if (MostFocused is ListView)
                {
                    if (!AllowListCloseConfirm)
                        return true;

                    if (DefaultAcceptView is Button defaultButton)
                        defaultButton.InvokeCommand(Command.Accept);
                    else
                        OnCancelRequested();
                    return true;
                }
                return false;

            default:
                return TryHandleDialogAction(action);
        }
    }

    private bool MoveButtonFocus(int step)
    {
        if (MostFocused is not Button focused)
            return false;

        var buttons = Buttons.Concat(SubViews.OfType<Button>())
            .Where(button => button.Visible && button.Enabled).ToArray();
        var index = Array.IndexOf(buttons, focused);
        if (index < 0)
            return false;

        buttons[(index + step + buttons.Length) % buttons.Length].SetFocus();
        return true;
    }

    private void RunNestedModal(Action show)
    {
        var previousFocus = MostFocused;
        string? previousText = null;
        int? selectedStart = null;
        int? insertionPoint = null;
        if (previousFocus is TextField tf)
        {
            previousText = tf.Text;
            selectedStart = tf.SelectedStart;
            insertionPoint = tf.InsertionPoint;
        }

        _nestedModalDepth++;
        try
        {
            show();
        }
        finally
        {
            _nestedModalDepth--;
        }

        if (_closeRequested || !IsRunning)
        {
            if (_nestedModalDepth == 0)
                App?.RequestStop(this);
            return;
        }

        if (previousFocus is not null && previousFocus.CanFocus)
        {
            int? targetSelectedStart = null;
            int? targetCaret = null;
            if (previousFocus is TextField tfAfter)
            {
                if (string.Equals(tfAfter.Text, previousText, StringComparison.Ordinal))
                {
                    targetSelectedStart = selectedStart;
                    targetCaret = insertionPoint;
                }
                else
                {
                    targetSelectedStart = tfAfter.SelectedStart;
                    targetCaret = tfAfter.InsertionPoint;
                }
            }

            previousFocus.SetFocus();
            if (previousFocus is TextField restoredTf && targetSelectedStart is int selStart && targetCaret is int caret)
            {
                restoredTf.SelectedStart = selStart;
                restoredTf.InsertionPoint = caret;
            }
        }

        SetNeedsDraw();
    }
}

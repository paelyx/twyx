using System.Drawing;
using System.Text;
using Paelyx.Twyx.Application.Navigation;
using Paelyx.Twyx.Terminal.Input;
using Paelyx.Twyx.Terminal.Rendering;
using Paelyx.Twyx.Terminal.Settings;
using Terminal.Gui.Drawing;
using Terminal.Gui.ViewBase;
using Terminal.Gui.Views;

namespace Paelyx.Twyx.Terminal;

internal sealed class MainWindow : Runnable
{
    private readonly NavigationSession _navigation;
    private readonly TerminalTheme _theme;
    private readonly TerminalSettings _settings;
    private readonly IReadOnlySet<FileCommand> _availableCommands;
    private readonly DriveBarRenderer _driveBar;
    private readonly TabBarRenderer _tabBar;
    private readonly DirectoryPaneRenderer _left;
    private readonly DirectoryPaneRenderer _right;
    private Cell[,]? _contents;
    private Rectangle _viewport;
    private (long Version, int Limit, int Width) _leftTabWidth = (-1, -1, 0);
    private (long Version, int Limit, int Width) _rightTabWidth = (-1, -1, 0);
    private bool _partialDraw;
    private bool _panesDirty;
    private bool _footerDirty;
    private InputContext _lastHintsContext = InputContext.None;
    private bool _selectingDrive;
    private bool _activeFilter;

    internal event Action? DriveSelectionChanged;
    internal event Action? FilterStateChanged;
    internal string? FooterText { get; private set; }
    internal bool IsDriveBarVisible => PaneLayout.Create(Viewport, _settings.ShowKeyHints).ShowDriveBar;
    internal CursorHighlight? Highlight { get; private set; }

    internal void CollectHighlights(HighlightFrame frame)
    {
        frame.Add(Highlight);
        _driveBar.CollectHighlights(frame);
    }

    public MainWindow(
        NavigationSession navigation,
        TerminalTheme theme,
        TerminalSettings settings,
        IReadOnlySet<FileCommand>? availableCommands = null)
    {
        _navigation = navigation;
        _theme = theme;
        _settings = settings;
        _availableCommands = availableCommands ?? new HashSet<FileCommand>();
        var paneRetryKeyText = _settings.ShowKeyHints
            ? _settings.KeyBindings.GetPrimaryGesture(InputContext.Pane, KeyAction.Refresh)?.Format()
            : null;
        var filterRetryKeyText = _settings.ShowKeyHints
            ? _settings.KeyBindings.GetPrimaryGesture(InputContext.Filter, KeyAction.Refresh)?.Format()
            : null;
        _driveBar = new DriveBarRenderer(this, theme);
        _tabBar = new TabBarRenderer(this, theme);
        _left = new DirectoryPaneRenderer(this, theme, paneRetryKeyText, filterRetryKeyText);
        _right = new DirectoryPaneRenderer(this, theme, paneRetryKeyText, filterRetryKeyText);
        ViewportChanged += (_, _) =>
        {
            var layout = PaneLayout.Create(Viewport, _settings.ShowKeyHints);
            if (!layout.ShowDriveBar)
                _navigation.CancelDriveSelection();
            _navigation.Resize(layout.ContentRows);
        };
        Title = "Twyx";
        CanFocus = false;
        Arrangement = ViewArrangement.Fixed;
        KeyBindings.Clear();
        SetScheme(new Scheme
        {
            Normal = theme.Text,
            HotNormal = theme.Title,
            Active = theme.Cursor
        });
    }

    public void NavigationChanged()
    {
        if (_selectingDrive != _navigation.DriveBar.IsSelecting)
        {
            _selectingDrive = _navigation.DriveBar.IsSelecting;
            DriveSelectionChanged?.Invoke();
        }

        if (_activeFilter != _navigation.Active.IsFilterActive)
        {
            _activeFilter = _navigation.Active.IsFilterActive;
            FilterStateChanged?.Invoke();
        }

        _panesDirty = true;
        // Keep any pending full refresh. Multiple commands are compared with the last drawn frame.
        if (!NeedsDraw)
        {
            _partialDraw = true;
            SetNeedsDraw();
        }
    }

    public void SetFooterText(string? text)
    {
        var normalized = string.IsNullOrEmpty(text) ? null : text;
        if (string.Equals(FooterText, normalized, StringComparison.Ordinal))
            return;

        FooterText = normalized;
        _footerDirty = true;
        if (!NeedsDraw)
        {
            _partialDraw = true;
            SetNeedsDraw();
        }
    }

    public void RequestFullRedraw()
    {
        _partialDraw = false;
        _panesDirty = false;
        _footerDirty = false;
        SetNeedsDraw();
    }

    // Terminal.Gui unions pending rectangles, including the space between the two cursors.
    protected override bool OnClearingViewport()
    {
        _partialDraw &= _contents is not null && _contents == ScreenContents && _viewport == Viewport;
        return _partialDraw;
    }

    protected override bool OnDrawingContent(DrawContext? context)
    {
        var full = !_partialDraw;
        var drawPanes = full || _panesDirty;
        var drawFooter = full || _footerDirty;
        _partialDraw = false;
        _panesDirty = false;
        _footerDirty = false;
        _contents = null;

        var layout = PaneLayout.Create(Viewport, _settings.ShowKeyHints);
        if (!layout.IsDrawable)
        {
            Highlight = null;
            _driveBar.Clear();
            return true;
        }

        var selectingDrive = layout.ShowDriveBar && _navigation.DriveBar.IsSelecting;
        var hintsContext = selectingDrive
            ? InputContext.DriveSelector
            : _navigation.Active.IsFilterActive
                ? InputContext.Filter
                : InputContext.Pane;

        if (full)
            DrawFrame(layout);

        if (drawPanes)
        {
            var leftTop = layout.ShowDriveBar
                ? TopBarLayout.Split(layout.LeftDriveBounds, _navigation.DriveBar, PaneSide.Left, _navigation.LeftTabs, ref _leftTabWidth)
                : default;
            var rightTop = layout.ShowDriveBar
                ? TopBarLayout.Split(layout.RightDriveBounds, _navigation.DriveBar, PaneSide.Right, _navigation.RightTabs, ref _rightTabWidth)
                : default;

            _driveBar.Draw(leftTop.DriveBounds, rightTop.DriveBounds, layout.ShowDriveBar, _navigation, full);
            _tabBar.Draw(leftTop, rightTop, layout.ShowDriveBar, _navigation, selectingDrive, full);
            _left.Draw(_navigation.Left, layout.Left, !selectingDrive && _navigation.ActiveSide == PaneSide.Left, full);
            _right.Draw(_navigation.Right, layout.Right, !selectingDrive && _navigation.ActiveSide == PaneSide.Right, full);
            Highlight = selectingDrive ? null
                : _navigation.ActiveSide == PaneSide.Left ? _left.Highlight : _right.Highlight;
        }

        if (drawFooter)
            DrawBottomBorder(layout);

        if (layout.ShowKeyHints && (full || hintsContext != _lastHintsContext))
        {
            DrawHints(layout, hintsContext);
            _lastHintsContext = hintsContext;
        }
        else if (!layout.ShowKeyHints)
        {
            _lastHintsContext = InputContext.None;
        }

        _viewport = Viewport;
        _contents = ScreenContents;
        return true;
    }

    private void DrawFrame(PaneLayout layout)
    {
        SetAttribute(_theme.Frame);
        var leftLine = new string('─', layout.Left.Width);
        var rightLine = new string('─', layout.Right.Width);
        AddStr(0, layout.TopBorderY, $"┌{leftLine}┬{rightLine}┐");
        for (var y = layout.TopBorderY + 1; y < layout.BottomBorderY; y++)
        {
            AddRune(0, y, new('│'));
            AddRune(layout.DividerX, y, new('│'));
            AddRune(layout.ViewportWidth - 1, y, new('│'));
        }
    }

    private void DrawBottomBorder(PaneLayout layout)
    {
        var y = layout.BottomBorderY;
        using var _ = new ClipScope(this, new Rectangle(0, y, layout.ViewportWidth, 1));
        SetAttribute(_theme.Frame);
        FillRect(new Rectangle(0, y, layout.ViewportWidth, 1), default(Rune));

        if (string.IsNullOrEmpty(FooterText) || layout.ViewportWidth < 7)
        {
            var leftLine = new string('─', layout.Left.Width);
            var rightLine = new string('─', layout.Right.Width);
            AddStr(0, y, $"└{leftLine}┴{rightLine}┘");
            return;
        }

        var innerWidth = layout.ViewportWidth - 2;
        var maxTextWidth = innerWidth - 4;
        var text = TerminalText.Clip(FooterText, maxTextWidth);
        var textCols = TerminalText.MeasureColumns(text);
        var trailing = Math.Max(1, innerWidth - 3 - textCols);

        AddStr(0, y, "└─");
        SetAttribute(_theme.Title);
        AddStr(2, y, $" {text} ");
        SetAttribute(_theme.Frame);
        AddStr(4 + textCols, y, new string('─', trailing) + "┘");
    }

    private void DrawHints(PaneLayout layout, InputContext context)
    {
        var y = layout.HintsRowY;
        using var _ = new ClipScope(this, new Rectangle(0, y, layout.ViewportWidth, 1));
        SetAttribute(_theme.Text);
        FillRect(new Rectangle(0, y, layout.ViewportWidth, 1), default(Rune));

        var x = 0;
        foreach (var hint in KeyHintsFormatter.Format(_settings.KeyBindings, _availableCommands, layout.ViewportWidth, context))
        {
            x += hint.Gap;
            SetAttribute(_theme.HintKey);
            AddStr(x, y, hint.Key);
            x += TerminalText.MeasureColumns(hint.Key) + 1;
            SetAttribute(_theme.HintLabel);
            AddStr(x, y, hint.Label);
            x += TerminalText.MeasureColumns(hint.Label);
        }
    }
}

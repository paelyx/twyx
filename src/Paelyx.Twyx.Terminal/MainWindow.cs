using System.Drawing;
using Paelyx.Twyx.Application.Navigation;
using Terminal.Gui.Drawing;
using Terminal.Gui.ViewBase;
using Terminal.Gui.Views;

namespace Paelyx.Twyx.Terminal;

internal sealed class MainWindow : Runnable
{
    private readonly NavigationSession _navigation;
    private readonly TerminalTheme _theme;
    private readonly DirectoryPaneRenderer _left;
    private readonly DirectoryPaneRenderer _right;
    private Cell[,]? _contents;
    private Rectangle _viewport;
    private bool _partialDraw;

    public MainWindow(NavigationSession navigation, TerminalTheme theme)
    {
        _navigation = navigation;
        _theme = theme;
        _left = new DirectoryPaneRenderer(this, navigation.Left, theme);
        _right = new DirectoryPaneRenderer(this, navigation.Right, theme);
        ViewportChanged += (_, _) => _navigation.Resize(PaneLayout.Create(Viewport).ContentRows);
        Title = "Twyx";
        CanFocus = false;
        Arrangement = ViewArrangement.Fixed;
        SetScheme(new Scheme
        {
            Normal = theme.Text,
            HotNormal = theme.Title,
            Active = theme.Cursor
        });
    }

    public void NavigationChanged()
    {
        // Keep any pending full refresh. Multiple commands are compared with the last drawn frame.
        if (!NeedsDraw)
        {
            _partialDraw = true;
            SetNeedsDraw();
        }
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
        _partialDraw = false;
        _contents = null;

        var layout = PaneLayout.Create(Viewport);
        if (!layout.IsDrawable)
            return true;

        if (full)
            DrawFrame(layout);

        _left.Draw(layout.Left, _navigation.Active == _navigation.Left, full);
        _right.Draw(layout.Right, _navigation.Active == _navigation.Right, full);
        _viewport = Viewport;
        _contents = ScreenContents;
        return true;
    }

    private void DrawFrame(PaneLayout layout)
    {
        SetAttribute(_theme.Frame);
        var leftLine = new string('─', layout.Left.Width);
        var rightLine = new string('─', layout.Right.Width);
        AddStr(0, 0, $"┌{leftLine}┬{rightLine}┐");
        AddStr(0, layout.ViewportHeight - 1, $"└{leftLine}┴{rightLine}┘");
        for (var y = 1; y < layout.ViewportHeight - 1; y++)
        {
            AddRune(0, y, new('│'));
            AddRune(layout.DividerX, y, new('│'));
            AddRune(layout.ViewportWidth - 1, y, new('│'));
        }
    }
}

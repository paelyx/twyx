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
        ViewportChanged += (_, _) => _navigation.Resize(Math.Max(0, Viewport.Height - 2));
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
        var width = Viewport.Width;
        var height = Viewport.Height;
        if (width < 3 || height < 2)
            return true;

        var available = width - 3;
        var left = available / 2;
        var right = available - left;

        if (full)
            DrawFrame(left, right, height);

        _left.Draw(1, left, _navigation.Active == _navigation.Left, full);
        _right.Draw(left + 2, right, _navigation.Active == _navigation.Right, full);
        _viewport = Viewport;
        _contents = ScreenContents;
        return true;
    }

    private void DrawFrame(int left, int right, int height)
    {
        SetAttribute(_theme.Frame);
        var leftLine = new string('─', left);
        var rightLine = new string('─', right);
        AddStr(0, 0, $"┌{leftLine}┬{rightLine}┐");
        AddStr(0, height - 1, $"└{leftLine}┴{rightLine}┘");
        for (var y = 1; y < height - 1; y++)
        {
            AddRune(0, y, new('│'));
            AddRune(left + 1, y, new('│'));
            AddRune(Viewport.Width - 1, y, new('│'));
        }
    }
}

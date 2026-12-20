using Paelyx.Twyx.Application.Navigation;
using Terminal.Gui.Drawing;
using Terminal.Gui.ViewBase;
using Terminal.Gui.Views;

namespace Paelyx.Twyx.Terminal;

internal sealed class MainWindow : Runnable
{
    private readonly NavigationSession _navigation;
    private readonly TerminalTheme _theme;

    public MainWindow(NavigationSession navigation, TerminalTheme theme)
    {
        _navigation = navigation;
        _theme = theme;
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

    protected override bool OnDrawingContent(DrawContext? context)
    {
        var width = Viewport.Width;
        var height = Viewport.Height;
        if (width < 3 || height < 2)
            return true;

        var available = width - 3;
        var left = available / 2;
        var right = available - left;

        DrawFrame(left, right, height);
        DirectoryPaneRenderer.Draw(this, 1, left, _navigation.Left, _navigation.Active == _navigation.Left);
        DirectoryPaneRenderer.Draw(this, left + 2, right, _navigation.Right, _navigation.Active == _navigation.Right);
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

using Terminal.Gui.Drawing;
using Terminal.Gui.ViewBase;
using Terminal.Gui.Views;

namespace Paelyx.Twyx.Host;

internal sealed class MainWindow : Runnable
{
    private readonly string _path;
    private DirectoryListing? _listing;

    public MainWindow(string path)
    {
        _path = path;
        Title = "Twyx";
        CanFocus = false;
        Arrangement = ViewArrangement.Fixed;
        SetScheme(new Scheme
        {
            Normal = new("#e5e1ff", "#10131a"),
            HotNormal = new("#a9a0ff", "#10131a")
        });
    }

    public void ShowDirectory(DirectoryListing listing)
    {
        _listing = listing;
        SetNeedsDraw();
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
        DirectoryPanel.Draw(this, 1, left, _path, _listing);
        DirectoryPanel.Draw(this, left + 2, right, _path, _listing);
        return true;
    }

    private void DrawFrame(int left, int right, int height)
    {
        SetAttributeForRole(VisualRole.HotNormal);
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

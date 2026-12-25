using System.Drawing;
using Terminal.Gui.App;
using Terminal.Gui.Drivers;
using Terminal.Gui.Input;
using Terminal.Gui.ViewBase;
using Terminal.Gui.Views;

namespace Paelyx.Twyx.Terminal.Dialogs;

internal abstract class TwyxDialog : Dialog
{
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
        return Math.Clamp(lineCount + 6, minHeight, Math.Max(minHeight, screen.Height - 2));
    }

    protected virtual void OnCancelRequested()
    {
        App?.RequestStop();
    }

    protected override bool OnKeyDownNotHandled(Key key)
    {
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

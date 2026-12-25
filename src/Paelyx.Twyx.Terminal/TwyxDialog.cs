using Terminal.Gui.Drivers;
using Terminal.Gui.Input;
using Terminal.Gui.ViewBase;
using Terminal.Gui.Views;

namespace Paelyx.Twyx.Terminal;

internal abstract class TwyxDialog : Dialog
{
    protected TwyxDialog(string title, int width, int height)
    {
        Title = title;
        Width = width;
        Height = height;
        Arrangement = ViewArrangement.Fixed;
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

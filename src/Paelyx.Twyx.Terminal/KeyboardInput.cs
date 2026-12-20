using Paelyx.Twyx.Application.Navigation;
using Terminal.Gui.Drivers;
using Terminal.Gui.Input;

namespace Paelyx.Twyx.Terminal;

internal static class KeyboardInput
{
    public static bool IsQuit(Key key)
    {
        if (key.IsShift || key.IsCtrl || key.IsAlt)
            return false;

        return key.BaseLayoutKeyCode == KeyCode.Null
            ? key.KeyCode == KeyCode.Q
            : key.BaseLayoutKeyCode is (KeyCode)'q' or KeyCode.Q;
    }

    public static NavigationCommand? GetNavigationCommand(Key key)
    {
        if (key.IsShift || key.IsCtrl || key.IsAlt)
            return null;

        return key.KeyCode switch
        {
            KeyCode.CursorUp => NavigationCommand.Up,
            KeyCode.CursorDown => NavigationCommand.Down,
            KeyCode.Home => NavigationCommand.Home,
            KeyCode.End => NavigationCommand.End,
            KeyCode.PageUp => NavigationCommand.PageUp,
            KeyCode.PageDown => NavigationCommand.PageDown,
            KeyCode.Tab => NavigationCommand.SwitchPane,
            KeyCode.Enter or KeyCode.CursorRight => NavigationCommand.Open,
            KeyCode.Backspace => NavigationCommand.Parent,
            _ => null
        };
    }
}

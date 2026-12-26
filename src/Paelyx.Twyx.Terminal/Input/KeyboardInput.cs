using Paelyx.Twyx.Application.Navigation;
using Terminal.Gui.Drivers;
using Terminal.Gui.Input;

namespace Paelyx.Twyx.Terminal.Input;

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
        if (key.IsShift)
            return null;

        if (key.IsAlt)
        {
            if (key.IsCtrl)
                return null;

            return KeyGesture.NormalizePhysicalKey(key) switch
            {
                KeyCode.N => NavigationCommand.SortByName,
                KeyCode.T => NavigationCommand.SortByType,
                KeyCode.D => NavigationCommand.SortByDate,
                KeyCode.S => NavigationCommand.SortBySize,
                _ => null
            };
        }

        if (key.IsCtrl)
        {
            var physical = KeyGesture.NormalizePhysicalKey(key);
            return physical switch
            {
                KeyCode.CursorUp => NavigationCommand.BranchUp,
                KeyCode.CursorDown => NavigationCommand.BranchDown,
                KeyCode.R => NavigationCommand.Refresh,
                _ => null
            };
        }

        return key.KeyCode switch
        {
            KeyCode.CursorUp => NavigationCommand.Up,
            KeyCode.CursorDown => NavigationCommand.Down,
            KeyCode.Home => NavigationCommand.Home,
            KeyCode.End => NavigationCommand.End,
            KeyCode.PageUp => NavigationCommand.PageUp,
            KeyCode.PageDown => NavigationCommand.PageDown,
            KeyCode.Tab => NavigationCommand.SwitchPane,
            KeyCode.Enter => NavigationCommand.Open,
            KeyCode.CursorRight => NavigationCommand.Expand,
            KeyCode.CursorLeft => NavigationCommand.Collapse,
            KeyCode.Backspace => NavigationCommand.Parent,
            _ => null
        };
    }

    public static bool IsSortCommand(NavigationCommand command) => command is
        NavigationCommand.SortByName or
        NavigationCommand.SortByType or
        NavigationCommand.SortByDate or
        NavigationCommand.SortBySize;

    public static bool IsSortGesture(KeyGesture gesture) =>
        gesture is { Alt: true, Ctrl: false, Shift: false } &&
        gesture.Key is KeyCode.N or KeyCode.T or KeyCode.D or KeyCode.S;

    public static FileCommand? GetFileCommand(Key key, CommandKeyBindings bindings) =>
        bindings.TryGetCommand(key, out var command) ? command : null;

    public static bool IsReserved(KeyGesture gesture)
    {
        if (gesture.Alt || gesture.Shift)
            return false;

        if (gesture.Ctrl)
            return gesture.Key is KeyCode.CursorUp or KeyCode.CursorDown or KeyCode.R;

        return gesture.Key is
            KeyCode.Q or
            KeyCode.CursorUp or
            KeyCode.CursorDown or
            KeyCode.CursorLeft or
            KeyCode.CursorRight or
            KeyCode.Home or
            KeyCode.End or
            KeyCode.PageUp or
            KeyCode.PageDown or
            KeyCode.Tab or
            KeyCode.Enter or
            KeyCode.Backspace;
    }
}

using Paelyx.Twyx.Application.Navigation;
using Terminal.Gui.Drivers;
using Terminal.Gui.Input;

namespace Paelyx.Twyx.Terminal.Input;

internal static class KeyboardInput
{
    public static bool IsQuit(Key key) =>
        key is { IsCtrl: true, IsAlt: false, IsShift: false } &&
        KeyGesture.NormalizePhysicalKey(key) == KeyCode.Q;

    public static PaneSide? GetDriveSelectorSide(Key key)
    {
        if (!key.IsAlt || key.IsCtrl || key.IsShift)
            return null;

        return KeyGesture.NormalizePhysicalKey(key) switch
        {
            KeyCode.D1 => PaneSide.Left,
            KeyCode.D2 => PaneSide.Right,
            _ => null
        };
    }

    public static bool IsDriveSelectorGesture(KeyGesture gesture) =>
        gesture is { Alt: true, Ctrl: false, Shift: false } &&
        gesture.Key is KeyCode.D1 or KeyCode.D2;

    public static char? GetDriveLetter(Key key)
    {
        if (key.IsCtrl || key.IsAlt || key.IsShift)
            return null;

        var code = (uint)KeyGesture.NormalizePhysicalKey(key);
        return code is >= 'A' and <= 'Z' ? (char)code : null;
    }

    public static NavigationCommand? GetNavigationCommand(Key key)
    {
        if (key.IsShift || key.IsAlt)
            return null;

        if (key.IsCtrl)
        {
            var physical = KeyGesture.NormalizePhysicalKey(key);
            return physical switch
            {
                KeyCode.CursorUp => NavigationCommand.BranchUp,
                KeyCode.CursorDown => NavigationCommand.BranchDown,
                KeyCode.R => NavigationCommand.Refresh,
                KeyCode.N => NavigationCommand.SortByName,
                KeyCode.T => NavigationCommand.SortByType,
                KeyCode.D => NavigationCommand.SortByDate,
                KeyCode.S => NavigationCommand.SortBySize,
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

    public static bool IsSortGesture(KeyGesture gesture) =>
        gesture is { Ctrl: true, Alt: false, Shift: false } &&
        gesture.Key is KeyCode.N or KeyCode.T or KeyCode.D or KeyCode.S;

    public static bool IsQuitGesture(KeyGesture gesture) =>
        gesture == new KeyGesture(KeyCode.Q, Ctrl: true);

    public static FileCommand? GetFileCommand(Key key, CommandKeyBindings bindings) =>
        bindings.TryGetCommand(key, out var command) ? command : null;

    public static bool IsReserved(KeyGesture gesture)
    {
        if (IsDriveSelectorGesture(gesture))
            return true;

        if (gesture.Alt || gesture.Shift)
            return false;

        if (gesture.Ctrl)
            return gesture.Key is
                KeyCode.CursorUp or
                KeyCode.CursorDown or
                KeyCode.R or
                KeyCode.Q or
                KeyCode.N or
                KeyCode.T or
                KeyCode.D or
                KeyCode.S;

        return gesture.Key is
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
